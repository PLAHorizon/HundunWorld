namespace Horizon.Game.Weather.Contracts.Calendar;

/// <summary>四季。数值固定，供协议与配置持久化使用。</summary>
public enum WeatherSeason
{
    Spring = 0,
    Summer = 1,
    Autumn = 2,
    Winter = 3,
}

/// <summary>二十四节气，按公历年内的先后顺序编号。</summary>
public enum SolarTerm
{
    MinorCold = 0,
    MajorCold = 1,
    BeginningOfSpring = 2,
    RainWater = 3,
    AwakeningOfInsects = 4,
    SpringEquinox = 5,
    PureBrightness = 6,
    GrainRain = 7,
    BeginningOfSummer = 8,
    GrainBuds = 9,
    GrainInEar = 10,
    SummerSolstice = 11,
    MinorHeat = 12,
    MajorHeat = 13,
    BeginningOfAutumn = 14,
    EndOfHeat = 15,
    WhiteDew = 16,
    AutumnEquinox = 17,
    ColdDew = 18,
    FrostsDescent = 19,
    BeginningOfWinter = 20,
    MinorSnow = 21,
    MajorSnow = 22,
    WinterSolstice = 23,
}

/// <summary>十二时辰。每个时辰对应两小时，子时从 23:00 开始。</summary>
public enum ChineseShichen
{
    Zi = 0,
    Chou = 1,
    Yin = 2,
    Mao = 3,
    Chen = 4,
    Si = 5,
    Wu = 6,
    Wei = 7,
    Shen = 8,
    You = 9,
    Xu = 10,
    Hai = 11,
}

/// <summary>节气配置项。月、日均为虚拟公历日期。</summary>
public sealed record SolarTermDate(SolarTerm Term, int Month, int Day, string Name);

/// <summary>某个日期所属节气的完整位置。</summary>
public readonly record struct SolarTermPlacement(
    SolarTerm Term,
    WeatherSeason Season,
    DateOnly TermStart,
    DateOnly NextTermStart,
    int DayOfTerm,
    int TermLengthDays)
{
    /// <summary>节气内进度，范围 [0,1)。</summary>
    public double Progress => TermLengthDays <= 0 ? 0 : (DayOfTerm - 1) / (double)TermLengthDays;
}

/// <summary>虚拟公历日期与日内分钟。</summary>
public readonly record struct GameDateTime(int Year, int Month, int Day, int Hour, int Minute)
{
    public DateOnly Date => new(Year, Month, Day);

    public int MinuteOfDay => Hour * 60 + Minute;

    public override string ToString() => $"{Year:0000}-{Month:00}-{Day:00} {Hour:00}:{Minute:00}";
}
