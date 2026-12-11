// PCG 插件 - 客户端内容缓存：按内容哈希缓存已落地的分块，避免重发/重算。
// 属于 FlaxEngine PCG 插件。见 docs/PCG_LIVE_WORLD_M3_2026-12-07.md §5.4、
// docs/PCG_LIVE_WORLD_M5_2026-12-10.md §3。

using System;
using System.Collections.Generic;

namespace PCG.Live
{
    /// <summary>
    /// 按内容哈希缓存的分块内容。命中时客户端不必重新编译图、不必重新跑生成。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 缓存键只用 <see cref="PCGChunkContent.ContentHash"/>，不混修订号：同一内容在不同修订里
    /// 出现时仍然是一份内容，复用是安全的。
    /// </para>
    /// <para>
    /// 上限有两条，必须一起看：<b>条数</b>（一个世界有多少块）与<b>字节</b>（每块都带内嵌图 JSON，
    /// 条数相同不代表内存相同）。只按条数限制时，一版带整份大图的包能让几个块就吃掉几百 MB——
    /// 这正是 UE5 <c>pcg.Cache.Runtime.MemoryBudgetMB</c> 存在的理由。两条上限任一触发都按 LRU
    /// 淘汰最久未用的条目。
    /// </para>
    /// <para>
    /// 单条超过字节上限时**不缓存**（计入 <see cref="RejectedOversize"/>），而不是"先塞进去再淘汰"：
    /// 后者会把整个缓存清空、只留下那一条，下一次命中又立刻把它挤掉，读起来像缓存完全失效。
    /// </para>
    /// </remarks>
    public sealed class PCGLiveContentCache
    {
        private readonly int _capacity;
        private readonly long _maxBytes;
        private readonly Dictionary<string, LinkedListNode<CacheEntry>> _index =
            new Dictionary<string, LinkedListNode<CacheEntry>>(StringComparer.Ordinal);
        private readonly LinkedList<CacheEntry> _lru = new LinkedList<CacheEntry>();

        private long _bytes;

        /// <summary>创建缓存。</summary>
        /// <param name="capacity">最多缓存多少条（必须为正）。</param>
        /// <param name="maxBytes">字节上限；0 表示只按条数限制。</param>
        public PCGLiveContentCache(int capacity, long maxBytes = 0)
        {
            if (capacity <= 0)
                throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "缓存容量必须为正。");

            if (maxBytes < 0)
                throw new ArgumentOutOfRangeException(nameof(maxBytes), maxBytes, "字节上限不能为负。");

            _capacity = capacity;
            _maxBytes = maxBytes;
        }

        /// <summary>条数上限。</summary>
        public int Capacity => _capacity;

        /// <summary>字节上限；0 表示不设限。</summary>
        public long MaxBytes => _maxBytes;

        /// <summary>当前条数。</summary>
        public int Count => _index.Count;

        /// <summary>当前估算占用字节（见 <see cref="PCGChunkContent.EstimateBytes"/>）。</summary>
        public long Bytes => _bytes;

        /// <summary>命中次数。</summary>
        public long Hits { get; private set; }

        /// <summary>未命中次数（含空键）。</summary>
        public long Misses { get; private set; }

        /// <summary>因上限被淘汰的条数。</summary>
        public long Evictions { get; private set; }

        /// <summary>单条超过字节上限、因而没有进缓存的次数。</summary>
        public long RejectedOversize { get; private set; }

        /// <summary>当前是否持有某块内容。</summary>
        public bool Contains(string contentHash) =>
            !string.IsNullOrEmpty(contentHash) && _index.ContainsKey(contentHash);

        /// <summary>取回缓存的内容；未命中返回 null。</summary>
        public PCGChunkContent Get(string contentHash)
        {
            if (string.IsNullOrEmpty(contentHash))
            {
                Misses++;
                return null;
            }

            if (!_index.TryGetValue(contentHash, out var node))
            {
                Misses++;
                return null;
            }

            // 命中：提到 LRU 头部。
            _lru.Remove(node);
            _lru.AddFirst(node);
            Hits++;
            return node.Value.Content;
        }

        /// <summary>
        /// 写入缓存；超过条数或字节上限时淘汰最久未用。
        /// </summary>
        /// <remarks>
        /// 已存在同一哈希时用新对象替换（内容相同，但调用方可能改了参数对象的引用），
        /// 占用按差值调整，不重复计一次淘汰。
        /// </remarks>
        public void Put(PCGChunkContent content)
        {
            if (content == null)
                return;

            string hash = content.ContentHash;
            if (string.IsNullOrEmpty(hash))
                hash = content.EnsureHash();

            long size = content.EstimateBytes();

            if (_maxBytes > 0 && size > _maxBytes)
            {
                // 单条就超预算：不塞进来。否则它会把其余条目全部挤掉，而它自己也留不住。
                RejectedOversize++;

                if (_index.TryGetValue(hash, out var oversized))
                    Remove(oversized);

                return;
            }

            if (_index.TryGetValue(hash, out var existing))
            {
                _bytes -= existing.Value.Bytes;
                existing.Value.Content = content;
                existing.Value.Bytes = size;
                _bytes += size;

                _lru.Remove(existing);
                _lru.AddFirst(existing);
                EvictOversizeOverflow();
                return;
            }

            var entry = new CacheEntry { Hash = hash, Content = content, Bytes = size };
            var node = _lru.AddFirst(entry);
            _index[hash] = node;
            _bytes += size;

            EvictOversizeOverflow();
        }

        /// <summary>清空缓存；统计量一并清零（诊断页读的是一段时间内的读数，不是终身计数）。</summary>
        public void Clear()
        {
            _index.Clear();
            _lru.Clear();
            _bytes = 0;
            Hits = 0;
            Misses = 0;
            Evictions = 0;
            RejectedOversize = 0;
        }

        /// <summary>一行摘要（诊断页用）。</summary>
        public string Describe() =>
            $"条 {_index.Count}/{_capacity}" +
            (_maxBytes > 0
                ? $"，占用 {_bytes / (1024.0 * 1024.0):0.0}/{_maxBytes / (1024.0 * 1024.0):0.0} MB"
                : $"，占用 {_bytes / (1024.0 * 1024.0):0.0} MB（不设上限）") +
            $"，命中 {Hits}，未中 {Misses}，淘汰 {Evictions}，超大拒收 {RejectedOversize}";

        private void EvictOversizeOverflow()
        {
            while (_index.Count > _capacity || (_maxBytes > 0 && _bytes > _maxBytes))
            {
                var tail = _lru.Last;

                if (tail == null)
                    break;

                Remove(tail);
                Evictions++;
            }
        }

        private void Remove(LinkedListNode<CacheEntry> node)
        {
            _bytes -= node.Value.Bytes;
            _lru.Remove(node);
            _index.Remove(node.Value.Hash);
        }

        private sealed class CacheEntry
        {
            public string Hash = string.Empty;
            public PCGChunkContent Content;
            public long Bytes;
        }
    }
}
