# PCG 实时世界 M3：服务端授权的内容包与 AOI 分块增量

> 日期：2026-12-07
> 方向：发布后**不更新客户端**，只由服务端授权、验证并按 AOI / 地图分块下发 PCG 更新
> 前置：`docs/PCG_LIVE_WORLD_PLAN_2026-12-03.md`（架构）、`docs/PCG_LIVE_WORLD_M1_2026-12-03.md`（地形链）、`docs/PCG_LIVE_WORLD_M2_2026-12-04.md`（城市/群落/回滚）
> 状态：**协议、授权、增量规划、落地账本与离屏门禁已完成**；网络处理器接线见 §7（未做）

---

## 1. 一句话

M2 之前，"季节/天气驱动内容"这条链是**客户端本地算**的：`WeatherDirector` 拿到区域环境快照，
`RegionWeatherPcgBridge` 把它映射成图参数并重建体积。发布后想改规则，得发客户端。

M3 把这半条链搬到"服务端签发的一小份结论"上：

- 服务端把气候结论与**每块地图的内容**折成一份**签名的内容包**；
- 按观察者 AOI 只挑出该收的分块（`PcgLiveAoi.Subset`），只发改过的块（`PCGChunkDistribution`）；
- 客户端用内置公钥验证世界、版本、有效期、校验和与签名，**先暂存、收齐后原子切换**（`PCGLiveApplyLedger`）；
- 一块内容的生成规则可以**整份图 JSON 随包下发**，所以新内容不必等客户端发版；客户端落地前必须先解析并编译那份图。

---

## 2. 与 UE5 PCG 的对照（以及刻意不照搬的部分）

读了 UE 5.4–5.8 的 PCG 文档后，能直接对应的四件事：

| UE5 PCG | 本插件 | 结论 |
|---|---|---|
| Partitioned Generation：结果按网格切开，便于 World Partition / Level Instancing 流式 | `PCGPartitionPlanner` / `PCGPartitionRunner` / `PCGCellStreaming` | ✅ 已有等价物，M1 起就在用 |
| Hierarchical Generation：不同 `Grid Size` 节点分层，粗层只判定 | `PCGPartitionHierarchy`（分层 + 粗层判定） | ✅ 已有 |
| Runtime Generation + Generation Sources：按玩家/流式源半径在运行时生成与清理 | `PCGCellStreaming.SelectAround/SelectChunks` + `PCGStreamTrigger` | ✅ 已有，且窗口按 chunk 对齐 |
| Graph Instance / Graph Parameter：实例覆盖参数，参数决定同一张图的不同结果 | `PCGSceneParam` + `PCGVolume.ParameterOverrides` + 暴露参数 | ✅ 已有 |
| `Load PCG Data Asset`：把外部数据（Data Table / PCG Data Asset）喂进图 | 区域文档 + 暴露参数 `block0..N` / `road0..N` | ⚠️ 有通道，但没有"内容包"这一层 |

**UE 没有回答的那一问**，正是本轮的题目：*发布后，内容的"真相"在谁手里？*
UE 的运行时生成由客户端工程里的 Graph/Blueprint 决定，服务端既算不出也不验不了；
所以"服务端授权 + 客户端零更新"必须自己补一层协议。补的是**结论**而不是**逻辑**：

- 服务端不解析 PCG 图，也不需要理解节点；它签发的是一份"这块地现在该长什么"的声明；
- 生成仍然在客户端、仍在本地、仍是确定性的（`(seed, 图, 参数)` 决定结果）；
- 因此带宽只花在"结论"上（几百字节一块），而不是几何或点云。

刻意不照搬：HLSL/GPU 生成（双端逐位一致优先）、蓝图驱动（没有可签名的中间层）。

---

## 3. 气候模型：一份可签名的定点结论

文件：`HundunWorld/Plugins/PCG/Source/PCG/Live/PCGClimateState.cs`

### 3.1 为什么是整数定点

`PCGClimateState` 的每个字段都是整数，单位写进字段名（`TemperatureDeciC` = 0.1°C、
`SnowPct` = 1%、`WindDeciMps` = 0.1 m/s、`YearPhaseQ` = 0..65535）。

浮点在这里有三个硬伤：

1. **签名对字节敏感**：12.5°C 在一台机器上是 `12.5`，另一台可能是 `12.499999`；
2. **内容哈希对字节敏感**：两端对同一块内容算出不同哈希，分发层会永远以为"客户端还没收到"；
3. **审计无法复核**：日志里写 `12.499999999` 没人能判断它是不是 12.5。

量化入口 `Quantize(...)` 一律**夹紧**而不是抛错：天气值偶尔抖出 `1.0001` 是常事，
为它拒掉整包内容才是更糟的选择。`IsValid` 则用于校验来自网络的一手数据。

### 3.2 两把钥匙

| 钥匙 | 含什么 | 用途 |
|---|---|---|
| `CanonicalKey` | 全部字段 | 服务端/客户端对账："我们看的是不是同一个世界" |
| `ContentKey` | 只含 `Season`、`SolarTerm`、`EcologyPhase` | 内容身份："这一块要不要重算/换图" |

连续值（温度、积雪、风速、时刻）**不进**内容键。这不是省事：它们每秒都在变，
进了身份就等于让整片世界每秒重掷一次。它们走参数——`SnowCover` 变了，林子雪压得更低，
但仍然是同一张图、同一个种子。

### 3.3 派生几何参数

`WriteParameters` 写出 14 条、顺序固定、名字唯一：

| 类别 | 名字 |
|---|---|
| 兼容现有桥（`RegionWeatherPcgBridge` 已在用） | `Season`、`SolarTermIndex`、`GrowthStage`、`WeatherEcologyPhase`、`Temperature`、`Humidity`、`SnowCover`、`WindStrength` |
| 本轮新增的派生量 | `Wetness`、`DensityScale`、`PlantHeight`、`Bloom`、`LitterDensity`、`WindBend` |

派生量的口径写死在代码里（并有离屏断言）：生长充分度按**两季权重**混合
（春 0.85 / 夏 1.00 / 秋 0.70 / 冬 0.28），再被积雪压低一半；`Bloom` 只在春季且温度过线时为正；
`LitterDensity` 只在秋季且无雪时为正。图里没暴露的名字会被客户端桥跳过并只警告一次——
同一份结论既能驱动已经接好的旧图，也能驱动只暴露 `DensityScale` 的新图。

两季权重 `PCGSeasonBlend.FromPhase` 只有两个非零项，`SecondaryWeight = 1 - PrimaryWeight`，
避免"四季同时加权"得到一团谁都像的平均值。

---

## 4. 分块内容与 AOI 增量

文件：`PCGChunkContent.cs`、`PCGChunkDeltaPlan.cs`

### 4.1 一块内容的身份

`PCGChunkContent` 是"一个地图分块要生成的东西"：图名、种子、气候内容键、
**可选的内嵌图 JSON**、暴露参数覆盖、要删掉的旧图层。它的 `ContentHash` 覆盖以上全部字段。

哈希算法是协议的一部分（`ComputeChunkHash`）：

- 参数字典按 `(Name, Kind)` 排序、删除图层按序数排序并去重 → 输入顺序不影响结果；
- 字符串用 **长度前缀** 编码，不用分隔符拼接（多边形顶点串本身就带分号空格，
  用分隔符会让两种不同内容算出同一哈希）；
- 浮点用 `R` + 不变文化。

### 4.2 只发改了的 + 只发看得见的 + 有预算

`PCGChunkDistribution.Build(...)` 同时满足三个约束：

1. **只发改了的**：客户端持有的哈希与目标一致 → `Unchanged`，不进任何列表；
2. **AOI 分块对齐**：每个观察者的窗口是自己所在分块朝四周各长 `ceil(radius / chunkSize)` 块
   （与 `PCGCellStreaming.ViewerRects` 同一口径）。观察者在块内走动不产生新窗口，
   接缝不会反复触发重发；
3. **一次不能发太多**：按到最近观察者的距离排序截断，其余进 `Deferred`。
   平手按 `(距离, Z, X)` 打破，对称网格上的完全相等也确定。

两条安全规则写在同一处：

- **删除永不延后**：留着上一版的旧内容比晚一点收到新内容更糟（玩家会看到两个季节叠在一起），
  而删除本身不花生成预算；
- **被延后的块绝不进删除列表**：删掉等于把玩家脚下的地面清空。

没有观察者是合法状态（这片世界没人）：窗口为空，客户端持有的块全部收回。

`NeedsFullSnapshot(clientRevision, packBaseRevision)` 是唯一的"必须整包"判据：
基线对不上说明客户端错过了一版，继续叠增量会得到两块内容各来自不同版本的世界。

---

## 5. 服务端授权与客户端原子落地

文件：`Horizon.Game.Message/Network/PcgLiveMessages.cs`、`Security/PcgLivePackSignature.cs`、
`HundunWorld/Plugins/PCG/Source/PCG/Live/PCGLiveApplyLedger.cs`

### 5.1 包与签名

`PcgLivePackMessage` 携带：世界 id、修订号、基线修订号、签发/过期时刻、气候结论、
分块数组、删除块键、校验和、签名、密钥指纹。

- 规范 JSON（`PcgLivePackJson.ToCanonicalJson`）：分块按 `(X,Z)`、参数按名字、删除键排序，
  且清空 `Checksum/Signature/KeyId`；
- 校验和 = 规范文本的 SHA-256；
- 签名复用既有 ECDSA P-256 实现（`PcgSceneSignature`），**校验和加 `live:` 前缀做域分离**，
  于是内容包与场景文档/区域文档之间不能互相重放（与 `PcgRegionSignature` 同一手法）。
- 私钥只来自部署环境（`HUNDUN_PCG_SIGNING_KEY_PEM` 或本机文件），仓库里只有公钥。

### 5.2 授权检查顺序

`PcgLivePackPolicy.TryAuthorize` 先廉价结构判断、再内容完整性、最后验签（验签最贵）：

1. 格式版本；2. 世界 id；3. 修订号 > 已应用（防回放/降级）；4. 签发时刻不在未来（含时钟偏差）；
5. 过期（可选强制必须有过期时刻）；6. 气候字段越界；7. 分块数/参数数上限；
8. 分块键不重复、每块有内容哈希、图名与内嵌图至少有一个；9. 校验和；10. 签名。

任何一条不过就**整包丢弃**，客户端停在旧版。

### 5.3 原子落地

`PCGLiveApplyLedger` 刻意不碰引擎，只维护"客户端现在持有哪一版、哪些块、每块哈希"：

- `Begin(revision, packId, baseRevision, snapshot, climateKey)`：`revision ≤ 已应用` 拒绝（回放）；
  `snapshot = true` 要求 `baseRevision = 0`，可接在任意已应用修订之后并整体替换已应用集合；
  `snapshot = false` 且 `baseRevision = 0` 是**部分包**（整包快照的 AOI 子包），只覆盖、不替换；
  其余情况 `baseRevision ≠ 已应用` 拒绝（基线断裂）；
- `Accept(chunk)`：重算哈希与声明比对，不符拒绝**整次暂存**（跳过会让一版内容静默少一块）；
- `MarkComplete(removals)`：服务端声明这一版发完；
- `TryCommit(...)`：未声明收齐时拒绝——半版内容永不落地；成功后原子替换并递增修订号；
- `Abandon()`：断线/切区/校验失败时丢弃暂存，已应用版本不变。

于是"收到一半"只有两种结局：要么什么都没发生，要么完整的一版。

### 5.4 无需客户端更新的边界

- **能**：换参数、换种子、换四季/节气/天气映射、换**整份图 JSON**（包里带图，客户端编译后使用）；
- **不能**：新增节点类型。节点表编译在客户端插件里，包里的图引用了不存在的节点会编译失败，
  该块被拒——这是刻意的，因为"包里的图"不等于"可信的图"。

---

## 6. 服务端 AOI 分发

`PcgLiveAoi.Subset(master, visibleChunkKeys, maxChunks)`：

- 从一版完整内容里只保留可见分块，按 `(Z,X)` 规范顺序输出，可带上限；
- 裁掉任何分块（AOI 之外或超上限）时把子包的 `Snapshot` 清为 `false`：它仍是基线 0 的部分包，
  客户端只覆盖收到的块，**不会**删掉视野之外的已应用分块；一块都没丢时才保留快照语义；
- **刻意不自动签名**：裁剪后校验和变了必须重签，而私钥只该出现在签发进程里；
- 只裁分块，不动 `RemovedChunks`——删除是"这些块不再有内容"，与观察者无关，
  由调用方按订阅状态另行收窄。

典型流程：

```text
作者/工具  ── 构建分块内容（含可选内嵌图 JSON）──►  PcgLivePackMessage.Seal()
                                                    PcgLivePackMessage.TrySign(私钥)
                                                        │
服务端（网关/Silo）  ◄── 已签名母包 ────────────────────┘
        │  按订阅/AOI 算 visibleChunkKeys
        ├─ PcgLiveAoi.Subset(...) → 重新 Seal + TrySign
        └─ 按玩家/区域 fanout（复用 PcgSceneFanoutService 的订阅过滤口径）
                    │
客户端  ◄───────────┘   TryParse → PcgLivePackPolicy.TryAuthorize
                        → PCGLiveApplyLedger（Begin/Accept/MarkComplete/TryCommit）
                        → 对每个提交的块：装图（如有内嵌）、写参数、只重建受影响的体积/格子
```

客户端把提交结果落到体积时，仍然走 M1/M2 已有的路径：`PCGVolume.ParameterOverrides` +
`InvalidateCompilation()` + 分区流式（`UpdateStreaming`）。本轮**没有**新增第二个体积驱动器，
以免与 `RegionWeatherPcgBridge` 抢同一批覆盖参数。

---

## 7. 本轮明确没做的

| # | 缺口 | 原因 / 下一步 |
|---|---|---|
| 1 | 网关/Silo 的内容包网络处理器与 fanout 分支 | 需要先定 `MessageType` 与订阅过滤口径；协议与校验已就绪，接线是薄薄一层 |
| 2 | 客户端把 `TryCommit` 结果落到 `PCGVolume` 的桥 | 需要与 `RegionWeatherPcgBridge` 统一"谁拥有哪些参数"，否则两套覆盖会互相覆盖 |
| 3 | 分块内容的**离线构建工具** | 现在可以先由区域文档/GM 面板产出；工具应复用 `PCGSceneDoc` 的规范序列化 |
| 4 | 增量请求（客户端报"我缺这些块"） | `PCGLiveApplyLedger.SnapshotApplied()` 已备好对账数据，缺一个请求消息 |
| 5 | 内嵌图 JSON 的客户端落盘缓存 | 目前只支持"当次编译后使用"；缓存要按 `ContentHash` 存，并受包过期约束 |
| 6 | 密钥轮换（多公钥） | `KeyId` 已进包，策略侧目前只接受一把公钥 |

---

## 8. 验证证据

| 门 | 命令 | 结果 |
|---|---|---|
| PCG 黄金基线 | `dotnet run --project Tools/PCGGoldenRunner/PCGGoldenRunner.csproj` | **2612 通过 / 0 失败**（基线 2506；新增 106 条：量化/钥匙/两季权重/派生参数/内容哈希/AOI 计划/落地账本，以及内容包协议 25 条） |
| PCG 插件编译 | `dotnet build HundunWorld/Plugins/PCG/Source/PCG.csproj -t:Rebuild` | 0 警告 / 0 错误 |
| 消息层编译 | `dotnet build Horizon.Game.Message/Horizon.Game.Message.csproj` | 0 警告 / 0 错误 |
| `Horizon.Game.Gateway.Tests` | `dotnet test ... --filter PcgLivePackTests` | **未能运行**：`Horizon.Game.Gateway.exe` / `Horizon.Orleans.Silo.exe` / `devenv.exe` 锁住了 `Horizon.Game.Message.dll` 与 `Horizon.Orleans.*.pdb`，编译在复制阶段 MSB3021/MSB3027 失败。协议规则改由黄金运行器链接**同一份源文件**（`PcgSceneSignature.cs`、`PcgLivePackSignature.cs`、`PcgLiveMessages.cs`）执行，25 条断言通过 |

新增的黄金断言覆盖的正是"只在发布后才暴露"的三类故障：

1. 两端对同一份气候算出不同定点值 → 内容哈希永远对不上；
2. 增量把没变的块重发（浪费带宽）或把变了的块漏发（客户端停在旧内容）；
3. 半版内容被落地 → 玩家现场看到两个季节叠在一起，且没有任何修订号能描述这份状态；
4. 包在传输或签发环节被动过（改种子、改气候、换世界、重放旧修订、换一把钥匙）→ 必须整包被拒。

**未做目视验证**：本轮没有启动 Flax 编辑器/PIE，也没有真实的网络收发；上述结论来自编译与离屏断言，
交互链路见 §7 的接线缺口。
