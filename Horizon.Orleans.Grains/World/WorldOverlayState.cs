using System.Collections.Generic;
using Horizon.Orleans.Interface.World;
using MemoryPack;
using Orleans;

namespace Horizon.Orleans.Grains.World;

/// <summary>GM 世界覆盖层热层状态（Redis）。SQL 权威层是真值源，这里只加速读。</summary>
[MemoryPackable]
[GenerateSerializer]
public partial class WorldOverlayState
{
    [MemoryPackOrder(0)]
    [Id(0)]
    public Dictionary<int, GmWorldSpawnPointSnapshot> Points { get; set; } = new();
}
