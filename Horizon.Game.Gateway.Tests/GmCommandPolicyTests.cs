using System;
using System.Collections.Generic;
using Horizon.Orleans.Interface.World;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 聊天「系统」频道 GM 指令通道的安全策略纯逻辑测试。
/// <para>
/// 覆盖：指令解析（含别名/危险指令识别）、熔断阈值（连续 3 次 / 5 分钟内 5 次）、
/// 以及组合场景（成功执行清零连续违规）。判定规则集中在 <see cref="GmCommandPolicy"/>，
/// 这里不依赖 Orleans 运行时与数据库，可完全离屏运行。
/// </para>
/// </summary>
public class GmCommandPolicyTests
{
    // ==================== 指令解析 ====================

    [Fact]
    public void TryParse_RecognizesGmPrefixAndAliases()
    {
        var ban = GmCommandPolicy.TryParseCommand("/gm ban 12345 作弊");
        Assert.NotNull(ban);
        Assert.Equal("BanCharacter", ban!.Command);
        Assert.Equal("12345 作弊", ban.Args);
        Assert.True(GmCommandPolicy.IsDangerous(ban.Command));
        Assert.Equal(2, ban.MinGmLevel);   // 危险指令要求 GM 等级 ≥2

        var announce = GmCommandPolicy.TryParseCommand("gm announce 服务器维护");
        Assert.NotNull(announce);
        Assert.Equal("BroadcastAnnouncement", announce!.Command);
        Assert.False(GmCommandPolicy.IsDangerous(announce.Command));
        Assert.Equal(1, announce.MinGmLevel);
    }

    [Fact]
    public void TryParse_MapsAllDangerousAliases()
    {
        Assert.Equal("GrantCompensation", GmCommandPolicy.TryParseCommand("/gm comp 1 100")!.Command);
        Assert.Equal("TeleportCharacter", GmCommandPolicy.TryParseCommand("/gm tp 1 2 3 4")!.Command);
        Assert.Equal("SendGlobalMail", GmCommandPolicy.TryParseCommand("/gm globalmail hi")!.Command);
        Assert.Equal("RevokePassportGm", GmCommandPolicy.TryParseCommand("/gm revokegm abc")!.Command);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("hello world")]        // 无 GM 前缀
    [InlineData("/gm")]                // 只有前缀
    [InlineData("/gm   ")]
    public void TryParse_ReturnsNull_ForNonGmInput(string raw)
    {
        Assert.Null(GmCommandPolicy.TryParseCommand(raw));
    }

    [Fact]
    public void TryParse_NormalizesFullWidthInput()
    {
        // 中文输入法全角模式下的实际输入：／ｇｍ　ｅｘｐ　７１　１０００
        var parsed = GmCommandPolicy.TryParseCommand("／ｇｍ　ｅｘｐ　７１　１０００");
        Assert.NotNull(parsed);
        Assert.Equal("AddExp", parsed!.Command);
        Assert.Equal("71 1000", parsed.Args);
    }

    [Fact]
    public void TryParse_CanonicalNamePassesThrough()
    {
        var parsed = GmCommandPolicy.TryParseCommand("/gm BanCharacter 999 理由");
        Assert.NotNull(parsed);
        Assert.Equal("BanCharacter", parsed!.Command);   // 已是规范名
    }

    // ==================== 熔断阈值 ====================

    [Fact]
    public void ShouldRevoke_False_BelowThresholds()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Assert.False(GmCommandPolicy.ShouldRevoke(1, new List<long> { now }, now));
        Assert.False(GmCommandPolicy.ShouldRevoke(2, new List<long> { now, now }, now));
        // 连续 2 次但窗口内 4 次 → 均未达阈值
        Assert.False(GmCommandPolicy.ShouldRevoke(2, Times(now, 4), now));
    }

    [Fact]
    public void ShouldRevoke_True_OnThreeConsecutive()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        // 只有窗口内 1 次，但连续已达 3 次 → 熔断
        Assert.True(GmCommandPolicy.ShouldRevoke(3, new List<long> { now }, now));
    }

    [Fact]
    public void ShouldRevoke_True_OnFiveWithinWindow()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        // 连续被成功执行清零（这里传小值），但 5 分钟内累计 5 次 → 熔断
        Assert.True(GmCommandPolicy.ShouldRevoke(1, Times(now, 5), now));
    }

    [Fact]
    public void ShouldRevoke_False_WhenFiveAreOutsideWindow()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long olderThanWindow = now - (long)GmCommandPolicy.ViolationWindow.TotalMilliseconds - 1000;
        // 5 次都在窗口之外 → 不熔断（且 Grain 侧会裁掉这些旧记录）
        Assert.False(GmCommandPolicy.ShouldRevoke(1, Times(olderThanWindow, 5), now));
    }

    [Fact]
    public void ShouldRevoke_True_OnMixedWindow()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long inWindow = now - 1000;
        long outWindow = now - (long)GmCommandPolicy.ViolationWindow.TotalMilliseconds - 5000;
        var stamps = new List<long> { outWindow, outWindow, inWindow, inWindow, inWindow, inWindow, inWindow };
        // 窗口内恰好 5 次 → 熔断
        Assert.True(GmCommandPolicy.ShouldRevoke(1, stamps, now));
    }

    private static List<long> Times(long timestamp, int count)
    {
        var list = new List<long>(count);
        for (int i = 0; i < count; i++) list.Add(timestamp);
        return list;
    }
}
