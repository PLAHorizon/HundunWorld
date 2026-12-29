using FlaxEngine;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Character;
using HundunWorld.Game.Network.Handlers;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

// 注意：`EquipmentSlot` 在 HundunWorld.Game.Equipment 与 Horizon.Game.Message.Enums 中**同名**，
// 同时 using 两个命名空间会触发 CS0104 歧义。这里刻意只 using 服务端消息命名空间，
// 客户端槽位枚举一律用下面的别名引用。
using ClientSlot = HundunWorld.Game.Equipment.EquipmentSlot;

namespace HundunWorld.Game.Network.Handlers
{
    /// <summary>
    /// 角色已装备清单同步（服务端权威 → 客户端 3D 换装）。
    /// <para>
    /// 改造前客户端的换装数据**只来自本地 SQLite**（<c>CharacterPersistenceService</c>），
    /// 服务端记录的装备变化客户端无从得知，跨设备登录外观也会不一致。
    /// 现在进场景时先发 <see cref="RoleEquipmentSyncMessage"/> 请求，回包到达后按槽位重算并重新应用。
    /// </para>
    /// <para>
    /// <b>本地优先、服务端纠正</b>：Actor 创建时仍立即用本地缓存渲染（避免进场瞬间光膀子），
    /// 服务端回包后再覆盖为权威结果；请求失败/超时则保留本地渲染，不做回滚清空。
    /// </para>
    /// </summary>
    public class RoleEquipmentSyncHandler : BaseMessageHandler
    {
        public override List<MessageType> MessageTypes =>
            new List<MessageType> { MessageType.RoleEquipmentSync };

        public override ServiceType ServiceType => ServiceType.Game;

        public RoleEquipmentSyncHandler() : base(MessageType.RoleEquipmentSync)
        {
        }

        /// <summary>
        /// 服务端装备快照已到达（任意角色，不限于本地玩家）。
        /// <para>
        /// 选角页 / 角色面板等非世界场景订阅这个事件来拿到装备数据——
        /// 这些场景没有 LocalPlayerActor，<see cref="ApplyToLocalPlayer"/> 走不通。
        /// </para>
        /// </summary>
        public static event Action<RoleEquipmentSyncMessage> SnapshotReceived;

        /// <summary>远端角色已穿戴外观（按角色 Id 缓存；Actor 晚于快照创建时由同步系统补套）。</summary>
        private struct RemoteEquipmentState
        {
            public int BodyId;
            public int HeadId;
            public int AppearanceId;
            public List<HundunWorld.Game.Equipment.EquippedSlotVisualEntry> Pieces;
        }

        private static readonly Dictionary<ulong, RemoteEquipmentState> _remoteEquipment =
            new Dictionary<ulong, RemoteEquipmentState>();

        private static readonly Dictionary<ulong, long> _remoteEquipmentVersion = new Dictionary<ulong, long>();

        /// <summary>
        /// 最近一次成功收到的装备快照（按角色缓存，不分本地/远端）。
        /// 选角页重新选中同一角色 / 首次登录网络短暂不可用时先用缓存渲染，避免把立绘清成"没穿装备"。
        /// </summary>
        private static readonly Dictionary<ulong, RoleEquipmentSyncMessage> _snapshotCache =
            new Dictionary<ulong, RoleEquipmentSyncMessage>();
        private static readonly object _snapshotCacheLock = new object();

        /// <summary>尝试取某角色最近一次成功的装备快照。</summary>
        public static bool TryGetCachedSnapshot(ulong characterId, out RoleEquipmentSyncMessage snapshot)
        {
            if (characterId == 0UL)
            {
                snapshot = null;
                return false;
            }
            lock (_snapshotCacheLock)
            {
                return _snapshotCache.TryGetValue(characterId, out snapshot) && snapshot != null;
            }
        }

        /// <summary>写入/更新某角色的成功装备快照（乱序旧版本不覆盖新版本）。</summary>
        private static void CacheSnapshot(RoleEquipmentSyncMessage response)
        {
            if (response == null || !response.Success || response.CharacterId == 0UL)
                return;
            lock (_snapshotCacheLock)
            {
                if (_snapshotCache.TryGetValue(response.CharacterId, out var cached)
                    && cached != null
                    && response.Version > 0 && cached.Version > 0
                    && response.Version < cached.Version)
                {
                    return;
                }
                _snapshotCache[response.CharacterId] = response;
            }
        }

        /// <summary>
        /// 向服务端请求指定角色的已装备清单。返回本次请求是否成功发出；发送失败只记日志、不抛异常——
        /// 调用方（选角页）据此决定是否重试，不能把一次未连上的请求当成"该角色没有装备"。
        /// </summary>
        public static async Task<bool> RequestAsync(ulong characterId)
        {
            var networkManager = HundunWorldGame.Instance?.NetworkManager;
            if (networkManager == null || !networkManager.CanSendMessage())
            {
                Debug.Log("[RoleEquipmentSync] 未连接，跳过装备清单请求（等待连接恢复后重试）。");
                return false;
            }

            var sent = await networkManager.SendAsync(new RoleEquipmentSyncMessage
            {
                CharacterId = characterId
            });

            if (!sent)
                Debug.LogWarning("[RoleEquipmentSync] 装备清单请求发送失败（等待重试）。");
            return sent;
        }

        /// <summary>
        /// 把穿戴命令上报服务端权威背包。
        /// <para>
        /// 填 <see cref="EquipItemMessage.TemplateId"/>（客户端定义表编号）而不是 ItemId：
        /// 服务端背包实例 ID 是另一个编号空间，客户端不掌握，由服务端按模板解析。
        /// </para>
        /// </summary>
        /// <returns>请求是否发出（不代表服务端已接受）。</returns>
        public static async Task<bool> SendEquipAsync(ulong characterId, int templateId, ClientSlot slot)
        {
            var networkManager = HundunWorldGame.Instance?.NetworkManager;
            if (networkManager == null || !networkManager.CanSendMessage())
                return false;

            return await networkManager.SendAsync(new EquipItemMessage
            {
                CharacterId = characterId,
                TemplateId = templateId,
                Slot = (int)slot,
                Unequip = false,
                // 幂等操作号：同一次操作的服务端裁决会被记录，重复提交不重复搬运。
                OperationId = Guid.NewGuid().ToString("N"),
            });
        }

        /// <summary>把卸下命令上报服务端权威背包。返回请求是否发出。</summary>
        public static async Task<bool> SendUnequipAsync(ulong characterId, ClientSlot slot)
        {
            var networkManager = HundunWorldGame.Instance?.NetworkManager;
            if (networkManager == null || !networkManager.CanSendMessage())
                return false;

            return await networkManager.SendAsync(new EquipItemMessage
            {
                CharacterId = characterId,
                Slot = (int)slot,
                Unequip = true,
                OperationId = Guid.NewGuid().ToString("N"),
            });
        }

        public override Task HandleAsync(HorizonMessagePacket message)
        {
            if (message.Body is not RoleEquipmentSyncMessage response)
                return Task.CompletedTask;

            if (response.CharacterId == 0UL)
                return Task.CompletedTask;

            if (response.Success)
                CacheSnapshot(response);

            // 先广播给所有订阅者（选角页、角色面板等），再处理本地玩家 Actor 的路径。
            // 事件订阅方如果在主线程上做事（改 UI / 换 3D 模型），自行 Wrap InvokeOnUpdate。
            SnapshotReceived?.Invoke(response);

            // 回包处理要在主线程做：下面会创建/销毁 Actor 与改骨骼挂载。
            Scripting.InvokeOnUpdate(() =>
            {
                try
                {
                    // 同一份快照两种去向：本人 → 本地玩家换装与背包状态；
                    // 其他角色（服务端推送/远端查询）→ 远端 Actor 换装，绝不能污染本机玩家的权威背包镜像。
                    bool isLocal = response.CharacterId == ResolveLocalCharacterId();
                    if (isLocal)
                        ApplyToLocalPlayer(response);
                    else
                        ApplyToRemotePlayer(response);
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[RoleEquipmentSync] 应用服务端装备失败（保留本地渲染）: {ex.Message}");
                }
            });

            return Task.CompletedTask;
        }

        /// <summary>本机当前操控的角色 Id（进世界后即网络层的 PlayerId；选角阶段回落到选中角色）。</summary>
        private static ulong ResolveLocalCharacterId()
        {
            var game = HundunWorldGame.Instance;
            if (game == null)
            {
                return 0UL;
            }

            ulong playerId = game.PlayerId;
            if (playerId != 0UL)
            {
                return playerId;
            }

            try
            {
                var info = global::Game.UI.Character.CharacterManager.Instance?.SelectedCharacter;
                return info != null ? (ulong)info.CharacterId : 0UL;
            }
            catch
            {
                return 0UL;
            }
        }

        /// <summary>
        /// 远端角色的装备快照：缓存后套到同名远端 Actor 的 <see cref="CharacterEquipmentManager"/> 上。
        /// 空清单按"服务端确认没穿装备"处理——真的把旧护甲卸掉，回到服务端下发的性别/体型基础身体。
        /// </summary>
        private static void ApplyToRemotePlayer(RoleEquipmentSyncMessage response)
        {
            if (!response.Success)
            {
                Debug.LogWarning($"[RoleEquipmentSync] 远端角色 {response.CharacterId} 装备快照失败: {response.Message}");
                return;
            }

            if (_remoteEquipmentVersion.TryGetValue(response.CharacterId, out long appliedVersion)
                && response.Version > 0 && response.Version < appliedVersion)
            {
                Debug.Log($"[RoleEquipmentSync] 丢弃远端角色 {response.CharacterId} 的乱序旧装备快照: v{response.Version} < v{appliedVersion}");
                return;
            }

            var state = new RemoteEquipmentState
            {
                BodyId = 0,
                HeadId = 0,
                AppearanceId = 0,
                Pieces = new List<HundunWorld.Game.Equipment.EquippedSlotVisualEntry>(),
            };
            if (TryBuildAppearance(response.Entries, out int bodyId, out int headId, out int appearanceId, out var pieces))
            {
                state.BodyId = bodyId;
                state.HeadId = headId;
                state.AppearanceId = appearanceId;
                state.Pieces = pieces;
            }

            _remoteEquipment[response.CharacterId] = state;
            if (response.Version > 0)
            {
                _remoteEquipmentVersion[response.CharacterId] = response.Version;
            }

            ApplyCachedToRemoteActor(response.CharacterId);
        }

        /// <summary>
        /// 把已缓存的远端装备外观套到对应 Actor（Actor 晚于回包创建时由 FlaxActorSyncSystem 补调，幂等）。
        /// </summary>
        public static void ApplyCachedToRemoteActor(ulong characterId)
        {
            if (characterId == 0UL || !_remoteEquipment.TryGetValue(characterId, out var state))
            {
                return;
            }

            Actor actor = null;
            var sync = HundunWorld.Game.FlaxActorSyncSystem.Instance;
            if (sync == null || !sync.TryGetEntityActor(characterId, out actor) || actor == null)
            {
                actor = Level.FindActor("RemotePlayer_" + characterId);
            }
            if (actor == null)
            {
                return;
            }

            var manager = actor.GetScript<CharacterEquipmentManager>();
            if (manager == null)
            {
                return;
            }

            // 换装初始化前先把服务端下发的性别/体型交给管理器：空身体槽回退到对方体型，而不是本机玩家的档位。
            var remote = actor.GetScript<RemotePlayerActor>();
            if (remote != null)
            {
                remote.SyncIdentityToEquipmentManager(manager);
            }

            manager.InitializeWithSlots(state.BodyId, state.Pieces, state.AppearanceId, state.HeadId);

            // 换装可能换掉身体模型（基础身体 ↔ 护甲/外观）：已套上的远端外观需要重挂到新模型上。
            HundunWorld.Game.Services.MetaHumanAppearanceService.Instance.TryApplyRemoteLook(characterId);

            var pieceLog = new List<string>(state.Pieces != null ? state.Pieces.Count : 0);
            if (state.Pieces != null)
            {
                foreach (var piece in state.Pieces) pieceLog.Add($"{piece.Slot}:{piece.TemplateId}");
            }
            Debug.Log($"[RoleEquipmentSync] 已应用远端角色 {characterId} 装备外观: Body={state.BodyId}, Head={state.HeadId}, " +
                      $"Appearance={state.AppearanceId}, Pieces=[{string.Join(",", pieceLog)}]");
        }

        private static void ApplyToLocalPlayer(RoleEquipmentSyncMessage response)
        {
            if (!response.Success)
            {
                Debug.LogWarning($"[RoleEquipmentSync] 服务端返回失败，保留本地外观: {response.Message}");
                return;
            }

            // UI（Ink 角色面板装备槽）与 3D 换装消费同一份权威快照；
            // 即使 Actor 未就绪也要先喂给服务层，不然面板会停在旧数据。
            // 版本比当前旧 = 乱序到达的旧快照，直接丢弃（不回退显示、也不动 3D 模型）。
            if (!HundunWorld.Game.Services.PlayerInventoryService.Instance.ApplyEquipmentSnapshot(
                    response.Entries, response.Version, response.Totals, response.SetTiers))
                return;

            var local = HundunWorldGame.Instance?.LocalPlayerActor;
            if (local == null)
            {
                Debug.Log("[RoleEquipmentSync] 本地玩家 Actor 尚未就绪，忽略本次装备回包。");
                return;
            }

            var manager = local.GetScript<CharacterEquipmentManager>();
            if (manager == null)
            {
                return;
            }

            if (!TryBuildAppearance(response.Entries, out var bodyId, out var headId, out var appearanceId, out var pieces))
                return;

            // InitializeWithSlots 可重复调用：内部会先清掉旧的配饰/武器再按槽位逐件挂新的（含程序化外观）。
            manager.InitializeWithSlots(bodyId, pieces, appearanceId, headId);

            var pieceLog = new List<string>(pieces.Count);
            foreach (var piece in pieces) pieceLog.Add($"{piece.Slot}:{piece.TemplateId}");
            Debug.Log($"[RoleEquipmentSync] 已应用服务端权威装备: Body={bodyId}, Head={headId}, Appearance={appearanceId}, " +
                      $"Pieces=[{string.Join(",", pieceLog)}]");
        }

        /// <summary>
        /// 把"槽位→物品"摊平成 <see cref="CharacterEquipmentManager.Initialize"/> 需要的三组 ID。
        /// <para>
        /// 用的是 <see cref="EquippedSlotEntry.TemplateId"/> 而非 ItemId：服务端 ItemId 是背包
        /// grain 的自增实例 ID（从 1 起），而 <c>EquipmentDatabase.GetEquipment(int)</c> 的入参是
        /// 客户端定义表 ID（10001..30001），两者不同编号空间，喂错会全部解析为 null。
        /// </para>
        /// </summary>
        internal static bool TryBuildAppearance(
            List<EquippedSlotEntry> entries,
            out int bodyEquipmentId,
            out int headEquipmentId,
            out int appearanceEquipmentId,
            out List<HundunWorld.Game.Equipment.EquippedSlotVisualEntry> pieces)
        {
            bodyEquipmentId = 0;
            headEquipmentId = 0;
            appearanceEquipmentId = 0;
            pieces = new List<HundunWorld.Game.Equipment.EquippedSlotVisualEntry>();

            if (entries == null || entries.Count == 0)
                return false;   // 空清单不动现有渲染：更可能是"还没穿上"而不是"服务端确认什么都没有"

            foreach (var entry in entries)
            {
                if (entry.TemplateId <= 0) continue;

                var slot = (ClientSlot)entry.Slot;
                if (slot == ClientSlot.Body)
                {
                    bodyEquipmentId = entry.TemplateId;
                }
                else if (slot == ClientSlot.Head)
                {
                    // 头部单独取出：3D 换装用头盔蒙皮模型按头/颈骨跟随角色。
                    headEquipmentId = entry.TemplateId;
                }
                else if (slot == ClientSlot.Appearance)
                {
                    appearanceEquipmentId = entry.TemplateId;
                }
                else
                {
                    // 其余槽位带上槽位号一起交给 3D 换装：头/衣走蒙皮模型，其余走程序化占位外观。
                    pieces.Add(new HundunWorld.Game.Equipment.EquippedSlotVisualEntry(slot, entry.TemplateId));
                }
            }

            return true;
        }
    }
}
