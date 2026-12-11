using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Horizon.Game.Message.Network;
using Horizon.Game.Message.Security;
using Horizon.Orleans.Interface.World;
using Horizon.Planet;
using Horizon.Planet.Content;
using MemoryPack;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.Runtime;

namespace Horizon.Orleans.Grains.World;

/// <summary>
/// 一个区域的权威内容状态（Orleans 持久化 → Redis <c>GameStore</c>）。
/// </summary>
[MemoryPackable]
[GenerateSerializer]
public partial class PcgRegionAuthorityState
{
    [MemoryPackOrder(0)]
    [Id(0)]
    public long RegionId { get; set; }

    /// <summary>当前修订；0 = 从未提交过。</summary>
    [MemoryPackOrder(1)]
    [Id(1)]
    public int Revision { get; set; }

    /// <summary>当前内容哈希（<c>PcgRegionDoc.ContentHash</c>）。</summary>
    [MemoryPackOrder(2)]
    [Id(2)]
    public string ContentHash { get; set; } = string.Empty;

    /// <summary>当前文档的 BaseHash（用于链式审计；等于上一版 ContentHash）。</summary>
    [MemoryPackOrder(3)]
    [Id(3)]
    public string BaseHash { get; set; } = string.Empty;

    /// <summary>文档 JSON 全文。</summary>
    [MemoryPackOrder(4)]
    [Id(4)]
    public string Document { get; set; } = string.Empty;

    [MemoryPackOrder(5)]
    [Id(5)]
    public long OperatorCharacterId { get; set; }

    [MemoryPackOrder(6)]
    [Id(6)]
    public long UpdatedAtUnixMs { get; set; }

    [MemoryPackOrder(7)]
    [Id(7)]
    public string Signature { get; set; } = string.Empty;

    [MemoryPackOrder(8)]
    [Id(8)]
    public string SignatureKeyId { get; set; } = string.Empty;

    /// <summary>这一版算出的生态刷怪锚点。</summary>
    [MemoryPackOrder(9)]
    [Id(9)]
    public PcgEcologyAnchorDto[] EcologyAnchors { get; set; } = Array.Empty<PcgEcologyAnchorDto>();

    /// <summary>生态栅格摘要。</summary>
    [MemoryPackOrder(10)]
    [Id(10)]
    public string EcologySummary { get; set; } = string.Empty;

    /// <summary>这一版算出的 POI 权威锚点（已映射到 DS 世界坐标系）。</summary>
    [MemoryPackOrder(11)]
    [Id(11)]
    public PcgPoiAnchorDto[] PoiAnchors { get; set; } = Array.Empty<PcgPoiAnchorDto>();

    /// <summary>POI 摘要。</summary>
    [MemoryPackOrder(12)]
    [Id(12)]
    public string PoiSummary { get; set; } = string.Empty;
}

/// <summary>区域内容清单状态（全局单例）。</summary>
[MemoryPackable]
[GenerateSerializer]
public partial class PcgWorldIndexState
{
    [MemoryPackOrder(0)]
    [Id(0)]
    public List<PcgRegionIndexEntry> Regions { get; set; } = new List<PcgRegionIndexEntry>();
}

/// <summary>
/// 区域内容的权威持有者。见 <see cref="IPcgRegionDocGrain"/> 的注解。
/// </summary>
public sealed class PcgRegionDocGrain : Grain, IPcgRegionDocGrain
{
    /// <summary>编辑租约时长：足够画一片山，又不至于占着一整天。</summary>
    private static readonly long LeaseDurationMs = (long)TimeSpan.FromMinutes(10).TotalMilliseconds;

    private readonly ILogger<PcgRegionDocGrain> _logger;
    private readonly IPersistentState<PcgRegionAuthorityState> _state;
    private readonly IGrainFactory _grainFactory;
    private readonly PcgSceneOptions? _sceneOptions;
    private readonly PcgRegionOptions? _regionOptions;
    private readonly IPlanetGroundSource? _groundSource;
    private readonly PcgRegionHistoryStore? _history;

    private string? _signingKeyPem;
    private bool _signingKeyResolved;

    private long _leaseOwner;
    private long _leaseExpiresUnixMs;
    private string _leaseName = string.Empty;

    public PcgRegionDocGrain(
        ILogger<PcgRegionDocGrain> logger,
        [PersistentState("pcgregion", "GameStore")] IPersistentState<PcgRegionAuthorityState> state,
        IGrainFactory grainFactory,
        PcgSceneOptions? sceneOptions = null,
        PcgRegionOptions? regionOptions = null,
        IPlanetGroundSource? groundSource = null,
        PcgRegionHistoryStore? history = null)
    {
        _logger = logger;
        _state = state;
        _grainFactory = grainFactory;
        _sceneOptions = sceneOptions;
        _regionOptions = regionOptions;
        _groundSource = groundSource;
        _history = history;
    }

    private long? _regionId;

    /// <summary>
    /// 区域键。优先取 Grain 的主键；直接 new 出来做规则测试时没有运行时身份，
    /// 就退回状态里记录的那个（<see cref="BeginEditAsync"/> 会把它补上）。
    /// </summary>
    private long RegionId
    {
        get
        {
            if (_regionId.HasValue)
                return _regionId.Value;

            // 状态里已经记过就以它为准：生产路径下它由 BeginEdit 补上；
            // 规则测试直接 new Grain 时没有运行时身份，碰 GrainId 会抛。
            if (_state.State.RegionId != 0)
            {
                _regionId = _state.State.RegionId;
                return _regionId.Value;
            }

            try
            {
                _regionId = this.GetPrimaryKeyLong();
            }
            catch (Exception)
            {
                _regionId = 0;
            }

            return _regionId.Value;
        }
    }

    /// <inheritdoc />
    public async Task<PcgRegionEditLease> BeginEditAsync(
        long regionId, long operatorCharacterId, string holderName, string? passportId = null)
    {
        long key;

        try
        {
            key = this.GetPrimaryKeyLong();
        }
        catch (Exception)
        {
            // 直接 new 出来做规则测试：没有运行时身份，用状态里记录的键。
            key = _state.State.RegionId;
        }

        if (key != 0 && regionId != key)
            return Denied("区域键不匹配。");

        _regionId = regionId;

        if (_state.State.RegionId == 0)
            _state.State.RegionId = regionId;

        if (operatorCharacterId <= 0)
            return Denied("身份无效：开始编辑必须带已验签的操作者。");

        string? permissionError = await CheckPermissionAsync(operatorCharacterId, passportId);
        if (permissionError != null)
            return Denied(permissionError);

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (_leaseOwner != 0 && _leaseOwner != operatorCharacterId && now < _leaseExpiresUnixMs)
        {
            _logger.LogInformation("区域编辑租约被占用。Region={Region} Holder={Holder} Requester={Requester}",
                RegionId, _leaseOwner, operatorCharacterId);

            return new PcgRegionEditLease
            {
                Granted = false,
                RegionId = RegionId,
                Revision = _state.State.Revision,
                ContentHash = _state.State.ContentHash ?? string.Empty,
                HolderCharacterId = _leaseOwner,
                ExpiresAtUnixMs = _leaseExpiresUnixMs,
                Message = $"该区域正由角色 {_leaseOwner}（{_leaseName}）编辑，剩余 " +
                          $"{Math.Max(0, (_leaseExpiresUnixMs - now) / 1000)} 秒。",
            };
        }

        _leaseOwner = operatorCharacterId;
        _leaseName = string.IsNullOrWhiteSpace(holderName) ? "GM" : holderName.Trim();
        _leaseExpiresUnixMs = now + LeaseDurationMs;

        // 首次编辑给一份空基线：客户端在它上面加算子/图层，Revision=1、BaseHash 为空。
        string document;
        if (_state.State.Revision <= 0 || string.IsNullOrEmpty(_state.State.Document))
        {
            var empty = PcgRegionDoc.Empty(RegionId, 1);
            empty.Seal();
            document = empty.ToJson();
        }
        else
        {
            document = _state.State.Document;
        }

        return new PcgRegionEditLease
        {
            Granted = true,
            RegionId = RegionId,
            Revision = _state.State.Revision,
            ContentHash = _state.State.ContentHash ?? string.Empty,
            Document = document,
            ExpiresAtUnixMs = _leaseExpiresUnixMs,
            HolderCharacterId = operatorCharacterId,
            Message = "编辑租约已获取（10 分钟，可重复获取续期）。",
        };
    }

    /// <inheritdoc />
    public async Task<PcgRegionVerdict> CommitAsync(PcgRegionCommit commit)
    {
        if (commit is null)
            return Reject(ScriptRejectReason.InvalidArgument, "请求为空。");

        if (commit.RegionId != RegionId)
            return Reject(ScriptRejectReason.InvalidArgument, "区域键不匹配。");

        if (commit.OperatorCharacterId <= 0)
            return Reject(ScriptRejectReason.InsufficientPermission, "身份无效：提交必须带已验签的操作者。");

        string document = commit.Document ?? string.Empty;
        if (document.Length == 0)
            return Reject(ScriptRejectReason.InvalidArgument, "区域文档是空的。");

        int bytes = Encoding.UTF8.GetByteCount(document);
        if (bytes > PcgRegionLimits.MaxDocumentBytes)
        {
            return Reject(ScriptRejectReason.PayloadTooLarge,
                $"区域文档 {bytes} 字节，超过上限 {PcgRegionLimits.MaxDocumentBytes}。" +
                "请减少地形算子/城市/多边形，或把细节交给图层参数。");
        }

        string? permissionError = await CheckPermissionAsync(commit.OperatorCharacterId, commit.PassportId);
        if (permissionError != null)
            return Reject(ScriptRejectReason.InsufficientPermission, permissionError);

        if (!PcgRegionDocJson.TryParse(document, out PcgRegionDoc doc, out string parseError))
            return Reject(ScriptRejectReason.InvalidArgument, parseError);

        if (doc.RegionId != RegionId)
            return Reject(ScriptRejectReason.InvalidArgument,
                $"文档里的 RegionId={doc.RegionId} 与本区域 {RegionId} 不一致。");

        int current = _state.State.Revision;

        if (commit.BaseRevision != current)
        {
            return new PcgRegionVerdict
            {
                Allowed = false,
                Reason = ScriptRejectReason.StaleRevision,
                Revision = current,
                Message = $"手上的版本是 #{commit.BaseRevision}，服务器当前是 #{current}。先同步再提交。",
            };
        }

        if (doc.Revision != current + 1)
        {
            return Reject(ScriptRejectReason.InvalidArgument,
                $"文档里的 Revision 是 #{doc.Revision}，按服务器当前 #{current} 这次应当是 #{current + 1}。");
        }

        // 链式：BaseHash 必须等于上一版内容哈希，否则就是"拿旧文档配新修订"重放。
        string expectedBase = current <= 0 ? string.Empty : _state.State.ContentHash ?? string.Empty;
        if (!string.Equals(doc.BaseHash ?? string.Empty, expectedBase, StringComparison.OrdinalIgnoreCase))
        {
            return Reject(ScriptRejectReason.StaleRevision,
                $"文档的 BaseHash 不是当前版本（应为 {(expectedBase.Length == 0 ? "空" : expectedBase[..Math.Min(16, expectedBase.Length)] + "…")}）。");
        }

        if (!doc.VerifyContentHash(out string hashError))
            return Reject(ScriptRejectReason.InvalidArgument, hashError);

        if (!string.Equals(commit.ContentHash ?? string.Empty, doc.ContentHash, StringComparison.OrdinalIgnoreCase))
        {
            return Reject(ScriptRejectReason.InvalidArgument,
                "提交里带的内容哈希与文档实际内容不一致（提交包可能被改过）。");
        }

        List<string> errors = doc.Validate();
        if (errors.Count > 0)
        {
            string detail = string.Join("；", errors.Take(6));
            if (errors.Count > 6) detail += $"；……共 {errors.Count} 条";
            return Reject(ScriptRejectReason.InvalidArgument, "区域文档未通过校验：" + detail);
        }

        string? graphError = CheckGraphWhitelist(doc);
        if (graphError != null)
            return Reject(ScriptRejectReason.InvalidArgument, graphError);

        string? signingKey = ResolveSigningKeyPem();
        if (string.IsNullOrWhiteSpace(signingKey))
        {
            _logger.LogError("区域文档无法受理：未配置签名私钥。Region={Region}", RegionId);
            return Reject(ScriptRejectReason.Internal,
                "服务器未配置 PCG 场景签名私钥（fail-closed）：请设置 PcgScene:SigningKeyPem、" +
                "PcgScene:SigningKeyFile 或环境变量 HUNDUN_PCG_SIGNING_KEY_FILE。");
        }

        if (!PcgRegionSignature.TrySign(signingKey, doc.Revision, doc.ContentHash, document,
                out string signature, out string signError))
        {
            _logger.LogError("区域文档签名失败。Region={Region} Error={Error}", RegionId, signError);
            return Reject(ScriptRejectReason.Internal, signError);
        }

        PcgRegionSignature.TryKeyIdFromPrivateKey(signingKey, out string keyId);

        // 配额闸（M5）：放在"全部校验都过了、状态还没写"这一步之后。
        // 顺序很关键——先校验后扣额，才能让"文档写错了被拒"不消耗今天的额度；
        // 反过来把配额放最前面，GM 手抖 3 次就把当天次数用完了，而世界一点没变。
        string? quotaError = await TryConsumeCommitQuotaAsync(commit.OperatorCharacterId, bytes);
        if (quotaError != null)
            return Reject(ScriptRejectReason.QuotaExhausted, quotaError);

        _state.State.RegionId = RegionId;
        _state.State.Revision = doc.Revision;
        _state.State.ContentHash = doc.ContentHash;
        _state.State.BaseHash = doc.BaseHash ?? string.Empty;
        _state.State.Document = document;
        _state.State.OperatorCharacterId = commit.OperatorCharacterId;
        _state.State.UpdatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _state.State.Signature = signature;
        _state.State.SignatureKeyId = keyId;

        // 生态栅格与锚点：算失败只记日志，绝不让一次提交因为"刷怪算不出来"被拒。
        // 先算再写，锚点与文档在同一笔持久化里落库。
        var ecology = BuildEcology(doc);
        _state.State.EcologyAnchors = ecology.Anchors;
        _state.State.EcologySummary = ecology.Summary;

        // POI 权威锚点：与生态同一纪律（算失败只记日志，不挡提交），同一笔持久化落库。
        var pois = BuildPois(doc);
        _state.State.PoiAnchors = pois.Anchors;
        _state.State.PoiSummary = pois.Summary;

        await _state.WriteStateAsync();

        // 提交成功即释放租约（内容已落库，继续占着只会挡住别人）。
        _leaseOwner = 0;
        _leaseExpiresUnixMs = 0;
        _leaseName = string.Empty;

        _logger.LogInformation(
            "区域文档已受理。Region={Region} Revision={Revision} Operator={Operator} Bytes={Bytes} " +
            "Ops={Ops} Layers={Layers} Cities={Cities} KeyId={KeyId}",
            RegionId, doc.Revision, commit.OperatorCharacterId, bytes,
            doc.Terrain?.Ops?.Length ?? 0, doc.Layers?.Length ?? 0, doc.Cities?.Length ?? 0, keyId);

        await RecordAuditAsync(new GmAuditEntry
        {
            OperationId = Guid.NewGuid().ToString("N"),
            GmId = commit.OperatorCharacterId,
            TargetCharacterId = commit.OperatorCharacterId,
            OperationType = "Script.WorldPcgRegion",
            Details = $"受理：区域 {RegionId} #{doc.Revision} {bytes}B " +
                      $"算子 {doc.Terrain?.Ops?.Length ?? 0} 图层 {doc.Layers?.Length ?? 0} " +
                      $"城市 {doc.Cities?.Length ?? 0} 哈希 {Shorten(doc.ContentHash)} 签名钥 {Shorten(keyId)}",
        });

        await UpdateIndexAsync(bytes, doc.Revision, doc.ContentHash);

        // 历史是"运营后悔药"：写失败只记日志，绝不让已经受理的一版因为历史表不可用而回滚。
        if (_history != null)
        {
            await _history.AppendAsync(new PcgRegionHistoryStore.Entry
            {
                RegionId = RegionId,
                Revision = doc.Revision,
                ContentHash = doc.ContentHash ?? string.Empty,
                BaseHash = doc.BaseHash ?? string.Empty,
                Document = document,
                OperatorCharacterId = commit.OperatorCharacterId,
                Note = doc.Note ?? string.Empty,
                DocumentBytes = bytes,
            });
        }

        return new PcgRegionVerdict
        {
            Allowed = true,
            Reason = ScriptRejectReason.None,
            Revision = doc.Revision,
            ContentHash = doc.ContentHash,
            Signature = signature,
            SignatureKeyId = keyId,
            EcologyAnchors = ecology.Anchors,
            EcologySummary = ecology.Summary,
            PoiSummary = pois.Summary,
            PoiAnchors = pois.Anchors,
            Message = $"已受理区域 {RegionId} 第 #{doc.Revision} 版。",
        };
    }

    /// <inheritdoc />
    public Task CancelEditAsync(long regionId, long operatorCharacterId)
    {
        if (regionId == RegionId && _leaseOwner == operatorCharacterId)
        {
            _leaseOwner = 0;
            _leaseExpiresUnixMs = 0;
            _leaseName = string.Empty;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task<PcgRegionVerdict> RollbackAsync(long regionId, int targetRevision,
                                                     long operatorCharacterId, string note, string? passportId = null)
    {
        if (regionId != RegionId)
            return Reject(ScriptRejectReason.InvalidArgument, "区域键不匹配。");

        if (_history == null)
        {
            return Reject(ScriptRejectReason.Disabled,
                "历史回滚未启用（服务器未配置 PcgRegion:HistoryConnectionString）。");
        }

        int current = _state.State.Revision;

        if (targetRevision <= 0 || targetRevision > current)
        {
            return Reject(ScriptRejectReason.InvalidArgument,
                $"目标修订 #{targetRevision} 不在 1..{current} 的范围内。");
        }

        if (targetRevision == current)
            return Reject(ScriptRejectReason.InvalidArgument, $"#{targetRevision} 已经是当前版本。");

        var entry = await _history.GetAsync(RegionId, targetRevision);

        if (entry == null)
        {
            return Reject(ScriptRejectReason.InvalidArgument,
                $"找不到区域 {RegionId} 第 #{targetRevision} 版历史（可能已超出保留窗口 " +
                $"{PcgRegionHistoryStore.KeepPerRegion} 版）。");
        }

        if (!PcgRegionDocJson.TryParse(entry.Document, out PcgRegionDoc doc, out string parseError))
            return Reject(ScriptRejectReason.Internal, "历史文档无法解析：" + parseError);

        // 回滚不是"把修订号退回去"：它是以旧内容生成一个**新**修订，
        // 这样所有客户端仍然只认"版本在往前走"，落在后面的客户端不会以为是旧包丢掉。
        doc.RegionId = RegionId;
        doc.Revision = current + 1;
        doc.BaseHash = _state.State.ContentHash ?? string.Empty;
        doc.OperatorCharacterId = operatorCharacterId;
        doc.IssuedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        doc.Note = string.IsNullOrWhiteSpace(note) ? $"rollback #{targetRevision}" : note;
        doc.Seal();

        string json = doc.ToJson();

        _logger.LogInformation(
            "区域回滚已受理。Region={Region} From=#{From} To=#{To} Operator={Operator}",
            RegionId, current, targetRevision, operatorCharacterId);

        return await CommitAsync(new PcgRegionCommit
        {
            RegionId = RegionId,
            OperatorCharacterId = operatorCharacterId,
            PassportId = passportId ?? string.Empty,
            BaseRevision = current,
            Document = json,
            ContentHash = doc.ContentHash,
        });
    }

    /// <inheritdoc />
    public async Task<int[]> ListHistoryAsync(long regionId, int limit)
    {
        if (_history == null || regionId != RegionId)
            return Array.Empty<int>();

        return await _history.ListRevisionsAsync(RegionId, limit <= 0 ? 20 : limit);
    }

    /// <inheritdoc />
    public async Task<PcgRegionAudit> ListAuditAsync(
        long regionId, long operatorCharacterId, int limit, string? passportId = null)
    {
        if (regionId != RegionId || regionId <= 0)
        {
            return new PcgRegionAudit
            {
                Allowed = false,
                RegionId = regionId,
                Message = "RegionId 与当前区域不符。",
                Reason = ScriptRejectReason.InvalidArgument,
            };
        }

        // 审计带的是别人的操作记录，按"能改这片地"的权限位来发，不能谁都能问。
        string? permissionError = await CheckPermissionAsync(operatorCharacterId, passportId);
        if (permissionError != null)
        {
            return new PcgRegionAudit
            {
                Allowed = false,
                RegionId = regionId,
                Message = permissionError,
                Reason = ScriptRejectReason.InsufficientPermission,
            };
        }

        if (_history == null)
        {
            return new PcgRegionAudit
            {
                Allowed = false,
                RegionId = regionId,
                Message = "历史未启用（服务器未配置 PcgRegion:HistoryConnectionString）。",
                Reason = ScriptRejectReason.Disabled,
            };
        }

        var rows = await _history.ListAuditAsync(RegionId, limit <= 0 ? 20 : Math.Min(limit, PcgRegionHistoryStore.KeepPerRegion));

        var entries = new PcgRegionAuditEntry[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            entries[i] = new PcgRegionAuditEntry
            {
                RegionId = rows[i].RegionId,
                Revision = rows[i].Revision,
                CreatedAtUnixMs = new DateTimeOffset(DateTime.SpecifyKind(rows[i].CreatedAtUtc, DateTimeKind.Utc))
                    .ToUnixTimeMilliseconds(),
                OperatorCharacterId = rows[i].OperatorCharacterId,
                DocumentBytes = rows[i].DocumentBytes,
                ContentHash = rows[i].ContentHash ?? string.Empty,
                Note = rows[i].Note ?? string.Empty,
            };
        }

        return new PcgRegionAudit
        {
            Allowed = true,
            RegionId = RegionId,
            Entries = entries,
            Message = $"区域 {RegionId} 最近 {entries.Length} 版审计。",
        };
    }

    /// <inheritdoc />
    public Task<PcgRegionSnapshot> GetCurrentAsync()
    {
        var state = _state.State;

        return Task.FromResult(new PcgRegionSnapshot
        {
            HasDocument = !string.IsNullOrEmpty(state.Document),
            RegionId = RegionId,
            Revision = state.Revision,
            ContentHash = state.ContentHash ?? string.Empty,
            BaseHash = state.BaseHash ?? string.Empty,
            Document = state.Document ?? string.Empty,
            OperatorCharacterId = state.OperatorCharacterId,
            UpdatedAtUnixMs = state.UpdatedAtUnixMs,
            Signature = state.Signature ?? string.Empty,
            SignatureKeyId = state.SignatureKeyId ?? string.Empty,
        });
    }

    /// <inheritdoc />
    public Task<PcgRegionEcology> GetEcologyAsync()
    {
        var state = _state.State;

        return Task.FromResult(new PcgRegionEcology
        {
            HasDocument = !string.IsNullOrEmpty(state.Document),
            RegionId = RegionId,
            Revision = state.Revision,
            Anchors = state.EcologyAnchors ?? Array.Empty<PcgEcologyAnchorDto>(),
            Summary = state.EcologySummary ?? string.Empty,
        });
    }

    /// <inheritdoc />
    public Task<PcgRegionPois> GetPoisAsync()
    {
        var state = _state.State;

        return Task.FromResult(new PcgRegionPois
        {
            HasDocument = !string.IsNullOrEmpty(state.Document),
            RegionId = RegionId,
            Revision = state.Revision,
            Anchors = state.PoiAnchors ?? Array.Empty<PcgPoiAnchorDto>(),
            Summary = state.PoiSummary ?? string.Empty,
        });
    }

    // ───────────────────────── 内部 ─────────────────────────
    private PcgRegionEditLease Denied(string message) => new PcgRegionEditLease
    {
        Granted = false,
        RegionId = RegionId,
        Revision = _state.State.Revision,
        ContentHash = _state.State.ContentHash ?? string.Empty,
        Message = message,
    };

    private static PcgRegionVerdict Reject(ScriptRejectReason reason, string message) => new PcgRegionVerdict
    {
        Allowed = false,
        Reason = reason,
        Message = message,
    };

    /// <summary>
    /// 用"基场 + 区域覆盖层"算一张生态栅格，再按群系挑刷怪锚点。
    /// </summary>
    /// <remarks>
    /// 服务端不需要渲染，但需要与客户端<b>同一套采样</b>：基场走 <see cref="IPlanetGroundSource"/>，
    /// 编辑量走 <see cref="HeightOverlay"/>，群系判定走 <see cref="PlanetBiome"/>。
    /// 三段都是共享库里的代码，所以"GM 改完，刷怪点跟着变"不是另一套近似。
    /// </remarks>
    private (PcgEcologyAnchorDto[] Anchors, string Summary) BuildEcology(PcgRegionDoc doc)
    {
        if (_regionOptions is null || !_regionOptions.EcologyEnabled)
            return (Array.Empty<PcgEcologyAnchorDto>(), "生态：未启用");

        if (_groundSource is null)
            return (Array.Empty<PcgEcologyAnchorDto>(), "生态：未挂地面来源（Planet:DemRoot 未配置）");

        try
        {
            RegionKey key = RegionKey.FromId(doc.RegionId);
            var frame = RegionFrame.Build(key);
            var overlay = new HeightOverlay(key);
            overlay.Update(doc.Terrain);

            double? Elevation(PlanetVector3 global)
            {
                if (!_groundSource.TryGetGroundElevationCm(in global, out double baseCm))
                    return null;

                double length = global.Length;

                if (!double.IsFinite(length) || length <= 1e-300)
                    return null;

                PlanetVector3 unit = global / length;
                return baseCm + overlay.DeltaCm(in unit, baseCm);
            }

            var options = new EcologyPlanOptions
            {
                GridCells = _regionOptions.EcologyGridCells,
                MaxAnchors = _regionOptions.EcologyMaxAnchors,
                MoistureSeed = PlanetScatter.DefaultSeed,
            };

            var tile = EcologyPlanner.Build(frame, doc.Biome, Elevation, options);
            var templates = ParseTemplateMap(_regionOptions.EcologyTemplates);

            var anchors = new PcgEcologyAnchorDto[tile.Anchors.Length];
            int mapped = 0;

            for (int i = 0; i < tile.Anchors.Length; i++)
            {
                var anchor = tile.Anchors[i];
                templates.TryGetValue(anchor.Biome, out int templateId);

                bool hasTemplate = templateId > 0;
                bool hasMap = _regionOptions.EcologyMapEnabled && hasTemplate;

                anchors[i] = new PcgEcologyAnchorDto
                {
                    EastM = anchor.EastM,
                    SouthM = anchor.SouthM,
                    ElevationM = anchor.ElevationM,
                    Biome = anchor.Biome,
                    Weight = anchor.Weight,
                    TemplateId = hasTemplate ? templateId : 0,
                    Mapped = hasMap,
                    WorldX = _regionOptions.EcologyMapOriginX + anchor.EastM,
                    WorldY = _regionOptions.EcologyMapOriginY + anchor.SouthM,
                    WorldZ = anchor.ElevationM,
                };

                if (hasMap)
                    mapped++;
            }

            string summary = tile.Describe() +
                             (mapped > 0
                                 ? $"；可下发 {mapped} 个（已映射到 DS 世界）"
                                 : "；未映射/未配模板，不下发刷怪");

            return (anchors, summary);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "生态栅格计算失败（提交仍已受理）。Region={Region}", doc.RegionId);
            return (Array.Empty<PcgEcologyAnchorDto>(), "生态：计算失败，见服务端日志");
        }
    }

    /// <summary>
    /// 从已验签文档提取 POI 权威锚点，并映射到 DS 世界坐标。
    /// <para>
    /// 取顶层 <c>doc.Pois</c> 与各城市 <c>CityPlan.Pois</c> 的并集——城市被 GM 挪动时，
    /// 挂在城市下的 POI 跟着走，这正是"传送点/NPC 跟着城市走"的来源。
    /// 坐标映射与生态共用 <see cref="PcgRegionOptions.EcologyMapOriginX"/> 等配置，
    /// 让两类锚点落在同一个 DS 世界坐标系。
    /// </para>
    /// </summary>
    private (PcgPoiAnchorDto[] Anchors, string Summary) BuildPois(PcgRegionDoc doc)
    {
        if (_regionOptions is null || !_regionOptions.PoiEnabled)
            return (Array.Empty<PcgPoiAnchorDto>(), "POI：未启用");

        // 没有坐标映射就下发等于把区域局部坐标当成世界坐标，玩家会被传到原点附近。
        // 与生态同一判据：映射没配，宁可不下发，也要在摘要里说清楚。
        if (!_regionOptions.EcologyMapEnabled)
            return (Array.Empty<PcgPoiAnchorDto>(), "POI：未映射（EcologyMapEnabled=false），不下发");

        try
        {
            var templates = ParsePoiTemplateMap(_regionOptions.PoiTemplates);
            var byId = new Dictionary<string, PcgPoiAnchorDto>(StringComparer.Ordinal);
            int seen = 0, unmappedKind = 0;

            void Collect(PoiAnchor[]? pois)
            {
                if (pois is null) return;

                for (int i = 0; i < pois.Length; i++)
                {
                    var poi = pois[i];
                    if (poi is null || string.IsNullOrWhiteSpace(poi.Id))
                        continue;

                    seen++;
                    var pos = poi.Position;
                    if (!pos.IsFinite)
                        continue;

                    string kind = poi.Kind ?? string.Empty;
                    bool needsTemplate = !IsCoordinateOnlyKind(kind);
                    int templateId = 0;

                    if (needsTemplate && !string.IsNullOrEmpty(poi.TemplateKey))
                        templates.TryGetValue(poi.TemplateKey, out templateId);

                    if (needsTemplate && templateId <= 0)
                        unmappedKind++;   // NPC 类没配模板：坐标仍下发（传送不受影响），只是不生成实体

                    var dto = new PcgPoiAnchorDto
                    {
                        Id = poi.Id,
                        Kind = kind,
                        TemplateKey = poi.TemplateKey ?? string.Empty,
                        TemplateId = templateId,
                        Mapped = true,
                        // RegionVec3: X=东 / Y=上 / Z=南；DS 世界 Z-up: X=东 / Y=南 / Z=上。
                        WorldX = _regionOptions.EcologyMapOriginX + pos.X,
                        WorldY = _regionOptions.EcologyMapOriginY + pos.Z,
                        WorldZ = pos.Y,
                        RadiusM = poi.RadiusM,
                    };

                    // 顶层与城市内 Id 可能撞车（校验器只各自去重）；后者覆盖前者，保证 PoiTag 唯一。
                    byId[dto.Id] = dto;
                }
            }

            Collect(doc.Pois);
            var cities = doc.Cities;
            if (cities is not null)
            {
                for (int c = 0; c < cities.Length; c++)
                    Collect(cities[c]?.Pois);
            }

            var anchors = byId.Values.ToArray();
            string summary = $"POI {seen} 个（去重后 {anchors.Length}）" +
                             (unmappedKind > 0 ? $"；{unmappedKind} 个未配模板（不生成实体）" : string.Empty) +
                             "；已映射到 DS 世界";

            return (anchors, summary);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "POI 锚点提取失败（提交仍已受理）。Region={Region}", doc.RegionId);
            return (Array.Empty<PcgPoiAnchorDto>(), "POI：计算失败，见服务端日志");
        }
    }

    /// <summary>这些类别只要坐标就够了，不需要 NPC 模板。</summary>
    private static bool IsCoordinateOnlyKind(string kind) =>
        string.Equals(kind, "teleport", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(kind, "gate", StringComparison.OrdinalIgnoreCase);

    /// <summary>POI 模板键 → NPC 模板 id（templateKey:templateId，键可含冒号，取最后一段为 id）。</summary>
    private static Dictionary<string, int> ParsePoiTemplateMap(string[]? entries)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (entries is null) return map;

        for (int i = 0; i < entries.Length; i++)
        {
            string entry = entries[i];
            if (string.IsNullOrWhiteSpace(entry)) continue;

            int colon = entry.LastIndexOf(':');
            if (colon <= 0 || colon == entry.Length - 1) continue;

            string key = entry.Substring(0, colon).Trim();
            if (key.Length == 0 || !int.TryParse(entry.Substring(colon + 1).Trim(), out int id) || id <= 0)
                continue;

            map[key] = id;
        }

        return map;
    }

    private static Dictionary<int, int> ParseTemplateMap(string[] entries)
    {
        var map = new Dictionary<int, int>();

        if (entries is null)
            return map;

        for (int i = 0; i < entries.Length; i++)
        {
            string entry = entries[i];

            if (string.IsNullOrWhiteSpace(entry))
                continue;

            string[] parts = entry.Split(':');

            if (parts.Length != 2)
                continue;

            if (int.TryParse(parts[0].Trim(), out int biome) &&
                int.TryParse(parts[1].Trim(), out int template) &&
                template > 0)
            {
                map[biome] = template;
            }
        }

        return map;
    }

    /// <summary>图白名单：只校验"id@version 是否登记过"，不做代码级检查。</summary>
    private string? CheckGraphWhitelist(PcgRegionDoc doc)
    {
        var allowed = _regionOptions?.AllowedGraphs;
        if (allowed is null || allowed.Length == 0)
            return null;   // 开发期未配置：不拦（理由见 PcgRegionOptions.AllowedGraphs 的注解）

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < allowed.Length; i++)
        {
            string entry = allowed[i];
            if (!string.IsNullOrWhiteSpace(entry))
                set.Add(entry.Trim());
        }

        var layers = doc.Layers;
        if (layers is not null)
        {
            for (int i = 0; i < layers.Length; i++)
            {
                var layer = layers[i];
                if (layer is null) continue;

                string key = layer.GraphId + "@" + layer.GraphVersion;
                if (!set.Contains(key))
                    return $"图层 '{layer.Id}' 引用了未登记的图 {key}；服务端白名单里没有它。";
            }
        }

        var cities = doc.Cities;
        if (cities is not null)
        {
            for (int i = 0; i < cities.Length; i++)
            {
                var city = cities[i];
                if (city is null || string.IsNullOrEmpty(city.Grammar)) continue;

                string key = city.Grammar + "@" + city.GrammarVersion;
                if (!set.Contains(key))
                    return $"城市 '{city.Id}' 引用了未登记的语法图 {key}；服务端白名单里没有它。";
            }
        }

        return null;
    }

    /// <summary>查操作者（角色级 + 通行证级）是否持 <c>WorldPcg</c>；通过时返回 null。</summary>
    private async Task<string?> CheckPermissionAsync(long operatorCharacterId, string? passportId)
    {
        GmScriptGrantSnapshot? grant;

        try
        {
            grant = await _grainFactory.GetGrain<IGmCommandGrain>(0L)
                                       .GetEffectiveScriptPermissionsAsync(operatorCharacterId, passportId ?? string.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "区域内容提交的授权查询失败。Operator={Operator}", operatorCharacterId);
            return "授权服务暂不可用，未提交。";
        }

        if (grant == null)
        {
            _logger.LogWarning("区域编辑被拒：没有脚本授权记录。Region={Region} Operator={Operator} Passport={Passport}",
                RegionId, operatorCharacterId, passportId);

            return "该角色与通行证都没有脚本授权记录。世界编辑需要 WorldPcg 位：请先在启用了 ScriptedSpawn 的服务端用 " +
                   $"/grant @self 28671 向本人通行证授予（28671 = GameMaster，含 WorldPcg），" +
                   "或用 /grant p:<通行证ID> 28671 指定通行证，或用 /grant <角色ID> 28671 按角色授予。";
        }

        if (grant.IsExpired)
            return "脚本授权已过期：请重新 /grant 授予（可 /grant @self 28671 向本人通行证授予）。";

        if (((ScriptPermissionFlags)grant.Flags & ScriptPermissionFlags.WorldPcg) != ScriptPermissionFlags.WorldPcg)
        {
            _logger.LogWarning("区域编辑被拒：缺少 WorldPcg 位。Region={Region} Operator={Operator} Passport={Passport} Flags={Flags}",
                RegionId, operatorCharacterId, passportId, grant.Flags);

            return $"缺少 WorldPcg 权限位（当前 0x{grant.Flags:X}）。" +
                   "请用 /grant @self 28671（向本人通行证）或 /grant <角色ID> 28671 授予 GameMaster（含 WorldPcg），或单独加上 8192。";
        }

        return null;
    }

    private async Task UpdateIndexAsync(int bytes, int revision, string contentHash)
    {
        try
        {
            await _grainFactory.GetGrain<IPcgWorldIndexGrain>(0L).UpsertAsync(new PcgRegionIndexEntry
            {
                RegionId = RegionId,
                Revision = revision,
                ContentHash = contentHash ?? string.Empty,
                Bytes = bytes,
                UpdatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            });
        }
        catch (Exception ex)
        {
            // 清单落后不会让世界分成两个，只会让"进区先比哈希"多拉一次全量。
            _logger.LogError(ex, "区域清单更新失败（内容已落库）。Region={Region}", RegionId);
        }
    }

    /// <summary>
    /// 消费一次提交配额；返回 <c>null</c> 表示放行，否则是给操作者看的拒绝原因。
    /// </summary>
    /// <remarks>
    /// <b>fail-open</b>：配额 Grain 不可用时不挡提交，只记错误。理由是配额服务的是"防刷"，
    /// 而不是"授权"——真按 fail-closed 走，Orleans 一次分区就会把整个世界编辑功能锁死，
    /// 换来的只是"少刷几次"，代价不对等。
    /// </remarks>
    private async Task<string?> TryConsumeCommitQuotaAsync(long operatorCharacterId, int bytes)
    {
        int commitLimit = _regionOptions?.DailyCommitLimit ?? 0;
        long byteLimit = _regionOptions?.DailyCommitBytes ?? 0;

        if (commitLimit <= 0 && byteLimit <= 0)
            return null;

        if (operatorCharacterId <= 0)
            return null;

        try
        {
            var quota = await _grainFactory.GetGrain<IPcgCommitQuotaGrain>(operatorCharacterId)
                                            .TryConsumeAsync(bytes);

            if (quota == null)
                return null;

            if (!quota.Allowed)
                return quota.Message;

            _logger.LogInformation(
                "[PcgQuota] 提交配额已扣减。Operator={Operator} Region={Region} {Commits}/{Limit} 次 " +
                "{Bytes}/{ByteLimit} 字节",
                operatorCharacterId, RegionId, quota.CommitsToday, quota.CommitLimit,
                quota.BytesToday, quota.ByteLimit);

            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "PCG 提交配额查询失败，本次按放行处理。Operator={Operator}", operatorCharacterId);
            return null;
        }
    }

    private async Task RecordAuditAsync(GmAuditEntry entry)
    {
        try
        {
            await _grainFactory.GetGrain<IGmCommandGrain>(0L).RecordAuditLogAsync(entry);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "区域内容审计写入失败（内容已落库）。Region={Region}", RegionId);
        }
    }

    /// <summary>解析签名私钥：配置 → 环境变量（一次激活只读一次，轮换靠重启 Grain）。</summary>
    private string? ResolveSigningKeyPem()
    {
        if (_signingKeyResolved)
            return _signingKeyPem;

        _signingKeyResolved = true;

        if (!string.IsNullOrWhiteSpace(_sceneOptions?.SigningKeyPem))
            return _signingKeyPem = _sceneOptions!.SigningKeyPem;

        if (!string.IsNullOrWhiteSpace(_sceneOptions?.SigningKeyFile))
            TryReadKeyFile(_sceneOptions!.SigningKeyFile);

        if (_signingKeyPem != null)
            return _signingKeyPem;

        string? keyFileFromEnvironment = Environment.GetEnvironmentVariable("HUNDUN_PCG_SIGNING_KEY_FILE");
        if (!string.IsNullOrWhiteSpace(keyFileFromEnvironment))
            TryReadKeyFile(keyFileFromEnvironment);

        if (_signingKeyPem != null)
            return _signingKeyPem;

        string? fromEnvironment = Environment.GetEnvironmentVariable("HUNDUN_PCG_SIGNING_KEY_PEM");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            _signingKeyPem = fromEnvironment;

        return _signingKeyPem;
    }

    private void TryReadKeyFile(string path)
    {
        try
        {
            if (System.IO.File.Exists(path))
                _signingKeyPem = System.IO.File.ReadAllText(path);
            else
                _logger.LogWarning("PCG 签名私钥文件不存在：{Path}", path);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "读取 PCG 签名私钥文件失败：{Path}", path);
        }
    }

    private static string Shorten(string value) =>
        string.IsNullOrEmpty(value) ? "-" : (value.Length <= 12 ? value : value[..12] + "…");
}

/// <summary>
/// 区域内容清单（全局单例）。只回答"哪些区有过内容、各是第几版"。
/// </summary>
public sealed class PcgWorldIndexGrain : Grain, IPcgWorldIndexGrain
{
    private readonly IPersistentState<PcgWorldIndexState> _state;

    public PcgWorldIndexGrain(
        [PersistentState("pcgworldindex", "GameStore")] IPersistentState<PcgWorldIndexState> state)
    {
        _state = state;
    }

    /// <inheritdoc />
    public Task<PcgWorldRegionManifest> GetManifestAsync()
    {
        var regions = _state.State.Regions ?? new List<PcgRegionIndexEntry>();

        return Task.FromResult(new PcgWorldRegionManifest
        {
            Regions = regions.OrderBy(r => r.RegionId).ToArray(),
            GeneratedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        });
    }

    /// <inheritdoc />
    public async Task UpsertAsync(PcgRegionIndexEntry entry)
    {
        if (entry is null || entry.RegionId <= 0)
            return;

        _state.State.Regions ??= new List<PcgRegionIndexEntry>();

        var regions = _state.State.Regions;
        bool replaced = false;

        for (int i = 0; i < regions.Count; i++)
        {
            if (regions[i].RegionId != entry.RegionId)
                continue;

            regions[i] = entry;
            replaced = true;
            break;
        }

        if (!replaced)
            regions.Add(entry);

        await _state.WriteStateAsync();
    }
}
