using System;

namespace Horizon.Planet.Map;

/// <summary>
/// 服务端区域名生成：**确定性**、**可覆盖**。
///
/// <para><b>为什么是生成而不是内容表：</b>L14 全星球约 1.6×10⁹ 块区域，人工命名不可能覆盖；
/// 而客户端在没有名字时只能显示「第 3 面 · 14 区 (12,7)」。生成器的目标不是起个好名字，
/// 而是让每块区域都有一行**全服一致、重启不变**的可读地名，真地名再按区域号逐条覆盖。</para>
///
/// <para><b>确定性从哪来：</b>只用 <c>regionId</c> 的位做哈希（splitmix64 终混），
/// 不读时钟、不读随机数、不依赖字典枚举顺序——同一块区域在任何进程、任何时候都得到同一个名字。
/// 这样无需落库也能保证一致；落库只是为了"以后能被策划改名"。</para>
///
/// <para><b>层级决定后缀：</b>越粗的层级越像行政区（州/原/海），越细越像一个地点（村/谷/坳/坪）。
/// 这条规则是判据式的：同一块区域换层级会得到不同的名字，而不是同一个名字串在两层上。</para>
/// </summary>
public static class PlanetRegionNameGenerator
{
    /// <summary>第一个字：偏地貌与色彩，避免两个字的组合太多重复。</summary>
    private static readonly string[] FirstChars =
    {
        "青", "苍", "寒", "赤", "玄", "白", "松", "云", "石", "月", "碧", "丹",
    };

    /// <summary>第二个字：偏水文与地形。</summary>
    private static readonly string[] SecondChars =
    {
        "溪", "岭", "沙", "林", "川", "崖", "泉", "野", "垣", "洲", "谷", "渡",
    };

    private static readonly string[] FineSuffix = { "村", "谷", "坳", "坪" };
    private static readonly string[] MidSuffix = { "镇", "关", "驿", "津" };
    private static readonly string[] CountySuffix = { "郡", "城", "川" };
    private static readonly string[] BroadSuffix = { "州", "原", "海" };

    /// <summary>细层级分界（含）：L12 及更细按"地点"命名。</summary>
    public const int FineLevelThreshold = 12;

    /// <summary>中等层级分界（含）：L10–L11 按"镇关"命名。</summary>
    public const int MidLevelThreshold = 10;

    /// <summary>县层级分界（含）：L8–L9 按"郡城"命名，更粗按"州原"命名。</summary>
    public const int CountyLevelThreshold = 8;

    /// <summary>
    /// 由区域号生成名字。负数区域号是非法输入（<see cref="RegionKey.FromId"/> 同样拒绝）。
    /// </summary>
    public static string Generate(long regionId)
    {
        if (regionId < 0)
            throw new ArgumentOutOfRangeException(nameof(regionId), regionId, "区域号必须是非负 long");

        var key = RegionKey.FromId(regionId);
        var suffixTable = SuffixTableForLevel(key.Level);

        ulong hash = Mix((ulong)regionId);
        string first = FirstChars[(int)(hash % (ulong)FirstChars.Length)];
        string second = SecondChars[(int)((hash >> 8) % (ulong)SecondChars.Length)];
        string suffix = suffixTable[(int)((hash >> 16) % (ulong)suffixTable.Length)];

        return first + second + suffix;
    }

    /// <summary>
    /// 区域号是否是一块**结构合法**的区域：面 0–5、层级 0–<see cref="RegionKey.MaxLevel"/>、格号在本层范围内。
    /// <para><b>必须自己拆位，不能借 <see cref="RegionKey.FromId"/>：</b>它的构造函数会直接抛异常
    /// （面 6/7、格号越界都会被拒），而线上来的裸 long 正是要判"能不能用"，抛异常就成了"合法请求打挂处理器"。</para>
    /// </summary>
    public static bool IsValidRegionId(long regionId)
    {
        if (regionId < 0) return false;

        int face = (int)((regionId >> 58) & 0x7);
        int level = (int)((regionId >> 54) & 0xF);
        int x = (int)((regionId >> 27) & 0x7FFFFFF);
        int y = (int)(regionId & 0x7FFFFFF);

        if (face >= CubeSphere.FaceCount) return false;
        if (level > RegionKey.MaxLevel) return false;

        int span = 1 << level;
        return x < span && y < span;
    }

    private static string[] SuffixTableForLevel(int level)
    {
        if (level >= FineLevelThreshold) return FineSuffix;
        if (level >= MidLevelThreshold) return MidSuffix;
        if (level >= CountyLevelThreshold) return CountySuffix;
        return BroadSuffix;
    }

    /// <summary>splitmix64 的终混：把一个 int64 摊成均匀的 64 位，避免低位直接决定所有选字。</summary>
    private static ulong Mix(ulong value)
    {
        ulong z = value + 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
