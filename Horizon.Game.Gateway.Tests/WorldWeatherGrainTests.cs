using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Horizon.Game.Message.Network;
using Horizon.Game.Weather.Contracts.Calendar;
using Horizon.Game.Weather.Contracts.Clock;
using Horizon.Game.Weather.Contracts.Weather;
using Horizon.Orleans.Grains.World;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Orleans;
using Orleans.Runtime;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 区域天气权威 Grain 的规则测试：授权、参数回滚、幂等 RequestId、精确等待、
/// Region A/B 隔离，以及只读快照把 anchor→now 的 elapsed 结算进 DTO 但不写库。
/// </summary>
public sealed class WorldWeatherGrainTests
{
    private const long OperatorId = 7001;
    private const long OtherOperatorId = 7002;
    private const long RegionA = 0x1001;
    private const long RegionB = 0x2002;

    private sealed record StateClip(
        long Total, double SubMinute, long Anchor, double DayDuration, bool Paused,
        bool HasForced, int ForcedKind, double ForcedIntensity, long ForcedEnd,
        long Revision, long LastRequestId, long LastOperatorId, long UpdatedAt);

    private sealed class Harness
    {
        public WorldWeatherAuthorityState State = new();
        public Mock<IPersistentState<WorldWeatherAuthorityState>> Store = null!;
        public Mock<IGmCommandGrain> Gm = null!;
        public WorldWeatherGrain Grain = null!;
        public bool FailWrites;
        public bool FailReads;
        public bool CommittedWhileWriteFailed;
        public WorldWeatherAuthorityState? Persisted;
        public int PermissionCalls;
        public int Reads;
        public bool FailAudits;
        public List<GmAuditEntry> Audits = new();
    }

    /// <summary>集群存活探针替身：由用例直接给出探测结果（真实实现读 Redis 有序集合）。</summary>
    private sealed class FakeLiveness : IWorldClockLiveness
    {
        public WorldClockLivenessProbe Probe = WorldClockLivenessProbe.Unknown;
        public bool ProbeThrows;
        public int ProbeCalls;
        public int BeatCalls;

        public Task BeatAsync(string serverId, long nowUnixMs)
        {
            BeatCalls++;
            return Task.CompletedTask;
        }

        public Task<WorldClockLivenessProbe> ProbeAsync(long nowUnixMs)
        {
            ProbeCalls++;
            return ProbeThrows
                ? Task.FromException<WorldClockLivenessProbe>(new TimeoutException("模拟 Redis 不可用"))
                : Task.FromResult(Probe);
        }
    }

    private static Harness Build(
        long regionId = RegionA,
        WorldWeatherAuthorityState? state = null,
        ScriptPermissionFlags flags = ScriptPermissionFlags.WorldWeather,
        bool hasGrant = true,
        bool expired = false,
        bool permissionThrows = false,
        WorldWeatherOptions? options = null,
        IWorldClockLiveness? liveness = null)
    {
        var h = new Harness();
        if (state != null) h.State = state;

        h.Persisted = state == null ? null : Clone(state);
        h.Store = new Mock<IPersistentState<WorldWeatherAuthorityState>>();
        h.Store.SetupGet(s => s.State).Returns(() => h.State);
        h.Store.SetupSet(s => s.State = It.IsAny<WorldWeatherAuthorityState>())
               .Callback<WorldWeatherAuthorityState>(value => h.State = value);
        h.Store.Setup(s => s.WriteStateAsync()).Returns(async () =>
        {
            if (h.FailWrites)
            {
                if (h.CommittedWhileWriteFailed)
                {
                    h.Persisted = Clone(h.State); // 存储已提交，仅响应异常
                    h.Persisted.RequestBodyHash = h.State.RequestBodyHash;
                    h.Persisted.EcologyPhase = h.State.EcologyPhase;
                    h.Persisted.EcologyPhaseStartTotalMinute = h.State.EcologyPhaseStartTotalMinute;
                    h.Persisted.EcologyPhaseSourceKind = h.State.EcologyPhaseSourceKind;
                }
                throw new IOException("模拟 GameStore 写入失败");
            }
            h.Persisted = Clone(h.State);
            await Task.CompletedTask;
        });
        h.Store.Setup(s => s.ReadStateAsync()).Returns(() =>
        {
            h.Reads++;
            if (h.FailReads) return Task.FromException(new IOException("模拟回读失败"));
            if (h.Persisted != null) h.State = Clone(h.Persisted);
            return Task.CompletedTask;
        });

        h.Gm = new Mock<IGmCommandGrain>();
        h.Gm.Setup(g => g.GetEffectiveScriptPermissionsAsync(It.IsAny<long>(), It.IsAny<string>()))
            .ReturnsAsync(() =>
            {
                h.PermissionCalls++;
                if (permissionThrows) throw new TimeoutException("权限层不可用");
                return hasGrant
                    ? new GmScriptGrantSnapshot
                    {
                        OperatorCharacterId = OperatorId,
                        Flags = (uint)flags,
                        IsExpired = expired,
                    }
                    : null;
            });

        h.Gm.Setup(g => g.RecordAuditLogAsync(It.IsAny<GmAuditEntry>()))
            .Returns<GmAuditEntry>(entry => h.FailAudits
                ? throw new IOException("模拟审计存储不可用")
                : RunAudit(entry, h));

        static Task RunAudit(GmAuditEntry entry, Harness h)
        {
            h.Audits.Add(entry);
            return Task.CompletedTask;
        }

        var factory = new Mock<IGrainFactory>();
        factory.Setup(f => f.GetGrain<IGmCommandGrain>(0L, It.IsAny<string>()))
               .Returns(h.Gm.Object);

        h.Grain = new WorldWeatherGrain(
            NullLogger<WorldWeatherGrain>.Instance,
            h.Store.Object,
            factory.Object,
            options ?? new WorldWeatherOptions { DefaultDayDurationSeconds = 1200 },
            liveness);

        // Orleans 整数 GrainKey 的字符串形式按十六进制解析；用 ToString("x") 才能得到原 RegionId。
        GrainTestHarness.AttachGrainContext(h.Grain, "WorldWeather", regionId.ToString("x"));
        return h;
    }

    private static WorldWeatherControlRequest Request(
        WorldWeatherControlOp op,
        long requestId = 1,
        long operatorId = OperatorId) => new()
    {
        OperatorCharacterId = operatorId,
        RequestId = requestId,
        Op = op,
    };

    private static long Minute(int year, int month, int day, int hour, int minute = 0)
        => RegionWeatherClockModel.ToTotalMinutes(new GameDateTime(year, month, day, hour, minute));

    private static WorldWeatherAuthorityState InitializedPaused(long regionId, long totalMinutes, double sub = 0) => new()
    {
        RegionId = regionId,
        Initialized = true,
        TotalGameMinutes = totalMinutes,
        SubMinuteGameMinutes = sub,
        AnchorUnixMs = 0,
        DayDurationSeconds = 1200,
        IsPaused = true,
        WorldSeed = 20261205,
        ConfigVersion = 1,
    };

    private static WorldWeatherAuthorityState Clone(WorldWeatherAuthorityState s) => new()
    {
        RegionId = s.RegionId, Initialized = s.Initialized,
        TotalGameMinutes = s.TotalGameMinutes, SubMinuteGameMinutes = s.SubMinuteGameMinutes,
        AnchorUnixMs = s.AnchorUnixMs, DayDurationSeconds = s.DayDurationSeconds, IsPaused = s.IsPaused,
        WorldSeed = s.WorldSeed, ConfigVersion = s.ConfigVersion,
        HasForcedWeather = s.HasForcedWeather, ForcedKind = s.ForcedKind,
        ForcedIntensity = s.ForcedIntensity, ForcedEndTotalMinute = s.ForcedEndTotalMinute,
        Revision = s.Revision, LastRequestId = s.LastRequestId, LastOperatorId = s.LastOperatorId,
        LastOp = s.LastOp, UpdatedAtUnixMs = s.UpdatedAtUnixMs,
        EcologyPhase = s.EcologyPhase, EcologyPhaseStartTotalMinute = s.EcologyPhaseStartTotalMinute,
        EcologyPhaseSourceKind = s.EcologyPhaseSourceKind,
        RequestBodyHash = s.RequestBodyHash,
        AuditRequired = s.AuditRequired,
        PendingAudits = s.PendingAudits.Select(a => new PendingWeatherAudit
        {
            OperationId = a.OperationId,
            OperatorId = a.OperatorId,
            RequestId = a.RequestId,
            Details = a.Details,
            CreatedAtUnixMs = a.CreatedAtUnixMs,
        }).ToList(),
    };

    private static StateClip Clip(WorldWeatherAuthorityState s) => new(
        s.TotalGameMinutes, s.SubMinuteGameMinutes, s.AnchorUnixMs, s.DayDurationSeconds, s.IsPaused,
        s.HasForcedWeather, s.ForcedKind, s.ForcedIntensity, s.ForcedEndTotalMinute,
        s.Revision, s.LastRequestId, s.LastOperatorId, s.UpdatedAtUnixMs);

    private static WorldWeatherControlResult SetTime(
        Harness h, int hour, long requestId, int day = 5)
        => h.Grain.ControlAsync(new WorldWeatherControlRequest
        {
            OperatorCharacterId = OperatorId,
            RequestId = requestId,
            Op = WorldWeatherControlOp.SetDateTime,
            Year = 2026, Month = 12, Day = day, Hour = hour, Minute = 0,
        }).GetAwaiter().GetResult();

    [Fact]
    public async Task 无授权_过期_缺权限位_授权异常均拒绝且不改状态()
    {
        var cases = new[]
        {
            (HasGrant: false, Expired: false, Flags: ScriptPermissionFlags.WorldWeather, Throws: false),
            (HasGrant: true, Expired: true, Flags: ScriptPermissionFlags.WorldWeather, Throws: false),
            (HasGrant: true, Expired: false, Flags: ScriptPermissionFlags.WorldPcg, Throws: false),
            (HasGrant: true, Expired: false, Flags: ScriptPermissionFlags.WorldWeather, Throws: true),
        };

        foreach (var c in cases)
        {
            var h = Build(hasGrant: c.HasGrant, expired: c.Expired, flags: c.Flags, permissionThrows: c.Throws);
            var result = await h.Grain.ControlAsync(Request(WorldWeatherControlOp.AdvanceMinutes));

            Assert.False(result.Success);
            Assert.Null(result.Snapshot);
            Assert.False(h.State.Initialized, "授权拒绝不应先改内存初始化字段");
            Assert.Equal(0, h.State.Revision);
            h.Store.Verify(s => s.WriteStateAsync(), Times.Never);
        }
    }

    [Fact]
    public async Task 非正数操作者在查询授权前即拒绝()
    {
        var h = Build();
        var result = await h.Grain.ControlAsync(Request(WorldWeatherControlOp.Pause, operatorId: 0));

        Assert.False(result.Success);
        Assert.Equal(0, h.PermissionCalls);
        Assert.Equal(0, h.State.Revision);
        h.Store.Verify(s => s.WriteStateAsync(), Times.Never);
    }

    [Fact]
    public async Task 非法日期_数值_天气_操作均回滚且不增加修订()
    {
        var h = Build();
        Assert.True(SetTime(h, 10, 1).Success);

        var force = Request(WorldWeatherControlOp.ForceWeather, requestId: 2);
        force.WeatherKind = (int)WeatherKind.Snow;
        force.Intensity = .8;
        force.DurationGameMinutes = 120;
        Assert.True((await h.Grain.ControlAsync(force)).Success);

        var before = Clip(h.State);
        var invalid = new List<WorldWeatherControlRequest>
        {
            new() { Op = WorldWeatherControlOp.SetDateTime, Year = 2026, Month = 13, Day = 1, Hour = 0 },
            new() { Op = WorldWeatherControlOp.AdvanceMinutes, GameMinutes = double.NaN },
            new() { Op = WorldWeatherControlOp.AdvanceMinutes, GameMinutes = 525601 },
            new() { Op = WorldWeatherControlOp.SetDayDuration, DayDurationSeconds = 59 },
            new() { Op = WorldWeatherControlOp.ForceWeather, WeatherKind = 999, Intensity = .5, DurationGameMinutes = 60 },
            new() { Op = WorldWeatherControlOp.ForceWeather, WeatherKind = (int)WeatherKind.Rain, Intensity = 1.5, DurationGameMinutes = 60 },
            new() { Op = WorldWeatherControlOp.ForceWeather, WeatherKind = (int)WeatherKind.Rain, Intensity = .5, DurationGameMinutes = 0 },
            new() { Op = (WorldWeatherControlOp)255 },
        };

        long requestId = 100;
        foreach (var request in invalid)
        {
            request.OperatorCharacterId = OperatorId;
            request.RequestId = ++requestId;
            var result = await h.Grain.ControlAsync(request);
            Assert.False(result.Success, $"非法请求应失败：{request.Op}");
            Assert.Null(result.Snapshot);
            Assert.Equal(before, Clip(h.State));
        }

        h.Store.Verify(s => s.WriteStateAsync(), Times.Exactly(2));
    }

    [Fact]
    public async Task 时间推进与暂停正确写回Clock副本()
    {
        var initial = InitializedPaused(RegionA, Minute(2026, 12, 5, 6, 0));
        var h = Build(state: initial);

        var advance = Request(WorldWeatherControlOp.AdvanceMinutes, requestId: 11);
        advance.GameMinutes = 90;
        var result = await h.Grain.ControlAsync(advance);

        Assert.True(result.Success, result.Message);
        Assert.Equal(Minute(2026, 12, 5, 7, 30), h.State.TotalGameMinutes);
        Assert.Equal(h.State.TotalGameMinutes, result.Snapshot!.TotalGameMinutes);
        Assert.Equal(7, result.Snapshot.Hour);
        Assert.Equal(30, result.Snapshot.Minute);
        Assert.True(h.State.IsPaused);

        var shichen = Request(WorldWeatherControlOp.WaitOneShichen, requestId: 12);
        Assert.True((await h.Grain.ControlAsync(shichen)).Success);
        Assert.Equal(Minute(2026, 12, 5, 9, 30), h.State.TotalGameMinutes);

        var resume = Request(WorldWeatherControlOp.Resume, requestId: 13);
        Assert.True((await h.Grain.ControlAsync(resume)).Success);
        Assert.False(h.State.IsPaused);
        Assert.True(h.State.AnchorUnixMs > 0);
    }

    [Theory]
    [InlineData(WorldWeatherControlOp.WaitUntilDusk, 10, 20, 5, 18)]
    [InlineData(WorldWeatherControlOp.WaitUntilDusk, 18, 0, 6, 18)]
    [InlineData(WorldWeatherControlOp.WaitUntilDawn, 23, 15, 6, 6)]
    [InlineData(WorldWeatherControlOp.WaitUntilDawn, 5, 59, 5, 6)]
    public async Task 等待黄昏黎明精确到目标整点且不残留旧亚分钟(
        WorldWeatherControlOp op, int startHour, int startMinute, int expectedDay, int targetHour)
    {
        var start = Minute(2026, 12, 5, startHour, startMinute);
        var h = Build(state: InitializedPaused(RegionA, start, sub: .37));

        var result = await h.Grain.ControlAsync(Request(op, requestId: 21));

        Assert.True(result.Success, result.Message);
        long expected = Minute(2026, 12, expectedDay, targetHour);
        Assert.Equal(expected, h.State.TotalGameMinutes);
        Assert.Equal(expected, result.Snapshot!.TotalGameMinutes);
        Assert.Equal(expectedDay, result.Snapshot.Day);
        Assert.Equal(targetHour, result.Snapshot.Hour);
        Assert.Equal(0, result.Snapshot.Minute);
        Assert.Equal(0, result.Snapshot.SubMinuteGameMinutes, 6);
    }

    [Fact]
    public async Task 相同RequestId与操作者幂等_不重复修订_不同操作者不去重()
    {
        var h = Build(state: InitializedPaused(RegionA, Minute(2026, 12, 5, 6, 0)));
        var request = Request(WorldWeatherControlOp.AdvanceMinutes, requestId: 31);
        request.GameMinutes = 30;

        var first = await h.Grain.ControlAsync(request);
        var second = await h.Grain.ControlAsync(request);

        Assert.True(first.Success);
        Assert.False(first.Duplicate);
        Assert.True(second.Success);
        Assert.True(second.Duplicate);
        Assert.Equal(1, h.State.Revision);
        Assert.Equal(Minute(2026, 12, 5, 6, 30), h.State.TotalGameMinutes);
        h.Store.Verify(s => s.WriteStateAsync(), Times.Once);

        var otherOperator = Request(WorldWeatherControlOp.AdvanceMinutes, requestId: 31, operatorId: OtherOperatorId);
        otherOperator.GameMinutes = 30;
        var third = await h.Grain.ControlAsync(otherOperator);

        Assert.True(third.Success);
        Assert.False(third.Duplicate);
        Assert.Equal(2, h.State.Revision);
        Assert.Equal(Minute(2026, 12, 5, 7, 0), h.State.TotalGameMinutes);
    }

    [Fact]
    public async Task RequestId为0时不参与幂等去重()
    {
        var h = Build(state: InitializedPaused(RegionA, Minute(2026, 12, 5, 6, 0)));

        for (int i = 0; i < 2; i++)
        {
            var request = Request(WorldWeatherControlOp.WaitOneShichen, requestId: 0);
            Assert.True((await h.Grain.ControlAsync(request)).Success);
        }

        Assert.Equal(2, h.State.Revision);
        Assert.Equal(Minute(2026, 12, 5, 10, 0), h.State.TotalGameMinutes);
    }

    [Fact]
    public async Task 存储写入失败返回失败并回滚_后续重试可生效()
    {
        var h = Build();
        Assert.True(SetTime(h, 9, 41).Success);
        var before = Clip(h.State);

        h.FailWrites = true;
        h.FailReads = false;
        var request = Request(WorldWeatherControlOp.AdvanceMinutes, requestId: 42);
        request.GameMinutes = 45;
        var failed = await h.Grain.ControlAsync(request);

        Assert.False(failed.Success);
        Assert.False(failed.OutcomeUnknown, "回读确认不是本请求后可明确未提交");
        Assert.Contains("未生效", failed.Message);
        Assert.Equal(before, Clip(h.State));

        h.FailWrites = false;
        var retried = await h.Grain.ControlAsync(request);
        Assert.True(retried.Success, retried.Message);
        Assert.Equal(before.Revision + 1, h.State.Revision);
        Assert.Equal(before.Total + 45, h.State.TotalGameMinutes);
        Assert.Equal(42, h.State.LastRequestId);
    }

    [Fact]
    public async Task RegionA_B时间天气修订互不影响()
    {
        var a = Build(RegionA);
        var b = Build(RegionB);

        Assert.True(SetTime(a, 6, 1, day: 5).Success);
        Assert.True(SetTime(b, 12, 1, day: 6).Success);

        var forceA = Request(WorldWeatherControlOp.ForceWeather, requestId: 2);
        forceA.WeatherKind = (int)WeatherKind.Snow;
        forceA.Intensity = .8;
        forceA.DurationGameMinutes = 180;
        Assert.True((await a.Grain.ControlAsync(forceA)).Success);

        var advanceB = Request(WorldWeatherControlOp.AdvanceMinutes, requestId: 2);
        advanceB.GameMinutes = 120;
        Assert.True((await b.Grain.ControlAsync(advanceB)).Success);

        var snapshotA = await a.Grain.GetAsync();
        var snapshotB = await b.Grain.GetAsync();

        Assert.Equal(RegionA, snapshotA.RegionId);
        Assert.Equal(RegionB, snapshotB.RegionId);
        Assert.Equal(5, snapshotA.Day);
        Assert.Equal(6, snapshotA.Hour);
        Assert.True(snapshotA.IsForced);
        Assert.Equal((int)WeatherKind.Snow, snapshotA.WeatherKind);
        Assert.Equal(6, snapshotB.Day);
        Assert.Equal(14, snapshotB.Hour);
        Assert.False(snapshotB.IsForced);
        Assert.Equal(2, snapshotA.Revision);
        Assert.Equal(2, snapshotB.Revision);
        Assert.Equal(RegionA, a.State.RegionId);
        Assert.Equal(RegionB, b.State.RegionId);
    }

    [Fact]
    public async Task 已初始化状态在新Grain实例恢复_不回退()
    {
        long total = Minute(2026, 12, 5, 18, 30);
        var persisted = InitializedPaused(RegionA, total, sub: .25);
        persisted.Revision = 7;
        persisted.LastRequestId = 77;
        persisted.LastOperatorId = OperatorId;

        var reactivated = Build(RegionA, state: persisted);
        var snapshot = await reactivated.Grain.GetAsync();

        Assert.Equal(RegionA, snapshot.RegionId);
        Assert.Equal(7, snapshot.Revision);
        Assert.Equal(total, snapshot.TotalGameMinutes);
        Assert.Equal(.25, snapshot.SubMinuteGameMinutes, 9);
        Assert.Equal(18, snapshot.Hour);
        Assert.Equal(30, snapshot.Minute);
        reactivated.Store.Verify(s => s.WriteStateAsync(), Times.Never);
    }

    [Fact]
    public async Task 只读查询结算anchor到now的elapsed_DTO对齐ServerUnixMs且不写库()
    {
        long baseTotal = Minute(2026, 12, 5, 6, 0);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var state = new WorldWeatherAuthorityState
        {
            RegionId = RegionA,
            Initialized = true,
            TotalGameMinutes = baseTotal,
            SubMinuteGameMinutes = .1,
            AnchorUnixMs = now - 60_000,
            DayDurationSeconds = 86400, // 1 现实秒 = 1 游戏分钟
            IsPaused = false,
            EcologyPhase = (int)WeatherEcologyPhase.SnowCover,
            EcologyPhaseSourceKind = (int)WeatherKind.Snow,
            EcologyPhaseStartTotalMinute = baseTotal,
        };
        var h = Build(RegionA, state: state);
        long persistedTotal = h.State.TotalGameMinutes;
        double persistedSub = h.State.SubMinuteGameMinutes;

        var snapshot = await h.Grain.GetAsync();

        var clock = new RegionWeatherClockState
        {
            TotalGameMinutes = persistedTotal,
            SubMinuteGameMinutes = persistedSub,
            AnchorUnixMs = state.AnchorUnixMs,
            DayDurationSeconds = state.DayDurationSeconds,
            IsPaused = state.IsPaused,
        };
        double expectedExact = RegionWeatherClockModel.GetTotalGameMinutesAt(clock, snapshot.ServerUnixMs);
        Assert.True(snapshot.TotalGameMinutes > baseTotal, "只读快照必须包含 anchor→now 的推进");
        Assert.Equal(expectedExact, snapshot.TotalGameMinutes + snapshot.SubMinuteGameMinutes, 6);
        Assert.Equal(RegionWeatherClockModel.FloorMinute(expectedExact), snapshot.TotalGameMinutes);

        // GetAsync 只推导 DTO，不结算并改写权威状态，也不产生存储写。
        Assert.Equal(persistedTotal, h.State.TotalGameMinutes);
        Assert.Equal(persistedSub, h.State.SubMinuteGameMinutes);
        h.Store.Verify(s => s.WriteStateAsync(), Times.Never);

        var second = await h.Grain.GetAsync();
        Assert.True(second.TotalGameMinutes + second.SubMinuteGameMinutes >=
                    snapshot.TotalGameMinutes + snapshot.SubMinuteGameMinutes);
        h.Store.Verify(s => s.WriteStateAsync(), Times.Never);
    }

    /// <summary>全体服务端停机后激活：时辰冻结在"最后一拍"，停机时长不计入游戏时间。</summary>
    [Fact]
    public async Task 全体停机后激活_只结算到最后一拍且不补算停机时长()
    {
        long baseTotal = Minute(2026, 12, 5, 6, 0);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long anchor = now - 3_600_000;
        var state = new WorldWeatherAuthorityState
        {
            RegionId = RegionA,
            Initialized = true,
            TotalGameMinutes = baseTotal,
            AnchorUnixMs = anchor,
            DayDurationSeconds = 86400, // 1 现实分钟 = 1 游戏分钟
            IsPaused = false,
        };
        var liveness = new FakeLiveness
        {
            // 最后一台服务端在 30 分钟前打完最后一拍，此后全体停机
            Probe = new WorldClockLivenessProbe(true, now - 1_800_000, 0),
        };
        var h = Build(RegionA, state: state, liveness: liveness);

        await GrainTestHarness.ActivateAsync(h.Grain);
        var snapshot = await h.Grain.GetAsync();

        Assert.Equal(1, liveness.ProbeCalls);
        // 只补上"服务端确实在运行"的 30 分钟；停机 30 分钟不计入
        Assert.True(snapshot.TotalGameMinutes >= baseTotal + 30 && snapshot.TotalGameMinutes <= baseTotal + 32,
            $"冻结后时辰应只前进 30 分钟，实际 {snapshot.TotalGameMinutes - baseTotal} 分钟");
        // 恢复后锚点重置到本刻，停机不再被计入后续推导
        Assert.InRange(h.State.AnchorUnixMs, now, now + 5000);
    }

    /// <summary>集群仍有别的服务端存活：时辰连续流逝，不做停机冻结。</summary>
    [Fact]
    public async Task 集群仍有服务端存活时时辰连续流逝且锚点不变()
    {
        long baseTotal = Minute(2026, 12, 5, 6, 0);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long anchor = now - 3_600_000;
        var state = new WorldWeatherAuthorityState
        {
            RegionId = RegionA,
            Initialized = true,
            TotalGameMinutes = baseTotal,
            AnchorUnixMs = anchor,
            DayDurationSeconds = 86400,
            IsPaused = false,
        };
        var liveness = new FakeLiveness
        {
            Probe = new WorldClockLivenessProbe(true, now - 1000, 1),
        };
        var h = Build(RegionA, state: state, liveness: liveness);

        await GrainTestHarness.ActivateAsync(h.Grain);
        var snapshot = await h.Grain.GetAsync();

        Assert.True(snapshot.TotalGameMinutes >= baseTotal + 60 && snapshot.TotalGameMinutes <= baseTotal + 62,
            $"连续运行时时辰应前进 1 小时，实际 {snapshot.TotalGameMinutes - baseTotal} 分钟");
        Assert.Equal(anchor, h.State.AnchorUnixMs);
    }

    /// <summary>存活探测失败：按连续运行处理——宁可漏一次冻结，也不凭空给世界停表。</summary>
    [Fact]
    public async Task 存活探测失败时按连续运行处理()
    {
        long baseTotal = Minute(2026, 12, 5, 6, 0);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long anchor = now - 3_600_000;
        var state = new WorldWeatherAuthorityState
        {
            RegionId = RegionA,
            Initialized = true,
            TotalGameMinutes = baseTotal,
            AnchorUnixMs = anchor,
            DayDurationSeconds = 86400,
            IsPaused = false,
        };
        var liveness = new FakeLiveness { ProbeThrows = true };
        var h = Build(RegionA, state: state, liveness: liveness);

        await GrainTestHarness.ActivateAsync(h.Grain);
        var snapshot = await h.Grain.GetAsync();

        Assert.Equal(1, liveness.ProbeCalls);
        Assert.True(snapshot.TotalGameMinutes >= baseTotal + 60 && snapshot.TotalGameMinutes <= baseTotal + 62,
            $"探测失败时应连续运行，实际 {snapshot.TotalGameMinutes - baseTotal} 分钟");
        Assert.Equal(anchor, h.State.AnchorUnixMs);
    }

    /// <summary>暂停的时辰在全体停机恢复后仍不推进（暂停语义优先于停机结算）。</summary>
    [Fact]
    public async Task 暂停时将时辰跨越停机激活仍不推进()
    {
        long baseTotal = Minute(2026, 12, 5, 6, 0);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var state = InitializedPaused(RegionA, baseTotal);
        state.AnchorUnixMs = now - 3_600_000;
        state.DayDurationSeconds = 86400;
        var liveness = new FakeLiveness
        {
            Probe = new WorldClockLivenessProbe(true, now - 1_800_000, 0),
        };
        var h = Build(RegionA, state: state, liveness: liveness);

        await GrainTestHarness.ActivateAsync(h.Grain);
        var snapshot = await h.Grain.GetAsync();

        Assert.Equal(0, liveness.ProbeCalls);
        Assert.Equal(baseTotal, snapshot.TotalGameMinutes);
        Assert.True(snapshot.IsPaused);
    }

    [Fact]
    public async Task 首次Get写一次初始状态_后续Get不重复写()
    {
        var h = Build();

        var first = await h.Grain.GetAsync();
        var second = await h.Grain.GetAsync();

        Assert.Equal(RegionA, first.RegionId);
        Assert.Equal(RegionA, h.Persisted!.RegionId);
        Assert.True(h.Persisted.Initialized);
        Assert.Equal(first.TotalGameMinutes, h.Persisted.TotalGameMinutes);
        h.Store.Verify(s => s.WriteStateAsync(), Times.Once);
        Assert.Equal(second.Revision, first.Revision);
    }

    [Fact]
    public async Task 只读快照保留生态阶段起点以执行最短保持时间()
    {
        long minute = Minute(2026, 7, 15, 12, 0);
        var state = InitializedPaused(RegionA, minute);
        state.EcologyPhase = (int)WeatherEcologyPhase.Blizzard;
        state.EcologyPhaseStartTotalMinute = minute;
        var h = Build(state: state);

        var snapshot = await h.Grain.GetAsync();

        Assert.Equal(WeatherEcologyPhase.Blizzard, (WeatherEcologyPhase)snapshot.EcologyPhase);
        Assert.Equal(minute, snapshot.EcologyPhaseStartTotalMinute);
    }

    [Fact]
    public async Task 成功控制审计包含区域操作者参数前后状态与结果()
    {
        var h = Build();
        var request = Request(WorldWeatherControlOp.ForceWeather, requestId: 51);
        request.WeatherKind = (int)WeatherKind.Blizzard;
        request.Intensity = .75;
        request.DurationGameMinutes = 120;

        var result = await h.Grain.ControlAsync(request);

        Assert.True(result.Success, result.Message);
        var audit = Assert.Single(h.Audits);
        Assert.Equal(OperatorId, audit.GmId);
        Assert.Equal("Script.WorldWeather", audit.OperationType);
        Assert.Contains($"region={RegionA}", audit.Details);
        Assert.Contains("beforeRevision=0", audit.Details);
        Assert.Contains("rev=0", audit.Details);
        Assert.Contains("rev=1", audit.Details);
        Assert.Contains("op=ForceWeather", audit.Details);
        Assert.Contains("weather=11", audit.Details);
        Assert.Contains("intensity=0.75", audit.Details);
        Assert.Contains("duration=120", audit.Details);
        Assert.Contains("result=成功", audit.Details);
        Assert.Contains("forced=True:Blizzard", audit.Details);
        Assert.Equal(result.Snapshot!.ForcedEndTotalMinute, h.State.ForcedEndTotalMinute);
        Assert.Equal(h.State.EcologyPhaseStartTotalMinute, result.Snapshot.EcologyPhaseStartTotalMinute);
    }

    [Fact]
    public async Task 同RequestId不同参数被拒绝且不增加修订()
    {
        var h = Build(state: InitializedPaused(RegionA, Minute(2026, 12, 5, 6, 0)));
        var first = Request(WorldWeatherControlOp.AdvanceMinutes, requestId: 71);
        first.GameMinutes = 30;
        Assert.True((await h.Grain.ControlAsync(first)).Success);
        long revision = h.State.Revision;

        var conflict = Request(WorldWeatherControlOp.AdvanceMinutes, requestId: 71);
        conflict.GameMinutes = 90;
        var result = await h.Grain.ControlAsync(conflict);

        Assert.False(result.Success);
        Assert.Contains("不同控制参数", result.Message);
        Assert.Equal(revision, h.State.Revision);
        Assert.Equal(Minute(2026, 12, 5, 6, 30), h.State.TotalGameMinutes);
    }

    [Fact]
    public async Task 审计失败保留补偿并在后续查询重试成功()
    {
        var h = Build();
        h.FailAudits = true;
        var request = Request(WorldWeatherControlOp.Pause, requestId: 72);

        var result = await h.Grain.ControlAsync(request);

        h.Gm.Verify(g => g.RecordAuditLogAsync(It.IsAny<GmAuditEntry>()), Times.Once);
        Assert.True(result.Success, result.Message);
        Assert.True(result.AuditPending, result.Message);
        Assert.Single(h.State.PendingAudits);
        Assert.Empty(h.Audits);

        h.FailAudits = false;
        await h.Grain.GetAsync();

        Assert.Empty(h.State.PendingAudits);
        Assert.Single(h.Audits);
    }

    [Fact]
    public async Task 写超时但实际提交_回读确认后同RequestId不重复快进()
    {
        var h = Build(state: InitializedPaused(RegionA, Minute(2026, 12, 5, 6, 0)));
        var request = Request(WorldWeatherControlOp.AdvanceMinutes, requestId: 61);
        request.GameMinutes = 30;
        h.CommittedWhileWriteFailed = true;
        h.FailWrites = true;

        var unknown = await h.Grain.ControlAsync(request);

        Assert.True(unknown.Success, $"回读已确认提交，应按幂等成功处理：{unknown.Message} unknown={unknown.OutcomeUnknown}");
        Assert.True(unknown.Duplicate);
        Assert.False(unknown.OutcomeUnknown);
        Assert.Equal(1, h.Reads);

        h.FailWrites = false;
        var retry = await h.Grain.ControlAsync(request);

        Assert.True(retry.Success);
        Assert.True(retry.Duplicate);
        Assert.Equal(1, h.State.Revision);
        Assert.Equal(Minute(2026, 12, 5, 6, 30), h.State.TotalGameMinutes);
        h.Store.Verify(s => s.WriteStateAsync(), Times.Once);
    }

    [Fact]
    public async Task 写超时且回读失败_结果未知且重试不再次执行()
    {
        var h = Build(state: InitializedPaused(RegionA, Minute(2026, 12, 5, 6, 0)));
        var request = Request(WorldWeatherControlOp.AdvanceMinutes, requestId: 62);
        request.GameMinutes = 30;
        h.FailWrites = true;
        h.FailReads = true;

        var unknown = await h.Grain.ControlAsync(request);
        Assert.False(unknown.Success);
        Assert.True(unknown.OutcomeUnknown);
        Assert.Contains("未知", unknown.Message);

        var retry = await h.Grain.ControlAsync(request);
        Assert.False(retry.Success);
        Assert.True(retry.OutcomeUnknown);
        Assert.Equal(0, h.State.Revision);
        Assert.Equal(2, h.Reads); // 首次失败回读 + 未决重试回读
    }

    [Fact]
    public async Task 自定义节气表生效_状态版本不兼容明确拒绝()
    {
        var custom = SolarTermCalendar.DefaultDates
            .Select(x => x.Term == SolarTerm.BeginningOfSpring ? x with { Day = 6 } : x)
            .Select(x => new WorldWeatherTermDate
            {
                Term = (int)x.Term, Month = x.Month, Day = x.Day, Name = x.Name,
            }).ToList();
        var options = new WorldWeatherOptions { SolarTerms = custom };
        var h = Build(options: options);

        var beforeSpring = await h.Grain.GetAsync();
        Assert.NotEqual((int)SolarTerm.BeginningOfSpring, beforeSpring.SolarTerm);

        var incompatible = InitializedPaused(RegionA, Minute(2026, 12, 5, 6, 0));
        incompatible.ConfigVersion = 999;
        var bad = Build(RegionB, state: incompatible);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bad.Grain.GetAsync());
        var control = await bad.Grain.ControlAsync(Request(WorldWeatherControlOp.Pause, requestId: 70));
        Assert.False(control.Success);
        Assert.Contains("配置版本", control.Message);
    }

    [Fact]
    public void 配置版本自相矛盾或节气非法时校验明确失败()
    {
        Assert.Throws<ArgumentException>(() => new WorldWeatherOptions
        {
            ConfigVersion = 2,
            SupportedConfigVersion = 1,
        }.Validate());
    }
}
