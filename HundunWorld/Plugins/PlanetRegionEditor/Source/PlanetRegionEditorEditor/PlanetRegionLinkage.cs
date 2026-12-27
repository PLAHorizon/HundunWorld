using System.Collections.Generic;
using Horizon.Planet.Map.Regions;

namespace PlanetRegionEditorEditor
{
    /// <summary>
    /// 曲线 ↔ 区域联动查询：基于 <see cref="MapRegionCatalog"/> 已公开的排列与映射接口，
    /// 不新增核心库 API（插件可独立替换，不依赖特定版本的 Horizon.Planet.dll）。
    /// </summary>
    internal static class PlanetRegionLinkage
    {
        /// <summary>
        /// 曲线两侧相邻的区域（生效曲线返回 1~2 个；悬空 / 过小未分割的曲线返回空）。
        /// </summary>
        public static List<MapRegion> GetCurveNeighborRegions(MapRegionCatalog catalog, int curveId)
        {
            var regions = new List<MapRegion>(2);
            if (catalog == null || curveId == 0) return regions;

            int curveIndex = -1;
            for (int i = 0; i < catalog.Curves.Count; i++)
            {
                if (catalog.Curves[i].Id != curveId) continue;
                curveIndex = i;
                break;
            }
            if (curveIndex < 0) return regions;

            var mapping = catalog.Result.ComponentToRegionId;
            foreach (int component in catalog.Arrangement.CurveNeighborComponents(curveIndex))
            {
                if (component <= 0 || component >= mapping.Length) continue;
                var region = catalog.FindRegion(mapping[component]);
                if (region != null && !regions.Contains(region)) regions.Add(region);
            }
            return regions;
        }
    }
}
