using System;
using System.Collections.Generic;
using Horizon.Planet;

namespace HundunWorld.Game.Planet
{
    /// <summary>
    /// 地表散布的物种目录：id → 模型 + 间距 + 缩放 + 各群系密度。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>先用引擎内建图元（Cone/Sphere/Cube/Capsule）跑通。</b>仓库里没有植被模型资产，
    /// 硬等美术会把"群落可见"这件事无限期挂起；而这一层的判据不是"树好不好看"，
    /// 是"密度/群系/排除区改完，画面上能不能读出来"。模型换成真资产只改本表一处。
    /// </para>
    /// <para>
    /// 间距与上限是性能闸：一块 508 m patch 的候选点数是 (50800/间距)²，
    /// 间距 10 m 就是 2500 个起点，四个物种叠起来足够把一次 patch 重建推到几十毫秒。
    /// 所以每个物种都设 <c>MaxPointsPerPatch</c>，且密度只在"该群系"打开。
    /// </para>
    /// </remarks>
    public static class PlanetScatterCatalog
    {
        /// <summary>树：Cone，成林的主要视觉。</summary>
        public const int Tree = 1;

        /// <summary>灌木：Sphere。</summary>
        public const int Bush = 2;

        /// <summary>岩石：Cube。</summary>
        public const int Rock = 3;

        /// <summary>草簇：Capsule。</summary>
        public const int Grass = 4;

        /// <summary>针叶树：Cone（比阔叶更瘦更高）。</summary>
        public const int Conifer = 5;

        /// <summary>阔叶树：Sphere（比针叶更矮更宽）。</summary>
        public const int Broadleaf = 6;

        /// <summary>芦苇：Capsule（只长在水边）。</summary>
        public const int Reed = 7;

        /// <summary>碎石：Cube（小尺度的地面细节）。</summary>
        public const int Gravel = 8;

        private static ScatterSpecies[] _species;
        private static Dictionary<int, string> _models;
        private static Dictionary<int, float> _cullDistance;

        /// <summary>物种表（顺序即 Foliage 类型顺序，建好后不再改）。</summary>
        public static IReadOnlyList<ScatterSpecies> Species => _species ??= BuildSpecies();

        /// <summary>物种对应的内建模型名；不在表里返回空串。</summary>
        public static string ModelNameOf(int speciesId) =>
            (_models ??= BuildModels()).TryGetValue(speciesId, out string name) ? name : string.Empty;

        /// <summary>物种的视距（厘米）；0 表示沿用引擎默认。低矮物种远看没有意义，不该一直画。</summary>
        public static float CullDistanceOf(int speciesId) =>
            (_cullDistance ??= BuildCullDistances()).TryGetValue(speciesId, out float value) ? value : 0.0f;

        /// <summary>按 id 取物种（找不到返回 null）。</summary>
        public static ScatterSpecies Find(int speciesId)
        {
            var all = Species;

            for (int i = 0; i < all.Count; i++)
                if (all[i].Id == speciesId)
                    return all[i];

            return null;
        }

        private static ScatterSpecies[] BuildSpecies()
        {
            // 参数：id, 名字, 间距(cm), 横向缩放[min,max], 纵向缩放[min,max]
            var tree = new ScatterSpecies(Tree, "tree", 1500, 3.0, 7.0, 6.0, 11.0)
            {
                MaxSlope = 0.45,
                MaxElevationAboveSeaCm = 400_000,
                SinkCm = 40,
                ModelHeightCm = 900,
                MaxPointsPerPatch = 900,
            };
            tree.WithDensity(BiomeId.Forest, 0.90)
                .WithDensity(BiomeId.Grassland, 0.12)
                .WithDensity(BiomeId.Farmland, 0.06)
                .WithDensity(BiomeId.Hill, 0.25)
                .WithDensity(BiomeId.Mountain, 0.05);

            var bush = new ScatterSpecies(Bush, "bush", 1200, 1.5, 3.0, 1.0, 2.0)
            {
                MaxSlope = 0.70,
                MaxElevationAboveSeaCm = 350_000,
                SinkCm = 20,
                ModelHeightCm = 200,
                MaxPointsPerPatch = 700,
            };
            bush.WithDensity(BiomeId.Grassland, 0.55)
                .WithDensity(BiomeId.Forest, 0.35)
                .WithDensity(BiomeId.Farmland, 0.18)
                .WithDensity(BiomeId.Hill, 0.15)
                .WithDensity(BiomeId.Beach, 0.10);

            var rock = new ScatterSpecies(Rock, "rock", 2500, 1.0, 3.0, 0.6, 1.6)
            {
                MaxSlope = 1.20,
                MaxElevationAboveSeaCm = 500_000,
                SinkCm = 10,
                ModelHeightCm = 200,
                EmbedRatio = 0.30,
                MaxPointsPerPatch = 400,
            };
            rock.WithDensity(BiomeId.Rock, 1.00)
                .WithDensity(BiomeId.Mountain, 0.80)
                .WithDensity(BiomeId.Hill, 0.28)
                .WithDensity(BiomeId.Snow, 0.10);

            var grass = new ScatterSpecies(Grass, "grass", 1000, 0.3, 0.6, 0.3, 0.6)
            {
                MaxSlope = 0.90,
                MaxElevationAboveSeaCm = 300_000,
                SinkCm = 5,
                ModelHeightCm = 80,
                MaxPointsPerPatch = 1200,
            };
            grass.WithDensity(BiomeId.Grassland, 0.90)
                .WithDensity(BiomeId.Farmland, 0.50)
                .WithDensity(BiomeId.Forest, 0.20)
                .WithDensity(BiomeId.Hill, 0.20);

            var conifer = new ScatterSpecies(Conifer, "conifer", 1500, 3.0, 6.0, 8.0, 14.0)
            {
                MaxSlope = 0.50,
                MaxElevationAboveSeaCm = 450_000,
                SinkCm = 40,
                ModelHeightCm = 1200,
                MaxPointsPerPatch = 800,
            };
            conifer.WithDensity(BiomeId.Forest, 0.80)
                .WithDensity(BiomeId.Hill, 0.30)
                .WithDensity(BiomeId.Mountain, 0.12)
                .WithDensity(BiomeId.Snow, 0.15);

            var broadleaf = new ScatterSpecies(Broadleaf, "broadleaf", 1600, 4.0, 8.0, 6.0, 10.0)
            {
                MaxSlope = 0.42,
                MaxElevationAboveSeaCm = 320_000,
                SinkCm = 40,
                ModelHeightCm = 800,
                MaxPointsPerPatch = 700,
            };
            broadleaf.WithDensity(BiomeId.Forest, 0.70)
                .WithDensity(BiomeId.Farmland, 0.20)
                .WithDensity(BiomeId.Grassland, 0.06);

            var reed = new ScatterSpecies(Reed, "reed", 600, 0.4, 0.8, 1.5, 2.5)
            {
                MaxSlope = 0.50,
                MaxElevationAboveSeaCm = 160_000,
                SinkCm = 5,
                ModelHeightCm = 180,
                MaxPointsPerPatch = 1200,
            };
            reed.WithDensity(BiomeId.Beach, 0.70)
                .WithDensity(BiomeId.Farmland, 0.15)
                .WithDensity(BiomeId.Grassland, 0.05);

            var gravel = new ScatterSpecies(Gravel, "gravel", 900, 0.4, 1.2, 0.3, 0.8)
            {
                MaxSlope = 1.10,
                MaxElevationAboveSeaCm = 500_000,
                SinkCm = 4,
                ModelHeightCm = 60,
                EmbedRatio = 0.40,
                MaxPointsPerPatch = 900,
            };
            gravel.WithDensity(BiomeId.Rock, 0.60)
                .WithDensity(BiomeId.Hill, 0.35)
                .WithDensity(BiomeId.Beach, 0.40)
                .WithDensity(BiomeId.Mountain, 0.25);

            return new[] { tree, bush, rock, grass, conifer, broadleaf, reed, gravel };
        }

        private static Dictionary<int, string> BuildModels() => new Dictionary<int, string>
        {
            { Tree, "Cone" },
            { Bush, "Sphere" },
            { Rock, "Cube" },
            { Grass, "Capsule" },
            { Conifer, "Cone" },
            { Broadleaf, "Sphere" },
            { Reed, "Capsule" },
            { Gravel, "Cube" },
        };

        private static Dictionary<int, float> BuildCullDistances() => new Dictionary<int, float>
        {
            { Tree, 300_000.0f },
            { Bush, 120_000.0f },
            { Rock, 220_000.0f },
            { Grass, 60_000.0f },
            { Conifer, 300_000.0f },
            { Broadleaf, 280_000.0f },
            { Reed, 80_000.0f },
            { Gravel, 150_000.0f },
        };
    }
}
