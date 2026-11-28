using System;

namespace Horizon.Orleans.Grains
{
    /// <summary>
    /// 角色成长曲线：经验 → 等级。纯函数，方便把数值钉在回归测试里。
    /// <para>
    /// 为什么要有这么一个类：`CharacterEntity.experience` 列一直在，但创建时被置 0 后**全仓再无任何写入方**，
    /// 也没有升等逻辑；而 §14 的黄/玄/地/天阶门槛读的是 `learn_level_require`。等级不可变，
    /// 等于整条阶梯（除白阶）在游戏里根本不可达——门槛写得再对也只是装饰。
    /// </para>
    /// <para>
    /// 曲线本身是**可调的默认值**，不是最终平衡：当前口径是<b>分档等比增长</b>
    /// （每 10 级换一档倍率，1.68 → 1.30 → 1.18 → 1.10 → 1.07 → 尾档 ≈1.042），
    /// 终点 Lv300 = 1.86×10¹¹。
    /// 之所以写成纯函数并把上限钉住：升等一旦能被一次超大经验一口气推过上限，
    /// "等级门槛"就会被一条奖励直接跳过，而那正是它要挡的东西。
    /// </para>
    /// </summary>
    public static class ProgressionCurve
    {
        /// <summary>
        /// 等级上限 = 300，对齐方案 §2.1 的阶梯顶（道阶 "Lv300 + 前置"，混沌终式同 300）。
        /// 上限取在这里而不是取"某个更大数"：阶梯最高门槛就是 300，再往上的等级没有任何一张表在读它，
        /// 只会让经验条变成一个无人解释的大数。
        /// </summary>
        public const int MaxLevel = 300;

        /// <summary>经验单位：1 级升 2 级所需经验，也是整张递增表的起点。</summary>
        public const long BaseExp = 100;

        /// <summary>相邻两级经验倍率：Lv1–11 为 1.68，之后每 10 级一档突降（1.30→1.18→1.10→1.07），再稳定在尾档。</summary>
        public const double StartStepRatio = 1.68;
        /// <summary>
        /// 尾段倍率：由「Lv300 升 301 级需 1.86×10¹¹」反推校准（≈1.042017）。
        /// <para>
        /// 为什么不是一路降到 0.068：从 100 涨到 1.86×10¹¹ 共 299 级，几何平均倍率只能是 1.0742；
        /// 倍率一旦跌破 1，需求就会在中段冲到 10¹⁸ 量级再回落（撞 long 上限）。要单调递增又命中终点，
        /// 尾段必须保持在 1.0 以上，这里取反推值。
        /// </para>
        /// </summary>
        public const double TailStepRatio = 1.042017004039;

        /// <summary>每多少级换一档倍率。</summary>
        public const int LevelsPerBand = 10;

        /// <summary>
        /// 1..300 级"升到下一级所需经验"查表（类型初始化时算一次，纯确定值）。
        /// <para>
        /// 递推口径：<c>需求(L+1) = 需求(L) × 档位倍率(L)</c>；档位 = <c>(L − 1) / 10</c>，
        /// 档位倍率见 <see cref="StepRatioForBand"/>。终点 Lv300 恰好 1.86×10¹¹。
        /// </para>
        /// </summary>
        private static readonly long[] ExpToNextTable = BuildExpTable();

        private static long[] BuildExpTable()
        {
            var table = new long[MaxLevel + 1];
            table[1] = BaseExp;
            for (int level = 2; level <= MaxLevel; level++)
            {
                int from = level - 1;   // 上一级（倍率按"当前等级"所在档位取）
                double ratio = StepRatioForBand((from - 1) / LevelsPerBand);
                double next = table[level - 1] * ratio;

                // 饱和：极端配置下高段单级需求可能越过 long/4，宁可"永远升不上去"也不回绕成负数。
                table[level] = next >= long.MaxValue / 4
                    ? long.MaxValue / 4
                    : (long)Math.Round(next, MidpointRounding.AwayFromZero);
            }

            return table;
        }

        /// <summary>档位倍率：第 0 档 1.68，随后每 10 级突降一次，第 5 档起稳定在尾档。</summary>
        private static double StepRatioForBand(int band) => band switch
        {
            0 => StartStepRatio,
            1 => 1.30,
            2 => 1.18,
            3 => 1.10,
            4 => 1.07,
            _ => TailStepRatio,
        };

        /// <summary>
        /// 升到下一级所需经验（1..300 级查表）。
        /// <para>
        /// 数值节奏：Lv2 168、Lv10 10,650、Lv11 17,892、Lv20 189,740、Lv30 1,094,056、
        /// Lv50 6,156,057、Lv100 49,493,907、Lv150 387,518,146、Lv200 30.3 亿、
        /// Lv250 237.6 亿、Lv300 1.86×10¹¹。倍率每 10 级突降一次（1.68→1.30→1.18→1.10→1.07→尾档）。
        /// </para>
        /// </summary>
        public static long ExpToNext(int level)
        {
            if (level < 1) level = 1;
            if (level > MaxLevel) level = MaxLevel;
            return ExpToNextTable[level];
        }

        /// <summary>
        /// 把一笔经验结算成"新等级 + 余量"。可一次跨多级（每级都扣掉当级需求）。
        /// 到 <see cref="MaxLevel"/> 后等级不再上涨，但经验<b>继续累积</b>：
        /// 300 级后经验条不再展示，这份经验仍要能折算成修为用于研习武学。
        /// </summary>
    public static (int Level, long Experience, int LevelsGained) ApplyExp(int level, long experience, long amount)
        {
            if (amount <= 0) return (Math.Max(1, level), Math.Max(0L, experience), 0);

            int current = Math.Clamp(level < 1 ? 1 : level, 1, MaxLevel);
            // 饱和相加：极端配置下经验余量可能接近上限，直接相加会溢出成负数。
            long carried = Math.Max(0L, experience);
            long exp = amount > long.MaxValue - carried ? long.MaxValue : carried + amount;
            int gained = 0;

            while (current < MaxLevel && exp >= ExpToNext(current))
            {
                exp -= ExpToNext(current);
                current++;
                gained++;
            }

            return (current, exp, gained);
        }

        /// <summary>
        /// 各阶的起等级（方案 §2.1：白 Lv1 / 黄 Lv31 / 玄 Lv76 / 地 Lv131 / 天 Lv201 / 道 Lv300），
        /// 下标即阶序 1..6。与技能表的 <c>learn_realm_require</c> 用同一套编号。
        /// </summary>
        public static readonly int[] StageStartLevels = { 1, 1, 31, 76, 131, 201, 300 };

        /// <summary>由等级推导境界（阶序 1..6）。等级是唯一来源，所以两条轴不可能互相矛盾。</summary>
        public static int RealmForLevel(int level)
        {
            int realm = 1;
            for (int i = 1; i < StageStartLevels.Length; i++)
            {
                if (level >= StageStartLevels[i]) realm = i;
            }
            return realm;
        }

        /// <summary>某境界（阶序）对应的起等级，用于把"还差多少"讲成人话。</summary>
        public static int StartLevelForRealm(int realm)
            => realm >= 1 && realm < StageStartLevels.Length ? StageStartLevels[realm] : 1;

        /// <summary>
        /// 境界门槛判定。表里 <c>learn_realm_require</c> 有值却没人判过——数据在、代码不判，
        /// 表现就是"这一阶的门槛好像生效了又没有"，比压根没这列更难查。
        /// <para>
        /// 之所以按等级派生而不是读角色身上的 RealmLevel：那条列同样没有任何写入方，
        /// 拿一个没人维护的数去卡玩家，只会把可达的内容判成不可达。
        /// </para>
        /// </summary>
        public static string? RealmBlocker(int level, int realmRequire)
        {
            if (realmRequire <= 0) return null;
            int realm = RealmForLevel(level);
            if (realm >= realmRequire) return null;
            return $"境界不足：需 {realmRequire} 阶（Lv{StartLevelForRealm(realmRequire)} 起），当前 {realm} 阶";
        }
    }
}
