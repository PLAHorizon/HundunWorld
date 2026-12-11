// PCG 插件 - 多边形偏移节点
// 属于 FlaxEngine PCG 插件。见 docs/PCG_PLUGIN_DESIGN.md §5.1.42。

using System;
using System.Collections.Generic;
using PCG.Data;
using PCG.Execution;
using PCG.Graph;

namespace PCG.Nodes
{
    /// <summary>
    /// 把一个简单多边形外扩或内缩，再按点级过滤语义只留下落在偏移后形状里的点。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 几何运算在 <see cref="PCGPolygon.TryOffset"/> 里（miter 连接、自交清理、缩穿判定都在那儿）；
    /// 本节点只解析顶点串、调用一次，然后逐点判定。正距离外扩、负距离内缩，单位与顶点串一致（米）。
    /// </para>
    /// <para>
    /// <b>过缩是合法结果</b>：内缩距离超过内切半径时，纯核算出空多边形并返回成功。本节点此时输出空层，
    /// 并给出一次可读的 <see cref="PCGNodeBase.LastError"/>，而不是把它当成"没筛"原样透传——
    /// 一块地缩没了就是没了，留下整层点只会让人以为偏移没生效。
    /// </para>
    /// </remarks>
    public sealed class PCGPolygonOffsetNode : PCGNodeBase
    {
        /// <summary>稳定的类型 id。</summary>
        public const string Id = "PolygonOffset";

        // 参数下标。顺序是存档格式的一部分，只能往后追加。
        private const int PPolygon = 0;
        private const int PDistance = 1;
        private const int PInvert = 2;

        /// <summary>本节点读取的参数个数。</summary>
        public const int ParameterCount = 3;

        /// <summary>没写顶点串时的默认值：原点旁一个 100×100 的正方形。</summary>
        public const string DefaultPolygon = "0 0; 100 0; 100 100; 0 100";

        private readonly string _typeId;
        private readonly PCGNodeParameters _params;

        /// <summary>顶点串（原样保留，供参数描述用）。</summary>
        public string Polygon = DefaultPolygon;

        /// <summary>偏移距离；正值为外扩、负值为内缩（米）。</summary>
        public float Distance;

        /// <summary>置位时反过来：只留偏移后形状以外的点。</summary>
        public bool Invert;

        /// <summary>偏移结果；配置有误时为 null。</summary>
        private readonly PCGPolygon _result;

        /// <summary>构造期算出来的配置错误；null 表示没问题。</summary>
        private readonly string _computeError;

        /// <summary>结果为空（合法的过缩）；运行期报一次可读原因。</summary>
        private readonly bool _degenerate;

        /// <summary>
        /// 参数槽位表。顺序与上面的 <c>P*</c> 常量一致。
        /// </summary>
        public static PCGNodeParameterInfo[] Parameters => new[]
        {
            new PCGNodeParameterInfo("Polygon", PCGParameterType.String, DefaultPolygon, null,
                "多边形：分号分顶点，每个顶点写 X Z 两个数"),
            new PCGNodeParameterInfo("Distance", PCGParameterType.Float, 0.0f, null,
                "偏移距离（米）：正值为外扩，负值为内缩"),
            new PCGNodeParameterInfo("Invert", PCGParameterType.Bool, false, null,
                "反过来：保留偏移后形状以外的点"),
        };

        /// <summary>按序列化参数创建节点。</summary>
        public PCGPolygonOffsetNode(PCGNodeRegistry.PCGNodeSerializationData data)
        {
            _typeId = Id;
            _params = new PCGNodeParameters(data.Values, data.TypeId);

            Polygon = _params.Get(PPolygon, DefaultPolygon) ?? string.Empty;
            Distance = _params.Get(PDistance, 0.0f);
            Invert = _params.Get(PInvert, false);

            if (!PCGPolygon.TryParse(Polygon, out var polygon, out string parseError))
            {
                _computeError = $"顶点串无法解析：{parseError}";
                return;
            }

            if (!PCGPolygon.TryOffset(polygon, Distance, out var result, out string error))
            {
                _computeError = error;
                return;
            }

            _result = result;
            _degenerate = !result.IsUsable;
        }

        /// <inheritdoc />
        public override string TypeId => _typeId;

        /// <inheritdoc />
        public override string DisplayName => "Polygon Offset";

        /// <summary>偏移在构造期算完，运行期只做逐点判定，可以并行。</summary>
        public override bool IsThreadSafe => true;

        /// <inheritdoc />
        public override PCGPinDefinition[] InputPins => new[]
        {
            new PCGPinDefinition("In", PCGPinDirection.Input, isRequired: true,
                tooltip: "Points to filter against the offset polygon."),
        };

        /// <inheritdoc />
        public override PCGPinDefinition[] OutputPins => new[]
        {
            new PCGPinDefinition("Out", PCGPinDirection.Output,
                tooltip: "Points inside the offset polygon (or outside it, when inverted)."),
        };

        /// <inheritdoc />
        public override string DescribeParameters() =>
            $"{CountOf(Polygon)} vertex/vertices, distance={Distance:F1}, invert={Invert}";

        /// <inheritdoc />
        public override PCGData OnExecute(PCGExecutionContext context, PCGData[] inputs)
        {
            LastError = null;

            var input = inputs != null && inputs.Length > 0 ? inputs[0] : null;
            if (input == null || input.Count == 0)
                return PCGData.Empty;

            if (_computeError != null || _result == null)
            {
                LastError = "Polygon Offset cannot run: " + _computeError;
                return PCGData.Empty;
            }

            if (_degenerate)
            {
                LastError = $"Polygon Offset produced an empty polygon: distance {Distance:F1} shrinks the " +
                            "shape past its inradius. No points are produced.";
                return PCGData.Empty;
            }

            var points = input.Points;
            var keep = new List<int>(points.Length);

            for (int i = 0; i < points.Length; i++)
            {
                context.ThrowIfCancelled(i);

                var position = points[i].Position;
                bool inside = _result.Contains(position.X, position.Z);

                if (inside != Invert)
                    keep.Add(i);
            }

            if (keep.Count == points.Length)
                return input.Clone();

            if (keep.Count == 0)
                return PCGData.Empty;

            return PCGData.Gather(input, keep.ToArray(), keep.Count);
        }

        /// <summary>顶点个数；解析不了时给 0。</summary>
        private static int CountOf(string vertices)
        {
            return PCGPolygon.TryParse(vertices, out var polygon, out _) ? polygon.Count : 0;
        }
    }
}
