using Horizon.Game.Message.Enums;

namespace Horizon.Orleans.Grains
{
    /// <summary>
    /// 世代规则纯函数：阶段派发、解锁等级、槽位上限、境界系数、能量开关与门禁文案的唯一真相。
    /// 数值口径见 design.md §2.1.1 阶段表，禁止在别处复制。
    /// </summary>
    public static class EraCatalog
    {
        /// <summary>某阶段的槽位上限；动作槽恒 4，不随阶段增减。</summary>
        public readonly record struct SlotCapsSet(int Active, int Heart, int Ultimate, int Lightness, int Actions);

        /// <summary>等级 → 阶段。按 300 级上限拉伸：1–30/31–90/91–165/166–255/256–300，越界钳制到 1..300。</summary>
        public static SkillEra EraForLevel(int level)
        {
            if (level < 1) level = 1;
            if (level > 300) level = 300;

            if (level <= 30) return SkillEra.Flesh;
            if (level <= 90) return SkillEra.Inner;
            if (level <= 165) return SkillEra.Grandmaster;
            if (level <= 255) return SkillEra.Xianxia;
            return SkillEra.Immortal;
        }

        public static int UnlockLevel(SkillEra era) => era switch
        {
            SkillEra.Flesh => 1,
            SkillEra.Inner => 31,
            SkillEra.Grandmaster => 91,
            SkillEra.Xianxia => 166,
            SkillEra.Immortal => 256,
            _ => 1,
        };

        public static bool IsUnlocked(SkillEra era, int level) => level >= UnlockLevel(era);

        public static SlotCapsSet SlotCaps(SkillEra era) => era switch
        {
            SkillEra.Flesh => new SlotCapsSet(0, 0, 0, 0, 4),
            SkillEra.Inner => new SlotCapsSet(4, 1, 0, 1, 4),
            SkillEra.Grandmaster => new SlotCapsSet(6, 1, 1, 1, 4),
            SkillEra.Xianxia => new SlotCapsSet(8, 2, 1, 1, 4),
            SkillEra.Immortal => new SlotCapsSet(10, 2, 2, 1, 4),
            _ => new SlotCapsSet(0, 0, 0, 0, 4),
        };

        public static float RealmCoef(SkillEra era) => era switch
        {
            SkillEra.Flesh => 1.0f,
            SkillEra.Inner => 1.5f,
            SkillEra.Grandmaster => 3.0f,
            SkillEra.Xianxia => 8.0f,
            SkillEra.Immortal => 20.0f,
            _ => 1.0f,
        };

        public static bool EnergyUnlocked(SkillEra era) => era >= SkillEra.Inner;

        public static string NameOf(SkillEra era) => era switch
        {
            SkillEra.Flesh => "肉身期",
            SkillEra.Inner => "内力期",
            SkillEra.Grandmaster => "宗师期",
            SkillEra.Xianxia => "仙侠期",
            SkillEra.Immortal => "凡人修仙期",
            _ => "肉身期",
        };

        public static string? GateBlocker(SkillEra era, int level) =>
            IsUnlocked(era, level)
                ? null
                : $"尚未踏入{NameOf(era)}：需 Lv{UnlockLevel(era)}（当前 Lv{level}）";
    }
}