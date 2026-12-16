using System;
using System.IO;
using Horizon.Game.Core.Combat;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 生命上限基值的两端一致性。
/// <para>
/// 起因是查"施法者已死亡"为什么挡下所有技能：角色表 <c>max_health</c> 一直是 0
/// （建号时写的是 100，而客户端按 1000 起算，且没有任何路径把聚合结果写回那一列），
/// 于是服务端的死亡/复活/克制全都在读一个不存在的血池，而玩家看到的血条是满的。
/// 这类"同一个数字两处各写一份"的偏差不会因为某一边改对而消失——
/// 只有把基值收进 <see cref="AttributeDerivation"/> 并让两端可被对账，才算收口。
/// </para>
/// </summary>
public class CharacterHealthPoolTests
{
    private static readonly string[] ClientAttributeFiles =
    {
        Path.Combine("HundunWorld", "Source", "Game", "Character", "Attributes", "CharacterAttributesComponent.cs"),
    };

    [Fact]
    public void HealthBase_IsNamed_AndClientUsesAuthoritativePool()
    {
        Assert.True(AttributeDerivation.HealthBaseValue > 0f, "服务端必须有一个命名的生命基值");

        var root = FindRepoRoot();
        var clientFile = Path.Combine(root, ClientAttributeFiles[0]);
        if (!File.Exists(clientFile)) return;

        // 客户端 _maxHealthBase=1000 只是权威画像到达前的占位；服务端血池由 120 基础 + 等级/资质/加点/装备构成。
        // 两者不再要求初值相同，但客户端必须采纳服务端下发的 MaxHealth。
        var text = File.ReadAllText(clientFile);
        Assert.Contains("_authMaxHealth", text);
        Assert.Contains("if (maxHealth > 0f) _authMaxHealth = maxHealth", text);
    }

    [Fact]
    public void ServerSide_HealthPoolIsNotHardcodedAnywhereElse()
    {
        // 100f 这类字面量散在 grains 里，就是这次"血池三个数"的成因。新增硬编码要在这里被拦下。
        var root = FindRepoRoot();
        var offenders = new System.Collections.Generic.List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "Horizon.Orleans.Grains"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Replace('\\', '/').Contains("/obj/")) continue;
            foreach (var raw in File.ReadAllLines(file))
            {
                var line = raw.Trim();
                if (line.StartsWith("//", StringComparison.Ordinal)) continue;
                if (line.Contains("MaxHealth = 100f", StringComparison.Ordinal)
                    || line.Contains("Health = 100f", StringComparison.Ordinal))
                {
                    offenders.Add(Path.GetRelativePath(root, file));
                }
            }
        }

        Assert.True(offenders.Count == 0,
            $"这些文件里还在把生命上限硬编码成 100：{string.Join(", ", offenders)}。改用 AttributeDerivation.HealthBaseValue。");
    }

    [Fact]
    public void DerivedHealthPool_FollowsBasePlusAllocation_AndHonoursAnAuthoritativeRow()
    {
        // 2026-11-19 起派生吃的是「设计基线 + 加点」的总值：白板角色也要把
        // 力量 68 / 根骨 74 / 木 3 折成气血，否则面板写着 68 力量、血却只有 1000
        // （"初始化属性没有折算"就是这个）。
        var baseline = AttributeDerivation.TotalAllocation(null);
        var baselineBonus = baseline.Strength * AttributeDerivation.StrengthHealthPerPoint
                            + baseline.Health * AttributeDerivation.ConstitutionHealthPerPoint
                            + baseline.Wood * AttributeDerivation.WoodHealthPerPoint;
        Assert.True(baselineBonus > 0f, "设计基线必须折进气血，否则这条断言没有意义");

        var empty = new Horizon.Game.Message.Network.AttributeAllocationData();
        Assert.Equal(AttributeDerivation.HealthBaseValue + baselineBonus,
            AttributeDerivation.DeriveMaxHealth(empty), 3);

        var alloc = new Horizon.Game.Message.Network.AttributeAllocationData
        {
            Strength = 2, Health = 3, Wood = 1,
        };
        var expected = AttributeDerivation.HealthBaseValue + baselineBonus
                       + 2 * AttributeDerivation.StrengthHealthPerPoint
                       + 3 * AttributeDerivation.ConstitutionHealthPerPoint
                       + 1 * AttributeDerivation.WoodHealthPerPoint;
        Assert.Equal(expected, AttributeDerivation.DeriveMaxHealth(alloc), 3);

        // 表里已有正数上限 = 该列已由 RefreshServerHealthPoolAsync 写成含等级/加点/装备的完整值，
        // 直接采用，不能再叠加任何派生（否则每次刷新都会把血池重复抬高）。
        Assert.Equal(5000f,
                     AttributeDerivation.DeriveMaxHealth(alloc, rowMaxHealth: 5000f, equipmentMaxHealth: 250f), 3);

        // 表里的 0 是"没写过"，不是"上限为 0"
        Assert.Equal(AttributeDerivation.HealthBaseValue + baselineBonus,
            AttributeDerivation.DeriveMaxHealth(null, rowMaxHealth: 0f), 3);
    }

    [Fact]
    public void TheDerivation_IsActuallyConsumedByTheGrains()
    {
        // 纯函数存在不等于有人调它：本仓已经因为"数据里有、代码不判"断过两次链
        // （§6.2 的计数器、天阶书的 worldBoss 通道）。算法收口之后必须确认调用点也在。
        var root = FindRepoRoot();
        var grainFiles = new[]
        {
            Path.Combine(root, "Horizon.Orleans.Grains", "CharacterGrain.cs"),
            Path.Combine(root, "Horizon.Orleans.Grains", "CombatGrain.cs"),
        };

        var consumed = 0;
        foreach (var file in grainFiles)
        {
            if (!File.Exists(file)) continue;
            var text = File.ReadAllText(file);
            if (text.Contains("DeriveMaxHealth", StringComparison.Ordinal)
                || text.Contains("AttributeDerivation.HealthBaseValue", StringComparison.Ordinal)) consumed++;
        }

        Assert.True(consumed == grainFiles.Length,
            $"生命池算法只有一个定义点，但 {grainFiles.Length - consumed} 个 Grain 没在用它：" +
            "各自写一份缺省值，就是三个血池数那次缺陷复发的前兆");
    }

    [Fact]
    public void 血池重算必须把装备生命算进去()
    {
        // 真实缺陷：装备写着 +5000 生命，血条仍 100/100。
        // 纯函数支持 equipmentMaxHealth 早就有了，坏在调用点只传了加点。
        var root = FindRepoRoot();
        var grain = File.ReadAllText(Path.Combine(root, "Horizon.Orleans.Grains", "CharacterGrain.cs"));
        Assert.Contains("GatherEquipmentAsync", grain);
        Assert.Contains("DeriveMaxHealth(allocation,info.Level,0f,equipment.MaxHealth)", grain.Replace(" ", ""));

        // 穿戴/卸下必须在返回成功前等待角色侧重算，否则客户端马上拉画像会读到旧缓存。
        var handler = File.ReadAllText(Path.Combine(root, "Horizon.Game.Core", "IMessageHandler.cs"));
        Assert.Contains("if (ok) await RefreshCombatProfileAsync(characterId)", handler);
    }

    [Fact]
    public void 客户端装备桥不能重复加生命与内力上限()
    {
        // 服务端血池现在已含装备生命并下行；客户端再按硬编码装备表加一次就是双倍。
        var root = FindRepoRoot();
        var bridge = File.ReadAllText(Path.Combine(root, "HundunWorld", "Source", "Game", "Character", "EquipmentAttributeBridge.cs"));
        Assert.DoesNotContain("bonus.MaxHealth +=", bridge);
        Assert.DoesNotContain("bonus.MaxEnergy +=", bridge);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Horizon.sln"))) dir = dir.Parent;
        Assert.True(dir != null, "找不到仓库根（Horizon.sln）");
        return dir!.FullName;
    }
}
