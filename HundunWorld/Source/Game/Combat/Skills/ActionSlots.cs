using System.Collections.Generic;
using System.Linq;
using Horizon.Game.Message.Enums;

namespace HundunWorld.Game.Combat.Skills
{
    /// <summary>
    /// 肉身期固定 4 个动作槽的类型。编号即键位，与 skill_key_slot 的 0..3 一致。
    /// </summary>
    public enum ActionSlotKind
    {
        Light = 0,
        Heavy = 1,
        Block = 2,
        Dodge = 3,
    }

    /// <summary>
    /// 动作槽的键位映射与模板采集。动作槽恒为 4 个，不随世代增减。
    /// </summary>
    public static class ActionSlots
    {
        /// <summary>动作槽数量（恒 4）。</summary>
        public const int ActionSlotCount = 4;

        /// <summary>动作类型对应的键位索引（0..3）。</summary>
        public static int KeySlotOf(ActionSlotKind kind) => (int)kind;

        /// <summary>
        /// 采集肉身期（era=0）且落在动作键位（key_slot 0..3）上的技能模板。
        /// </summary>
        public static List<SkillConfig> CollectActions()
        {
            return SkillDatabase.GetAllSkills()
                .Where(s => s != null
                            && s.Era == (int)SkillEra.Flesh
                            && s.KeySlot >= 0
                            && s.KeySlot <= 3)
                .OrderBy(s => s.KeySlot)
                .ToList();
        }
    }
}