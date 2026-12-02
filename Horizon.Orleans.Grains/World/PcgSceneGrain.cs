using System;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface.World;
using MemoryPack;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.Runtime;

namespace Horizon.Orleans.Grains.World;

/// <summary>
/// PCG 场景文档的权威状态（Orleans 持久化 → Redis <c>GameStore</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 存的不只是修订号，还有**文档本体**：广播只送达"当时在线的人"，而晚登录的人必须能补到同一版。
/// 不存文档的话，两拨玩家会站在两个世界里，而谁都没法证明自己那一版是对的。
/// </para>
/// <para>
/// 项目规范：Grain 状态类需同时标注 <c>MemoryPackable</c> 与 <c>MemoryPackOrder</c>。
/// </para>
/// </remarks>
[MemoryPackable]
[GenerateSerializer]
public partial class PcgSceneAuthorityState
{
    /// <summary>当前生效的修订号；0 表示从未推过任何一版。</summary>
    [MemoryPackOrder(0)]
    [Id(0)]
    public int Revision { get; set; }

    /// <summary>这一版的校验和（提交方算的，服务端只做账本记录）。</summary>
    [MemoryPackOrder(1)]
    [Id(1)]
    public string Checksum { get; set; } = string.Empty;

    /// <summary>文档 JSON 全文。</summary>
    [MemoryPackOrder(2)]
    [Id(2)]
    public string Document { get; set; } = string.Empty;

    /// <summary>签发的角色 ID。</summary>
    [MemoryPackOrder(3)]
    [Id(3)]
    public long OperatorCharacterId { get; set; }

    /// <summary>生效时刻（Unix 毫秒）。</summary>
    [MemoryPackOrder(4)]
    [Id(4)]
    public long UpdatedAtUnixMs { get; set; }
}

/// <summary>
/// PCG 场景文档的权威持有者（全局单例）。见 <see cref="IPcgSceneGrain"/> 的注解。
/// </summary>
/// <remarks>
/// <para>
/// 它**不做**的三件事，都是有意的：
/// </para>
/// <list type="number">
/// <item><b>不解析 PCG 图</b>：图的编译与执行只在客户端插件里；服务端读文档只取一个
/// <c>Revision</c> 整数，用来保证"文档自报的修订"与账本一致。</item>
/// <item><b>不改写文档</b>：文档里的 <c>Checksum</c> 是对内容算的，服务端动一个字节都会让客户端
/// 判成"传输损坏"。修订号因此必须由提交方写好，服务端只裁决"是不是合法下一步"。</item>
/// <item><b>不下发</b>：广播是网关的事（它才知道有哪些连接）。本 Grain 只回答"受理了没有"和
/// "现在这一版是什么"。把分发塞进 Grain 会让"全服"这个语义跟着 Silo 的部署形态漂移。</item>
/// </list>
/// </remarks>
public sealed class PcgSceneGrain : Grain, IPcgSceneGrain
{
    private readonly ILogger<PcgSceneGrain> _logger;
    private readonly IPersistentState<PcgSceneAuthorityState> _state;
    private readonly IGrainFactory _grainFactory;

    /// <remarks>
    /// <paramref name="grainFactory"/> 走构造注入而不是用 <c>GrainFactory</c> 属性：
    /// 权限与审计都问同一个 GM 权威 Grain，而那一条链是本类唯一的外部依赖——
    /// 显式依赖让它可以被替身顶上，于是"修订裁决 / 权限 / 体积上限"这些规则能离屏逐条验。
    /// </remarks>
    public PcgSceneGrain(
        ILogger<PcgSceneGrain> logger,
        [PersistentState("pcgscene", "GameStore")] IPersistentState<PcgSceneAuthorityState> state,
        IGrainFactory grainFactory)
    {
        _logger = logger;
        _state = state;
        _grainFactory = grainFactory;
    }

    /// <inheritdoc />
    public async Task<PcgSceneVerdict> SubmitAsync(PcgSceneSubmission submission)
    {
        if (submission == null)
            return Reject(ScriptRejectReason.InvalidArgument, "请求为空。");

        if (submission.OperatorCharacterId <= 0)
            return Reject(ScriptRejectReason.InsufficientPermission, "身份无效：提交必须带已验签的操作者。");

        string document = submission.Document ?? string.Empty;

        if (document.Length == 0)
            return Reject(ScriptRejectReason.InvalidArgument, "场景文档是空的。");

        // 体积按 UTF-8 字节算，不是字符数：中文文档的字符数会明显低估真实带宽。
        int bytes = Encoding.UTF8.GetByteCount(document);

        if (bytes > PcgSceneLimits.MaxDocumentBytes)
        {
            return Reject(ScriptRejectReason.PayloadTooLarge,
                $"场景文档 {bytes} 字节，超过上限 {PcgSceneLimits.MaxDocumentBytes}。" +
                "请删掉随文档携带的图里用不到的画布布局（EditorData），或拆成多次推送。");
        }

        // 权限：唯一真值源仍在校验通道那边（Grain 按操作者查授权位），这里不另立一套。
        var permission = await CheckPermissionAsync(submission.OperatorCharacterId);
        if (permission != null)
            return permission;

        int current = _state.State.Revision;

        // 乐观并发：提交方必须声明"我基于哪一版改的"。不一致说明他手上那份过期了，
        // 或者别人抢先推了一版——两种情形都只能让他重取再试，不能猜。
        if (submission.ExpectedRevision != current)
        {
            _logger.LogInformation(
                "PCG 提交被拒（修订不匹配）。Operator={Operator} Expected={Expected} Current={Current}",
                submission.OperatorCharacterId, submission.ExpectedRevision, current);

            return new PcgSceneVerdict
            {
                Allowed = false,
                Reason = ScriptRejectReason.StaleRevision,
                Revision = current,
                Message = $"手上的版本是 #{submission.ExpectedRevision}，服务器当前是 #{current}。" +
                          "先同步（/pcg sync）再提交。",
            };
        }

        // 文档自报的修订必须正好是"当前 + 1"：客户端按文档里的修订裁决，
        // 两者一旦不一致，客户端会按自己的数字前进、从此与账本分叉。
        if (!TryReadDocumentRevision(document, out int documentRevision, out string readError))
            return Reject(ScriptRejectReason.InvalidArgument, readError);

        if (documentRevision != current + 1)
        {
            return Reject(ScriptRejectReason.InvalidArgument,
                $"文档里的 Revision 是 #{documentRevision}，但按服务器当前 #{current} 这次应当是 #{current + 1}。");
        }

        string checksum = submission.Checksum ?? string.Empty;

        _state.State.Revision = documentRevision;
        _state.State.Checksum = checksum;
        _state.State.Document = document;
        _state.State.OperatorCharacterId = submission.OperatorCharacterId;
        _state.State.UpdatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        await _state.WriteStateAsync();

        _logger.LogInformation(
            "PCG 场景文档已受理。Revision={Revision} Operator={Operator} Bytes={Bytes} Areas={Areas}",
            documentRevision, submission.OperatorCharacterId, bytes, CountAreas(document));

        await RecordAuditAsync(new GmAuditEntry
        {
            OperationId = Guid.NewGuid().ToString("N"),
            GmId = submission.OperatorCharacterId,
            TargetCharacterId = submission.OperatorCharacterId,
            OperationType = "Script.WorldPcg",
            Details = $"受理：#{documentRevision} {bytes}B 区域 {CountAreas(document)} 校验和 {Shorten(checksum)}",
        });

        return new PcgSceneVerdict
        {
            Allowed = true,
            Reason = ScriptRejectReason.None,
            Revision = documentRevision,
            Checksum = checksum,
            Message = $"已受理第 #{documentRevision} 版，正在下发给在线玩家。",
        };
    }

    /// <inheritdoc />
    public Task<PcgSceneSnapshot> GetCurrentAsync()
    {
        var state = _state.State;

        return Task.FromResult(new PcgSceneSnapshot
        {
            HasDocument = !string.IsNullOrEmpty(state.Document),
            Revision = state.Revision,
            Checksum = state.Checksum ?? string.Empty,
            Document = state.Document ?? string.Empty,
            OperatorCharacterId = state.OperatorCharacterId,
            UpdatedAtUnixMs = state.UpdatedAtUnixMs,
        });
    }

    /// <summary>查操作者是否持 <see cref="ScriptPermissionFlags.WorldPcg"/>；通过时返回 null。</summary>
    private async Task<PcgSceneVerdict> CheckPermissionAsync(long operatorId)
    {
        GmScriptGrantSnapshot? grant;

        try
        {
            grant = await _grainFactory.GetGrain<IGmCommandGrain>(0L).GetScriptPermissionsAsync(operatorId);
        }
        catch (Exception ex)
        {
            // fail-closed：授权层不可达时绝不"当作允许"。
            _logger.LogError(ex, "PCG 提交的授权查询失败。Operator={Operator}", operatorId);
            return Reject(ScriptRejectReason.Internal, "授权服务暂不可用，未提交。");
        }

        if (grant == null)
            return Reject(ScriptRejectReason.NoGrant, "没有任何脚本授权记录。");

        if (grant.IsExpired)
            return Reject(ScriptRejectReason.Expired, "脚本授权已过期。");

        if (((ScriptPermissionFlags)grant.Flags & ScriptPermissionFlags.WorldPcg) != ScriptPermissionFlags.WorldPcg)
        {
            _logger.LogWarning("PCG 提交被拒：缺少 WorldPcg 位。Operator={Operator} Flags={Flags}",
                operatorId, grant.Flags);

            return Reject(ScriptRejectReason.InsufficientPermission,
                "缺少 WorldPcg 权限位（换世界外观与刷怪分列，需单独授予）。");
        }

        return null;
    }

    private async Task RecordAuditAsync(GmAuditEntry entry)
    {
        try
        {
            await _grainFactory.GetGrain<IGmCommandGrain>(0L).RecordAuditLogAsync(entry);
        }
        catch (Exception ex)
        {
            // 审计写失败不能让一次已落库的推送"看起来失败了"——那会诱发重复推送。
            // 但必须在服务端留下痕迹，否则这条动作就彻底没有记录。
            _logger.LogError(ex, "PCG 审计写入失败（推送本身已落库）。Revision={Revision}", entry.Details);
        }
    }

    /// <summary>只取文档里的 Revision 一个整数；不做结构校验（那是客户端插件的事）。</summary>
    private static bool TryReadDocumentRevision(string document, out int revision, out string error)
    {
        revision = 0;
        error = null;

        try
        {
            using var parsed = JsonDocument.Parse(document);

            if (parsed.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "场景文档的根不是 JSON 对象。";
                return false;
            }

            if (!parsed.RootElement.TryGetProperty("Revision", out var element) || element.ValueKind != JsonValueKind.Number)
            {
                error = "场景文档里没有数字型 Revision 字段。";
                return false;
            }

            revision = element.GetInt32();
            return true;
        }
        catch (JsonException ex)
        {
            error = $"场景文档不是合法 JSON：{ex.Message}";
            return false;
        }
        catch (Exception ex)
        {
            error = $"场景文档的 Revision 读不出来：{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private static int CountAreas(string document)
    {
        try
        {
            using var parsed = JsonDocument.Parse(document);

            return parsed.RootElement.TryGetProperty("Areas", out var areas) && areas.ValueKind == JsonValueKind.Array
                ? areas.GetArrayLength()
                : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static string Shorten(string checksum) =>
        string.IsNullOrEmpty(checksum) ? "(未带)"
        : checksum.Length <= 16 ? checksum
        : checksum.Substring(0, 16);

    private static PcgSceneVerdict Reject(ScriptRejectReason reason, string message) => new()
    {
        Allowed = false,
        Reason = reason,
        Message = message,
    };
}
