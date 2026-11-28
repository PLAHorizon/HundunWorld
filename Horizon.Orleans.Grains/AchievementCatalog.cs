using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using System.Collections.Generic;

namespace Horizon.Orleans.Grains;

internal static class AchievementCatalog
{
    internal static readonly IReadOnlyList<AchievementData> Entries = new[]
    {
        Entry(1001, "初出茅庐", "完成你的第一场战斗", 0, "战斗", 0, 10, 1, 100, 0),
        Entry(1002, "百战之将", "累计击杀一百名敌人", 0, "战斗", 3, 120, 100, 1000, 5000),
        Entry(1003, "武林盟主", "击败十大门派掌门，问鼎武林", 0, "战斗", 4, 200, 10, 5000, 10000),
        Entry(1004, "锋芒初露", "获得你的第一件兵器", 2, "兵器", 2, 80, 1, 500, 2000),
        Entry(2001, "剑气长江", "剑法等级达到 80 级", 1, "剑法", 0, 40, 80, 200, 1000),
        Entry(2002, "一击必杀", "造成十万点单次伤害", 1, "攻击", 1, 60, 100000, 500, 2000),
        Entry(2003, "不动如山", "累计格挡一千次攻击", 1, "防御", 1, 60, 1000, 500, 2000),
        Entry(2004, "熟能生巧", "累计完成一百次制作", 3, "生产", 0, 100, 100, 1000, 5000),
        Entry(3001, "团战先锋", "参与五十场帮派战役", 4, "帮派", 1, 80, 50, 800, 3000),
        Entry(3002, "龙战于野", "击败五位世界首领", 0, "首领", 3, 150, 5, 3000, 8000),
        Entry(3003, "枪出如龙", "枪法等级达到 90 级", 1, "枪法", 4, 180, 90, 4000, 10000),
        Entry(4001, "战神降临", "隐藏成就，条件未知", 5, "隐藏", 4, 300, 1, 10000, 50000, true),
    };

    private static AchievementData Entry(int id, string name, string description, int group,
        string subGroup, int quality, int points, int target, int gold, int exp, bool hidden = false)
        => new AchievementData
        {
            AchievementId = id,
            Name = name,
            Description = hidden ? "" : description,
            ConditionText = hidden ? "隐藏成就 · 条件未知" : description,
            Category = (int)AchievementCategory.Combat,
            DisplayGroup = group,
            DisplaySubGroup = subGroup,
            Quality = quality,
            Points = points,
            TargetProgress = target,
            IsHidden = hidden,
            Rewards = new Dictionary<string, int> { ["gold"] = gold, ["exp"] = exp },
        };
}
