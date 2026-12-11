using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Horizon.Game.Message.Security;

namespace Horizon.Game.Message.Network;

/// <summary>线上 PCG 内容包的协议常量。</summary>
public static class PcgLiveProtocol
{
    /// <summary>格式版本；读侧的兼容判据。</summary>
    public const int Format = 1;

    /// <summary>单包字节上限（防止一条消息把客户端拖进 OOM）。</summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    /// <summary>单包分块上限。</summary>
    public const int MaxChunks = 4096;

    /// <summary>单块参数上限。</summary>
    public const int MaxParamsPerChunk = 256;
}

/// <summary>分块键换算；与插件侧 <c>PCGChunkKey</c> 同一算法。</summary>
public static class PcgLiveChunkKey
{
    /// <summary>把 (X, Z) 折成一个 64 位键。</summary>
    public static long Of(int chunkX, int chunkZ) => ((long)chunkX << 32) ^ (uint)chunkZ;

    /// <summary>从键取回 X。</summary>
    public static int XOf(long key) => (int)(key >> 32);

    /// <summary>从键取回 Z。</summary>
    public static int ZOf(long key) => (int)(key & 0xFFFFFFFF);
}

/// <summary>一版内容包的气候结论（整数定点，避免两端浮点比较不等）。</summary>
public sealed class PcgLiveClimatePayload
{
    /// <summary>季节 0..3。</summary>
    public int Season;

    /// <summary>年度相位 0..65535。</summary>
    public int YearPhaseQ;

    /// <summary>节气 0..23。</summary>
    public int SolarTerm;

    /// <summary>生态/天气期（宿主枚举）。</summary>
    public int EcologyPhase;

    /// <summary>温度，0.1°C。</summary>
    public int TemperatureDeciC;

    /// <summary>湿度，百分比。</summary>
    public int HumidityPct;

    /// <summary>积雪，百分比。</summary>
    public int SnowPct;

    /// <summary>风速，0.1 m/s。</summary>
    public int WindDeciMps;

    /// <summary>湿润，百分比。</summary>
    public int WetnessPct;

    /// <summary>一天中的第几分钟 0..1439。</summary>
    public int TimeOfDayMinutes;

    /// <summary>字段是否在合法范围内。</summary>
    public bool IsValid =>
        Season >= 0 && Season <= 3 &&
        YearPhaseQ >= 0 && YearPhaseQ <= 65535 &&
        SolarTerm >= 0 && SolarTerm <= 23 &&
        EcologyPhase >= 0 &&
        TemperatureDeciC >= -600 && TemperatureDeciC <= 600 &&
        HumidityPct >= 0 && HumidityPct <= 100 &&
        SnowPct >= 0 && SnowPct <= 100 &&
        WindDeciMps >= 0 && WindDeciMps <= 600 &&
        WetnessPct >= 0 && WetnessPct <= 100 &&
        TimeOfDayMinutes >= 0 && TimeOfDayMinutes <= 1439;
}

/// <summary>一块内容的暴露参数覆盖。</summary>
public sealed class PcgLiveParamPayload
{
    /// <summary>图里暴露的参数名。</summary>
    public string Name = string.Empty;

    /// <summary>种类：Float / Int / Bool / Vector / Text。</summary>
    public string Kind = "Float";

    /// <summary>数值载荷。</summary>
    public float Number;

    /// <summary>向量 X。</summary>
    public float X;

    /// <summary>向量 Y。</summary>
    public float Y;

    /// <summary>向量 Z。</summary>
    public float Z;

    /// <summary>文本载荷（Text/Polygon/Spline）。</summary>
    public string Text = string.Empty;
}

/// <summary>一个分块要生成的内容。</summary>
public sealed class PcgLiveChunkPayload
{
    /// <summary>分块 X 下标。</summary>
    public int X;

    /// <summary>分块 Z 下标。</summary>
    public int Z;

    /// <summary>图名：先查包内 <see cref="GraphJson"/>，再回落客户端预装图。</summary>
    public string Graph = string.Empty;

    /// <summary>图级种子。</summary>
    public int Seed;

    /// <summary>生成时的气候内容键。</summary>
    public string ClimateKey = string.Empty;

    /// <summary>可选的内嵌图 JSON；非空时客户端必须用它。</summary>
    public string GraphJson = string.Empty;

    /// <summary>暴露参数覆盖。</summary>
    public PcgLiveParamPayload[] Params = Array.Empty<PcgLiveParamPayload>();

    /// <summary>这一版要删掉的旧图层。</summary>
    public string[] RemovedLayers = Array.Empty<string>();

    /// <summary>内容哈希（十六进制 SHA-256），由插件侧同一算法算出。</summary>
    public string ContentHash = string.Empty;

    /// <summary>分块键。</summary>
    public long Key => PcgLiveChunkKey.Of(X, Z);
}

/// <summary>
/// 一版可分发的 PCG 内容包：世界、修订、基线、有效期、气候结论与按 AOI 裁出的分块。
/// </summary>
/// <remarks>
/// <para>
/// 这是"发布后无需客户端更新"的载体：新内容既可以是客户端预装的图（只给名字），
/// 也可以是整份图 JSON（<see cref="PcgLiveChunkPayload.GraphJson"/>）。后者让服务端在不发版的前提下
/// 换掉一块内容的生成规则，代价是客户端落地前必须先解析并编译那份图——包里带图不等于包里的图可信。
/// </para>
/// <para>
/// <b>授权</b>不是"客户端相信服务端"，而是客户端用内置公钥验证一份**服务端签过的**声明：
/// 版本号只增、世界必须对得上、有效期没到、每块哈希自洽。任何一条不过就整包丢弃，
/// 客户端停在旧版——这比"半信半疑地用一部分"安全，也更容易解释。
/// </para>
/// </remarks>
public sealed class PcgLivePackMessage
{
    /// <summary>格式版本。</summary>
    public int Format = PcgLiveProtocol.Format;

    /// <summary>包 id（进日志与审计，客户端用它去重）。</summary>
    public string PackId = string.Empty;

    /// <summary>世界 id；客户端只接受自己世界的包。</summary>
    public long WorldId;

    /// <summary>目标修订号，签发方单调递增。</summary>
    public int Revision = 1;

    /// <summary>本包增量所基于的修订号；0 表示不基于某个客户端版本（见 <see cref="Snapshot"/>）。</summary>
    public int BaseRevision;

    /// <summary>
    /// 本包是否为**整包快照**（<see cref="Revision"/> 上的完整世界状态）。
    /// </summary>
    /// <remarks>
    /// 必须显式声明，不能只看 <see cref="BaseRevision"/> = 0：按 AOI 裁出来的子包仍带基线 0，
    /// 却只包含视野里的分块。客户端把子包当快照就会删掉视野之外的整片世界，
    /// 所以 <see cref="PcgLiveAoi.Subset"/> 丢弃任何分块时都会把它清成 false。
    /// </remarks>
    public bool Snapshot;

    /// <summary>签发时刻（Unix 秒）。</summary>
    public long IssuedAtUnix;

    /// <summary>过期时刻（Unix 秒）；0 表示长期有效（策略可要求必须过期）。</summary>
    public long ExpiresAtUnix;

    /// <summary>这一版的气候结论。</summary>
    public PcgLiveClimatePayload Climate = new PcgLiveClimatePayload();

    /// <summary>气候内容键（冗余携带，便于不解析气候也能对账）。</summary>
    public string ClimateKey = string.Empty;

    /// <summary>要下发的分块（AOI 子集）。</summary>
    public PcgLiveChunkPayload[] Chunks = Array.Empty<PcgLiveChunkPayload>();

    /// <summary>要客户端清掉的分块键（序列化为 long 数组）。</summary>
    public long[] RemovedChunks = Array.Empty<long>();

    /// <summary>内容校验和（十六进制 SHA-256）；由 <see cref="Seal"/> 写入。</summary>
    public string Checksum = string.Empty;

    /// <summary>签名（Base64，ECDSA-P256-SHA256）。</summary>
    public string Signature = string.Empty;

    /// <summary>签发公钥指纹。</summary>
    public string KeyId = string.Empty;

    /// <summary>算一遍校验和并写回 <see cref="Checksum"/>。</summary>
    public string Seal()
    {
        Checksum = ComputeChecksum();
        return Checksum;
    }

    /// <summary>按当前内容算校验和（不改字段，不含签名字段）。</summary>
    public string ComputeChecksum()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(PcgLivePackJson.ToCanonicalJson(this));
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    /// <summary>校验和是否与内容一致。</summary>
    public bool TryVerifyChecksum(out string error)
    {
        error = null;

        if (string.IsNullOrEmpty(Checksum))
        {
            error = "内容包没有校验和。";
            return false;
        }

        string actual = ComputeChecksum();

        if (string.Equals(actual, Checksum.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;

        error = $"内容包校验和不符：包里写着 {Checksum}，按内容算出 {actual}。";
        return false;
    }

    /// <summary>签名（规范文档 + 域分离前缀），私钥只应来自部署环境。</summary>
    public bool TrySign(string privateKeyPem, out string error)
    {
        Signature = string.Empty;
        KeyId = string.Empty;

        if (!TryVerifyChecksum(out error))
            return false;

        if (!PcgLivePackSignature.TrySign(
                privateKeyPem, Revision, Checksum, PcgLivePackJson.ToCanonicalJson(this),
                out string signature, out error))
            return false;

        Signature = signature;

        if (PcgLivePackSignature.TryKeyIdFromPrivateKey(privateKeyPem, out string keyId))
            KeyId = keyId;

        return true;
    }
}

/// <summary>内容包的规范 JSON 与解析。</summary>
public static class PcgLivePackJson
{
    private static readonly JsonSerializerOptions WriteOptions = new JsonSerializerOptions
    {
        WriteIndented = false,
        IncludeFields = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static readonly JsonSerializerOptions ReadOptions = new JsonSerializerOptions
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        IncludeFields = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// 规范文本：分块按 (X, Z) 排序、参数按名字排序、图层与删除键排序，
    /// 并清空校验和/签名/密钥指纹。签名与校验和都对着这份文本算。
    /// </summary>
    public static string ToCanonicalJson(PcgLivePackMessage pack)
    {
        if (pack == null)
            throw new ArgumentNullException(nameof(pack));

        return JsonSerializer.Serialize(CanonicalCopy(pack), WriteOptions);
    }

    /// <summary>按规范算法序列化一份包（调试用，等价于 <see cref="ToCanonicalJson"/>）。</summary>
    public static string ToJson(PcgLivePackMessage pack) => ToCanonicalJson(pack);

    /// <summary>
    /// 线上传输用的 JSON：保留校验和、签名与密钥指纹，同时把分块按规范顺序排好。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="ToCanonicalJson"/> 的区别只有一个：不把签名字段清空。接收方解析后
    /// 仍用规范文本重算校验和与验签，所以传输时多出来的空白或字段顺序不会影响结果。
    /// </remarks>
    public static string ToWireJson(PcgLivePackMessage pack)
    {
        if (pack == null)
            throw new ArgumentNullException(nameof(pack));

        var canonical = CanonicalCopy(pack);
        canonical.Checksum = pack.Checksum ?? string.Empty;
        canonical.Signature = pack.Signature ?? string.Empty;
        canonical.KeyId = pack.KeyId ?? string.Empty;

        return JsonSerializer.Serialize(canonical, WriteOptions);
    }

    /// <summary>解析一份内容包（不做签名校验；授权走 <see cref="PcgLivePackPolicy"/>）。</summary>
    public static bool TryParse(string json, out PcgLivePackMessage pack, out string error)
    {
        pack = null;
        error = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "内容包是空的。";
            return false;
        }

        if (json.Length > PcgLiveProtocol.MaxBytes)
        {
            error = $"内容包超过 {PcgLiveProtocol.MaxBytes} 字节上限。";
            return false;
        }

        try
        {
            pack = JsonSerializer.Deserialize<PcgLivePackMessage>(json, ReadOptions);
        }
        catch (Exception ex)
        {
            error = $"内容包解析失败：{ex.GetType().Name}: {ex.Message}";
            return false;
        }

        if (pack == null)
        {
            error = "内容包解析结果为空。";
            return false;
        }

        return true;
    }

    private static PcgLivePackMessage CanonicalCopy(PcgLivePackMessage pack)
    {
        var chunks = new PcgLiveChunkPayload[pack.Chunks?.Length ?? 0];

        for (int i = 0; i < chunks.Length; i++)
        {
            var source = pack.Chunks[i] ?? new PcgLiveChunkPayload();

            var parameters = new PcgLiveParamPayload[source.Params?.Length ?? 0];
            for (int p = 0; p < parameters.Length; p++)
                parameters[p] = source.Params[p] ?? new PcgLiveParamPayload();

            Array.Sort(parameters, (a, b) =>
            {
                int byName = string.CompareOrdinal(a.Name ?? string.Empty, b.Name ?? string.Empty);
                return byName != 0 ? byName : string.CompareOrdinal(a.Kind ?? string.Empty, b.Kind ?? string.Empty);
            });

            var layers = new List<string>(source.RemovedLayers ?? Array.Empty<string>());
            layers.RemoveAll(string.IsNullOrEmpty);
            layers.Sort(StringComparer.Ordinal);
            for (int l = layers.Count - 1; l > 0; l--)
                if (string.Equals(layers[l], layers[l - 1], StringComparison.Ordinal))
                    layers.RemoveAt(l);

            chunks[i] = new PcgLiveChunkPayload
            {
                X = source.X,
                Z = source.Z,
                Graph = source.Graph ?? string.Empty,
                Seed = source.Seed,
                ClimateKey = source.ClimateKey ?? string.Empty,
                GraphJson = source.GraphJson ?? string.Empty,
                Params = parameters,
                RemovedLayers = layers.ToArray(),
                ContentHash = source.ContentHash ?? string.Empty,
            };
        }

        Array.Sort(chunks, (a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.X.CompareTo(b.X));

        var removed = new long[pack.RemovedChunks?.Length ?? 0];
        Array.Copy(pack.RemovedChunks ?? Array.Empty<long>(), removed, removed.Length);
        Array.Sort(removed);

        return new PcgLivePackMessage
        {
            Format = pack.Format,
            PackId = pack.PackId ?? string.Empty,
            WorldId = pack.WorldId,
            Revision = pack.Revision,
            BaseRevision = pack.BaseRevision,
            Snapshot = pack.Snapshot,
            IssuedAtUnix = pack.IssuedAtUnix,
            ExpiresAtUnix = pack.ExpiresAtUnix,
            Climate = pack.Climate ?? new PcgLiveClimatePayload(),
            ClimateKey = pack.ClimateKey ?? string.Empty,
            Chunks = chunks,
            RemovedChunks = removed,

            // 这三个字段不参与内容身份：签名本身当然不能进签名。
            Checksum = string.Empty,
            Signature = string.Empty,
            KeyId = string.Empty,
        };
    }
}

/// <summary>客户端授权策略：服务端签过、世界对得上、版本前进、没有过期。</summary>
public sealed class PcgLivePackPolicy
{
    /// <summary>只接受这个世界的包。</summary>
    public long WorldId;

    /// <summary>内置公钥（Base64 SPKI 或 PEM）；公钥环为空时的回退。</summary>
    public string PublicKey = string.Empty;

    /// <summary>
    /// 密钥轮换用的公钥环：KeyId → 公钥。非空时优先于 <see cref="PublicKey"/>。
    /// </summary>
    public Dictionary<string, string> PublicKeys = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>客户端当前时刻（Unix 秒）。</summary>
    public long NowUnix;

    /// <summary>允许的时钟偏差（秒），用于容忍客户端时钟略慢/略快。</summary>
    public long ClockSkewSeconds = 300;

    /// <summary>已应用的修订号；低于或等于它的包一律拒绝（防回放）。</summary>
    public int AppliedRevision;

    /// <summary>是否要求包必须带过期时刻。</summary>
    public bool RequireExpiry;

    /// <summary>
    /// 逐条校验一份包。任何一条不过都返回 false，<paramref name="error"/> 说明是哪一步。
    /// </summary>
    /// <remarks>
    /// 顺序是刻意的：先廉价的结构判断、再内容完整性、最后才是密码学验签。
    /// 验签最贵，而一份格式都不对的包根本不值得算一次 ECDSA。
    /// </remarks>
    public bool TryAuthorize(PcgLivePackMessage pack, out string error)
    {
        error = null;

        if (pack == null)
        {
            error = "内容包为空。";
            return false;
        }

        if (pack.Format != PcgLiveProtocol.Format)
        {
            error = $"内容包格式 {pack.Format} 与客户端支持的 {PcgLiveProtocol.Format} 不符。";
            return false;
        }

        if (pack.WorldId != WorldId)
        {
            error = $"内容包属于世界 {pack.WorldId}，当前世界是 {WorldId}。";
            return false;
        }

        if (pack.Revision <= AppliedRevision)
        {
            error = $"拒绝回放：已应用修订 {AppliedRevision}，包修订 {pack.Revision}。";
            return false;
        }

        if (pack.Snapshot && pack.BaseRevision != 0)
        {
            error = $"整包快照声明了基线 {pack.BaseRevision}，快照的基线必须是 0。";
            return false;
        }

        if (pack.IssuedAtUnix > NowUnix + ClockSkewSeconds)
        {
            error = $"内容包签发时刻在未来（{pack.IssuedAtUnix} > {NowUnix}+{ClockSkewSeconds}）。";
            return false;
        }

        if (RequireExpiry && pack.ExpiresAtUnix <= 0)
        {
            error = "内容包没有过期时刻，策略要求必须有。";
            return false;
        }

        if (pack.ExpiresAtUnix > 0 && NowUnix > pack.ExpiresAtUnix + ClockSkewSeconds)
        {
            error = $"内容包已过期（{pack.ExpiresAtUnix} < {NowUnix}）。";
            return false;
        }

        if (pack.Climate == null || !pack.Climate.IsValid)
        {
            error = "内容包的气候字段越界。";
            return false;
        }

        if (pack.Chunks == null || pack.Chunks.Length > PcgLiveProtocol.MaxChunks)
        {
            error = $"内容包分块数越界（上限 {PcgLiveProtocol.MaxChunks}）。";
            return false;
        }

        var seen = new HashSet<long>();

        for (int i = 0; i < pack.Chunks.Length; i++)
        {
            var chunk = pack.Chunks[i];

            if (chunk == null)
            {
                error = $"第 {i} 块为空。";
                return false;
            }

            if (!seen.Add(chunk.Key))
            {
                error = $"分块 ({chunk.X},{chunk.Z}) 在同一包里出现了两次。";
                return false;
            }

            if (string.IsNullOrEmpty(chunk.ContentHash))
            {
                error = $"分块 ({chunk.X},{chunk.Z}) 没有内容哈希。";
                return false;
            }

            if (chunk.Params != null && chunk.Params.Length > PcgLiveProtocol.MaxParamsPerChunk)
            {
                error = $"分块 ({chunk.X},{chunk.Z}) 参数超过 {PcgLiveProtocol.MaxParamsPerChunk} 条。";
                return false;
            }

            if (string.IsNullOrEmpty(chunk.Graph) && string.IsNullOrEmpty(chunk.GraphJson))
            {
                error = $"分块 ({chunk.X},{chunk.Z}) 既没有图名也没有内嵌图。";
                return false;
            }
        }

        if (!pack.TryVerifyChecksum(out error))
            return false;

        if (PublicKeys != null && PublicKeys.Count > 0)
        {
            return PcgLiveKeyRing.TryVerify(
                PublicKeys, pack.KeyId, pack.Revision, pack.Checksum,
                PcgLivePackJson.ToCanonicalJson(pack), pack.Signature, out error);
        }

        return PcgLivePackSignature.TryVerify(
            PublicKey, pack.Revision, pack.Checksum,
            PcgLivePackJson.ToCanonicalJson(pack), pack.Signature, out error);
    }
}

/// <summary>服务端的 AOI 裁剪：从一版完整内容里挑出某个区域该收的分块。</summary>
public static class PcgLiveAoi
{
    /// <summary>
    /// 只保留键在 <paramref name="visibleChunkKeys"/> 里的分块，按包内规范顺序输出。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 裁剪出来的是**一份新包**：它的规范文本与校验和都变了，所以必须重新
    /// <see cref="PcgLivePackMessage.Seal"/> + 签名才能下发。刻意不在这里自动签：
    /// 私钥只该出现在签发进程里，一个"顺手帮你也签了"的辅助函数会把私钥拖进网关。
    /// </para>
    /// <para>
    /// 只裁剪分块，不动 <see cref="PcgLivePackMessage.RemovedChunks"/>：删除是"这些块不再有内容"，
    /// 与观察者无关；由调用方按自己的订阅状态另行收窄。
    /// </para>
    /// </remarks>
    public static PcgLivePackMessage Subset(
        PcgLivePackMessage master, ICollection<long> visibleChunkKeys, int maxChunks)
    {
        if (master == null)
            throw new ArgumentNullException(nameof(master));
        if (visibleChunkKeys == null)
            throw new ArgumentNullException(nameof(visibleChunkKeys));

        var selected = new List<PcgLiveChunkPayload>();
        int cap = maxChunks <= 0 ? int.MaxValue : maxChunks;
        int total = 0;
        int kept = 0;

        for (int i = 0; i < (master.Chunks?.Length ?? 0); i++)
        {
            var chunk = master.Chunks[i];

            if (chunk == null)
                continue;

            total++;

            if (selected.Count < cap && visibleChunkKeys.Contains(chunk.Key))
            {
                selected.Add(chunk);
                kept++;
            }
        }

        selected.Sort((a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.X.CompareTo(b.X));

        return new PcgLivePackMessage
        {
            Format = master.Format,
            PackId = master.PackId,
            WorldId = master.WorldId,
            Revision = master.Revision,
            BaseRevision = master.BaseRevision,

            // 只有一块都没丢时子包才是完整世界状态。裁掉任何分块（AOI 之外或超上限）之后
            // 它只是部分内容，客户端绝不能据此删除其余分块。
            Snapshot = master.Snapshot && kept == total,
            IssuedAtUnix = master.IssuedAtUnix,
            ExpiresAtUnix = master.ExpiresAtUnix,
            Climate = master.Climate,
            ClimateKey = master.ClimateKey,
            Chunks = selected.ToArray(),
            RemovedChunks = master.RemovedChunks ?? Array.Empty<long>(),
            Checksum = string.Empty,
            Signature = string.Empty,
            KeyId = string.Empty,
        };
    }
}
