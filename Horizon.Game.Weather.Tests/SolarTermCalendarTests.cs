using Horizon.Game.Weather.Contracts.Calendar;

namespace Horizon.Game.Weather.Tests;

public sealed class SolarTermCalendarTests
{
    private readonly SolarTermCalendar _calendar = new();

    [Fact]
    public void 默认表包含全部节气且开始日与前一日归属正确()
    {
        var dates = SolarTermCalendar.DefaultDates;
        Assert.Equal(24, dates.Count);
        Assert.Equal(24, dates.Select(x => x.Term).Distinct().Count());

        for (int i = 0; i < dates.Count; i++)
        {
            var item = dates[i];
            var start = new DateOnly(2024, item.Month, item.Day);
            var placement = _calendar.GetPlacement(start);

            Assert.Equal(item.Term, placement.Term);
            Assert.Equal(1, placement.DayOfTerm);
            Assert.Equal(SolarTermCalendar.GetSeason(item.Term), placement.Season);

            var previous = start.AddDays(-1);
            var previousPlacement = _calendar.GetPlacement(previous);
            var expectedPrevious = i == 0 ? SolarTerm.WinterSolstice : dates[i - 1].Term;
            Assert.Equal(expectedPrevious, previousPlacement.Term);
            Assert.Equal(previousPlacement.TermLengthDays, previousPlacement.DayOfTerm);
        }
    }

    [Theory]
    [InlineData(2023, 1, 1, SolarTerm.WinterSolstice)]
    [InlineData(2023, 2, 3, SolarTerm.MajorCold)]
    [InlineData(2024, 2, 29, SolarTerm.RainWater)]
    [InlineData(2023, 12, 31, SolarTerm.WinterSolstice)]
    [InlineData(2024, 12, 31, SolarTerm.WinterSolstice)]
    public void 跨年与闰日日期归属正确(int year, int month, int day, SolarTerm expected)
    {
        Assert.Equal(expected, _calendar.GetPlacement(new DateOnly(year, month, day)).Term);
    }

    [Fact]
    public void 连续三年逐日推进不重复不丢日()
    {
        var start = new DateOnly(2023, 1, 1);
        var end = new DateOnly(2026, 1, 1);
        var seenDates = new HashSet<DateOnly>();
        var termsInYear = new Dictionary<int, HashSet<SolarTerm>>();

        for (var date = start; date < end; date = date.AddDays(1))
        {
            Assert.True(seenDates.Add(date), $"日期重复：{date}");
            var p = _calendar.GetPlacement(date);
            Assert.InRange(p.DayOfTerm, 1, p.TermLengthDays);
            Assert.Equal(date.DayNumber - p.TermStart.DayNumber + 1, p.DayOfTerm);
            Assert.True(p.NextTermStart > p.TermStart);
            Assert.True(date >= p.TermStart && date < p.NextTermStart);

            if (!termsInYear.TryGetValue(date.Year, out var set))
                termsInYear[date.Year] = set = new HashSet<SolarTerm>();
            if (date.Month == 1 && date.Day == 1)
                set.Clear();
            if (date == p.TermStart)
                set.Add(p.Term);
        }

        Assert.Equal(start.DayNumber, seenDates.Min().DayNumber);
        Assert.Equal(end.AddDays(-1).DayNumber, seenDates.Max().DayNumber);
        Assert.Equal(end.DayNumber - start.DayNumber, seenDates.Count);
    }

    [Fact]
    public void 四季起点正确()
    {
        Assert.Equal(WeatherSeason.Spring, _calendar.GetPlacement(new DateOnly(2026, 2, 4)).Season);
        Assert.Equal(WeatherSeason.Summer, _calendar.GetPlacement(new DateOnly(2026, 5, 5)).Season);
        Assert.Equal(WeatherSeason.Autumn, _calendar.GetPlacement(new DateOnly(2026, 8, 7)).Season);
        Assert.Equal(WeatherSeason.Winter, _calendar.GetPlacement(new DateOnly(2026, 11, 7)).Season);
        Assert.Equal(WeatherSeason.Winter, _calendar.GetPlacement(new DateOnly(2026, 1, 1)).Season);
    }

    [Fact]
    public void 自定义日期表会生效且非法配置被拒绝()
    {
        var custom = SolarTermCalendar.DefaultDates
            .Select(x => x.Term == SolarTerm.BeginningOfSpring ? x with { Day = 6 } : x)
            .ToArray();
        var calendar = new SolarTermCalendar(custom);
        Assert.Equal(SolarTerm.MajorCold, calendar.GetPlacement(new DateOnly(2026, 2, 5)).Term);
        Assert.Equal(SolarTerm.BeginningOfSpring, calendar.GetPlacement(new DateOnly(2026, 2, 6)).Term);

        var duplicate = SolarTermCalendar.DefaultDates
            .Select(x => x.Term == SolarTerm.RainWater ? x with { Month = 2, Day = 4 } : x)
            .ToArray();
        Assert.Throws<ArgumentException>(() => new SolarTermCalendar(duplicate));
        Assert.Throws<ArgumentException>(() => new SolarTermCalendar(SolarTermCalendar.DefaultDates.Take(23)));
    }

    [Fact]
    public void 平年2月29映射2月28并与前项重合时拒绝()
    {
        // 构造“雨水 2/28、惊蛰 2/29”的局部冲突，并同步前移前几项，避免无关的大间隔先触发校验。
        var dates = SolarTermCalendar.DefaultDates
            .Select(x => x.Term switch
            {
                SolarTerm.MinorCold => x with { Month = 1, Day = 15 },
                SolarTerm.MajorCold => x with { Month = 1, Day = 29 },
                SolarTerm.BeginningOfSpring => x with { Month = 2, Day = 13 },
                SolarTerm.RainWater => x with { Month = 2, Day = 28 },
                SolarTerm.AwakeningOfInsects => x with { Month = 2, Day = 29 },
                _ => x,
            })
            .ToArray();

        var ex = Assert.Throws<ArgumentException>(() => new SolarTermCalendar(dates));
        Assert.Contains("2023", ex.Message);
        Assert.Contains("持续天数", ex.Message);
    }

    [Theory]
    [InlineData(23, ChineseShichen.Zi)]
    [InlineData(0, ChineseShichen.Zi)]
    [InlineData(1, ChineseShichen.Chou)]
    [InlineData(12, ChineseShichen.Wu)]
    public void 时辰映射正确(int hour, ChineseShichen expected)
    {
        Assert.Equal(expected, SolarTermCalendar.GetShichen(hour));
    }
}
