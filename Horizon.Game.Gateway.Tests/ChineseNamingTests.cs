using HundunWorld.Game.Naming;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 直接链接客户端命名源码，钉住字库数量、复姓、生成质量与提交前校验。
/// 这些测试不声称覆盖服务器敏感词或角色名查重。
/// </summary>
public sealed class ChineseNamingTests
{
    [Fact]
    public void Data_Loads_Exactly_7000_Common_Characters_And_Hundreds_Of_Surnames()
    {
        Assert.Equal(7000, ChineseNaming.LoadedCommonCharacterCount);
        Assert.True(ChineseNaming.SurnameCount >= 510);
        Assert.True(ChineseNaming.NamingCharacterCount >= 120);
        Assert.True(ChineseNaming.CuratedPhraseCount >= 90);
    }

    [Theory]
    [InlineData("晋楚", "晋", "楚")]
    [InlineData("楚河", "楚", "河")]
    [InlineData("闫安", "闫", "安")]
    [InlineData("法令", "法", "令")]
    [InlineData("欧阳修", "欧阳", "修")]
    [InlineData("司马懿", "司马", "懿")]
    [InlineData("诸葛亮", "诸葛", "亮")]
    [InlineData("李白", "李", "白")]
    [InlineData("张三丰", "张", "三丰")]
    public void Surname_Splitting_Handles_Compound_And_Single(string full, string surname, string given)
    {
        Assert.True(ChineseNaming.TrySplitSurname(full, out var actualSurname, out var actualGiven));
        Assert.Equal(surname, actualSurname);
        Assert.Equal(given, actualGiven);
    }

    [Theory]
    [InlineData("李白", true, false)]
    [InlineData("  欧阳修  ", true, false)]
    [InlineData("A1", true, false)]
    [InlineData("李龘", true, true)]
    [InlineData("李", false, false)]
    [InlineData("一二三四五六七", false, false)]
    [InlineData("123", false, false)]
    [InlineData("李 白", false, false)]
    [InlineData("李!", false, false)]
    [InlineData("杜子腾", false, false)]
    public void Validate_Enforces_Length_Characters_And_Clear_Unsuitable_Words(string name, bool valid, bool outside)
    {
        var result = ChineseNaming.Validate(name);
        Assert.Equal(valid, result.IsValid);
        Assert.Equal(outside, result.ContainsOutsideCommonTable);
    }

    [Fact]
    public void Validate_Legal_Common_Name_Explicitly_Says_Not_Checked_For_Duplicates()
    {
        var result = ChineseNaming.Validate("李白");
        Assert.True(result.IsValid);
        Assert.Contains("尚未查重", result.Message);
    }

    [Theory]
    [InlineData(CcNamingStyle.Elegant, CcGivenNameLength.Single)]
    [InlineData(CcNamingStyle.Elegant, CcGivenNameLength.Double)]
    [InlineData(CcNamingStyle.Heroic, CcGivenNameLength.Single)]
    [InlineData(CcNamingStyle.Heroic, CcGivenNameLength.Double)]
    [InlineData(CcNamingStyle.Clear, CcGivenNameLength.Single)]
    [InlineData(CcNamingStyle.Clear, CcGivenNameLength.Double)]
    public void Generate_All_Styles_And_Lengths_Return_Three_Usable_Names(CcNamingStyle style, CcGivenNameLength length)
    {
        var random = new Random(20261212 + (int)style * 17 + (int)length);
        var candidates = ChineseNaming.GenerateCandidates(new CcNamingOptions
        {
            Gender = 1,
            Style = style,
            Length = length,
        }, 3, random);

        Assert.Equal(3, candidates.Count);
        Assert.Equal(3, candidates.Select(x => x.FullName).Distinct().Count());
        foreach (var candidate in candidates)
        {
            Assert.True(ChineseNaming.Validate(candidate.FullName).IsValid, candidate.FullName);
            Assert.False(string.IsNullOrWhiteSpace(candidate.Pinyin));
            Assert.False(string.IsNullOrWhiteSpace(candidate.Meaning));
            Assert.Equal(length == CcGivenNameLength.Single ? 1 : 2, candidate.GivenName.Length);
        }
    }

    [Fact]
    public void Generate_Fixed_Compound_Surname_And_Single_Surname_Only_Are_Respected()
    {
        var compound = ChineseNaming.GenerateCandidates(new CcNamingOptions
        {
            FixedSurname = "司马",
            Length = CcGivenNameLength.Double,
        }, 3, new Random(7));
        Assert.All(compound, x => Assert.StartsWith("司马", x.FullName));

        var single = ChineseNaming.GenerateCandidates(new CcNamingOptions
        {
            AllowCompoundSurnames = false,
            Length = CcGivenNameLength.Single,
        }, 30, new Random(9));
        Assert.All(single, x => Assert.Equal(2, x.FullName.Length));
    }

    [Fact]
    public void Generate_Large_Sample_Never_Returns_Invalid_Or_Duplicate_Names_In_Batch()
    {
        var random = new Random(123456);
        for (int batch = 0; batch < 300; batch++)
        {
            var names = ChineseNaming.GenerateCandidates(new CcNamingOptions
            {
                Gender = batch % 2,
                Style = (CcNamingStyle)(batch % 3),
                Length = CcGivenNameLength.Any,
            }, 3, random, new[] { "李白" });

            Assert.Equal(3, names.Count);
            Assert.Equal(3, names.Select(x => x.FullName).Distinct(StringComparer.Ordinal).Count());
            Assert.DoesNotContain(names, x => x.FullName == "李白");
            Assert.All(names, x => Assert.True(ChineseNaming.Validate(x.FullName).IsValid, x.FullName));
        }
    }

    [Fact]
    public void Repeated_Given_Name_Is_Allowed_For_Manual_Input()
    {
        Assert.True(ChineseNaming.Validate("李青青").IsValid);
        Assert.True(ChineseNaming.Validate("欧阳修修").IsValid);
    }
}
