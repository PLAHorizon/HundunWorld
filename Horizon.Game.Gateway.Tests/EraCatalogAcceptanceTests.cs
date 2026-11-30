using Horizon.Game.Message.Enums;
using Horizon.Orleans.Grains;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// EraCatalog（世代规则纯函数）的验收测试：覆盖 A2 边界、槽位表、A4 门禁文案。
/// 纯函数，不依赖数据库/集群/PIE，可随时跑。
/// </summary>
public class EraCatalogAcceptanceTests
{
    [Theory]
    [InlineData(1, SkillEra.Flesh)]
    [InlineData(30, SkillEra.Flesh)]
    [InlineData(31, SkillEra.Inner)]
    [InlineData(90, SkillEra.Inner)]
    [InlineData(91, SkillEra.Grandmaster)]
    [InlineData(165, SkillEra.Grandmaster)]
    [InlineData(166, SkillEra.Xianxia)]
    [InlineData(255, SkillEra.Xianxia)]
    [InlineData(256, SkillEra.Immortal)]
    [InlineData(300, SkillEra.Immortal)]
    public void A2_EraForLevel_Boundaries(int level, SkillEra expected)
        => Assert.Equal(expected, EraCatalog.EraForLevel(level));

    [Theory]
    [InlineData(SkillEra.Flesh, 0, 0, 0, 0, 4)]
    [InlineData(SkillEra.Inner, 4, 1, 0, 1, 4)]
    [InlineData(SkillEra.Grandmaster, 6, 1, 1, 1, 4)]
    [InlineData(SkillEra.Xianxia, 8, 2, 1, 1, 4)]
    [InlineData(SkillEra.Immortal, 10, 2, 2, 1, 4)]
    public void A2_SlotCaps_Table(SkillEra era, int active, int heart, int ultimate, int lightness, int actions)
    {
        var c = EraCatalog.SlotCaps(era);
        Assert.Equal((active, heart, ultimate, lightness, actions),
            (c.Active, c.Heart, c.Ultimate, c.Lightness, c.Actions));
    }

    [Fact]
    public void A2_UnlockLevel_Table()
    {
        Assert.Equal(1, EraCatalog.UnlockLevel(SkillEra.Flesh));
        Assert.Equal(31, EraCatalog.UnlockLevel(SkillEra.Inner));
        Assert.Equal(91, EraCatalog.UnlockLevel(SkillEra.Grandmaster));
        Assert.Equal(166, EraCatalog.UnlockLevel(SkillEra.Xianxia));
        Assert.Equal(256, EraCatalog.UnlockLevel(SkillEra.Immortal));
    }

    [Fact]
    public void A4_GateBlocker_ContainsEraNameAndLevel()
    {
        var blocked = EraCatalog.GateBlocker(SkillEra.Grandmaster, 37);
        Assert.NotNull(blocked);
        Assert.Contains("宗师", blocked);
        Assert.Contains("91", blocked);
        // 已解锁不回门禁
        Assert.Null(EraCatalog.GateBlocker(SkillEra.Flesh, 1));
        Assert.Null(EraCatalog.GateBlocker(SkillEra.Grandmaster, 91));
    }

    [Fact]
    public void A2_EnergyUnlocked_OnlyFromInner()
    {
        Assert.False(EraCatalog.EnergyUnlocked(SkillEra.Flesh));
        Assert.True(EraCatalog.EnergyUnlocked(SkillEra.Inner));
        Assert.True(EraCatalog.EnergyUnlocked(SkillEra.Immortal));
    }
}