using System.Globalization;

namespace Horizon.Game.Weather.Contracts.Calendar;

/// <summary>
/// 可配置的公历节气表。所有计算都基于 <see cref="DateOnly"/>，不读取本地时区或系统当前日期。
/// </summary>
public sealed class SolarTermCalendar
{
    public const int SolarTermCount = 24;

    private readonly SolarTermDate[] _datesInYear;

    public SolarTermCalendar(IEnumerable<SolarTermDate>? dates = null)
    {
        _datesInYear = (dates ?? DefaultDates).ToArray();
        Validate(_datesInYear);
    }

    public static IReadOnlyList<SolarTermDate> DefaultDates { get; } = new[]
    {
        new SolarTermDate(SolarTerm.MinorCold, 1, 5, "小寒"),
        new SolarTermDate(SolarTerm.MajorCold, 1, 20, "大寒"),
        new SolarTermDate(SolarTerm.BeginningOfSpring, 2, 4, "立春"),
        new SolarTermDate(SolarTerm.RainWater, 2, 19, "雨水"),
        new SolarTermDate(SolarTerm.AwakeningOfInsects, 3, 5, "惊蛰"),
        new SolarTermDate(SolarTerm.SpringEquinox, 3, 20, "春分"),
        new SolarTermDate(SolarTerm.PureBrightness, 4, 5, "清明"),
        new SolarTermDate(SolarTerm.GrainRain, 4, 20, "谷雨"),
        new SolarTermDate(SolarTerm.BeginningOfSummer, 5, 5, "立夏"),
        new SolarTermDate(SolarTerm.GrainBuds, 5, 21, "小满"),
        new SolarTermDate(SolarTerm.GrainInEar, 6, 5, "芒种"),
        new SolarTermDate(SolarTerm.SummerSolstice, 6, 21, "夏至"),
        new SolarTermDate(SolarTerm.MinorHeat, 7, 7, "小暑"),
        new SolarTermDate(SolarTerm.MajorHeat, 7, 22, "大暑"),
        new SolarTermDate(SolarTerm.BeginningOfAutumn, 8, 7, "立秋"),
        new SolarTermDate(SolarTerm.EndOfHeat, 8, 23, "处暑"),
        new SolarTermDate(SolarTerm.WhiteDew, 9, 7, "白露"),
        new SolarTermDate(SolarTerm.AutumnEquinox, 9, 23, "秋分"),
        new SolarTermDate(SolarTerm.ColdDew, 10, 8, "寒露"),
        new SolarTermDate(SolarTerm.FrostsDescent, 10, 23, "霜降"),
        new SolarTermDate(SolarTerm.BeginningOfWinter, 11, 7, "立冬"),
        new SolarTermDate(SolarTerm.MinorSnow, 11, 22, "小雪"),
        new SolarTermDate(SolarTerm.MajorSnow, 12, 7, "大雪"),
        new SolarTermDate(SolarTerm.WinterSolstice, 12, 21, "冬至"),
    };

    public IReadOnlyList<SolarTermDate> Dates => _datesInYear;

    public static void Validate(IReadOnlyList<SolarTermDate> dates)
    {
        ArgumentNullException.ThrowIfNull(dates);
        if (dates.Count != SolarTermCount)
            throw new ArgumentException($"节气表必须包含 {SolarTermCount} 项，实际 {dates.Count} 项。", nameof(dates));

        var seen = new HashSet<SolarTerm>();
        var previous = DateOnly.MinValue;

        for (int i = 0; i < dates.Count; i++)
        {
            var item = dates[i] ?? throw new ArgumentException($"第 {i + 1} 项为空。", nameof(dates));
            if (!Enum.IsDefined(item.Term))
                throw new ArgumentException($"第 {i + 1} 项包含未知节气 {item.Term}。", nameof(dates));
            if (!seen.Add(item.Term))
                throw new ArgumentException($"节气 {item.Term} 重复。", nameof(dates));
            DateOnly date;
            try
            {
                // 用闰年校验“2 月 29 日”本身合法；平年通过 CreateRecurringDate 落到 2 月 28 日。
                date = new DateOnly(2024, item.Month, item.Day);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                throw new ArgumentException($"节气 {item.Term} 的日期 {item.Month}/{item.Day} 无效。", nameof(dates), ex);
            }

            if (i > 0 && date <= previous)
                throw new ArgumentException($"节气表必须按公历月日严格递增；{item.Term} 的 {item.Month}/{item.Day} 发生重复或倒退。", nameof(dates));

            previous = date;
        }

        if (seen.Count != SolarTermCount)
            throw new ArgumentException("节气表没有覆盖全部 24 个节气。", nameof(dates));

        // 先按闰年检查相邻间隔，避免把非局部的大间隔错误归因到平年重合。
        ValidateActualYearLengths(dates, 2024);

        // 月日严格递增还不够：2/29 在平年映射到 2/28，会与前一项实际重合。
        // 对所有实际生效年份（至少平年 2023、闰年 2024）再校验顺序、唯一性与长度。
        ValidateActualYearLengths(dates, 2023);
    }

    private static void ValidateActualYearLengths(IReadOnlyList<SolarTermDate> dates, int year)
    {
        for (int i = 0; i < dates.Count; i++)
        {
            var current = CreateRecurringDate(year, dates[i].Month, dates[i].Day);
            var nextItem = dates[(i + 1) % dates.Count];
            var next = CreateRecurringDate(year + (i == dates.Count - 1 ? 1 : 0),
                nextItem.Month, nextItem.Day);
            int length = next.DayNumber - current.DayNumber;
            if (length is < 1 or > 31)
                throw new ArgumentException(
                    $"节气表在 {year} 年实际生效时，{dates[i].Term} 的持续天数 {length} 不在 1–31 范围内；" +
                    "请检查平年 2 月 28/29 日是否重合。", nameof(dates));
        }
    }

    public SolarTermPlacement GetPlacement(DateOnly date)
    {
        int year = date.Year;
        int index = FindTermIndex(date, year);

        DateOnly start, next;
        SolarTerm term;
        if (index >= 0)
        {
            term = _datesInYear[index].Term;
            var item = _datesInYear[index];
            start = CreateRecurringDate(year, item.Month, item.Day);
            if (index + 1 < _datesInYear.Length)
            {
                var nextItem = _datesInYear[index + 1];
                next = CreateRecurringDate(year, nextItem.Month, nextItem.Day);
            }
            else
            {
                var nextItem = _datesInYear[0];
                next = CreateRecurringDate(year + 1, nextItem.Month, nextItem.Day);
            }
        }
        else
        {
            // 1 月 1 日至当年小寒前仍属于上一年的冬至。
            term = _datesInYear[^1].Term;
            var previous = _datesInYear[^1];
            start = CreateRecurringDate(year - 1, previous.Month, previous.Day);
            var current = _datesInYear[0];
            next = CreateRecurringDate(year, current.Month, current.Day);
        }

        int termLength = next.DayNumber - start.DayNumber;
        int dayOfTerm = date.DayNumber - start.DayNumber + 1;
        return new SolarTermPlacement(term, GetSeason(term), start, next, dayOfTerm, termLength);
    }

    private int FindTermIndex(DateOnly date, int year)
    {
        int low = 0, high = _datesInYear.Length - 1, result = -1;
        while (low <= high)
        {
            int mid = (low + high) >> 1;
            var item = _datesInYear[mid];
            var candidate = CreateRecurringDate(year, item.Month, item.Day);
            if (candidate <= date)
            {
                result = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }
        return result;
    }

    private static DateOnly CreateRecurringDate(int year, int month, int day)
    {
        // 2 月 29 日作为周期性配置：平年在 2 月 28 日生效。
        if (month == 2 && day == 29 && !DateTime.IsLeapYear(year))
            day = 28;
        return new DateOnly(year, month, day);
    }

    public static WeatherSeason GetSeason(SolarTerm term) => term switch
    {
        SolarTerm.BeginningOfSpring or SolarTerm.RainWater or SolarTerm.AwakeningOfInsects or
        SolarTerm.SpringEquinox or SolarTerm.PureBrightness or SolarTerm.GrainRain => WeatherSeason.Spring,
        SolarTerm.BeginningOfSummer or SolarTerm.GrainBuds or SolarTerm.GrainInEar or
        SolarTerm.SummerSolstice or SolarTerm.MinorHeat or SolarTerm.MajorHeat => WeatherSeason.Summer,
        SolarTerm.BeginningOfAutumn or SolarTerm.EndOfHeat or SolarTerm.WhiteDew or
        SolarTerm.AutumnEquinox or SolarTerm.ColdDew or SolarTerm.FrostsDescent => WeatherSeason.Autumn,
        _ => WeatherSeason.Winter,
    };

    public static string GetTermName(SolarTerm term) => DefaultDates.FirstOrDefault(x => x.Term == term)?.Name
        ?? term.ToString();

    public static string GetSeasonName(WeatherSeason season) => season switch
    {
        WeatherSeason.Spring => "春",
        WeatherSeason.Summer => "夏",
        WeatherSeason.Autumn => "秋",
        WeatherSeason.Winter => "冬",
        _ => "未知",
    };

    public static ChineseShichen GetShichen(int hour)
    {
        if (hour is < 0 or > 23) throw new ArgumentOutOfRangeException(nameof(hour));
        return (ChineseShichen)((hour + 1) / 2 % 12);
    }

    public static string GetShichenName(ChineseShichen shichen) => shichen switch
    {
        ChineseShichen.Zi => "子", ChineseShichen.Chou => "丑", ChineseShichen.Yin => "寅",
        ChineseShichen.Mao => "卯", ChineseShichen.Chen => "辰", ChineseShichen.Si => "巳",
        ChineseShichen.Wu => "午", ChineseShichen.Wei => "未", ChineseShichen.Shen => "申",
        ChineseShichen.You => "酉", ChineseShichen.Xu => "戌", ChineseShichen.Hai => "亥",
        _ => "未知",
    };
}
