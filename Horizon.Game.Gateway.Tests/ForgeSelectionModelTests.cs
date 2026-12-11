using System.Collections.Generic;
using Horizon.Game.Sim.Items;
using HundunWorld.Game.Equipment.Crafting;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// F1.1 铸器材料选择模型的纯函数门禁。
/// <para>模型不依赖 Flax；测试链入同一份源码，保证 UI 侧规则与服务端一致。</para>
/// </summary>
public class ForgeSelectionModelTests
{
    private static Dictionary<int, int> Held(params (int templateId, int count)[] entries)
    {
        var held = new Dictionary<int, int>();
        foreach (var entry in entries) held[entry.templateId] = entry.count;
        return held;
    }

    private static ForgeSelectionModel NewModel(int recipeId = 9001, int branch = 0)
    {
        var model = new ForgeSelectionModel();
        Assert.True(model.SelectRecipe(recipeId).Ok);
        Assert.True(model.SetBranch(branch).Ok);
        return model;
    }

    [Fact]
    public void 选主手并加入六件同族材料必须预览到对应套装()
    {
        var model = NewModel();
        var held = Held((710001, 6));

        for (var i = 0; i < 6; i++)
            Assert.True(model.Add(710001, held).Ok);

        Assert.Equal(6, model.SelectedCount);
        var preview = model.Preview(held);
        Assert.True(preview.Ok);
        Assert.Equal(920001, preview.SetId);
        Assert.Equal(10101, preview.TemplateId);
        Assert.Equal("庚金螳螂·裂风", preview.SetName);
    }

    [Fact]
    public void 持有不足时必须拒绝加入()
    {
        var model = NewModel();
        var held = Held((710001, 2));

        Assert.True(model.Add(710001, held).Ok);
        Assert.True(model.Add(710001, held).Ok);
        Assert.False(model.Add(710001, held).Ok);
        Assert.Equal(2, model.SelectedCount);
    }

    [Fact]
    public void 超出配方数量后必须拒绝继续加入()
    {
        var model = NewModel(recipeId: 9004); // 腕：3 件
        var held = Held((710001, 10));

        Assert.True(model.Add(710001, held).Ok);
        Assert.True(model.Add(710001, held).Ok);
        Assert.True(model.Add(710001, held).Ok);
        Assert.False(model.Add(710001, held).Ok);
        Assert.Equal(3, model.SelectedCount);
    }

    [Fact]
    public void 一键同族必须用数量最多的族填满()
    {
        var model = NewModel();
        var held = Held((710001, 6), (710003, 2));

        var result = model.AutoFillSameFamily(held);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(6, model.SelectedCount);
        Assert.Equal(6, model.Selected[710001]);
        Assert.True(model.Preview(held).Ok);
    }

    [Fact]
    public void 一键最高档必须选能填满且档位最高的族()
    {
        var model = NewModel();
        // 710003 族：710003=1 档，710004=2 档；用 2 档材料验证"最高档优先"。
        var held = Held((710001, 6), (710004, 6));

        var result = model.AutoFillHighestTier(held);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(6, model.SelectedCount);
        Assert.Equal(6, model.Selected[710004]);
        Assert.Equal(920002, model.Preview(held).SetId);
    }

    [Fact]
    public void 稀有材料一次最多一件()
    {
        var model = NewModel();
        var held = Held((710023, 1), (710024, 1), (710001, 6));

        Assert.True(model.Add(710023, held).Ok);
        Assert.False(model.Add(710024, held).Ok);
        Assert.Equal(1, model.SelectedCount);
    }

    [Fact]
    public void 旧材料属于材料但没有族链与套装()
    {
        // 文档 §4：700 段与 710/720 同属「材料」，不再因"不是铸器专用"被拒。
        var model = NewModel();
        var held = Held((700001, 6), (710001, 6));

        for (var i = 0; i < 6; i++)
        {
            var added = model.Add(700001, held);
            Assert.True(added.Ok, added.Message);
        }
        Assert.Equal(6, model.SelectedCount);

        Assert.True(ForgeCatalog.TryGetMaterial(700001, out var material));
        Assert.Equal(700001, material.FamilyId);   // 单档族：族 id 就是模板 id
        Assert.Equal(1, material.GlobalGrade);     // 044 的白档
        Assert.Equal(0, material.Element);
        Assert.False(material.Rare);               // 不是 710 稀材族，不能当提纯目标
        Assert.False(ForgeCatalog.TryGetNextBand(700001, out _));
        Assert.False(ForgeCatalog.HasSetForFamily(700001));

        var preview = model.Preview(held);
        Assert.False(preview.Ok);
        Assert.Equal((int)ForgeReject.SetNotFound, preview.Reject);
    }

    [Fact]
    public void 旧材料目录必须覆盖41条且品阶与种子一致()
    {
        Assert.Equal(41, ForgeCatalog.LegacyMaterialCount);
        Assert.True(ForgeCatalog.TryGetMaterial(700024, out var chaosFire));
        Assert.Equal(8, chaosFire.GlobalGrade);    // 混沌圣火：044 的橙档
        Assert.True(ForgeCatalog.TryGetMaterial(700041, out var key));
        Assert.Equal(4, key.GlobalGrade);          // 神秘钥匙：黄档
    }

    [Fact]
    public void 四个属性分支必须产出不同模板()
    {
        var held = Held((710001, 6));
        var templates = new HashSet<int>();

        for (var branch = 0; branch < 4; branch++)
        {
            var model = NewModel(branch: branch);
            for (var i = 0; i < 6; i++) model.Add(710001, held);
            var preview = model.Preview(held);
            Assert.True(preview.Ok);
            templates.Add(preview.TemplateId);
        }

        Assert.Equal(4, templates.Count);
    }

    [Fact]
    public void 提交列表必须逐件展开且数量准确()
    {
        var model = NewModel();
        var held = Held((710001, 4), (710003, 2));

        for (var i = 0; i < 4; i++) model.Add(710001, held);
        for (var i = 0; i < 2; i++) model.Add(710003, held);

        var list = model.BuildMaterialTemplateIds();
        Assert.Equal(6, list.Count);
        Assert.Equal(4, list.FindAll(id => id == 710001).Count);
        Assert.Equal(2, list.FindAll(id => id == 710003).Count);
    }

    [Fact]
    public void 两族各半必须预览失败()
    {
        var model = NewModel();
        var held = Held((710001, 3), (710003, 3));

        for (var i = 0; i < 3; i++) model.Add(710001, held);
        for (var i = 0; i < 3; i++) model.Add(710003, held);

        var preview = model.Preview(held);
        Assert.False(preview.Ok);
        Assert.Contains("半数", preview.Message);
    }

    [Fact]
    public void 预览门槛必须给出四项属性且没有职业字段()
    {
        var model = NewModel();
        var held = Held((710001, 6));
        for (var i = 0; i < 6; i++) model.Add(710001, held);

        var preview = model.Preview(held);

        Assert.True(preview.Ok);
        Assert.True(preview.RequireStrength > 0);
        Assert.True(preview.RequireAgility > 0);
        Assert.Equal(0, preview.RequireConstitution);
        Assert.Equal(0, preview.RequireIntelligence);
    }

    [Fact]
    public void 材料展示名必须带族名和档位()
    {
        Assert.Equal("铁背豪猪·1档", ForgeSelectionModel.MaterialName(710003));
        Assert.Equal("铁背豪猪·2档", ForgeSelectionModel.MaterialName(710004));
    }

    [Fact]
    public void 材料族分散时必须告诉玩家还差几件同族()
    {
        var model = NewModel(recipeId: 9004); // 腕：3 件
        var held = Held((710001, 1), (710003, 1), (710005, 1));

        Assert.True(model.Add(710001, held).Ok);
        Assert.True(model.Add(710003, held).Ok);
        Assert.True(model.Add(710005, held).Ok);

        var preview = model.Preview(held);
        Assert.False(preview.Ok);
        Assert.Contains("1/3", preview.Message);
        Assert.Contains("至少 2 件同族", preview.Message);
    }

    [Fact]
    public void 一键最高档不得把三档稀材当成三件可用材料()
    {
        var model = NewModel(recipeId: 9004); // 腕：3 件
        var held = Held((710001, 3), (710023, 1), (710024, 1), (710025, 1));

        var result = model.AutoFillHighestTier(held);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(3, model.SelectedCount);
        Assert.Equal(3, model.Selected[710001]);
        Assert.False(model.Selected.ContainsKey(710024));
        Assert.False(model.Selected.ContainsKey(710025));
        Assert.True(model.Preview(held).Ok);
    }
}
