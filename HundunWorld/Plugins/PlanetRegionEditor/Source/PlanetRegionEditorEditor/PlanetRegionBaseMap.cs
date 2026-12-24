using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using FlaxEngine;
using Horizon.Planet;
using Horizon.Planet.Dem;
using Horizon.Planet.Map;

namespace PlanetRegionEditorEditor
{
    /// <summary>
    /// 编辑器里的星球底图：从 DEM 生成六面 RGBA 底图并上传为 GPU 纹理。
    /// <para>只给编辑器窗口自己用（不依赖 Game 模块）：生成在后台线程跑，主线程每帧最多上传一面，
    /// 与游戏里的 <c>PlanetMapAtlasSource</c> 同一套 <see cref="PlanetMapAtlasBuilder"/> 口径，
    /// 所以编辑器里看到的底图和天下舆图里看到的是同一张图。</para>
    /// </summary>
    public sealed class PlanetRegionBaseMap : IDisposable
    {
        /// <summary>编辑器预览用面分辨率：256² 生成约 0.2~0.4 s，足够辨认大陆与海岸。</summary>
        public const int FacePixels = 256;

        private static readonly string[] CandidateRelativePaths =
        {
            "Data/GEBCO_2026/derived",
            "../Data/GEBCO_2026/derived",
            "../../Data/GEBCO_2026/derived",
            "Saved/dem",
            "Saved/GEBCO_2026/derived",
            "GEBCO_2026/derived",
            "dem",
        };

        private readonly GPUTexture[] _textures = new GPUTexture[CubeSphere.FaceCount];
        private readonly bool[] _ready = new bool[CubeSphere.FaceCount];
        private Color32[] _pixels;

        private Task<BuildResult> _task;
        private byte[][] _pendingFaces;
        private int _uploadIndex;
        private bool _started;
        private bool _disposed;

        public string Status { get; private set; } = "底图未开始";

        public bool IsComplete
        {
            get
            {
                for (int i = 0; i < _ready.Length; i++)
                    if (!_ready[i]) return false;
                return true;
            }
        }

        public int ReadyFaces
        {
            get
            {
                int count = 0;
                for (int i = 0; i < _ready.Length; i++)
                    if (_ready[i]) count++;
                return count;
            }
        }

        public GPUTexture GetFace(int face) =>
            face >= 0 && face < _ready.Length && _ready[face] ? _textures[face] : null;

        /// <summary>开始（或重新开始）生成。找不到 DEM 时返回 false，原因写在 <see cref="Status"/>。</summary>
        public bool Start(uint terrainVersion)
        {
            if (_disposed) return false;
            if (!TryResolveDemDirectory(out string demDir, out string searched))
            {
                Status = "未找到 DEM 数据（已搜：" + searched + "），底图用占位色";
                _started = false;
                return false;
            }

            _started = true;
            _pendingFaces = null;
            _uploadIndex = 0;
            Status = "底图生成中…";

            string dir = demDir;
            uint version = terrainVersion == 0 ? 1u : terrainVersion;
            _task = Task.Run(() => BuildFaces(dir, version));
            return true;
        }

        /// <summary>主线程每帧调用：把后台算好的面逐帧上传（每帧最多一面）。</summary>
        public void Tick()
        {
            if (_disposed || !_started) return;

            if (_pendingFaces == null)
            {
                if (_task == null || !_task.IsCompleted) return;

                var result = _task.Result;
                _task = null;

                if (result.Error != null)
                {
                    Status = "底图生成失败：" + result.Error;
                    _started = false;
                    return;
                }

                _pendingFaces = result.Faces;
                _uploadIndex = 0;
                Status = "底图上传中 0/" + CubeSphere.FaceCount;
            }

            if (_uploadIndex >= CubeSphere.FaceCount)
            {
                _pendingFaces = null;
                Status = "底图就绪";
                return;
            }

            if (UploadFace(_uploadIndex, _pendingFaces[_uploadIndex]))
            {
                _uploadIndex++;
                Status = _uploadIndex >= CubeSphere.FaceCount
                    ? "底图就绪"
                    : $"底图上传中 {_uploadIndex}/{CubeSphere.FaceCount}";
                if (_uploadIndex >= CubeSphere.FaceCount) _pendingFaces = null;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            for (int i = 0; i < _textures.Length; i++)
            {
                var texture = _textures[i];
                if (texture == null) continue;
                try
                {
                    texture.ReleaseGPU();
                    FlaxEngine.Object.Destroy(texture);
                }
                catch (Exception)
                {
                    // 编辑器关闭阶段释放失败没有可操作意义
                }
                _textures[i] = null;
                _ready[i] = false;
            }
        }

        // ── 后台生成 ─────────────────────────────────────────────────────

        private sealed class BuildResult
        {
            public byte[][] Faces;
            public string Error;
        }

        private static BuildResult BuildFaces(string demDir, uint terrainVersion)
        {
            DemGrid grid = null;
            try
            {
                if (!DemManifest.TryLoad(demDir, out var manifest, out string manifestError))
                    return new BuildResult { Error = "DEM manifest 读取失败：" + manifestError };

                int level = DemLevelHeightSource.CoarsestLevel(manifest);
                grid = new DemGrid(manifest, level, PlanetMapAtlasBuilder.RecommendedDemCacheBlocks);

                var heights = DemLevelHeightSource.Load(grid, level);
                var identity = MapAtlasIdentity.Create(grid.ContentSeed, terrainVersion, FacePixels);
                var builder = new PlanetMapAtlasBuilder(heights, identity);
                builder.BuildAll();

                var faces = new byte[CubeSphere.FaceCount][];
                for (int face = 0; face < CubeSphere.FaceCount; face++)
                {
                    var span = builder.FaceRgba(face);
                    if (span.Length == 0) continue;
                    var copy = new byte[span.Length];
                    span.CopyTo(copy);
                    faces[face] = copy;
                }
                return new BuildResult { Faces = faces };
            }
            catch (Exception e)
            {
                return new BuildResult { Error = e.GetType().Name + ": " + e.Message };
            }
            finally
            {
                grid?.Dispose();
            }
        }

        // ── 上传 ─────────────────────────────────────────────────────────

        private bool UploadFace(int face, byte[] rgba)
        {
            if (rgba == null || rgba.Length < FacePixels * FacePixels * 4) return false;

            if (_textures[face] == null)
            {
                // mipLevels 显式给 1：只传 mip0，避免采到未初始化层级
                var desc = GPUTextureDescription.New2D(FacePixels, FacePixels,
                    PixelFormat.R8G8B8A8_UNorm, GPUTextureFlags.ShaderResource, 1);
                var texture = new GPUTexture();
                if (texture.Init(ref desc))
                {
                    FlaxEngine.Debug.LogError($"[PlanetRegionEditor] 面 {face} 的 GPUTexture.Init 失败");
                    FlaxEngine.Object.Destroy(texture);
                    return false;
                }
                _textures[face] = texture;
            }

            if (_pixels == null) _pixels = new Color32[FacePixels * FacePixels];
            for (int i = 0; i < _pixels.Length; i++)
            {
                int o = i * 4;
                _pixels[i] = new Color32(rgba[o], rgba[o + 1], rgba[o + 2], rgba[o + 3]);
            }

            var data = new TextureData();
            try
            {
                if (data.Init(PixelFormat.R8G8B8A8_UNorm, FacePixels, FacePixels, 1, 1, 1))
                    return false;
                if (data.SetPixels(_pixels, 0, 0))
                    return false;
                if (_textures[face].UploadData(data, true))
                    return false;
            }
            finally
            {
                try { FlaxEngine.Object.Destroy(data); }
                catch (Exception) { }
            }

            _ready[face] = true;
            return true;
        }

        // ── DEM 目录定位 ─────────────────────────────────────────────────

        /// <summary>
        /// 从 Flax 工程目录向上回溯找 DEM（仓库根是 <c>Data/GEBCO_2026/derived</c>，
        /// 工程目录在 <c>&lt;repo&gt;/HundunWorld</c>，所以要往上一层找）。
        /// </summary>
        public static bool TryResolveDemDirectory(out string directory, out string searched)
        {
            var tried = new System.Text.StringBuilder();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string root = Globals.ProjectFolder;
            if (string.IsNullOrEmpty(root)) root = AppContext.BaseDirectory;

            string level = root;
            for (int depth = 0; depth <= 5 && !string.IsNullOrEmpty(level); depth++)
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
                        directory = path;
                        searched = tried.ToString();
                        return true;
                    }
                }
                level = Path.GetDirectoryName(level);
            }

            directory = null;
            searched = tried.ToString();
            return false;
        }
    }
}
