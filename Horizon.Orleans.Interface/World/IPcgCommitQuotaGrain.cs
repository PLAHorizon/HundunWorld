using System.Threading.Tasks;
using Orleans;

namespace Horizon.Orleans.Interface.World;

/// <summary>
/// 每 GM 每日的 PCG 提交配额（次数 + 字节数），主键 = 操作者角色 id。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么单独一个 Grain</b>：配额是"人"的属性，不是"区域"的属性。挂在
/// <see cref="IPcgRegionDocGrain"/> 上时，同一个 GM 改 9 个区就是 9 份互不相干的计数，
/// 等于没配额；按操作者分键才能挡住"一个区一天刷 500 次"。
/// </para>
/// <para>
/// <b>为什么按自然日 + UTC+8</b>：配额是给运营看的口径（"今天改了多少"），
/// 按 UTC 滚动会在北京时间早上 8 点"突然重置"，跟值班表对不上。
/// </para>
/// <para>
/// <b>失败口径</b>：本 Grain 自己不可用时不挡提交（由调用方决定）。配额是防滥用，
/// 不是安全边界——真正的安全边界是 <c>ScriptPermissionFlags.WorldPcg</c>。
/// </para>
/// </remarks>
public interface IPcgCommitQuotaGrain : IGrainWithIntegerKey
{
    /// <summary>
    /// 试探性消费一次提交额度。<paramref name="bytes"/> 是本次文档的字节数。
    /// <para>允许时计数已落库；拒绝时计数不动（不会因为被拒反而更快耗尽）。</para>
    /// </summary>
    Task<PcgQuotaVerdict> TryConsumeAsync(int bytes);

    /// <summary>当前计数快照（诊断/后台巡检用，不消费额度）。</summary>
    Task<PcgQuotaSnapshot> GetSnapshotAsync();
}

/// <summary>一次配额消费的裁决。</summary>
[GenerateSerializer]
public sealed class PcgQuotaVerdict
{
    /// <summary>是否放行。</summary>
    [Id(0)]
    public bool Allowed { get; set; }

    /// <summary>今日已提交次数（含本次，若放行）。</summary>
    [Id(1)]
    public int CommitsToday { get; set; }

    /// <summary>今日已提交字节数（含本次，若放行）。</summary>
    [Id(2)]
    public long BytesToday { get; set; }

    /// <summary>次数上限（0 = 不限）。</summary>
    [Id(3)]
    public int CommitLimit { get; set; }

    /// <summary>字节上限（0 = 不限）。</summary>
    [Id(4)]
    public long ByteLimit { get; set; }

    /// <summary>拒绝原因（放行时为空）。</summary>
    [Id(5)]
    public string Message { get; set; } = string.Empty;
}

/// <summary>配额计数快照。</summary>
[GenerateSerializer]
public sealed class PcgQuotaSnapshot
{
    /// <summary>计数所属日（<c>yyyyMMdd</c>，UTC+8）。</summary>
    [Id(0)]
    public int DayKey { get; set; }

    /// <summary>当日次数。</summary>
    [Id(1)]
    public int Commits { get; set; }

    /// <summary>当日字节数。</summary>
    [Id(2)]
    public long Bytes { get; set; }
}
