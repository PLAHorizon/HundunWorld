using Horizon.Game.Message;
using Horizon.Game.Core.Handlers;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Economy;
using Horizon.Orleans.Interface;
using K4os.Compression.LZ4;
using MemoryPack;
using Microsoft.Extensions.Azure;
using Microsoft.Extensions.Logging;
using System.Linq;
using TouchSocket.Sockets;

namespace Horizon.Game.Core;

/// <summary>
/// 消息处理器接口
/// </summary>
public interface IMessageHandler
{
    IClusterClient OrleansClient { get; }
    ITcpSessionClient GameClient { get; }
    /// <summary>
    /// 获取处理器支持的消息类型
    /// </summary>
    List<MessageType> MessageTypes { get; }

    /// <summary>
    /// 获取处理器支持的服务类型
    /// </summary>
    ServiceType ServiceType { get; }
    /// <summary>
    /// 静默检查处理器是否能处理该消息（不输出日志，用于路由分发）
    /// </summary>
    bool CanHandle(HorizonMessagePacket message);
    /// <summary>
    /// 验证消息（会输出日志，仅对已匹配的处理器调用）
    /// </summary>
    /// <param name="message"></param>
    /// <returns></returns>
    bool ValidateMessage(HorizonMessagePacket message);
    /// <summary>
    /// 处理消息
    /// </summary>
    /// <param name="message">消息对象</param>
    /// <returns>处理结果</returns>
    Task<(bool IsSuccess, MessageUnion? Response)> HandleAsync(ITcpSessionClient client, HorizonMessagePacket message); // Changed to MessageUnion?
    /// <summary>
    /// 消息处理器内部路由处理
    /// </summary>
    /// <param name="message">网络消息</param>
    /// <returns>消息处理结果</returns>
    Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message);
    HorizonMessagePacket CreateHorizonMessage<T>(T message) where T : MessageUnion, INetworkMessage;
}

/// <summary>
/// 抽象消息处理器基类
/// </summary>
public abstract class MessageHandlerBase : IMessageHandler
    {
        protected readonly ILogger<MessageHandlerBase> Logger;
        protected readonly IClusterClient _clusterClient;
        protected readonly HorizonMessageAdapter _adapter;
        protected MessageHandlerBase(ILogger<MessageHandlerBase> logger, IClusterClient clusterClient, HorizonMessageAdapter adapter)
        {
            Logger = logger;
            _clusterClient = clusterClient;
            _adapter = adapter;
        }

        public abstract List<MessageType> MessageTypes { get; }

        public abstract ServiceType ServiceType { get; }
        public IClusterClient OrleansClient => _clusterClient;

        /// <summary>
        /// 把穿/卸装备命令落到权威背包 grain，并回传真实结果。
        /// <para>
        /// 此前 <c>HandleEquipItemAsync</c> 在 ItemHandler 与 CharacterHandler 里各自硬编码
        /// <c>Success = true</c> 直接回"装备成功"，从不触碰任何 grain —— 客户端以为穿上的装备
        /// 服务端一无所知，重登即消失。现统一走这里。
        /// </para>
        /// </summary>
        /// <param name="characterId">角色 ID（消息体携带）。</param>
        /// <param name="itemId">背包实例 ID；客户端不掌握该编号空间，通常留 0。</param>
        /// <param name="templateId">装备定义 ID（客户端编号）；非 0 时优先按它解析。</param>
        /// <param name="slot">装备槽位（0..15，边界由 grain 侧校验；15 = 外观）。</param>
        /// <param name="unequip">true = 卸下该槽位。</param>
        /// <param name="operationId">客户端幂等操作号（空 = 不做幂等记录；由 Grain 记录/回放）。</param>
        protected async Task<(bool Success, string Message, EquipVerdictInfo Verdict)> ApplyEquipCommandAsync(
            ulong characterId, long itemId, int templateId, int slot, bool unequip, string operationId = "",
            Horizon.Game.Core.Sim.Server.IPlayerProgressNotifier? playerProgress = null)
        {
            if (characterId == 0UL)
            {
                return (false, "角色ID无效", new EquipVerdictInfo
                {
                    Code = 0, Text = "角色ID无效", TargetSlot = -1, EvictSlot = -1, EquipVersion = 0,
                });
            }

            // 背包 grain 以 Guid 为键；换算集中在 GrainKeyMapper（勿另写一套）。
            var inventory = OrleansClient.GetGrain<Horizon.Orleans.Interface.IInventoryGrain>(
                Horizon.Game.Core.Sim.Server.GrainKeyMapper.ToInventoryKey(characterId));

            // 角色门槛事实（等级 + 四维总量）从角色画像取；画像取不到时传未解析事实，
            // 由 Grain 跳过角色门槛（fail-open），不把瞬时故障判成"穿不上"。
            var characterFacts = new Horizon.Orleans.Interface.EquipCharacterFactsInfo();
            if (!unequip)
            {
                try
                {
                    var profile = await OrleansClient
                        .GetGrain<Horizon.Orleans.Interface.ICharacterGrain>((long)characterId)
                        .GetCombatProfileSnapshotAsync();
                    if (profile is { Success: true })
                    {
                        characterFacts.Resolved = true;
                        characterFacts.Level = profile.Level;
                        characterFacts.Constitution = profile.ConstitutionTotal;
                        characterFacts.Agility = profile.AgilityTotal;
                        characterFacts.Strength = profile.StrengthTotal;
                        characterFacts.Intelligence = profile.IntelligenceTotal;
                    }
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "读取角色 {CharacterId} 画像失败，本次穿戴跳过角色门槛。", characterId);
                }
            }

            // 全部规则（槽位/门槛/唯一/双手/背包空间）与幂等回放由背包 Grain 内的共享规则引擎裁决，
            // 网关不再自己判一遍门槛——单一咽喉，任何入口都绕不过。
            var opId = operationId ?? string.Empty;
            Horizon.Orleans.Interface.EquipVerdictInfo verdict;
            if (unequip)
                verdict = await inventory.UnequipItemWithResultAsync(slot, opId);
            else if (templateId > 0)
                verdict = await inventory.EquipByTemplateWithResultAsync(templateId, slot, characterFacts, opId);
            else
                verdict = await inventory.EquipItemWithResultAsync(itemId, slot, characterFacts, opId);

            if (verdict is not { Ok: true })
            {
                var failed = string.IsNullOrEmpty(verdict?.Text)
                    ? (unequip ? "卸下失败" : "装备失败")
                    : verdict!.Text;
                return (false, failed, verdict ?? new EquipVerdictInfo { TargetSlot = -1, EvictSlot = -1 });
            }

            // 必须 await：客户端收到"装备成功"后马上会拉画像快照，
            // 若这里仍是 fire-and-forget，读请求可能先到、读到穿装前的缓存——
            // 表现就是"装备了但攻击/防御没变"（要等下一次事件才刷新）。
            await RefreshCombatProfileAsync(characterId);

            // E4：装备版本递增后立即通知承载该角色的 DS 重拉权威属性（kind=20）；失败只记日志，
            // 既有 2 秒周期重拉仍会兜底。
            if (playerProgress != null && verdict != null)
            {
                try { playerProgress.NotifyCharacterStatsRefresh((long)characterId, verdict.EquipVersion); }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "穿戴/卸下后通知 DS 刷新战斗属性失败（操作已生效）。CharacterId={CharacterId}", characterId);
                }
            }

            return (true, unequip ? "卸下成功" : "装备成功", verdict);
        }

        /// <summary>
        /// 穿/卸/镶嵌成功后由服务端主动推送两份权威快照（背包 + 穿戴），
        /// 让客户端「成功即可见」而不必等下次主动拉取；推送带 EquipVersion 供乱序丢弃。
        /// </summary>
        protected async Task PushEquipSnapshotsAsync(ulong characterId, IPlayerPushService? pushService)
        {
            if (pushService == null || characterId == 0UL) return;

            try
            {
                var inventory = OrleansClient.GetGrain<IInventoryGrain>(
                    Horizon.Game.Core.Sim.Server.GrainKeyMapper.ToInventoryKey(characterId));
                var info = await inventory.GetInventoryAsync();
                var snapshot = await inventory.GetEquippedSnapshotAsync();
                var version = snapshot?.EquipVersion ?? info?.EquipVersion ?? 0;

                var invMessage = new RoleInventorySyncMessage
                {
                    CharacterId = characterId,
                    Success = true,
                    Items = info?.Items ?? new List<ItemInfo>(),
                    Capacity = info?.Capacity ?? 0,
                    EquipVersion = version,
                };
                try
                {
                    var wallet = OrleansClient.GetGrain<ICurrencyGrain>((long)characterId);
                    invMessage.Gold = await wallet.GetBalanceAsync(WalletCurrency.Gold);
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "推送装备后背包快照时读取金币失败 CharacterId={CharacterId}", characterId);
                }

                var entries = BuildEquippedEntries(snapshot?.Slots ?? new Dictionary<int, ItemInfo>());
                // E4：贡献明细/套装档/汇总与结算同源（CharacterGrain 聚合结果）；取不到时保持 null 让客户端降级。
                var contribution = await GetEquipmentContributionAsync(characterId);
                ApplyContribution(entries, contribution);

                var equipMessage = new RoleEquipmentSyncMessage
                {
                    CharacterId = characterId,
                    Success = true,
                    Version = version,
                    Entries = entries,
                    SetTiers = contribution?.SetTiers ?? new List<EquipSetTierInfo>(),
                    Totals = contribution?.Totals,
                };

                var targets = new[] { characterId };
                await pushService.PushAsync(invMessage, targets);
                await pushService.PushAsync(equipMessage, targets);

                // 装备变化同步给其他在线角色：远端角色的护甲/外观模型据此换装，
                // 否则别人眼里的角色永远停在进世界那一刻的装备外观（穿/脱都看不到）。
                // 喊不到人时跳过（不产生空目标推送，避免影响只验本人快照的路径）。
                try
                {
                    var online = await pushService.GetOnlineCharacterIdsAsync();
                    if (online != null && online.Count > 0)
                    {
                        var peers = online.Where(id => id != characterId).ToList();
                        if (peers.Count > 0)
                            await pushService.PushAsync(equipMessage, peers);
                    }
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "装备快照推送其他在线角色失败 CharacterId={CharacterId}", characterId);
                }
            }
            catch (Exception ex)
            {
                // 推送失败不影响回执：客户端收到成功回执后仍可自行拉取，且下次操作会再推。
                Logger.LogWarning(ex, "穿戴后主动推送快照失败 CharacterId={CharacterId}", characterId);
            }
        }

        /// <summary>
        /// E4：读取角色权威贡献快照（汇总 + 套装档 + 逐件明细）。
        /// 读取失败返回 null，由调用方保持旧端语义（客户端回落本地目录自算），不阻断穿卸回执与推送。
        /// </summary>
        protected async Task<EquipmentContributionInfo?> GetEquipmentContributionAsync(ulong characterId)
        {
            if (characterId == 0UL) return null;
            try
            {
                var character = OrleansClient.GetGrain<Horizon.Orleans.Interface.ICharacterGrain>((long)characterId);
                return await character.GetEquipmentContributionAsync();
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "读取装备贡献快照失败（本次不下发明细，客户端回落本地目录）。CharacterId={CharacterId}", characterId);
                return null;
            }
        }

        /// <summary>把贡献快照按槽位回填到穿戴条目上（<see cref="EquippedSlotEntry.Contribution"/>）。</summary>
        protected static void ApplyContribution(List<EquippedSlotEntry> entries, EquipmentContributionInfo? contribution)
        {
            if (entries == null || contribution?.Pieces == null || contribution.Pieces.Count == 0) return;
            var bySlot = new Dictionary<int, EquipPieceContributionInfo>();
            foreach (var piece in contribution.Pieces)
            {
                if (piece != null) bySlot[piece.Slot] = piece;
            }
            foreach (var entry in entries)
            {
                if (entry != null && bySlot.TryGetValue(entry.Slot, out var piece))
                    entry.Contribution = piece;
            }
        }

        /// <summary>槽位快照 → 协议条目（含 E3 实例字段）。</summary>
        protected static List<EquippedSlotEntry> BuildEquippedEntries(Dictionary<int, ItemInfo> slots)
        {
            var entries = new List<EquippedSlotEntry>();
            if (slots == null) return entries;
            foreach (var kv in slots)
            {
                if (kv.Value == null) continue;
                entries.Add(ToEquippedSlotEntry(kv.Key, kv.Value));
            }
            return entries;
        }

        /// <summary>单件已穿装备 → 协议条目（含 E3 实例字段）。</summary>
        protected static EquippedSlotEntry ToEquippedSlotEntry(int slot, ItemInfo item) => new()
        {
            Slot = slot,
            ItemId = item.ItemId,
            TemplateId = item.TemplateId,
            Count = item.Count,
            Quality = item.Quality,
            Name = item.Name ?? string.Empty,
            Gems = item.Gems ?? new List<int>(),
            ItemLevel = item.ItemLevel,
            SetId = item.SetId,
            EnhanceLevel = item.EnhanceLevel,
            Durability = item.Durability,
            Affixes = item.Affixes != null
                ? item.Affixes.Where(a => a != null)
                    .Select(a => new ItemAffixLine { AffixId = a.AffixId, StatType = a.StatType, Value = a.Value })
                    .ToList()
                : new List<ItemAffixLine>(),
        };

        /// <summary>
        /// 让角色侧的权威战斗画像失效并<b>立即重算</b>（含装备生命折入血池上限）。
        /// <para>
        /// 穿戴/卸下用这一条而不是 fire-and-forget 的失效：调用方需要"返回后画像已是新值"的顺序保证。
        /// 失败只记 warning —— 画像下一击/下一次刷新仍会自愈，不该因为一次缓存操作把穿戴判成失败。
        /// </para>
        /// </summary>
        protected async Task RefreshCombatProfileAsync(ulong characterId)
        {
            if (characterId == 0UL) return;

            try
            {
                await OrleansClient.GetGrain<Horizon.Orleans.Interface.ICharacterGrain>((long)characterId)
                    .RefreshCombatProfileAsync();
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex,
                    "角色 {CharacterId} 战斗画像重算失败（下一击由 CombatGrain 的 TTL 兜底）。", characterId);
            }
        }

        /// <summary>
        /// 让角色侧的权威战斗画像失效重算（受击减免读的就是这份画像）。
        /// <para>
        /// 穿戴/卸下、镶嵌宝石、加点、技能学习或升级之后都要调一次：这些改动会改变五行三行，
        /// 而 CharacterGrain 缓存在激活期内不会自己重读。它是角色键的 Grain，所以这一层能被
        /// 可靠定向失效；攻方侧那份按受击方缓存的画像收不到通知，由 CombatGrain 的 TTL 自行收敛。
        /// </para>
        /// </summary>
        protected void InvalidateCombatProfile(ulong characterId)
        {
            if (characterId == 0UL) return;

            // fire-and-forget：画像下一击才会被读到，不值得让一次穿戴请求多等一个 Orleans 往返。
            _ = InvalidateCombatProfileAsync(characterId);
        }

        private async Task InvalidateCombatProfileAsync(ulong characterId)
        {
            try
            {
                await OrleansClient.GetGrain<Horizon.Orleans.Interface.ICharacterGrain>((long)characterId)
                    .RefreshCombatProfileAsync();
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex,
                    "角色 {CharacterId} 战斗画像失效请求失败（下一击由 CombatGrain 的 TTL 兜底）。", characterId);
            }
        }

        /// <summary>
        /// 当前请求的客户端连接（AsyncLocal，按 async 调用链隔离）。<br/>
        /// 修复 BUG（_gameClient 竞态导致 A 角色心跳被误判为 B 角色离线）：<br/>
        /// 原实现 <c>_gameClient</c> 为 public 实例字段，由于 <c>GameNetworkServer</c>(Singleton)
        /// 通过构造函数注入 <c>IEnumerable&lt;IMessageHandler&gt;</c> 捕获了 Scoped handler，
        /// 构成 captive dependency，handler 实际被提升为单例，所有连接共享同一实例。<br/>
        /// <c>HandleAsync</c> 中 <c>_gameClient = client</c> 修改实例字段，多连接并发处理消息时
        /// <c>_gameClient</c> 被互相覆盖，在 <c>RouteHandlerAsync</c> 的 async 执行段中读取到的
        /// 可能是其他连接的 client，导致：<br/>
        /// 1. <see cref="HeartbeatHandler"/> 读取 <c>_gameClient.Id</c> 拿到错误连接 ID →
        ///    characterId 反查失败 → 心跳续期失败 → Redis presence TTL 过低 → 角色被错误 Despawn<br/>
        /// 2. <c>CharacterHandler</c>/<c>AuthenticationHandler</c> 同样问题<br/>
        /// 改用 AsyncLocal 按 ExecutionContext 隔离，每个 async 调用链读到的是各自
        /// <see cref="HandleAsync"/> 设置的值，可靠且线程安全（与 SyncPacketHandler._currentConnectionId 一致）。
        /// </summary>
        private static readonly AsyncLocal<ITcpSessionClient?> _currentClientAsyncLocal = new();

        public ITcpSessionClient GameClient => _currentClientAsyncLocal.Value!;

        /// <summary>
        /// 当前请求的客户端连接（AsyncLocal 包装）。<br/>
        /// 保留 public 字段语法以兼容现有代码（HeartbeatHandler/CharacterHandler/AuthenticationHandler）。
        /// 读取和赋值均作用于 <see cref="_currentClientAsyncLocal"/>，按 async 调用链隔离。
        /// </summary>
        public ITcpSessionClient _gameClient
        {
            get => _currentClientAsyncLocal.Value!;
            set => _currentClientAsyncLocal.Value = value;
        }

        public virtual async Task<(bool IsSuccess, MessageUnion? Response)> HandleAsync(ITcpSessionClient client, HorizonMessagePacket message)
        {
            _gameClient = client;
            try
            {
            (bool IsSuccess, HorizonMessagePacket tem) = await RouteHandlerAsync(message);
            if (tem == null)
            {
                return (IsSuccess, null);
            }

            // 发送前检查连接是否仍在线：客户端可能在我们处理消息期间断开
            if (!client.Online)
            {
                Logger.LogWarning("客户端已离线，跳过响应发送。Type={MessageType}, MsgId={MessageId}",
                    message.Header.MessageType, message.Header.MessageId);
                return (false, null);
            }

            PrepareResponsePacket(tem, message);
            var buff = _adapter.PackPacket(tem);
            await client.SendAsync(buff);
            return (IsSuccess, tem.Body);
        }
        catch (Exception ex)
        {
            Logger.LogWarning("消息处理失败。Type={MessageType}, MsgId={MessageId}, Error={Error}",
                message.Header.MessageType, message.Header.MessageId, ex.GetType().Name);

            // 向客户端发送 fallback 错误响应（5.1 收尾修复：CreateUnhandledErrorResponse
            // 此前定义了但从未接线）。复用 PrepareResponsePacket 保留请求关联与路由头。
            try
            {
                var errorPacket = CreateUnhandledErrorResponse(message, ex);
                PrepareResponsePacket(errorPacket, message);
                var errorBuff = _adapter.PackPacket(errorPacket);
                await client.SendAsync(errorBuff);
                return (false, errorPacket.Body);
            }
            catch (Exception sendEx)
            {
                // 发送失败通常意味着客户端已断开：不再重试发送错误响应，
                // 主动关闭连接以触发 OnClientDisconnected → PlayerDespawnScheduler 链路
                Logger.LogWarning("发送 fallback 错误响应失败，客户端可能已断开。Type={MessageType}, MsgId={MessageId}, Error={Error}",
                    message.Header.MessageType, message.Header.MessageId, sendEx.GetType().Name);

                try { await client.CloseAsync("消息处理异常"); } catch { /* 忽略关闭失败 */ }
                return (false, null);
            }
        }
    }

    /// <summary>
    /// 把请求的路由头与关联 ID 拷到响应包上。子类若自行实现 <see cref="HandleAsync"/>（而非委托基类），
    /// 必须复用本方法发包，否则客户端无法把回执配对到请求。
    /// </summary>
    protected static void PrepareResponsePacket(HorizonMessagePacket responsePacket, HorizonMessagePacket request)
    {
        responsePacket.Header.GameId = request.Header.GameId;
        responsePacket.Header.ZoneId = request.Header.ZoneId;
        responsePacket.Header.ServerId = request.Header.ServerId;
        responsePacket.Header.UserId = request.Header.UserId;
        responsePacket.Header.AuthToken = request.Header.AuthToken;
        responsePacket.Header.MachineId = request.Header.MachineId;
        responsePacket.Header.CharacterId = request.Header.CharacterId;
        responsePacket.Header.IsResponse = true;
        responsePacket.Header.ResponseToMessageId = request.Header.MessageId;
        responsePacket.Header.RequireResponse = false;
    }

    private HorizonMessagePacket CreateUnhandledErrorResponse(HorizonMessagePacket request, Exception ex)
    {
        var errorResponse = new ErrorMessage
        {
            ErrorCode = 500,
            Message = "服务器处理请求时发生异常",
            Details = ex.Message,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            RelatedMessageId = request.Header.MessageId,
            ShouldRetry = false,
            RetryCount = 0,
        };

        var errorPacket = CreateHorizonMessage(errorResponse);
        PrepareResponsePacket(errorPacket, request);
        return errorPacket;
    }

    public abstract Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message);
    /// <summary>
    /// 静默检查处理器是否能处理该消息（不输出日志，用于路由分发）。
    /// </summary>
    /// <remarks>
    /// 收敛（双协议）：路由元数据以反序列化的 <see cref="HorizonMessagePacket.Body"/>（<see cref="INetworkMessage"/>）
    /// 为准——Body 的具体类型由 union tag 在反序列化时确定，其 <c>Type</c>/<c>ServiceType</c> 是权威值；
    /// 冗余的 <c>Header.MessageType</c>/<c>ServiceType</c>（客户端可伪造）不再参与路由，仅在 Body 缺失时回退。
    /// </remarks>
    public virtual bool CanHandle(HorizonMessagePacket message)
    {
        if (message == null) return false;
        if (message.Body is INetworkMessage body)
            return MessageTypes.Contains(body.Type) && body.ServiceType == ServiceType;
        // Body 缺失的退化包（极少）：回退旧式 Header 路由
        return MessageTypes.Contains(message.Header.MessageType) && message.ServiceType == ServiceType;
    }
    /// <summary>
    /// 验证消息（会输出日志，仅对已匹配的处理器调用）
    /// </summary>
    public virtual bool ValidateMessage(HorizonMessagePacket message)
    {
        if (message == null)
        {
            Logger.LogError("消息对象为空");
            return false;
        }

        // 与 CanHandle 一致：以 Body 的权威元数据为准；Body 缺失时回退 Header。
        var bodyType = message.Body is INetworkMessage body ? body.Type : message.Header.MessageType;
        var bodyServiceType = message.Body is INetworkMessage b2 ? b2.ServiceType : message.ServiceType;

        if (!MessageTypes.Contains(bodyType))
        {
            Logger.LogError($"消息类型无效。期望: [{string.Join(", ", MessageTypes)}], 实际: {bodyType}");
            return false;
        }

        if (bodyServiceType != ServiceType)
        {
            Logger.LogError($"服务类型无效。期望: {ServiceType}, 实际: {bodyServiceType}");
            return false;
        }

        return true;
    }

    /// <summary>
    /// 生成网络消息包
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="message"></param>
    /// <returns></returns>
    public HorizonMessagePacket CreateHorizonMessage<T>(T message) where T : MessageUnion, INetworkMessage
    {
        if (message == null)
        {
            throw new ArgumentNullException(nameof(message), "网络消息不能为空");
        }

        // 创建默认的消息头
        var header = new MessageHeader
        {
            MessageType = ((INetworkMessage)message).Type,
            ServiceType = ((INetworkMessage)message).ServiceType,
            IsResponse = false,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            GameId = 1,
            ZoneId = 1,
            ServerId = 1,
        };

        HorizonMessagePacket messagePacket = new HorizonMessagePacket
        {
            Header = header,
            ServiceType = ((INetworkMessage)message).ServiceType,
            Body = message,
            RawData = MemoryPackSerializer.Serialize(message),
        };

        messagePacket.Header.SequenceId = CRC32.Compute(messagePacket.RawData);
        return messagePacket;
    }

}
