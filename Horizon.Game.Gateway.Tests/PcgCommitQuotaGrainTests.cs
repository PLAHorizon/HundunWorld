using System;
using System.Threading.Tasks;
using Horizon.Orleans.Grains.World;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Orleans;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 每 GM 每日提交配额（M5）。三条判据：跨日重置、次数上限、字节上限。
/// </summary>
public sealed class PcgCommitQuotaGrainTests
{
    private static (PcgCommitQuotaGrain Grain, PcgCommitQuotaState State, Mock<IPersistentState<PcgCommitQuotaState>> Store)
        Build(PcgRegionOptions? options)
    {
        var state = new PcgCommitQuotaState();
        var store = new Mock<IPersistentState<PcgCommitQuotaState>>();
        store.SetupGet(s => s.State).Returns(state);
        store.Setup(s => s.WriteStateAsync()).Returns(Task.CompletedTask);

        var grain = new PcgCommitQuotaGrain(
            NullLogger<PcgCommitQuotaGrain>.Instance,
            store.Object,
            options);

        return (grain, state, store);
    }

    [Fact]
    public async Task 次数上限之后一律拒绝且不再累加()
    {
        var (grain, state, _) = Build(new PcgRegionOptions { DailyCommitLimit = 2, DailyCommitBytes = 0 });

        Assert.True((await grain.TryConsumeAsync(100)).Allowed);
        Assert.True((await grain.TryConsumeAsync(100)).Allowed);

        var third = await grain.TryConsumeAsync(100);

        Assert.False(third.Allowed);
        Assert.Contains("次数已用尽", third.Message);
        Assert.Equal(2, state.Commits);   // 被拒不计数
    }

    [Fact]
    public async Task 字节额度不足时拒绝()
    {
        var (grain, state, _) = Build(new PcgRegionOptions { DailyCommitLimit = 0, DailyCommitBytes = 250 });

        Assert.True((await grain.TryConsumeAsync(200)).Allowed);

        var second = await grain.TryConsumeAsync(100);

        Assert.False(second.Allowed);
        Assert.Contains("字节额度不足", second.Message);
        Assert.Equal(200, state.Bytes);
    }

    [Fact]
    public async Task 跨日自动重置计数()
    {
        var (grain, state, _) = Build(new PcgRegionOptions { DailyCommitLimit = 1, DailyCommitBytes = 0 });

        // 昨天的残留：日期号故意写成 20000101。
        state.DayKey = 20000101;
        state.Commits = 99;

        var verdict = await grain.TryConsumeAsync(10);

        Assert.True(verdict.Allowed);
        Assert.Equal(1, state.Commits);
        Assert.Equal(PcgCommitQuotaGrain.DayKeyOf(DateTime.UtcNow), state.DayKey);
    }

    [Fact]
    public async Task 不限额度时永远放行且不写状态()
    {
        var (grain, state, store) = Build(new PcgRegionOptions { DailyCommitLimit = 0, DailyCommitBytes = 0 });

        // 日期已经是今天：避免把"跨日重置那一次写"算进来，这里要验的是"不限额度不算账"。
        state.DayKey = PcgCommitQuotaGrain.DayKeyOf(DateTime.UtcNow);

        for (int i = 0; i < 5; i++)
            Assert.True((await grain.TryConsumeAsync(1024)).Allowed);

        Assert.Equal(0, state.Commits);
        store.Verify(s => s.WriteStateAsync(), Times.Never);
    }

    [Fact]
    public void 日号按北京时间折算()
    {
        // 2026-12-05 16:30 UTC = 2026-12-06 00:30 北京 → 已经是新的一天。
        Assert.Equal(20261206, PcgCommitQuotaGrain.DayKeyOf(new DateTime(2026, 12, 5, 16, 30, 0, DateTimeKind.Utc)));
        Assert.Equal(20261205, PcgCommitQuotaGrain.DayKeyOf(new DateTime(2026, 12, 5, 15, 30, 0, DateTimeKind.Utc)));
    }
}
