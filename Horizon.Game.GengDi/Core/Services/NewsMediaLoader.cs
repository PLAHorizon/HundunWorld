using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Horizon.Game.GengDi.Core.Services
{
    /// <summary>
    /// 新闻媒体加载器（图片解码 + 视频路径解析）。
    ///
    /// 图片来源支持两种写法：
    /// 1. 包内资源相对路径，如 <c>Assets/Images/News/heitu.jpg</c> → 走 <c>avares://</c>（打包后仍在程序集内）；
    /// 2. <c>http(s)://</c> 远程地址 → 下载后缓存到本机临时目录再解码。
    ///
    /// 视频只解析「可播放位置」：本地文件返回绝对路径，远程地址原样返回（LibVLC 支持直接播放 URL）。
    /// </summary>
    public sealed class NewsMediaLoader
    {
        private static readonly Lazy<NewsMediaLoader> LazyInstance =
            new Lazy<NewsMediaLoader>(() => new NewsMediaLoader(), isThreadSafe: true);

        public static NewsMediaLoader Instance => LazyInstance.Value;

        private const string AvatarSchemePrefix = "avares://Horizon.Game.GengDi/";

        private readonly ConcurrentDictionary<string, Task<Bitmap>> _cache =
            new ConcurrentDictionary<string, Task<Bitmap>>(StringComparer.Ordinal);

        private readonly HttpClient _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        private NewsMediaLoader()
        {
        }

        /// <summary>是否是远程地址。</summary>
        public static bool IsRemote(string source) =>
            !string.IsNullOrWhiteSpace(source) &&
            (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
             source.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// 异步加载图片为 <see cref="Bitmap"/>。失败返回 null（调用方显示占位符）。
        /// 同一地址并发调用共享同一个 Task，避免重复下载/解码。
        /// </summary>
        /// <param name="source">包内相对路径或 http(s) 地址。</param>
        /// <param name="decodeWidth">解码目标宽度（0 = 原始尺寸）。列表封面用小宽度解码以控制内存。</param>
        public Task<Bitmap> LoadImageAsync(string source, int decodeWidth = 0)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                return Task.FromResult<Bitmap>(null);
            }

            var key = decodeWidth > 0 ? $"{source}|{decodeWidth}" : source;
            return _cache.GetOrAdd(key, _ => Task.Run(() => Decode(source, decodeWidth)));
        }

        private Bitmap Decode(string source, int decodeWidth)
        {
            try
            {
                if (IsRemote(source))
                {
                    return DecodeRemote(source, decodeWidth);
                }

                var uri = new Uri(AvatarSchemePrefix + source.TrimStart('/').Replace('\\', '/'));
                using var stream = AssetLoader.Open(uri);
                return decodeWidth > 0 ? Bitmap.DecodeToWidth(stream, decodeWidth) : new Bitmap(stream);
            }
            catch (Exception ex)
            {
                DiagLog.Log($"[NewsMedia] 图片加载失败 {source}: {ex.Message}");
                return null;
            }
        }

        private Bitmap DecodeRemote(string source, int decodeWidth)
        {
            var cacheDir = Path.Combine(Path.GetTempPath(), "GengDi", "news-media");
            Directory.CreateDirectory(cacheDir);

            var name = Convert.ToHexString(
                System.Security.Cryptography.SHA1.HashData(
                    System.Text.Encoding.UTF8.GetBytes(source)))[..16];
            var ext = Path.GetExtension(source.Split('?')[0]);
            if (string.IsNullOrEmpty(ext) || ext.Length > 6)
            {
                ext = ".img";
            }

            var file = Path.Combine(cacheDir, name + ext);
            if (!File.Exists(file) || new FileInfo(file).Length == 0)
            {
                var bytes = _http.GetByteArrayAsync(source).GetAwaiter().GetResult();
                File.WriteAllBytes(file, bytes);
            }

            using var stream = File.OpenRead(file);
            return decodeWidth > 0 ? Bitmap.DecodeToWidth(stream, decodeWidth) : new Bitmap(stream);
        }

        /// <summary>
        /// 解析视频可播放位置：本地返回绝对路径（不存在则返回 null），远程原样返回。
        /// </summary>
        public string ResolveVideoLocation(string source)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                return null;
            }

            if (IsRemote(source))
            {
                return source;
            }

            var relative = source.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);

            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, relative),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, relative),
                Path.Combine(Directory.GetCurrentDirectory(), relative)
            };

            foreach (var path in candidates)
            {
                if (File.Exists(path))
                {
                    return path;
                }
            }

            DiagLog.Log($"[NewsMedia] 视频文件不存在：{source}");
            return null;
        }

        /// <summary>清空解码缓存（切换主题/释放内存用）。</summary>
        public void ClearCache() => _cache.Clear();
    }
}
