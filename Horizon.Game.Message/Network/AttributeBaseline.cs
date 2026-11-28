namespace Horizon.Game.Message.Network
{
    /// <summary>
    /// 四维 / 五行「出生资质」—— 客户端与服务端共用的唯一出处。
    /// <para>
    /// <b>2026-11-19 重规划（v1）</b>：这里从"设计稿绝对值"（68/74/88/82 + 12/3/86/5/17）改成
    /// <b>低量纲资质</b>（10/10/10/10 + 每行 3）。旧值的量纲是错的：
    /// 312 点四维 ≈ Lv62 的点池（按 5 点/级），五行里水行单独 86 点使水攻 2580 压过物理攻击，
    /// 于是白板角色 10660 血 / 1330 攻 / 3250 防，而同阶怪只有 100 血 / 10 攻 —— 相差两个数量级，
    /// 装备（+50 血）与怪物（10 攻）双双失去意义。
    /// </para>
    /// <para>
    /// 新口径下：资质只决定"起跑线"，强度由 <b>等级成长</b>（每级自动）与 <b>加点</b>（5 点/级）产出。
    /// 白板角色 ≈ 300 血 / 55 攻 / 32 防，与新手怪（150 血 / 25 攻）同阶。
    /// 改这里等于改全角色出生值，两端同版本部署即可，不需要迁移（存量角色需重置加点）。
    /// </para>
    /// </summary>
    public static class AttributeBaseline
    {
        /// <summary>力量出生资质。</summary>
        public const int Strength = 10;

        /// <summary>根骨 / 体质出生资质（协议里体质字段是 <c>AttributeAllocationData.Health</c>）。</summary>
        public const int Constitution = 10;

        /// <summary>智力出生资质。</summary>
        public const int Intelligence = 10;

        /// <summary>敏捷出生资质。</summary>
        public const int Agility = 10;

        /// <summary>金 出生资质。</summary>
        public const int Metal = 3;

        /// <summary>木 出生资质。</summary>
        public const int Wood = 3;

        /// <summary>水 出生资质。</summary>
        public const int Water = 3;

        /// <summary>火 出生资质。</summary>
        public const int Fire = 3;

        /// <summary>土 出生资质。</summary>
        public const int Earth = 3;

        /// <summary>四维合计（力量 + 根骨 + 智力 + 敏捷）。</summary>
        public const int FourTotal = Strength + Constitution + Intelligence + Agility;

        /// <summary>五行合计（金 + 木 + 水 + 火 + 土）。</summary>
        public const int ElementTotal = Metal + Wood + Water + Fire + Earth;

        /// <summary>五行出生向量（顺序：金 / 木 / 水 / 火 / 土）。每次返回新数组，调用方可随意改写。</summary>
        public static int[] Element() => new[] { Metal, Wood, Water, Fire, Earth };
    }
}
