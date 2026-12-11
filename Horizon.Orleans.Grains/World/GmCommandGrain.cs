using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.Runtime;
using Horizon.Core.Abstract;
using Horizon.Entities;
using Horizon.Game.Core.Security;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Core.World;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Economy;
using Horizon.Model;
using Horizon.Model.GameModel;
using Horizon.Orleans.Interface;
using Horizon.Orleans.Interface.World;

namespace Horizon.Orleans.Grains.World;

/// <summary>
/// P3.3 GM 命令 Grain 实现（全局单例）。<br/>
/// 角色管理、公告邮件、审计日志。
/// </summary>
public sealed partial class GmCommandGrain : Grain, IGmCommandGrain
{
    private readonly ILogger<GmCommandGrain> _logger;

    /// <summary>
    /// 持久层保留的审计条数上限（环形，丢最旧）。审计与授权同存 Redis，
    /// 是为了让 Grain 去激活 / Silo 重启后 <c>/audit</c> 仍答得出最近的 GM 动作，
    /// 而不是返回空表——空表会被误读成"没人做过"。长期归档依赖 Silo 日志。
    /// </summary>
    private const int MaxDurableAuditEntries = 500;

    /// <summary>GM 运维操作所需权限位（与"世界编排"位分列，见 <see cref="ScriptPermissionFlags"/>）。</summary>
    private const uint GmOpsFlag = (uint)ScriptPermissionFlags.GmOps;

    /// <summary>授权热层（Orleans Redis 持久化）。</summary>
    private readonly IPersistentState<GmScriptAuthorityState> _authority;

    /// <summary>授权权威层（SQLServer）。未注册时授权面退化为"仅热层 + 重启丢失"，裁决仍 fail-closed。</summary>
    private readonly IDataContext<GameEntityContext, GmScriptGrantEntity, long>? _grantContext;

    /// <summary>
    /// 用户权威层（Basic 库，<c>Basic_Sys_User</c>）：GM 标记（IsGm/GmLevel/熔断状态）随通用用户基类存放，
    /// 通行证表只保留认证凭据。按 PassportId 聚合同一通行证下的全部用户行。
    /// </summary>
    private readonly IDataContext<BasicEntityContext, User, Guid>? _userContext;

    /// <summary>GM 指令永久审计（Game 库）。</summary>
    private readonly IDataContext<GameEntityContext, GmCommandAuditEntity, long>? _commandAuditContext;

    /// <summary>GM 安全违规记录（Game 库，服务端安全风险日志）。</summary>
    private readonly IDataContext<GameEntityContext, GmSecurityViolationEntity, long>? _violationContext;

    /// <summary>角色权威位置来源（由 ZoneShardGrain tick 写入，**不是**客户端上报）。</summary>
    private readonly Horizon.Game.Core.Sim.Server.ICharacterPositionStore? _positionStore;

    private readonly ScriptedSpawnOptions _scriptOptions;
    private readonly byte[]? _signingKey;
    private readonly ScriptAuthorityCore _scriptCore;

    /// <summary>Shard 路由（GM 传送时解析目标 ZoneShardGrain）。</summary>
    private readonly IShardRouter? _shardRouter;

    /// <summary>
    /// 本 Grain 已向各 shard 放行的脚本实体计数（粗略预算护栏）。
    /// <para>
    /// 它看不到静态刷怪点与他人实例，因此**只是防洪兜底**，不是全局权威计数；
    /// DS 侧另有 <c>MaxEntities</c> 与区域上限做硬约束。P1 接入 DS 回报后可替换为真实值。
    /// </para>
    /// </summary>
    private readonly Dictionary<long, int> _shardIssuedCount = new();

    public GmCommandGrain(
        ILogger<GmCommandGrain> logger,
        [PersistentState("gmscriptauthority", "GameStore")] IPersistentState<GmScriptAuthorityState> authority,
        IDataContext<GameEntityContext, GmScriptGrantEntity, long>? grantContext = null,
        Horizon.Game.Core.Sim.Server.ICharacterPositionStore? positionStore = null,
        ScriptedSpawnOptions? scriptOptions = null,
        IDataContext<BasicEntityContext, User, Guid>? userContext = null,
        IDataContext<GameEntityContext, GmCommandAuditEntity, long>? commandAuditContext = null,
        IDataContext<GameEntityContext, GmSecurityViolationEntity, long>? violationContext = null,
        IShardRouter? shardRouter = null)
    {
        _logger = logger;
        _authority = authority;
        _grantContext = grantContext;
        _positionStore = positionStore;
        _scriptOptions = scriptOptions ?? ScriptedSpawnOptions.Default;
        _userContext = userContext;
        _commandAuditContext = commandAuditContext;
        _violationContext = violationContext;
        _shardRouter = shardRouter;

        // 密钥缺失时保持 null：裁决核据此一律拒绝（fail-closed），绝不"跳过验签"。
        if (!string.IsNullOrWhiteSpace(_scriptOptions.SigningKeyBase64))
        {
            try
            {
                _signingKey = Convert.FromBase64String(_scriptOptions.SigningKeyBase64);
            }
            catch (FormatException)
            {
                _logger.LogError("ScriptedSpawn:SigningKeyBase64 不是合法 Base64，脚本授权将全部拒绝。");
            }
        }

        _scriptCore = new ScriptAuthorityCore(_scriptOptions, DefaultScriptTemplateCatalog.Instance);
    }

    /// <summary>热层为空时从权威层重建，保证 Redis 失效/首次部署后授权不丢。</summary>
    public override async Task OnActivateAsync(CancellationToken cancellationToken)
    {
        await _authority.ReadStateAsync();
        EnsureStateCollections();

        if (_authority.State.Operators.Count == 0 && _authority.State.Passports.Count == 0 && _grantContext != null)
        {
            try
            {
                var now = DateTime.UtcNow;
                var query = await _grantContext.QueryAsync(e => e.RevokedAtUtc == null && e.ExpiresAtUtc > now);
                foreach (var entity in query)
                {
                    var grant = new GmScriptGrantState
                    {
                        Flags = (uint)entity.Flags,
                        GrantedAtUtc = entity.GrantedAtUtc,
                        ExpiresAtUtc = entity.ExpiresAtUtc,
                        GrantedBy = entity.GrantedBy,
                        Reason = entity.Reason,
                    };

                    // 通行证主体（passport_id 非空）与角色主体分表存放，键类型不同、互不覆盖。
                    if (!string.IsNullOrWhiteSpace(entity.PassportId))
                        _authority.State.Passports[entity.PassportId] = grant;
                    else
                        _authority.State.Operators[entity.OperatorCharacterId] = grant;
                }

                if (_authority.State.Operators.Count > 0 || _authority.State.Passports.Count > 0)
                    await _authority.WriteStateAsync();

                _logger.LogInformation(
                    "脚本授权热层已从权威层重建，角色数={Characters} 通行证数={Passports}",
                    _authority.State.Operators.Count, _authority.State.Passports.Count);
            }
            catch (Exception ex)
            {
                // 权威层列缺失/库不可达时不能挡住 Grain 激活：热层仍然可用，只是重建失败。
                _logger.LogWarning(ex, "脚本授权热层从权威层重建失败；本次继续使用热层现有数据。");
            }
        }

        base.OnActivateAsync(cancellationToken);
    }

    public async Task<GmCharacterInfo?> QueryCharacterAsync(long characterId)
    {
        await AssertGmAsync(characterId);
        // TODO: 通过 ICharacterGrain.GetCharacterInfoAsync 获取完整角色信息
        // 当前返回基础信息（封禁状态）
        var ban = await GetActiveBanAsync(characterId);

        var info = new GmCharacterInfo
        {
            CharacterId = characterId,
            Name = $"Character_{characterId}", // TODO: 从 CharacterGrain 获取
            Level = 0,
            Gold = 0,
            IsOnline = false, // TODO: 从 SessionGrain 获取
            IsBanned = ban != null,
            BanReason = ban?.Reason,
            BanExpiry = ban?.Expiry,
            CreateTime = DateTime.UtcNow,
            LastLoginTime = DateTime.UtcNow,
        };

        return info;
    }

    public async Task<GmOperationResult> BanCharacterAsync(long characterId, string reason, DateTime? expiry, long gmId)
    {
        // 直调面（管理工具）鉴权：脚本 GmOps 位。聊天通道走 BanCharacterCoreAsync（鉴权在
        // ExecuteChatCommandAsync 已按通行证 GM 能力 + 危险等级门槛完成，不重复要求脚本位）。
        await AssertGmAsync(gmId);
        return await BanCharacterCoreAsync(characterId, reason, expiry, gmId);
    }

    private async Task<GmOperationResult> BanCharacterCoreAsync(long characterId, string reason, DateTime? expiry, long gmId)
    {
        var operationId = Guid.NewGuid().ToString("N");

        // 持久化到 Grain 状态（Redis），Silo 重启/去激活后封禁仍然生效。
        await EnsureLoadedAsync();
        _authority.State.Bans[characterId] = new GmBanRecord
        {
            CharacterId = characterId,
            Reason = reason,
            Expiry = expiry,
            GmId = gmId,
            BanTime = DateTime.UtcNow,
        };
        await _authority.WriteStateAsync();

        await RecordAuditLogAsync(new GmAuditEntry
        {
            OperationId = operationId,
            GmId = gmId,
            OperationType = "BanCharacter",
            TargetCharacterId = characterId,
            Details = $"Reason: {reason}, Expiry: {expiry?.ToString("yyyy-MM-dd HH:mm:ss") ?? "Permanent"}",
        });

        _logger.LogWarning(
            "角色封禁。CharacterId={CharacterId}, Reason={Reason}, Expiry={Expiry}, GmId={GmId}",
            characterId, reason, expiry, gmId);

        return new GmOperationResult { Success = true, OperationId = operationId };
    }

    /// <inheritdoc />
    public async Task<GmBanRecord?> GetActiveBanAsync(long characterId)
    {
        await EnsureLoadedAsync();

        if (!_authority.State.Bans.TryGetValue(characterId, out var ban))
            return null;

        // 到期自动失效并清理，避免长期运行后状态表只增不减。
        if (ban.Expiry != null && ban.Expiry <= DateTime.UtcNow)
        {
            _authority.State.Bans.Remove(characterId);
            await _authority.WriteStateAsync();
            _logger.LogInformation("封禁已到期，自动解封。CharacterId={CharacterId}, Expiry={Expiry}",
                characterId, ban.Expiry);
            return null;
        }

        return ban;
    }

    public async Task<GmOperationResult> UnbanCharacterAsync(long characterId, long gmId)
    {
        await AssertGmAsync(gmId);
        return await UnbanCharacterCoreAsync(characterId, gmId);
    }

    private async Task<GmOperationResult> UnbanCharacterCoreAsync(long characterId, long gmId)
    {
        var operationId = Guid.NewGuid().ToString("N");

        await EnsureLoadedAsync();
        _authority.State.Bans.Remove(characterId);
        await _authority.WriteStateAsync();

        await RecordAuditLogAsync(new GmAuditEntry
        {
            OperationId = operationId,
            GmId = gmId,
            OperationType = "UnbanCharacter",
            TargetCharacterId = characterId,
            Details = "解封",
        });

        _logger.LogInformation("角色解封。CharacterId={CharacterId}, GmId={GmId}", characterId, gmId);
        return new GmOperationResult { Success = true, OperationId = operationId };
    }

    public async Task<GmOperationResult> GrantCompensationAsync(long characterId, GmCompensation compensation, long gmId)
    {
        // 直调面（管理工具）鉴权：脚本 GmOps 位。聊天通道走 GrantCompensationCoreAsync
        //（鉴权在 ExecuteChatCommandAsync 已按通行证 GM 能力 + 危险等级门槛完成）。
        await AssertGmAsync(gmId);
        return await GrantCompensationCoreAsync(characterId, compensation, gmId);
    }

    private async Task<GmOperationResult> GrantCompensationCoreAsync(long characterId, GmCompensation compensation, long gmId)
    {
        var operationId = Guid.NewGuid().ToString("N");
        var failures = new List<string>();
        int itemsGranted = 0;

        // 真发放：三条链路分散在不同 Grain，key 类型各异（见各接口注释）。
        // ① 金币 → ICurrencyGrain（integer key = CharacterId）。AddAsync 返回 WalletMutation，需判 Ok。
        if (compensation.GoldAmount > 0)
        {
            try
            {
                var wallet = GrainFactory.GetGrain<ICurrencyGrain>(characterId);
                var mutation = await wallet.AddAsync(WalletCurrency.Gold, compensation.GoldAmount,
                    $"gm_compensation:{gmId}:{operationId}");
                if (!mutation.Ok)
                    failures.Add($"金币入账失败(Reject={mutation.Reject})");
            }
            catch (Exception ex)
            {
                failures.Add("金币入账异常:" + ex.Message);
                _logger.LogError(ex, "GM 发放金币失败。Character={Character}, Amount={Amount}", characterId, compensation.GoldAmount);
            }
        }

        // ② 经验 → ICharacterGrain.AddExpAsync（整数 key = CharacterId；会按成长曲线连带升级）。
        if (compensation.ExpAmount > 0)
        {
            try
            {
                var character = GrainFactory.GetGrain<ICharacterGrain>(characterId);
                var expResult = await character.AddExpAsync(compensation.ExpAmount);
                if (expResult == null || !expResult.Success)
                    failures.Add("经验发放失败:" + (expResult?.Message ?? "无回执"));
            }
            catch (Exception ex)
            {
                failures.Add("经验发放异常:" + ex.Message);
                _logger.LogError(ex, "GM 发放经验失败。Character={Character}, Amount={Amount}", characterId, compensation.ExpAmount);
            }
        }

        // ③ 物品 → IInventoryGrain（**Guid key**，用权威映射 ToInventoryKey；
        //    接口文档 + ItemHandler + 掉落链路都用这把，绝不用 GrainKeys.ForEntity 那套冲突映射）。
        if (compensation.Items != null && compensation.Items.Length > 0)
        {
            foreach (var item in compensation.Items)
            {
                if (item == null || item.ItemId <= 0 || item.Count <= 0) continue;
                try
                {
                    var inventory = GrainFactory.GetGrain<IInventoryGrain>(GrainKeyMapper.ToInventoryKey((ulong)characterId));
                    bool ok = await inventory.AddItemAsync(item.ItemId, item.Count, item.Quality);
                    if (ok) itemsGranted++;
                    else failures.Add($"物品发放失败(Template={item.ItemId})");
                }
                catch (Exception ex)
                {
                    failures.Add($"物品发放异常(Template={item.ItemId}):" + ex.Message);
                    _logger.LogError(ex, "GM 发放物品失败。Character={Character}, Template={Template}", characterId, item.ItemId);
                }
            }
        }

        bool allOk = failures.Count == 0;
        string detail = $"Gold: {compensation.GoldAmount}, Exp: {compensation.ExpAmount}, " +
                        $"Items: {itemsGranted}/{compensation.Items?.Length ?? 0}, Reason: {compensation.Reason}" +
                        (allOk ? string.Empty : "; 失败: " + string.Join(" | ", failures));

        await RecordAuditLogAsync(new GmAuditEntry
        {
            OperationId = operationId,
            GmId = gmId,
            OperationType = "GrantCompensation",
            TargetCharacterId = characterId,
            Details = detail,
        });

        _logger.LogInformation(
            "发放补偿。CharacterId={CharacterId}, Gold={Gold}, Exp={Exp}, GmId={GmId}, Success={Success}",
            characterId, compensation.GoldAmount, compensation.ExpAmount, gmId, allOk);

        return new GmOperationResult
        {
            Success = allOk,
            ErrorMessage = allOk ? string.Empty : string.Join(" | ", failures),
            OperationId = operationId,
        };
    }

    public async Task<GmOperationResult> TeleportCharacterAsync(long characterId, float x, float y, float z, long gmId)
    {
        await AssertGmAsync(gmId);
        return await TeleportCharacterCoreAsync(characterId, x, y, z, gmId);
    }

    private async Task<GmOperationResult> TeleportCharacterCoreAsync(long characterId, float x, float y, float z, long gmId)
    {
        var operationId = Guid.NewGuid().ToString("N");

        bool applied = false;
        string detail = $"Target: ({x:F2}, {y:F2}, {z:F2})";

        try
        {
            if (_shardRouter == null)
            {
                detail += "; 失败: ShardRouter 未注入，无法确定目标分片";
            }
            else
            {
                // 真传送：复用 FastTravel 链路（权威位置对齐 + 清输入 + 强制全量快照）。
                // 坐标口径与 RequestFastTravelAsync 一致（Flax Y-up：X左右/Y上下/Z前后）。
                long shardId = _shardRouter.Resolve(characterId);
                var zoneShard = GrainFactory.GetGrain<IZoneShardGrain>(shardId);
                applied = await zoneShard.RequestFastTravelAsync((ulong)characterId, x, y, z, 0f);

                if (!applied)
                {
                    // 在线实体不在目标分片（角色离线或路由不一致）→ 改持久化位置，下次登录生效。
                    // 用 FromClient 变体强制写入（普通 UpdateLastPositionAsync 会被客户端权威标志丢弃）。
                    var character = GrainFactory.GetGrain<ICharacterGrain>(characterId);
                    // 请求坐标是 Flax Y-up，持久化位置是 ECS Z-up：交换 Y/Z。
                    await character.UpdateLastPositionFromClientAsync(x, z, y, 0f);
                    detail += "; 角色离线，已改为持久化位置（登录后生效）";
                    applied = true;
                }
            }
        }
        catch (Exception ex)
        {
            detail += "; 传送异常:" + ex.Message;
            _logger.LogError(ex, "GM 传送失败。Character={Character}, GmId={GmId}", characterId, gmId);
        }

        await RecordAuditLogAsync(new GmAuditEntry
        {
            OperationId = operationId,
            GmId = gmId,
            OperationType = "TeleportCharacter",
            TargetCharacterId = characterId,
            Details = detail,
        });

        _logger.LogInformation(
            "GM 传送。CharacterId={CharacterId}, Target=({X}, {Y}, {Z}), GmId={GmId}, Applied={Applied}",
            characterId, x, y, z, gmId, applied);

        return new GmOperationResult
        {
            Success = applied,
            ErrorMessage = applied ? string.Empty : detail,
            OperationId = operationId,
        };
    }

    public async Task<GmOperationResult> BroadcastAnnouncementAsync(string content, GmAnnouncementType type, long gmId)
    {
        await AssertGmAsync(gmId);
        return await BroadcastAnnouncementCoreAsync(content, type, gmId);
    }

    private async Task<GmOperationResult> BroadcastAnnouncementCoreAsync(string content, GmAnnouncementType type, long gmId)
    {
        var operationId = Guid.NewGuid().ToString("N");

        await RecordAuditLogAsync(new GmAuditEntry
        {
            OperationId = operationId,
            GmId = gmId,
            OperationType = "BroadcastAnnouncement",
            Details = $"Type: {type}, Content: {content}",
        });

        _logger.LogInformation("全服公告。Type={Type}, Content={Content}, GmId={GmId}", type, content, gmId);

        // TODO: 通过 Orleans Stream 广播给所有在线玩家
        return new GmOperationResult { Success = true, OperationId = operationId };
    }

    public async Task<GmOperationResult> SendMailAsync(long characterId, string title, string content, GmMailAttachment[]? attachments, long gmId)
    {
        await AssertGmAsync(gmId);
        return await SendMailCoreAsync(characterId, title, content, attachments, gmId);
    }

    private async Task<GmOperationResult> SendMailCoreAsync(long characterId, string title, string content, GmMailAttachment[]? attachments, long gmId)
    {
        var operationId = Guid.NewGuid().ToString("N");

        await RecordAuditLogAsync(new GmAuditEntry
        {
            OperationId = operationId,
            GmId = gmId,
            OperationType = "SendMail",
            TargetCharacterId = characterId,
            Details = $"Title: {title}, Attachments: {attachments?.Length ?? 0}",
        });

        _logger.LogInformation("发送邮件。CharacterId={CharacterId}, Title={Title}, GmId={GmId}", characterId, title, gmId);

        // TODO: 通过 IMailGrain 发送邮件
        return new GmOperationResult { Success = true, OperationId = operationId };
    }

    public async Task<GmOperationResult> SendGlobalMailAsync(string title, string content, GmMailAttachment[]? attachments, long gmId)
    {
        await AssertGmAsync(gmId);
        var operationId = Guid.NewGuid().ToString("N");

        await RecordAuditLogAsync(new GmAuditEntry
        {
            OperationId = operationId,
            GmId = gmId,
            OperationType = "SendGlobalMail",
            Details = $"Title: {title}, Attachments: {attachments?.Length ?? 0}",
        });

        _logger.LogInformation("全服邮件。Title={Title}, GmId={GmId}", title, gmId);

        // TODO: 批量发送给所有角色
        return new GmOperationResult { Success = true, OperationId = operationId };
    }

    /// <summary>
    /// 落一条审计。**写进持久层而不是进程内字段**：本 Grain 会被 Orleans 按需去激活，
    /// 进程内列表会在无人察觉时清零，让"谁在什么时候授予/造怪"变成查不到。
    /// <para>
    /// 调用点已处于各自的写路径里（授予/回收随后还会再写一次状态），多一次
    /// <c>WriteStateAsync</c> 的代价换来"任何一条被拒绝的 GM 动作也留痕"——
    /// 拒绝记录恰恰是最需要事后核查的那一类。
    /// </para>
    /// </summary>
    public async Task RecordAuditLogAsync(GmAuditEntry entry)
    {
        await EnsureLoadedAsync();

        var log = _authority.State.AuditLog;
        log.Add(entry);
        if (log.Count > MaxDurableAuditEntries)
            log.RemoveRange(0, log.Count - MaxDurableAuditEntries);

        await _authority.WriteStateAsync();
    }

    public async Task<GmAuditEntry[]> QueryAuditLogsAsync(DateTime? from, DateTime? to, long? gmId, int limit)
    {
        await EnsureLoadedAsync();

        var query = _authority.State.AuditLog.AsEnumerable();

        if (from.HasValue)
            query = query.Where(e => e.Timestamp >= from.Value);
        if (to.HasValue)
            query = query.Where(e => e.Timestamp <= to.Value);
        if (gmId.HasValue)
            query = query.Where(e => e.GmId == gmId.Value);

        return query.OrderByDescending(e => e.Timestamp).Take(Math.Max(1, limit)).ToArray();
    }

    // ==================== 脚本化世界生成授权 ====================

    /// <inheritdoc />
    public Task<GmScriptGrantSnapshot?> GetScriptPermissionsAsync(long operatorId)
        => GetEffectiveScriptPermissionsAsync(operatorId, string.Empty);

    /// <inheritdoc />
    public async Task<GmScriptGrantSnapshot?> GetEffectiveScriptPermissionsAsync(long operatorId, string passportId)
    {
        await EnsureLoadedAsync();

        GmScriptGrantState? character =
            operatorId > 0 && _authority.State.Operators.TryGetValue(operatorId, out var c) ? c : null;

        GmScriptGrantState? passport =
            !string.IsNullOrWhiteSpace(passportId) && _authority.State.Passports.TryGetValue(passportId, out var p) ? p : null;

        if (character == null && passport == null)
            return null;

        var now = DateTime.UtcNow;
        bool characterActive = character != null && IsGrantActive(character, now);
        bool passportActive = passport != null && IsGrantActive(passport, now);

        uint flags = 0;
        if (characterActive) flags |= character!.Flags;
        if (passportActive) flags |= passport!.Flags;

        return new GmScriptGrantSnapshot
        {
            OperatorCharacterId = operatorId,
            PassportId = passportId ?? string.Empty,
            Flags = flags,
            GrantedAtUtc = PickGrantedAt(characterActive ? character : null, passportActive ? passport : null),
            ExpiresAtUtc = PickExpiry(characterActive ? character : null, passportActive ? passport : null),
            GrantedBy = (passportActive ? passport : character)?.GrantedBy ?? 0,
            Reason = (passportActive ? passport : character)?.Reason ?? string.Empty,
            // 两处都过期 / 都没有位时按"已过期"回给调用方，文案与旧实现保持一致。
            IsExpired = flags == 0,
        };
    }

    /// <inheritdoc />
    public Task<GmOperationResult> GrantScriptAsync(
        long operatorId, ScriptPermissionFlags flags, TimeSpan ttl, long callerId, string reason)
        => GrantScriptExAsync(operatorId, string.Empty, flags, ttl, callerId, string.Empty, reason);

    /// <inheritdoc />
    public async Task<GmOperationResult> GrantScriptExAsync(
        long targetCharacterId, string targetPassportId,
        ScriptPermissionFlags flags, TimeSpan ttl,
        long callerId, string callerPassportId, string reason)
    {
        var operationId = Guid.NewGuid().ToString("N");
        string passportTarget = (targetPassportId ?? string.Empty).Trim();
        bool toPassport = passportTarget.Length > 0;

        if (!toPassport && targetCharacterId <= 0)
            return await DenyAsync(operationId, callerId, "GrantScript", targetCharacterId, "目标角色或通行证无效。");

        // 调用者鉴权三选一：角色级 GmOps 位 / 引导管理员 / 通行证 GM（Basic_Sys_User.IsGm）。
        // 通行证通道正是"向通行证授权"的关键：同一个通行证下的角色换号后仍然可授予。
        var caller = await LoadOperatorAsync(callerId);
        bool isGmHolder = (caller.Flags & GmOpsFlag) != 0;
        bool isBootstrapAdmin = callerId > 0 && Array.IndexOf(_scriptOptions.BootstrapAdminIds, callerId) >= 0;
        bool isPassportGm = !isGmHolder && !isBootstrapAdmin && await IsPassportGmAsync(callerPassportId);

        if (!isGmHolder && !isBootstrapAdmin && !isPassportGm)
            return await DenyAsync(operationId, callerId, "GrantScript", targetCharacterId,
                "调用者无 GmOps 权限（角色与通行证均未授权）。");

        // 可授予范围：引导管理员与通行证 GM 按运营档 GameMaster 处理（他们本就不是角色脚本位体系内的账号）。
        uint grantable = isGmHolder ? caller.Flags : (uint)ScriptPermissionFlags.GameMaster;
        if ((grantable & (uint)flags) != (uint)flags)
            return await DenyAsync(operationId, callerId, "GrantScript", targetCharacterId, "调用者权限不足以授予该组合。");

        if (isBootstrapAdmin && !isGmHolder)
        {
            _logger.LogWarning(
                "经由引导管理员授予脚本权限。Caller={Caller}, Target={Target}, Passport={Passport}, Flags={Flags}——" +
                "正式授权应迁入数据库后清空 ScriptedSpawn:BootstrapAdminIds。",
                callerId, targetCharacterId, passportTarget, flags);
        }

        if (isPassportGm)
        {
            _logger.LogInformation(
                "经由通行证 GM 授予脚本权限。Caller={Caller}, CallerPassport={CallerPassport}, Target={Target}, Passport={Passport}, Flags={Flags}",
                callerId, MaskPassport(callerPassportId), targetCharacterId, MaskPassport(passportTarget), flags);
        }

        var nowUtc = DateTime.UtcNow;
        var expires = ttl <= TimeSpan.Zero ? DateTime.MaxValue : nowUtc.Add(ttl);

        await PersistGrantAsync(
            toPassport ? 0 : targetCharacterId,
            toPassport ? passportTarget : string.Empty,
            (uint)flags, callerId, nowUtc, expires, reason, revokedAtUtc: null);

        var grant = new GmScriptGrantState
        {
            Flags = (uint)flags,
            GrantedAtUtc = nowUtc,
            ExpiresAtUtc = expires,
            GrantedBy = callerId,
            Reason = reason ?? string.Empty,
        };

        if (toPassport)
            _authority.State.Passports[passportTarget] = grant;
        else
            _authority.State.Operators[targetCharacterId] = grant;

        await _authority.WriteStateAsync();

        await RecordAuditLogAsync(new GmAuditEntry
        {
            OperationId = operationId,
            GmId = callerId,
            OperationType = "GrantScript",
            TargetCharacterId = toPassport ? 0 : targetCharacterId,
            Details = $"Flags: {flags}, ExpiresUtc: {expires:yyyy-MM-dd HH:mm:ss}, " +
                      $"Passport: {passportTarget}, Reason: {reason}",
        });

        _logger.LogWarning(
            "脚本授权授予。Target={Target}, Passport={Passport}, Flags={Flags}, Caller={Caller}, Expires={Expires}",
            targetCharacterId, passportTarget, flags, callerId, expires);

        return new GmOperationResult { Success = true, OperationId = operationId };
    }

    /// <inheritdoc />
    public Task<GmOperationResult> RevokeScriptAsync(long operatorId, long callerId, string reason)
        => RevokeScriptExAsync(operatorId, string.Empty, callerId, string.Empty, reason);

    /// <inheritdoc />
    public async Task<GmOperationResult> RevokeScriptExAsync(
        long targetCharacterId, string targetPassportId,
        long callerId, string callerPassportId, string reason)
    {
        var operationId = Guid.NewGuid().ToString("N");
        string passportTarget = (targetPassportId ?? string.Empty).Trim();
        bool toPassport = passportTarget.Length > 0;

        if (!toPassport && targetCharacterId <= 0)
            return await DenyAsync(operationId, callerId, "RevokeScript", targetCharacterId, "目标角色或通行证无效。");

        var caller = await LoadOperatorAsync(callerId);
        bool isGmHolder = (caller.Flags & GmOpsFlag) != 0;
        bool isBootstrapAdmin = callerId > 0 && Array.IndexOf(_scriptOptions.BootstrapAdminIds, callerId) >= 0;
        bool isPassportGm = !isGmHolder && !isBootstrapAdmin && await IsPassportGmAsync(callerPassportId);

        if (!isGmHolder && !isBootstrapAdmin && !isPassportGm)
            return await DenyAsync(operationId, callerId, "RevokeScript", targetCharacterId,
                "调用者无 GmOps 权限（角色与通行证均未授权）。");

        await PersistGrantAsync(
            toPassport ? 0 : targetCharacterId,
            toPassport ? passportTarget : string.Empty,
            0, callerId, DateTime.UtcNow, DateTime.UtcNow, reason, DateTime.UtcNow);

        if (toPassport)
            _authority.State.Passports.Remove(passportTarget);
        else
            _authority.State.Operators.Remove(targetCharacterId);

        await _authority.WriteStateAsync();

        await RecordAuditLogAsync(new GmAuditEntry
        {
            OperationId = operationId,
            GmId = callerId,
            OperationType = "RevokeScript",
            TargetCharacterId = toPassport ? 0 : targetCharacterId,
            Details = $"Passport: {passportTarget}, Reason: {reason}",
        });

        return new GmOperationResult { Success = true, OperationId = operationId };
    }

    /// <summary>该通行证当前是否具备 GM 权限（Basic_Sys_User.IsGm 且未熔断）；查询失败按无权限处理。</summary>
    private async Task<bool> IsPassportGmAsync(string passportId)
    {
        if (string.IsNullOrWhiteSpace(passportId))
            return false;

        try
        {
            var gm = await LoadPassportGmAsync(passportId);
            return gm != null && gm.IsGm && gm.RevokedAt == null;
        }
        catch (Exception ex)
        {
            // fail-closed：查不到就不当作 GM，避免一次库故障把授权口子开大。
            _logger.LogWarning(ex, "通行证 GM 状态查询失败，按无权限处理。Passport={Passport}", MaskPassport(passportId));
            return false;
        }
    }

    private static DateTime NormalizeExpiry(DateTime value) => value == default ? DateTime.MaxValue : value;

    private static bool IsGrantActive(GmScriptGrantState state, DateTime nowUtc)
        => state.Flags != 0 && nowUtc <= NormalizeExpiry(state.ExpiresAtUtc);

    private static DateTime PickExpiry(GmScriptGrantState? a, GmScriptGrantState? b)
    {
        if (a == null && b == null) return DateTime.MinValue;
        if (a == null) return NormalizeExpiry(b!.ExpiresAtUtc);
        if (b == null) return NormalizeExpiry(a.ExpiresAtUtc);
        return NormalizeExpiry(a.ExpiresAtUtc) >= NormalizeExpiry(b.ExpiresAtUtc)
            ? NormalizeExpiry(a.ExpiresAtUtc)
            : NormalizeExpiry(b.ExpiresAtUtc);
    }

    private static DateTime PickGrantedAt(GmScriptGrantState? a, GmScriptGrantState? b)
        => (a?.GrantedAtUtc ?? DateTime.MinValue) >= (b?.GrantedAtUtc ?? DateTime.MinValue)
            ? (a?.GrantedAtUtc ?? DateTime.MinValue)
            : (b?.GrantedAtUtc ?? DateTime.MinValue);

    /// <inheritdoc />
    public async Task<GmScriptVerdict> TryConsumeScriptAsync(GmScriptTicket ticket)
    {
        if (ticket == null)
            return new GmScriptVerdict { Allowed = false, Reason = ScriptRejectReason.InvalidArgument, Message = "请求为空。" };

        await EnsureLoadedAsync();

        var nowUtc = DateTime.UtcNow;

        GmScriptGrantState? characterState =
            _authority.State.Operators.TryGetValue(ticket.OperatorCharacterId, out var cs) ? cs : null;

        GmScriptGrantState? passportState =
            !string.IsNullOrWhiteSpace(ticket.PassportId) &&
            _authority.State.Passports.TryGetValue(ticket.PassportId, out var ps)
                ? ps
                : null;

        bool characterActive = characterState != null && IsGrantActive(characterState, nowUtc);
        bool passportActive = passportState != null && IsGrantActive(passportState, nowUtc);

        // 预算/冷却/配额按"实际持有授权的主体"记账：有角色级授权沿用角色桶（旧行为不变），
        // 只有通行证授权时记在通行证桶，使同一通行证下换角色不会重置冷却与配额。
        GmScriptGrantState? budgetSource = characterActive
            ? characterState
            : passportActive ? passportState : null;

        var state = MapToCore(budgetSource ?? new GmScriptGrantState());

        // 权限位取并集：角色与通行证任一侧有效即生效。
        state.Flags = (characterActive ? characterState!.Flags : 0u)
                    | (passportActive ? passportState!.Flags : 0u);
        state.ExpiresAtUtc = PickExpiry(
            characterActive ? characterState : null,
            passportActive ? passportState : null);
        if (state.ExpiresAtUtc == DateTime.MinValue)
            state.ExpiresAtUtc = DateTime.MaxValue;

        // 操作者权威位置：来自位置存储（Redis 热层，由 DS 位置回写 / ZoneShardGrain 写入）。
        // **不在这里判缺失**：位置缺失该不该拒、拒哪一类操作，是裁决核的规则（ScriptAuthorityCore 第 2.5 步），
        // Grain 只负责如实报告"有没有"。在此重复一条规则就会出现"网关一套、Grain 一套"的口径漂移。
        var position = _positionStore != null
            ? await _positionStore.GetPositionAsync(ticket.OperatorCharacterId)
            : null;

        var ctx = new ScriptEvalContext
        {
            Ticket = ticket,
            OperatorX = position?.X ?? 0f,
            OperatorY = position?.Y ?? 0f,
            OperatorZ = position?.Z ?? 0f,
            OperatorPositionKnown = position != null,
            OperatorShardId = ticket.OperatorShardId,
            ShardScriptedEntityCount = _shardIssuedCount.TryGetValue(ticket.OperatorShardId, out var issued) ? issued : 0,
            ShardTriggerZoneCount = 0, // 触发区域计数由 DS 侧硬顶把关；此处留 0 不做二次限流。
            NowUtc = nowUtc,
            NowUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };

        var decision = _scriptCore.Evaluate(state, ctx, _signingKey);

        if (decision.Allowed)
        {
            // 回写热层（冷却/配额/计数都是被裁决消耗的状态）。
            // 只把预算字段写回记账主体，避免把并集权限位污染进单侧授权桶。
            if (budgetSource != null)
            {
                var written = MapFromCore(state);
                written.Flags = budgetSource.Flags;
                written.ExpiresAtUtc = budgetSource.ExpiresAtUtc;
                written.GrantedAtUtc = budgetSource.GrantedAtUtc;
                written.GrantedBy = budgetSource.GrantedBy;
                written.Reason = budgetSource.Reason;

                if (ReferenceEquals(budgetSource, passportState))
                    _authority.State.Passports[ticket.PassportId] = written;
                else
                    _authority.State.Operators[ticket.OperatorCharacterId] = written;

                await _authority.WriteStateAsync();
            }

            if (ticket.Op == ScriptOp.Spawn)
                _shardIssuedCount[ticket.OperatorShardId] =
                    (_shardIssuedCount.TryGetValue(ticket.OperatorShardId, out var n) ? n : 0) + (decision.Token?.Count ?? 1);
        }

        await RecordAuditLogAsync(new GmAuditEntry
        {
            OperationId = decision.Token != null ? decision.Token.Nonce.ToString("N") : Guid.NewGuid().ToString("N"),
            GmId = ticket.OperatorCharacterId,
            OperationType = $"Script.{ticket.Op}.{ticket.Kind}",
            TargetCharacterId = ticket.OperatorCharacterId,
            Details = $"{(decision.Allowed ? "受理" : "拒绝")}:{decision.Message} Template={ticket.TemplateKey} Shard={ticket.OperatorShardId}",
        });

        return new GmScriptVerdict
        {
            Allowed = decision.Allowed,
            Reason = decision.Reason,
            Message = decision.Message,
            Token = decision.Token,
            RemainingBudget = decision.RemainingBudget,
            EffectiveFlags = decision.Allowed ? decision.EffectiveFlags : state.Flags,
            OperationId = decision.Token?.Nonce.ToString("N") ?? string.Empty,
        };
    }

    /// <inheritdoc />
    /// <summary>
    /// 查脚本相关审计。<b>默认只看脚本面</b>（OperationType 以 Script 开头），
    /// 不传 <paramref name="operatorId"/> 时不再回落到"全部 GM 动作"——否则
    /// <c>/audit</c> 会把封禁/邮件这类无关 GM 操作混进脚本文案里，看起来像脚本授权记录。
    /// </summary>
    public async Task<GmAuditEntry[]> QueryScriptAuditAsync(long? operatorId, int limit, long callerId)
    {
        await EnsureLoadedAsync();

        // 防越权：只查自己放行；查他人或查全部必须持 GmOps 位。
        if (callerId <= 0)
            throw new InvalidOperationException("GM 权限不足：缺少调用者身份。");
        if (!operatorId.HasValue || operatorId.Value != callerId)
            await AssertGmAsync(callerId);

        var query = _authority.State.AuditLog
            .Where(e => e.OperationType.StartsWith("Script", StringComparison.Ordinal)
                        || e.OperationType is "GrantScript" or "RevokeScript");
        if (operatorId.HasValue)
            query = query.Where(e => e.GmId == operatorId.Value || e.TargetCharacterId == operatorId.Value);

        var capped = limit <= 0 ? 50 : Math.Min(limit, MaxDurableAuditEntries);
        return query.OrderByDescending(e => e.Timestamp).Take(capped).ToArray();
    }

    /// <summary>把热层授权投影为裁决核的纯数据结构。</summary>
    private static ScriptOperatorState MapToCore(GmScriptGrantState s) => new()
    {
        Flags = s.Flags,
        ExpiresAtUtc = s.ExpiresAtUtc == default ? DateTime.MaxValue : s.ExpiresAtUtc,
        GrantedAtUtc = s.GrantedAtUtc,
        GrantedBy = s.GrantedBy,
        Reason = s.Reason,
        LastAcceptedUnixMs = s.LastAcceptedUnixMs,
        QuotaWindowStartUnixMs = s.QuotaWindowStartUnixMs,
        QuotaWindowUsed = s.QuotaWindowUsed,
        IssuedTokenCounter = s.IssuedTokenCounter,
    };

    /// <summary>裁决核消耗后的状态回写热层。</summary>
    private static GmScriptGrantState MapFromCore(ScriptOperatorState s) => new()
    {
        Flags = s.Flags,
        ExpiresAtUtc = s.ExpiresAtUtc,
        GrantedAtUtc = s.GrantedAtUtc,
        GrantedBy = s.GrantedBy,
        Reason = s.Reason,
        LastAcceptedUnixMs = s.LastAcceptedUnixMs,
        QuotaWindowStartUnixMs = s.QuotaWindowStartUnixMs,
        QuotaWindowUsed = s.QuotaWindowUsed,
        IssuedTokenCounter = s.IssuedTokenCounter,
    };

    /// <summary>
    /// GM 运维操作的统一鉴权：调用者必须持 <see cref="ScriptPermissionFlags.GmOps"/>。
    /// 这是本 Grain 从"零鉴权、全靠调用方自觉"改造后的硬约束。
    /// </summary>
    private async Task AssertGmAsync(long gmId, uint required = GmOpsFlag)
    {
        var caller = await LoadOperatorAsync(gmId);
        if ((caller.Flags & required) != required)
        {
            _logger.LogWarning("GM 操作被拒绝。GmId={GmId}, 需要位={Required}, 实际={Actual}", gmId, required, caller.Flags);
            throw new InvalidOperationException($"GM 权限不足：需要 {required}。");
        }
    }

    private async Task<GmScriptGrantState> LoadOperatorAsync(long operatorId)
    {
        await EnsureLoadedAsync();
        return _authority.State.Operators.TryGetValue(operatorId, out var s) ? s : new GmScriptGrantState();
    }

    /// <summary>Orleans 会在属性访问前自动加载，但显式调用可保证首次访问的时序确定。</summary>
    private async Task EnsureLoadedAsync()
    {
        EnsureStateCollections();

        if (!_authority.RecordExists && _authority.State.Operators.Count == 0)
        {
            await _authority.ReadStateAsync();
            EnsureStateCollections();
        }
    }

    /// <summary>
    /// 补齐热层状态里的集合字段。
    /// <para>
    /// <c>ViolationCounters</c> 等成员是后加的：Redis 里已有的旧记录反序列化后这些字段为 null，
    /// 直接访问会在成功回写路径上抛 NullReferenceException（/gm gold 执行成功、
    /// <c>ResetViolationCountersAsync</c> 清计数时命中过）。统一在这里初始化一次。
    /// </para>
    /// </summary>
    private void EnsureStateCollections()
    {
        if (_authority.State is null)
            _authority.State = new GmScriptAuthorityState();

        _authority.State.Operators ??= new();
        _authority.State.Passports ??= new();
        _authority.State.AuditLog ??= new();
        _authority.State.ViolationCounters ??= new();
        _authority.State.PassportGmCache ??= new();
        _authority.State.Bans ??= new();
        _authority.State.ChatRateLimits ??= new();
    }

    private async Task<GmOperationResult> DenyAsync(
        string operationId, long callerId, string operation, long target, string message)
    {
        await RecordAuditLogAsync(new GmAuditEntry
        {
            OperationId = operationId,
            GmId = callerId,
            OperationType = operation,
            TargetCharacterId = target,
            Details = $"拒绝：{message}",
        });
        _logger.LogWarning("GM 授权操作被拒绝。Operation={Operation}, Caller={Caller}, Target={Target}, Message={Message}",
            operation, callerId, target, message);
        return new GmOperationResult { Success = false, ErrorMessage = message, OperationId = operationId };
    }

    /// <summary>
    /// 写权威层（SQLServer）。顺序固定"先表后热层"：表写失败就不刷新热层，
    /// 以免出现"热层已生效但重启后消失"的假象。
    /// </summary>
    private async Task PersistGrantAsync(
        long operatorId, string passportId, uint flags, long callerId,
        DateTime grantedAtUtc, DateTime expiresAtUtc, string? reason, DateTime? revokedAtUtc)
    {
        if (_grantContext == null) return;

        bool toPassport = !string.IsNullOrWhiteSpace(passportId);

        try
        {
            var existing = toPassport
                ? await _grantContext.QueryFirstOrDefaultAsync(e => e.PassportId == passportId, true)
                : await _grantContext.QueryFirstOrDefaultAsync(
                    e => e.OperatorCharacterId == operatorId && (e.PassportId == null || e.PassportId == ""), true);

            if (existing == null)
            {
                await _grantContext.AddAsync(new GmScriptGrantEntity
                {
                    OperatorCharacterId = toPassport ? 0 : operatorId,
                    PassportId = toPassport ? passportId : string.Empty,
                    Flags = flags,
                    GrantedBy = callerId,
                    GrantedAtUtc = grantedAtUtc,
                    ExpiresAtUtc = expiresAtUtc,
                    RevokedAtUtc = revokedAtUtc,
                    Reason = reason ?? string.Empty,
                });
                return;
            }

            existing.Flags = flags;
            existing.GrantedBy = callerId;
            existing.GrantedAtUtc = grantedAtUtc;
            existing.ExpiresAtUtc = expiresAtUtc;
            existing.RevokedAtUtc = revokedAtUtc;
            existing.Reason = reason ?? string.Empty;
            await _grantContext.UpdateAsync(existing, existing.Id);
        }
        catch (Exception ex) when (toPassport)
        {
            // 通行证级授权：权威层列缺失（未执行 gm_script_grant.sql）或库暂不可达时，
            // 热层写入仍然有效，先让功能可用；但重启后可能丢失，因此必须以 Warning 明示。
            _logger.LogWarning(ex,
                "通行证脚本授权权威层写入失败（热层已生效，重启后可能丢失）。Passport={Passport}；" +
                "请确认已执行 scripts/sql/gm_script_grant.sql（含 passport_id 列）。",
                MaskPassport(passportId));
        }
    }
}
