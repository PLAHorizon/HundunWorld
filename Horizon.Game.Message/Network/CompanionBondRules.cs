namespace Horizon.Game.Message.Network;

public static class CompanionBondRules
{
    public static string StageName(int intimacy)
    {
        if (intimacy >= 2000) return "同归";
        if (intimacy >= 1000) return "生死之交";
        if (intimacy >= 500) return "莫逆之交";
        if (intimacy >= 200) return "点头之交";
        return "初识";
    }

    public static int AttackBonusPercent(int intimacy)
    {
        if (intimacy >= 2000) return 16;
        if (intimacy >= 1000) return 12;
        if (intimacy >= 500) return 8;
        if (intimacy >= 200) return 4;
        return 0;
    }

    public static int NextStageThreshold(int intimacy)
    {
        if (intimacy >= 2000) return 2000;
        if (intimacy >= 1000) return 2000;
        if (intimacy >= 500) return 1000;
        if (intimacy >= 200) return 500;
        return 200;
    }
}
