using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using FlaxEngine;
using Horizon.Planet;
using Horizon.Planet.Dem;
using Horizon.Planet.Map;

namespace HundunWorld.Game.Map
{
    /// <summary>
    /// P6：给 NarrativePro 的 <c>MapTileBakeJob</c> 安装"采样栅格化"实现。
    ///
    /// <para><b>为什么用反射而不是直接引用：</b><c>MapTileBakeJob</c> 在
    /// <c>NarrativeProEditor.CSharp</c>（编辑器专用装配）里，而 Game 工程只引用运行期插件；
    /// 反过来插件也不能引用 Horizon.Planet（它的编辑器源在整工程构建链里解析不到该程序集）。
    /// 于是在两边都零编译期依赖的接缝上放一个静态委托：插件发号施令，本类提供 P4 实现。</para>
    ///
    /// <para><b>为什么烘焙器还要保留旧相机路径：</b>本安装失败（比如打包版没有编辑器装配）时
    /// 烘焙器会自动退回正交相机，旧 <c>MapWidth</c> 平面场景行为不变——这是 P6 的硬判据。</para>
    /// </summary>
    public static class PlanetMapRasterBakeHook
    {
        private const string JobTypeName = "NarrativePro.Editor.Navigation.MapTileBakeJob";
        private const string FieldName = "RasterizeTile";

        private static readonly object Gate = new object();
        private static readonly Dictionary<int, PlanetMapTileBuilder> Builders =
            new Dictionary<int, PlanetMapTileBuilder>();

        private static DemGrid _grid;
        private static IHeightSource _heights;
        private static MapAtlasIdentity _identity;

        /// <summary>
        /// 安装委托。由插件的「烘焙地图瓦片」菜单在启动烘焙前通过反射调用。
        /// 返回 false 表示没找到编辑器装配，烘焙器会走旧路径。
        /// </summary>
        public static bool Install()
        {
            Assembly editorAssembly = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.GetType(JobTypeName, false) != null)
                {
                    editorAssembly = asm;
                    break;
                }
            }

            if (editorAssembly == null)
            {
                Debug.LogWarning("[PlanetMapRasterBake] 未加载 NarrativeProEditor.CSharp，烘焙退回正交相机");
                return false;
            }

            var field = editorAssembly.GetType(JobTypeName)?.GetField(FieldName,
                BindingFlags.Public | BindingFlags.Static);
            if (field == null)
            {
                Debug.LogWarning("[PlanetMapRasterBake] MapTileBakeJob." + FieldName + " 不存在，退回正交相机");
                return false;
            }

            var method = typeof(PlanetMapRasterBakeHook).GetMethod(nameof(Rasterize),
                BindingFlags.NonPublic | BindingFlags.Static);
            field.SetValue(null, Delegate.CreateDelegate(field.FieldType, method));

            Debug.Log("[PlanetMapRasterBake] 采样栅格化已安装（PlanetMapTileBuilder）");
            return true;
        }

        /// <summary>签名必须与插件侧 <c>MapTileBakeJob.TileRasterizer</c> 完全一致（反射绑定）。</summary>
        private static byte[] Rasterize(int face, int level, int x, int y, int pixels)
        {
            PlanetMapTileBuilder builder;
            lock (Gate)
            {
                if (!EnsureSources()) return null;
                if (!Builders.TryGetValue(pixels, out builder))
                {
                    builder = new PlanetMapTileBuilder(_heights, _identity, pixels);
                    Builders[pixels] = builder;
                }

                // builder 复用内部 apron 缓冲，一次只服务一块；烘焙器本身就是串行 Tick
                return builder.Build(new RegionKey(face, level, x, y));
            }
        }

        private static bool EnsureSources()
        {
            if (_heights != null) return true;

            if (!PlanetMapAtlasSource.TryResolveDemDirectory(out string demDir, out string searched))
            {
                Debug.LogError("[PlanetMapRasterBake] 未找到 DEM：" + searched);
                return false;
            }
            if (!DemManifest.TryLoad(demDir, out var manifest, out string error))
            {
                Debug.LogError("[PlanetMapRasterBake] manifest 读取失败：" + error);
                return false;
            }

            int demLevel = PlanetMapTileSource.FinestLevelWithinBudget(
                manifest, PlanetMapTileSource.DefaultDemRasterBudgetBytes);

            try
            {
                _grid = new DemGrid(manifest, demLevel, PlanetMapAtlasBuilder.RecommendedDemCacheBlocks);
                _heights = DemLevelHeightSource.Load(_grid, demLevel);
                _identity = MapAtlasIdentity.Create(_grid.ContentSeed, 1u,
                                                    PlanetMapAtlasBuilder.DefaultFacePixels);
                Debug.Log($"[PlanetMapRasterBake] DEM level {demLevel}，身份 {_identity.ToCacheKey()}");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError("[PlanetMapRasterBake] 装配失败：" + e.Message);
                _grid?.Dispose();
                _grid = null;
                _heights = null;
                return false;
            }
        }
    }
}
