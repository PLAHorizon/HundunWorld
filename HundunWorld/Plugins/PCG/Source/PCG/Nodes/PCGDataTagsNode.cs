// PCG 插件 - 数据标签节点
// 属于 FlaxEngine PCG 插件。见 docs/PCG_PLUGIN_DESIGN.md §5.1.47。

using System;
using System.Collections.Generic;
using PCG.Execution;
using PCG.Graph;

namespace PCG.Nodes
{
    /// <summary>
    /// 给整层数据打标签、去掉标签或整体替换标签。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 标签属于**整层**数据（<see cref="PCGData.Tags"/>），不是逐点的行：它描述"这一层是什么"，
    /// 于是下游的 <see cref="PCGFilterDataByTagNode"/> 才能整层通过或整层丢掉。比较一律大小写不敏感，
    /// 与 UE 的 tag 语义一致；对外只写出过去重后的结果。
    /// </para>
    /// <para>
    /// 三种操作：<c>Add</c> 并入（已有标签保持原写法）、<c>Remove</c> 去掉匹配项、
    /// <c>Replace</c> 用参数里的标签整体替换。空标签与重复标签都是**安全输入**——
    /// 空串什么也不加/不删，重复项按第一次出现的写法保留。
    /// </para>
    /// </remarks>
    public sealed class PCGDataTagsNode : PCGNodeBase
    {
        /// <summary>稳定的类型 id。</summary>
        public const string Id = "DataTags";

        // 参数下标。顺序是存档格式的一部分，只能往后追加。
        private const int POp = 0;
        private const int PTags = 1;

        /// <summary>本节点读取的参数个数。</summary>
        public const int ParameterCount = 2;

        /// <summary>标签怎么改。</summary>
        public enum TagOp
        {
            /// <summary>把标签并进已有集合。</summary>
            Add = 0,

            /// <summary>从已有集合里去掉匹配的标签。</summary>
            Remove = 1,

            /// <summary>用参数里的标签整体替换。</summary>
            Replace = 2,
        }

        private readonly string _typeId;
        private readonly PCGNodeParameters _params;

        /// <summary>逗号分隔的标签串。</summary>
        public string Tags = string.Empty;

        /// <summary>怎么改这批标签。</summary>
        public TagOp Op = TagOp.Add;

        /// <summary>
        /// 参数槽位表。顺序与上面的 <c>P*</c> 常量一致。
        /// </summary>
        public static PCGNodeParameterInfo[] Parameters => new[]
        {
            new PCGNodeParameterInfo("Op", PCGParameterType.Enum, (int)TagOp.Add,
                new[] { "Add", "Remove", "Replace" }, "并入 / 去掉 / 整体替换整层标签"),
            new PCGNodeParameterInfo("Tags", PCGParameterType.String, string.Empty, null,
                "逗号分隔的标签，大小写不敏感；空项忽略"),
        };

        /// <summary>按序列化参数创建节点。</summary>
        public PCGDataTagsNode(PCGNodeRegistry.PCGNodeSerializationData data)
        {
            _typeId = Id;
            _params = new PCGNodeParameters(data.Values, data.TypeId);

            int op = _params.Get(POp, (int)TagOp.Add);
            Op = (TagOp)Math.Min((int)TagOp.Replace, Math.Max(0, op));

            Tags = _params.Get(PTags, string.Empty) ?? string.Empty;
        }

        /// <inheritdoc />
        public override string TypeId => _typeId;

        /// <inheritdoc />
        public override string DisplayName => "Data Tags";

        /// <summary>只改整层标签数组，可以并行。</summary>
        public override bool IsThreadSafe => true;

        /// <inheritdoc />
        public override PCGPinDefinition[] InputPins => new[]
        {
            new PCGPinDefinition("In", PCGPinDirection.Input, isRequired: true,
                tooltip: "The layer whose data-level tags are edited."),
        };

        /// <inheritdoc />
        public override PCGPinDefinition[] OutputPins => new[]
        {
            new PCGPinDefinition("Out", PCGPinDirection.Output,
                tooltip: "The same layer carrying the edited tags."),
        };

        /// <inheritdoc />
        public override string DescribeParameters() => $"{Op} [{Tags}]";

        /// <inheritdoc />
        public override PCGData OnExecute(PCGExecutionContext context, PCGData[] inputs)
        {
            LastError = null;

            var input = inputs != null && inputs.Length > 0 ? inputs[0] : null;
            if (input == null)
                return PCGData.Empty;

            // 克隆一份再改：上游与兄弟分支看到的标签不能被这里悄悄换掉。
            var result = input.Clone();
            result.Tags = Apply(result.Tags, ParseTags(Tags), Op);
            return result;
        }

        /// <summary>把逗号分隔的标签串拆成去重后的数组（大小写不敏感，保留第一次出现的写法）。</summary>
        public static string[] ParseTags(string text)
        {
            if (string.IsNullOrEmpty(text))
                return Array.Empty<string>();

            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var parts = text.Split(',');

            for (int i = 0; i < parts.Length; i++)
            {
                string tag = parts[i]?.Trim();
                if (string.IsNullOrEmpty(tag))
                    continue;

                if (seen.Add(tag))
                    result.Add(tag);
            }

            return result.ToArray();
        }

        /// <summary>把一批标签按操作合进现有集合。</summary>
        public static string[] Apply(string[] existing, string[] incoming, TagOp op)
        {
            var source = existing ?? Array.Empty<string>();
            var added = incoming ?? Array.Empty<string>();

            var result = new List<string>();

            if (op == TagOp.Replace)
            {
                var replaceSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < added.Length; i++)
                {
                    if (!string.IsNullOrEmpty(added[i]) && replaceSeen.Add(added[i]))
                        result.Add(added[i]);
                }

                return result.ToArray();
            }

            if (op == TagOp.Remove)
            {
                var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < added.Length; i++)
                {
                    if (!string.IsNullOrEmpty(added[i]))
                        removed.Add(added[i]);
                }

                var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < source.Length; i++)
                {
                    string tag = source[i];
                    if (string.IsNullOrEmpty(tag) || removed.Contains(tag))
                        continue;

                    if (kept.Add(tag))
                        result.Add(tag);
                }

                return result.ToArray();
            }

            // Add：先保留现有标签的原写法，再并入没出现过的那些。
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < source.Length; i++)
            {
                string tag = source[i];
                if (!string.IsNullOrEmpty(tag) && seen.Add(tag))
                    result.Add(tag);
            }

            for (int i = 0; i < added.Length; i++)
            {
                string tag = added[i];
                if (!string.IsNullOrEmpty(tag) && seen.Add(tag))
                    result.Add(tag);
            }

            return result.ToArray();
        }
    }
}
