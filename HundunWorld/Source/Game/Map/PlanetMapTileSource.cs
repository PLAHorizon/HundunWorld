using System;
using System.Collections.Concurrent;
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
    /// P4 瓦片的"算—存—传"调度：后台线程从磁盘缓存读或现算 → 主线程每帧最多上传 2 块。
    ///
    /// <para><b>与 <see cref="PlanetMapAtlasSource"/> 的差别：</b>L0 是"一次算六面"，
    /// 生命周期短；瓦片是"视图一直在动，请求一直来"。所以这里是一条常驻工作线程 +
    /// <see cref="BlockingCollection{T}"/> 队列，而不是一次性的 <c>Task</c>。</para>
    ///
    /// <para><b>为什么主线程每帧限 2 块：</b>单块 256² 的 SetPixels + UploadData 约 1–2 ms，
    /// 64 块一起上传就是 100 ms 的卡顿；而玩家对"地图边缘晚两帧出现"几乎无感。</para>
    ///
    /// <para><b>关于 DEM 精度的诚实说明：</b>本机 GEBCO 金字塔最细一级是 15″（≈460 m/格），
    /// 而 1 km 视野下 1 屏幕像素约 1 m——DEM 栅格<b>不可能</b>提供这种细节。
    /// 所以本类接受任意 <see cref="IHeightSource"/>：生产环境应传混合地形生成器（解析细节），
    /// DEM 只是"没有地形服务时也能出图"的兜底。默认按 32 MB 预算挑最细的一级 DEM
    /// （本机是 level 4，29 MB，7.4 km/格），明显优于 L0 用的 level 5。</para>
    /// </summary>
    public sealed class PlanetMapTileSource : IDisposable
    {
        /// <summary>DEM 整幅栅格的内存预算。超过它的一级不整幅载入（否则一次读 466 MB）。</summary>
        public const long DefaultDemRasterBudgetBytes = 32L * 1024 * 1024;

        /// <summary>每帧最多上传几块。</summary>
        public const int DefaultUploadsPerTick = 2;

        private readonly BlockingCollection<long> _requests = new BlockingCollection<long>();
        private readonly ConcurrentQueue<TileResult> _pending = new ConcurrentQueue<TileResult>();
        private readonly ConcurrentDictionary<long, byte> _state = new ConcurrentDictionary<long, byte>();

        private readonly IHeightSource _heights;
        private readonly MapAtlasIdentity _identity;
        private readonly string _cacheRoot;
        private readonly int _tilePixels;

        private readonly IDisposable _demOwner;     // DemGrid：DemLevelHeightSource 内部还引用它
        private readonly Task _worker;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();

        private PlanetMapTileTexture _textures;
        private volatile string _status = "未开始";
        private volatile bool _failed;
        private volatile int _readyCount;
        private bool _disposed;

        /// <param name="heights">高程源。生产传混合地形生成器；缺省 DEM 用 <see cref="CreateFromDem"/>。</param>
        /// <param name="demOwner">heights 内部依赖、需要与本对象同寿命的资源（例如 DemGrid）；可为 null。</param>
        public PlanetMapTileSource(IHeightSource heights, MapAtlasIdentity identity,
                                   int tilePixels = PlanetMapTileBuilder.DefaultTilePixels,
                                   string cacheRoot = null, IDisposable demOwner = null)
        {
            _heights = heights ?? throw new ArgumentNullException(nameof(heights));
            _identity = identity;
            _tilePixels = tilePixels;
            _cacheRoot = string.IsNullOrEmpty(cacheRoot)
                ? Path.Combine(Globals.ProjectFolder, "Saved", "planet-map-tiles")
                : cacheRoot;
            _demOwner = demOwner;
            _textures = new PlanetMapTileTexture(PlanetMapTileTexture.DefaultCapacity, tilePixels);

            _worker = Task.Factory.StartNew(Work, _cts.Token,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            _status = "瓦片服务已启动";
        }

        /// <summary>
        /// 缺省构造：低频走整幅 DEM 栅格（≤32 MB 预算内最细的一级），细节接
        /// <see cref="HybridHeightSource"/> 的带表/种子/闸门，由
        /// <see cref="PlanetMapHybridHeightSource"/> 按 texel 尺寸做带限。
        ///
        /// <para><b>为什么 L0 不用改：</b>带限适配器在 texel 跨距 +∞ 时把所有细节带滤掉，
        /// 输出与纯低频逐位相同。所以 <see cref="PlanetMapAtlasSource"/> 继续用原来的 DEM，
        /// Globe→Region 切换时地貌自然连续——不需要让两边共用一个对象。</para>
        ///
        /// <para>混合地形装配失败（口径不匹配/文件缺失）时降级为纯 DEM 并打日志，
        /// 地图仍能出图，只是深缩放细节回到旧行为。</para>
        /// </summary>
        public static PlanetMapTileSource CreateFromDem(uint terrainVersion = 1,
                                                        int tilePixels = PlanetMapTileBuilder.DefaultTilePixels)
        {
            if (!PlanetMapAtlasSource.TryResolveDemDirectory(out string demDir, out string searched))
                throw new FileNotFoundException("未找到 DEM 数据。已搜索：" + searched);

            if (PlanetHeightField.TryCreateFromDirectory(demDir, out var field, out string fieldWhy))
            {
                var manifest = field.Manifest;
                int coarseLevel = FinestLevelWithinBudget(manifest, DefaultDemRasterBudgetBytes);
                var low = DemLevelHeightSource.Load(field.Sampler.Grid, coarseLevel);
                var hybrid = field.Sampler.Hybrid;
                if (hybrid != null)
                {
                    var heights = PlanetMapHybridHeightSource.FromHybrid(low, hybrid);
                    var identity = MapAtlasIdentity.Create(manifest.ContentSeed, hybrid.TerrainVersion,
                                                           PlanetMapAtlasBuilder.DefaultFacePixels);

                    FlaxEngine.Debug.Log($"[PlanetMapTiles] 混合地形已接入：DEM level {coarseLevel}" +
                                         $"（{low.RasterBytes / (1024 * 1024)} MB），terrainVersion {hybrid.TerrainVersion}，" +
                                         $"键 {identity.ToCacheKey()}");
                    // PlanetHeightField 持有 grid/sampler，随瓦片源一起释放
                    return new PlanetMapTileSource(heights, identity, tilePixels, null, field);
                }
                field.Dispose();
            }
            else
            {
                FlaxEngine.Debug.LogWarning("[PlanetMapTiles] 混合地形装配失败，降级为纯 DEM：" + fieldWhy);
            }

            return CreateFromDemFallback(demDir, terrainVersion, tilePixels);
        }

        /// <summary>纯 DEM 兜底：不接细节层，行为与 P4 初版一致。</summary>
        private static PlanetMapTileSource CreateFromDemFallback(string demDir, uint terrainVersion, int tilePixels)
        {
            if (!DemManifest.TryLoad(demDir, out var manifest, out string error))
                throw new InvalidOperationException("DEM manifest 读取失败：" + error);

            int level = FinestLevelWithinBudget(manifest, DefaultDemRasterBudgetBytes);
            var grid = new DemGrid(manifest, level, PlanetMapAtlasBuilder.RecommendedDemCacheBlocks);
            var heights = DemLevelHeightSource.Load(grid, level);
            var identity = MapAtlasIdentity.Create(grid.ContentSeed, terrainVersion,
                                                   PlanetMapAtlasBuilder.DefaultFacePixels);

            FlaxEngine.Debug.Log($"[PlanetMapTiles] DEM level {level}（{heights.RasterBytes / (1024 * 1024)} MB），" +
                                 $"键 {identity.ToCacheKey()}");
            return new PlanetMapTileSource(heights, identity, tilePixels, null, grid);
        }

        /// <summary>在预算内挑格最细的一级 DEM：level 号越小越细。</summary>
        public static int FinestLevelWithinBudget(DemManifest manifest, long budgetBytes)
        {
            int best = int.MaxValue;
            foreach (var level in manifest.Levels)
                if (level.Bytes <= budgetBytes && level.Level < best) best = level.Level;

            if (best == int.MaxValue) best = DemLevelHeightSource.CoarsestLevel(manifest);
            return best;
        }

        public PlanetMapTileTexture Textures => _textures;

        /// <summary>实际喂给瓦片生成器的高程源（取证回执用它确认混合地形是否真的接上了）。</summary>
        public IHeightSource Heights => _heights;

        public MapAtlasIdentity Identity => _identity;

        public string Status => _status;

        public bool IsFailed => _failed;

        public int ReadyCount => _readyCount;

        public int PendingCount => _pending.Count;

        public int QueuedCount => _requests.Count;

        /// <summary>这块瓦片现在能不能画。</summary>
        public bool IsReady(long keyId) =>
            _state.TryGetValue(keyId, out byte s) && s == 2 && _textures.Contains(keyId);

        /// <summary>请求一批瓦片；已就绪/在途的会被去重。</summary>
        public void Request(System.Collections.Generic.IEnumerable<long> keyIds)
        {
            if (_disposed || _failed) return;

            foreach (long id in keyIds)
            {
                if (IsReady(id)) continue;

                if (_state.TryGetValue(id, out byte s))
                {
                    if (s == 0 || s == 1) continue;        // 排队中 / 计算中
                    // s == 2 但纹理已被 LRU 淘汰：重新排队
                    if (!_state.TryUpdate(id, 0, 2)) continue;
                }
                else if (!_state.TryAdd(id, 0))
                {
                    continue;
                }

                try { _requests.Add(id); }
                catch (InvalidOperationException) { break; }   // CompleteAdding 之后：正常退出路径
            }
        }

        /// <summary>
        /// 视图换了层级/移远了：把不再需要的瓦片从 GPU 池里赶出去。
        /// <para><b>只淘汰已就绪的：</b>排队中(s=0)/计算中(s=1) 的 key 若在这里被删掉状态，
        /// worker 完成后 <c>TryUpdate(id,2,1)</c> 会失败，于是纹理明明上传了却永远被判"不可用"，
        /// 下一帧又重新排队、反复上传。这类"看起来偶尔闪一下"的 bug 最难查，所以状态机在
        /// 生命周期完成前不许被淘汰。</para>
        /// </summary>
        public void RetainOnly(System.Collections.Generic.IEnumerable<long> keep)
        {
            if (_disposed) return;

            var keepSet = new System.Collections.Generic.HashSet<long>(keep);
            foreach (var pair in _state)
            {
                if (keepSet.Contains(pair.Key) || pair.Value != 2) continue;
                _textures.Evict(pair.Key);
                _state.TryRemove(pair.Key, out _);
            }
            _readyCount = _textures.ResidentCount;
        }

        /// <summary>主线程每帧调一次。</summary>
        public void Tick()
        {
            if (_disposed) return;

            int uploaded = 0;
            while (uploaded < DefaultUploadsPerTick && _pending.TryDequeue(out var result))
            {
                if (result.Rgba == null)
                {
                    _state.TryRemove(result.KeyId, out _);
                    continue;
                }

                if (_textures.Upload(result.KeyId, result.Rgba))
                {
                    _state.TryUpdate(result.KeyId, 2, 1);
                    uploaded++;
                }
                else
                {
                    _state.TryRemove(result.KeyId, out _);
                }
            }

            _readyCount = _textures.ResidentCount;
            if (uploaded > 0)
                _status = $"瓦片 {_readyCount}/{_textures.Capacity}（待上传 {_pending.Count}，队列 {_requests.Count}）";
        }

        private void Work()
        {
            var token = _cts.Token;
            try
            {
                var builder = new PlanetMapTileBuilder(_heights, _identity, _tilePixels);
                var cache = new PlanetMapTileCache(_cacheRoot, _identity, _tilePixels);
                var rgba = new byte[builder.TileBytes];

                foreach (long id in _requests.GetConsumingEnumerable(token))
                {
                    if (token.IsCancellationRequested) break;
                    _state.TryUpdate(id, 1, 0);

                    var key = RegionKey.FromId(id);
                    bool ok = cache.TryRead(key, rgba, out MapTileCacheReject reason);
                    if (!ok && reason == MapTileCacheReject.MissingFile)
                    {
                        builder.Build(key, rgba);
                        try { cache.Write(key, rgba); }
                        catch (IOException e)
                        {
                            // 缓存写不上不该让地图空白：值已经在内存里，直接交给主线程
                            FlaxEngine.Debug.LogWarning("[PlanetMapTiles] 缓存写入失败：" + e.Message);
                        }
                        ok = true;
                    }

                    if (!ok)
                    {
                        _state.TryRemove(id, out _);
                        continue;
                    }

                    var copy = new byte[rgba.Length];
                    Buffer.BlockCopy(rgba, 0, copy, 0, rgba.Length);
                    _pending.Enqueue(new TileResult(id, copy));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                _failed = true;
                _status = e.GetType().Name + ": " + e.Message;
                FlaxEngine.Debug.LogError("[PlanetMapTiles] worker 失败：" + _status);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _cts.Cancel();
            _requests.CompleteAdding();
            try { _worker.Wait(TimeSpan.FromSeconds(2)); }
            catch (AggregateException) { }

            while (_pending.TryDequeue(out _)) { }
            _requests.Dispose();
            _cts.Dispose();

            _textures?.Dispose();
            _textures = null;
            _demOwner?.Dispose();
        }

        private readonly struct TileResult
        {
            public readonly long KeyId;
            public readonly byte[] Rgba;

            public TileResult(long keyId, byte[] rgba)
            {
                KeyId = keyId;
                Rgba = rgba;
            }
        }
    }
}
