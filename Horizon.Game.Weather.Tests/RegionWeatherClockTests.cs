using Horizon.Game.Weather.Contracts.Calendar;
using Horizon.Game.Weather.Contracts.Clock;

namespace Horizon.Game.Weather.Tests;

public sealed class RegionWeatherClockTests
{
    private static RegionWeatherClockState Create(long region = 1, double daySeconds = 1200) => new()
    {
        RegionId = region,
        TotalGameMinutes = RegionWeatherClockModel.CreateInitialTotalMinutes(2026, 2, 4, 6, 0),
        AnchorUnixMs = 1_700_000_000_000,
        DayDurationSeconds = daySeconds,
    };

    [Theory]
    [InlineData(60, 1000, 24)] // 1 现实秒 = 24 游戏分钟
    [InlineData(1200, 1000, 1.2)]
    [InlineData(86400, 1000, 1.0 / 60.0)]
    public void 不同日时长的推进速率正确(double daySeconds, long elapsedMs, double expectedMinutes)
    {
        var state = Create(daySeconds: daySeconds);
        double actual = RegionWeatherClockModel.GetElapsedGameMinutesAt(state, state.AnchorUnixMs + elapsedMs);
        Assert.Equal(expectedMinutes, actual, 9);
    }

    [Fact]
    public void 暂停恢复与修改速率不丢失余量()
    {
        var state = Create(daySeconds: 60);
        long now = state.AnchorUnixMs + 100;
        RegionWeatherClockModel.SetPaused(state, true, now);
        long settledMinute = state.TotalGameMinutes;
        double fraction = state.SubMinuteGameMinutes;
        Assert.True(fraction > 0);

        var pausedTime = RegionWeatherClockModel.GetTotalGameMinutesAt(state, now + 999_999);
        Assert.Equal(settledMinute + fraction, pausedTime, 9);

        RegionWeatherClockModel.SetPaused(state, false, now + 999_999);
        RegionWeatherClockModel.SetDayDuration(state, 1200, now + 1_000_999);
        Assert.True(state.TotalGameMinutes >= settledMinute);
        Assert.InRange(state.SubMinuteGameMinutes, 0, 1);
    }

    [Fact]
    public void 两个区域时钟完全隔离()
    {
        var a = Create(1, 60);
        var b = Create(2, 86400);
        long now = a.AnchorUnixMs + 5000;
        RegionWeatherClockModel.AdvanceMinutes(a, 120, a.AnchorUnixMs);
        Assert.Equal(RegionWeatherClockModel.CreateInitialTotalMinutes(2026, 2, 4, 8, 0), a.TotalGameMinutes + (long)a.SubMinuteGameMinutes);
        Assert.Equal(RegionWeatherClockModel.CreateInitialTotalMinutes(2026, 2, 4, 6, 0), b.TotalGameMinutes);
        Assert.True(RegionWeatherClockModel.GetTotalGameMinutesAt(b, now) > b.TotalGameMinutes);
    }

    [Fact]
    public void 设置时间与前进跨日跨年正确()
    {
        var state = Create();
        long now = state.AnchorUnixMs;
        RegionWeatherClockModel.SetDateTime(state, new GameDateTime(2026, 12, 31, 23, 30), now);
        RegionWeatherClockModel.AdvanceMinutes(state, 120, now);
        var date = RegionWeatherClockModel.GetDateTimeAt(state, now);
        Assert.Equal(new GameDateTime(2027, 1, 1, 1, 30), date);

        var dusk = RegionWeatherClockModel.GetNextTargetHour(date, 18);
        Assert.Equal(new GameDateTime(2027, 1, 1, 18, 0), dusk);
        var wait = RegionWeatherClockModel.WaitOneShichen(dusk);
        Assert.Equal(new GameDateTime(2027, 1, 1, 20, 0), wait);
    }

    [Theory]
    [InlineData(59)]
    [InlineData(86401)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void 非法日时长被拒绝(double seconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RegionWeatherClockModel.ValidateDayDuration(seconds));
    }

    [Fact]
    public void 整数分钟与公历日期往返一致()
    {
        for (var date = new DateOnly(2023, 1, 1); date < new DateOnly(2027, 1, 1); date = date.AddDays(1))
        {
            var value = new GameDateTime(date.Year, date.Month, date.Day, date.Day % 24, date.Day % 60);
            long total = RegionWeatherClockModel.ToTotalMinutes(value);
            Assert.Equal(value, RegionWeatherClockModel.ToDateTime(total));
        }
    }

    [Fact]
    public void 全体停机期间时辰冻结_恢复后不补算停机时长()
    {
        var state = Create(daySeconds: 60); // 1 现实秒 = 24 游戏分钟
        long anchor = state.AnchorUnixMs;
        long total = state.TotalGameMinutes;
        long freeze = anchor + 60_000;       // 最后一台服务端存活到第 60 秒 → 记 +1440 游戏分钟
        long resume = anchor + 3_600_000;    // 全体停机 59 分钟后恢复

        RegionWeatherClockModel.SettleAcrossDowntime(state, freeze, resume);

        Assert.Equal(total + 1440, state.TotalGameMinutes);
        Assert.Equal(resume, state.AnchorUnixMs);
        // 停机期间（freeze→resume）不推进：恢复瞬间仍是冻结点的时间
        Assert.Equal(total + 1440, (long)Math.Floor(RegionWeatherClockModel.GetTotalGameMinutesAt(state, resume)));
        // 恢复后照常流逝
        Assert.Equal(total + 1440 + 24, (long)Math.Floor(RegionWeatherClockModel.GetTotalGameMinutesAt(state, resume + 1000)));
    }

    [Fact]
    public void 冻结点早于锚点或超前于恢复时刻都不倒退不补算()
    {
        var state = Create(daySeconds: 60);
        long anchor = state.AnchorUnixMs;
        long total = state.TotalGameMinutes;

        // 冻结点早于锚点（时钟被回拨等异常）：零增量，不倒退
        RegionWeatherClockModel.SettleAcrossDowntime(state, anchor - 5000, anchor + 60_000);
        Assert.Equal(total, state.TotalGameMinutes);
        Assert.Equal(anchor + 60_000, state.AnchorUnixMs);

        // 冻结点晚于恢复时刻（异常）：最多结算到恢复时刻
        var second = Create(daySeconds: 60);
        long secondTotal = second.TotalGameMinutes;
        RegionWeatherClockModel.SettleAcrossDowntime(second, anchor + 120_000, anchor + 60_000);
        Assert.Equal(secondTotal + 1440, second.TotalGameMinutes);
        Assert.Equal(anchor + 60_000, second.AnchorUnixMs);
    }

    [Fact]
    public void 暂停状态下跨越停机仍不推进()
    {
        var state = Create(daySeconds: 60);
        RegionWeatherClockModel.SetPaused(state, true, state.AnchorUnixMs);
        long settled = state.TotalGameMinutes;
        double fraction = state.SubMinuteGameMinutes;
        long resume = state.AnchorUnixMs + 600_000;

        RegionWeatherClockModel.SettleAcrossDowntime(state, state.AnchorUnixMs + 60_000, resume);

        Assert.Equal(settled, state.TotalGameMinutes);
        Assert.Equal(fraction, state.SubMinuteGameMinutes, 9);
        Assert.True(state.IsPaused);
        Assert.Equal(resume, state.AnchorUnixMs);
    }
}
