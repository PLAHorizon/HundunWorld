using System.Collections.Generic;

namespace Horizon.Game.GengDi.Models
{
    /// <summary>正文块类型。</summary>
    public enum NewsBlockKind
    {
        Text = 0,
        Image = 1,
        Video = 2
    }

    /// <summary>媒体类型。</summary>
    public enum NewsMediaKind
    {
        Image = 0,
        Video = 1
    }

    /// <summary>
    /// 新闻配图 / 视频。**仅承载原发媒体提供的可转载素材，禁止使用生成图或无关配图**。
    /// 来源可以是包内资源（<c>Assets/Images/News/xxx.jpg</c>）
    /// 也可以是 http(s) 地址——加载器会按前缀分派。
    /// </summary>
    public sealed class NewsMediaItem
    {
        public NewsMediaKind Kind { get; set; }

        /// <summary>图片本身 / 视频文件（本地相对路径或 http(s) URL）。</summary>
        public string Source { get; set; } = string.Empty;

        /// <summary>视频封面帧（视频没有封面时用播放器底色占位）。</summary>
        public string Poster { get; set; } = string.Empty;

        /// <summary>图注 / 视频说明。</summary>
        public string Caption { get; set; } = string.Empty;

        /// <summary>素材署名，必须写原发媒体（如「新华社记者 摄」「央视新闻画面」）。</summary>
        public string Credit { get; set; } = string.Empty;

        /// <summary>视频时长文案（如 00:10）。</summary>
        public string Duration { get; set; } = string.Empty;

        /// <summary>画面比例宽度（用于占位，默认 16:9）。</summary>
        public int Width { get; set; }

        public int Height { get; set; }

        public bool IsVideo => Kind == NewsMediaKind.Video;

        public bool IsImage => Kind == NewsMediaKind.Image;

        public bool HasCaption => !string.IsNullOrWhiteSpace(Caption);

        public bool HasCredit => !string.IsNullOrWhiteSpace(Credit);

        public bool HasDuration => !string.IsNullOrWhiteSpace(Duration);

        /// <summary>图注 + 署名合并展示：「图：xxx　示例配图」。</summary>
        public string CaptionLine
        {
            get
            {
                var parts = new List<string>(2);
                if (HasCaption) parts.Add(Caption);
                if (HasCredit) parts.Add(Credit);
                return string.Join("　", parts);
            }
        }
    }

    /// <summary>
    /// 正文块：文字段落或内嵌媒体，按原顺序渲染，保证「不断章」。
    /// 数据文件里 <c>body</c> 数组可混写字符串（纯段落）和对象（图片/视频）。
    /// </summary>
    public sealed class NewsBlock
    {
        public NewsBlockKind Kind { get; set; }

        public string Text { get; set; } = string.Empty;

        public NewsMediaItem Media { get; set; }

        public bool IsText => Kind == NewsBlockKind.Text;

        public bool IsImage => Kind == NewsBlockKind.Image;

        public bool IsVideo => Kind == NewsBlockKind.Video;

        public bool IsMedia => !IsText;

        public static NewsBlock Paragraph(string text) => new NewsBlock
        {
            Kind = NewsBlockKind.Text,
            Text = text ?? string.Empty
        };

        public static NewsBlock MediaBlock(NewsMediaItem media) => new NewsBlock
        {
            Kind = media?.Kind == NewsMediaKind.Video ? NewsBlockKind.Video : NewsBlockKind.Image,
            Media = media
        };
    }
}
