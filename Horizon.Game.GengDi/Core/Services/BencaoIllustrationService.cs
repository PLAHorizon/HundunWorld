using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Horizon.Game.GengDi.Core.Services
{
    /// <summary>
    /// 一幅随客户端内置的药材插图。图版与药名的对应关系写在
    /// Assets/Data/classics/bencao-illustrations.json 中，未确证的药材不配图。
    /// </summary>
    public sealed class ClassicIllustration
    {
        public string Herb { get; init; } = string.Empty;

        public string Caption { get; init; } = string.Empty;

        public string Credit { get; init; } = string.Empty;

        public Bitmap Image { get; init; }

        public bool HasImage => Image != null;
    }

    /// <summary>
    /// 《本草纲目》药图服务：按章节标题（简体药名）精确匹配，只读取本地资源，不联网。
    /// 映射表为 JSON（随输出目录复制），图片为 avares 资源，二者都不参与启动加载。
    /// </summary>
    public sealed class BencaoIllustrationService
    {
        private const string MapFileName = "bencao-illustrations.json";
        private const string ImageAssetRoot = "Assets/Illustrations/Bencao/";

        private static readonly Lazy<BencaoIllustrationService> s_instance =
            new(() => new BencaoIllustrationService());

        private readonly object _lock = new();
        private readonly Dictionary<string, MapItem> _byName = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ClassicIllustration> _illustrations =
            new(StringComparer.Ordinal);
        private readonly Dictionary<string, Bitmap> _bitmaps = new(StringComparer.Ordinal);

        private string _credit = string.Empty;
        private bool _loaded;

        private BencaoIllustrationService()
        {
        }

        public static BencaoIllustrationService Instance => s_instance.Value;

        /// <summary>已建立映射的药材数量（供诊断用）。</summary>
        public int MappedHerbCount
        {
            get
            {
                EnsureLoaded();
                return _byName.Count;
            }
        }

        /// <summary>
        /// 只查映射、不加载图片，供目录标记「本篇有药图」使用。
        /// </summary>
        public bool HasIllustration(string bookId, string chapterTitle)
        {
            return TryFindItem(bookId, chapterTitle, out _);
        }

        /// <summary>
        /// 按章节标题解析插图。只有与图版药名完全一致（或显式配置别名）时返回，
        /// 避免把相近但不相同的药材配错图。
        /// </summary>
        public ClassicIllustration Resolve(string bookId, string chapterTitle)
        {
            if (!TryFindItem(bookId, chapterTitle, out var item))
            {
                return null;
            }

            lock (_lock)
            {
                if (_illustrations.TryGetValue(item.Herb, out var cached))
                {
                    return cached;
                }

                // 少数异名共用同一幅图，按文件缓存解码结果，避免重复解码
                if (_bitmaps.TryGetValue(item.File, out var shared))
                {
                    var reused = new ClassicIllustration
                    {
                        Herb = item.Herb,
                        Caption = string.IsNullOrWhiteSpace(item.Caption) ? item.Herb : item.Caption,
                        Credit = BuildCredit(item),
                        Image = shared
                    };
                    _illustrations[item.Herb] = reused;
                    return reused;
                }
            }

            var bitmap = LoadBitmap(item.File);
            if (bitmap == null)
            {
                return null;
            }

            var illustration = new ClassicIllustration
            {
                Herb = item.Herb,
                Caption = string.IsNullOrWhiteSpace(item.Caption) ? item.Herb : item.Caption,
                Credit = BuildCredit(item),
                Image = bitmap
            };

            lock (_lock)
            {
                _illustrations[item.Herb] = illustration;
                _bitmaps[item.File] = bitmap;
            }

            return illustration;
        }

        private bool TryFindItem(string bookId, string chapterTitle, out MapItem item)
        {
            item = null;
            if (!string.Equals(bookId, "bencaogangmu", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(chapterTitle))
            {
                return false;
            }

            EnsureLoaded();
            var raw = chapterTitle.Trim();
            if (raw.Length == 0 || raw.Length > 16)
            {
                return false;
            }

            // 先按章节标题原样匹配，再退回到去括号/卷次的归一化写法
            if (_byName.TryGetValue(raw, out item))
            {
                return true;
            }

            var key = Normalize(raw);
            return key.Length > 0 && _byName.TryGetValue(key, out item);
        }

        private string BuildCredit(MapItem item)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(item.Credit))
            {
                parts.Add(item.Credit);
            }

            if (!string.IsNullOrWhiteSpace(_credit))
            {
                parts.Add(_credit);
            }

            return string.Join(" · ", parts);
        }

        private static Bitmap LoadBitmap(string file)
        {
            if (string.IsNullOrWhiteSpace(file))
            {
                return null;
            }

            // 首选程序集内置资源（各平台一致）；失败时回退到输出目录的同名文件，
            // 便于美术替换图版而不必重新编译。
            try
            {
                var assembly = typeof(BencaoIllustrationService).Assembly.GetName().Name;
                var uri = new Uri($"avares://{assembly}/{ImageAssetRoot}{file}");
                if (AssetLoader.Exists(uri))
                {
                    using var stream = AssetLoader.Open(uri);
                    return new Bitmap(stream);
                }

                Debug.Print($"[BencaoIllustration] 内置图版缺失: {uri}");
            }
            catch (Exception ex)
            {
                Debug.Print($"[BencaoIllustration] 内置图版加载失败 {file}: {ex.Message}");
            }

            foreach (var root in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                try
                {
                    var path = Path.Combine(root, "Assets", "Illustrations", "Bencao", file);
                    if (File.Exists(path))
                    {
                        return new Bitmap(path);
                    }
                }
                catch (Exception ex)
                {
                    Debug.Print($"[BencaoIllustration] 磁盘图版加载失败 {file}: {ex.Message}");
                }
            }

            return null;
        }

        private static string Normalize(string title)
        {
            var span = title.Trim();
            // 章节标题里偶尔带卷次/校记尾注，只保留主体药名
            var marker = span.IndexOfAny(new[] { '（', '(', '·', '　' });
            if (marker > 0)
            {
                span = span.Substring(0, marker);
            }

            return span.Trim();
        }

        private void EnsureLoaded()
        {
            if (_loaded)
            {
                return;
            }

            lock (_lock)
            {
                if (_loaded)
                {
                    return;
                }

                _loaded = true;
                try
                {
                    var path = ResolveMapFile();
                    if (string.IsNullOrEmpty(path))
                    {
                        Debug.Print("[BencaoIllustration] 未找到药图映射表");
                        return;
                    }

                    var json = File.ReadAllText(path);
                    var map = JsonSerializer.Deserialize<IllustrationMap>(json, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                        ReadCommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true
                    });
                    if (map?.Items == null)
                    {
                        return;
                    }

                    _credit = map.Credit ?? string.Empty;
                    foreach (var item in map.Items)
                    {
                        if (item == null || string.IsNullOrWhiteSpace(item.Herb)
                            || string.IsNullOrWhiteSpace(item.File))
                        {
                            continue;
                        }

                        _byName[item.Herb.Trim()] = item;
                        foreach (var alias in item.Aliases ?? new List<string>())
                        {
                            if (!string.IsNullOrWhiteSpace(alias))
                            {
                                _byName[alias.Trim()] = item;
                            }
                        }
                    }

                    Debug.Print($"[BencaoIllustration] 药图映射已加载：{_byName.Count} 个药名，{path}");
                }
                catch (Exception ex)
                {
                    Debug.Print($"[BencaoIllustration] 药图映射加载失败：{ex.Message}");
                }
            }
        }

        private static string ResolveMapFile()
        {
            var relative = Path.Combine("Assets", "Data", "classics", MapFileName);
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

            return string.Empty;
        }

        private sealed class IllustrationMap
        {
            public string BookId { get; set; } = string.Empty;

            public string Source { get; set; } = string.Empty;

            public string SourceUrl { get; set; } = string.Empty;

            public string License { get; set; } = string.Empty;

            /// <summary>统一署在每幅图下的来源说明。</summary>
            public string Credit { get; set; } = string.Empty;

            public List<MapItem> Items { get; set; } = new();
        }

        private sealed class MapItem
        {
            public string Herb { get; set; } = string.Empty;

            public string File { get; set; } = string.Empty;

            public string Caption { get; set; } = string.Empty;

            public string Credit { get; set; } = string.Empty;

            /// <summary>《本草纲目》章节标题中与主药名不同的写法。</summary>
            public List<string> Aliases { get; set; } = new();
        }
    }
}
