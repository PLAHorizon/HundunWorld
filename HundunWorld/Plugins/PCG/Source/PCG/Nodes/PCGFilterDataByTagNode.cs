// PCG 插件 - 按标签过滤节点
// 属于 FlaxEngine PCG 插件。见 docs/PCG_PLUGIN_DESIGN.md §5.1.48。

using System;
using PCG.Execution;
using PCG.Graph;

namespace PCG.Nodes
{
    /// <summary>
    /// 按整层数据标签决定这一层通过还是丢弃。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 与逐点过滤器不同：标签是**整层**属性，所以这里只有两种结果——整层原样通过，或整层变成空层。
    /// <c>Include</c> 留"带这个标签的层"，<c>Exclude</c> 丢掉它们。
    /// </para>
    /// <para>
    /// 标签比较大小写不敏感；过滤标签为空时不做任何筛选（原样通过），因为"没填过滤条件"
    /// 不该被读成"过滤一个空标签"。
    /// </para>
    /// </remarks>
    public sealed class PCGFilterDataByTagNode : PCGNodeBase
    {
        /// <summary>稳定的类型 id。</summary>
        public const string Id = "FilterDataByTag";

        // 参数下标。顺序是存档格式的一部分，只能往后追加。
        private const int PTag = 0;
        private const int PMode = 1;

        /// <summary>本节点读取的参数个数。</summary>
        public const int ParameterCount = 2;

        /// <summary>通过还是丢弃。</summary>
        public enum FilterMode
        {
            /// <summary>只留下带这个标签的层。</summary>
            Include = 0,

            /// <summary>丢掉带这个标签的层。</summary>
            Exclude = 1,
        }

        private readonly string _typeId;
        private readonly PCGNodeParameters _params;

        /// <summary>要匹配的标签。</summary>
        public string Tag = string.Empty;

        /// <summary>匹配时通过还是丢弃。</summary>
        public FilterMode Mode = FilterMode.Include;

        /// <summary>
        /// 参数槽位表。顺序与上面的 <c>P*</c> 常量一致。
        /// </summary>
        public static PCGNodeParameterInfo[] Parameters => new[]
        {
            new PCGNodeParameterInfo("Tag", PCGParameterType.String, string.Empty, null,
                "整层标签，大小写不敏感；留空表示不筛选"),
            new PCGNodeParameterInfo("Mode", PCGParameterType.Enum, (int)FilterMode.Include,
                new[] { "Include", "Exclude" }, "保留带这个标签的层，或丢掉它们"),
        };

        /// <summary>按序列化参数创建节点。</summary>
        public PCGFilterDataByTagNode(PCGNodeRegistry.PCGNodeSerializationData data)
        {
            _typeId = Id;
            _params = new PCGNodeParameters(data.Values, data.TypeId);

            Tag = _params.Get(PTag, string.Empty) ?? string.Empty;

            int mode = _params.Get(PMode, (int)FilterMode.Include);
            Mode = (FilterMode)Math.Min((int)FilterMode.Exclude, Math.Max(0, mode));
        }

        /// <inheritdoc />
        public override string TypeId => _typeId;

        /// <inheritdoc />
        public override string DisplayName => "Filter Data By Tag";

        /// <summary>只读整层标签，可以并行。</summary>
        public override bool IsThreadSafe => true;

        /// <inheritdoc />
        public override PCGPinDefinition[] InputPins => new[]
        {
            new PCGPinDefinition("In", PCGPinDirection.Input, isRequired: true,
                tooltip: "The layer to test against the tag."),
        };

        /// <inheritdoc />
        public override PCGPinDefinition[] OutputPins => new[]
        {
            new PCGPinDefinition("Out", PCGPinDirection.Output,
                tooltip: "The whole layer when it matches, otherwise an empty layer."),
        };

        /// <inheritdoc />
        public override string DescribeParameters() => $"{Mode} '{Tag}'";

        /// <inheritdoc />
        public override PCGData OnExecute(PCGExecutionContext context, PCGData[] inputs)
        {
            LastError = null;

            var input = inputs != null && inputs.Length > 0 ? inputs[0] : null;
            if (input == null)
                return PCGData.Empty;

            // 空过滤标签 = 不筛选，而不是"匹配空字符串"。
            if (string.IsNullOrWhiteSpace(Tag))
                return input.Clone();

            bool has = HasTag(input.Tags, Tag);
            bool pass = Mode == FilterMode.Include ? has : !has;

            return pass ? input.Clone() : PCGData.Empty;
        }

        /// <summary>这一层的标签里是否有匹配项（大小写不敏感）。</summary>
        public static bool HasTag(string[] tags, string tag)
        {
            if (tags == null || string.IsNullOrEmpty(tag))
                return false;

            for (int i = 0; i < tags.Length; i++)
            {
                if (string.Equals(tags[i], tag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }
}
