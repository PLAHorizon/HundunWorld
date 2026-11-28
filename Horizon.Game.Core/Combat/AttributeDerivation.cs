using System;
using Horizon.Game.Message.Combat;
using Horizon.Game.Message.Network;

namespace Horizon.Game.Core.Combat;

/// <summary>
/// 属性加点 → 战斗属性派生的服务端单一来源。
/// <para>
/// <b>2026-11-19 重规划（v1）</b>：本类此前把"设计稿绝对值"当输入，算出白板 10660 血 / 1330 攻 /
/// 3250 防，而同阶怪只有 100 血 / 10 攻 —— 角色与怪物差两个数量级，装备（+50 血）与怪物（10 攻）
/// 双双变成装饰。重规划把强度来源拆成四层：
/// </para>
/// <code>
/// 最终属性 = 出生资质（AttributeBaseline）+ 等级成长（每级自动）+ 加点（5 点/级）+ 装备/增益
/// </code>
/// <para>
/// 白板（Lv1、零加点、裸装）≈ 300 血 / 55 攻 / 32 防，与新手怪（150 血 / 25 攻）同阶；
/// Lv300 满配 ≈ 20000 血 / 2800 攻 / 1700 防，与同阶怪（7900 血 / 2400 攻）同阶。
/// </para>
/// <para>
/// 修改任一常数时客户端镜像（<c>ManagedHundunWorld.Network.AttributeDerivationClient</c>）必须同步，
/// 并优先改这里。长期方向是协议直接下发总值、客户端不再保留镜像公式。
/// </para>
/// </summary>
public static class AttributeDerivation
{
    // ══════════════════════════════════════════════════════════════════
    //  一、出生基数与等级成长
    // ══════════════════════════════════════════════════════════════════

    /// <summary>零属性时的气血基数（叠加出生资质与等级成长之前的"皮囊"）。</summary>
    public const float HealthBaseline = 120f;

    /// <summary>零属性时的内力基数。</summary>
    public const float EnergyBaseline = 60f;

    /// <summary>零属性时的攻击基数。不是 0：空手也能打，只是很弱。</summary>
    public const float AttackBaseline = 10f;

    /// <summary>零属性时的防御基数。</summary>
    public const float DefenseBaseline = 5f;

    // 等级成长：升级本身必须变强。旧口径里等级只发点数，玩家"升了 10 级不加点 = 一点没变"，
    // 强度全押在加点上，于是"白板太强"与"升级无感"是同一枚硬币的两面。
    /// <summary>每级自动提升的气血。</summary>
    public const float HealthPerLevel = 45f;
    /// <summary>每级自动提升的内力。</summary>
    public const float EnergyPerLevel = 12f;
    /// <summary>每级自动提升的攻击。</summary>
    public const float AttackPerLevel = 3.5f;
    /// <summary>每级自动提升的防御。</summary>
    public const float DefensePerLevel = 2.2f;

    /// <summary>每级发放的潜力点（四维 + 五行共用一池）。</summary>
    public const int AllocationPointsPerLevel = 5;

    /// <summary>等级上限（与 <c>ProgressionCurve.MaxLevel</c> 一致）。派生只读它来夹取等级。</summary>
    public const int MaxLevel = 300;

    // ══════════════════════════════════════════════════════════════════
    //  二、四维每点换算
    // ══════════════════════════════════════════════════════════════════
    //
    // 量纲尺度：1 点四维 ≈ 0.5 级的成长量，使"1500 点满级点池"与"300 级等级成长"处于同一量级
    // （等级贡献约 60%、加点约 40%），不会出现"点数堆爆一切"或"点数毫无存在感"。
    //
    // 职责边界（v1 定）：四维只影响通用属性，五行只影响五行三行。旧口径里"木给气血、金给攻击"
    // 与四维高度重叠，点一个属性同时涨五项，无法做 build 取舍。

    /// <summary>力量每点：气血。</summary>
    public const float StrengthHealthPerPoint = 6f;
    /// <summary>力量每点：攻击。</summary>
    public const float StrengthAttackPerPoint = 3f;

    /// <summary>根骨（体质）每点：气血。</summary>
    public const float ConstitutionHealthPerPoint = 12f;
    /// <summary>根骨（体质）每点：通用防御（"气血 · 防御"这行说明的兑现项）。</summary>
    public const float ConstitutionDefensePerPoint = 1.5f;
    /// <summary>根骨（体质）每点：每秒气血回复。</summary>
    public const float HealthRegenPerConstitutionPoint = 0.2f;

    /// <summary>智力每点：内力上限。</summary>
    public const float IntelligenceEnergyPerPoint = 10f;
    /// <summary>智力每点：攻击（内功向，与力量的差距由攻速/技能系数体现）。</summary>
    public const float IntelligenceAttackPerPoint = 1.5f;

    /// <summary>敏捷每点：通用防御。</summary>
    public const float AgilityDefensePerPoint = 1.2f;
    /// <summary>敏捷每点：攻击速度（次/秒）。</summary>
    public const float AgilityAttackSpeedPerPoint = 0.0015f;
    /// <summary>
    /// 攻速上限（次/秒）。全投敏捷（Lv300 约 1500 点）能点到 3.25 次/秒，
    /// 不封顶会让客户端动画与结算节拍同时失真，也会让"敏 build"只用攻速就压过一切。
    /// </summary>
    public const float AttackSpeedCap = 2.6f;

    // ══════════════════════════════════════════════════════════════════
    //  三、五行每点换算（只作用于五行三行）
    // ══════════════════════════════════════════════════════════════════

    /// <summary>五行每点：本行五行攻击。</summary>
    public const float ElementAttackPerPoint = 3f;
    /// <summary>五行每点：本行五行防御（火行同样适用，旧口径的"火防为 0"特例已取消）。</summary>
    public const float ElementDefensePerPoint = 0.5f;
    /// <summary>五行每点：本行破防（抵免被自己克制的那一行防御）。</summary>
    public const float ElementPenetrationPerPoint = 2f;

    // 旧口径里五行各自攻/防不均衡（金 30、木 20、火防 0），理由是"策划未给数值"。
    // 重规划统一为同值：五行差异应由"克制环"体现，而不是"某一行天生更强"。

    // ══════════════════════════════════════════════════════════════════
    //  四、命中 / 闪避（评分制 + 抵消折算）
    // ══════════════════════════════════════════════════════════════════
    //
    // 设计口径（2026-11-19 用户确认）：命中与闪避**相互抵消折算**，不是两次独立掷骰。
    //   实战命中率 = clamp(攻方命中评分 − 守方闪避评分 + 0.05, 0.30, 0.99)
    //
    // 因为两边吃同一个每点系数，同敏对打恒为 90%；敏捷高于对手才有额外收益。
    // 面板显示的是"对同阶平均目标"的实战值（见 Derive 里的 PeerAgility），
    // 所以专精敏捷的 build 会看到命中 99% / 闪避 70%，全投力量的会看到 68% / 30% —— 有变化、不是死值。

    /// <summary>命中评分基线（同敏对打时的实际命中率也由它决定）。</summary>
    public const float BaseHitRating = 0.90f;
    /// <summary>闪避评分基线。</summary>
    public const float BaseDodgeRating = 0.05f;
    /// <summary>敏捷每点提供的命中/闪避评分（两边同值，这是"抵消"成立的前提）。</summary>
    public const float AgilityRatingPerPoint = 0.0006f;

    /// <summary>实战命中率下限（再高闪避也有 30% 能打中）。</summary>
    public const float HitRateFloor = 0.30f;
    /// <summary>实战命中率上限（不存在绝对必中）。</summary>
    public const float HitRateCeiling = 0.99f;

    /// <summary>命中评分（可超过 1.0：表示"打低敏目标更准"，不需要封顶）。</summary>
    public static float HitRating(float agility) => BaseHitRating + agility * AgilityRatingPerPoint;

    /// <summary>闪避评分。</summary>
    public static float DodgeRating(float agility) => BaseDodgeRating + agility * AgilityRatingPerPoint;

    /// <summary>
    /// 两个真实单位之间的实战命中率（战斗结算用这个，不要各掷各的）。
    /// </summary>
    public static float NetHitRate(float attackerAgility, float defenderAgility)
        => Math.Clamp(HitRating(attackerAgility) - DodgeRating(defenderAgility) + 0.05f,
            HitRateFloor, HitRateCeiling);

    /// <summary>
    /// 同阶参考目标的敏捷：假设同级玩家把点池四维均分（每项 5×(Lv-1)/4）。
    /// 面板上的"命中率 / 闪避率"就是对着这条参考线算出来的实战值。
    /// </summary>
    public static float PeerAgility(int level)
    {
        int lv = Math.Clamp(level, 1, MaxLevel);
        return AttributeBaseline.Agility + AllocationPointsPerLevel * (lv - 1) / 4f;
    }

    /// <summary>对同阶参考目标的实战命中率（面板"命中"一栏的值）。</summary>
    public static float HitRateVsPeer(float agility, int level)
        => NetHitRate(agility, PeerAgility(level));

    /// <summary>对同阶参考目标的闪避率（面板"闪避"一栏的值）= 对方打不中的概率。</summary>
    public static float DodgeRateVsPeer(float agility, int level)
        => 1f - NetHitRate(PeerAgility(level), agility);

    // ══════════════════════════════════════════════════════════════════
    //  五、暴击 / 暴伤 / 攻速 / 回复
    // ══════════════════════════════════════════════════════════════════

    /// <summary>裸体基础攻击速度（次/秒）。</summary>
    public const float BaseAttackSpeed = 1.00f;
    /// <summary>暴击率基线（比例制）。</summary>
    public const float BaseCritRate = 0.05f;
    /// <summary>金行每点提供的暴击率。</summary>
    public const float MetalCritRatePerPoint = 0.0008f;
    /// <summary>暴击伤害基线倍率（1.5 = 150%）。</summary>
    public const float BaseCritDamage = 1.5f;
    /// <summary>金行每点提供的暴伤。</summary>
    public const float MetalCritDamagePerPoint = 0.02f;
    /// <summary>暴击率上限（比例制）。</summary>
    public const float CritRateCap = 0.60f;
    /// <summary>每秒气血回复基线。</summary>
    public const float BaseHealthRegen = 2f;
    /// <summary>每秒回复的内力。</summary>
    public const float EnergyRecoveryPerSecond = 10f;

    // ══════════════════════════════════════════════════════════════════
    //  六、幸运（只吃 智力 + 木 + 水，10 ~ 100）
    // ══════════════════════════════════════════════════════════════════
    //
    // 口径（2026-11-19 v2 用户定）：
    //   三项和   = 智力总值 + 木总值 + 水总值
    //   先天幸运 = 10 + 25 × hash01(CharacterId)      → 白板落在 10.00 ~ 35.00，按角色固定
    //   幸运     = 先天幸运 + (100 − 先天幸运) × (1 − e^(−t))
    //   t        = max(0, 三项和 − 16) / 3333          // 16 = 出生资质 智力10 + 木3 + 水3
    //
    // 为什么是渐近式而不是线性：三项和 9999 时约到 95%，**再往上无限趋近 100 但永远不等于 100**
    // （用户原话"大于 9999 才会趋于 100"）。下限 10 与上限 100 都由公式本身保证，不需要额外 clamp。
    //
    // 为什么用角色 Id 的稳定哈希而不是 Random：同一角色每次进场、每台客户端算出来必须是同一个值，
    // 否则服务端按一个数结算爆率、客户端按另一个数显示面板，两边对不上。

    /// <summary>幸运下限（白板、三项和为零时的值）。</summary>
    public const float LuckMin = 10f;

    /// <summary>幸运上限（三项和趋于无穷时的渐近值，实际取不到）。</summary>
    public const float LuckMax = 100f;

    /// <summary>先天幸运的随机跨度：白板幸运落在 [LuckMin, LuckMin + LuckFateSpan)。</summary>
    public const float LuckFateSpan = 25f;

    /// <summary>白板的三项和（智力 10 + 木 3 + 水 3）：低于它不再扣减，直接落在先天幸运上。</summary>
    public const float LuckNeutralSum = AttributeBaseline.Intelligence + AttributeBaseline.Wood + AttributeBaseline.Water;

    /// <summary>幸运增长的尺度常数：三项和 9999 时达到约 95%（1 − e^(−3)），之后渐近 100。</summary>
    public const float LuckScale = 3333f;

    /// <summary>每 1 点幸运提供的爆率加成（加法）：0.01%。</summary>
    public const float LuckDropRatePerPoint = 0.0001f;

    /// <summary>
    /// 角色的"先天幸运"：由角色 Id 决定的稳定随机值，范围 <c>[10, 35)</c>。
    /// <para>
    /// 用 FNV-1a 而不是 <see cref="string.GetHashCode()"/> / <see cref="System.Random"/>：
    /// 前者在不同进程会变（.NET Core 起随机化种子），后者每次调用都变，两者都无法跨端对齐。
    /// </para>
    /// </summary>
    public static float LuckFate(ulong characterId)
    {
        ulong h = 14695981039346656037UL;
        ulong x = characterId;
        for (int i = 0; i < 8; i++)
        {
            h ^= (x & 0xFF);
            h *= 1099511628211UL;
            x >>= 8;
        }
        return LuckMin + LuckFateSpan * ((h >> 11) / (float)(1UL << 53));
    }

    /// <summary>
    /// 按"智力 + 木 + 水 三项和"算幸运（<paramref name="fate"/> 传 <see cref="LuckFate(ulong)"/>）。
    /// </summary>
    public static float LuckFromSum(float intelligence, float wood, float water, float fate)
    {
        float baseLuck = fate > 0f ? Math.Clamp(fate, LuckMin, LuckMax - 0.01f) : LuckMin;
        float sum = intelligence + wood + water;
        float t = Math.Max(0f, sum - LuckNeutralSum) / LuckScale;
        float grown = 1f - MathF.Exp(-t);
        float luck = baseLuck + (LuckMax - baseLuck) * grown;
        return Math.Clamp(luck, LuckMin, LuckMax);
    }

    /// <summary>
    /// 幸运带来的爆率加成（<b>加法</b>）：<c>实际爆率 = 原始爆率 + 幸运 × 0.01%</c>。
    /// </summary>
    public static float LuckDropBonus(float luck) => Math.Max(0f, luck) * LuckDropRatePerPoint;

    // ══════════════════════════════════════════════════════════════════
    //  六之二、成长率（1.0000 ~ 9.0000，中项 3.512）
    // ══════════════════════════════════════════════════════════════════
    //
    //   成长率 = 1 + 8 × t^1.663，  t = (Level − 1) / (MaxLevel − 1)
    //
    // 指数由"中项 = 3.512"反解：(3.512 − 1) / 8 = 0.314 → p = ln0.314 / ln0.5 ≈ 1.663。
    // Lv1 = 1.0000（零成长）、Lv150 = 3.5122、Lv300 = 9.0000。
    //
    // 与 v1 的"潜力完成度"区别：潜力完成度随"点没点完"波动（满级不点 = 0%），玩家会以为角色废了；
    // 成长率只随等级走，同级的两个角色成长率相同，是纯粹的"养成阶段"读数。

    /// <summary>成长率下限（Lv1）。</summary>
    public const float GrowthRateMin = 1f;

    /// <summary>成长率上限（Lv300）。</summary>
    public const float GrowthRateMax = 9f;

    /// <summary>成长率曲线的指数（由中项 3.512 反解，见上方注释）。</summary>
    public const float GrowthRateExponent = 1.663f;

    /// <summary>某等级的成长率（1.0000 ~ 9.0000）。</summary>
    public static float GrowthRateOf(int level)
    {
        int lv = Math.Clamp(level, 1, MaxLevel);
        float t = (lv - 1) / (float)(MaxLevel - 1);
        return GrowthRateMin + (GrowthRateMax - GrowthRateMin) * MathF.Pow(t, GrowthRateExponent);
    }

    // ══════════════════════════════════════════════════════════════════
    //  七、五行属性值（亲和）→ 三行兜底
    // ══════════════════════════════════════════════════════════════════
    //
    // 属性表的三组列（*_attack / *_resistance / *_penetration）无写入方，装备/宝石的亲和只喂雷达图，
    // 一点不进战斗。兜底规则：等效点数 = 亲和 ÷ 10，按每点换算折成三行后取半额，再与聚合结果逐行取高。
    // 这样"加点全额层"永远不会被半额兜底压低，兜底只把原本不进战斗的亲和按半份补进来。

    /// <summary>多少个五行属性值（亲和）折算成 1 个等效加点。</summary>
    public const float AffinityPerEquivalentPoint = 10f;

    /// <summary>兜底生效比例：半额。改这里等于改整个五行伤害地板，两端必须同步。</summary>
    public const float AffinityFallbackRatio = 0.5f;

    // ══════════════════════════════════════════════════════════════════
    //  八、总值视图
    // ══════════════════════════════════════════════════════════════════

    /// <summary>四维 / 五行<b>总值</b>（出生资质 + 权威加点）。</summary>
    public readonly struct AttributeTotals
    {
        /// <summary>力量总值。</summary>
        public float Strength { get; init; }
        /// <summary>根骨（体质）总值。</summary>
        public float Constitution { get; init; }
        /// <summary>智力总值。</summary>
        public float Intelligence { get; init; }
        /// <summary>敏捷总值。</summary>
        public float Agility { get; init; }
        /// <summary>木总值（幸运的三项输入之一）。</summary>
        public float Wood { get; init; }
        /// <summary>水总值（幸运的三项输入之一）。</summary>
        public float Water { get; init; }
        /// <summary>五行总值（金 + 木 + 水 + 火 + 土）。</summary>
        public float ElementSum { get; init; }
    }

    /// <summary>出生资质 + 权威加点 → 四维/五行总值。</summary>
    public static AttributeTotals Totals(AttributeAllocationData? allocation)
    {
        var a = allocation ?? new AttributeAllocationData();
        return new AttributeTotals
        {
            Strength = AttributeBaseline.Strength + a.Strength,
            Constitution = AttributeBaseline.Constitution + a.Health,
            Intelligence = AttributeBaseline.Intelligence + a.Intelligence,
            Agility = AttributeBaseline.Agility + a.Agility,
            Wood = AttributeBaseline.Wood + a.Wood,
            Water = AttributeBaseline.Water + a.Water,
            ElementSum = AttributeBaseline.ElementTotal + a.Metal + a.Wood + a.Water + a.Fire + a.Earth,
        };
    }

    /// <summary>
    /// 「资质 + 加点」合成一份等效分配：<b>所有派生公式都吃这一份</b>。
    /// <para>
    /// 加点表只记"玩家点上去的那部分"，而界面上显示的四维是"资质 + 加点"。
    /// 早先派生只看加点，于是新角色面板上写着力量 68 / 根骨 74，攻击却还是缺省的 50 ——
    /// 初始属性一点都没折算。现在把资质并进同一个输入。
    /// </para>
    /// </summary>
    public static AttributeAllocationData TotalAllocation(AttributeAllocationData? allocation)
    {
        var a = allocation ?? new AttributeAllocationData();
        return new AttributeAllocationData
        {
            Strength = AttributeBaseline.Strength + a.Strength,
            Agility = AttributeBaseline.Agility + a.Agility,
            // 协议里体质字段是 Health，基线表里叫 Constitution —— 名字不同，同一条轴。
            Health = AttributeBaseline.Constitution + a.Health,
            Intelligence = AttributeBaseline.Intelligence + a.Intelligence,
            Metal = AttributeBaseline.Metal + a.Metal,
            Wood = AttributeBaseline.Wood + a.Wood,
            Water = AttributeBaseline.Water + a.Water,
            Fire = AttributeBaseline.Fire + a.Fire,
            Earth = AttributeBaseline.Earth + a.Earth,
        };
    }

    // ══════════════════════════════════════════════════════════════════
    //  九、派生主函数
    // ══════════════════════════════════════════════════════════════════

    /// <summary>
    /// 服务端生命上限的唯一算法。
    /// <para>
    /// <paramref name="rowMaxHealth"/> 大于 0 视为"这一列已被权威写过完整上限"（<c>RefreshServerHealthPoolAsync</c>
    /// 写的是含等级/加点/装备的最终值），此时<b>不再叠加任何派生</b> —— 旧实现会再加一份加点与装备，
    /// 每刷新一次血池就多叠一层，低量纲下这种翻倍会直接毁掉平衡。
    /// </para>
    /// </summary>
    public static float DeriveMaxHealth(AttributeAllocationData? allocation, int level = 1,
        float rowMaxHealth = 0f, float equipmentMaxHealth = 0f)
    {
        if (rowMaxHealth > 0f) return rowMaxHealth;
        return HealthBaseline + Derive(allocation, level).MaxHealthBonus + equipmentMaxHealth;
    }

    /// <summary>
    /// 由「出生资质 + 加点总值 + 等级成长」派生战斗属性。
    /// <para>
    /// 返回的 <see cref="DerivedBonuses.MaxHealthBonus"/> / <c>AttackBonus</c> / <c>DefenseBonus</c>
    /// <b>已经包含等级成长</b>（名字沿用历史字段，语义是"叠加在基数之上的全部增量"）。
    /// </para>
    /// </summary>
    /// <param name="allocation">服务端权威加点（只有玩家点的部分，不含资质）</param>
    /// <param name="level">角色等级（决定自动成长量）</param>
    /// <param name="luckFate">先天幸运（<see cref="LuckFate(ulong)"/>）；0 = 按幸运下限 10 处理</param>
    public static DerivedBonuses Derive(AttributeAllocationData? allocation, int level = 1, float luckFate = 0f)
    {
        var raw = allocation ?? new AttributeAllocationData();
        var a = TotalAllocation(raw);          // 总值：资质 + 加点
        var total = Totals(raw);               // 同一份总值的结构化视图（幸运用）
        int lv = Math.Clamp(level, 1, MaxLevel);
        float grown = lv - 1;                  // Lv1 = 0 级成长

        return new DerivedBonuses
        {
            MaxHealthBonus = a.Strength * StrengthHealthPerPoint
                           + a.Health * ConstitutionHealthPerPoint
                           + grown * HealthPerLevel,
            AttackBonus = a.Strength * StrengthAttackPerPoint
                        + a.Intelligence * IntelligenceAttackPerPoint
                        + grown * AttackPerLevel,
            DefenseBonus = a.Health * ConstitutionDefensePerPoint
                         + a.Agility * AgilityDefensePerPoint
                         + grown * DefensePerLevel,
            MaxEnergyBonus = a.Intelligence * IntelligenceEnergyPerPoint
                           + grown * EnergyPerLevel,
            CritRateBonus = a.Metal * MetalCritRatePerPoint,
            CritDamageBonus = a.Metal * MetalCritDamagePerPoint,
            // 神识 / 智慧 / 精神：只做展示口径，不参与任何结算。
            // 旧口径"神识 = 智力×3"曾用来喂命中，会让命中直接溢出；v1 已彻底断开，改由敏捷评分制接管。
            Spirit = a.Intelligence * 10f,
            Wisdom = a.Intelligence * 1f,
            Perception = a.Intelligence * 3f,
            // 幸运：只吃 智力 + 木 + 水 三项总值，白板由角色 Id 决定落在 10~35。
            Luck = LuckFromSum(total.Intelligence, total.Wood, total.Water, luckFate),
            // 成长率（v2 改语义）：1.0000 ~ 9.0000 的等级幂曲线，中项（Lv150）恰好 3.512。
            // 纯展示量，不参与任何结算。
            GrowthRate = GrowthRateOf(lv),
            AttackSpeed = Math.Min(AttackSpeedCap, BaseAttackSpeed + a.Agility * AgilityAttackSpeedPerPoint),
            // 面板显示"对同阶平均目标"的实战值（见 PeerAgility 注释）；战斗结算走 NetHitRate 的双向真实取值。
            HitRate = a.Agility == 0f ? BaseHitRating : HitRateVsPeer(a.Agility, lv),
            CritRate = Math.Min(CritRateCap, BaseCritRate + a.Metal * MetalCritRatePerPoint),
            CritDamage = BaseCritDamage + a.Metal * MetalCritDamagePerPoint,
            DodgeRate = a.Agility == 0f ? 1f - BaseHitRating : DodgeRateVsPeer(a.Agility, lv),
            HealthRegen = BaseHealthRegen + a.Health * HealthRegenPerConstitutionPoint,
            EnergyRegen = EnergyRecoveryPerSecond,
        };
    }

    /// <summary>潜力完成度（比例制）：已用点数 ÷ 当前等级点池。0 = 一点没加，1 = 本级点数用尽。</summary>
    public static float PotentialCompletion(AttributeAllocationData? allocation, int level)
    {
        var a = allocation ?? new AttributeAllocationData();
        int pool = AllocationPointsPerLevel * Math.Clamp(level, 1, MaxLevel);
        if (pool <= 0) return 0f;
        int spent = a.Strength + a.Agility + a.Health + a.Intelligence
                  + a.Metal + a.Wood + a.Water + a.Fire + a.Earth;
        return Math.Clamp(spent / (float)pool, 0f, 1f);
    }

    /// <summary>加点派生的战斗属性增量（<b>已含等级成长</b>）。</summary>
    public readonly struct DerivedBonuses
    {
        /// <summary>气血增量 = 力量×6 + 根骨×12 + 等级成长。</summary>
        public float MaxHealthBonus { get; init; }
        /// <summary>攻击增量 = 力量×3 + 智力×1.5 + 等级成长。</summary>
        public float AttackBonus { get; init; }
        /// <summary>防御增量 = 根骨×1.5 + 敏捷×1.2 + 等级成长。</summary>
        public float DefenseBonus { get; init; }
        /// <summary>内力增量 = 智力×10 + 等级成长。</summary>
        public float MaxEnergyBonus { get; init; }
        /// <summary>暴击率加成（比例制）。</summary>
        public float CritRateBonus { get; init; }
        /// <summary>暴伤加成（叠加在 1.5 基础倍率上）。</summary>
        public float CritDamageBonus { get; init; }
        /// <summary>精神（智力×10）。纯展示。</summary>
        public float Spirit { get; init; }
        /// <summary>智慧（智力×1）。纯展示。</summary>
        public float Wisdom { get; init; }
        /// <summary>神识（智力×3）。纯展示，<b>不再参与命中</b>。</summary>
        public float Perception { get; init; }
        /// <summary>幸运值（四维总值加权 + 五行总值加权）。</summary>
        public float Luck { get; init; }

        /// <summary>
        /// 成长率（1.0000 ~ 9.0000）：等级幂曲线，中项（Lv150）3.512。
        /// <para>纯展示量，不参与战斗结算。</para>
        /// </summary>
        public float GrowthRate { get; init; }

        /// <summary>攻击速度（次/秒）。</summary>
        public float AttackSpeed { get; init; }

        /// <summary>命中率：<b>对同阶平均目标的实战值</b>（不是自身评分，见 <see cref="PeerAgility"/>）。</summary>
        public float HitRate { get; init; }

        /// <summary>暴击率（比例制，已封顶）。</summary>
        public float CritRate { get; init; }

        /// <summary>暴击伤害倍率。</summary>
        public float CritDamage { get; init; }

        /// <summary>闪避率：<b>对同阶平均目标的实战值</b>。</summary>
        public float DodgeRate { get; init; }

        /// <summary>每秒气血回复。</summary>
        public float HealthRegen { get; init; }

        /// <summary>每秒内力回复。</summary>
        public float EnergyRegen { get; init; }

        public static readonly DerivedBonuses Zero = new();
    }

    // ══════════════════════════════════════════════════════════════════
    //  十、五行三行
    // ══════════════════════════════════════════════════════════════════

    /// <summary>
    /// 由「资质 + 加点」派生的五行三行（攻/防/破防）。
    /// <para>
    /// 行号约定（1..5 = 金木水火土）：攻击与防御落在"本行"，破防也存于本行，
    /// 但按 <see cref="ElementalDamageResolver.OvercomeBy"/> 抵免被自己克制的那一行防御。
    /// </para>
    /// </summary>
    public static ElementVectors DeriveElementVectors(AttributeAllocationData? allocation)
    {
        var a = TotalAllocation(allocation);
        return new ElementVectors
        {
            Attack = new ElementStatVector(a.Metal, a.Wood, a.Water, a.Fire, a.Earth) * ElementAttackPerPoint,
            Defense = new ElementStatVector(a.Metal, a.Wood, a.Water, a.Fire, a.Earth) * ElementDefensePerPoint,
            Penetration = new ElementStatVector(a.Metal, a.Wood, a.Water, a.Fire, a.Earth) * ElementPenetrationPerPoint,
        };
    }

    /// <summary>由加点派生的五行属性值（亲和）向量：每点 +10 亲和（雷达图口径）。</summary>
    public static ElementStatVector AffinityFromAllocation(AttributeAllocationData? allocation)
    {
        var a = TotalAllocation(allocation);
        return new ElementStatVector(a.Metal, a.Wood, a.Water, a.Fire, a.Earth) * AffinityPerEquivalentPoint;
    }

    /// <summary>五行属性值（亲和）向量 → 兜底的三行。逐行按各自的每点换算折算后取半额。</summary>
    public static ElementVectors DeriveAffinityFallback(ElementStatVector affinity)
    {
        var points = affinity * (1f / AffinityPerEquivalentPoint) * AffinityFallbackRatio;
        return new ElementVectors
        {
            Attack = points * ElementAttackPerPoint,
            Defense = points * ElementDefensePerPoint,
            Penetration = points * ElementPenetrationPerPoint,
        };
    }

    /// <summary>逐行取较高地合并两份三行（兜底并入聚合结果的唯一入口）。</summary>
    public static ElementVectors MaxVectors(ElementVectors a, ElementVectors b) => new()
    {
        Attack = MaxRow(a.Attack, b.Attack),
        Defense = MaxRow(a.Defense, b.Defense),
        Penetration = MaxRow(a.Penetration, b.Penetration),
    };

    private static ElementStatVector MaxRow(ElementStatVector a, ElementStatVector b)
        => new(Math.Max(a.Metal, b.Metal), Math.Max(a.Wood, b.Wood), Math.Max(a.Water, b.Water),
               Math.Max(a.Fire, b.Fire), Math.Max(a.Earth, b.Earth));

    /// <summary>一个来源贡献的五行三行（攻/防/破防）。</summary>
    public readonly struct ElementVectors
    {
        public ElementStatVector Attack { get; init; }
        public ElementStatVector Defense { get; init; }
        public ElementStatVector Penetration { get; init; }

        public static readonly ElementVectors Zero = new();
    }

    // ══════════════════════════════════════════════════════════════════
    //  十一、缺省值（角色表读不到该行时用什么）
    // ══════════════════════════════════════════════════════════════════

    /// <summary>角色表缺行/缺列时的通用攻击基值。</summary>
    public const float DefaultBaseAttack = 10f;

    /// <summary>角色表缺行/缺列时的通用防御基值。</summary>
    public const float DefaultBaseDefense = 5f;

    /// <summary>
    /// 防御减伤曲线的斜率常数：<c>减伤 = 防御 / (防御 + K)</c>，<b>K 随等级走</b>。
    /// <para>
    /// 固定 K 在低量纲体系里必然失效：K=100 时 Lv1（防御 32）减伤 24%（合理），
    /// 但 Lv300（防御 1697）减伤 94% —— 怪打上来只剩 6%，高等级角色变成无敌。
    /// 让 K 随等级线性长（Lv1 155 / Lv300 1650），同阶减伤稳定落在 17%~51%，
    /// 与"杀怪 6 下、挨打 17 下"的节奏锚点一致。
    /// </para>
    /// </summary>
    public const float DefenseCurveBase = 150f;

    /// <summary>每级给减伤曲线常数增加的量。</summary>
    public const float DefenseCurvePerLevel = 5f;

    /// <summary>某等级下应使用的防御减伤曲线常数。</summary>
    public static float DefenseCurveConstantFor(int level)
        => DefenseCurveBase + DefenseCurvePerLevel * Math.Clamp(level, 1, MaxLevel);

    // ══════════════════════════════════════════════════════════════════
    //  十一、战力总评（面板展示量）
    // ══════════════════════════════════════════════════════════════════
    //
    // 协议里的 <c>CombatPower</c> 此前<b>从无写入方</b>：画像里恒为 0，
    // 行囊「战力总评」与角色面板「战力」只能显示「—」。
    // 权重不是新设计，直接沿用 Flax 客户端既有口径
    //（<c>CharacterViewModel.RecalculateCombatPower</c>：攻×2 + 防×3 + 血×0.5），
    // 放到服务端只是为了"两端同一份数字"，纯展示、不参与任何战斗结算。

    /// <summary>战力权重：攻击。</summary>
    public const float CombatPowerAttackWeight = 2f;

    /// <summary>战力权重：防御。</summary>
    public const float CombatPowerDefenseWeight = 3f;

    /// <summary>战力权重：气血上限。</summary>
    public const float CombatPowerHealthWeight = 0.5f;

    /// <summary>战力总评 = 攻 × 2 + 防 × 3 + 气血上限 × 0.5（四舍五入为整数）。</summary>
    public static int CombatPowerOf(float attack, float defense, float maxHealth)
    {
        float value = MathF.Max(0f, attack) * CombatPowerAttackWeight
                    + MathF.Max(0f, defense) * CombatPowerDefenseWeight
                    + MathF.Max(0f, maxHealth) * CombatPowerHealthWeight;
        return (int)MathF.Round(value, MidpointRounding.AwayFromZero);
    }

    // ══════════════════════════════════════════════════════════════════
    //  十二、旧名兼容（数值已随重规划变更，名字保留以免调用点散落）
    // ══════════════════════════════════════════════════════════════════
    //
    // v1 取消了"金木水火土各行不同换算"与"五行给通用气血/内力/攻击"的旧口径，
    // 也取消了"命中/闪避百分比逐点叠加"（改评分制）。下列别名只为让既有调用点继续编译，
    // 语义已统一：五行三行同值、命中闪避同系数。新代码请直接用上面的一等常量。

    /// <summary>旧名：生命上限基数。现等于 <see cref="HealthBaseline"/>。</summary>
    public const float HealthBaseValue = HealthBaseline;
    /// <summary>旧名：内力上限基数。现等于 <see cref="EnergyBaseline"/>。</summary>
    public const float EnergyBaseValue = EnergyBaseline;

    /// <summary>旧名：命中率基线（评分制下变成评分基线）。</summary>
    public const float BaseHitRate = BaseHitRating;
    /// <summary>旧名：闪避率基线（评分制下变成评分基线）。</summary>
    public const float BaseDodgeRate = BaseDodgeRating;
    /// <summary>旧名：敏捷每点命中（已合并进评分系数）。</summary>
    public const float AgilityHitRatePerPoint = AgilityRatingPerPoint;
    /// <summary>旧名：敏捷每点闪避（已合并进评分系数）。</summary>
    public const float AgilityDodgeRatePerPoint = AgilityRatingPerPoint;

    /// <summary>旧名：金行每点五行攻击。</summary>
    public const float MetalElementAttackPerPoint = ElementAttackPerPoint;
    /// <summary>旧名：木行每点五行攻击。</summary>
    public const float WoodElementAttackPerPoint = ElementAttackPerPoint;
    /// <summary>旧名：水行每点五行攻击。</summary>
    public const float WaterElementAttackPerPoint = ElementAttackPerPoint;
    /// <summary>旧名：火行每点五行攻击。</summary>
    public const float FireElementAttackPerPoint = ElementAttackPerPoint;
    /// <summary>旧名：土行每点五行攻击。</summary>
    public const float EarthElementAttackPerPoint = ElementAttackPerPoint;

    /// <summary>旧名：金行每点五行防御。</summary>
    public const float MetalElementDefensePerPoint = ElementDefensePerPoint;
    /// <summary>旧名：木行每点五行防御。</summary>
    public const float WoodElementDefensePerPoint = ElementDefensePerPoint;
    /// <summary>旧名：水行每点五行防御。</summary>
    public const float WaterElementDefensePerPoint = ElementDefensePerPoint;
    /// <summary>旧名：火行每点五行防御（旧口径为 0，v1 已统一）。</summary>
    public const float FireElementDefensePerPoint = ElementDefensePerPoint;
    /// <summary>旧名：土行每点五行防御。</summary>
    public const float EarthElementDefensePerPoint = ElementDefensePerPoint;

    /// <summary>旧名：智力每点精神（纯展示）。</summary>
    public const float IntelligenceSpiritPerPoint = 10f;
    /// <summary>旧名：智力每点智慧（纯展示）。</summary>
    public const float IntelligenceWisdomPerPoint = 1f;
    /// <summary>旧名：智力每点神识（纯展示，<b>不再参与命中</b>）。</summary>
    public const float IntelligencePerceptionPerPoint = 3f;
    /// <summary>旧名：木行每点气血（v1 取消五行给通用属性）。</summary>
    public const float WoodHealthPerPoint = 0f;
    /// <summary>旧名：水行每点内力（v1 取消五行给通用属性）。</summary>
    public const float WaterEnergyPerPoint = 0f;
    /// <summary>旧名：金行每点通用攻击（v1 取消五行给通用属性）。</summary>
    public const float MetalAttackPerPoint = 0f;
    /// <summary>旧名：土行每点通用防御（v1 取消五行给通用属性）。</summary>
    public const float EarthDefensePerPoint = 0f;

    /// <summary>旧名：成长率基线（v1 改为潜力完成度，基线不存在了，保留 0 以免旧调用点算出 100%）。</summary>
    public const float GrowthRateBase = 0f;
    /// <summary>旧名：四维每点成长率（v1 已废弃）。</summary>
    public const float GrowthPerFourPoint = 0f;
    /// <summary>旧名：五行每点成长率（v1 已废弃）。</summary>
    public const float GrowthPerElementPoint = 0f;
}
