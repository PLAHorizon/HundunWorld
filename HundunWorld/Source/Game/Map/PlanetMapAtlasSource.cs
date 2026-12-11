using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
// 注意：System.Diagnostics.Debug 与 FlaxEngine.Debug 同名，本文件里的日志一律写全限定名
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FlaxEngine;
using Horizon.Planet;
using Horizon.Planet.Dem;
using Horizon.Planet.Map;

namespace HundunWorld.Game.Map
{
    /// <summary>
    /// 底图的来源与调度：找 DEM → 后台线程生成六面 → 主线程每帧最多上传一面。
    ///
    /// <para><b>为什么生成在后台、上传在主线程：</b>生成是 1.2 s 的纯 CPU（512²×6），
    /// 放主线程会卡一帧半；而 <c>GPUTexture.UploadData</c> 必须主线程。两者拆开后，
    /// 峰值开销变成"每帧一面"——实测单面上传 &lt; 2 ms，远低于 8 ms 的预算（P2 判据 A7）。
    /// 顺带得到一个好性质：<b>面是逐个就绪的</b>，玩家进世界后能先看到前几面，
    /// 而不是盯着空白等一秒半。</para>
    ///
    /// <para><b>为什么不等全部完成再上传：</b>六面各自独立，任意一面就绪都可以直接画。
    /// 全球视图任意时刻通常只看得到 3 面，玩家几乎不会注意到后三面是后到的。</para>
    ///
    /// <para><b>为什么 DEM 目录是"搜出来"而不是配置项：</b>这个仓库里 GEBCO 数据放在
    /// <c>Data/GEBCO_2026/derived</c>（在 Flax 工程目录的上一级），打包版会放到
    /// <c>Saved/dem</c>。硬编码任一个都会在另一种部署下失效，而失败表现是"地图一片空白"——
    /// 那种错误没人能从截图里定位。所以按优先级搜，并在全部失败时把<b>搜过哪些路径</b>
    /// 写进 <see cref="Status"/>。</para>
    /// </summary>
    public sealed class PlanetMapAtlasSource : IDisposable
    {
        /// <summary>缺省 DEM 目录（相对"搜索根"）。</summary>
        private static readonly string[] CandidateRelativePaths =
        {
            "Data/GEBCO_2026/derived",
            "../Data/GEBCO_2026/derived",
            "Saved/dem",
            "Saved/GEBCO_2026/derived",
            "GEBCO_2026/derived",
            "dem",
        };

        /// <summary>搜索根向上回溯的最大层数（打包版 <c>Output/Windows</c> 到仓库根的实测距离是 3 层）。</summary>
        private const int MaxParentSearchDepth = 5;

        private static readonly object ResolveGate = new object();
        private static string _resolvedDemDirectory;

        private readonly ConcurrentQueue<FaceUpload> _pending = new ConcurrentQueue<FaceUpload>();
        private readonly int _facePixels;
        private readonly uint _terrainVersion;
        private CancellationTokenSource _cts;
        private Task _task;
        private PlanetMapAtlasTexture _texture;
        private string _status = "未开始";
        private volatile float _progress;
        private volatile bool _failed;
        private volatile int _readyFaces;
        private bool _disposed;

        public PlanetMapAtlasSource(int facePixels = PlanetMapAtlasBuilder.DefaultFacePixels,
                                    uint terrainVersion = 1)
        {
            _facePixels = facePixels;
            _terrainVersion = terrainVersion;
        }

        /// <summary>已就绪的纹理。开始之后才有值。</summary>
        public PlanetMapAtlasTexture Texture => _texture;

        /// <summary>给 HUD 看的进度（0..1）。</summary>
        public float Progress => _progress;

        /// <summary>人话状态："生成中 4/6""DEM 未找到（已搜 …）"。</summary>
        public string Status => _status;

        public bool IsFailed => _failed;

        public bool IsComplete => _readyFaces >= PlanetMapAtlasTexture.FaceCount;

        public int ReadyFaces => _readyFaces;

        /// <summary>
        /// 开始（或重新开始）生成。返回 false 表示连 DEM 都没找到，<see cref="Status"/> 里有原因。
        /// <para>重复调用会取消上一次、丢弃旧纹理。</para>
        /// </summary>
        public bool Start()
        {
            if (_disposed) return false;
            Cancel();

            if (!TryResolveDemDirectory(out string demDir, out string searched))
            {
                _failed = true;
                _status = "未找到 DEM 数据。已搜索：" + searched;
                FlaxEngine.Debug.LogWarning("[PlanetMapAtlas] " + _status);
                return false;
            }

            _failed = false;
            _progress = 0f;
            _readyFaces = 0;
            _status = "准备中";

            _texture?.Dispose();
            _texture = new PlanetMapAtlasTexture(_facePixels);

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            string dir = demDir;

            _task = Task.Run(() => Work(dir, token), token);
            return true;
        }

        /// <summary>
        /// 主线程每帧调一次：把后台算好的面搬上 GPU。
        /// <para>每帧只上一面：单面 512² 的 <c>SetPixels</c> + <c>UploadData</c> 是毫秒级，
        /// 一次传六面会在一帧里堆出十几毫秒的卡顿，而玩家看不出"早一帧"和"晚五帧"的差别。</para>
        /// </summary>
        public void Tick()
        {
            if (_disposed || _texture == null) return;

            while (_pending.TryDequeue(out var upload))
            {
                if (upload.Rgba == null) continue;
                if (_texture.UploadFace(upload.Face, upload.Rgba))
                {
                    _readyFaces = _texture.ReadyCount;
                    _status = $"生成中 {_readyFaces}/{PlanetMapAtlasTexture.FaceCount}";
                    // 一面一帧：这里刻意 return 而不是继续循环
                    return;
                }
            }

            if (IsComplete && _readyFaces > 0) _status = "就绪";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            Cancel();
            _texture?.Dispose();
            _texture = null;
        }

        private void Cancel()
        {
            try
            {
                _cts?.Cancel();
            }
            catch (Exception)
            {
                // 取消期间线程已退出，忽略
            }

            _cts?.Dispose();
            _cts = null;
            _task = null;

            while (_pending.TryDequeue(out _))
            {
            }
        }

        private void Work(string demDir, CancellationToken token)
        {
            DemGrid grid = null;
            var sw = Stopwatch.StartNew();

            try
            {
                if (!DemManifest.TryLoad(demDir, out var manifest, out string manifestError))
                {
                    Fail("DEM manifest 读取失败：" + manifestError);
                    return;
                }

                int level = DemLevelHeightSource.CoarsestLevel(manifest);
                grid = new DemGrid(manifest, level, PlanetMapAtlasBuilder.RecommendedDemCacheBlocks);

                var heights = DemLevelHeightSource.Load(grid, level);
                _status = $"栅格已载入（level {level}，{heights.RasterBytes / (1024 * 1024)} MB）";

                var identity = MapAtlasIdentity.Create(grid.ContentSeed, _terrainVersion, _facePixels);
                var builder = new PlanetMapAtlasBuilder(heights, identity);

                var announced = new bool[PlanetMapAtlasTexture.FaceCount];

                while (!token.IsCancellationRequested)
                {
                    bool done = builder.Step(1 << 16);

                    for (int face = 0; face < announced.Length; face++)
                    {
                        if (announced[face] || !builder.IsFaceReady(face)) continue;
                        announced[face] = true;
                        _pending.Enqueue(new FaceUpload(face, CopyFace(builder, face)));
                    }

                    _progress = (float)builder.Progress;

                    if (done)
                    {
                        sw.Stop();
                        FlaxEngine.Debug.Log($"[PlanetMapAtlas] 六面生成完成，{sw.ElapsedMilliseconds} ms，键 {identity.ToCacheKey()}");
                        return;
                    }
                }
            }
            catch (Exception e)
            {
                if (!token.IsCancellationRequested)
                    Fail($"{e.GetType().Name}: {e.Message}");
            }
            finally
            {
                grid?.Dispose();
            }
        }

        private static byte[] CopyFace(PlanetMapAtlasBuilder builder, int face)
        {
            // FaceRgba 返回的是生成器内部缓冲的视图，后台线程还要继续写，必须拷贝
            var span = builder.FaceRgba(face);
            if (span.Length == 0) return null;
            var copy = new byte[span.Length];
            span.CopyTo(copy);
            return copy;
        }

        private void Fail(string reason)
        {
            _failed = true;
            _status = reason;
            FlaxEngine.Debug.LogError("[PlanetMapAtlas] " + reason);
        }

        /// <summary>
        /// 按优先级找 DEM 目录；找不到时把搜过的路径整串返回，便于直接贴进日志。
        /// <para><b>为什么不能只拼 <see cref="Globals.ProjectFolder"/>：</b>编辑器里它是 Flax 工程目录
        /// （<c>&lt;repo&gt;/HundunWorld</c>），而打包后的 exe 在 <c>&lt;repo&gt;/HundunWorld/Output/Windows</c>，
        /// 此时 <c>ProjectFolder/Data/...</c> 指向 <c>Output/Windows/Data</c>——那里只有游戏数据，
        /// 不含体积巨大的 DEM 金字塔。旧实现因此只在编辑器里找得到，打包后地图整片空白。
        /// 所以这里同时用 <see cref="Globals.StartupFolder"/> / <see cref="AppContext.BaseDirectory"/>
        /// 作搜索根，并允许从每个根向上回溯若干层，命中仓库根的 <c>Data/GEBCO_2026/derived</c>。</para>
        /// <para>命中结果会缓存：地图反复打开时不必重复做上百次 <c>File.Exists</c>。</para>
        /// </summary>
        public static bool TryResolveDemDirectory(out string directory, out string searched)
        {
            lock (ResolveGate)
            {
                if (!string.IsNullOrEmpty(_resolvedDemDirectory) &&
                    File.Exists(Path.Combine(_resolvedDemDirectory, "manifest.json")))
                {
                    directory = _resolvedDemDirectory;
                    searched = directory;
                    return true;
                }

                var tried = new System.Text.StringBuilder();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (string root in EnumerateSearchRoots())
                {
                    string level = root;
                    for (int depth = 0; depth <= MaxParentSearchDepth && !string.IsNullOrEmpty(level); depth++)
                    {
                        foreach (string relative in CandidateRelativePaths)
                        {
                            string path;
                            try
                            {
                                path = Path.GetFullPath(Path.Combine(level, relative));
                            }
                            catch (Exception)
                            {
                                continue;
                            }

                            if (!seen.Add(path)) continue;
                            tried.Append(path).Append("; ");
                            if (File.Exists(Path.Combine(path, "manifest.json")))
                            {
                                _resolvedDemDirectory = path;
                                directory = path;
                                searched = tried.ToString();
                                return true;
                            }
                        }

                        level = Path.GetDirectoryName(level);
                    }
                }

                // 兜底：AppData 下的按机器安装路径（PlanetGlobeProbe 用的就是这个约定）
                // 同样从搜索根之外再查一次，覆盖"DEM 装在用户目录"的部署。
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string appPath = Path.Combine(appData, "HundunWorld", "dem");
                if (seen.Add(appPath))
                {
                    tried.Append(appPath).Append("; ");
                    if (File.Exists(Path.Combine(appPath, "manifest.json")))
                    {
                        _resolvedDemDirectory = appPath;
                        directory = appPath;
                        searched = tried.ToString();
                        return true;
                    }
                }

                directory = null;
                searched = tried.ToString();
                return false;
            }
        }

        /// <summary>本次搜索的根目录（去重、忽略空值）。</summary>
        private static IEnumerable<string> EnumerateSearchRoots()
        {
            var roots = new List<string>(3);
            AddRoot(roots, Globals.ProjectFolder);
            AddRoot(roots, Globals.StartupFolder);
            AddRoot(roots, AppContext.BaseDirectory);
            return roots;
        }

        private static void AddRoot(List<string> roots, string root)
        {
            if (string.IsNullOrEmpty(root)) return;
            foreach (string existing in roots)
                if (string.Equals(existing, root, StringComparison.OrdinalIgnoreCase)) return;
            roots.Add(root);
        }

        private readonly struct FaceUpload
        {
            public FaceUpload(int face, byte[] rgba)
            {
                Face = face;
                Rgba = rgba;
            }

            public int Face { get; }
            public byte[] Rgba { get; }
        }
    }
}
