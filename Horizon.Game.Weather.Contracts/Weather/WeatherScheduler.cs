using Horizon.Game.Weather.Contracts.Calendar;
using Horizon.Game.Weather.Contracts.Clock;

namespace Horizon.Game.Weather.Contracts.Weather;

/// <summary>
/// 按区域、公历日期和日内槽位直接推导自然天气。快进多年也不必逐状态回放。
/// </summary>
public sealed class WeatherScheduler
{
    private readonly SolarTermCalendar _calendar;
    private readonly int _worldSeed;

    public WeatherScheduler(SolarTermCalendar? calendar = null, int worldSeed = 20261205)
    {
        _calendar = calendar ?? new SolarTermCalendar();
        _worldSeed = worldSeed;
    }

    /// <summary>
    /// 采样某一时刻的自然天气。<paramref name="totalGameMinutes"/> 允许小数分钟：
    /// 槽位/日期按分钟向下取整，过渡进度按连续时间计算，避免天气过渡按整分钟跳步。
    /// </summary>
    public NaturalWeatherSample Sample(long regionId, double totalGameMinutes)
    {
        long minuteFloor = RegionWeatherClockModel.FloorMinute(totalGameMinutes);
        long day = Math.DivRem(minuteFloor, 1440, out long minuteOfDay);
        if (minuteFloor < 0 && minuteOfDay != 0)
        {
            day--;
            minuteOfDay += 1440;
        }

        // 每日 4 个天气槽，每槽 6 小时；槽内不跳变，边界处由客户端按 profile 过渡。
        int slot = (int)(minuteOfDay / 360);
        ulong baseSeed = unchecked((ulong)_worldSeed) ^ ((ulong)regionId * 0x9E3779B97F4A7C15UL);
        ulong daySeed = baseSeed ^ ((ulong)day * 0xD1B54A32D192ED03UL);
        ulong slotSeed = DeterministicRandom.Mix64(daySeed + (uint)slot * 0x94D049BB133111EBUL);

        var date = RegionWeatherClockModel.ToDateTime(minuteFloor).Date;
        var placement = _calendar.GetPlacement(date);
        var candidates = WeatherCatalog.GetSeasonKinds(placement.Season);

        double totalWeight = 0;
        var weights = new double[candidates.Count];
        for (int i = 0; i < candidates.Count; i++)
        {
            double weight = WeatherCatalog.GetSeasonWeight(placement.Season, candidates[i]) *
                            WeatherCatalog.GetSolarTermWeight(placement.Term, candidates[i]);
            weights[i] = weight;
            totalWeight += weight;
        }

        double roll = DeterministicRandom.Unit(slotSeed) * totalWeight;
        int selected = candidates.Count - 1;
        for (int i = 0; i < candidates.Count; i++)
        {
            roll -= weights[i];
            if (!(roll > 0))
            {
                selected = i;
                break;
            }
        }

        var kind = candidates[selected];
        var profile = WeatherCatalog.Get(kind);
        double intensity = Math.Clamp(profile.DefaultIntensity + (DeterministicRandom.Unit(slotSeed ^ 0xA5A5) - .5) * .2, .1, 1);
        double direction = DeterministicRandom.Unit(slotSeed ^ 0x5A5A) * 360;
        long slotStartMinute = day * 1440 + slot * 360;
        double transition = Math.Clamp((totalGameMinutes - slotStartMinute) / (double)Math.Max(1, profile.TransitionGameMinutes), 0, 1);

        return new NaturalWeatherSample(kind, intensity, direction, slotStartMinute, transition, placement);
    }

    public WeatherState GetState(long regionId, double totalGameMinutes, RegionWeatherState? forced)
        => Resolve(regionId, totalGameMinutes, forced, null).State;

    public WeatherState GetState(long regionId, double totalGameMinutes, RegionWeatherState? forced, WeatherEcologyPhase? retainedPhase)
        => Resolve(regionId, totalGameMinutes, forced, retainedPhase).State;

    public WeatherResolution Resolve(long regionId, double totalGameMinutes, RegionWeatherState? state, WeatherEcologyPhase? retainedPhase = null)
    {
        long minute = RegionWeatherClockModel.FloorMinute(totalGameMinutes);
        var sample = Sample(regionId, totalGameMinutes);
        bool useForced = state is { HasForcedWeather: true } &&
                         (state.ForcedEndTotalMinute <= 0 || totalGameMinutes < state.ForcedEndTotalMinute);

        var kind = useForced && state!.ForcedKind.HasValue ? state.ForcedKind.Value : sample.Kind;
        var profile = WeatherCatalog.Get(kind);
        double intensity = useForced ? state!.ForcedIntensity : sample.Intensity;
        double transition = useForced ? 1 : sample.TransitionProgress;
        double direction = useForced ? profile.WindDirectionDegrees : sample.WindDirectionDegrees;
        double seasonalTemperature = sample.Placement.Season switch
        {
            WeatherSeason.Spring => 18, WeatherSeason.Summer => 30,
            WeatherSeason.Autumn => 16, _ => 2,
        };

        var ecology = ResolveEcologyPhase(profile, intensity, kind, retainedPhase ?? state?.EcologyPhase, minute, state);
        long phaseStart = state?.EcologyPhaseStartTotalMinute ?? minute;
        var sourceKind = state?.EcologyPhaseSourceKind;
        if (ecology != (retainedPhase ?? state?.EcologyPhase ?? WeatherEcologyPhase.Normal))
        {
            phaseStart = minute;
            sourceKind = ecology == WeatherEcologyPhase.Normal ? null : kind;
        }
        else if (ecology != WeatherEcologyPhase.Normal && sourceKind == null)
        {
            // 旧持久化状态没有来源天气：以当前天气作为兼容默认值，但不改写起点。
            sourceKind = kind;
        }

        var weather = new WeatherState(
            kind, intensity,
            Math.Clamp(profile.CloudCover * intensity, 0, 1),
            profile.FogDensity * (0.4 + intensity),
            Math.Clamp(profile.Visibility + (1 - intensity) * .15, .03, 1),
            profile.Precipitation * intensity,
            profile.WindSpeed * (.5 + intensity),
            direction,
            profile.LightningActivity * intensity,
            seasonalTemperature + profile.TemperatureCorrectionCelsius,
            Math.Clamp(profile.Humidity * (.6 + intensity * .4), 0, 1),
            Math.Clamp(profile.SnowAmount * intensity, 0, 1),
            ecology,
            transition);
        return new WeatherResolution(weather, phaseStart, sourceKind);
    }

    private static WeatherEcologyPhase ResolveEcologyPhase(
        WeatherProfile currentProfile, double intensity, WeatherKind currentKind,
        WeatherEcologyPhase? retained, long totalMinutes, RegionWeatherState? state)
    {
        var phase = retained ?? WeatherEcologyPhase.Normal;
        if (phase == WeatherEcologyPhase.Normal)
        {
            return intensity >= currentProfile.EcologyEnterThreshold
                ? currentProfile.EcologyPhase
                : WeatherEcologyPhase.Normal;
        }

        // 保持/退出阈值属于“进入阶段时的天气 profile”，不能被当前新天气 profile 替换。
        var sourceKind = state?.EcologyPhaseSourceKind ?? currentKind;
        var sourceProfile = WeatherCatalog.Get(sourceKind);
        long elapsed = totalMinutes - (state?.EcologyPhaseStartTotalMinute ?? totalMinutes);
        if (elapsed < 0)
            return WeatherEcologyPhase.Normal;
        if (elapsed < sourceProfile.MinEcologyHoldGameMinutes)
            return phase;

        if (intensity < sourceProfile.EcologyExitThreshold)
            return WeatherEcologyPhase.Normal;

        // 同类极端天气继续维持阶段；达到当前天气进入阈值时允许切换到对应新阶段。
        if (intensity >= currentProfile.EcologyEnterThreshold)
            return currentProfile.EcologyPhase;
        return phase;
    }
}

public readonly record struct WeatherResolution(
    WeatherState State,
    long EcologyPhaseStartTotalMinute,
    WeatherKind? EcologyPhaseSourceKind);

public readonly record struct NaturalWeatherSample(
    WeatherKind Kind,
    double Intensity,
    double WindDirectionDegrees,
    long SlotStartTotalMinute,
    double TransitionProgress,
    SolarTermPlacement Placement);
