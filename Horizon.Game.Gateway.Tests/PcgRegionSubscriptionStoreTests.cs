using System.Collections.Generic;
using Horizon.Game.Core.Handlers;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 区域订阅登记处：跨网关扇出依赖它给出的区域并集和变更通知。
/// </summary>
public class PcgRegionSubscriptionStoreTests
{
    [Fact]
    public void 区域并集含OwnerRegion并去重排序()
    {
        var store = new PcgRegionSubscriptionStore();

        store.Set(1001, 301, new long[] { 101, 102, 101 });
        store.Set(1002, 302, new long[] { 102, 201 });

        Assert.Equal(new long[] { 101, 102, 201, 301, 302 }, store.GetSubscribedRegions());
    }

    [Fact]
    public void 空登记返回空区域集合()
    {
        var store = new PcgRegionSubscriptionStore();

        Assert.Empty(store.GetSubscribedRegions());

        store.Set(1001, 0, new long[] { 0, -1 });
        Assert.Empty(store.GetSubscribedRegions());
    }

    [Fact]
    public void 换区和断开都会通知订阅变更()
    {
        var store = new PcgRegionSubscriptionStore();
        int changes = 0;
        store.Changed += () => changes++;

        store.Set(1001, 0, new long[] { 101 });
        Assert.Equal(1, changes);

        store.Set(1001, 0, new long[] { 201 });
        Assert.Equal(2, changes);

        store.Set(1001, 0, new long[] { 0 });
        Assert.Equal(3, changes);
        Assert.Empty(store.GetSubscribedRegions());
    }

    [Fact]
    public void 删除不存在的连接不触发通知()
    {
        var store = new PcgRegionSubscriptionStore();
        int changes = 0;
        store.Changed += () => changes++;

        store.Remove(1001);

        Assert.Equal(0, changes);
    }
}
