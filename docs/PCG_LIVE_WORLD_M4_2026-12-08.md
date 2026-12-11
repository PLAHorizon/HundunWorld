# PCG 实时世界 M4：密钥轮换、增量请求、内容/生成缓存与 fanout

> 日期：2026-12-08
> 前置：`docs/PCG_LIVE_WORLD_M3_2026-12-07.md`
> 状态：**协议增强与离屏门禁完成**；网络处理器接线仍见 M3 §7（未做）

## 1. 一句话

M3 把\"内容\"做成了可签名的分块增量；M4 把\"分发\"做成了可运维的：密钥能轮换、客户端能主动要缺的块、重复内容不再重跑、fanout 不再整包重发。

## 2. 新增

### 2.1 密钥轮换（`Horizon.Game.Message/Security/PcgLiveKeyRing.cs`）

- `PcgLiveKeyRing.TrySelect(keys, keyId, ...)`：按包里的 `KeyId` 选钥匙；环里多把且 `KeyId` 对不上 → 拒绝（不猜）；单钥匙 + 无 `KeyId` → 回退。
- `PcgLivePackPolicy` 新增 `PublicKeys` 字典；非空时优先于单把 `PublicKey`，空时回退旧路径（向后兼容）。

### 2.2 增量请求（`Horizon.Game.Message/Network/PcgLiveRequests.cs`）

- `PcgLiveChunkRequestMessage`：世界、已应用修订、持有块、需要块、观察者坐标、AOI 半径、分块边长、预算。
- `PcgLiveChunkRequestPolicy.TryAuthorize`：世界/修订/时刻/半径/坐标/去重校验，fail-closed。
- `PCGLiveChunkRequests.Build`（客户端）：按账本与观察者 AOI 算 `HeldCurrent`（确实属于已应用修订的块）与 `Needed`（视野内缺失或停在旧修订的块，由近到远）；`PcgLiveClientBridge.BuildChunkRequest` 把它填成线上消息。
- `PCGLiveApplyLedger` 按块记修订：快照与增量包确认全部块，基线 0 的部分包（AOI 子包）只推进它带到的块，其余块保留旧修订。

### 2.3 内容缓存（`HundunWorld/Plugins/PCG/Source/PCG/Live/PCGLiveContentCache.cs`）

- 按 `ContentHash` 缓存已落地分块，LRU 淘汰，命中时跳过图编译与生成。

### 2.4 生成结果缓存键（`.../Live/PCGLiveGenerationCacheKey.cs`）

- 覆盖图身份（内嵌图优先）、种子、气候内容键与参数；对应 UE5 `pcg.Cache.Runtime` 的\"同一输入不再重跑\"。

### 2.5 Fanout（`Horizon.Game.Message/Network/PcgLiveFanout.cs`）

- `SubsetPerSubscriber`：一版母包按订阅者可见集裁出子包（仍不签名，调用方重签）。
- `ChangedSubscribers`：修订或可见集变化时才 fanout，避免整包重发。

## 3. 验证证据

| 门 | 命令 | 结果 |
|---|---|---|
| PCG 黄金基线 | `dotnet run --project Tools/PCGGoldenRunner/PCGGoldenRunner.csproj` | **2644 通过 / 0 失败**（基线 2612；新增 32 条） |
| PCG 插件编译 | `dotnet build HundunWorld/Plugins/PCG/Source/PCG.csproj` | 0 警告 / 0 错误 |
| 消息层编译 | `dotnet build Horizon.Game.Message/Horizon.Game.Message.csproj` | 0 错误 |

## 4. 与 UE5 PCG 的对照补充

| UE5 PCG | 本插件 | 结论 |
|---|---|---|
| `pcg.Cache.Runtime.Enabled` / `MemoryBudgetMB` | `PCGLiveContentCache` + `PCGLiveGenerationCacheKey` | ✅ 已有等价物（**M5 复核更正**：当时缓存只有条数上限、且尚无调用点；字节预算与接线见 `docs/PCG_LIVE_WORLD_M5_2026-12-10.md`） |
| Graph Instance 参数覆盖 | `PcgLiveParamPayload` + 暴露参数 | ✅ 已有 |
| `Load PCG Data Asset` | 包内 `GraphJson` | ✅ 已有 |
| Runtime Generation Sources / 半径 | 观察者 AOI + `PCGChunkDistribution` | ✅ 已有 |

## 5. 客户端落地桥（M4.1）

M4 之前 `TryCommit` 的结果只停在账本里；本轮把它接到场景。

### 5.1 落地流程（`HundunWorld/Source/Game/PCG/PcgLiveClientBridge.cs`）

1. `OnPackReceived` 在网络线程复制包，`Scripting.InvokeOnUpdate` 切主线程。
2. `Apply` 用 `PcgLivePackPolicy`（含公钥环）验签；任一条件不过 → 整包拒绝。
3. `PCGLiveApplyLedger.Begin → Accept → MarkComplete → TryCommit`；分块哈希不符则整版放弃。
4. 提交后的 `upserts` / `removals` 按分块键落到 **每块一个 `PCGVolume`**：
   - 写 `GraphPath` / `Seed` / 内嵌图 `GraphResolver`；
   - 合并参数覆盖后 `InvalidateCompilation()`；
   - 配好 `Streaming + StreamChunkSize + StreamCenter + StreamFollowTarget`，优先 `UpdateStreaming()`，无观察者时回落 `Generate()`；
   - 删除块销毁本桥创建的体积（外部登记的体积只解除接管）。
5. 分块边长：`PcgLiveClientBridge.ChunkSize`，未设时用 `ChunkBasedSceneSystem.ChunkLoader.ChunkSize`。

### 5.2 与 `RegionWeatherPcgBridge` 的分工（`PCGLiveVolumeRegistry` + `PCGLiveParameterMerge`）

两个桥都会写同一个体积，所以把职责拆开：

| 维度 | 线上内容包 | 天气桥 |
|---|---|---|
| 图 / 种子 / 重建 | 拥有（`IsLiveDriven`） | 跳过队列、续跑与流式窗口 |
| 流式窗口 | 拥有 | 不再改 `Streaming/StreamCenter/StreamCellsPerRequest` |
| 天气参数（Temperature/SnowCover…） | 让位 | 拥有，继续每秒写 |
| 其他参数 | 只改自己声明的名字 | 保留外来覆盖 |

- `PCGLiveParameterMerge.Merge`：保留所有非本轮线上名的条目，只替换同名且不归天气桥的值；天气名即使在线上的参数表里也跳过。
- `RegionWeatherPcgBridge.OwnsParameter(volume, name)` 是这条规则的唯一判据（天气名 + 绑定自己的 `GenerationFloatParameters`）。
- 合并按名字比较（忽略顺序），重复合并返回 `changed=false`，不会每个 tick 重写数组触发重跑。

### 5.3 补块请求的触发（`PCGLiveChunkRequests` + `PcgLiveClientBridge.BuildChunkRequest`）

基线 0 的 AOI 子包落地后，账本的 `AppliedRevision` 已经前进，但视野外分块的内容仍停在上一修订。若这些块被当作"已持有当前修订"报给服务端，服务端 diff 会跳过它们，玩家走进视野时看到的就是旧内容。因此：

- 账本对每块记下最后一次确认的修订（`AppliedRevisionOf` / `IsCurrent` / `IsStale` / `SnapshotCurrent`）。
- 请求只把当前修订的块填进 `HeldChunks`；视野内缺失或过期的块填进 `NeededChunks`，按距离由近到远、受 `MaxChunks` 预算截断。
- 服务端返回的子包仍须签名，并走同一条 `Begin → Accept → MarkComplete → TryCommit` 落地路径；补块请求本身不改图、种子或参数。
- 发送时机由调用方决定（观察者进入新分块后调用一次即可）；视野内都是当前内容时返回 `null`，不产生空请求。

## 6. 仍缺（M3 §7 不变）

网络消息处理器接线（`PcgLivePackMessage` 目前不是 `MessageUnion`）、整包快照在已应用修订后的重同步语义、离线构建工具、内嵌图缓存、完整多公钥轮换 UI。