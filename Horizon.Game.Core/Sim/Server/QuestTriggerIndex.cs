using System;
using System.Collections.Generic;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Quests;

namespace Horizon.Game.Core.Sim.Server;

/// <summary>
/// 活动任务目标的内存触发索引：按"事件类别 + 目标编号"直接取候选，避免每次击杀/拾取/探索
/// 都扫描全部任务与全部目标。
/// <para>
/// 索引只保存 (QuestId, ObjectiveIndex)，不保存进度副本。任务状态仍以 Grain 持久化字典为准；
/// 任务完成/放弃后残留的索引项会在执行时再次校验并跳过，接受新任务时增量加入。
/// </para>
/// <para>
/// 击杀保留三类历史口径：指定怪物 <c>kill_monster:id</c>、任意击杀（裸 <c>kill</c>/<c>hunt</c>
/// 及历史中文击杀词）、五行域 <c>kill_domain:n</c>。一次击杀只查这三个小集合。
/// </para>
/// </summary>
public sealed class QuestTriggerIndex
{
    public readonly record struct Slot(int QuestId, int ObjectiveIndex);

    private readonly Dictionary<(QuestObjectiveKind Kind, long TargetId), List<Slot>> _exact = new();
    private readonly List<Slot> _anyKill = new();
    private readonly Dictionary<int, List<Slot>> _killDomains = new();

    /// <summary>索引中的目标条目数（含已完成但尚未重建的陈旧项，供诊断/测试）。</summary>
    public int Count { get; private set; }

    /// <summary>清空并重建全部活动任务索引。</summary>
    public void Rebuild(IEnumerable<QuestData>? quests)
    {
        _exact.Clear();
        _anyKill.Clear();
        _killDomains.Clear();
        Count = 0;

        if (quests is null) return;
        foreach (var quest in quests)
        {
            if (quest is null || quest.Status is not (0 or 1) || quest.Objectives is null) continue;
            for (var i = 0; i < quest.Objectives.Count; i++)
                Add(quest.QuestId, i, quest.Objectives[i]);
        }
    }

    /// <summary>把一条目标加入索引；无法识别的历史非击杀类型不索引（与旧匹配器行为一致）。</summary>
    public void Add(int questId, int objectiveIndex, QuestObjectiveData? objective)
    {
        if (objective is null || objective.IsCompleted) return;

        var type = objective.ObjectiveType ?? string.Empty;
        if (!QuestObjectiveCodec.TryDecode(type, out var spec))
        {
            if (IsLegacyAnyKill(type))
            {
                _anyKill.Add(new Slot(questId, objectiveIndex));
                Count++;
            }
            return;
        }

        var slot = new Slot(questId, objectiveIndex);
        if (spec.Kind == QuestObjectiveKind.KillMonster && spec.EventTargetId <= 0)
        {
            _anyKill.Add(slot);
            Count++;
            return;
        }

        if (spec.Kind == QuestObjectiveKind.KillDomain)
        {
            if (!_killDomains.TryGetValue((int)spec.EventTargetId, out var domains))
                _killDomains[(int)spec.EventTargetId] = domains = new List<Slot>();
            domains.Add(slot);
            Count++;
            return;
        }

        var key = (spec.Kind, spec.EventTargetId);
        if (!_exact.TryGetValue(key, out var list))
            _exact[key] = list = new List<Slot>();
        list.Add(slot);
        Count++;
    }

    /// <summary>
    /// 取一次事件的候选目标。列表仅供本次读取，调用方不得长期持有或修改。
    /// </summary>
    public void Collect(QuestObjectiveKind kind, long targetId, int domain, List<Slot> output)
    {
        output.Clear();

        if (kind is QuestObjectiveKind.KillMonster or QuestObjectiveKind.KillDomain)
        {
            // KillDomain 作为独立事件上报时只查域索引；KillMonster 则同时带上任意击杀、
            // 指定怪和怪物所属域，一次死亡覆盖三种历史/现行目标。
            if (kind == QuestObjectiveKind.KillMonster)
            {
                AddRange(output, _anyKill);
                if (targetId > 0 && _exact.TryGetValue((QuestObjectiveKind.KillMonster, targetId), out var monsters))
                    AddRange(output, monsters);
            }

            // 独立的 KillDomain 事件把域号放在 TargetId；KillMonster 则使用怪物所属的 Domain。
            var killDomain = kind == QuestObjectiveKind.KillDomain && targetId is >= 1 and <= 5
                ? (int)targetId
                : domain;
            if (killDomain >= 1 && killDomain <= 5 && _killDomains.TryGetValue(killDomain, out var domains))
                AddRange(output, domains);
            return;
        }

        if (targetId > 0 && _exact.TryGetValue((kind, targetId), out var matches))
            AddRange(output, matches);
    }

    private static void AddRange(List<Slot> target, List<Slot> source)
    {
        for (var i = 0; i < source.Count; i++) target.Add(source[i]);
    }

    private static bool IsLegacyAnyKill(string type)
    {
        if (string.IsNullOrWhiteSpace(type)) return false;
        // 与 KillObjectiveTypeMatcher 的历史关键词保持一致；带对象 id 却解析失败的串不能当任意击杀。
        if (type.Contains(':')) return false;
        // 这两个前缀缺少 id/域号属于配置错误，不能被关键词兜底成"任意击杀"。
        if (type.StartsWith(KillObjectiveTypeMatcher.MonsterPrefixToken, StringComparison.OrdinalIgnoreCase)
            || type.StartsWith(KillObjectiveTypeMatcher.DomainPrefixToken, StringComparison.OrdinalIgnoreCase))
            return false;
        return type.Contains("kill", StringComparison.OrdinalIgnoreCase)
               || type.Contains("hunt", StringComparison.OrdinalIgnoreCase)
               // 旧 KillObjectiveTypeMatcher 的词表包含单字"杀"，历史草稿可能写成"杀 3 只熊"。
               || type.Contains("杀", StringComparison.Ordinal)
               || type.Contains("狩猎", StringComparison.Ordinal)
               || type.Contains("讨伐", StringComparison.Ordinal);
    }
}
