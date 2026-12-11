using System;
using System.Collections.Generic;
using FlaxEngine;
using Horizon.Planet;
using Horizon.Planet.Content;
using HundunWorld.Game.Planet;
using PCG.Execution;
using PCG.Graph;

namespace HundunWorld.Game.PCG
{
    /// <summary>
    /// 城市几何的<b>代码兜底</b>：没有 grammar 图时，按街区列表摆体块。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么要有兜底</b>：grammar 图是资产，图上少一个节点、版本对不上、模型路径失效，
    /// 都会让"GM 放了一座城"在画面上什么都不发生。代码路径只依赖内建 Cube 与街区列表，
    /// 能不能出东西只由数据决定。
    /// </para>
    /// <para>
    /// <b>两边必须认同一份街区</b>：街区来自 <see cref="RegionCityAdapter.BlocksOf"/>，
    /// 与散布排除区、grammar 图共用同一份；这里不重新切分。
    /// </para>
    /// <para>
    /// 整座城挂在一个容器 Actor 下：改一次就整体销毁重建（与散布"一块 patch 一个 Foliage"同理，
    /// 逐栋删会留下大量中间态）。
    /// </para>
    /// </remarks>
    public static class RegionCityRenderer
    {
        private static Actor _container;
        private static long _containerRegion;

        private static Model _cube;
        private static bool _modelFailed;

        /// <summary>当前摆出来的建筑数（诊断用）。</summary>
        public static int BuildingCount { get; private set; }

        /// <summary>把文档里的城市摆到地形上（代码兜底路径；有 grammar 的城市跳过）。</summary>
        public static void Apply(PlanetNearFieldDriver driver, PcgRegionDoc doc)
        {
            Clear();

            if (driver == null || doc?.Cities == null || doc.Cities.Length == 0)
                return;

            var terrain = driver.EngineTerrain;
            var parent = terrain != null ? (Actor)terrain : driver.Actor;

            if (parent == null)
                return;

            var cube = ResolveCube();

            if (cube == null)
                return;

            int built = 0;

            for (int c = 0; c < doc.Cities.Length; c++)
            {
                var city = doc.Cities[c];

                if (city == null || !string.IsNullOrEmpty(city.Grammar))
                    continue;   // 有图的城市交给 PCG 图层

                var blocks = RegionCityAdapter.BlocksOf(city);

                if (blocks.Count == 0)
                    continue;

                if (_container == null)
                {
                    _container = new EmptyActor
                    {
                        Name = "PCG_City_" + doc.RegionId,
                        Parent = parent,
                        LocalPosition = Vector3.Zero,
                    };

                    _containerRegion = doc.RegionId;
                }

                built += BuildCity(driver, city, blocks, cube);
            }

            BuildingCount = built;

            if (built > 0)
                Debug.Log($"[PCG/City] 区域 {doc.RegionId} 代码街区：{doc.Cities.Length} 座城、{built} 栋。");
        }

        /// <summary>清掉当前城市容器（换区/清空城市/会话结束时调）。</summary>
        public static void Clear()
        {
            if (_container != null)
                FlaxEngine.Object.Destroy(_container);

            _container = null;
            _containerRegion = 0;
            BuildingCount = 0;
        }

        private static int BuildCity(PlanetNearFieldDriver driver, CityPlan city,
                                     List<RegionVec2[]> blocks, Model cube)
        {
            int built = 0;
            string cityId = string.IsNullOrEmpty(city.Id) ? "city" : city.Id;

            for (int b = 0; b < blocks.Count; b++)
            {
                var block = blocks[b];

                if (block is not { Length: >= 3 })
                    continue;

                double minX = double.MaxValue, maxX = double.MinValue;
                double minZ = double.MaxValue, maxZ = double.MinValue;

                for (int i = 0; i < block.Length; i++)
                {
                    minX = Math.Min(minX, block[i].X);
                    maxX = Math.Max(maxX, block[i].X);
                    minZ = Math.Min(minZ, block[i].Z);
                    maxZ = Math.Max(maxZ, block[i].Z);
                }

                double width = maxX - minX;
                double depth = maxZ - minZ;

                if (width < 4.0 || depth < 4.0)
                    continue;

                // 体块退让：街区是地界，房子不贴着马路沿。
                double inset = Math.Min(width, depth) * 0.10;
                double footprintX = width - inset * 2.0;
                double footprintZ = depth - inset * 2.0;

                if (footprintX < 3.0 || footprintZ < 3.0)
                    continue;

                double heightM = 6.0 + RegionCityAdapter.Unit(cityId, b, 1) * 22.0;

                double east = (minX + maxX) * 0.5;
                double south = (minZ + maxZ) * 0.5;

                double yCm = GroundCm(driver, east, south);

                if (!double.IsFinite(yCm))
                    continue;

                var actor = new StaticModel
                {
                    Name = $"{cityId}_b{b}",
                    Model = cube,
                    Parent = _container,
                    LocalPosition = new Vector3((float)(east * 100.0),
                                                (float)(yCm + heightM * 50.0),
                                                (float)(south * 100.0)),
                    // 内建 Cube 是 1 m：缩放值就是米数。轻微旋转让轮廓不那么"豆腐块"。
                    LocalScale = new Vector3((float)footprintX, (float)heightM, (float)footprintZ),
                    LocalOrientation = Quaternion.RotationYawPitchRoll(
                        (float)(RegionCityAdapter.Unit(cityId, b, 2) * Math.PI * 0.5), 0.0f, 0.0f),
                };

                _ = actor;
                built++;
            }

            return built;
        }

        /// <summary>
        /// 该点地面高程（厘米，区域局部 Y），**含 GM 编辑覆盖层**。
        /// <para>不能用 <see cref="PlanetTerrain.ElevationCm"/>：那是编辑前的基础地形，
        /// 抬/压过的地面上摆出来的房子会整层悬空或埋进土里。</para>
        /// </summary>
        private static double GroundCm(PlanetNearFieldDriver driver, double eastM, double southM)
        {
            return driver.TryGetGroundElevationMCm(eastM, southM, out double elevationCm)
                ? elevationCm
                : 0.0;
        }

        private static Model ResolveCube()
        {
            if (_cube != null)
                return _cube;

            if (_modelFailed)
                return null;

            Guid id = PCGBuiltinModels.IdOf("Cube");
            _cube = PCGAssetLoading.Resolve<Model>(id);

            if (_cube == null)
            {
                _modelFailed = true;
                Debug.LogWarning("[PCG/City] 取不到内建 Cube，城市只会有语义没有体块。");
            }

            return _cube;
        }
    }
}
