// PCG 插件 - 图表体检（图数据本身的问题，编译之前就能看见）
// 属于 FlaxEngine PCG 插件。
//
// 编译器负责的是"这张图能不能跑"：未知类型、引脚越界、必需输入没接、成环。
// 它**不负责**的是"这张图跑起来会不会是作者想要的那张"——而后者恰恰是设计期最常碰到的一类：
//
//   * 两个暴露参数撞了名（体积按名字覆盖，后一个静默盖掉前一个）；
//   * 暴露参数指向的节点/槽位已经不存在或换了类型（覆盖永远不生效，节点悄悄用默认值）；
//   * 覆盖定义的映射两端是同一个数（Map 原样返回，作者以为换算过）；
//   * 图里有一条分支喂不进任何生成器（它照样求值，产出谁也不消费）；
//   * 节点被禁用。
//
// 这些都不是运行期错误，也不会写日志，只能在人打开编辑器、跑一次、再逐节点看的时候才发现。
// 把它们做成一份纯函数报告（不碰引擎、不建 Actor），编辑器能一键显示，离屏门禁也能逐条钉住。

using System;
using System.Collections.Generic;
using System.Text;
using PCG.Graph;

namespace PCG.Execution
{
    /// <summary>体检里一条问题的严重程度。</summary>
    public enum PCGGraphHealthSeverity
    {
        /// <summary>只是陈述事实（空图、没有生成器、有节点被禁用）。</summary>
        Info = 0,

        /// <summary>图能跑，但结果很可能不是作者想要的。</summary>
        Warning = 1,

        /// <summary>某个暴露参数或节点永远不会按作者以为的方式工作。</summary>
        Error = 2,
    }

    /// <summary>体检报告里的一条问题。</summary>
    public sealed class PCGGraphHealthIssue
    {
        /// <summary>严重程度。</summary>
        public PCGGraphHealthSeverity Severity;

        /// <summary>给人看的说明。</summary>
        public string Message;

        /// <summary>相关节点下标；-1 表示整张图。</summary>
        public int NodeIndex = -1;

        /// <summary>中文的严重程度标签。</summary>
        public string SeverityLabel
        {
            get
            {
                switch (Severity)
                {
                case PCGGraphHealthSeverity.Error: return "错误";
                case PCGGraphHealthSeverity.Warning: return "提示";
                default: return "说明";
                }
            }
        }

        /// <inheritdoc />
        public override string ToString() => $"[{SeverityLabel}] {Message}";
    }

    /// <summary>一张图的体检结果。</summary>
    public sealed class PCGGraphHealthReport
    {
        /// <summary>按严重程度从高到低排列的问题。</summary>
        public PCGGraphHealthIssue[] Issues = Array.Empty<PCGGraphHealthIssue>();

        /// <summary>节点个数。</summary>
        public int NodeCount;

        /// <summary>连线条数。</summary>
        public int EdgeCount;

        /// <summary>被禁用的节点个数。</summary>
        public int DisabledNodeCount;

        /// <summary>汇节点（没有任何下游的节点），与编译器的定义一致。</summary>
        public int[] SinkNodes = Array.Empty<int>();

        /// <summary>
        /// 图里确实有生成器、而这些节点不在任何生成器的上游——它们的产出不会进入场景。
        /// 图里没有生成器时为空（整张图都是预览用途，没有"不参与"这回事）。
        /// </summary>
        public int[] NonContributingNodes = Array.Empty<int>();

        /// <summary>按节点类型分类的数量，按首次出现顺序。</summary>
        public KeyValuePair<string, int>[] Categories = Array.Empty<KeyValuePair<string, int>>();

        /// <summary>暴露参数的名字，按定义顺序，含重名。</summary>
        public string[] ExposedNames = Array.Empty<string>();

        /// <summary>错误条数。</summary>
        public int ErrorCount;

        /// <summary>提示条数。</summary>
        public int WarningCount;

        /// <summary>说明条数。</summary>
        public int InfoCount;

        /// <summary>有错误时为 true。</summary>
        public bool HasErrors => ErrorCount > 0;

        /// <summary>一句话结论，给状态行用。</summary>
        public string Summary()
        {
            return $"{NodeCount} 个节点 / {EdgeCount} 条连线 / {SinkNodes.Length} 个汇 / " +
                   $"{ExposedNames.Length} 个暴露参数 / {ErrorCount} 错误 / {WarningCount} 提示";
        }

        /// <summary>多行报告，给日志与状态行用。</summary>
        public string Format(string graphName = null)
        {
            var builder = new StringBuilder();

            builder.Append("图表");
            if (!string.IsNullOrEmpty(graphName))
                builder.Append('「').Append(graphName).Append('」');
            builder.Append("：").Append(Summary());

            if (Categories.Length > 0)
            {
                builder.Append("\n分类：");

                for (int i = 0; i < Categories.Length; i++)
                {
                    if (i > 0)
                        builder.Append('、');

                    builder.Append(Categories[i].Key).Append(' ').Append(Categories[i].Value);
                }
            }

            if (ExposedNames.Length > 0)
            {
                builder.Append("\n暴露参数：");

                for (int i = 0; i < ExposedNames.Length; i++)
                {
                    if (i > 0)
                        builder.Append('、');

                    builder.Append(string.IsNullOrEmpty(ExposedNames[i]) ? "(未命名)" : ExposedNames[i]);
                }
            }

            if (Issues.Length == 0)
            {
                builder.Append("\n没有发现问题。");
                return builder.ToString();
            }

            builder.Append("\n问题：");

            for (int i = 0; i < Issues.Length; i++)
                builder.Append('\n').Append(Issues[i]);

            return builder.ToString();
        }
    }

    /// <summary>
    /// 对一张图做设计期体检。纯数据：不建 Actor、不写盘、不发日志。
    /// </summary>
    public static class PCGGraphHealth
    {
        /// <summary>体检一张图。传 null 时给出一份"空图"报告。</summary>
        public static PCGGraphHealthReport Inspect(PCGGraph graph)
        {
            var report = new PCGGraphHealthReport();
            var nodes = graph?.Nodes ?? Array.Empty<PCGNode>();
            int count = nodes.Length;

            report.NodeCount = count;
            report.EdgeCount = graph?.EdgeCount ?? 0;

            var issues = new List<PCGGraphHealthIssue>();
            var inputPins = new PCGPinDefinition[count][];
            var outputPins = new PCGPinDefinition[count][];
            var schema = new PCGNodeRegistry.PCGNodeTypeInfo[count];
            var hasConsumer = new bool[count];
            var predecessors = new List<int>[count];
            var categories = new List<KeyValuePair<string, int>>();

            if (count == 0)
            {
                issues.Add(new PCGGraphHealthIssue
                {
                    Severity = PCGGraphHealthSeverity.Info,
                    Message = "图表是空的：没有节点可以检查。",
                });
            }

            // ---- 节点：类型能不能解析、引脚长什么样 ---------------------------
            for (int i = 0; i < count; i++)
            {
                var node = nodes[i];
                predecessors[i] = new List<int>();

                if (node == null)
                {
                    issues.Add(new PCGGraphHealthIssue
                    {
                        Severity = PCGGraphHealthSeverity.Error,
                        Message = $"节点 {i} 是空条目（null），执行器会在它这里失败。",
                        NodeIndex = i,
                    });

                    continue;
                }

                if (!PCGNodeRegistry.TryGet(node.TypeId ?? string.Empty, out var info))
                {
                    issues.Add(new PCGGraphHealthIssue
                    {
                        Severity = PCGGraphHealthSeverity.Error,
                        Message = $"节点 {i} 的类型「{node.TypeId}」没有注册（插件没加载或图来自另一个版本）。",
                        NodeIndex = i,
                    });

                    continue;
                }

                schema[i] = info;

                // 引脚只在实例上拿得到；工厂构造是纯托管对象，不碰场景。
                var instance = PCGNodeRegistry.CreateNode(node, i, out string error);
                if (instance == null)
                {
                    issues.Add(new PCGGraphHealthIssue
                    {
                        Severity = PCGGraphHealthSeverity.Error,
                        Message = $"节点 {i}（{node.TypeId}）无法实例化：{error}",
                        NodeIndex = i,
                    });

                    continue;
                }

                inputPins[i] = instance.InputPins ?? Array.Empty<PCGPinDefinition>();
                outputPins[i] = instance.OutputPins ?? Array.Empty<PCGPinDefinition>();

                if (node.Disabled)
                    report.DisabledNodeCount++;

                string category = info.Category ?? "Misc";
                int at = categories.FindIndex(pair => pair.Key == category);

                if (at >= 0)
                    categories[at] = new KeyValuePair<string, int>(category, categories[at].Value + 1);
                else
                    categories.Add(new KeyValuePair<string, int>(category, 1));
            }

            report.Categories = categories.ToArray();

            // ---- 边：只信得过端点在范围内的那些 -------------------------------
            var edges = graph?.Edges ?? Array.Empty<PCGEdge>();

            for (int e = 0; e < edges.Length; e++)
            {
                var edge = edges[e];

                if (edge == null)
                    continue;

                if (edge.OutputNodeIndex < 0 || edge.OutputNodeIndex >= count ||
                    edge.InputNodeIndex < 0 || edge.InputNodeIndex >= count)
                {
                    continue;
                }

                if (nodes[edge.OutputNodeIndex] == null || nodes[edge.InputNodeIndex] == null)
                    continue;

                hasConsumer[edge.OutputNodeIndex] = true;

                if (!predecessors[edge.InputNodeIndex].Contains(edge.OutputNodeIndex))
                    predecessors[edge.InputNodeIndex].Add(edge.OutputNodeIndex);
            }

            var sinks = new List<int>();
            for (int i = 0; i < count; i++)
            {
                if (nodes[i] != null && !hasConsumer[i])
                    sinks.Add(i);
            }

            report.SinkNodes = sinks.ToArray();

            // ---- 谁真正喂到了生成器 -------------------------------------------
            // "汇"是执行器的定义（没有下游），而作者关心的是"有没有接到生成器"。
            // 从每个生成器沿输入反向走一遍，走不到的节点就是白算。
            var contributes = new bool[count];
            bool hasSpawner = false;
            var queue = new Queue<int>();

            for (int i = 0; i < count; i++)
            {
                if (nodes[i] == null || !PCGGraphEffects.IsSceneWriting(nodes[i].TypeId))
                    continue;

                hasSpawner = true;

                if (!contributes[i])
                {
                    contributes[i] = true;
                    queue.Enqueue(i);
                }
            }

            while (queue.Count > 0)
            {
                int node = queue.Dequeue();
                var upstream = predecessors[node];

                for (int i = 0; i < upstream.Count; i++)
                {
                    int source = upstream[i];

                    if (contributes[source])
                        continue;

                    contributes[source] = true;
                    queue.Enqueue(source);
                }
            }

            if (hasSpawner)
            {
                var detached = new List<int>();

                for (int i = 0; i < count; i++)
                {
                    if (nodes[i] != null && !contributes[i])
                        detached.Add(i);
                }

                report.NonContributingNodes = detached.ToArray();

                if (detached.Count > 0)
                {
                    var detachedNames = new StringBuilder();

                    for (int i = 0; i < detached.Count && i < 8; i++)
                    {
                        if (i > 0)
                            detachedNames.Append('、');

                        detachedNames.Append('#').Append(detached[i])
                             .Append(' ').Append(nodes[detached[i]].TypeId);
                    }

                    if (detached.Count > 8)
                        detachedNames.Append(" 等");

                    issues.Add(new PCGGraphHealthIssue
                    {
                        Severity = PCGGraphHealthSeverity.Warning,
                        Message = $"{detached.Count} 个节点不在任何生成器的上游（{detachedNames}），" +
                                  "执行到它们为止，产出不会进入场景。",
                    });
                }
            }

            // ---- 暴露参数 -----------------------------------------------------
            var exposed = graph?.ExposedParameters ?? Array.Empty<PCGParameterDefinition>();
            var names = new List<string>(exposed.Length);
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);

            for (int i = 0; i < exposed.Length; i++)
            {
                var definition = exposed[i];

                if (definition == null)
                {
                    issues.Add(new PCGGraphHealthIssue
                    {
                        Severity = PCGGraphHealthSeverity.Error,
                        Message = $"第 {i} 个暴露参数是空条目，体积覆盖不到它。",
                    });

                    continue;
                }

                string name = definition.Name ?? string.Empty;
                names.Add(name);

                if (string.IsNullOrWhiteSpace(name))
                {
                    issues.Add(new PCGGraphHealthIssue
                    {
                        Severity = PCGGraphHealthSeverity.Error,
                        Message = $"第 {i} 个暴露参数没有名字；体积按名字覆盖，它永远匹配不到。",
                        NodeIndex = definition.NodeIndex,
                    });

                    continue;
                }

                if (seen.TryGetValue(name, out int first))
                {
                    issues.Add(new PCGGraphHealthIssue
                    {
                        Severity = PCGGraphHealthSeverity.Error,
                        Message = $"暴露参数「{name}」重名（第 {first} 个与第 {i} 个）；" +
                                  "体积的一次覆盖会写进两个槽位，后一个静默盖掉前一个。",
                        NodeIndex = definition.NodeIndex,
                    });
                }
                else
                {
                    seen.Add(name, i);
                }

                if (definition.NodeIndex < 0 || definition.NodeIndex >= count)
                {
                    issues.Add(new PCGGraphHealthIssue
                    {
                        Severity = PCGGraphHealthSeverity.Error,
                        Message = $"暴露参数「{name}」指向节点 {definition.NodeIndex}，超出 {count} 个节点的范围；覆盖会被忽略。",
                        NodeIndex = definition.NodeIndex,
                    });

                    continue;
                }

                if (nodes[definition.NodeIndex] == null || schema[definition.NodeIndex] == null)
                    continue;

                var parameters = schema[definition.NodeIndex].Parameters ?? Array.Empty<PCGNodeParameterInfo>();

                if (definition.ValueIndex < 0 || definition.ValueIndex >= parameters.Length)
                {
                    issues.Add(new PCGGraphHealthIssue
                    {
                        Severity = PCGGraphHealthSeverity.Error,
                        Message = $"暴露参数「{name}」指向槽位 {definition.ValueIndex}，但 " +
                                  $"「{schema[definition.NodeIndex].TypeId}」只有 {parameters.Length} 个参数槽位。",
                        NodeIndex = definition.NodeIndex,
                    });

                    continue;
                }

                var slot = parameters[definition.ValueIndex];

                if (slot != null && !KindsCompatible(definition.Type, slot.Kind))
                {
                    issues.Add(new PCGGraphHealthIssue
                    {
                        Severity = PCGGraphHealthSeverity.Error,
                        Message = $"暴露参数「{name}」声明为 {definition.Type}，但它写进的槽位 " +
                                  $"「{slot.Name}」是 {slot.Kind}；覆盖值会因类型不符被节点忽略。",
                        NodeIndex = definition.NodeIndex,
                    });
                }

                if (definition.HasMap && definition.MapToParameter == definition.MapFromParameter)
                {
                    issues.Add(new PCGGraphHealthIssue
                    {
                        Severity = PCGGraphHealthSeverity.Warning,
                        Message = $"暴露参数「{name}」的映射两端是同一个数 " +
                                  $"({definition.MapFromParameter})，换算不会发生，覆盖值原样写入。",
                        NodeIndex = definition.NodeIndex,
                    });
                }
            }

            report.ExposedNames = names.ToArray();

            if (count > 0 && report.DisabledNodeCount > 0)
            {
                issues.Add(new PCGGraphHealthIssue
                {
                    Severity = PCGGraphHealthSeverity.Info,
                    Message = $"{report.DisabledNodeCount} 个节点被禁用，它们仍然占据图里的位置。",
                });
            }

            // 错误在前、提示其后：状态行只显示开头几行时，先看到的是会静默吃掉覆盖的那一类。
            issues.Sort((a, b) =>
            {
                int bySeverity = ((int)b.Severity).CompareTo((int)a.Severity);

                return bySeverity != 0 ? bySeverity : a.NodeIndex.CompareTo(b.NodeIndex);
            });

            report.Issues = issues.ToArray();

            for (int i = 0; i < report.Issues.Length; i++)
            {
                switch (report.Issues[i].Severity)
                {
                case PCGGraphHealthSeverity.Error: report.ErrorCount++; break;
                case PCGGraphHealthSeverity.Warning: report.WarningCount++; break;
                default: report.InfoCount++; break;
                }
            }

            return report;
        }

        /// <summary>
        /// 覆盖值的类型能不能落进这个槽位。
        /// </summary>
        /// <remarks>
        /// 数值之间是互通的：节点读取时走 <c>Convert.ChangeType</c>，所以 Int 暴露参数写进 Float 槽位
        /// 是有效的老图做法。向量/颜色/文本/资产则各自封闭——把一个 Vector 写进 Float 槽位，
        /// 节点只会拿到类型不符的值然后退回默认值，这正是要报出来的那种沉默失败。
        /// </remarks>
        public static bool KindsCompatible(PCGParameterType exposed, PCGParameterType slot)
        {
            if (exposed == slot)
                return true;

            return IsNumeric(exposed) && IsNumeric(slot);
        }

        private static bool IsNumeric(PCGParameterType kind)
        {
            switch (kind)
            {
            case PCGParameterType.Float:
            case PCGParameterType.Int:
            case PCGParameterType.Bool:
            case PCGParameterType.Enum:
                return true;
            default:
                return false;
            }
        }
    }
}
