// PCG 插件 - 场景文档的应用计划（纯逻辑：比较两版文档，产出要做的动作）
// 属于 FlaxEngine PCG 插件。见 docs/PCG_DUAL_MODE_AUDIT_2026-12-02.md §4。

using System;
using System.Collections.Generic;
using System.Text;

namespace PCG.Runtime
{
    /// <summary>一个区域要做的动作。</summary>
    public enum PCGSceneStepKind
    {
        /// <summary>文档里有、场景里没有：建体积并生成。</summary>
        Add = 1,

        /// <summary>两边都有但内容不同：改体积并重生成。</summary>
        Update = 2,

        /// <summary>场景里有、文档里没有（或 Enabled 被关掉）：清空并销毁体积。</summary>
        Remove = 3,
    }

    /// <summary>一条动作。</summary>
    public sealed class PCGSceneStep
    {
        /// <summary>区域 id。</summary>
        public string AreaId;

        /// <summary>动作类型。</summary>
        public PCGSceneStepKind Kind;

        /// <summary>新文档里的区域；<see cref="PCGSceneStepKind.Remove"/> 时为 null。</summary>
        public PCGSceneArea Area;

        /// <summary>
        /// 这次改动落在哪几组字段上（仅供日志与审计读）。
        /// </summary>
        /// <remarks>
        /// 它是**解释**而不是判据：要不要重生成只看内容指纹是否相同
        /// （见 <see cref="PCGSceneArea.ContentSignature"/>）。这样即使将来新增了字段却忘了
        /// 在这里归类，行为仍然正确（该重算就重算），只是理由会写成 <c>content</c>。
        /// 反过来——用这些分组当判据——漏一组的后果就是"改了它、场景没变"。
        /// </remarks>
        public string[] Reasons = Array.Empty<string>();

        /// <inheritdoc />
        public override string ToString()
        {
            string verb = Kind == PCGSceneStepKind.Add ? "新增"
                : Kind == PCGSceneStepKind.Update ? "更新"
                : "移除";

            return Reasons != null && Reasons.Length > 0
                ? $"{AreaId} {verb}（{string.Join(", ", Reasons)}）"
                : $"{AreaId} {verb}";
        }
    }

    /// <summary>一版文档落到场景上要做的事。</summary>
    public sealed class PCGScenePlan
    {
        /// <summary>按执行顺序排好的动作：先移除，再按文档顺序新增/更新。</summary>
        public PCGSceneStep[] Steps = Array.Empty<PCGSceneStep>();

        /// <summary>内容完全没变的区域个数。</summary>
        public int Unchanged;

        /// <summary>文档里有、但因为 Enabled 被关掉而按移除处理的区域个数。</summary>
        public int Disabled;

        /// <summary>没有任何事情要做（推送与当前完全一致）。</summary>
        public bool IsEmpty => Steps == null || Steps.Length == 0;

        /// <summary>
        /// 比较两份文档，产出动作清单。
        /// </summary>
        /// <param name="current">当前已落到场景上的那版；首次应用传 null。</param>
        /// <param name="next">要应用的新版本（应当已通过 <see cref="PCGSceneDoc.Validate"/>）。</param>
        /// <param name="error">为什么算不出计划（比如新文档里 id 重复）。</param>
        public static PCGScenePlan Build(PCGSceneDoc current, PCGSceneDoc next, out string error)
        {
            error = null;

            if (next == null)
            {
                error = "没有可应用的新文档。";
                return null;
            }

            var nextAreas = new Dictionary<string, PCGSceneArea>(StringComparer.Ordinal);
            var nextOrder = new List<string>(next.Areas?.Length ?? 0);

            if (next.Areas != null)
            {
                for (int i = 0; i < next.Areas.Length; i++)
                {
                    var area = next.Areas[i];
                    if (area == null || string.IsNullOrEmpty(area.Id))
                    {
                        error = $"新文档第 {i} 个区域没有 id。";
                        return null;
                    }

                    if (nextAreas.ContainsKey(area.Id))
                    {
                        error = $"新文档里区域 id '{area.Id}' 重复。";
                        return null;
                    }

                    nextAreas.Add(area.Id, area);
                    nextOrder.Add(area.Id);
                }
            }

            var currentAreas = new Dictionary<string, PCGSceneArea>(StringComparer.Ordinal);
            if (current?.Areas != null)
            {
                for (int i = 0; i < current.Areas.Length; i++)
                {
                    var area = current.Areas[i];
                    if (area != null && !string.IsNullOrEmpty(area.Id))
                        currentAreas[area.Id] = area;
                }
            }

            // 随文档走的图也要参与比较：区域字段一个字都没改、但"forest"这张图本身换了内容，
            // 那同样是一次内容变更。漏了这一步的表现是"GM 推了新图、日志说与当前一致"——
            // 比报错难查得多（因为两步都自称成功）。
            var currentPack = PackHashes(current);
            var nextPack = PackHashes(next);

            var plan = new PCGScenePlan();
            var steps = new List<PCGSceneStep>(nextOrder.Count + currentAreas.Count);

            // 移除先做：同一个 id 不会同时出现在新增与移除里（文档 id 唯一），
            // 但"先把该走的送走"能让 Actor 名在所有后续步骤里保持唯一，
            // 于是"建体积时按名字找已有的那个"不会找到一件正在销毁的。
            var removals = new List<string>();
            foreach (var pair in currentAreas)
            {
                if (!nextAreas.ContainsKey(pair.Key))
                    removals.Add(pair.Key);
            }

            removals.Sort(StringComparer.Ordinal);
            for (int i = 0; i < removals.Count; i++)
            {
                steps.Add(new PCGSceneStep
                {
                    AreaId = removals[i],
                    Kind = PCGSceneStepKind.Remove,
                    Area = null,
                });
            }

            for (int i = 0; i < nextOrder.Count; i++)
            {
                string id = nextOrder[i];
                var area = nextAreas[id];

                if (!area.Enabled)
                {
                    // 关掉 = 从这份文档里拿掉。它仍然是一步移除（如果之前存在），
                    // 但文档里留着这一条，于是"暂时关掉"不必把配置删掉再抄回来。
                    plan.Disabled++;

                    if (currentAreas.ContainsKey(id))
                    {
                        steps.Add(new PCGSceneStep
                        {
                            AreaId = id,
                            Kind = PCGSceneStepKind.Remove,
                            Area = null,
                        });
                    }

                    continue;
                }

                if (!currentAreas.TryGetValue(id, out var previous))
                {
                    steps.Add(new PCGSceneStep
                    {
                        AreaId = id,
                        Kind = PCGSceneStepKind.Add,
                        Area = area,
                    });

                    continue;
                }

                bool sameContent = string.Equals(previous.ContentSignature(), area.ContentSignature(), StringComparison.Ordinal);
                bool sameGraphs = !GraphPackChanged(previous, area, currentPack, nextPack);

                if (sameContent && sameGraphs)
                {
                    plan.Unchanged++;
                    continue;
                }

                var reasons = sameContent
                    ? new[] { "graph" }
                    : ExplainChanges(previous, area);

                if (!sameGraphs && Array.IndexOf(reasons, "graph") < 0)
                {
                    var merged = new string[reasons.Length + 1];
                    Array.Copy(reasons, merged, reasons.Length);
                    merged[reasons.Length] = "graph";
                    reasons = merged;
                }

                steps.Add(new PCGSceneStep
                {
                    AreaId = id,
                    Kind = PCGSceneStepKind.Update,
                    Area = area,
                    Reasons = reasons,
                });
            }

            // 文档里 Enabled=false 且当前也没有的，不算"未变"，也不产生步骤；
            // 上面的 Disabled 已经把这件事计过了。

            plan.Steps = steps.ToArray();
            return plan;
        }

        /// <summary>一句话说清这份计划要做什么（进日志与审计）。</summary>
        public string Summary()
        {
            if (IsEmpty)
                return "没有需要落地的改动。";

            int add = 0, update = 0, remove = 0;
            for (int i = 0; i < Steps.Length; i++)
            {
                switch (Steps[i].Kind)
                {
                case PCGSceneStepKind.Add: add++; break;
                case PCGSceneStepKind.Update: update++; break;
                case PCGSceneStepKind.Remove: remove++; break;
                }
            }

            var text = new StringBuilder(64);
            text.Append("新增 ").Append(add)
                .Append("、更新 ").Append(update)
                .Append("、移除 ").Append(remove)
                .Append("（未变 ").Append(Unchanged).Append("）");

            if (Disabled > 0)
                text.Append("；文档里另有 ").Append(Disabled).Append(" 个区域被 Enabled 关掉");

            return text.ToString();
        }

        /// <summary>逐条列出动作（日志用，最多 <paramref name="max"/> 条）。</summary>
        public string Detail(int max = 6)
        {
            if (IsEmpty)
                return string.Empty;

            var text = new StringBuilder();
            int count = Math.Min(Steps.Length, Math.Max(1, max));

            for (int i = 0; i < count; i++)
            {
                if (i > 0)
                    text.Append("；");

                text.Append(Steps[i]);
            }

            if (Steps.Length > count)
                text.Append("；…还有 ").Append(Steps.Length - count).Append(" 条");

            return text.ToString();
        }

        /// <summary>把一份文档里"随文档走的图"折成 名字 → 内容哈希。</summary>
        private static Dictionary<string, string> PackHashes(PCGSceneDoc doc)
        {
            var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            var graphs = doc?.Graphs;

            if (graphs == null)
                return hashes;

            for (int i = 0; i < graphs.Length; i++)
            {
                var graph = graphs[i];
                if (graph == null || string.IsNullOrEmpty(graph.Name))
                    continue;

                hashes[graph.Name] = HashText(graph.Json);
            }

            return hashes;
        }

        /// <summary>
        /// 这个区域引用的图（含各层的图）在这一版里换了内容吗。
        /// </summary>
        /// <remarks>
        /// "不在文档里"用 <c>\0file:</c> 前缀表示，于是"以前靠文件、现在随文档带"也算一次变更——
        /// 那确实可能换了内容，而且重新生成一次是安全的。
        /// </remarks>
        private static bool GraphPackChanged(PCGSceneArea previous, PCGSceneArea next,
                                             Dictionary<string, string> currentPack, Dictionary<string, string> nextPack)
        {
            if (!string.Equals(ResolveGraphHash(previous.Graph, currentPack),
                               ResolveGraphHash(next.Graph, nextPack), StringComparison.Ordinal))
            {
                return true;
            }

            var left = previous.Layers ?? Array.Empty<PCGSceneLayer>();
            var right = next.Layers ?? Array.Empty<PCGSceneLayer>();

            if (left.Length != right.Length)
                return true; // 层数变了本身就是内容变更，交给 ExplainChanges 报 layers

            for (int i = 0; i < left.Length; i++)
            {
                string leftName = left[i]?.Graph;
                string rightName = right[i]?.Graph;

                if (!string.Equals(ResolveGraphHash(leftName, currentPack),
                                   ResolveGraphHash(rightName, nextPack), StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static string ResolveGraphHash(string name, Dictionary<string, string> pack)
        {
            if (string.IsNullOrEmpty(name))
                return "\0none";

            return pack.TryGetValue(name, out var hash) ? hash : "\0file:" + name;
        }

        private static string HashText(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "\0empty";

            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);

            unchecked
            {
                // FNV-1a 64：这里只需要"变没变"，不需要密码学强度；用它是因为对百 KB 的图
                // 逐字符 SHA-256 会在每次比较里多花几十毫秒，而这张表每次落地都要算。
                ulong hash = 14695981039346656037UL;

                for (int i = 0; i < bytes.Length; i++)
                {
                    hash ^= bytes[i];
                    hash *= 1099511628211UL;
                }

                return hash.ToString("x16", System.Globalization.CultureInfo.InvariantCulture) +
                       ":" + bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        /// <summary>尽力说清是哪几组字段变了；说不清就报 <c>content</c>。</summary>
        private static string[] ExplainChanges(PCGSceneArea previous, PCGSceneArea next)
        {
            var reasons = new List<string>(4);

            if (!string.Equals(previous.Graph, next.Graph, StringComparison.Ordinal))
                reasons.Add("graph");

            if (previous.Seed != next.Seed)
                reasons.Add("seed");

            if (!string.Equals(previous.Mode, next.Mode, StringComparison.OrdinalIgnoreCase))
                reasons.Add("mode");

            if (!Same(previous.Position, next.Position) ||
                !Same(previous.Rotation, next.Rotation) ||
                !Same(previous.Scale, next.Scale))
            {
                reasons.Add("transform");
            }

            if (!Same(previous.VolumeMin, next.VolumeMin) || !Same(previous.VolumeMax, next.VolumeMax))
                reasons.Add("volume");

            if (!SamePartition(previous.Partition, next.Partition))
                reasons.Add("partition");

            if (!SameStreaming(previous.Streaming, next.Streaming))
                reasons.Add("streaming");

            if (!SameParameters(previous, next))
                reasons.Add("parameters");

            if (!SameLayers(previous.Layers, next.Layers))
                reasons.Add("layers");

            // 指纹不同却一组都对不上：说明签名里有当前归类没覆盖的字段
            // （典型是新增字段时忘了加一条 if）。行为仍然正确（会重算），
            // 但理由必须诚实地写成 content，而不是报"未变"。
            if (reasons.Count == 0)
                reasons.Add("content");

            return reasons.ToArray();
        }

        private static bool Same(FlaxEngine.Vector3 a, FlaxEngine.Vector3 b) =>
            a.X == b.X && a.Y == b.Y && a.Z == b.Z;

        private static bool SamePartition(PCGScenePartition a, PCGScenePartition b)
        {
            a ??= new PCGScenePartition();
            b ??= new PCGScenePartition();

            return a.Enabled == b.Enabled &&
                   a.CellSize == b.CellSize &&
                   a.Padding == b.Padding &&
                   a.WorldVersion == b.WorldVersion &&
                   a.Hierarchical == b.Hierarchical &&
                   a.CoarseSize == b.CoarseSize &&
                   a.Levels == b.Levels &&
                   a.MinCoarsePoints == b.MinCoarsePoints;
        }

        private static bool SameStreaming(PCGSceneStreaming a, PCGSceneStreaming b)
        {
            a ??= new PCGSceneStreaming();
            b ??= new PCGSceneStreaming();

            return a.Enabled == b.Enabled &&
                   Same(a.Center, b.Center) &&
                   a.Radius == b.Radius &&
                   a.KeepRadius == b.KeepRadius &&
                   a.ChunkSize == b.ChunkSize &&
                   a.Border == b.Border &&
                   a.CellsPerRequest == b.CellsPerRequest &&
                   a.MaxViewers == b.MaxViewers;
        }

        private static bool SameParameters(PCGSceneArea a, PCGSceneArea b)
        {
            var left = a.Parameters ?? Array.Empty<PCGSceneParam>();
            var right = b.Parameters ?? Array.Empty<PCGSceneParam>();

            if (left.Length != right.Length)
                return false;

            for (int i = 0; i < left.Length; i++)
            {
                var parameter = left[i];
                if (parameter == null)
                {
                    if (right[i] != null)
                        return false;

                    continue;
                }

                var other = b.FindParameter(parameter.Name);
                if (other == null)
                    return false;

                if (!string.Equals(parameter.Kind, other.Kind, StringComparison.OrdinalIgnoreCase))
                    return false;

                if (parameter.Number != other.Number || !Same(parameter.Vector, other.Vector))
                    return false;

                if (!string.Equals(parameter.Text ?? string.Empty, other.Text ?? string.Empty,
                                   StringComparison.Ordinal))
                    return false;
            }

            return true;
        }

        private static bool SameLayers(PCGSceneLayer[] a, PCGSceneLayer[] b)
        {
            a ??= Array.Empty<PCGSceneLayer>();
            b ??= Array.Empty<PCGSceneLayer>();

            if (a.Length != b.Length)
                return false;

            for (int i = 0; i < a.Length; i++)
            {
                var left = a[i];
                var right = b[i];

                if (left == null || right == null)
                {
                    if (left != right)
                        return false;

                    continue;
                }

                if (!string.Equals(left.Name, right.Name, StringComparison.Ordinal) ||
                    !string.Equals(left.Graph, right.Graph, StringComparison.Ordinal) ||
                    left.SeedOffset != right.SeedOffset ||
                    left.CellSize != right.CellSize ||
                    left.Padding != right.Padding)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>修订号裁决结果。</summary>
    public enum PCGSceneRevisionVerdict
    {
        /// <summary>可以应用（首次或更新的修订）。</summary>
        Accept = 0,

        /// <summary>与当前修订相同：重复推送。</summary>
        Duplicate = 1,

        /// <summary>比当前修订旧：网络重排或旧包。</summary>
        Stale = 2,

        /// <summary>比当前修订旧，但调用方要求强制执行。</summary>
        Forced = 3,
    }

    /// <summary>
    /// 修订号裁决：同一份文档的多次推送必须单调前进。
    /// </summary>
    /// <remarks>
    /// 单机看起来多余（谁会推两次？），但线上这是最常见的一类事故：重连补发、运维重复执行、
    /// 两台网关并发下发同一份文档而到达顺序颠倒。没有这道闸，世界会被悄悄改回上一版，
    /// 而现场只表现为"GM 说改了、有人看不到"——比报错难查得多。
    /// </remarks>
    public static class PCGSceneRevisionGate
    {
        /// <summary>判断一份新文档能否落到当前状态上。</summary>
        public static PCGSceneRevisionVerdict Evaluate(PCGSceneDoc current, PCGSceneDoc next, bool force, out string reason)
        {
            reason = null;

            if (next == null)
            {
                reason = "没有新文档。";
                return PCGSceneRevisionVerdict.Stale;
            }

            if (current == null || current.Revision <= 0)
                return PCGSceneRevisionVerdict.Accept;

            if (next.Revision > current.Revision)
                return PCGSceneRevisionVerdict.Accept;

            if (next.Revision == current.Revision)
            {
                // 同修订但内容不同：这不是重发，而是有人拿旧号改了内容。
                // 放行会让"同修订两套内容"成为可能，而审计里只留一条记录；
                // 所以一律拒，并告诉对方把修订号加一。
                reason = $"修订号 {next.Revision} 与当前相同" +
                         (string.Equals(current.Checksum, next.Checksum, StringComparison.OrdinalIgnoreCase)
                             ? "，内容也相同（重复推送）。"
                             : "，但内容不同；改了内容就必须把修订号加一。");

                return PCGSceneRevisionVerdict.Duplicate;
            }

            if (force)
            {
                reason = $"修订号 {next.Revision} 比当前 {current.Revision} 旧，按调用方要求强制执行。";
                return PCGSceneRevisionVerdict.Forced;
            }

            reason = $"修订号 {next.Revision} 比当前 {current.Revision} 旧（网络重排或旧包）；拒绝回退。";
            return PCGSceneRevisionVerdict.Stale;
        }
    }
}
