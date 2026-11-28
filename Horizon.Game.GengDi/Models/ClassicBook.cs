using System.Collections.Generic;
using System.Linq;

namespace Horizon.Game.GengDi.Models
{
    /// <summary>
    /// 中国典籍藏书 · 书目。
    /// 数据来自 Assets/Data/classics.json：原文为公有领域，译文/注释为项目自撰。
    /// </summary>
    public sealed class ClassicBook
    {
        public string Id { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;

        public string Dynasty { get; set; } = string.Empty;

        public string Author { get; set; } = string.Empty;

        /// <summary>经部 / 史部 / 子部 / 集部 / 农书 / 医典 / 兵书。</summary>
        public string Category { get; set; } = string.Empty;

        public string Summary { get; set; } = string.Empty;

        /// <summary>卷帙说明，例如「十卷九十二篇」。</summary>
        public string VolumeInfo { get; set; } = string.Empty;

        public string Edition { get; set; } = string.Empty;

        public string EditionNote { get; set; } = string.Empty;

        /// <summary>无图封面配色：indigo / jade / cinnabar / ochre / slate / plum。</summary>
        public string CoverPalette { get; set; } = "indigo";

        public List<string> Keywords { get; set; } = new();

        public List<ClassicQuote> Quotes { get; set; } = new();

        public bool Featured { get; set; }

        public string FeaturedSeason { get; set; } = string.Empty;

        /// <summary>
        /// 全文文件（相对 Assets/Data 的路径）。为空表示本书正文直接内嵌在目录中（首批选篇）。
        /// 全文书籍只在打开详情/阅读器时加载，避免启动时载入千万字。
        /// </summary>
        public string ContentFile { get; set; } = string.Empty;

        /// <summary>excerpt=首批选篇；full=全本；pending=待补全。</summary>
        public string ContentStatus { get; set; } = "excerpt";

        /// <summary>全书章节总数（不含仅随目录提供选篇的情况）。</summary>
        public int ChapterCount { get; set; }

        /// <summary>底本/数据来源，例如「中国哲学书电子化计划（ctext.org）」。 </summary>
        public string Source { get; set; } = string.Empty;

        public string SourceUrl { get; set; } = string.Empty;

        /// <summary>版权/许可说明：公有领域原文、公版古注等。</summary>
        public string License { get; set; } = string.Empty;

        public List<string> RelatedIds { get; set; } = new();

        public List<ClassicVolume> Volumes { get; set; } = new();

        public IEnumerable<ClassicChapter> AllChapters => Volumes.SelectMany(v => v.Chapters);

        public int IncludedChapterCount => ChapterCount > 0 ? ChapterCount : AllChapters.Count();

        public ClassicChapter FindChapter(string chapterId)
        {
            return AllChapters.FirstOrDefault(c => string.Equals(c.Id, chapterId, System.StringComparison.OrdinalIgnoreCase));
        }

        public ClassicChapter FirstChapter => AllChapters.FirstOrDefault();

        public string ResolveVolumeTitle(ClassicChapter chapter)
        {
            return Volumes.FirstOrDefault(v => v.Chapters.Contains(chapter))?.Title ?? string.Empty;
        }
    }

    public sealed class ClassicVolume
    {
        public string Title { get; set; } = string.Empty;

        public List<ClassicChapter> Chapters { get; set; } = new();
    }

    public sealed class ClassicChapter
    {
        public string Id { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;

        public int Minutes { get; set; } = 10;

        /// <summary>原文段落（公有领域）。</summary>
        public List<string> Paragraphs { get; set; } = new();

        /// <summary>项目自撰译文；为空时阅读器隐藏译文块。</summary>
        public string Translation { get; set; } = string.Empty;

        /// <summary>项目自撰注释，例如「〔一〕…… 」。</summary>
        public List<string> Notes { get; set; } = new();

        /// <summary>公有领域古注（按段落/章句索引挂载，不修改原文）。</summary>
        public List<ClassicAnnotation> Annotations { get; set; } = new();
    }

    /// <summary>一条公版古注。ParagraphIndex 从 0 起，-1 表示整章总注。</summary>
    public sealed class ClassicAnnotation
    {
        public int ParagraphIndex { get; set; } = -1;

        public string Text { get; set; } = string.Empty;

        /// <summary>注本来源，例如「朱熹《论语集注》」「王弼《道德真经注》」。</summary>
        public string Source { get; set; } = string.Empty;

        public string Label => ParagraphIndex >= 0 ? $"第 {ParagraphIndex + 1} 段" : "总注";
    }

    public sealed class ClassicQuote
    {
        public string Text { get; set; } = string.Empty;

        public string Source { get; set; } = string.Empty;
    }
}
