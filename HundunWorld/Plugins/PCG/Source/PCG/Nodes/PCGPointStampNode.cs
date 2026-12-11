// PCG 插件 - 手工点印章节点
// 属于 FlaxEngine PCG 插件。见 docs/PCG_PLUGIN_DESIGN.md §5.1.51。

using System;
using System.Collections.Generic;
using FlaxEngine;
using PCG.Execution;
using PCG.Graph;

namespace PCG.Nodes
{
    /// <summary>
    /// 把宿主提供的手工印章输出成点；支持按标签过滤与统一缩放。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 印章是图的一等输入（默认来自 <c>PCGVolume.Stamps</c>），不是程序化产物：
    /// 重生成只清上一次的产物，印章原样留着，所以"在生成结果上手补几笔"是可持续的。
    /// </para>
    /// <para>
    /// <b>种子由 <see cref="PCGPointStamp.Id"/> 稳定派生</b>（FNV-1a）：同一个 id 每次重跑都得到同一个
    /// <c>Seed</c>，于是下游基于种子的随机朝向/缩放也不会每跑一次就跳一遍。
    /// </para>
    /// <para>
    /// 每个输出点带 <c>$StampId</c> 字符串列，让下游还能认回"这个点来自哪一笔手工"。
    /// </para>
    /// </remarks>
    public sealed class PCGPointStampNode : PCGNodeBase
    {
        /// <summary>稳定的类型 id。</summary>
        public const string Id = "PointStamp";

        // 参数下标。顺序是存档格式的一部分，只能往后追加。
        private const int PFilterTag = 0;
        private const int PScaleMultiplier = 1;
        private const int PMaxCount = 2;

        /// <summary>本节点读取的参数个数。</summary>
        public const int ParameterCount = 3;

        private readonly string _typeId;
        private readonly PCGNodeParameters _params;

        /// <summary>只保留这个标签的印章（大小写不敏感；空表示全部）。</summary>
        public string FilterTag = string.Empty;

        /// <summary>乘在印章缩放上的统一倍率。</summary>
        public float ScaleMultiplier = 1.0f;

        /// <summary>最多输出几笔；0 表示不设上限。</summary>
        public int MaxCount;

        /// <summary>
        /// 参数槽位表。顺序与上面的 <c>P*</c> 常量一致。
        /// </summary>
        public static PCGNodeParameterInfo[] Parameters => new[]
        {
            new PCGNodeParameterInfo("Filter Tag", PCGParameterType.String, string.Empty, null,
                "只保留带这个标签的印章，大小写不敏感；空表示全部"),
            new PCGNodeParameterInfo("Scale Multiplier", PCGParameterType.Float, 1.0f, null,
                "乘在印章缩放上的统一倍率"),
            new PCGNodeParameterInfo("Max Count", PCGParameterType.Int, 0, null,
                "最多输出几笔；0 表示不设上限"),
        };

        /// <summary>按序列化参数创建节点。</summary>
        public PCGPointStampNode(PCGNodeRegistry.PCGNodeSerializationData data)
        {
            _typeId = Id;
            _params = new PCGNodeParameters(data.Values, data.TypeId);

            FilterTag = _params.Get(PFilterTag, string.Empty) ?? string.Empty;
            ScaleMultiplier = Math.Max(0.0001f, _params.Get(PScaleMultiplier, 1.0f));
            MaxCount = Math.Max(0, _params.Get(PMaxCount, 0));
        }

        /// <inheritdoc />
        public override string TypeId => _typeId;

        /// <inheritdoc />
        public override string DisplayName => "Point Stamp";

        /// <summary>只读宿主提供的印章清单，可以并行。</summary>
        public override bool IsThreadSafe => true;

        /// <inheritdoc />
        public override PCGPinDefinition[] InputPins => Array.Empty<PCGPinDefinition>();

        /// <inheritdoc />
        public override PCGPinDefinition[] OutputPins => new[]
        {
            new PCGPinDefinition("Out", PCGPinDirection.Output,
                tooltip: "One point per manual stamp, carrying $StampId."),
        };

        /// <inheritdoc />
        public override string DescribeParameters() =>
            $"tag='{FilterTag}', scale={ScaleMultiplier:F2}, max={MaxCount}";

        /// <inheritdoc />
        public override PCGData OnExecute(PCGExecutionContext context, PCGData[] inputs)
        {
            LastError = null;

            var source = context.World?.PointStampSource;

            if (source == null)
            {
                LastError = "Point Stamp has no manual stamp source. The layer is empty.";
                return PCGData.Empty;
            }

            var selected = new List<PCGPointStamp>(source.Count);

            for (int i = 0; i < source.Count; i++)
            {
                if (MaxCount > 0 && selected.Count >= MaxCount)
                    break;

                var stamp = source[i];

                if (!string.IsNullOrEmpty(FilterTag) &&
                    !string.Equals(stamp.Tag, FilterTag, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                selected.Add(stamp);
            }

            if (selected.Count == 0)
                return PCGData.Empty;

            var result = PCGData.Create(selected.Count);
            var attributes = result.SharedAttributes;

            if (!attributes.Contains(PCGAttributeSet.StampIdName))
                attributes.DeclareAttributeUnsafe(PCGAttributeSet.StampIdName, PCGAttributeType.String);

            var stampIds = attributes.GetWritableStringArray(PCGAttributeSet.StampIdName);

            for (int i = 0; i < selected.Count; i++)
            {
                context.ThrowIfCancelled(i);

                var stamp = selected[i];
                var point = PCGPoint.Create(stamp.Position, 1.0f, SeedFromId(stamp.Id));

                point.Rotation = stamp.Rotation;
                point.Scale = new Float3(
                    stamp.Scale.X * ScaleMultiplier,
                    stamp.Scale.Y * ScaleMultiplier,
                    stamp.Scale.Z * ScaleMultiplier);

                point.UpdateBounds(new Vector3(50.0f, 50.0f, 50.0f));

                result.Points[i] = point;
                stampIds[i] = stamp.Id ?? string.Empty;
            }

            return result;
        }

        /// <summary>
        /// 由印章 id 稳定派生种子（FNV-1a 32 位）。
        /// </summary>
        /// <remarks>
        /// 纯函数、与图种子无关：同一个 id 在任何一次运行里都得到同一个数，
        /// 于是"重生成之后手工物件位置不变"这条承诺才有可断言的形式。
        /// </remarks>
        public static int SeedFromId(string id)
        {
            if (string.IsNullOrEmpty(id))
                return 0;

            uint hash = 2166136261u;

            for (int i = 0; i < id.Length; i++)
                hash = unchecked((hash ^ id[i]) * 16777619u);

            return unchecked((int)hash);
        }
    }
}
