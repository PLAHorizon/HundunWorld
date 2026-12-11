// PCG 插件 - 样条切分节点
// 属于 FlaxEngine PCG 插件。见 docs/PCG_PLUGIN_DESIGN.md §5.1.14。

using System;
using System.Collections.Generic;
using FlaxEngine;
using PCG.Data;
using PCG.Execution;
using PCG.Graph;

namespace PCG.Nodes
{
    /// <summary>
    /// 按距离或个数切分一条样条，把每个切分点作为独立点输出。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 切分本身在 <see cref="PCGSpline.TrySplitByDistance"/> / <see cref="PCGSpline.TrySplitByCount"/> 里
    /// （纯算术、离线可断言）。本节点负责解析控制点串、调用一次、再写三个属性列：
    /// <c>$SegmentIndex</c>（所在折线段，Int）、<c>$SegmentT</c>（段内参数，Float）、
    /// <c>$Distance</c>（从起点算起的累计弧长，Float）。
    /// </para>
    /// <para>
    /// 受现有数据类型限制，这一版输出的是**切分点**而不是多条子样条——下游仍可以拿这些点去建样条、
    /// 沿它们撒点，或者按 <c>$SegmentIndex</c> 分组。控制点串写作 <c>"x z; x z; …"</c>，
    /// 高度取 0（与多边形顶点串同一口径）。
    /// </para>
    /// </remarks>
    public sealed class PCGSplineSplitNode : PCGNodeBase
    {
        /// <summary>稳定的类型 id。</summary>
        public const string Id = "SplineSplit";

        // 参数下标。顺序是存档格式的一部分，只能往后追加。
        private const int PSpline = 0;
        private const int PMode = 1;
        private const int PSpacing = 2;
        private const int PCount = 3;
        private const int PIncludeEnds = 4;

        /// <summary>本节点读取的参数个数。</summary>
        public const int ParameterCount = 5;

        /// <summary>一次最多产出多少个切分点，防止一段坏参数把执行推爆。</summary>
        public const int MaxPoints = 100000;

        /// <summary>没写控制点串时的默认值：一条 100 米长的直线。</summary>
        public const string DefaultSpline = "0 0; 100 0";

        /// <summary>切分点由什么决定。</summary>
        public enum SplitMode
        {
            /// <summary>按固定弧长间距。</summary>
            Distance = 0,

            /// <summary>按切分点个数。</summary>
            Count = 1,
        }

        private readonly string _typeId;
        private readonly PCGNodeParameters _params;

        /// <summary>控制点串（原样保留，供参数描述用）。</summary>
        public string Spline = DefaultSpline;

        /// <summary>按间距还是按个数。</summary>
        public SplitMode Mode = SplitMode.Distance;

        /// <summary>间距模式下的弧长间隔（米）。</summary>
        public float Spacing = 10.0f;

        /// <summary>个数模式下的切分点个数。</summary>
        public int Count = 11;

        /// <summary>是否包含样条两端。</summary>
        public bool IncludeEnds = true;

        /// <summary>解析好的样条；控制点串写坏时为 null。</summary>
        private readonly PCGSpline _spline;

        /// <summary>控制点串的问题；null 表示没问题。</summary>
        private readonly string _parseError;

        /// <summary>
        /// 参数槽位表。顺序与上面的 <c>P*</c> 常量一致。
        /// </summary>
        public static PCGNodeParameterInfo[] Parameters => new[]
        {
            new PCGNodeParameterInfo("Spline", PCGParameterType.String, DefaultSpline, null,
                "控制点串：分号分顶点，每个顶点写 X Z 两个数，高度取 0"),
            new PCGNodeParameterInfo("Mode", PCGParameterType.Enum, (int)SplitMode.Distance,
                new[] { "Distance", "Count" }, "切分点由间距还是个数决定"),
            new PCGNodeParameterInfo("Spacing", PCGParameterType.Float, 10.0f, null,
                "间距模式下的弧长间隔（米）"),
            new PCGNodeParameterInfo("Count", PCGParameterType.Int, 11, null,
                "个数模式下的切分点个数"),
            new PCGNodeParameterInfo("Include Ends", PCGParameterType.Bool, true, null,
                "把样条两端也作为切分点"),
        };

        /// <summary>按序列化参数创建节点。</summary>
        public PCGSplineSplitNode(PCGNodeRegistry.PCGNodeSerializationData data)
        {
            _typeId = Id;
            _params = new PCGNodeParameters(data.Values, data.TypeId);

            Spline = _params.Get(PSpline, DefaultSpline) ?? string.Empty;

            int mode = _params.Get(PMode, (int)SplitMode.Distance);
            Mode = (SplitMode)Math.Min((int)SplitMode.Count, Math.Max(0, mode));

            Spacing = _params.Get(PSpacing, 10.0f);
            Count = _params.Get(PCount, 11);
            IncludeEnds = _params.Get(PIncludeEnds, true);

            if (PCGPolygon.TryParse(Spline, out var polygon, out string error))
            {
                var vertices = new Vector3[polygon.Count];

                for (int i = 0; i < vertices.Length; i++)
                {
                    var vertex = polygon.Vertices[i];
                    vertices[i] = new Vector3(vertex.X, 0.0f, vertex.Y);
                }

                _spline = new PCGSpline(vertices, false);
            }
            else
            {
                _parseError = error;
            }
        }

        /// <inheritdoc />
        public override string TypeId => _typeId;

        /// <inheritdoc />
        public override string DisplayName => "Spline Split";

        /// <summary>切分是纯算术、样条只读，可以并行。</summary>
        public override bool IsThreadSafe => true;

        /// <inheritdoc />
        public override PCGPinDefinition[] InputPins => Array.Empty<PCGPinDefinition>();

        /// <inheritdoc />
        public override PCGPinDefinition[] OutputPins => new[]
        {
            new PCGPinDefinition("Out", PCGPinDirection.Output,
                tooltip: "Split points, each carrying $SegmentIndex / $SegmentT / $Distance."),
        };

        /// <inheritdoc />
        public override string DescribeParameters()
        {
            string how = Mode == SplitMode.Distance ? $"spacing={Spacing:F1}" : $"count={Count}";
            return $"{how}, includeEnds={IncludeEnds}";
        }

        /// <inheritdoc />
        public override PCGData OnExecute(PCGExecutionContext context, PCGData[] inputs)
        {
            LastError = null;

            if (_spline == null)
            {
                LastError = $"Spline Split cannot read its control points: {_parseError}";
                return PCGData.Empty;
            }

            bool ok;
            List<PCGSplineSplitPoint> cuts;
            string error;

            if (Mode == SplitMode.Distance)
                ok = _spline.TrySplitByDistance(Spacing, IncludeEnds, out cuts, out error);
            else
                ok = _spline.TrySplitByCount(Count, IncludeEnds, out cuts, out error);

            if (!ok)
            {
                LastError = "Spline Split failed: " + error;
                return PCGData.Empty;
            }

            if (cuts == null || cuts.Count == 0)
            {
                LastError = "Spline Split produced no split points; check the spacing / count settings.";
                return PCGData.Empty;
            }

            if (cuts.Count > MaxPoints)
            {
                LastError = $"Spline Split stopped at its ceiling of {MaxPoints} points.";
                return PCGData.Empty;
            }

            var result = PCGData.Create(cuts.Count);
            var attributes = result.SharedAttributes;

            attributes.DeclareAttributeUnsafe(PCGAttributeSet.SegmentIndexName, PCGAttributeType.Int);
            attributes.DeclareAttributeUnsafe(PCGAttributeSet.SegmentTName, PCGAttributeType.Float);
            attributes.DeclareAttributeUnsafe(PCGAttributeSet.DistanceName, PCGAttributeType.Float);

            var segmentIndex = attributes.GetWritableIntArray(PCGAttributeSet.SegmentIndexName);
            var segmentT = attributes.GetWritableFloatArray(PCGAttributeSet.SegmentTName);
            var distance = attributes.GetWritableFloatArray(PCGAttributeSet.DistanceName);

            for (int i = 0; i < cuts.Count; i++)
            {
                context.ThrowIfCancelled(i);

                var cut = cuts[i];
                var point = PCGPoint.Create(cut.Position, 1.0f, i);
                point.UpdateBounds(new Vector3(50.0f, 50.0f, 50.0f));

                result.Points[i] = point;
                segmentIndex[i] = cut.SegmentIndex;
                segmentT[i] = cut.SegmentT;
                distance[i] = cut.Distance;
            }

            return result;
        }
    }
}
