using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using HundunEditors.NpcEditor;
using HundunEditors.Ui;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Contract.Tests.EditorSkills;

/// <summary>
/// NPC「技能」页的离屏闸门。三份插件源码（SkillMountSchema / NpcDraftModel / NpcSkillMountText）
/// 由 csproj 同源链进来**真编译真调用**——只按源码抠常量的话，字段错位与浮点截断照样全绿。
/// <para>
/// 分四层：① 编解码 ↔ 模型的列序与精度；② schema 的列数/标签/默认值（含怪物侧逐字不变）；
/// ③ 整组替换下的隐藏行合并；④ UMG 窗口那一层的接线（离线只能读源码，所以每条都带计数下限）。
/// </para>
/// </summary>
public class NpcSkillMountContractTests
{
    private const string PluginDir = "HundunWorld/Plugins/HundunEditors/Script/ManagedHundunEditors";

    private readonly ITestOutputHelper _log;

    public NpcSkillMountContractTests(ITestOutputHelper log) => _log = log;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, ".git"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string ReadPlugin(string relative)
    {
        var path = Path.Combine(RepoRoot(), PluginDir, relative);
        Assert.True(File.Exists(path), "源文件不存在：" + path);
        return File.ReadAllText(path);
    }

    /// <summary>模型属性按声明顺序（MetadataToken 即声明序；反射的 GetProperties 顺序无规范保证）。</summary>
    private static PropertyInfo[] MountProperties()
        => typeof(NpcSkillMountModel).GetProperties()
            .OrderBy(p => p.MetadataToken).ToArray();

    private static string Token(object? value) => value switch
    {
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        byte b => b.ToString(CultureInfo.InvariantCulture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException("挂载模型出现了未知列类型：" + value?.GetType()),
    };

    // ============================================================
    // ① 编解码 ↔ 模型
    // ============================================================

    /// <summary>
    /// 列序同构：给每个属性灌一个互不相同的哨兵值，Format 出来的第 i 个 token 必须等于
    /// 声明序第 i+1 个属性（跳过 NpcId）的值。任意两列写反，本断言立刻红。
    /// </summary>
    [Fact]
    public void Format的列序与模型属性声明序逐格同构()
    {
        var props = MountProperties();
        Assert.Equal("NpcId", props[0].Name);
        Assert.Equal(20, props.Length);

        var row = new NpcSkillMountModel { NpcId = 4242 };
        var expected = new List<string>();
        for (var i = 1; i < props.Length; i++)
        {
            var p = props[i];
            object value = p.PropertyType == typeof(float) ? 1.5f + i * 0.125f
                : p.PropertyType == typeof(byte) ? (byte)(10 + i)
                : 1000 + i;
            p.SetValue(row, value);
            expected.Add(Token(value));
        }

        var tokens = NpcSkillMountText.Format(new[] { row }).Split(',');
        _log.WriteLine($"列数={tokens.Length} 期望={expected.Count}");
        Assert.Equal(expected.Count, tokens.Length);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.True(expected[i] == tokens[i],
                $"第 {i} 列（{props[i + 1].Name}）期望 {expected[i]}，实际 {tokens[i]}");
        }
    }

    /// <summary>
    /// 往返逐字段相等，且浮点不许被截断。用 8.123456f 这种"两位小数会丢掉尾巴"的值：
    /// 若 Format 用 "0.##"，射程 8.123456 会被静默改成 8.12（Load→Save 就改了库里的数）。
    /// </summary>
    [Fact]
    public void Format再Parse逐字段相等且浮点不被截断()
    {
        var original = new NpcSkillMountModel
        {
            NpcId = 77,
            SkillId = 1031,
            SlotSeq = 5,
            SlotType = 2,
            ChanceBps = 4321,
            CastMs = 1234,
            CooldownMs = 9876,
            MinRange = 1.25f,
            MaxRange = 8.123456f,
            TargetSelect = 3,
            TargetCount = 7,
            AoeRadius = 2.375f,
            SchoolMask = 19,
            Interruptible = 0,
            AllowMovement = 1,
            DamageScaleBps = 15000,
            StatusId = 88,
            StatusDurationSeconds = 3.625f,
            StartEmote = 12,
            EmergencyHpPercent = 45,
        };

        var text = NpcSkillMountText.Format(new[] { original });
        Assert.Contains("8.123456", text);

        var back = NpcSkillMountText.Parse(text, 77);
        Assert.Single(back);
        foreach (var p in MountProperties())
        {
            Assert.True(Equals(p.GetValue(original), p.GetValue(back[0])),
                $"{p.Name} 往返后不等：{p.GetValue(original)} → {p.GetValue(back[0])}");
        }
    }

    /// <summary>空输入两侧都不许炸，也不许凭空造出一行。</summary>
    [Fact]
    public void 空输入两侧都返回空()
    {
        Assert.Equal("", NpcSkillMountText.Format(null));
        Assert.Equal("", NpcSkillMountText.Format(Array.Empty<NpcSkillMountModel>()));
        Assert.Empty(NpcSkillMountText.Parse(null, 1));
        Assert.Empty(NpcSkillMountText.Parse("", 1));
        Assert.Empty(NpcSkillMountText.Parse("   ", 1));
        Assert.Empty(NpcSkillMountText.Parse(";;;", 1));
    }

    /// <summary>
    /// 缺列/坏值退回**模型默认**而不是 0。ChanceBps 默认 10000、CooldownMs 默认 5000：
    /// 退成 0 会让这一行变成"永不触发"，是静默改语义。
    /// </summary>
    [Fact]
    public void 缺列与坏值退回模型默认而不是零()
    {
        var def = new NpcSkillMountModel();
        var rows = NpcSkillMountText.Parse("7,abc", 55);
        Assert.Single(rows);
        var r = rows[0];
        Assert.Equal(55, r.NpcId);
        Assert.Equal(7, r.SkillId);
        Assert.Equal(def.SlotSeq, r.SlotSeq);
        Assert.Equal(def.ChanceBps, r.ChanceBps);
        Assert.Equal(def.CooldownMs, r.CooldownMs);
        Assert.Equal(def.MaxRange, r.MaxRange);
        Assert.Equal(def.TargetCount, r.TargetCount);
        Assert.Equal(def.Interruptible, r.Interruptible);
        Assert.Equal(def.DamageScaleBps, r.DamageScaleBps);
        Assert.Equal(def.EmergencyHpPercent, r.EmergencyHpPercent);
        Assert.True(r.ChanceBps > 0 && r.CooldownMs > 0, "默认值本身退化成 0 了，本用例就成了空转");
    }

    /// <summary>
    /// 中间的空字段必须**占位**。用 RemoveEmptyEntries 会让 "7,,2" 的 2 落到槽位序上，
    /// 整行从此错位——这种错不报异常，只是把值写进隔壁列。
    /// </summary>
    [Fact]
    public void 中间空字段占位不使整行列错位()
    {
        var rows = NpcSkillMountText.Parse("7,,2", 1);
        Assert.Single(rows);
        Assert.Equal(7, rows[0].SkillId);
        Assert.Equal(new NpcSkillMountModel().SlotSeq, rows[0].SlotSeq);
        Assert.Equal(2, rows[0].SlotType);
    }

    /// <summary>
    /// byte 列超出 0..255 一律退默认。unchecked 强转会把 256 绕成 0、300 绕成 44，
    /// 把"填错了"变成"填了个合法但完全不同的值"。
    /// </summary>
    [Theory]
    [InlineData("256")]
    [InlineData("300")]
    [InlineData("-1")]
    [InlineData("99999")]
    public void byte列越界退默认而不是绕回(string bad)
    {
        var rows = NpcSkillMountText.Parse($"7,0,{bad}", 1);
        Assert.Single(rows);
        Assert.Equal(new NpcSkillMountModel().SlotType, rows[0].SlotType);
    }

    [Fact]
    public void byte列边界255被接受()
    {
        var rows = NpcSkillMountText.Parse("7,0,255", 1);
        Assert.Equal(255, rows[0].SlotType);
    }

    /// <summary>
    /// Parse **不许**过滤 SkillId&lt;=0 的行：空行算不算"作者要删"由 MergeSkillMounts 按下标判，
    /// 提前丢行会让可见区语义整体前移。
    /// </summary>
    [Fact]
    public void Parse不过滤零技能行()
    {
        var rows = NpcSkillMountText.Parse("0;1031;0", 9);
        Assert.Equal(3, rows.Count);
        Assert.Equal(0, rows[0].SkillId);
        Assert.Equal(1031, rows[1].SkillId);
        Assert.All(rows, r => Assert.Equal(9, r.NpcId));
    }

    [Fact]
    public void 多行往返保持行数与顺序()
    {
        var rows = new List<NpcSkillMountModel>
        {
            new() { NpcId = 3, SkillId = 11, SlotSeq = 0, MaxRange = 3.5f },
            new() { NpcId = 3, SkillId = 22, SlotSeq = 1, SlotType = 2, MaxRange = 12.75f },
            new() { NpcId = 3, SkillId = 33, SlotSeq = 2, SlotType = 3, EmergencyHpPercent = 25 },
        };
        var back = NpcSkillMountText.Parse(NpcSkillMountText.Format(rows), 3);
        Assert.Equal(3, back.Count);
        Assert.Equal(new[] { 11, 22, 33 }, back.Select(r => r.SkillId).ToArray());
        Assert.Equal(new byte[] { 0, 2, 3 }, back.Select(r => r.SlotType).ToArray());
        Assert.Equal(12.75f, back[1].MaxRange);
        Assert.Equal(25, back[2].EmergencyHpPercent);
    }

    // ============================================================
    // ② schema
    // ============================================================

    /// <summary>
    /// 怪物侧 20 列的标签与默认值**逐字钉住**参数化之前的那一份。
    /// 这一条是"怪物侧行为不变"的离屏那一半（渲染那一半只能实机看）。
    /// </summary>
    [Fact]
    public void 怪物schema的20列标签与默认值逐字不变()
    {
        var s = SkillMountSchema.Monster;
        var labels = new[]
        {
            "技能id", "槽位序", "槽位类型", "概率bp", "施法ms", "冷却ms",
            "最小距离", "最大距离", "选敌", "目标数", "AOE半径",
            "系别掩码", "可打断", "允许移动", "伤害倍率bp", "状态id",
            "状态秒", "状态强度bp", "起手表情", "残血阈值%",
        };
        var defaults = new[]
        {
            "0", "0", "0", "10000", "0", "5000", "0", "8", "0", "1",
            "0", "0", "1", "0", "10000", "0", "0", "0", "0", "30",
        };
        Assert.Equal(20, s.FieldCount);
        Assert.Equal(20, s.DefaultFields.Length);
        Assert.Equal(16, s.MaxRows);
        Assert.Equal(labels, s.FieldLabels);
        Assert.Equal(defaults, s.DefaultFields);
    }

    /// <summary>
    /// NPC 侧 19 列 = 怪物侧去掉「状态强度bp」（下标 17）。前 17 列必须逐字同构——
    /// 「选中技能自动带默认值」写的是下标 0/4/5/7/9/14，两侧共用那段逻辑就靠这个前提。
    /// </summary>
    [Fact]
    public void NPCschema是怪物schema去掉状态强度bp()
    {
        var m = SkillMountSchema.Monster;
        var n = SkillMountSchema.Npc;
        Assert.Equal(19, n.FieldCount);
        Assert.Equal(19, n.DefaultFields.Length);
        Assert.Equal(16, n.MaxRows);
        Assert.Equal("状态强度bp", m.FieldLabels[17]);

        Assert.Equal(m.FieldLabels.Take(17).ToArray(), n.FieldLabels.Take(17).ToArray());
        Assert.Equal(m.DefaultFields.Take(17).ToArray(), n.DefaultFields.Take(17).ToArray());
        Assert.Equal(m.FieldLabels.Skip(18).ToArray(), n.FieldLabels.Skip(17).ToArray());
        Assert.Equal(m.DefaultFields.Skip(18).ToArray(), n.DefaultFields.Skip(17).ToArray());

        // 自动带默认值用到的那 6 个下标，两侧必须是同一列名。
        foreach (var index in new[] { 0, 4, 5, 7, 9, 14 })
        {
            Assert.Equal(m.FieldLabels[index], n.FieldLabels[index]);
        }
    }

    /// <summary>
    /// schema 的默认值必须与模型初始化器一致。两处各写一份数字表就会漂移：
    /// 面板新增行给一套默认、Parse 缺列给另一套，同一只 NPC 保存两次结果不同。
    /// </summary>
    [Fact]
    public void NPCschema默认值与模型初始化器逐格相同()
    {
        var props = MountProperties();
        var def = new NpcSkillMountModel();
        var fromModel = props.Skip(1).Select(p => Token(p.GetValue(def))).ToArray();
        Assert.Equal(fromModel.Length, SkillMountSchema.Npc.DefaultFields.Length);
        for (var i = 0; i < fromModel.Length; i++)
        {
            Assert.True(fromModel[i] == SkillMountSchema.Npc.DefaultFields[i],
                $"{props[i + 1].Name} 默认值漂移：模型 {fromModel[i]} vs schema {SkillMountSchema.Npc.DefaultFields[i]}");
        }
    }

    /// <summary>分组必须恰好覆盖尾部列，不重不漏——漏一列就是"这个字段面板上根本不存在"。</summary>
    [Theory]
    [InlineData("Monster")]
    [InlineData("Npc")]
    public void schema分组恰好覆盖尾部列不重不漏(string which)
    {
        var s = which == "Monster" ? SkillMountSchema.Monster : SkillMountSchema.Npc;
        var covered = s.FieldGroups.SelectMany(g => g).ToArray();
        var expected = Enumerable.Range(SkillMountSchema.HeadFieldCount, s.FieldCount - SkillMountSchema.HeadFieldCount);
        Assert.Equal(expected.ToArray(), covered.OrderBy(x => x).ToArray());
        Assert.Equal(covered.Length, covered.Distinct().Count());
        Assert.True(s.FieldCount > SkillMountSchema.HeadFieldCount, "尾部分组为空，本用例成了空转");
    }

    // ============================================================
    // ③ 整组替换下的隐藏行合并
    // ============================================================

    private static List<NpcSkillMountModel> Existing(int count)
        => Enumerable.Range(0, count)
            .Select(i => new NpcSkillMountModel { NpcId = 5, SkillId = 900 + i, SlotSeq = i })
            .ToList();

    /// <summary>
    /// 面板固定 16 行，所以 visibleRowCount 必须传**常量 16**，不能传 next.Count。
    /// 传 next.Count 时，作者删掉几行会让原本隐藏的尾行被误当成可见区而整批丢掉。
    /// </summary>
    [Fact]
    public void 隐藏尾行按面板常量接回而不是按可见行数()
    {
        var existing = Existing(20);
        var visible = new List<NpcSkillMountModel>
        {
            new() { NpcId = 5, SkillId = 1031, SlotSeq = 0 },
            new() { NpcId = 5, SkillId = 1032, SlotSeq = 1 },
        };

        var merged = NpcSkillMountEditing.MergeSkillMounts(existing, visible, SkillMountSchema.Npc.MaxRows);
        _log.WriteLine($"existing=20 visible=2 merged={merged.Count}");
        Assert.Equal(6, merged.Count);
        Assert.Equal(new[] { 1031, 1032, 916, 917, 918, 919 }, merged.Select(r => r.SkillId).ToArray());
        Assert.Equal(new[] { 0, 1, 16, 17, 18, 19 }, merged.Select(r => r.SlotSeq).ToArray());

        // 反面对照：传 next.Count 会把尾行起点挪到 2，从而把可见区里被删掉的 14 行也"接回来"。
        var wrong = NpcSkillMountEditing.MergeSkillMounts(Existing(20), visible, visible.Count);
        Assert.Equal(20, wrong.Count);
        Assert.NotEqual(merged.Count, wrong.Count);
    }

    /// <summary>可见区里把技能 id 清成 0 = 作者要删；隐藏尾行不受影响。</summary>
    [Fact]
    public void 可见区清空即删除且不影响隐藏尾行()
    {
        var existing = Existing(20);
        var visible = Enumerable.Range(0, SkillMountSchema.Npc.MaxRows)
            .Select(i => new NpcSkillMountModel { NpcId = 5, SkillId = i == 0 ? 0 : 1000 + i, SlotSeq = i })
            .ToList();

        var merged = NpcSkillMountEditing.MergeSkillMounts(existing, visible, SkillMountSchema.Npc.MaxRows);
        Assert.Equal(19, merged.Count);
        Assert.DoesNotContain(900, merged.Select(r => r.SkillId));
        Assert.Equal(new[] { 916, 917, 918, 919 }, merged.Skip(15).Select(r => r.SkillId).ToArray());
    }

    /// <summary>清空整个可见区时，隐藏尾行仍在（不能把"面板空了"当成"这只 NPC 没技能"）。</summary>
    [Fact]
    public void 可见区全空时隐藏尾行仍在()
    {
        var merged = NpcSkillMountEditing.MergeSkillMounts(
            Existing(20), new List<NpcSkillMountModel>(), SkillMountSchema.Npc.MaxRows);
        Assert.Equal(4, merged.Count);
        Assert.Equal(new[] { 916, 917, 918, 919 }, merged.Select(r => r.SkillId).ToArray());
    }

    /// <summary>同一技能挂两个时机（战斗 + 残血）是两条合法挂载，不许去重。</summary>
    [Fact]
    public void 同一技能挂两个槽位不去重()
    {
        var visible = new List<NpcSkillMountModel>
        {
            new() { NpcId = 5, SkillId = 1031, SlotSeq = 0, SlotType = 0 },
            new() { NpcId = 5, SkillId = 1031, SlotSeq = 1, SlotType = 2 },
        };
        var merged = NpcSkillMountEditing.MergeSkillMounts(new List<NpcSkillMountModel>(), visible, SkillMountSchema.Npc.MaxRows);
        Assert.Equal(2, merged.Count);
        Assert.Equal(new byte[] { 0, 2 }, merged.Select(r => r.SlotType).ToArray());
    }

    /// <summary>挂载数没超上限时，合并就是可见区本身（尾行分支不该凭空补东西）。</summary>
    [Fact]
    public void 未超上限时合并结果等于可见区()
    {
        var existing = Existing(3);
        var visible = new List<NpcSkillMountModel> { new() { NpcId = 5, SkillId = 1031, SlotSeq = 0 } };
        var merged = NpcSkillMountEditing.MergeSkillMounts(existing, visible, SkillMountSchema.Npc.MaxRows);
        Assert.Single(merged);
        Assert.Equal(1031, merged[0].SkillId);
    }

    // ============================================================
    // ④ UMG 窗口接线（离线只能读源码，所以每条都带计数下限）
    // ============================================================

    [Fact]
    public void 窗口新增第10个技能页且三个数组按页签数定长()
    {
        var window = ReadPlugin("NpcEditor/NpcEditorWindow.cs");

        var titles = Regex.Match(window, @"string\[\]\s+TabTitles\s*=\s*\{(?<body>[^}]*)\}");
        Assert.True(titles.Success, "没抓到 TabTitles 字面量，锚点失效");
        var names = Regex.Matches(titles.Groups["body"].Value, "\"(?<n>[^\"]+)\"")
            .Select(m => m.Groups["n"].Value).ToArray();
        _log.WriteLine("页签：" + string.Join(" | ", names));
        Assert.Equal(10, names.Length);
        Assert.Equal("技能", names[9]);

        // 三个数组必须跟着页签数走；写死 9 会让第 10 页的宿主为 null。
        foreach (var field in new[] { "_tabHosts", "_tabScrollers", "_tabButtons" })
        {
            Assert.True(Regex.IsMatch(window, field + @"\s*=\s*new\s+\w+\[TabTitles\.Length\]"),
                $"{field} 没有按 TabTitles.Length 定长");
        }
        Assert.Equal(0, Regex.Matches(window, @"new\s+U\w+\[9\]").Count);

        Assert.Equal(1, Regex.Matches(window, @"BuildSkillTab\(_tabHosts\[9\]\);").Count);
        Assert.Equal(1, Regex.Matches(window, @"private void BuildSkillTab\(UVerticalBox host\)").Count);
    }

    [Fact]
    public void 窗口接了SkillCli目录并喂给行式编辑器()
    {
        var window = ReadPlugin("NpcEditor/NpcEditorWindow.cs");
        Assert.Equal(1, Regex.Matches(window, @"new CliBridge\(""Horizon\.SkillCli""").Count);
        Assert.Equal(1, Regex.Matches(window, @"_skillMountEditor\.SetCatalog\(").Count);
        // Build() 里必须真的调一次，否则只有按钮点得到（打开窗口时目录永远是空的）。
        Assert.True(Regex.IsMatch(window, @"SelectTab\(0\);\s*LoadSkillCatalog\(\);"),
            "Build() 结尾没有调用 LoadSkillCatalog");

        var grids = ReadPlugin("NpcEditor/NpcGrids.cs");
        Assert.Equal(1, Regex.Matches(grids, @"new SkillMountEditor\(Ui, SkillMountSchema\.Npc\)").Count);
        Assert.Equal(1, Regex.Matches(grids, @"NpcSkillMountText\.Format\(").Count);
        Assert.Equal(1, Regex.Matches(grids, @"NpcSkillMountText\.Parse\(").Count);
        Assert.Equal(1, Regex.Matches(grids, @"MergeSkillMounts\(existing, next, SkillMountSchema\.Npc\.MaxRows\)").Count);
    }

    /// <summary>旧的 4 行施法网格必须彻底拆掉；留着就是"两个入口写同一张表"。</summary>
    [Fact]
    public void 旧的4行施法网格已彻底移除()
    {
        var hits = 0;
        foreach (var file in new[] { "NpcEditor/NpcGrids.cs", "NpcEditor/NpcEditorWindow.cs" })
        {
            var source = ReadPlugin(file);
            foreach (var needle in new[] { "_castGrid", "CastGridRows", "_castHiddenLabel" })
            {
                var count = Regex.Matches(source, needle).Count;
                _log.WriteLine($"{file} {needle} = {count}");
                Assert.Equal(0, count);
                hits += count;
            }
        }
        Assert.Equal(0, hits);

        // 防空转：证明这套读源码的判据真的能命中东西（同文件里必然存在的邻居）。
        Assert.True(Regex.Matches(ReadPlugin("NpcEditor/NpcGrids.cs"), "_trainerGrid").Count >= 3,
            "连 _trainerGrid 都读不到，说明文件读取或正则失效，上面的 0 命中不算证据");
    }

    /// <summary>怪物侧仍然用 20 列那份 schema（参数化不许把怪物改到 NPC 的列定义上）。</summary>
    [Fact]
    public void 怪物表单仍用Monsterchema()
    {
        var form = ReadPlugin("Ui/GenericForm.cs");
        Assert.Equal(1, Regex.Matches(form, @"new SkillMountEditor\(_ui, SkillMountSchema\.Monster\)").Count);
        Assert.Equal(0, Regex.Matches(form, @"SkillMountSchema\.Npc").Count);
    }
}