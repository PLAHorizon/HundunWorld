// PCG 插件 - 场景文档的落地审计（有界的、可在现场读的最近记录）
// 属于 FlaxEngine PCG 插件。见 docs/PCG_DUAL_MODE_AUDIT_2026-12-02.md §5。

using System;
using System.Collections.Generic;
using System.Text;

namespace PCG.Runtime
{
    /// <summary>一次落地尝试的结局。</summary>
    public enum PCGSceneOutcome
    {
        /// <summary>成功落地（可能一步都没做——那就是"与当前一致"）。</summary>
        Applied = 0,

        /// <summary>被拒绝（修订号、校验和、校验失败、开关关闭……），世界没动。</summary>
        Rejected = 1,

        /// <summary>回滚（重新落地了上一版文档）。</summary>
        RolledBack = 2,

        /// <summary>落地过程中抛异常，落在半途。</summary>
        Failed = 3,
    }

    /// <summary>一条审计记录。</summary>
    public sealed class PCGSceneAuditEntry
    {
        /// <summary>文档修订号；解析都失败时为 0。</summary>
        public int Revision;

        /// <summary>结局。</summary>
        public PCGSceneOutcome Outcome;

        /// <summary>来源（工程文件 / 本地热更 / GM 推送 / 回滚）。</summary>
        public string Origin = string.Empty;

        /// <summary>签发者（文档里的 Operator，或本地调用方给的名字）。</summary>
        public string Operator = string.Empty;

        /// <summary>文档校验和（前 16 位足够在日志里认领；全值在文档里）。</summary>
        public string Checksum = string.Empty;

        /// <summary>这份文档里有多少个区域。</summary>
        public int AreaCount;

        /// <summary>动作摘要（"新增 2、更新 1、移除 0"），拒绝时为空。</summary>
        public string Plan = string.Empty;

        /// <summary>逐条动作（有上限）或拒绝原因。</summary>
        public string Detail = string.Empty;

        /// <summary>时刻（UTC ticks）。</summary>
        public long TimestampUtcTicks;

        /// <inheritdoc />
        public override string ToString()
        {
            var text = new StringBuilder(96);
            text.Append('#').Append(Revision)
                .Append(' ').Append(Outcome switch
                {
                    PCGSceneOutcome.Applied => "已落地",
                    PCGSceneOutcome.Rejected => "已拒绝",
                    PCGSceneOutcome.RolledBack => "已回滚",
                    _ => "失败",
                })
                .Append(" [").Append(Origin).Append(']');

            if (!string.IsNullOrEmpty(Operator))
                text.Append(" 由 ").Append(Operator);

            if (!string.IsNullOrEmpty(Plan))
                text.Append("：").Append(Plan);

            if (!string.IsNullOrEmpty(Detail))
                text.Append(" | ").Append(Detail);

            return text.ToString();
        }
    }

    /// <summary>
    /// 场景文档的落地审计：只保留最近若干条（有界环形）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 为什么客户端也要留一份：世界看起来不对时，第一个问题永远是"上一版是谁、什么时候推的、
    /// 推成了什么"。只写 Debug.Log 的话，这一行可能已经被刷掉，而日志在发布版里往往根本没人取。
    /// </para>
    /// <para>
    /// 有界是刻意的：这是一份**现场诊断**记录，不是合规归档。合规归档在服务端
    /// （Grain 的持久审计），两边用修订号与校验和对齐；客户端这份丢了不影响追责，
    /// 只影响当时能不能一眼看出发生了什么。
    /// </para>
    /// </remarks>
    public sealed class PCGSceneAuditLog
    {
        /// <summary>最多保留几条。</summary>
        public const int MaxEntries = 128;

        private readonly List<PCGSceneAuditEntry> _entries = new List<PCGSceneAuditEntry>(16);

        /// <summary>当前保留的条数。</summary>
        public int Count => _entries.Count;

        /// <summary>最近一条，或 null。</summary>
        public PCGSceneAuditEntry Last => _entries.Count == 0 ? null : _entries[_entries.Count - 1];

        /// <summary>成功落地的次数。</summary>
        public int AppliedCount { get; private set; }

        /// <summary>被拒绝的次数（含校验失败与旧修订）。</summary>
        public int RejectedCount { get; private set; }

        /// <summary>记录一条；超过上限时丢最旧的。</summary>
        public void Record(PCGSceneAuditEntry entry)
        {
            if (entry == null)
                return;

            if (entry.TimestampUtcTicks == 0)
                entry.TimestampUtcTicks = DateTime.UtcNow.Ticks;

            _entries.Add(entry);

            while (_entries.Count > MaxEntries)
                _entries.RemoveAt(0);

            if (entry.Outcome == PCGSceneOutcome.Applied || entry.Outcome == PCGSceneOutcome.RolledBack)
                AppliedCount++;
            else
                RejectedCount++;
        }

        /// <summary>按时间倒序列出（最新在前）。</summary>
        public PCGSceneAuditEntry[] Entries()
        {
            var copy = new PCGSceneAuditEntry[_entries.Count];

            for (int i = 0; i < _entries.Count; i++)
                copy[i] = _entries[_entries.Count - 1 - i];

            return copy;
        }

        /// <summary>清空（换场景时用；审计不跨场景继承）。</summary>
        public void Clear()
        {
            _entries.Clear();
            AppliedCount = 0;
            RejectedCount = 0;
        }

        /// <summary>折成多行文本，最新在前，最多 <paramref name="max"/> 条。</summary>
        public string Format(int max = 10)
        {
            if (_entries.Count == 0)
                return "（没有落地记录）";

            var text = new StringBuilder(256);
            int count = Math.Min(_entries.Count, Math.Max(1, max));

            for (int i = 0; i < count; i++)
            {
                var entry = _entries[_entries.Count - 1 - i];

                if (i > 0)
                    text.Append('\n');

                text.Append(entry);
            }

            if (_entries.Count > count)
                text.Append("\n…还有 ").Append(_entries.Count - count).Append(" 条");

            return text.ToString();
        }
    }
}
