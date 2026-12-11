using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Horizon.Planet.Content;

/// <summary>
/// 区域内容的硬上限。客户端与服务端<b>共用这一份</b>：只写一处，才不会出现
/// "客户端放过、服务端拒收"这种两边各说各话的失败。
/// </summary>
public static class PcgRegionLimits
{
    /// <summary>单区文档 UTF-8 字节上限。图不进文档，正常编辑 8–24 KB。</summary>
    public const int MaxDocumentBytes = 64 * 1024;

    /// <summary>单区地形算子上限。</summary>
    public const int MaxTerrainOps = 512;

    /// <summary>单个算子半径上限（米）。</summary>
    public const double MaxOpRadiusM = 2000.0;

    /// <summary>单个算子位移/目标高程的绝对值上限（米）。</summary>
    public const double MaxOpStrengthM = 300.0;

    /// <summary>单区群落多边形（含排除区）上限。</summary>
    public const int MaxBiomePolygons = 32;

    /// <summary>单区 PCG 图层上限。</summary>
    public const int MaxLayers = 64;

    /// <summary>单区城市上限。</summary>
    public const int MaxCities = 8;

    /// <summary>单区 POI 上限。</summary>
    public const int MaxPois = 256;

    /// <summary>单个多边形顶点上限。</summary>
    public const int MaxPolygonVertices = 512;

    /// <summary>每个城市街区数上限。</summary>
    public const int MaxBlocksPerCity = 32;

    /// <summary>每个城市道路数上限。</summary>
    public const int MaxRoadsPerCity = 32;

    /// <summary>一个参数数组的长度上限。</summary>
    public const int MaxParams = 64;

    /// <summary>
    /// 单个参数文本载荷的字符上限。<c>Polygon</c>/<c>Spline</c> 的顶点串也走它：
    /// 512 个顶点、每点约 20 字符，留一倍余量。
    /// </summary>
    public const int MaxParamTextChars = 16 * 1024;

    /// <summary>区域内容文档格式版本。</summary>
    public const int CurrentFormat = 1;
}

/// <summary>地形覆盖算子：GM 笔刷落到采样层上的最小单元。</summary>
public enum HeightOpKind : byte
{
    /// <summary>抬升（圆丘）。</summary>
    Raise = 0,

    /// <summary>压低（洼地）。</summary>
    Lower = 1,

    /// <summary>压平到目标高程。</summary>
    Flatten = 2,

    /// <summary>山脊（径向多峰）。</summary>
    Ridge = 3,

    /// <summary>挖河道（窄而深）。</summary>
    Carve = 4,

    /// <summary>只填低处的平台。</summary>
    Plateau = 5,
}

/// <summary>
/// 一个地形算子。<b>坐标系是区域切平面（米）</b>：X=东、Z=南。
/// <para>算子不是"高度图"，它每次采样都重新求值，所以体积只有几十字节，
/// 也无法把某一台机器的浮点误差带进世界里。</para>
/// </summary>
public struct HeightOp
{
    public HeightOpKind Kind { get; set; }

    /// <summary>中心（米，区域局部）。</summary>
    public float X { get; set; }

    /// <summary>中心（米，区域局部）。</summary>
    public float Z { get; set; }

    /// <summary>作用半径（米）。</summary>
    public float Radius { get; set; }

    /// <summary>羽化比例 0..1：1 表示整圈渐变，0.2 表示内 80% 满强度。</summary>
    public float Falloff { get; set; }

    /// <summary>强度/目标高程（米）。Raise/Lower/Carve 为增量，Flatten/Plateau 为目标海拔。</summary>
    public float Strength { get; set; }

    /// <summary>Ridge 用的形态种子（保留，不参与随机数序列）。</summary>
    public int Seed { get; set; }

    public bool IsFinite =>
        float.IsFinite(X) && float.IsFinite(Z) && float.IsFinite(Radius) &&
        float.IsFinite(Falloff) && float.IsFinite(Strength);
}

/// <summary>区域地形覆盖层：一组算子 + 水位微调。</summary>
public sealed class TerrainOverlay
{
    /// <summary>水位相对基础海平面的偏移（厘米）。0 表示不改。</summary>
    public float WaterLevelOffsetCm { get; set; }

    /// <summary>算子数组（顺序即求值顺序，顺序是内容）。</summary>
    public HeightOp[] Ops { get; set; } = Array.Empty<HeightOp>();

    public bool IsEmpty => (Ops is null || Ops.Length == 0) && WaterLevelOffsetCm == 0.0f;
}

/// <summary>某个物种在本地被编辑后的口径；<c>null</c> 字段表示"沿用物种表默认"。</summary>
public sealed class SpeciesRule
{
    public int SpeciesId { get; set; }

    /// <summary>出现概率倍率（1 = 不变）。</summary>
    public float Weight { get; set; } = 1.0f;

    public float? MinSlope { get; set; }
    public float? MaxSlope { get; set; }
    public float? MinElevationCm { get; set; }
    public float? MaxElevationCm { get; set; }
    public float? ScaleXZ { get; set; }
    public float? ScaleY { get; set; }
}

/// <summary>
/// 一块群落多边形：<see cref="BiomeId"/> ≥ 0 表示"区内强制该群系"，
/// 小于 0 表示"区内不散布任何东西"（建筑、广场、道路面）。
/// </summary>
public sealed class BiomeRegion
{
    public string Id { get; set; } = string.Empty;

    /// <summary>群系编号（<see cref="BiomeId"/>）；-1 = 排除区。</summary>
    public int BiomeId { get; set; } = -1;

    /// <summary>顶点（米，区域局部东-南平面）。</summary>
    public RegionVec2[] Vertices { get; set; } = Array.Empty<RegionVec2>();

    public bool IsExclusion => BiomeId < 0;
}

/// <summary>
/// 群系规则：密度、物种覆盖、强制/排除多边形。
/// <para>它同时被客户端（散布）与服务端（生态栅格/刷怪）使用，所以只能有一份实现。</para>
/// </summary>
public sealed class BiomeRules
{
    /// <summary>9 个群系的密度倍率，下标同 <see cref="BiomeId"/>。</summary>
    public float[] DensityScale { get; set; } = CreateDefaultDensity();

    public SpeciesRule[] Species { get; set; } = Array.Empty<SpeciesRule>();

    public BiomeRegion[] Polygons { get; set; } = Array.Empty<BiomeRegion>();

    /// <summary>水位偏移（厘米），与 <see cref="TerrainOverlay.WaterLevelOffsetCm"/> 同源时的便捷读取。</summary>
    public float WaterLevelOffsetCm { get; set; }

    public bool IsEmpty
    {
        get
        {
            if (WaterLevelOffsetCm != 0.0f) return false;
            if (Species is { Length: > 0 }) return false;
            if (Polygons is { Length: > 0 }) return false;

            if (DensityScale is not null)
            {
                for (int i = 0; i < DensityScale.Length; i++)
                    if (Math.Abs(DensityScale[i] - 1.0f) > 1e-6f)
                        return false;
            }

            return true;
        }
    }

    /// <summary>密度倍率（夹到 0..4；数组缺项按 1 处理）。</summary>
    public double DensityFor(int biome)
    {
        if (DensityScale is null || biome < 0 || biome >= DensityScale.Length)
            return 1.0;

        double v = DensityScale[biome];
        if (!double.IsFinite(v) || v < 0) return 0;
        return v > 4.0 ? 4.0 : v;
    }

    /// <summary>按 id 取物种覆盖（没有返回 null）。</summary>
    public SpeciesRule? FindSpecies(int speciesId)
    {
        var list = Species;
        if (list is null)
            return null;

        for (int i = 0; i < list.Length; i++)
            if (list[i] is not null && list[i].SpeciesId == speciesId)
                return list[i];

        return null;
    }

    /// <summary>多边形覆盖：先匹配先赢。返回 -1 表示不覆盖。</summary>
    public int ResolveBiome(int baseBiome, double eastM, double southM)
    {
        var polygons = Polygons;
        if (polygons is null || polygons.Length == 0)
            return baseBiome;

        for (int i = 0; i < polygons.Length; i++)
        {
            var p = polygons[i];
            if (p is null || p.IsExclusion)
                continue;

            if (RegionPolygonMath.Contains(p.Vertices, eastM, southM))
                return p.BiomeId;
        }

        return baseBiome;
    }

    /// <summary>点是否落在排除区（建筑/广场/路面）。</summary>
    public bool IsExcluded(double eastM, double southM)
    {
        var polygons = Polygons;
        if (polygons is null || polygons.Length == 0)
            return false;

        for (int i = 0; i < polygons.Length; i++)
        {
            var p = polygons[i];
            if (p is null || !p.IsExclusion)
                continue;

            if (RegionPolygonMath.Contains(p.Vertices, eastM, southM))
                return true;
        }

        return false;
    }

    private static float[] CreateDefaultDensity()
    {
        var values = new float[9];
        for (int i = 0; i < values.Length; i++)
            values[i] = 1.0f;
        return values;
    }
}

/// <summary>道路中心线（样条折线），宽度用于把路面从散布里排除。</summary>
public sealed class RoadSpline
{
    public RegionVec2[] Points { get; set; } = Array.Empty<RegionVec2>();
    public float WidthM { get; set; } = 8.0f;
}

/// <summary>服务端权威锚点：NPC / 传送 / 任务 / 商店。</summary>
public sealed class PoiAnchor
{
    public string Id { get; set; } = string.Empty;

    /// <summary>类别：npc / teleport / quest / shop / gate …（服务端按它决定生成什么）。</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>位置（米，区域局部；Y = 海拔，相对海平面）。</summary>
    public RegionVec3 Position { get; set; }

    public float RadiusM { get; set; } = 5.0f;

    /// <summary>模板键（NPC/掉落/任务链的键，服务端目录里查）。</summary>
    public string TemplateKey { get; set; } = string.Empty;
}

/// <summary>
/// 一个定居点/城市：<b>语义由作者写，几何由 PCG 生成</b>。
/// <para>服务端只认 <see cref="Pois"/> 与 <see cref="Blocks"/>；
/// 建筑体块由客户端 PCG 的 grammar 图生成，服务端不参与。</para>
/// </summary>
public sealed class CityPlan
{
    public string Id { get; set; } = string.Empty;

    public RegionVec2 Center { get; set; }

    public float RadiusM { get; set; } = 200.0f;

    /// <summary>街区多边形（米）；同时作为散布排除区。</summary>
    public RegionVec2[][] Blocks { get; set; } = Array.Empty<RegionVec2[]>();

    public RoadSpline[] Roads { get; set; } = Array.Empty<RoadSpline>();

    /// <summary>PCG grammar 图的 id（与 <see cref="ContentLayer.GraphId"/> 同一套白名单）。</summary>
    public string Grammar { get; set; } = string.Empty;

    public int GrammarVersion { get; set; }

    public RegionParam[] Params { get; set; } = Array.Empty<RegionParam>();

    public PoiAnchor[] Pois { get; set; } = Array.Empty<PoiAnchor>();
}

/// <summary>一个 PCG 内容图层：对应现有插件里的一个体积。</summary>
public sealed class ContentLayer
{
    /// <summary>全局唯一 id，约定 <c>r{regionId}_{name}</c>。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>图 id（客户端内置，服务端白名单）。</summary>
    public string GraphId { get; set; } = string.Empty;

    public int GraphVersion { get; set; }

    /// <summary>体积范围（米，区域局部；Y 相对海平面）。</summary>
    public RegionVec3 BoundsMin { get; set; }

    public RegionVec3 BoundsMax { get; set; }

    public int Seed { get; set; }

    public RegionParam[] Params { get; set; } = Array.Empty<RegionParam>();
}

/// <summary>
/// 一个区域的可编辑内容。这是"GM 改了什么"的唯一载体：
/// 地形是算子、群落是规则、城市是语义、细节是图层，图本身不在这里。
/// </summary>
public sealed class PcgRegionDoc
{
    public int Format { get; set; } = PcgRegionLimits.CurrentFormat;

    /// <summary><see cref="RegionKey.ToId"/> 的值。</summary>
    public long RegionId { get; set; }

    /// <summary>单调递增；权威在区域 Grain。</summary>
    public int Revision { get; set; } = 1;

    /// <summary>上一版的内容哈希（链式；首版为空串）。</summary>
    public string BaseHash { get; set; } = string.Empty;

    public long IssuedAtUnixMs { get; set; }

    public long OperatorCharacterId { get; set; }

    public string Note { get; set; } = string.Empty;

    /// <summary>内容哈希（不含修订/作者/时间）。</summary>
    public string ContentHash { get; set; } = string.Empty;

    public TerrainOverlay Terrain { get; set; } = new TerrainOverlay();

    public BiomeRules Biome { get; set; } = new BiomeRules();

    public CityPlan[] Cities { get; set; } = Array.Empty<CityPlan>();

    public ContentLayer[] Layers { get; set; } = Array.Empty<ContentLayer>();

    public PoiAnchor[] Pois { get; set; } = Array.Empty<PoiAnchor>();

    /// <summary>空文档（首次编辑前的基线）。</summary>
    public static PcgRegionDoc Empty(long regionId, int revision = 1) => new PcgRegionDoc
    {
        RegionId = regionId,
        Revision = revision,
    };

    /// <summary>算内容哈希并写回 <see cref="ContentHash"/>；返回该值。</summary>
    public string Seal()
    {
        ContentHash = ComputeContentHash();
        return ContentHash;
    }

    /// <summary>
    /// 内容哈希：只覆盖"内容"（格式、区域、地形、群落、城市、图层、POI），
    /// 不含修订/作者/时间/备注——否则同一份内容换个修订号就成了另一版，链式校验会失效。
    /// </summary>
    public string ComputeContentHash()
    {
        byte[] canonical = Encoding.UTF8.GetBytes(PcgRegionDocJson.ToCanonicalJson(this));
        byte[] hash = SHA256.HashData(canonical);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>校验 <see cref="ContentHash"/> 是否与内容一致。</summary>
    public bool VerifyContentHash(out string error)
    {
        if (string.IsNullOrEmpty(ContentHash))
        {
            error = "缺少内容哈希（ContentHash）。";
            return false;
        }

        string actual = ComputeContentHash();
        if (!string.Equals(actual, ContentHash, StringComparison.OrdinalIgnoreCase))
        {
            error = $"内容哈希不匹配：文档写的是 {ContentHash[..Math.Min(16, ContentHash.Length)]}…，" +
                    $"实际是 {actual[..16]}…";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>文档 JSON（含元数据与哈希）。</summary>
    public string ToJson() => PcgRegionDocJson.ToJson(this);

    /// <summary>结构校验（不做区域边界判定；需要边界时用 <see cref="RegionDocValidator"/>）。</summary>
    public List<string> Validate() => RegionDocValidator.Validate(this);
}
