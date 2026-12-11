using Horizon.Game.Weather.Contracts.Clock;
using Horizon.Game.Weather.Contracts.Pcg;
using Weather.Runtime;

namespace Horizon.Game.Weather.Tests;

public sealed class RegionCacheAndRebuildQueueTests
{
    private static RegionWeatherCache.Entry Entry(long region, long revision, long serverMs, long minutes) => new()
    {
        RegionId = region,
        Revision = revision,
        ServerUnixMs = serverMs,
        Clock = new RegionWeatherClockState
        {
            RegionId = region,
            TotalGameMinutes = minutes,
            AnchorUnixMs = serverMs,
            DayDurationSeconds = 1200,
        },
    };

    [Fact]
    public void 区域缓存按Revision去重且快照可强制校准()
    {
        var cache = new RegionWeatherCache();
        cache.SetOwnerRegion(1);
        Assert.True(cache.Apply(Entry(1, 2, 1000, 100), 1000, false));
        Assert.False(cache.Apply(Entry(1, 1, 1000, 50), 1000, false));
        Assert.Equal(2, cache.Current!.Revision);
        Assert.True(cache.Apply(Entry(1, 1, 2000, 80), 2000, true));
        Assert.Equal(1, cache.Current.Revision);
    }

    [Fact]
    public void 多区域独立外推且只有Owner驱动Current()
    {
        var cache = new RegionWeatherCache();
        long initial = Horizon.Game.Weather.Contracts.Clock.RegionWeatherClockModel.CreateInitialTotalMinutes(2026, 2, 4, 6, 0);
        cache.Apply(Entry(1, 1, 1000, initial), 1000, true);
        cache.Apply(Entry(2, 1, 1000, initial + 600), 1000, true);
        cache.SetOwnerRegion(1);
        var envA = cache.ToEnvironment(cache.Current!, 2000);
        Assert.Equal(1, envA.RegionId);

        cache.SetOwnerRegion(2);
        Assert.Equal(2, cache.OwnerRegionId);
        Assert.Equal(2, cache.Current!.RegionId);
        var envB = cache.ToEnvironment(cache.Current, 2000);
        Assert.Equal(2, envB.RegionId);
        Assert.NotEqual(envA.DateTime, envB.DateTime);
    }

    private static RegionEnvironmentSnapshot Env(long region) => new()
    {
        RegionId = region,
        Season = Horizon.Game.Weather.Contracts.Calendar.WeatherSeason.Spring,
    };

    [Fact]
    public void 客户端跨天气槽外推会更新天气而非只改日期()
    {
        var cache = new RegionWeatherCache();
        long initial = RegionWeatherClockModel.CreateInitialTotalMinutes(2026, 7, 15, 0, 0);
        var entry = Entry(1, 1, 1000, initial);
        cache.Apply(entry, 1000, true);
        var before = cache.Resolve(1, 1000)!;
        Assert.Equal(0, before.DateTime.Hour);

        long laterMs = 1000 + 300 * 1000; // 1200 现实秒/日：6 游戏小时 = 300 现实秒。
        var after = cache.Resolve(1, laterMs)!;
        Assert.Equal(6, after.DateTime.Hour);
        Assert.Equal(0, after.DateTime.Minute);
    }

    [Fact]
    public void 客户端按权威结束分钟退出强制天气并保留生态起点()
    {
        var cache = new RegionWeatherCache();
        long initial = RegionWeatherClockModel.CreateInitialTotalMinutes(2026, 7, 15, 12, 0);
        var entry = Entry(1, 1, 1000, initial);
        entry.IsForced = true;
        entry.ForcedKind = Horizon.Game.Weather.Contracts.Weather.WeatherKind.Blizzard;
        entry.ForcedIntensity = .9;
        entry.ForcedEndTotalMinute = initial + 60;
        entry.EcologyPhaseStartTotalMinute = initial - 30;
        cache.Apply(entry, 1000, true);

        entry.Weather = entry.Weather with
        {
            EcologyPhase = Horizon.Game.Weather.Contracts.Weather.WeatherEcologyPhase.Blizzard,
        };
        entry.EcologyPhaseSourceKind = Horizon.Game.Weather.Contracts.Weather.WeatherKind.Blizzard;
        entry.EcologyPhaseStartTotalMinute = initial - 30;

        var during = cache.Resolve(1, 1000)!;
        Assert.Equal(Horizon.Game.Weather.Contracts.Weather.WeatherKind.Blizzard, during.Weather.Kind);
        Assert.Equal(initial - 30, entry.EcologyPhaseStartTotalMinute);

        // 日时长 1200 秒：60 游戏分钟 = 50 现实秒。
        long afterMs = 1000 + 50_000;
        var after = cache.Resolve(1, afterMs)!;
        Assert.NotEqual(Horizon.Game.Weather.Contracts.Weather.WeatherKind.Blizzard, after.Weather.Kind);
        Assert.Equal(cache.ToEnvironment(after, afterMs).EcologyPhase, after.Weather.EcologyPhase);
    }

    [Fact]
    public void 断线外推有上限并冻结时间等待校准()
    {
        var cache = new RegionWeatherCache();
        long initial = RegionWeatherClockModel.CreateInitialTotalMinutes(2026, 7, 15, 0, 0);
        cache.Apply(Entry(1, 1, 1000, initial), 1000, true);
        long cap = cache.MaxOfflineExtrapolationMs;

        var atCap = cache.Resolve(1, 1000 + cap)!;
        Assert.False(atCap.ExtrapolationClamped);

        var beyond = cache.Resolve(1, 1000 + cap + 86_400_000)!;
        Assert.True(beyond.ExtrapolationClamped);
        Assert.Equal(atCap.DateTime, beyond.DateTime);
        Assert.Equal(atCap.Weather.Kind, beyond.Weather.Kind);
    }

    [Fact]
    public void 同修订的旧快照不会把客户端时辰往回拨()
    {
        var cache = new RegionWeatherCache();
        cache.SetOwnerRegion(1);
        long initial = RegionWeatherClockModel.CreateInitialTotalMinutes(2026, 2, 4, 6, 0);
        Assert.True(cache.Apply(Entry(1, 7, 5_000, initial + 120), 5_000, false));

        // 同一修订但服务端时刻更早：这是乱序到达的旧快照，套用会让时辰回退，
        // 进而让 PCG 在季/节气/生态期之间来回跳。
        Assert.False(cache.Apply(Entry(1, 7, 4_000, initial + 60), 6_000, false));
        Assert.Equal(initial + 120, cache.Current!.Clock.TotalGameMinutes);

        // 新修订或强制校准（进世界/主动查询）仍然生效。
        Assert.True(cache.Apply(Entry(1, 8, 6_000, initial + 180), 6_000, false));
        Assert.Equal(initial + 180, cache.Current!.Clock.TotalGameMinutes);
        Assert.True(cache.Apply(Entry(1, 1, 7_000, initial + 240), 7_000, true));
        Assert.Equal(initial + 240, cache.Current!.Clock.TotalGameMinutes);
    }

    [Fact]
    public void 只有在线且未超时外推的环境才标记为与客户端对齐()
    {
        var cache = new RegionWeatherCache();
        cache.SetOwnerRegion(1);
        long initial = RegionWeatherClockModel.CreateInitialTotalMinutes(2026, 2, 4, 6, 0);
        cache.Apply(Entry(1, 1, 1000, initial), 1000, true);

        long cap = cache.MaxOfflineExtrapolationMs;
        Assert.True(cache.ToEnvironment(cache.Current!, 1000, authoritativeClock: true).IsAuthoritative);
        // 预览/本地调试钟：结论只驱动表现，不能当世界时间。
        Assert.False(cache.ToEnvironment(cache.Current!, 1000, authoritativeClock: false).IsAuthoritative);
        // 超出离线外推上限：时钟已冻结，同样不能算对齐。
        Assert.False(cache.ToEnvironment(cache.Current!, 1000 + cap + 1, authoritativeClock: true).IsAuthoritative);
    }

    [Fact]
    public void 出队后取消绑定会使旧版本失效()
    {
        var q = new WeatherRebuildQueue();
        q.Enqueue("a", Env(1), "old");
        var item = q.DequeueBatch()[0];
        Assert.True(q.CancelBinding("a"));
        Assert.False(q.IsCurrent(item));
    }

    [Fact]
    public void 队列相同指纹不重复且每帧有预算()
    {
        var q = new WeatherRebuildQueue { MaxItemsPerFrame = 1 };
        Assert.True(q.Enqueue("a", Env(1), "g1"));
        Assert.False(q.Enqueue("a", Env(1), "g1"));
        Assert.True(q.Enqueue("b", Env(1), "g2"));
        Assert.Equal(2, q.Count);
        var batch = q.DequeueBatch();
        Assert.Single(batch);
        Assert.Equal("a", batch[0].BindingId);
        Assert.Single(q.DequeueBatch());
        Assert.Empty(q.DequeueBatch());
    }

    [Fact]
    public void 旧任务版本失效且跨区取消隔离()
    {
        var q = new WeatherRebuildQueue();
        q.Enqueue("a", Env(1), "old");
        var old = q.DequeueBatch()[0];
        q.Enqueue("a", Env(1), "new");
        Assert.False(q.IsCurrent(old));
        var latest = q.DequeueBatch()[0];
        Assert.True(q.IsCurrent(latest));

        q.Enqueue("b", Env(2), "region2");
        q.Enqueue("a", Env(1), "region1");
        Assert.Equal(1, q.CancelRegion(2));
        Assert.Equal(1, q.Count);
        q.Clear();
        Assert.Equal(0, q.Count);
    }

    [Fact]
    public void 失败任务达到上限后进入死信不无限重试()
    {
        var q = new WeatherRebuildQueue { MaxAttempts = 2 };
        q.Enqueue("a", Env(1), "g");
        var item = q.DequeueBatch()[0];
        Assert.True(q.RequeueAfterFailure(item, "missing"));
        var retry = q.DequeueBatch()[0];
        Assert.False(q.RequeueAfterFailure(retry, "missing"));
        Assert.Equal(1, q.DeadLetterCount);
        Assert.Equal(0, q.Count);
        Assert.Contains("missing", q.LastError);
    }
}
