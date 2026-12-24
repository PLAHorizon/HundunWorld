using System;
using System.IO;
using FlaxEngine;
using Horizon.Planet;
using Horizon.Planet.Map.Regions;
using HundunWorld.Game.Navigation;
using HundunWorld.Game.Network;
using HundunWorld.Game.Planet;

namespace HundunWorld.Game.Map
{
    /// <summary>
    /// 客户端地图区域服务：读取 <c>Data/PlanetMap/regions.json</c>（星球地图区域编辑器保存的同一份文件），
    /// 提供"方向 → 区域 / 区域名 / 标识"的查询。
    ///
    /// <para>小地图下方位置信息、天下舆图的当前区域名、区域边界/名称/标识叠加层都走这里。
    /// 文件被编辑器改动后约 1 秒内自动热重载（PIE 里改完曲线/名字不用重启）。</para>
    /// </summary>
    public static class PlanetMapRegionService
    {
        /// <summary>检查内容文件是否变化的间隔（秒）。</summary>
        private const double ReloadIntervalSeconds = 1.0;

        private static readonly object Gate = new object();

        private static MapRegionCatalog _catalog;
        private static string _loadedPath;
        private static DateTime _loadedWriteUtc;
        private static long _loadedLength = -1;
        private static double _nextCheckTime;

        /// <summary>当前区域目录（文件不存在或解析失败时为 null，调用方自行兜底）。</summary>
        public static MapRegionCatalog Catalog
        {
            get
            {
                EnsureLoaded();
                return _catalog;
            }
        }

        /// <summary>内容文件绝对路径（工程目录 + Data/PlanetMap/regions.json）。</summary>
        public static string DocumentPath
        {
            get
            {
                string root = Globals.ProjectFolder;
                if (string.IsNullOrEmpty(root)) root = AppContext.BaseDirectory;
                return Path.GetFullPath(Path.Combine(root, MapRegionCatalog.DefaultRelativePath));
            }
        }

        /// <summary>强制重新读取内容文件（编辑器里点"重新载入"或调试用）。</summary>
        public static void ForceReload()
        {
            _nextCheckTime = 0;
            EnsureLoaded();
        }

        private static void EnsureLoaded()
        {
            double now = Time.UnscaledGameTime;
            if (now < _nextCheckTime) return;

            lock (Gate)
            {
                if (now < _nextCheckTime) return;
                _nextCheckTime = now + ReloadIntervalSeconds;

                try
                {
                    string path = DocumentPath;
                    if (!File.Exists(path))
                    {
                        if (_catalog != null || _loadedPath != null)
                        {
                            _catalog = null;
                            _loadedPath = null;
                            _loadedWriteUtc = default;
                            _loadedLength = -1;
                            Debug.Log("[PlanetMapRegion] 区域内容文件不存在，已清空区域目录：" + path);
                        }
                        return;
                    }

                    var info = new FileInfo(path);
                    DateTime writeUtc = info.LastWriteTimeUtc;
                    long length = info.Length;
                    if (_catalog != null && _loadedPath == path && _loadedWriteUtc == writeUtc && _loadedLength == length)
                        return;

                    if (MapRegionCatalog.TryLoadFromFile(path, out var catalog, out string error))
                    {
                        _catalog = catalog;
                        _loadedPath = path;
                        _loadedWriteUtc = writeUtc;
                        _loadedLength = length;
                        Debug.Log($"[PlanetMapRegion] 已载入区域内容：{path}（区域 {catalog.Regions.Count} / 曲线 {catalog.Curves.Count}）");
                    }
                    else
                    {
                        Debug.LogWarning("[PlanetMapRegion] 区域内容读取失败：" + error);
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[PlanetMapRegion] 区域内容检查异常：" + e.GetType().Name + ": " + e.Message);
                }
            }
        }

        // ── 查询 ─────────────────────────────────────────────────────────

        /// <summary>方向 → 所在区域（精确归属：曲线侧向签名匹配）。</summary>
        public static bool TryGetRegion(in PlanetVector3 direction, out MapRegion region)
        {
            region = null;
            var catalog = Catalog;
            if (catalog == null) return false;
            region = catalog.FindRegionAt(direction);
            return region != null;
        }

        /// <summary>方向 → 区域显示名（小地图下方位置信息直接用这个）。</summary>
        public static bool TryGetRegionName(in PlanetVector3 direction, out string name)
        {
            name = "";
            var catalog = Catalog;
            if (catalog == null) return false;
            return catalog.TryResolveRegionName(direction, out name);
        }

        /// <summary>玩家当前位置所在区域。</summary>
        public static bool TryGetCurrentRegion(out MapRegion region)
        {
            region = null;
            return TryGetPlayerDirection(out var direction) && TryGetRegion(direction, out region);
        }

        /// <summary>玩家当前位置的区域显示名（小地图位置信息主来源）。</summary>
        public static bool TryGetCurrentRegionName(out string name)
        {
            name = "";
            return TryGetPlayerDirection(out var direction) && TryGetRegionName(direction, out name);
        }

        // ── 球面方向 → 局部世界 / 舆图归一化坐标 ─────────────────────────

        /// <summary>
        /// 球面单位方向 → 当前区域帧的局部世界坐标（X=东 / Y=上 / Z=南，厘米）。
        /// 编辑器里的区域/标识都以经纬度（球面方向）保存，显示到局部世界或舆图前要经过这一步。
        /// </summary>
        public static bool TryProjectDirectionToWorld(in PlanetVector3 direction, out Vector3 world)
        {
            world = Vector3.Zero;
            if (!PluginNavigationBridge.TryGetLocalRegionFrame(out var frame)) return false;

            var local = frame.LocalFromGlobalCm(direction * frame.RadiusCm);
            if (!double.IsFinite(local.X) || !double.IsFinite(local.Z)) return false;

            world = new Vector3((float)local.X, (float)local.Y, (float)local.Z);
            return true;
        }

        /// <summary>
        /// 球面单位方向 → 舆图（Ink 平面图）归一化坐标 [0,1]（左上原点，X 向东、Y 向南），
        /// 与地形瓦片/导航 POI 共用同一条「区域局部厘米 → 归一化」投影链。
        /// </summary>
        public static bool TryProjectDirectionToWorldMapNormalized(in PlanetVector3 direction,
            out Float2 normalized, out Vector3 world)
        {
            normalized = Float2.Zero;
            world = Vector3.Zero;

            if (!PluginNavigationBridge.TryGetLocalRegionFrame(out var frame)) return false;
            if (!PluginNavigationBridge.TryGetMapProjection(out var origin, out float width)) return false;
            return TryProjectDirection(in frame, origin, width, direction, out normalized, out world);
        }

        /// <summary>
        /// 同上，但由调用方复用已取好的区域帧与地图投影参数（逐帧绘制曲线/批量投影标识时避免逐点重复查找）。
        /// </summary>
        public static bool TryProjectDirection(in RegionFrame frame, in Float2 origin, float mapWidth,
            in PlanetVector3 direction, out Float2 normalized, out Vector3 world)
        {
            normalized = Float2.Zero;
            world = Vector3.Zero;
            if (mapWidth <= 0f) return false;

            var local = frame.LocalFromGlobalCm(direction * frame.RadiusCm);
            if (!double.IsFinite(local.X) || !double.IsFinite(local.Z)) return false;

            normalized = new Float2(
                ((float)local.X - origin.X) / mapWidth + 0.5f,
                ((float)local.Z - origin.Y) / mapWidth + 0.5f);
            if (!float.IsFinite(normalized.X) || !float.IsFinite(normalized.Y)) return false;

            world = new Vector3((float)local.X, (float)local.Y, (float)local.Z);
            return true;
        }

        /// <summary>
        /// Flax 局部坐标（X=东/Y=上/Z=南，厘米）→ 球面单位方向。
        /// 优先用服务端权威归属；未就绪时退回场景里的星球驱动（世界坐标基本来就是它的区域帧），
        /// 两者都没有才放弃——不猜位置。
        /// </summary>
        public static bool TryGetPlayerDirection(out PlanetVector3 direction)
        {
            direction = default;

            long regionId = PlanetRegionWatches.OwnerRegionId;
            if (regionId <= 0) regionId = PlanetMapStateClientService.Instance.CurrentFogRegionId;
            if (regionId > 0 && PluginNavigationBridge.TryGetPlayerPose(out var pose, out _))
            {
                try
                {
                    var frame = RegionFrame.Build(RegionKey.FromId(regionId));
                    var global = frame.GlobalFromLocalCm(new PlanetVector3(pose.X, pose.Y, pose.Z));
                    double len = global.Length;
                    if (len > 0 && double.IsFinite(len))
                    {
                        direction = global / len;
                        return true;
                    }
                }
                catch (ArgumentOutOfRangeException)
                {
                    // 拿到的不是合法区域号：继续走场景驱动兜底。
                }
            }

            var shell = Level.FindScript<PlanetShellDriver>();
            if (shell != null && shell.TryGetPlayerDirection(out direction)) return true;

            var nearField = Level.FindScript<PlanetNearFieldDriver>();
            if (nearField != null && nearField.TryGetPlayerDirection(out direction)) return true;

            return false;
        }
    }
}
