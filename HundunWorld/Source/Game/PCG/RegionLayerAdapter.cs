using System;
using System.Collections.Generic;
using FlaxEngine;
using Horizon.Planet.Content;
using PCG.Graph;
using PCG.Runtime;

namespace HundunWorld.Game.PCG
{
    /// <summary>
    /// 把区域文档里的 <see cref="ContentLayer"/> 适配成 PCG 插件认的 <see cref="PCGSceneDoc"/>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>图不进区域文档</b>，所以这里只填 <c>Graph = GraphId</c>：导演会按名字去
    /// <c>Content/PCG/Graphs</c> 找图。版本不一致时由服务端白名单拦，客户端不另做一套。
    /// </para>
    /// <para>
    /// 面积单位：区域文档是米，Flax/PCG 是厘米，这里统一乘 100。坐标是区域切平面局部坐标，
    /// 导演/体积放在世界原点时与地形同坐标。
    /// </para>
    /// </remarks>
    public static class RegionLayerAdapter
    {
        /// <summary>图层 Actor 名前缀：与导演的区域局部 reconcile 约定一致。</summary>
        public static string Prefix(long regionId) => "r" + regionId + "_";

        /// <summary>构造只含本区图层的场景文档（已 Seal）。</summary>
        public static bool TryBuild(PcgRegionDoc region, out string json, out string error) =>
            TryBuild(region?.RegionId ?? 0, region?.Layers ?? Array.Empty<ContentLayer>(), out json, out error);

        /// <summary>
        /// 用一份显式的图层列表构场景文档：城市 grammar 派生出的图层与文档图层走同一条落地路径，
        /// 但派生结果不回写区域文档（否则同一块地会有两个真相）。
        /// </summary>
        public static bool TryBuild(long regionId, ContentLayer[] layers, out string json, out string error)
        {
            json = null;
            error = null;

            if (regionId == 0 || layers == null)
            {
                error = "区域或图层为空。";
                return false;
            }

            var doc = new PCGSceneDoc
            {
                Name = "region " + regionId,
                Revision = 1,
                Areas = Array.Empty<PCGSceneArea>(),
            };

            if (layers.Length > 0)
            {
                string prefix = Prefix(regionId);
                var areas = new List<PCGSceneArea>(layers.Length);

                for (int i = 0; i < layers.Length; i++)
                {
                    var layer = layers[i];
                    if (layer == null || string.IsNullOrEmpty(layer.GraphId))
                        continue;

                    areas.Add(new PCGSceneArea
                    {
                        Id = EnsurePrefix(layer.Id, prefix, i),
                        Enabled = true,
                        Graph = layer.GraphId,
                        Mode = "Runtime",
                        Position = Vector3.Zero,
                        Rotation = Vector3.Zero,
                        Scale = Vector3.One,
                        VolumeMin = ToCm(layer.BoundsMin),
                        VolumeMax = ToCm(layer.BoundsMax),
                        Seed = layer.Seed,
                        Parameters = ToParameters(layer.Params),
                    });
                }

                doc.Areas = areas.ToArray();
            }

            doc.Seal();
            json = PCGSceneDocJson.ToJson(doc);
            return true;
        }

        /// <summary>构造一份空文档（用于"这个区没有图层了"/换区时清掉旧区体积）。</summary>
        public static string BuildEmpty(long regionId, int revision)
        {
            var doc = new PCGSceneDoc
            {
                Name = "region " + regionId,
                Revision = revision,
                Areas = Array.Empty<PCGSceneArea>(),
            };

            doc.Seal();
            return PCGSceneDocJson.ToJson(doc);
        }

        private static string EnsurePrefix(string id, string prefix, int index)
        {
            string value = string.IsNullOrEmpty(id) ? "layer" + index : id;

            if (value.StartsWith(prefix, StringComparison.Ordinal))
                return value;

            // 区域文档允许作者写短名；进 PCG 之前统一加前缀，否则局部 reconcile 会认不出它。
            string combined = prefix + value;
            return combined.Length <= 64 ? combined : combined.Substring(0, 64);
        }

        private static Vector3 ToCm(RegionVec3 value) =>
            new Vector3(value.X * 100.0f, value.Y * 100.0f, value.Z * 100.0f);

        private static PCGSceneParam[] ToParameters(RegionParam[] parameters)
        {
            if (parameters == null || parameters.Length == 0)
                return Array.Empty<PCGSceneParam>();

            var result = new List<PCGSceneParam>(parameters.Length);

            for (int i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                if (parameter == null || string.IsNullOrEmpty(parameter.Name))
                    continue;

                result.Add(new PCGSceneParam
                {
                    Name = parameter.Name,
                    Kind = parameter.Kind,
                    Number = parameter.Number,
                    Vector = new Vector3(parameter.Vector.X, parameter.Vector.Y, parameter.Vector.Z),
                    Text = parameter.Text ?? string.Empty,
                });
            }

            return result.ToArray();
        }
    }
}
