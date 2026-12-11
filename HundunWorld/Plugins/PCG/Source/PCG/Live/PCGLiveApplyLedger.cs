// PCG 插件 - 增量内容的落地账本（先暂存、后原子切换）
// 属于 FlaxEngine PCG 插件。见 docs/PCG_LIVE_WORLD_M3_2026-12-07.md §5。
//
// 服务端按 AOI 分多条消息发一版内容，客户端必然**先收到一半**。如果收到一块就生成一块，
// 玩家会现场看到"半个春天地面、半个冬天地面"，而且中途断线就永久停在这份混合世界里——
// 这种状态没有任何修订号能描述，也就没法被下一次补发修正。
//
// 所以落地必须先暂存、后切换：所有块进 staging，收齐（或服务端显式说"这版就这些"）才
// 一次性写进 applied 并递增修订号。中断等于什么都没发生，下一版仍从干净的旧版开始。
//
// 两条拒绝规则同样是安全属性而不是洁癖：
//   * revision ≤ 已应用修订号 —— 回放/降级攻击，或乱序消息；两者都不能落地。
//   * baseRevision ≠ 已应用修订号 —— 客户端错过了一版，增量是在错误的基线上叠加。
// 被拒时 staged 全部丢弃，客户端仍停在旧版，下一次可以请求整包。
//
// "整包快照"是这条规则的唯一例外：客户端错过几版之后，唯一的修法就是收一份完整状态
// 整体替换，而不是永远卡在"基线不连续"上。快照仍受 revision 只增的约束（不能回放），
// 提交时把不在快照里的旧块一并删掉——否则重同步之后上一季的分块会永远留在世界里。
//
// 快照由包上的 Snapshot 标志**显式声明**，不能只看 baseRevision = 0：服务端把一份整包
// 快照按 AOI 裁给某个玩家之后，子包仍然带基线 0，但它只描述视野里的那几块。若把它当成
// 快照，玩家视野之外的整片世界会在提交时被当作"快照里没有"而删掉。
//
// 因此账本还要记住**每块最后一次确认的修订号**：AOI 子包只推进它带到的块，其余块的内容
// 仍停在上一修订。否则修订号已经前进，客户端就会把这些旧块当成"已持有当前修订"报给
// 服务端，补块请求永远要不到它们（见 PCGLiveChunkRequests）。

using System;
using System.Collections.Generic;

namespace PCG.Live
{
    /// <summary>落地账本的状态。</summary>
    public enum PCGLiveApplyState
    {
        /// <summary>没有正在接收的版本。</summary>
        Idle = 0,

        /// <summary>正在暂存一块已授权版本的分块。</summary>
        Staging = 1,

        /// <summary>服务端已声明这一版收齐，可以提交。</summary>
        Complete = 2,
    }

    /// <summary>
    /// 客户端侧的增量落地账本：暂存一版、原子提交、拒绝回放与断裂基线。
    /// </summary>
    /// <remarks>
    /// 刻意不碰引擎：它只维护"客户端现在持有哪一版、哪些块、每块的哈希"，
    /// 真正的体积重建由客户端桥在 <see cref="TryCommit"/> 返回的列表上做。
    /// 这样这套规则可以离屏逐条钉住，而不是只能在 PIE 里肉眼观察"好像没有混季"。
    /// </remarks>
    public sealed class PCGLiveApplyLedger
    {
        private readonly Dictionary<long, PCGChunkContent> _applied = new Dictionary<long, PCGChunkContent>();
        private readonly Dictionary<long, int> _appliedRevisions = new Dictionary<long, int>();
        private readonly Dictionary<long, PCGChunkContent> _staging = new Dictionary<long, PCGChunkContent>();
        private readonly List<long> _stagedRemovals = new List<long>();

        /// <summary>已应用的修订号；0 表示还没应用过任何一版。</summary>
        public int AppliedRevision { get; private set; }

        /// <summary>已应用的包 id（空表示还没应用过）。</summary>
        public string AppliedPackId { get; private set; } = string.Empty;

        /// <summary>已应用版本的气候内容键。</summary>
        public string AppliedClimateKey { get; private set; } = string.Empty;

        /// <summary>当前状态。</summary>
        public PCGLiveApplyState State { get; private set; } = PCGLiveApplyState.Idle;

        /// <summary>最近一次提交是否为整包快照（快照整体替换了已应用集合；AOI 子包不算）。</summary>
        public bool AppliedSnapshot { get; private set; }

        /// <summary>已持有的分块数。</summary>
        public int AppliedChunkCount => _applied.Count;

        /// <summary>正在暂存的分块数。</summary>
        public int StagedChunkCount => _staging.Count;

        /// <summary>正在暂存的分块键（诊断用）。</summary>
        public IReadOnlyCollection<long> StagedKeys => _staging.Keys;

        /// <summary>
        /// 开始接收一版。基线不连续或修订号不前进时拒绝，并保持旧版不变。
        /// </summary>
        /// <param name="revision">目标修订号。</param>
        /// <param name="packId">包 id，进日志与审计。</param>
        /// <param name="baseRevision">包声明的基线修订号；0 表示不基于某个客户端版本（快照或它的 AOI 子包）。</param>
        /// <param name="snapshot">包是否声明自己是**整包快照**（完整世界状态）；AOI 裁剪出的子包必须为 false。</param>
        /// <param name="climateKey">这一版的气候内容键。</param>
        /// <param name="error">拒绝原因；成功时为 null。</param>
        public bool Begin(
            int revision, string packId, int baseRevision, bool snapshot, string climateKey, out string error)
        {
            error = null;

            if (revision <= 0)
            {
                error = $"修订号 {revision} 不合法（必须为正）。";
                return false;
            }

            if (revision <= AppliedRevision)
            {
                error = $"拒绝回放：已应用修订 {AppliedRevision}，收到的是 {revision}。";
                return false;
            }

            // 整包快照声明"不基于任何客户端版本"，所以它的基线必须是 0。
            // 基线非零却自称快照是自相矛盾的，不能靠猜哪一半是真的。
            if (snapshot && baseRevision != 0)
            {
                error = $"整包快照声明了基线 {baseRevision}，快照的基线必须是 0。";
                return false;
            }

            // 整包快照可以从任意已应用修订重同步。这不是放宽基线校验，而是换成另一条更严的
            // 语义——提交时整体替换已应用集合，快照里没有的块一律作废，于是客户端不会留下
            // 半新半旧的混季世界。
            //
            // 基线 0 但**不是**快照的是部分包：服务端从整包快照里按 AOI 裁出来的子包。
            // 它只描述自己带的那几块，因此只能覆盖、不能替换；把它当快照会让玩家视野之外的
            // 分块全部被删掉。非零基线仍然必须严格连续。
            if (!snapshot && baseRevision != 0 && baseRevision != AppliedRevision)
            {
                error = $"基线不连续：已应用 {AppliedRevision}，包声明基线 {baseRevision}；" +
                        "应请求整包而不是在错误基线上叠加增量。";
                return false;
            }

            _staging.Clear();
            _stagedRemovals.Clear();
            _pendingRevision = revision;
            _pendingPackId = packId ?? string.Empty;
            _pendingClimateKey = climateKey ?? string.Empty;
            _pendingSnapshot = snapshot;

            // 增量包（基线 = 已应用修订）声明其余块在新修订下仍然有效；基线 0 的部分包只
            // 描述它带到的块，碰不到的块不能跟着前进，否则它们的旧内容会被当成新内容。
            _pendingPromoteAll = !snapshot && baseRevision != 0;
            State = PCGLiveApplyState.Staging;

            return true;
        }

        private int _pendingRevision;
        private string _pendingPackId = string.Empty;
        private string _pendingClimateKey = string.Empty;
        private bool _pendingSnapshot;
        private bool _pendingPromoteAll;

        /// <summary>
        /// 暂存一块内容；哈希与字段不符、或块键重复到互相矛盾时拒绝。
        /// </summary>
        /// <remarks>
        /// 同一个块重复到达是正常的（服务端重试、多条消息重叠），后到的覆盖先到的；
        /// 但如果后到的那块声明哈希与自身字段不符，说明它在传输或签署环节被动过，
        /// 这时拒绝**整次暂存**比"跳过这一块"安全：跳过会让一版内容静默地少一块。
        /// </remarks>
        public bool Accept(PCGChunkContent chunk, out string error)
        {
            error = null;

            if (chunk == null)
            {
                error = "分块为空。";
                return false;
            }

            if (State != PCGLiveApplyState.Staging)
            {
                error = $"当前状态是 {State}，没有可以接收分块的版本。";
                return false;
            }

            string computed = chunk.ComputeHash();

            if (!string.IsNullOrEmpty(chunk.ContentHash) &&
                !string.Equals(chunk.ContentHash, computed, StringComparison.Ordinal))
            {
                error = $"分块 ({chunk.ChunkX},{chunk.ChunkZ}) 的内容哈希不符：声明 {chunk.ContentHash}，算出 {computed}。";
                return false;
            }

            chunk.ContentHash = computed;
            _staging[chunk.Key] = chunk;
            return true;
        }

        /// <summary>服务端声明这一版的分块已经发完，并给出要删除的块。</summary>
        public void MarkComplete(IEnumerable<long> removals)
        {
            if (State != PCGLiveApplyState.Staging)
                return;

            _stagedRemovals.Clear();

            if (removals != null)
            {
                foreach (long key in removals)
                {
                    // 同一版里既"发"又"删"是自相矛盾的；删除让位给发送的那一块。
                    if (!_staging.ContainsKey(key) && !_stagedRemovals.Contains(key))
                        _stagedRemovals.Add(key);
                }
            }

            State = PCGLiveApplyState.Complete;
        }

        /// <summary>
        /// 把暂存的一版原子地写进账本。未声明收齐时拒绝（半版内容永不落地）。
        /// </summary>
        /// <param name="upserts">本次真正写进账本的分块。</param>
        /// <param name="removals">本次要从场景里清掉的块键。</param>
        /// <param name="error">拒绝原因；成功时为 null。</param>
        public bool TryCommit(
            out List<PCGChunkContent> upserts, out List<long> removals, out string error)
        {
            upserts = new List<PCGChunkContent>();
            removals = new List<long>();
            error = null;

            if (State != PCGLiveApplyState.Complete)
            {
                error = $"这一版还没收齐（状态 {State}），拒绝落地。";
                return false;
            }

            var removedNow = new HashSet<long>();

            if (_pendingSnapshot)
            {
                // 快照是"客户端现在应该拥有的全部内容"：不在里面的已应用块不再有内容。
                // 只覆盖同名的块是不够的——上一版独有的分块会永远留在世界里。
                foreach (var pair in _applied)
                {
                    if (_staging.ContainsKey(pair.Key) || _stagedRemovals.Contains(pair.Key))
                        continue;

                    removedNow.Add(pair.Key);
                    removals.Add(pair.Key);
                }

                _applied.Clear();
                _appliedRevisions.Clear();
            }

            foreach (var pair in _staging)
            {
                _applied[pair.Key] = pair.Value;
                _appliedRevisions[pair.Key] = _pendingRevision;
                upserts.Add(pair.Value);
            }

            if (_pendingPromoteAll)
            {
                // 增量包只带变过的块；没带到的块内容没变，在新修订下依旧是有效内容。
                foreach (var pair in _applied)
                    _appliedRevisions[pair.Key] = _pendingRevision;
            }

            for (int i = 0; i < _stagedRemovals.Count; i++)
            {
                long key = _stagedRemovals[i];
                _applied.Remove(key);
                _appliedRevisions.Remove(key);

                if (removedNow.Add(key))
                    removals.Add(key);
            }

            // 输出顺序稳定，客户端桥的日志与测试才能逐条比对。
            upserts.Sort((a, b) => a.ChunkZ != b.ChunkZ ? a.ChunkZ.CompareTo(b.ChunkZ) : a.ChunkX.CompareTo(b.ChunkX));
            removals.Sort();

            AppliedRevision = _pendingRevision;
            AppliedPackId = _pendingPackId;
            AppliedClimateKey = _pendingClimateKey;
            AppliedSnapshot = _pendingSnapshot;
            _pendingSnapshot = false;
            _pendingPromoteAll = false;
            _staging.Clear();
            _stagedRemovals.Clear();
            State = PCGLiveApplyState.Idle;

            return true;
        }

        /// <summary>
        /// 把账本清回"从未应用过任何一版"（换世界、重载关卡、重新登录）。
        /// </summary>
        /// <remarks>
        /// <para>
        /// 这不是 <see cref="Abandon"/> 的别名：放弃只丢暂存，已应用修订仍然是下一版的基线；
        /// 而换世界之后，新世界的修订号是**从头开始**的。账本若留在旧修订上，新世界的第一版
        /// （rev=1）会撞上"拒绝回放：已应用修订 37"，于是每一版都被拒、客户端永远停在上一个世界的内容里，
        /// 日志里只有一条看起来像是服务端在重放的警告。
        /// </para>
        /// <para>
        /// 清空之后 <see cref="AppliedRevision"/> 回到 0，下一次 <see cref="Begin"/> 接受任意正修订；
        /// 同时清掉已应用块与每块修订号，<see cref="SnapshotApplied"/> 不再把旧世界的分块报成"已持有"。
        /// </para>
        /// </remarks>
        public void Reset()
        {
            _applied.Clear();
            _appliedRevisions.Clear();
            _staging.Clear();
            _stagedRemovals.Clear();

            _pendingRevision = 0;
            _pendingPackId = string.Empty;
            _pendingClimateKey = string.Empty;
            _pendingSnapshot = false;
            _pendingPromoteAll = false;

            AppliedRevision = 0;
            AppliedPackId = string.Empty;
            AppliedClimateKey = string.Empty;
            AppliedSnapshot = false;
            State = PCGLiveApplyState.Idle;
        }

        /// <summary>放弃正在暂存的一版（断线、校验失败、切区）；已应用版本不变。</summary>
        public void Abandon()
        {
            _staging.Clear();
            _stagedRemovals.Clear();
            _pendingRevision = 0;
            _pendingPackId = string.Empty;
            _pendingClimateKey = string.Empty;
            _pendingSnapshot = false;
            _pendingPromoteAll = false;
            State = PCGLiveApplyState.Idle;
        }

        /// <summary>客户端当前是否持有这一块、且哈希一致。</summary>
        public bool Holds(long key, string contentHash)
        {
            return _applied.TryGetValue(key, out var chunk) &&
                   string.Equals(chunk.ContentHash, contentHash, StringComparison.Ordinal);
        }

        /// <summary>取一块已应用内容；没有时返回 false。</summary>
        public bool TryGetApplied(long key, out PCGChunkContent chunk) => _applied.TryGetValue(key, out chunk);

        /// <summary>这块内容最后一次被确认的修订号；没有这块时返回 0。</summary>
        public int AppliedRevisionOf(long key) =>
            _appliedRevisions.TryGetValue(key, out int revision) ? revision : 0;

        /// <summary>这块是否已持有、且内容属于当前已应用修订。</summary>
        public bool IsCurrent(long key) =>
            _appliedRevisions.TryGetValue(key, out int revision) && revision == AppliedRevision;

        /// <summary>
        /// 这块是否已持有、但内容停在更早的修订（AOI 子包没覆盖到它）。
        /// 它仍能显示，只是它描述的是旧一版的世界，需要向服务端补要。
        /// </summary>
        public bool IsStale(long key) =>
            _appliedRevisions.TryGetValue(key, out int revision) && revision < AppliedRevision;

        /// <summary>持有且内容属于当前修订的分块数。</summary>
        public int CurrentChunkCount
        {
            get
            {
                int count = 0;

                foreach (var pair in _appliedRevisions)
                    if (pair.Value == AppliedRevision)
                        count++;

                return count;
            }
        }

        /// <summary>持有且内容属于当前修订的分块（补块请求的"我确实有这些"）；按块键排序。</summary>
        public List<PCGChunkContent> SnapshotCurrent()
        {
            var list = new List<PCGChunkContent>(_applied.Count);

            foreach (var pair in _applied)
            {
                if (_appliedRevisions.TryGetValue(pair.Key, out int revision) && revision == AppliedRevision)
                    list.Add(pair.Value);
            }

            list.Sort((a, b) => a.ChunkZ != b.ChunkZ ? a.ChunkZ.CompareTo(b.ChunkZ) : a.ChunkX.CompareTo(b.ChunkX));
            return list;
        }

        /// <summary>已应用的分块列表（服务端对账、诊断页用）；按块键排序。</summary>
        public List<PCGChunkContent> SnapshotApplied()
        {
            var list = new List<PCGChunkContent>(_applied.Values);
            list.Sort((a, b) => a.ChunkZ != b.ChunkZ ? a.ChunkZ.CompareTo(b.ChunkZ) : a.ChunkX.CompareTo(b.ChunkX));

            // 返回副本而不是内部字典的值集合：调用方拿它去请求补发时会遍历很久，
            // 期间来一版新内容不应该让枚举抛"集合已修改"。
            return list;
        }

        /// <summary>一行摘要（诊断页用）。</summary>
        public string Describe() =>
            $"rev={AppliedRevision} pack={(string.IsNullOrEmpty(AppliedPackId) ? "-" : AppliedPackId)} " +
            $"块={_applied.Count}（旧版={_applied.Count - CurrentChunkCount}） 暂存={_staging.Count} 状态={State} " +
            $"快照={(AppliedSnapshot ? "是" : "否")} 气候={AppliedClimateKey}";
    }
}
