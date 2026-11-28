using System;
using System.IO;
using System.Linq;
using Horizon.Game.GengDi.Core.Services;
using Xunit;

namespace Horizon.Game.GengDi.Tests.Services;

/// <summary>
/// 藏书阁目录与全文数据的一致性校验：
/// 分类必须已在 CategoryOrder 内声明、全文文件必须存在、全文实际章数/篇数必须与目录声明一致。
/// </summary>
public class ClassicLibraryCatalogTests
{
    private static readonly string DataRoot =
        Path.Combine(AppContext.BaseDirectory, "Assets", "Data");

    [Fact]
    public void Catalog_EveryBookCategory_IsDeclaredInCategoryOrder()
    {
        var allowed = ClassicLibraryService.CategoryOrder.ToHashSet(StringComparer.Ordinal);

        foreach (var book in ClassicLibraryService.Instance.Books)
        {
            Assert.Contains(book.Category, allowed);
        }
    }

    [Fact]
    public void Catalog_PoetryBooks_AreIndexedUnderPoetryCategory()
    {
        var ids = ClassicLibraryService.Instance.Books
            .Select(b => b.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var id in new[]
                 {
                     "quantangshi", "quansongci", "tangshisanbaishou",
                     "songci300", "huajianji", "nantangerzhuci"
                 })
        {
            Assert.Contains(id, ids);
        }

        Assert.Equal(6, ClassicLibraryService.Instance.CountByCategory("诗词"));
    }

    [Fact]
    public void Catalog_EveryContentFile_ExistsOnDisk()
    {
        foreach (var book in ClassicLibraryService.Instance.Books
                     .Where(b => !string.IsNullOrWhiteSpace(b.ContentFile)))
        {
            var path = Path.Combine(DataRoot, book.ContentFile.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(path), $"{book.Id} 全文缺失：{book.ContentFile}");
        }
    }

    [Fact]
    public void Catalog_EveryBook_HasSourceAndLicense()
    {
        foreach (var book in ClassicLibraryService.Instance.Books)
        {
            Assert.False(string.IsNullOrWhiteSpace(book.Source), $"{book.Id} 缺少底本来源");
            Assert.False(string.IsNullOrWhiteSpace(book.License), $"{book.Id} 缺少许可说明");
        }
    }

    [Theory]
    [InlineData("quantangshi", 57607)]
    [InlineData("quansongci", 21053)]
    [InlineData("tangshisanbaishou", 366)]
    [InlineData("songci300", 280)]
    [InlineData("huajianji", 498)]
    [InlineData("nantangerzhuci", 45)]
    public void PoetryBook_FullText_MatchesCatalogDeclaration(string id, int expectedUnits)
    {
        var service = ClassicLibraryService.Instance;
        var catalogBook = service.Books.Single(b => b.Id == id);
        var loaded = service.GetBook(id);

        Assert.NotNull(loaded);
        Assert.Equal(catalogBook.ChapterCount, loaded.AllChapters.Count());
        Assert.Equal(expectedUnits, loaded.AllChapters.Sum(c => c.Paragraphs.Count));
        Assert.All(loaded.AllChapters, c => Assert.NotEmpty(c.Paragraphs));
    }
}
