using System.IO;
using Horizon.Game.Message.Network;
using MemoryPack;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

public class InventoryCurrencyDisplayTests
{
    [Theory]
    [InlineData(0L)]
    [InlineData(12450L)]
    public void InventorySnapshot_PreservesAuthoritativeGold(long gold)
    {
        var snapshot = new RoleInventorySyncMessage
        {
            CharacterId = 42,
            Success = true,
            Capacity = 108,
            Gold = gold,
        };

        var decoded = MemoryPackSerializer.Deserialize<RoleInventorySyncMessage>(
            MemoryPackSerializer.Serialize(snapshot));

        Assert.True(decoded.Success);
        Assert.Equal(gold, decoded.Gold);
    }

    [Fact]
    public void CharacterPanel_DisplaysAndRefreshesAuthoritativeGold()
    {
        var root = FindRepoRoot();
        var page = File.ReadAllText(Path.Combine(root,
            "HundunWorld", "Source", "Game", "UI", "Ink", "Pages", "Character", "CharacterPanelPage.cs"));
        var handler = File.ReadAllText(Path.Combine(root,
            "HundunWorld", "Source", "Game", "Network", "MessageHandlers", "RoleInventorySyncHandler.cs"));

        Assert.Contains("private Label[] _currencyValueLabels;", page);
        Assert.Contains("RefreshCurrencyView();", page);
        Assert.Contains("_currencyValueLabels[i] = MakeLabel", page);
        Assert.Contains("service.HasServerData", page);
        Assert.Contains("service.Gold.ToString(\"N0\")", page);
        Assert.Contains("PlayerInventoryService.Instance.ApplyWallet(response.Gold);", handler);
    }

    [Fact]
    public void ShopPage_RefreshesWalletWithoutVendorContext()
    {
        var root = FindRepoRoot();
        var page = File.ReadAllText(Path.Combine(root,
            "HundunWorld", "Source", "Game", "UI", "Ink", "Pages", "MenuShopPage.cs"));
        var service = File.ReadAllText(Path.Combine(root,
            "HundunWorld", "Source", "Game", "Network", "ShopClientService.cs"));

        Assert.Contains("RefreshBalances();", page);
        Assert.Contains("RefreshDetailTotals();", page);
        Assert.Contains("service.HasGoldSnapshot ? FormatNumber(service.Gold) : \"—\"", page);
        var updateStart = page.IndexOf("public override void Update", StringComparison.Ordinal);
        var updateEnd = page.IndexOf("private void ApplyServerShelf", updateStart, StringComparison.Ordinal);
        Assert.True(updateStart >= 0 && updateEnd > updateStart);
        Assert.DoesNotContain("if (_vendorEntityId == 0) return;", page.Substring(updateStart, updateEnd - updateStart));
        Assert.Contains("public bool HasGoldSnapshot", service);
        Assert.Contains("if (_hasGoldSnapshot && _gold == gold) return;", service);
        Assert.Contains("_hasGoldSnapshot = true;", service);
    }

    [Fact]
    public void ShopSnapshot_ZeroIsDistinctFromMissingData()
    {
        var root = FindRepoRoot();
        var page = File.ReadAllText(Path.Combine(root,
            "HundunWorld", "Source", "Game", "UI", "Ink", "Pages", "MenuShopPage.cs"));

        Assert.Contains("bool hasBalance = product.Currency != \"银两\" && service.HasGoldSnapshot;", page);
        Assert.Contains("_balanceValueLabel.Text = hasBalance ? FormatNumber(balance) : \"—\";", page);
        Assert.Contains("（暂无余额数据）", page);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Horizon.sln")))
            dir = dir.Parent;
        Assert.True(dir != null, "找不到仓库根（Horizon.sln）");
        return dir!.FullName;
    }
}
