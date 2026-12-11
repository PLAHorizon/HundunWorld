using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface.World;

namespace Horizon.Game.Core.Handlers;

public static class WorldWeatherSnapshotMapper
{
    public static WorldWeatherSnapshotMessage ToNetworkMessage(this WorldWeatherSnapshot s) => new()
    {
        RegionId = s.RegionId,
        Revision = s.Revision,
        ConfigVersion = s.ConfigVersion,
        ServerUnixMs = s.ServerUnixMs,
        TotalGameMinutes = s.TotalGameMinutes,
        SubMinuteGameMinutes = s.SubMinuteGameMinutes,
        DayDurationSeconds = s.DayDurationSeconds,
        IsPaused = s.IsPaused,
        Year = s.Year, Month = s.Month, Day = s.Day, Hour = s.Hour, Minute = s.Minute,
        Season = s.Season, SolarTerm = s.SolarTerm, DayOfSolarTerm = s.DayOfSolarTerm,
        SolarTermLengthDays = s.SolarTermLengthDays, Shichen = s.Shichen,
        WeatherKind = s.WeatherKind, EcologyPhase = s.EcologyPhase,
        Intensity = s.Intensity, CloudCover = s.CloudCover, FogDensity = s.FogDensity,
        Visibility = s.Visibility, Precipitation = s.Precipitation, WindSpeed = s.WindSpeed,
        WindDirectionDegrees = s.WindDirectionDegrees, LightningActivity = s.LightningActivity,
        TemperatureCelsius = s.TemperatureCelsius, Humidity = s.Humidity, SnowAmount = s.SnowAmount,
        TransitionProgress = s.TransitionProgress, IsForced = s.IsForced,
        ForcedEndTotalMinute = s.ForcedEndTotalMinute,
        EcologyPhaseStartTotalMinute = s.EcologyPhaseStartTotalMinute,
        EcologyPhaseSourceKind = s.EcologyPhaseSourceKind,
        SolarTermsVersion = s.SolarTermsVersion,
        WorldSeed = s.WorldSeed,
        SolarTerms = s.SolarTerms ?? Array.Empty<WorldWeatherSolarTermDate>(),
        IsSnapshot = true,
    };
}
