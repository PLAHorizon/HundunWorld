// PCG 插件 - 顶点文本点源（区域文档把街区/道路喂进图的那一格）
// 属于 FlaxEngine PCG 插件。

using System;
using System.Collections.Generic;
using System.Globalization;
using FlaxEngine;
using PCG.Execution;

namespace PCG.Nodes
{
    /// <summary>
    /// 从一段 <c>"x z; x z; …"</c> 文本写出点。文本通常来自场景文档的参数覆盖
    /// （服务端下发的街区/道路顶点），而不是设计师在画布上敲。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么不做成"八个槽位"</b>：<see cref="PCGPointListNode"/> 的槽位是给人在画布上拖数用的；
    /// 这里的顶点数量由 GM 的画布操作产生，几十到几百个，槽位表达不了。
    /// 而且这些值必须在客户端与服务端看到<b>同一份</b>，只能是数据，不能是手填。
    /// </para>
    /// <para>
    /// <b>单位</b>：文本里的坐标是"区域局部米"，而插件内部全部是厘米，
    /// 所以由 <c>Unit Scale Cm</c> 做一次换算（默认 100）。把它做成参数而不是写死，
    /// 是因为将来可能有人把米制换成别的单位，而那不该需要改代码。
    /// </para>
    /// <para>
    /// 解析是严格的：任何一段不是两个有限数就整体失败并给出可读错误——
    /// 静默跳过一个顶点会让街区少一条边，画面上表现为"房子缺一角"，很难查。
    /// </para>
    /// </remarks>
    public sealed class PCGTextPointsNode : PCGNodeBase
    {
        /// <summary>稳定的类型 id。</summary>
        public const string Id = "TextPoints";

        // 参数下标。顺序是存档格式的一部分，只允许追加。
        private const int PText = 0;
        private const int PUnitScale = 1;
        private const int PDensity = 2;
        private const int PSeedOffset = 3;
        private const int PHeightOffset = 4;

        /// <summary>本节点读取的参数个数。</summary>
        public const int ParameterCount = 5;

        /// <summary>一次最多产出多少个点（防止一段坏文本把执行推爆）。</summary>
        public const int MaxPoints = 4096;

        private readonly string _typeId;
        private readonly PCGNodeParameters _params;

        /// <summary>顶点文本（原样保留，供参数描述用）。</summary>
        public string Text = string.Empty;

        /// <summary>文本单位 → 厘米的倍率。</summary>
        public float UnitScaleCm = 100.0f;

        /// <summary>写进每个点的密度。</summary>
        public float Density = 1.0f;

        /// <summary>加在图的种子上，用来把两个文本点源分开。</summary>
        public int SeedOffset;

        /// <summary>产出点的世界 Y（厘米）。</summary>
        public float HeightOffset;

        /// <summary>按序列化参数创建节点。</summary>
        public PCGTextPointsNode(PCGNodeRegistry.PCGNodeSerializationData data)
        {
            _typeId = Id;
            _params = new PCGNodeParameters(data.Values, data.TypeId);

            Text = _params.Get(PText, string.Empty) ?? string.Empty;
            UnitScaleCm = _params.Get(PUnitScale, 100.0f);
            Density = Mathf.Saturate(_params.Get(PDensity, 1.0f));
            SeedOffset = _params.Get(PSeedOffset, 0);
            HeightOffset = _params.Get(PHeightOffset, 0.0f);
        }

        /// <inheritdoc />
        public override string TypeId => _typeId;

        /// <inheritdoc />
        public override string DisplayName => "文本点源";

        /// <inheritdoc />
        public override bool IsThreadSafe => true;

        /// <inheritdoc />
        public override PCGPinDefinition[] InputPins => Array.Empty<PCGPinDefinition>();

        /// <inheritdoc />
        public override PCGPinDefinition[] OutputPins => new[]
        {
            new PCGPinDefinition("Out", PCGPinDirection.Output,
                tooltip: "按文本顺序写出的点（可直接接“建样条”或“多边形筛选”的输入）。"),
        };

        /// <inheritdoc />
        public override string DescribeParameters() =>
            $"text {Text?.Length ?? 0} char(s), unit {UnitScaleCm:F0} cm, density {Density:F2}";

        /// <inheritdoc />
        public override PCGData OnExecute(PCGExecutionContext context, PCGData[] inputs)
        {
            LastError = null;

            if (!TryParse(Text, UnitScaleCm, HeightOffset, out var points, out string error))
            {
                LastError = error;
                return PCGData.Empty;
            }

            if (points.Count == 0)
            {
                LastError = "顶点文本是空的，没有产出任何点。";
                return PCGData.Empty;
            }

            var data = PCGData.Create(points.Count);

            for (int i = 0; i < points.Count; i++)
            {
                context.ThrowIfCancelled(i);

                var point = PCGPoint.Create(points[i], Density, unchecked(context.Seed + SeedOffset + i));
                point.UpdateBounds(new Vector3(25.0f, 25.0f, 25.0f));
                data.Points[i] = point;
            }

            return data;
        }

        /// <summary>把 <c>"x z; x z; …"</c> 解析成厘米坐标。空文本得到空结果，不是错误。</summary>
        public static bool TryParse(string text, float unitScaleCm, float height,
                                    out List<Vector3> points, out string error)
        {
            points = new List<Vector3>();
            error = null;

            if (string.IsNullOrWhiteSpace(text))
                return true;

            var segments = text.Split(';');

            for (int i = 0; i < segments.Length; i++)
            {
                string segment = segments[i].Trim();

                if (segment.Length == 0)
                    continue;

                var fields = segment.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);

                if (fields.Length < 2 ||
                    !float.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
                    !float.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float z) ||
                    !float.IsFinite(x) || !float.IsFinite(z))
                {
                    error = $"第 {i + 1} 段 '{segment}' 不是两个有限数（格式应为 \"x z\"）。";
                    points.Clear();
                    return false;
                }

                points.Add(new Vector3(x * unitScaleCm, height, z * unitScaleCm));

                if (points.Count >= MaxPoints)
                    break;
            }

            return true;
        }
    }
}
