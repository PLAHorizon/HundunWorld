// PCG 插件 - 生产端的生成结果缓存：同一份生成输入只解析/编译一次。
// 属于 FlaxEngine PCG 插件。见 docs/PCG_LIVE_WORLD_M5_2026-12-10.md §17。
//
// 缓存键来自 PCGLiveGenerationCacheKey：图身份（内嵌图优先）、种子、气候内容键与参数。
// 键里**没有分块坐标**，这不是漏了：插件的随机流以 (seed, 节点 id, 点下标) 为键，
// 分区时 seed 是跨格共享的（见 PCGPartitionRunner 的说明），所以同一片世界的每一格
// 生成输入完全相同——4096 个分块共用一份"图能不能跑"的结论，正是这里要缓存的东西。
//
// 缓存的不是点云或网格（服务端刻意不算生成，见 M3 §4），而是**生成前的那些贵动作**：
// 解析内嵌图 JSON、编译校验、结构哈希。内容哈希不能进缓存，因为协议规定它含分块坐标。

using System;
using System.Collections.Generic;

namespace PCG.Live
{
    /// <summary>
    /// 一次"生成前校验"的结论：同一份输入永远得到同一份结论，所以可以跨分块复用。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="Ok"/> 为假时结论同样值得缓存：一份解析不过的内嵌图，在它被改好之前
    /// 每次构建都会撞同一堵墙；反复解析一份几 MB 的坏 JSON 只为了让日志再刷一遍同样的错。
    /// 改好之后 <see cref="PCGLiveGenerationCacheKey"/> 会变（内嵌图全文进了键），所以
    /// "缓存了失败"不会让修好的图继续被拒。
    /// </para>
    /// <para>
    /// <see cref="Verified"/> 区分两种"通过"：内嵌图是服务端真的解析并编译过的（真），
    /// 只有图名的分块服务端手上一份文件都没有，只能说"无需验证"（假）。
    /// 把这两者混成一个 bool，会让"服务端验过"与"服务端没得验"在审计里长得一模一样。
    /// </para>
    /// </remarks>
    public sealed class PCGLiveGenerationOutcome
    {
        /// <summary>缓存键（<see cref="PCGLiveGenerationCacheKey.For"/> 的输出）。</summary>
        public string Key = string.Empty;

        /// <summary>这份输入能不能产出内容（解析 + 编译是否通过）。</summary>
        public bool Ok;

        /// <summary>服务端是否真的解析/编译过（内嵌图 = 真；只有图名 = 假）。</summary>
        public bool Verified;

        /// <summary>不通过的原因；<see cref="Ok"/> 为真时为空。</summary>
        public string Error = string.Empty;

        /// <summary>图的结构哈希（<c>PCGGraphCompiler.ComputeStructuralHash</c>）；未验证时为 0。</summary>
        public int StructuralHash;

        /// <summary>图的节点数；未验证时为 0。</summary>
        public int NodeCount;

        /// <summary>这一条在内存里的估算字节数。</summary>
        public long Bytes;

        /// <summary>一行摘要（日志与诊断用）。</summary>
        public string Describe() =>
            Ok
                ? (Verified ? $"已编译 {NodeCount} 节点，结构 {StructuralHash}" : "仅有图名，未验证")
                : $"不可用：{Error}";

        /// <summary>按字段估算占用字节（键 + 错误串 + 固定开销）。</summary>
        public static long EstimateBytes(string key, string error)
        {
            long size = 192;
            size += TextBytes(key);
            size += TextBytes(error);
            return size;
        }

        private static long TextBytes(string value) =>
            string.IsNullOrEmpty(value) ? 0L : value.Length * 2L;
    }

    /// <summary>
    /// 生成结果的有界缓存：键 = 生成输入，值 = 解析/编译结论。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 上限与 <see cref="PCGLiveContentCache"/> 同一口径，必须**条数与字节一起看**：
    /// 一条结论本身很小，但键里含整份内嵌图全文，条数相同不代表占用相同。
    /// 单条超过字节上限时不入缓存（计入 <see cref="RejectedOversize"/>），
    /// 而不是"先塞进去再淘汰"——后者会把整张表清空到只剩那一条。
    /// </para>
    /// <para>
    /// 命中返回的是缓存里那一份对象，<b>调用方不要改它</b>：它被所有同键分块共享。
    /// </para>
    /// </remarks>
    public sealed class PCGLiveGenerationCache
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
        /// <exception cref="ArgumentOutOfRangeException">容量不是正数，或字节上限为负。</exception>
        public PCGLiveGenerationCache(int capacity, long maxBytes = 0)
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

        /// <summary>当前估算占用字节。</summary>
        public long Bytes => _bytes;

        /// <summary>命中次数（含"缓存了一份失败结论"的命中）。</summary>
        public long Hits { get; private set; }

        /// <summary>未命中次数（含空键）。</summary>
        public long Misses { get; private set; }

        /// <summary>因上限被淘汰的条数。</summary>
        public long Evictions { get; private set; }

        /// <summary>单条超过字节上限、因而没有进缓存的次数。</summary>
        public long RejectedOversize { get; private set; }

        /// <summary>当前是否持有某个生成键的结论。</summary>
        public bool Contains(string key) =>
            !string.IsNullOrEmpty(key) && _index.ContainsKey(key);

        /// <summary>取回一条结论；未命中返回 null。</summary>
        public PCGLiveGenerationOutcome Get(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                Misses++;
                return null;
            }

            if (!_index.TryGetValue(key, out var node))
            {
                Misses++;
                return null;
            }

            _lru.Remove(node);
            _lru.AddFirst(node);
            Hits++;
            return node.Value.Outcome;
        }

        /// <summary>写入一条结论；超过条数或字节上限时按 LRU 淘汰。</summary>
        public void Put(PCGLiveGenerationOutcome outcome)
        {
            if (outcome == null || string.IsNullOrEmpty(outcome.Key))
                return;

            long size = outcome.Bytes > 0
                ? outcome.Bytes
                : PCGLiveGenerationOutcome.EstimateBytes(outcome.Key, outcome.Error);

            outcome.Bytes = size;

            if (_maxBytes > 0 && size > _maxBytes)
            {
                RejectedOversize++;

                if (_index.TryGetValue(outcome.Key, out var oversized))
                    Remove(oversized);

                return;
            }

            if (_index.TryGetValue(outcome.Key, out var existing))
            {
                _bytes -= existing.Value.Bytes;
                existing.Value.Outcome = outcome;
                existing.Value.Bytes = size;
                _bytes += size;

                _lru.Remove(existing);
                _lru.AddFirst(existing);
                EvictOverflow();
                return;
            }

            var entry = new CacheEntry { Outcome = outcome, Bytes = size };
            var node = _lru.AddFirst(entry);
            _index[outcome.Key] = node;
            _bytes += size;

            EvictOverflow();
        }

        /// <summary>清空缓存；统计量一并清零（诊断读的是一段时间，不是终身计数）。</summary>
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

        /// <summary>一行摘要（诊断用）。</summary>
        public string Describe() =>
            $"生成键 {_index.Count}/{_capacity}" +
            (_maxBytes > 0
                ? $"，占用 {_bytes / 1024.0:0.0}/{_maxBytes / 1024.0:0.0} KB"
                : $"，占用 {_bytes / 1024.0:0.0} KB（不设上限）") +
            $"，复用 {Hits}，未中 {Misses}，淘汰 {Evictions}，超大拒收 {RejectedOversize}";

        private void EvictOverflow()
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

            string key = node.Value.Outcome?.Key;

            if (!string.IsNullOrEmpty(key))
                _index.Remove(key);
        }

        private sealed class CacheEntry
        {
            public PCGLiveGenerationOutcome Outcome;
            public long Bytes;
        }
    }
}
