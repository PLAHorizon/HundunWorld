using System.Collections.Generic;
using Horizon.Game.Message.Enums;

namespace HundunWorld.Game.Combat.Skills
{
    /// <summary>
    /// 技能树"肉身/武学"两段的客户端分组层。
    /// <para>
    /// 这两段招式不入五行经脉图：它们没有阶/境/相生对，走的是动作槽与武学槽。
    /// 分组只读 <see cref="SkillConfig.Era"/>，不再按 <see cref="SkillConfig.Grade"/> 猜世代 ——
    /// 阶位是五行阶梯的坐标，世代是人物修为的坐标，两条轴不能互相替代。
    /// </para>
    /// </summary>
    public static class MartialSkillTree
    {
        /// <summary>
        /// 该世代页签的解锁等级。数值口径与服务端 <c>EraCatalog.UnlockLevel</c> 逐条一致；
        /// 客户端拿不到服务端程序集，只在这里留一份只读镜像。
        /// </summary>
        public static int UnlockLevel(SkillEra era) => era switch
        {
            SkillEra.Flesh => 1,
            SkillEra.Inner => 31,
            SkillEra.Grandmaster => 91,
            SkillEra.Xianxia => 166,
            SkillEra.Immortal => 256,
            _ => 1,
        };

        /// <summary>
        /// 该模板的世代；不在 0..4 的旧模板按肉身期处理（未知世代归肉身页，不丢技能）。
        /// </summary>
        public static SkillEra EraOf(SkillConfig cfg)
        {
            if (cfg == null) return SkillEra.Flesh;
            return cfg.Era >= (int)SkillEra.Flesh && cfg.Era <= (int)SkillEra.Immortal
                ? (SkillEra)cfg.Era
                : SkillEra.Flesh;
        }

        /// <summary>是否"未分类"（模板的 <c>era</c> 不在 0..4，页面需要标注出来）。</summary>
        public static bool IsUnclassified(SkillConfig cfg) =>
            cfg != null && (cfg.Era < (int)SkillEra.Flesh || cfg.Era > (int)SkillEra.Immortal);

        /// <summary>
        /// 收集属于该世代的招式。只认肉身/内力/宗师三段；
        /// 仙侠/修仙两段归五行经脉树（<see cref="WuxingSkillTree.CollectTree"/>），这里返回空表。
        /// </summary>
        public static List<SkillConfig> Collect(SkillEra era)
        {
            var list = new List<SkillConfig>();
            if (era > SkillEra.Grandmaster) return list;

            var all = SkillDatabase.GetAllSkills();
            for (int i = 0; i < all.Count; i++)
            {
                var cfg = all[i];
                if (cfg == null || EraOf(cfg) != era) continue;
                list.Add(cfg);
            }
            Sort(list);
            return list;
        }

        /// <summary>取全部"肉身/武学"段招式（三世代合并），供页签之外的调用方一次拿全。</summary>
        public static List<SkillConfig> CollectMartial()
        {
            var list = Collect(SkillEra.Flesh);
            list.AddRange(Collect(SkillEra.Inner));
            list.AddRange(Collect(SkillEra.Grandmaster));
            Sort(list);
            return list;
        }

        /// <summary>稳定排序：世代 → 动作槽位 → 技能 id（同段的招式按槽位聚在一起，便于对照）。</summary>
        private static void Sort(List<SkillConfig> list)
        {
            list.Sort((a, b) =>
            {
                int cmp = a.Era.CompareTo(b.Era);
                if (cmp != 0) return cmp;
                cmp = a.KeySlot.CompareTo(b.KeySlot);
                if (cmp != 0) return cmp;
                return a.SkillId.CompareTo(b.SkillId);
            });
        }
    }
}