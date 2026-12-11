using Horizon.Game.Message;
using Horizon.Game.Message.Network;
using MemoryPack;

namespace Horizon.Game.Gateway.Tests;

public sealed class WorldWeatherContractTests
{
    [Fact]
    public void 区域天气快照_MemoryPack联合往返保留全部关键字段()
    {
        var message = new WorldWeatherSnapshotMessage
        {
            RegionId = 123456789,
            Revision = 42,
            ServerUnixMs = 1700000000123,
            TotalGameMinutes = 987654321,
            SubMinuteGameMinutes = .25,
            DayDurationSeconds = 600,
            Year = 2026, Month = 12, Day = 5, Hour = 18, Minute = 30,
            Season = 3, SolarTerm = 23, DayOfSolarTerm = 4, SolarTermLengthDays = 15,
            WeatherKind = (int)WeatherKindForTest.Blizzard,
            EcologyPhase = 4, Intensity = .9, Humidity = .8, SnowAmount = .7,
            WindSpeed = 12.5, WindDirectionDegrees = 270, IsForced = true,
            ForcedEndTotalMinute = 987654, EcologyPhaseStartTotalMinute = 987000,
            ControlAccess = 1,
            EcologyPhaseSourceKind = 11,
            SolarTermsVersion = "test-v1",
            WorldSeed = 20261207,
            SolarTerms = new[] { new WorldWeatherSolarTermDate { Term = 0, Month = 1, Day = 5 } },
        };

        var bytes = MemoryPackSerializer.Serialize<MessageUnion>(message);
        var back = Assert.IsType<WorldWeatherSnapshotMessage>(MemoryPackSerializer.Deserialize<MessageUnion>(bytes));
        Assert.Equal(message.RegionId, back.RegionId);
        Assert.Equal(message.Revision, back.Revision);
        Assert.Equal(message.TotalGameMinutes, back.TotalGameMinutes);
        Assert.Equal(message.DayDurationSeconds, back.DayDurationSeconds);
        Assert.Equal(message.Year, back.Year);
        Assert.Equal(message.SolarTerm, back.SolarTerm);
        Assert.Equal(message.WeatherKind, back.WeatherKind);
        Assert.Equal(message.SnowAmount, back.SnowAmount, 9);
        Assert.True(back.IsForced);
        Assert.Equal(message.ForcedEndTotalMinute, back.ForcedEndTotalMinute);
        Assert.Equal(message.EcologyPhaseStartTotalMinute, back.EcologyPhaseStartTotalMinute);
        Assert.Equal(message.ControlAccess, back.ControlAccess);
        Assert.Equal(message.EcologyPhaseSourceKind, back.EcologyPhaseSourceKind);
        Assert.Equal(message.SolarTermsVersion, back.SolarTermsVersion);
        Assert.Equal(message.WorldSeed, back.WorldSeed);
        Assert.Single(back.SolarTerms);
        Assert.Equal(5, back.SolarTerms[0].Day);
    }

    [Fact]
    public void 控制请求往返与权限位冻结()
    {
        var request = new WorldWeatherControlMessage
        {
            RequestId = 77, RegionId = 99, Op = WorldWeatherControlOp.ForceWeather,
            WeatherKind = 8, Intensity = .75, DurationGameMinutes = 120,
        };
        var back = Assert.IsType<WorldWeatherControlMessage>(
            MemoryPackSerializer.Deserialize<MessageUnion>(MemoryPackSerializer.Serialize<MessageUnion>(request)));
        Assert.Equal(WorldWeatherControlOp.ForceWeather, back.Op);
        Assert.Equal(99, back.RegionId);
        Assert.Equal(120, back.DurationGameMinutes);

        Assert.Equal(17, (int)ScriptOp.WorldWeatherQuery);
        Assert.Equal(18, (int)ScriptOp.WorldWeatherControl);
        Assert.Equal(1u << 14, (uint)ScriptPermissionFlags.WorldWeather);
        Assert.Equal(1u << 13, (uint)ScriptPermissionFlags.WorldPcg);
        Assert.Equal(0u, (uint)(ScriptPermissionFlags.WorldDirector & ScriptPermissionFlags.WorldWeather));
        Assert.Equal(ScriptPermissionFlags.WorldWeather,
            ScriptPermissionFlags.GameMaster & ScriptPermissionFlags.WorldWeather);
    }

    private enum WeatherKindForTest { Blizzard = 11 }
}
