// PCG 插件 - 按 AOI 选分块增量（服务端与客户端共用的一份纯函数）
// 属于 FlaxEngine PCG 插件。见 docs/PCG_LIVE_WORLD_M3_2026-12-07.md §4。
//
// 这份计划回答的是发布后热更里最贵的那一问："这一版世界，站在这里的玩家需要收哪些块？"
// 三个约束同时成立才算对：
//
//   1. **只发改了的**。一版内容往往只动一条山谷，其余几千块逐字未变；按修订号整包重发
//      会把带宽花在"什么都没变"上。判据是每块的内容哈希（见 PCGChunkContent）。
//   2. **只发看得见的**。AOI 之外的分块发过去只会被丢弃；但 AOI 的形状必须是分块对齐的，
//      否则玩家在接缝上走一步就会重发一遍。
//   3. **一次不能发太多**。传送或跨区会让 AOI 里突然出现几百块；按距离由近到远截断，
//      剩下的记进 Deferred，下一次请求继续——被延后的块既不该被发送，也绝不能出现在
//      删除列表里（删掉等于把玩家脚下的地面清空）。
//
// 删除永远不延后：留着上一版的旧内容比晚一点收到新内容更糟（玩家会看见两个季节叠在一起），
// 而删除本身不花生成预算。

using System;
using System.Collections.Generic;
using FlaxEngine;

namespace PCG.Live
{
    /// <summary>一份按 AOI 裁好的分块增量：要发的、要删的、被预算延后的。</summary>
    public sealed class PCGChunkDeltaPlan
    {
        /// <summary>这份增量对应的目标修订号。</summary>
        public int Revision;

        /// <summary>这份增量假设客户端已经持有的修订号。</summary>
        public int BaseRevision;

        /// <summary>要发给客户端的分块（已按距离由近到远排序）。</summary>
        public readonly List<PCGChunkContent> Upserts = new List<PCGChunkContent>();

        /// <summary>要让客户端清掉的分块键。</summary>
        public readonly List<long> Removals = new List<long>();

        /// <summary>在 AOI 内、但被预算推迟到下一次请求的分块。</summary>
        public readonly List<PCGChunkContent> Deferred = new List<PCGChunkContent>();

        /// <summary>目标版本落在 AOI 内的分块总数。</summary>
        public int InArea;

        /// <summary>AOI 内内容未变、因此不需要发送的分块数。</summary>
        public int Unchanged;

        /// <summary>这份计划是否一批就能发完（没有延后）。</summary>
        public bool IsComplete => Deferred.Count == 0;

        /// <summary>一行摘要（日志与诊断用）。</summary>
        public string Summary() =>
            $"rev {BaseRevision}→{Revision}: 发 {Upserts.Count} 块, 删 {Removals.Count} 块, " +
            $"延后 {Deferred.Count} 块, AOI 内 {InArea} 块（未变 {Unchanged}）";
    }

    /// <summary>AOI/分块增量的选择逻辑。</summary>
    public static class PCGChunkDistribution
    {
        /// <summary>
        /// 客户端持有的修订号与包声明的基线不一致时，必须请求整包而不是增量。
        /// </summary>
        /// <remarks>
        /// 增量只差"上一版到这一版"的块；基线对不上说明客户端错过了一版或来自另一个世界，
        /// 继续按增量落地会得到一份**两块内容各来自不同版本**的世界——看起来像内容错乱，
        /// 查起来像生成器的 bug。整包重发是唯一安全的答案。
        /// </remarks>
        public static bool NeedsFullSnapshot(int clientRevision, int packBaseRevision) =>
            clientRevision != packBaseRevision;

        /// <summary>
        /// 按观察者 AOI 与客户端现状，算出这次请求该发什么。
        /// </summary>
        /// <param name="next">目标修订的全部分块。</param>
        /// <param name="client">客户端当前持有的分块（至少要填 ChunkX/ChunkZ 与 ContentHash）。</param>
        /// <param name="viewers">观察者位置；世界单位，只读 X/Z。空列表 = 这片世界没人。</param>
        /// <param name="radius">AOI 半径：进入这个半径的分块要被发送。</param>
        /// <param name="keepRadius">保持半径：超出它才允许删除；小于半径时抬到半径。</param>
        /// <param name="chunkSize">分块边长（世界单位）。必须为正。</param>
        /// <param name="maxUpsertsPerResponse">一次请求最多发多少块；零或负数表示不设上限。</param>
        /// <param name="revision">目标修订号。</param>
        /// <param name="baseRevision">客户端当前修订号。</param>
        /// <param name="into">可选的复用计划对象；传入时先清空其三个列表再填充。</param>
        /// <exception cref="ArgumentNullException">必要参数为空。</exception>
        /// <exception cref="ArgumentOutOfRangeException">分块边长不是正数。</exception>
        public static PCGChunkDeltaPlan Build(
            IReadOnlyList<PCGChunkContent> next,
            IReadOnlyList<PCGChunkContent> client,
            IReadOnlyList<Vector3> viewers,
            float radius,
            float keepRadius,
            float chunkSize,
            int maxUpsertsPerResponse,
            int revision,
            int baseRevision,
            PCGChunkDeltaPlan into = null)
        {
            if (next == null)
                throw new ArgumentNullException(nameof(next));
            if (client == null)
                throw new ArgumentNullException(nameof(client));
            if (viewers == null)
                throw new ArgumentNullException(nameof(viewers));
            if (!(chunkSize > 1e-3f))
                throw new ArgumentOutOfRangeException(nameof(chunkSize), chunkSize, "分块边长必须是正数。");

            var plan = into ?? new PCGChunkDeltaPlan();
            plan.Upserts.Clear();
            plan.Removals.Clear();
            plan.Deferred.Clear();
            plan.Revision = revision;
            plan.BaseRevision = baseRevision;
            plan.InArea = 0;
            plan.Unchanged = 0;

            var area = ChunkWindow(viewers, Math.Max(0.0f, radius), chunkSize);
            var keep = ChunkWindow(viewers, Math.Max(radius, keepRadius), chunkSize);

            // 客户端现状按块键索引：同一个块在列表里出现两次时以最后一条为准（与"后写的覆盖先写的"一致）。
            var clientHashes = new Dictionary<long, string>(client.Count);

            for (int i = 0; i < client.Count; i++)
            {
                var held = client[i];
                if (held == null)
                    continue;

                clientHashes[held.Key] = held.ContentHash ?? string.Empty;
            }

            var nextByKey = new Dictionary<long, PCGChunkContent>(next.Count);

            for (int i = 0; i < next.Count; i++)
            {
                var chunk = next[i];
                if (chunk != null)
                    nextByKey[chunk.Key] = chunk;
            }

            var changed = new List<PCGChunkContent>();

            foreach (var pair in nextByKey)
            {
                if (!area.Contains(pair.Key))
                    continue;

                plan.InArea++;

                var chunk = pair.Value;
                string hash = chunk.EnsureHash();

                if (clientHashes.TryGetValue(pair.Key, out string heldHash) &&
                    string.Equals(heldHash, hash, StringComparison.Ordinal))
                {
                    plan.Unchanged++;
                    continue;
                }

                changed.Add(chunk);
            }

            // 距离用于预算竞争；同一个块只算一次，排序以(距离, Z, X)打破平手，
            // 于是对称网格上的完全相等不会让主元顺序决定玩家先看到哪一块。
            var order = new int[changed.Count];
            var distances = new float[changed.Count];

            for (int i = 0; i < changed.Count; i++)
            {
                order[i] = i;
                distances[i] = DistanceSquaredToNearest(changed[i], viewers, chunkSize);
            }

            Array.Sort(order, (a, b) =>
            {
                int byDistance = distances[a].CompareTo(distances[b]);
                if (byDistance != 0)
                    return byDistance;

                int byZ = changed[a].ChunkZ.CompareTo(changed[b].ChunkZ);
                return byZ != 0 ? byZ : changed[a].ChunkX.CompareTo(changed[b].ChunkX);
            });

            int budget = maxUpsertsPerResponse <= 0 ? changed.Count : maxUpsertsPerResponse;

            for (int i = 0; i < order.Length; i++)
            {
                var chunk = changed[order[i]];

                if (plan.Upserts.Count < budget)
                    plan.Upserts.Add(chunk);
                else
                    plan.Deferred.Add(chunk);
            }

            // 删除：客户端持有的块，只要出了保持窗口，或目标版本里已经不存在了，就必须清掉。
            // 没有观察者也是合法状态（这片世界没人），此时保持窗口为空、全部收回。
            foreach (var pair in clientHashes)
            {
                if (!keep.Contains(pair.Key) || !nextByKey.ContainsKey(pair.Key))
                    plan.Removals.Add(pair.Key);
            }

            plan.Removals.Sort();

            return plan;
        }

        /// <summary>分块坐标是否在任一观察者的窗口里（供调用方做单块查询）。</summary>
        public static bool IsInWindow(
            int chunkX, int chunkZ, IReadOnlyList<Vector3> viewers, float radius, float chunkSize)
        {
            if (viewers == null || !(chunkSize > 1e-3f))
                return false;

            long key = PCGChunkKey.Of(chunkX, chunkZ);
            return ChunkWindow(viewers, Math.Max(0.0f, radius), chunkSize).Contains(key);
        }

        /// <summary>按观察者 AOI 列出视野里的全部分块键（补块请求要逐块判断缺与旧）。</summary>
        public static HashSet<long> KeysInWindow(
            IReadOnlyList<Vector3> viewers, float radius, float chunkSize)
        {
            if (viewers == null || !(chunkSize > 1e-3f))
                return new HashSet<long>();

            return ChunkWindow(viewers, Math.Max(0.0f, radius), chunkSize);
        }

        /// <summary>分块中心到最近观察者的距离平方（按块键计算，补块请求据此由近到远排序）。</summary>
        public static float DistanceSquaredToNearest(
            long key, IReadOnlyList<Vector3> viewers, float chunkSize)
        {
            if (viewers == null || viewers.Count == 0)
                return float.PositiveInfinity;

            float centreX = (PCGChunkKey.XOf(key) + 0.5f) * chunkSize;
            float centreZ = (PCGChunkKey.ZOf(key) + 0.5f) * chunkSize;
            float nearest = float.MaxValue;

            for (int i = 0; i < viewers.Count; i++)
            {
                float dx = viewers[i].X - centreX;
                float dz = viewers[i].Z - centreZ;
                float distance = dx * dx + dz * dz;

                if (distance < nearest)
                    nearest = distance;
            }

            return nearest;
        }

        /// <summary>
        /// 每个观察者自己的分块，朝四周各长出 <c>ceil(radius / chunkSize)</c> 块。
        /// </summary>
        /// <remarks>
        /// 与 <c>PCGCellStreaming.ViewerRects</c> 同一口径：窗口只取决于观察者站在哪一块里，
        /// 于是他在块内走动不会产生新窗口，接缝也就不会反复触发重发。
        /// </remarks>
        private static HashSet<long> ChunkWindow(IReadOnlyList<Vector3> viewers, float radius, float chunkSize)
        {
            var set = new HashSet<long>();
            int steps = (int)MathF.Ceiling(radius / chunkSize);

            for (int i = 0; i < viewers.Count; i++)
            {
                int chunkX = (int)MathF.Floor(viewers[i].X / chunkSize);
                int chunkZ = (int)MathF.Floor(viewers[i].Z / chunkSize);

                for (int z = chunkZ - steps; z <= chunkZ + steps; z++)
                    for (int x = chunkX - steps; x <= chunkX + steps; x++)
                        set.Add(PCGChunkKey.Of(x, z));
            }

            return set;
        }

        private static float DistanceSquaredToNearest(
            PCGChunkContent chunk, IReadOnlyList<Vector3> viewers, float chunkSize) =>
            DistanceSquaredToNearest(chunk.Key, viewers, chunkSize);
    }

    /// <summary>
    /// 一份"向服务端补要视野内缺失/过期分块"的请求内容（纯数据，客户端侧组装）。
    /// </summary>
    /// <remarks>
    /// 基线 0 的 AOI 子包只描述视野里的那几块，其余块的内容停在上一修订，而账本已经前进。
    /// 若把这些旧块当成"已持有当前修订"报给服务端，服务端的 diff 会跳过它们，玩家走进
    /// 视野时看到的仍是旧内容。所以请求分两份：确实属于当前修订的块（<see cref="HeldCurrent"/>），
    /// 和视野内缺失或过期的块（<see cref="Needed"/>）。
    /// </remarks>
    public sealed class PCGLiveChunkRequestPlan
    {
        /// <summary>这份请求所基于的已应用修订号。</summary>
        public int AppliedRevision;

        /// <summary>持有且内容属于当前修订的分块键；按块键排序。</summary>
        public readonly List<long> HeldCurrent = new List<long>();

        /// <summary>视野内缺失或停在旧修订的分块键；按距离由近到远。</summary>
        public readonly List<long> Needed = new List<long>();

        /// <summary>视野内从未持有的分块数（不受请求预算截断）。</summary>
        public int Missing;

        /// <summary>视野内持有但内容停在旧修订的分块数（不受请求预算截断）。</summary>
        public int Stale;

        /// <summary>
        /// 视野之外、但在预取半径之内的分块数（只统计真正排进 <see cref="Needed"/> 的那些）。
        /// </summary>
        /// <remarks>
        /// 预取是"走进去之前先备好"：它永远排在视野内的块之后，所以预算不够时先掉的一定是它。
        /// </remarks>
        public int Prefetched;

        /// <summary>请求是否无需发送（视野内都是当前内容）。</summary>
        public bool IsEmpty => Needed.Count == 0;

        /// <summary>一行摘要（日志与诊断用）。</summary>
        public string Summary() =>
            $"rev {AppliedRevision}: 要 {Needed.Count} 块（缺 {Missing}，旧 {Stale}，预取 {Prefetched}），" +
            $"持有当前 {HeldCurrent.Count} 块";
    }

    /// <summary>客户端补块请求的组装：从账本的已应用快照与视野算出要哪些块。</summary>
    public static class PCGLiveChunkRequests
    {
        /// <summary>
        /// 按账本现状与观察者 AOI 算一份补块请求。
        /// </summary>
        /// <param name="ledger">已落地账本；提供已应用修订、持有块与每块所属修订。</param>
        /// <param name="viewers">观察者位置（世界单位）。</param>
        /// <param name="radius">AOI 半径：进入这个半径的分块才算要看。</param>
        /// <param name="chunkSize">分块边长（世界单位）。必须为正。</param>
        /// <param name="maxNeeded">一次最多要多少块；零或负数表示不设上限。</param>
        /// <param name="into">可选的复用计划对象；传入时先清空再填充。</param>
        /// <param name="prefetchRadius">
        /// 预取半径（世界单位）：大于 <paramref name="radius"/> 时，多出来的那一圈分块也进请求，
        /// 但永远排在视野内的块之后。零或小于 <paramref name="radius"/> 表示不预取。
        /// </param>
        /// <exception cref="ArgumentNullException">必要参数为空。</exception>
        /// <exception cref="ArgumentOutOfRangeException">分块边长不是正数。</exception>
        public static PCGLiveChunkRequestPlan Build(
            PCGLiveApplyLedger ledger,
            IReadOnlyList<Vector3> viewers,
            float radius,
            float chunkSize,
            int maxNeeded,
            PCGLiveChunkRequestPlan into = null,
            float prefetchRadius = 0f)
        {
            if (ledger == null)
                throw new ArgumentNullException(nameof(ledger));
            if (viewers == null)
                throw new ArgumentNullException(nameof(viewers));
            if (!(chunkSize > 1e-3f))
                throw new ArgumentOutOfRangeException(nameof(chunkSize), chunkSize, "分块边长必须是正数。");

            var plan = into ?? new PCGLiveChunkRequestPlan();
            plan.AppliedRevision = ledger.AppliedRevision;
            plan.HeldCurrent.Clear();
            plan.Needed.Clear();
            plan.Missing = 0;
            plan.Stale = 0;
            plan.Prefetched = 0;

            var current = ledger.SnapshotCurrent();

            for (int i = 0; i < current.Count; i++)
                plan.HeldCurrent.Add(current[i].Key);

            // 视野内（必须）与预取环（可选）分开算：预算不够时先掉预取，
            // 而不是"离得近的预取块挤掉离得远的视野内块"。
            bool prefetch = prefetchRadius > radius;

            var mustWindow = PCGChunkDistribution.KeysInWindow(viewers, radius, chunkSize);
            var window = prefetch
                ? PCGChunkDistribution.KeysInWindow(viewers, prefetchRadius, chunkSize)
                : mustWindow;

            var candidates = new List<long>(window.Count);

            foreach (long key in window)
            {
                if (ledger.IsCurrent(key))
                    continue;

                candidates.Add(key);

                if (!mustWindow.Contains(key))
                    continue; // 预取环的计数在预算之后再做：被截掉的预取块没有发生。

                // 视野里没见过的块与停在旧修订的块都要补；两者分开计数只是为了让日志
                // 能区分"从没收到"和"收到了旧一版"。
                if (ledger.IsStale(key))
                    plan.Stale++;
                else
                    plan.Missing++;
            }

            // 预算竞争按距离由近到远；与增量计划同一口径，最近的块先到。
            var order = new int[candidates.Count];
            var distances = new float[candidates.Count];
            var inMust = new bool[candidates.Count];

            for (int i = 0; i < candidates.Count; i++)
            {
                order[i] = i;
                distances[i] = PCGChunkDistribution.DistanceSquaredToNearest(
                    candidates[i], viewers, chunkSize);
                inMust[i] = mustWindow.Contains(candidates[i]);
            }

            Array.Sort(order, (a, b) =>
            {
                // 视野内的块永远先于预取环：预取是余量，不是需求。
                if (inMust[a] != inMust[b])
                    return inMust[a] ? -1 : 1;

                int byDistance = distances[a].CompareTo(distances[b]);
                if (byDistance != 0)
                    return byDistance;

                int byZ = PCGChunkKey.ZOf(candidates[a]).CompareTo(PCGChunkKey.ZOf(candidates[b]));
                return byZ != 0
                    ? byZ
                    : PCGChunkKey.XOf(candidates[a]).CompareTo(PCGChunkKey.XOf(candidates[b]));
            });

            int budget = maxNeeded <= 0 ? order.Length : Math.Min(maxNeeded, order.Length);

            for (int i = 0; i < budget; i++)
            {
                int candidate = order[i];
                plan.Needed.Add(candidates[candidate]);

                if (!inMust[candidate])
                    plan.Prefetched++;
            }

            return plan;
        }
    }
}
