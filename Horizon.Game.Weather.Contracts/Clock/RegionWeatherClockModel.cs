using Horizon.Game.Weather.Contracts.Calendar;

namespace Horizon.Game.Weather.Contracts.Clock;

/// <summary>
/// 区域时钟的可持久化状态。UTC 锚点与累计游戏分钟共同确定当前时间。
/// </summary>
public sealed class RegionWeatherClockState
{
    public long RegionId { get; set; }
    public long TotalGameMinutes { get; set; }
    /// <summary>不足一游戏分钟的余量，暂停、调速或持久化时不能丢弃。</summary>
    public double SubMinuteGameMinutes { get; set; }
    public long AnchorUnixMs { get; set; }
    public double DayDurationSeconds { get; set; } = 1200;
    public bool IsPaused { get; set; }
}

/// <summary>
/// 不依赖引擎和系统当前时间的区域时钟。调用方提供 UTC 毫秒。
/// </summary>
public static class RegionWeatherClockModel
{
    public const double MinDayDurationSeconds = 60;
    public const double MaxDayDurationSeconds = 86400;
    public const double DefaultDayDurationSeconds = 1200;
    public const int MinutesPerDay = 1440;
    public const long TicksPerGameMinute = 60_000_000; // 与 TimeSpan.Ticks 同口径，仅用于精确显示换算。

    public static void ValidateDayDuration(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < MinDayDurationSeconds || seconds > MaxDayDurationSeconds)
            throw new ArgumentOutOfRangeException(nameof(seconds), seconds,
                $"每日现实秒数必须在 {MinDayDurationSeconds}–{MaxDayDurationSeconds} 之间。");
    }

    public static GameDateTime ToDateTime(long totalGameMinutes)
    {
        long days = Math.DivRem(totalGameMinutes, MinutesPerDay, out long minuteOfDay);
        if (days < 0)
        {
            days--;
            minuteOfDay += MinutesPerDay;
        }

        // 以 0001-01-01 为历元。DateOnly 的 DayNumber 从 0001-01-01 的 0 开始。
        var date = DateOnly.FromDayNumber(checked((int)days));
        int hour = (int)(minuteOfDay / 60);
        int minute = (int)(minuteOfDay % 60);
        return new GameDateTime(date.Year, date.Month, date.Day, hour, minute);
    }

    public static long ToTotalMinutes(GameDateTime dateTime)
    {
        var date = new DateOnly(dateTime.Year, dateTime.Month, dateTime.Day);
        if (dateTime.Hour is < 0 or > 23 || dateTime.Minute is < 0 or > 59)
            throw new ArgumentOutOfRangeException(nameof(dateTime), "小时必须为 0–23，分钟必须为 0–59。");
        return checked((long)date.DayNumber * MinutesPerDay + dateTime.Hour * 60 + dateTime.Minute);
    }

    public static long CreateInitialTotalMinutes(int year = 1, int month = 2, int day = 4, int hour = 6, int minute = 0)
        => ToTotalMinutes(new GameDateTime(year, month, day, hour, minute));

    /// <summary>读取某一 UTC 时刻的累计游戏分钟。小数分钟通过返回额外的精确 tick 表达。</summary>
    /// <summary>从锚点到 now 经过的游戏分钟；不与巨大的累计整数相加，避免大数吞掉小增量。</summary>
    public static double GetElapsedGameMinutesAt(RegionWeatherClockState state, long nowUnixMs)
    {
        ArgumentNullException.ThrowIfNull(state);
        ValidateDayDuration(state.DayDurationSeconds);
        if (state.IsPaused || nowUnixMs <= state.AnchorUnixMs)
            return 0;

        double realSeconds = (nowUnixMs - state.AnchorUnixMs) / 1000.0;
        return realSeconds * MinutesPerDay / state.DayDurationSeconds;
    }

    public static double GetTotalGameMinutesAt(RegionWeatherClockState state, long nowUnixMs)
        => state.TotalGameMinutes + state.SubMinuteGameMinutes + GetElapsedGameMinutesAt(state, nowUnixMs);

    public static GameDateTime GetDateTimeAt(RegionWeatherClockState state, long nowUnixMs)
    {
        var resolved = Resolve(state, nowUnixMs);
        return ToDateTime(resolved.TotalGameMinutes);
    }

    public static long FloorMinute(double totalGameMinutes)
        => (long)Math.Floor(totalGameMinutes + 1e-9);

    /// <summary>计算截至 now 的整数分钟、精确分钟和用于下一次推导的锚点。</summary>
    public static ClockResolution Resolve(RegionWeatherClockState state, long nowUnixMs)
    {
        double elapsed = GetElapsedGameMinutesAt(state, nowUnixMs);
        double exactFraction = state.SubMinuteGameMinutes + elapsed;
        long carry = (long)Math.Floor(exactFraction);
        double fraction = exactFraction - carry;
        return new ClockResolution(state.TotalGameMinutes + carry, state.TotalGameMinutes + exactFraction, nowUnixMs);
    }

    public static void SettleAt(RegionWeatherClockState state, long nowUnixMs)
    {
        var resolved = Resolve(state, nowUnixMs);
        state.TotalGameMinutes = resolved.TotalGameMinutes;
        state.SubMinuteGameMinutes = Math.Clamp(resolved.ExactTotalGameMinutes - resolved.TotalGameMinutes, 0, 1 - 1e-9);
        state.AnchorUnixMs = nowUnixMs;
    }

    /// <summary>
    /// 结算跨越"全体服务端停机"的时间：只把锚点到 <paramref name="freezeUnixMs"/>（最后一台服务端存活时刻）
    /// 之间的时间计入游戏分钟，停机期间不推进；随后把锚点重置到 <paramref name="resumeUnixMs"/>（恢复时刻）。
    /// 时钟仍然只向前，不会因停机或恢复而回退。
    /// </summary>
    public static void SettleAcrossDowntime(RegionWeatherClockState state, long freezeUnixMs, long resumeUnixMs)
    {
        ArgumentNullException.ThrowIfNull(state);

        // 冻结点早于锚点或晚于恢复时刻都属异常输入：按区间夹取，既不倒退也不补算。
        long freezePoint = Math.Max(state.AnchorUnixMs, Math.Min(freezeUnixMs, resumeUnixMs));
        SettleAt(state, freezePoint);
        state.AnchorUnixMs = Math.Max(resumeUnixMs, state.AnchorUnixMs);
    }

    public static void SetDateTime(RegionWeatherClockState state, GameDateTime value, long nowUnixMs)
    {
        ValidateDayDuration(state.DayDurationSeconds);
        state.TotalGameMinutes = ToTotalMinutes(value);
        state.SubMinuteGameMinutes = 0;
        state.AnchorUnixMs = nowUnixMs;
    }

    public static void AdvanceMinutes(RegionWeatherClockState state, double gameMinutes, long nowUnixMs)
    {
        if (!double.IsFinite(gameMinutes) || gameMinutes is < -525600 or > 525600)
            throw new ArgumentOutOfRangeException(nameof(gameMinutes), "单次推进必须在 -525600 到 525600 游戏分钟之间。");

        var resolved = Resolve(state, nowUnixMs);
        double target = resolved.ExactTotalGameMinutes + gameMinutes;
        if (target < 0) throw new ArgumentOutOfRangeException(nameof(gameMinutes), "推进后的游戏时间不能早于历元。");
        state.TotalGameMinutes = FloorMinute(target);
        state.SubMinuteGameMinutes = Math.Clamp(target - state.TotalGameMinutes, 0, 1 - 1e-9);
        state.AnchorUnixMs = nowUnixMs;
    }

    public static void SetDayDuration(RegionWeatherClockState state, double seconds, long nowUnixMs)
    {
        ValidateDayDuration(seconds);
        SettleAt(state, nowUnixMs);
        state.DayDurationSeconds = seconds;
        state.AnchorUnixMs = nowUnixMs;
    }

    public static void SetPaused(RegionWeatherClockState state, bool paused, long nowUnixMs)
    {
        if (state.IsPaused == paused) return;
        SettleAt(state, nowUnixMs);
        state.IsPaused = paused;
        state.AnchorUnixMs = nowUnixMs;
    }

    /// <summary>等待一个时辰：从当前时刻精确前进 120 游戏分钟。</summary>
    public static GameDateTime WaitOneShichen(GameDateTime now)
        => ToDateTime(ToTotalMinutes(now) + 120);

    public static GameDateTime GetNextTargetHour(GameDateTime now, int targetHour)
    {
        if (targetHour is < 0 or > 23) throw new ArgumentOutOfRangeException(nameof(targetHour));
        var date = now.Date;
        if (now.Hour >= targetHour) date = date.AddDays(1);
        return new GameDateTime(date.Year, date.Month, date.Day, targetHour, 0);
    }
}

public readonly record struct ClockResolution(long TotalGameMinutes, double ExactTotalGameMinutes, long AnchorUnixMs);
