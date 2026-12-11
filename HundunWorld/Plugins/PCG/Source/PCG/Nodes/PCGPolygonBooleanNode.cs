// PCG 插件 - 多边形布尔节点
// 属于 FlaxEngine PCG 插件。见 docs/PCG_PLUGIN_DESIGN.md §5.1.42。

using System;
using System.Collections.Generic;
using PCG.Data;
using PCG.Execution;
using PCG.Graph;

namespace PCG.Nodes
{
    /// <summary>
    /// 两个简单多边形做并/交/差，然后按点级过滤语义只留下落在结果里的点。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 真正的几何运算在 <see cref="PCGPolygon.TryBoolean"/> 里（纯算术、离线可断言）；本节点只负责
    /// 把两个顶点串解析成多边形、执行一次布尔、再逐点问一句"在不在结果里"。
    /// </para>
    /// <para>
    /// <b>非法输入不静默透传</b>：顶点串写坏、顶点不足三个、自交或面积退化时，节点给出可读的
    /// <see cref="PCGNodeBase.LastError"/> 并返回空层。这与"多边形筛选器写坏了原样透传"刻意不同——
    /// 布尔运算的结果无法用"没筛"来近似，交出一个没算过的形状只会让下游长在错误的地方。
    /// </para>
    /// </remarks>
    public sealed class PCGPolygonBooleanNode : PCGNodeBase
    {
        /// <summary>稳定的类型 id。</summary>
        public const string Id = "PolygonBoolean";

        // 参数下标。顺序是存档格式的一部分，只能往后追加。
        private const int PPolygonA = 0;
        private const int PPolygonB = 1;
        private const int POp = 2;
        private const int PInvert = 3;

        /// <summary>本节点读取的参数个数。</summary>
        public const int ParameterCount = 4;

        /// <summary>没写 A 时用的默认多边形：原点旁一个 100×100 的正方形。</summary>
        public const string DefaultPolygonA = "0 0; 100 0; 100 100; 0 100";

        /// <summary>没写 B 时用的默认多边形：与 A 部分重叠的 100×100 正方形。</summary>
        public const string DefaultPolygonB = "50 50; 150 50; 150 150; 50 150";

        private readonly string _typeId;
        private readonly PCGNodeParameters _params;

        /// <summary>多边形 A 的顶点串（原样保留，供参数描述用）。</summary>
        public string PolygonA = DefaultPolygonA;

        /// <summary>多边形 B 的顶点串（原样保留，供参数描述用）。</summary>
        public string PolygonB = DefaultPolygonB;

        /// <summary>做哪一种布尔。</summary>
        public PCGPolygonBooleanOp Op = PCGPolygonBooleanOp.Union;

        /// <summary>置位时反过来：只留布尔结果以外的点。</summary>
        public bool Invert;

        /// <summary>布尔结果；配置有误时为 null。</summary>
        private readonly PCGPolygon _result;

        /// <summary>构造期算出来的配置错误；null 表示没问题。</summary>
        private readonly string _computeError;

        /// <summary>
        /// 参数槽位表。顺序与上面的 <c>P*</c> 常量一致，注册表与编辑器都以它为准。
        /// </summary>
        public static PCGNodeParameterInfo[] Parameters => new[]
        {
            new PCGNodeParameterInfo("Polygon A", PCGParameterType.String, DefaultPolygonA, null,
                "第一个多边形：分号分顶点，每个顶点写 X Z 两个数"),
            new PCGNodeParameterInfo("Polygon B", PCGParameterType.String, DefaultPolygonB, null,
                "第二个多边形：格式与 Polygon A 相同"),
            new PCGNodeParameterInfo("Op", PCGParameterType.Enum, (int)PCGPolygonBooleanOp.Union,
                new[] { "Union", "Intersection", "Difference" }, "并集 / 交集 / 差集（A − B）"),
            new PCGNodeParameterInfo("Invert", PCGParameterType.Bool, false, null,
                "反过来：保留布尔结果以外的点"),
        };

        /// <summary>按序列化参数创建节点。</summary>
        public PCGPolygonBooleanNode(PCGNodeRegistry.PCGNodeSerializationData data)
        {
            _typeId = Id;
            _params = new PCGNodeParameters(data.Values, data.TypeId);

            PolygonA = _params.Get(PPolygonA, DefaultPolygonA) ?? string.Empty;
            PolygonB = _params.Get(PPolygonB, DefaultPolygonB) ?? string.Empty;

            int op = _params.Get(POp, (int)PCGPolygonBooleanOp.Union);
            Op = (PCGPolygonBooleanOp)Math.Min(
                (int)PCGPolygonBooleanOp.Difference, Math.Max(0, op));

            Invert = _params.Get(PInvert, false);

            if (!PCGPolygon.TryParse(PolygonA, out var a, out string errorA))
            {
                _computeError = $"Polygon A 无法解析：{errorA}";
                return;
            }

            if (!PCGPolygon.TryParse(PolygonB, out var b, out string errorB))
            {
                _computeError = $"Polygon B 无法解析：{errorB}";
                return;
            }

            if (!PCGPolygon.TryBoolean(a, b, Op, out var result, out string error))
            {
                _computeError = error;
                return;
            }

            _result = result;
        }

        /// <inheritdoc />
        public override string TypeId => _typeId;

        /// <inheritdoc />
        public override string DisplayName => "Polygon Boolean";

        /// <summary>布尔在构造期算完，运行期只做逐点判定，可以并行。</summary>
        public override bool IsThreadSafe => true;

        /// <inheritdoc />
        public override PCGPinDefinition[] InputPins => new[]
        {
            new PCGPinDefinition("In", PCGPinDirection.Input, isRequired: true,
                tooltip: "Points to filter against the boolean result."),
        };

        /// <inheritdoc />
        public override PCGPinDefinition[] OutputPins => new[]
        {
            new PCGPinDefinition("Out", PCGPinDirection.Output,
                tooltip: "Points inside the boolean result (or outside it, when inverted)."),
        };

        /// <inheritdoc />
        public override string DescribeParameters() =>
            $"{Describe(PolygonA)} {Op} {Describe(PolygonB)}, invert={Invert}";

        /// <inheritdoc />
        public override PCGData OnExecute(PCGExecutionContext context, PCGData[] inputs)
        {
            LastError = null;

            var input = inputs != null && inputs.Length > 0 ? inputs[0] : null;
            if (input == null || input.Count == 0)
                return PCGData.Empty;

            if (_computeError != null || _result == null)
            {
                LastError = "Polygon Boolean cannot run: " + _computeError;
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

        /// <summary>顶点串的一句人话描述：解析不了就报长度，解析得了就报顶点数。</summary>
        private static string Describe(string vertices)
        {
            if (PCGPolygon.TryParse(vertices, out var polygon, out _))
                return $"{polygon.Count} vertex/vertices";

            return $"({vertices?.Length ?? 0} char(s), unparsed)";
        }
    }
}
