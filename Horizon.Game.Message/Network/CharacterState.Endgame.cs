using MemoryPack;
using Orleans;
using System;
using System.Collections.Generic;

namespace Horizon.Game.Message.Network
{
    /// <summary>
    /// 道纹位状态：6 类道纹的累计层数、3 个位槽、已激活的道纹组合与空间道纹下次可用时刻。
    /// <para>道纹键：1 时序 / 2 空间 / 3 因果 / 4 生死 / 5 五行 / 6 罡劲。</para>
    /// </summary>
    [MemoryPackable(SerializeLayout.Explicit)]
    [GenerateSerializer]
    [Serializable]
    public partial class DaoMarkState
    {
        [MemoryPackOrder(0)] [Id(0)] public Dictionary<int, int> Layers { get; set; } = new();

        [MemoryPackOrder(1)] [Id(1)] public int[] Slots { get; set; } = new int[3];

        [MemoryPackOrder(2)] [Id(2)] public List<int> ActiveCombos { get; set; } = new();

        [MemoryPackOrder(3)] [Id(3)] public long SpaceMarkNextUtcTicks { get; set; }
    }

    /// <summary>
    /// 本命神通状态：所选本命（0 未选 / 1 剑胎 / 2 金身 / 3 元磁 / 4 符阵）与阶数（0..3）。
    /// </summary>
    [MemoryPackable(SerializeLayout.Explicit)]
    [GenerateSerializer]
    [Serializable]
    public partial class NatalArtState
    {
        [MemoryPackOrder(0)] [Id(0)] public int ArtId { get; set; }

        [MemoryPackOrder(1)] [Id(1)] public int Tier { get; set; }
    }

    /// <summary>
    /// 渡劫状态机：目标 Boss、当前阶段（0 未开始 / 1..5 天劫阶段）、阶段截止时刻、
    /// 渡劫窗口（Phase 5 开启 10s）与完成标志。随 IPersistentState&lt;CharacterState&gt; 持久化。
    /// </summary>
    [MemoryPackable(SerializeLayout.Explicit)]
    [GenerateSerializer]
    [Serializable]
    public partial class TribulationState
    {
        [MemoryPackOrder(0)] [Id(0)] public int BossId { get; set; }

        [MemoryPackOrder(1)] [Id(1)] public int Phase { get; set; }

        [MemoryPackOrder(2)] [Id(2)] public DateTime PhaseEndUtc { get; set; }

        [MemoryPackOrder(3)] [Id(3)] public bool WindowOpen { get; set; }

        [MemoryPackOrder(4)] [Id(4)] public DateTime WindowEndUtc { get; set; }

        [MemoryPackOrder(5)] [Id(5)] public bool Completed { get; set; }
    }

    /// <summary>
    /// 过渡事件状态机（T-01~T-05）：已完成的过渡事件编号、当前进行中的事件（0 无）与本事件阶段。
    /// <para>失败只清 <c>CurrentEventId</c>，不回退 <c>Completed</c>，也不扣境界/资源（失败保护）。</para>
    /// </summary>
    [MemoryPackable(SerializeLayout.Explicit)]
    [GenerateSerializer]
    [Serializable]
    public partial class TransitionEventState
    {
        [MemoryPackOrder(0)] [Id(0)] public HashSet<int> Completed { get; set; } = new();

        [MemoryPackOrder(1)] [Id(1)] public int CurrentEventId { get; set; }

        [MemoryPackOrder(2)] [Id(2)] public int Phase { get; set; }
    }

    /// <summary>CharacterState 的终局扩展：道纹位、本命神通、渡劫与过渡事件随 IPersistentState&lt;CharacterState&gt;（GameStore）持久化。</summary>
    public partial class CharacterState
    {
        [MemoryPackOrder(13)] [Id(13)] public DaoMarkState DaoMarks { get; set; }

        [MemoryPackOrder(14)] [Id(14)] public NatalArtState NatalArt { get; set; }

        [MemoryPackOrder(15)] [Id(15)] public TribulationState Tribulation { get; set; }

        [MemoryPackOrder(16)] [Id(16)] public TransitionEventState TransitionEvent { get; set; }
    }
}