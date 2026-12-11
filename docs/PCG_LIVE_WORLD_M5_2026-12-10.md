# PCG 实时世界 M5：账本重置、缓存预算、请求边界与预取环

> 日期：2026-12-10
> 前置：`docs/PCG_LIVE_WORLD_M4_2026-12-08.md`
> 状态：**四处真问题已修 + 一项新能力（预取环）落地**；网络消息处理器接线仍见 M3 §7（未做）

## 1. 一句话

M4 把分发做成了"可运维的"，但客户端**落地**这一段还留着四个只在联机时才现形的坑：
换个世界就再也收不到内容（账本没重置）、缓存只有条数上限且根本没人用（内存预算名不副实）、
补块请求能要求任何东西（服务端无边界）、走一步才生成一格（没有预取）。
这一轮把这四个都补上，并把它们钉成 46 条离屏断言。

## 2. 检查结论（改动之前）

| 门 | 命令 | 结果 |
|---|---|---|
| PCG 黄金基线 | `dotnet run --project Tools/PCGGoldenRunner/PCGGoldenRunner.csproj` | **2707 通过 / 0 失败**（M4 文档记的是 2644，之后又加过断言） |
| PCG 运行时插件 | `dotnet build HundunWorld/Plugins/PCG/Source/PCG.csproj -c Debug` | 0 警告 / 0 错误 |
| PCG 编辑器插件 | `dotnet build HundunWorld/Plugins/PCG/Source/PCGEditor.csproj -c Debug` | 0 警告 / 0 错误 |

基线是干净的，所以下面这四条不是"编译失败"，而是**语义上不对**：

| # | 问题 | 证据 |
|---|---|---|
| 1 | 切世界后所有内容包被拒 | `PcgLiveClientBridge.Reset()` 注释写"重置账本"，实现只清了体积；`PCGLiveApplyLedger` 当时**没有** `Reset()`。新世界 rev 从 1 开始，账本仍记着旧世界的已应用修订 ⇒ `Begin` 判"拒绝回放"，每一版都拒 |
| 2 | 缓存只有条数上限，且从未被调用 | `PCGLiveContentCache(capacity)` 只按条数淘汰；`grep PCGLiveContentCache` 在插件与游戏侧**零调用点**。M4 §4 把它记成 UE5 `MemoryBudgetMB` 的等价物——实际没有字节维度 |
| 3 | 补块请求无边界 | `PcgLiveChunkRequestPolicy` 只查了格式/世界/修订/去重/分块边长。Held 与 Needed 可各带几万条，可声明任意大半径，也可让同一块同时出现在两份清单里 |
| 4 | 走进去才向服务端要块 | `PCGLiveChunkRequests.Build` 只算视野内（含旧修订）缺失的块，视野外一律不管 |

## 3. 改动清单

| 文件 | 改动 |
|---|---|
| `Plugins/PCG/Source/PCG/Live/PCGLiveApplyLedger.cs` | 新增 `Reset()`：清已应用块、每块修订号、暂存与待提交状态，`AppliedRevision` 回 0。与 `Abandon()` 分工写明（放弃只丢暂存，重置连基线一起丢） |
| `Source/Game/PCG/PcgLiveClientBridge.cs` | `Reset()` 真正调用 `Ledger.Reset()`，并清内容缓存与跳过判据；新增 `ContentCache`（512 条 / 64 MB）、`GeneratedChunkCount`/`SkippedChunkCount`；`ApplyChunk` 对"同一体积 + 同一哈希 + 同一边长"跳过重编重生成；`RegisterVolume` 换体积时先解除旧体积接管；`RemoveChunk` 清跳过判据；`PrefetchRadius` 接进补块请求 |
| `Plugins/PCG/Source/PCG/Live/PCGLiveContentCache.cs` | 增加 `MaxBytes`（0 = 不设限）、`Bytes`、`Hits`/`Misses`/`Evictions`/`RejectedOversize` 与 `Describe()`；淘汰同时看条数与字节；**单条超预算时不入缓存**（不是"先塞再清空"） |
| `Plugins/PCG/Source/PCG/Live/PCGChunkContent.cs` | 新增纯函数 `EstimateBytes()`：UTF-16 按 2 字节/字符 + 固定开销，两端可算出同一个数 |
| `Plugins/PCG/Source/PCG/Live/PCGChunkDeltaPlan.cs` | `PCGLiveChunkRequests.Build` 新增可选 `prefetchRadius`；分开算"视野内"（`MustWindow`）与"预取环"；排序时**视野内永远先于预取**；计划新增 `Prefetched` 计数 |
| `Horizon.Game.Message/Network/PcgLiveRequests.cs` | `PcgLiveChunkRequestPolicy` 增加 `MaxHeldChunks`/`MaxNeededChunks`/`MaxViewers`/`MaxRadius`/`MaxRequestChunks` 与 `Held ∩ Needed` 互斥校验；声明半径却没有观察者 ⇒ 拒绝 |
| `Tools/PCGGoldenRunner/LiveM5Tests.cs`（新）+ `Program.cs` + `.csproj` | 46 条断言：账本重置（含幂等与新世界 rev=1）、缓存字节预算/替换/超大拒收/统计清零、请求边界（含"上限本身允许"）、预取环（视野优先、余量才给预取） |

## 4. 三条口径（为什么这么做）

1. **重置与放弃是两件事。** `Abandon` 的语义是"这一版不要了"，基线还在；换世界时基线本身失效。
   两者合并成一个方法会让"断线重连"顺手把已应用世界清空——那会把一次网络抖动变成一次全量重发。
2. **跳过重算的判据是"体积现在显示的就是这份内容"，不是"这份内容来过"。** 因此判据记的是
   *体积引用 + 内容哈希 + 分块边长*，且只在 `Generate()` 成功后写入；生成失败、体积被替换、
   体积被删除都会让判据自动失效。哈希本身是服务端算进包里、账本逐块验过的，客户端没有借这一步放松任何校验。
3. **预取是余量，不是需求。** 排序先按"在不在视野内"分桶、再按距离，所以预算不够时先掉的一定是预取块；
   `Prefetched` 只统计**真正排进请求**的那些，被预算截掉的预取不算发生过。

## 5. 验证证据

| 门 | 命令 | 结果 |
|---|---|---|
| PCG 黄金基线（含 M5 断言） | `dotnet run --project Tools/PCGGoldenRunner/PCGGoldenRunner.csproj` | **2753 通过 / 0 失败**（基线 2707；新增 46 条） |
| PCG 运行时插件 | `dotnet build HundunWorld/Plugins/PCG/Source/PCG.csproj -c Debug` | 0 警告 / 0 错误 |
| 游戏客户端 | `dotnet build HundunWorld/Source/Game.csproj -c Editor.Windows.Debug` | 0 错误（392 条既有 XML 注释警告，与本次改动无关） |
| 消息层 | `dotnet build Horizon.Game.Message/Horizon.Game.Message.csproj` | 0 错误 |

## 6. 与 UE5 PCG 的对照补充

| UE5 PCG | 本插件 | 结论 |
|---|---|---|
| `pcg.Cache.Runtime.MemoryBudgetMB` | `PCGLiveContentCache.MaxBytes` + 单条超预算拒收 | ✅ 现在真的有字节维度（M4 时只有条数） |
| `pcg.Cache.Runtime.Enabled` | 桥的跳过判据（同体积同哈希不重跑） | ✅ 与缓存一起生效 |
| Runtime Generation Sources 半径 / 预取 | `PrefetchRadius` + 视野优先排序 | 🟡 有"预取一圈"，仍无 UE5 的任意深度层级网格 |

## 7. 仍缺（不变 + 新增）

| # | 缺口 | 原因 |
|---|---|---|
| 0 | **客户端桥仍无调用点**：`PcgLiveClientBridge.OnPackReceived` / `Reset` 在整个仓库里零调用 | 这是 M5 四项修复"暂时还看不到效果"的原因——语义已经修对，但整条 live 链路没有接进游戏。全仓 `grep` 只有定义、没有调用 |
| 1 | 网络消息处理器接线（`PcgLivePackMessage` 仍不在 `MessageUnion`；`PcgLiveChunkRequestMessage` 没有服务端处理器） | 跨 4 个工程 + 客户端消息分发，需单独一轮；本轮四项都不依赖它 |
| 2 | 整包快照在已应用修订后的重同步语义 | 账本侧已支持（revision 只增 + 快照整体替换），缺的是"何时主动请求整包"的客户端策略 |
| 3 | `PCGLiveGenerationCacheKey` 仍无消费方 | 服务端按同一输入跳过重算的那一半还没接线（**M5.5 已接**，见 §17） |
| 4 | 多公钥轮换的配置 UI | 协议侧 `PcgLiveKeyRing` 已支持，缺的是运维入口 |
| 5 | 编辑器的体检角标、参数列滚动、暴露参数映射编辑 UI | 见 `docs/PCG_PLUGIN_ENHANCE_2026-12-07.md` §5，本轮未动编辑器 |

## 8. 需要人跑一遍的门禁

**前提**：先把 §7 的第 0/1 项接上（消息进联合体 + 客户端分发调 `OnPackReceived` + 切图调 `Reset`），
否则下面这些日志一行都不会出现——本轮改的是语义，不是接线。

接上之后联机进图、换一次区（或重载关卡）：客户端日志应出现 `[PCGLive] 内容包 #1 已落地`，
而不是 `拒绝回放：已应用修订 N，收到的是 1`；同一版包重发一次，日志里"跳过重算"应为该版块数；
把 `PcgLiveClientBridge.PrefetchRadius` 设为 `ChunkSize * 2` 后走动，补块请求摘要里应出现"预取 N"。

---

# M5.1：网络接线（把内容包接进 `MessageUnion`）

> 同日补做。§7 的第 0/1 项里，"消息进联合体 + 客户端分发"这一段已完成；服务端生产端仍未做。

## 9. 一句话

内容包现在能被网关序列化、客户端解出来、并按 `MessageType` 路由到一个真实处理器了——
但它还只是一条**通的管道**，没有那头往里灌内容的人（服务端构建 + 推送仍缺）。

## 10. 为什么做成"信封 + 原文"，而不是把包拆成消息字段

签名与校验和都是对着**规范 JSON 文本**算的（`PcgLivePackJson.ToCanonicalJson`）。
把包拆成结构体字段再在客户端拼回去，任何一处字段顺序、浮点格式或默认值差异都会让
"服务端签过的字节"与"客户端重算的字节"不再相同，于是每一版都会被判成"内容被改过"，
而那种失败看上去像签名坏了——排查方向会全错。

所以线上消息只带一个 `Payload` 字符串（`ToWireJson` 的输出，含校验和/签名/密钥指纹），
信封字段（世界、修订、包 id、快照标志）只用于**路由与日志**。这与 1111 号
`PcgSceneUpdateMessage` 用 `Document` 字段装载场景文档是同一口径。

## 11. 注册落点

| 位置 | 改动 |
|---|---|
| `Horizon.Game.Message/Enums/MessageType.cs` | 新增 `PcgLivePack = 1116`（PCG/天气区块内，1111–1115 已占） |
| `Horizon.Game.Message/Network/PcgLivePackWire.cs`（新） | `PcgLivePackWireMessage : MessageUnion, INetworkMessage`，`[MemoryPackable] [GenerateSerializer] [NetworkMessage(299, ServiceType.System)]`；成员 0–5 带 `[MemoryPackOrder]/[Id]`；`FromPack` / `TryGetPack` |
| `Horizon.Game.Message/MessageUnion.cs` | 手写块补 `[MemoryPackUnion(299, typeof(PcgLivePackWireMessage))]`（生成器默认不产出属性块，手写块是唯一事实源） |
| `HundunWorld/Source/Game/PCG/PcgLiveClientBridge.cs` | 新增 `OnWireReceived(PcgLivePackWireMessage)`：拆封 → 交 `OnPackReceived`（后者已负责切主线程与落地） |
| `HundunWorld/Source/Game/Network/MessageHandlers/PcgLivePackMessageHandler.cs`（新） | 网络线程只转交；反射扫描自动注册（与 `PcgSceneMessageHandler` 同机制）；`Source/Game.csproj` 手工登记（`EnableDefaultItems=false`） |
| `Horizon.Game.Gateway.Tests/PcgLiveWireContractTests.cs`（新） | 7 条契约：联合体往返、修订/世界/快照/格式不符拒收、空信封字段回落、空原文拒收 |

## 12. 信封与内容的判据

- 信封字段**非空必须与内容一致**（世界、修订、包 id、快照标志），否则拒绝；
- 信封字段为空（早期发送方只发原文）则沿用包内容——"不填"是兼容，**"填错"是攻击**；
- 快照标志必须严格相等：它决定客户端整体替换还是增量合并，没有"大概"这一档；
- 授权（验签、有效期、修订单调、世界匹配）仍只在 `PcgLivePackPolicy` 一处，信封层不重复裁决。

## 13. 验证证据

| 门 | 命令 | 结果 |
|---|---|---|
| 消息层 | `dotnet build Horizon.Game.Message/Horizon.Game.Message.csproj` | 0 错误 |
| 生成器收录 | `obj/generated/.../UnionKinds.g.cs` | 含 `{ 299, "…PcgLivePackWireMessage", 7 }`，共 294 条 |
| union 一致性门禁 | `dotnet test --filter UnionRegistrationParityTests` | 3/3 通过（手写块与生成表双射） |
| 线上契约 | `dotnet test --filter PcgLiveWireContractTests` | **7/7 通过**（含 union 往返后规范文本逐字相同、签名/校验和原样带过） |
| 客户端 | `dotnet build HundunWorld/Source/Game.csproj -c Editor.Windows.Debug` | 0 错误 |

> 环境注：本机有网关 / Silo / DsHost / devenv 在跑，整图构建会撞 `MSB3027` 文件锁，
> 测试工程用 `-p:BuildProjectReferences=false` + `dotnet test --no-build` 验证。

## 14. 仍缺（接线之后）

| # | 缺口 | 说明 |
|---|---|---|
| 1 | **服务端生产端** | 没有"构建一版 `PcgLivePackMessage` 并推送"的服务：分块内容（图、种子、参数、哈希）目前只在客户端/插件侧算得出来，服务端还没有内容源 |
| 2 | 补块请求的服务端处理器 | `PcgLiveChunkRequestMessage` 仍是客户端侧的纯函数产物，没有注册成消息（tag 300 可用）与处理器 |
| 3 | 客户端 `Configure(worldId)` 的调用时机 | **本轮已接**（见 §15），改为 `EnterWorld` / `LeaveWorld` 两个入口 |
| 4 | 网关推送通道 | `PcgSceneFanoutService` 只搬场景文档；内容包需要的"按 AOI 裁给谁"那一层还没写 |

---

# M5.2：客户端世界身份与时序（已接）

## 15. 配置调用时机（唯一两处）

| 时机 | 调用链 | 为什么是这里 |
|---|---|---|
| 玩法场景建立、每次跨区 | `PlanetNearFieldDriver` → `RegionContentRuntime.OnRegionChanged(regionId)` → `PcgLiveClientBridge.EnterWorld(regionId)` | 这是"玩家现在在哪个区域"的**唯一**入口：进世界与跨区都经过它；`EnterWorld` 幂等，同区重入是空操作 |
| 退世界（回登录 / 退选角 / 断线超时 / 进场被拒） | `HundunWorldGame.CleanupWorldRuntimeForExit()` → `PcgLiveClientBridge.LeaveWorld()` | 两条退出路径都汇到这里；此刻场景仍完整、体积 Actor 还有效，销毁安全（与技能特效同一条时序）。等场景卸载后再动就是二次释放 |
| 手动 / 调试 | `PcgLiveClientBridge.Configure(worldId)` | 保留，但**正常路径不要用**：它不改账本，只改策略，切世界时会把旧账本留在新世界上 |
| **禁止** | 每帧 `Tick` / `OnUpdate` | 幂等是幂等，但它会销毁/重建体积，且日志里会出现假的"切世界" |

`EnterWorld` 做的事：`Reset()`（体积、账本、内容缓存、跳过判据）→ `Configure(worldId)` → 一行日志。
`LeaveWorld` 做的事：`Reset()` → `Configure(0)`，并保持"未进入世界"的拒收状态；已是空状态时直接返回。

### 15.1 世界 id 从哪来

客户端取**当前区域 id**（`PlanetNearFieldDriver.CurrentFrame.Key.ToId()`，即 `RegionContentRuntime` 收到的那个
`regionId`），因为内容包就是按区域裁的。若服务端将来改用星球级 world 域，只改
`RegionContentRuntime.OnRegionChanged` 里 `EnterWorld(...)` 的入参来源一行——判据与重置逻辑都不用动。

### 15.2 未配置时发生什么（可用来判断时序有没有接上）

`PcgLivePackPolicy` **没有"0 = 任意世界"的兜底**：它要求 `pack.WorldId` 与策略值逐字相等。
所以未进入世界时，任何内容包都会被拒，日志是：

```
[PCGLive] 内容包 #3 未通过授权，已拒绝：内容包属于世界 720001，当前世界是 0。
```

这条日志本身就是"`EnterWorld` 没被调用"的判据——看到它，先查区域切换有没有跑到。

### 15.3 收到包的完整时序

1. 网络线程：`PcgLivePackMessageHandler.HandleAsync` → `PcgLiveClientBridge.OnWireReceived(wire)`；
2. `TryGetPack` 拆信封（格式、原文长度、信封字段与内容一致）；
3. `OnPackReceived` 复制包 → `Scripting.InvokeOnUpdate` 切主线程；
4. 主线程：`Apply` → `PcgLivePackPolicy.TryAuthorize`（世界、修订、时刻、有效期、签名、逐块哈希）；
5. 账本 `Begin → Accept → MarkComplete → TryCommit` → 按分块写体积（同一内容跳过重算）。

任何一步失败都只是"这一包没落地"，账本与场景保持上一版——不存在半版生效。

### 15.4 本轮验证

| 门 | 命令 | 结果 |
|---|---|---|
| 客户端 | `dotnet build HundunWorld/Source/Game.csproj -c Editor.Windows.Debug` | 0 错误 |
| 观察点 | 聊天框 `/pcg status` | 新增一行 `（线上内容）：世界 X；修订 N；体积 N；生成/跳过；缓存统计`，未进入世界时显示"未进入（拒收一切）" |

> 运行时仍需人跑一遍：进图后 `/pcg status` 应显示 `世界 7200xx`（区域 id）而不是"未进入"；
> 跨区时日志出现 `已进入世界 …`；退到登录界面时出现 `已离开世界 …` 且 `/pcg status` 回到"未进入"。

---

# M5.3：服务端推送通道（已接）

## 16. 目录式分发：网关只搬运，不生产

服务端不跑 PCG（插件是 Flax 侧），所以内容包的生产与分发必须分开：

```
内容侧（离线构建 / 未来的规划器）
        ↓ 写文件（规范 JSON，含校验和 + 签名）
PcgLive:PackDirectory
        ↓ 5s 轮询，选"每个世界最新的一版"
PcgLivePackPump（本网关）
        ↓ PcgLivePackWireMessage → IPlayerPushService
在线角色（按区域订阅过滤）
        ↓ 客户端 PcgLivePackMessageHandler → 世界校验 → 账本 → 体积
```

| 文件 | 职责 |
|---|---|
| `Horizon.Game.Core/World/PcgLivePackCatalog.cs`（新） | 纯扫描：递归找 `*.json`，解析 + 验校验和，按世界取最高修订；同修订两份不同校验和 → 保留先读到的那份并报冲突；`IsNewer` 判定"修订或校验和变化" |
| `Horizon.Game.Gateway/Services/PcgLivePackPump.cs`（新） | `IHostedService`，5s 轮询；按区域订阅推送（`IPcgRegionSubscriptionStore`），一个订阅都没有时退回全服；没有在线目标时不记账，等人进来再发 |
| `Horizon.Game.Gateway/Program.cs` | 与 `PcgSceneFanoutService` 并列注册 |

**为什么轮询而不是 `FileSystemWatcher`**：内容包是分钟级文件，5 秒轮询成本可忽略；而文件监听在容器、
网络盘、编辑器同时写文件的场景下漏事件是常态，漏一次就是"新内容永远发不出去"且没有任何报错。

**为什么校验和在网关算、签名不在网关验**：校验和是"文件没被改坏"的自洽判断，网关有能力做；
签名要用客户端信任锚对应的私钥，网关刻意不持有（见 §17）。

### 16.1 用法

1. 配置 `PcgLive:PackDirectory`（相对路径按工作目录解析；未配置时取 `<网关输出目录>/Content/PCG/Live`，目录不存在则静默空转）；
2. 把内容侧产出的 `PcgLivePackJson.ToWireJson(pack)` 文本存成 `*.json`；
3. 网关会在 5 秒内挑出每个世界的最高修订推送；同修订重签（校验和变了）也会再发一次。

### 16.2 验证

| 门 | 命令 | 结果 |
|---|---|---|
| Core（目录扫描） | `dotnet build Horizon.Game.Core -p:BuildProjectReferences=false` | 0 错误 |
| Gateway（推送泵） | `dotnet build Horizon.Game.Gateway -p:OutputPath=bin/verify-live/` | 0 错误（整图写独立输出目录，绕开运行中网关的 dll 锁） |
| 目录断言 | `dotnet test --filter PcgLivePackCatalogTests` | **10/10 通过**（缺目录/空目录/取最高修订/多世界排序/同修订冲突/坏 JSON/校验和不符/世界非正/IsNewer/递归子目录） |

### 16.3 阻塞：客户端强制验签，仓库内没有私钥

`PcgLivePackPolicy.TryAuthorize` 在验完校验和后**一定**会验签（`PcgLiveKeyRing` / `PcgLivePackSignature`），
没有"允许未签名"的开关；而客户端信任锚是写死在
`HundunWorld/Source/Game/PCG/PcgSceneTrust.cs` 里的开发公钥（`PcgLiveTrust` 复用同一把），
仓库里搜不到对应私钥（`BEGIN EC PRIVATE KEY` 零命中）。

所以现状是：**管道通了，但任何现在能写进目录的包到了客户端都会被"签名"这一步拒掉。**
要先定下密钥方案，内容才真正跑得起来：

| 方案 | 做法 | 代价 |
|---|---|---|
| A. 开发密钥对 | 生成一对 ECDSA P-256，公钥替换 `PcgSceneTrust.PublicKeyBase64`/`KeyId`，私钥只放在内容侧机器（环境变量/文件，不入库） | 客户端与内容侧要同步换钥；正式服必须换 |
| B. 仅开发环境接受未签名 | `PcgLivePackPolicy` 加 `AllowUnsigned`（默认 false），客户端只在编辑器/Development 配置下开 | 改的是一处开关，但一旦被带进正式包就等于关掉信任锚 |
| C. 内容侧即客户端 | 用客户端同款 `PcgLivePackMessage.TrySign` 在**本机**签名（PIE 验证用），密钥由测试代码临时生成 | 只适合自测，不能用于联机 |

建议顺序：先 C 做一次 PIE 端到端（确认管道和落地没问题）→ 再 A 换正式密钥。

> **已解决（M5.8）**：私钥一直在这台机器上——`%USERPROFILE%\.hundun\pcg-scene-signing-key.pem`
> 的公钥与信任锚逐字相同（指纹 `34a84e00af6fabe5`）。签发侧用环境变量
> `HUNDUN_PCG_SIGNING_KEY_FILE` 指过去即可；出包工具还会比对"签出的公钥"与客户端锚并明说是否一致。见 §36。

---

# M5.5：生产端的按输入去重（生成结果缓存）

## 17. 一句话

`PCGLiveGenerationCacheKey` 终于有消费方了：生产端（把"这一格该长什么"变成可分发的分块内容）
现在按**生成键**复用解析/编译结论——一片世界里 4096 个分块只解析编译一次，而不是 4096 次。

## 18. 为什么缓存的是"生成前校验"，不是点云

服务端刻意不跑生成（点云与网格在客户端算，见 M3 §4），所以它手里**没有**可缓存的几何输出。
它能替客户端先回答、而且值得缓存的是三件事里的前两件：

| 动作 | 每块都做? | 能不能复用 |
|---|---|---|
| 解析内嵌图 JSON + 编译校验 + 结构哈希 | 否 | ✅ 同一生成键完全相同 |
| 内容哈希（协议规定含分块坐标） | 是 | ❌ 坐标一变就变 |

键里**没有分块坐标**不是漏了：插件的随机流以 `(seed, 节点 id, 点下标)` 为键，分区时 seed 跨格共享
（见 `PCGPartitionRunner` 的说明），所以同一片世界里每一格的生成输入逐字相同。
这也解释了为什么"4096 块共用一条结论"是安全的——它们本来就是同一次生成的不同格子。

## 19. 改动清单

| 文件 | 改动 |
|---|---|
| `.../Live/PCGLiveGenerationCache.cs`（新） | `PCGLiveGenerationOutcome`（键、Ok、Verified、Error、StructuralHash、NodeCount、估算字节）+ `PCGLiveGenerationCache`：条数与字节双上限、LRU、`Hits`/`Misses`/`Evictions`/`RejectedOversize`、`Describe()`、`Clear()` |
| `.../Live/PCGLiveChunkProducer.cs`（新） | `TryProduce`（校验图 → 写回内容哈希，返回是否复用结论）与 `ProduceAll`（`PCGLiveProductionReport`：产出、复用、真解析次数、失败清单与原因） |
| `Tools/PCGGoldenRunner/LiveProducerTests.cs`（新）+ `Program.cs` + `.csproj` | 42 条断言：缓存上限语义、只有图名（未验证）、内嵌图（真编译 + 结构哈希确定性）、同键跨格复用但内容哈希仍变、失败结论缓存且不挡修好的图、批量读数 |

## 20. 三条口径

1. **"没得验"不许报成"验过了"。** 只有图名的分块，服务端手上一份文件都没有：
   `Verified=false` 如实记，而不是把"图在客户端预装"当成"服务端确认它能跑"。
2. **失败结论也缓存，但不会把修好的图一直挡住。** 内嵌图全文进生成键，图一改键就变；
   反复解析一份几 MB 的坏 JSON 只为了让日志再刷一遍同样的错，没有价值。
3. **缓存是加速，不是正确性。** `cache` 传 null 时结果逐字相同（断言里钉住了这一点）：
   缓存坏了、被清了、容量不够，都只会让构建变慢，不会让内容变样。

## 21. 验证证据

| 门 | 命令 | 结果 |
|---|---|---|
| PCG 黄金基线（含 M5.5 断言） | `dotnet run --project Tools/PCGGoldenRunner/PCGGoldenRunner.csproj` | **2795 通过 / 0 失败**（基线 2753；新增 42 条） |
| PCG 运行时插件 | `dotnet build HundunWorld/Plugins/PCG/Source/PCG.csproj -c Editor.Windows.Debug` | 0 警告 / 0 错误 |
| 游戏客户端 | `dotnet build HundunWorld/Source/Game.csproj -c Editor.Windows.Debug` | 0 错误 |
| 线上契约（含补块请求） | `dotnet test --filter "PcgLiveWireContractTests|PcgLivePackCatalogTests"` | **20/20 通过** |
| 联合体一致性 | `dotnet test --filter UnionRegistrationParityTests` | 3/3 通过 |

## 22. 仍缺（M5.5 之后）

| # | 缺口 | 说明 |
|---|---|---|
| 1 | **生产端的内容源**：还没有"把区域文档 / 规格展开成分块清单并写成包"的工具或规划器 | **M5.6 已做**，见 §23 |
| 2 | 密钥方案（§16.3 的 A / C） | 未变：管道通了，但没有私钥，包到客户端仍会被验签拒掉 |
| 3 | 整包快照的主动重同步策略 | 未变（§7 第 2 项） |

---

# M5.6：内容源（文档 → 世界分块 → 签名包）

## 23. 一句话

生产端有了上游：一份 `.pcgscene` 场景文档 + 世界 id + 分块边长，就能产出一版可以写进
`PcgLive:PackDirectory` 的内容包——网关的推送泵与补块处理器读的正是这种文件。

## 24. 三段分工（为什么分在三个工程里）

| 段 | 落在哪 | 为什么在这 |
|---|---|---|
| 展开：区域 → 世界分块 | 插件 `Live/PCGLiveChunkExpansion.cs`（新） | 只碰 Flax 侧数据（`PCGSceneDoc` / `PCGChunkContent`），且是纯函数——"第 (x,z) 格归谁"能在离屏断言里逐格核对 |
| 校验与哈希：生成键缓存 | 插件 `Live/PCGLiveChunkProducer.cs`（M5.5） | 一块输入只解析编译一次；同片世界的 28 块共用 2 个生成键 |
| 组装、签名、自检 | `Tools/PCGGoldenRunner/PcgLivePackBuild.cs`（新） | 它同时认识分块内容与内容包消息；网关/Silo 引用不了 Flax 插件，所以这一层不能下沉到服务端 |

## 25. 五条口径

1. **分块边长来自世界，不来自区域。** 客户端落地时按自己的世界网格对齐体积，边长不一致就会
   落到旁边的格子上；区域自己的 `Partition.CellSize` 只影响客户端内部怎么细分。
2. **同一格只能有一个来源。** 两个区域盖住同一格不是"合并"，是这份世界说不清：一格对应一个
   体积、一张图、一个种子。冲突报错并点名两个区域，不猜谁赢。
3. **旋转做不到就直说。** 内容包里的分块只带图、种子与参数，没有位置与旋转字段；带旋转的区域
   照样展开，但留一条警告——把它当成"已经考虑过了"才是真正让人查错方向的失败。
4. **一块坏，整版不出。** 生产端只要有一块失败就中止：带着空洞的世界比不发更糟，而修订号
   发出去就收不回。
5. **签了必须自检，没签必须说清。** 签名后用客户端**同一套** `PcgLivePackPolicy` 再验一遍
   （世界、修订、气候、校验和、逐块哈希、签名）；未签名时命令行明确写出"客户端会拒收"，
   而不是让工具报成功、客户端一片不显示。

## 26. 用法

```text
PCGGoldenRunner --pack <场景文档.pcgscene> --world <id> --chunk <边长> --out <目录>
                [--revision <N>] [--climate-key <键>] [--pack-id <id>] [--key <私钥.pem>] [--no-snapshot]
```

- `--key` 缺省读环境变量 `HUNDUN_PCG_SIGNING_KEY_PEM`；
- `--revision` 缺省沿用文档修订号；
- 输出文件名 = 确定性包 id：`world-<世界>-r<修订>-<文档校验和首 8 位>`，同一份文档重出不会改名；
- 例：`PCGGoldenRunner --pack HundunWorld/Content/PCG/Scenes/valley_north.pcgscene --world 720001 --chunk 500 --out Content/PCG/Live`

## 27. 验证证据

| 门 | 命令 | 结果 |
|---|---|---|
| PCG 黄金基线（含 M5.6 断言） | `dotnet run --project Tools/PCGGoldenRunner/PCGGoldenRunner.csproj` | **2827 通过 / 0 失败**（基线 2753；M5.5 42 + 本轮 32） |
| PCG 运行时插件 | `dotnet build HundunWorld/Plugins/PCG/Source/PCG.csproj -c Editor.Windows.Debug` | 0 错误 |
| 游戏客户端 | `dotnet build HundunWorld/Source/Game.csproj -c Editor.Windows.Debug` | 0 错误 |
| 真文档出包（未签名） | `PCGGoldenRunner.exe --pack .../valley_north.pcgscene --world 720001 --chunk 500 --out <tmp>` | 28 块 / 6372 字节 / 复用 26 块 / 1 条旋转警告 |
| 真文档出包（签名） | 同上 + `--key <临时 P-256 私钥.pem>` | 已签名、自检通过；换钥或换世界都被客户端口径拒掉（断言的 4 条覆盖） |

新断言的落点：展开段（负坐标格、边界格归属、排序、同区域共用一个生成键、关掉的区域、随文档带图、
参数原样带过、旋转警告、重叠冲突、超上限、零宽区域、缺图区域），出包段（块数/修订/快照、
生成键复用计数、校验和自洽、客户端政策通过、换钥/换世界被拒、线上文本往返后仍可验、包 id 确定性、
未签名版被政策拒收、空文档/世界 0/坏内嵌图整版不出）。

## 28. 仍缺（M5.6 之后）

| # | 缺口 | 说明 |
|---|---|---|
| 1 | **密钥**（§16.3） | 仓库里仍没有与客户端信任锚配对的私钥。本轮用临时密钥证明签名链路可用，但没有替换 `PcgSceneTrust`——那是一次需要人确认的换钥 |
| 2 | 气候规划 | **M5.7 已做**，见 §29 |
| 3 | 旋转/缩放区域的忠实表达 | 包里没有变换字段；要支持得先扩协议（`PcgLiveChunkPayload` 加变换，客户端落地时套用） |
| 4 | 增量包与删除 | 本轮只出整包快照（`Snapshot=true`、`BaseRevision=0`、无 `RemovedChunks`）；增量要先把"上一版内容"留在生产端 |

---

# M5.7：气候规划（时刻 + 天气 → 可签名结论）

## 29. 一句话

包里那份气候结论不再由人填：给出"第几天、几点、什么天气"，插件按季节、昼夜与天气**推出**
温度/湿度/积雪/风/湿润，并同时给出每块内容要背的气候键。

## 30. 改动之前是什么样

M5.6 的 CLI 缺省把气候留成**全零**：`Season=0、温度=0、积雪=0、风=0`。协议上它合法
（`IsValid` 全过），语义上它是"春 0°C、无雪无风"——而这份结论会进包、进签名、进每块内容的
气候键，等于给一份没人能解释的声明签了字。

另一半早就在插件里：`PCGClimateState.Quantize` / `ContentKey`（M3）。缺的只是"由时刻推出各字段"这一层。

## 31. 模型（只有两个来源，没有随机数）

| 输入 | 说明 |
|---|---|
| 年度相位 `YearPhase01` | 0..1，0 = 春起；0.25/0.5/0.75 为夏/秋/冬。按"第几天"折算的入口是 `FromDay(day 1..360)` |
| 时刻 `TimeOfDayMinutes` | 0..1439；昼夜温差 14:00 最高、02:00 最低，幅度 4.5°C |
| 天气期 `WeatherPhase` | 0 晴 / 1 雨 / 2 雪 / 3 暴风雪（就是 `EcologyPhase` 那一位） |
| 温度偏移 | 可选、与季节无关的修正（高海拔、寒潮） |

| 季节 | 基准温度 | 湿度 | 积雪 | 风 | 地表湿润 |
|---|---|---|---|---|---|
| 春 | 12°C | 55% | 5% | 3.5 m/s | 50% |
| 夏 | 26°C | 70% | 0% | 2.5 m/s | 45% |
| 秋 | 13°C | 60% | 0% | 4.0 m/s | 55% |
| 冬 | **-8°C** | 45% | 60% | 5.0 m/s | 35% |

四季基准按 `PCGSeasonBlend` 混合（换季是渐变，不是跳变），再叠加昼夜曲线与天气偏差
（晴更暖更干、雨更湿更冷、雪更冷、暴风雪风大积雪多），最后交给
`PCGClimateState.Quantize` 定点化——单位与客户端读的那份**逐字一致**。

冬天取 -8°C 而不是"比秋天低一点"的 -3°C：晴天正午会被昼夜曲线抬高约 4°C，
基准太暖会让"冬天晴天"算出 3°C 以上，积雪随即被判成"已化掉"，于是整季没有雪。
积雪的物理很简单——温度高于 3°C 时按 `(3 - T) / 6` 化掉，所以"夏天的暴风雪"积雪是 0。

## 32. 两条口径

1. **连续值不进内容身份。** `ContentKey` 仍只含季节、节气、天气期；温度/积雪/风只进
   `CanonicalKey` 与参数。换个钟点不会让整片世界重掷一次——这条在 M3 就定下了，本轮只是让它有人执行。
2. **越界夹紧，不抛异常。** 天气值偶尔抖出范围是常态，为此让整版内容被拒更糟；
   夹紧的口径与 `Quantize` 一致。

## 33. 接线

| 位置 | 改动 |
|---|---|
| `.../Live/PCGLiveClimatePlanner.cs`（新） | `PCGLiveClimateMoment`（相位/时刻/天气/温度偏移、`FromDay`）+ `PCGClimateWeather`（四季天气期名）+ `Plan`（推出 `PCGClimateState`） |
| `Tools/PCGGoldenRunner/PcgLivePackBuild.cs` | `PcgLivePackRequest.ClimateMoment`；**先定气候再展开**（气候键会进每块内容哈希，顺序反了就是两套键）；结果带 `PlannedClimate` 供命令行打印 |
| `Tools/PCGGoldenRunner/Program.cs` | `--day / --time / --weather / --temp-bias / --no-climate`；缺省"春中正午晴"，并把推出来的结论打印出来 |

```text
PCGGoldenRunner --pack .../valley_north.pcgscene --world 720001 --chunk 500 --out <目录> \
                --day 300 --time 14:30 --weather snow
```

## 34. 验证证据

| 门 | 命令 | 结果 |
|---|---|---|
| PCG 黄金基线（含 M5.7 断言） | `dotnet run --project Tools/PCGGoldenRunner/PCGGoldenRunner.csproj` | **2855 通过 / 0 失败**（基线 2753；M5.5 42 + M5.6 32 + 本轮 28） |
| PCG 运行时插件 | `dotnet build HundunWorld/Plugins/PCG/Source/PCG.csproj -c Editor.Windows.Debug` | 0 错误 |
| 游戏客户端 | `dotnet build HundunWorld/Source/Game.csproj -c Editor.Windows.Debug` | 0 错误 |
| 真文档 + 气候 | `--day 300 --time 14:30 --weather snow` | 冬 节气19 期2 **-3.1°C 雪87% 风5.7m/s**；内容键 `v1;s=3;t=19;e=2`；28 块 / 6820 字节 |

新断言：季节随相位、夏冬温差、冬季有雪而夏季无雪、节气随相位并在末端夹到 23、
14:00 比 02:00 暖、时刻夹紧、相位越界不炸、雨天更湿更冷、暴风雪风更大、
夏天暴风雪积雪为 0、冬季暴风雪积雪 >60%、温度偏移精确、**全量扫描**（101 相位 × 15 时刻 × 4 天气）
字段全部合法、确定性（同一时刻两次得到同一 `CanonicalKey`）、内容键忽略连续值但仍看得见钟点、
内容键随天气变、第几天折算、出包接线（气候键成为包键与每块键、显式键优先、印章数据、
线上往返十个字段不丢）。

## 35. 仍缺（M5.7 之后）

| # | 缺口 | 说明 |
|---|---|---|
| 1 | **密钥**（§16.3） | **M5.8 已确认私钥在仓库外并接回原钥**，见 §36；正式服仍需换钥 |
| 2 | 真实历法与天气源 | 现在"第几天/几点/天气"由调用方给；游戏日历与天气系统的输出还没有接进这条命令 |
| 3 | 旋转/缩放区域的忠实表达 | 未变（§28 第 3 项） |
| 4 | 增量包与删除 | 未变（§28 第 4 项） |

---

# M5.8：把私钥接回原钥 + 出包时核对信任锚

## 36. 一句话

一度以为"仓库里没有私钥"，于是生成了一对新开发密钥；核对后发现**旧私钥一直在这台机器上**：
`%USERPROFILE%\.hundun\pcg-scene-signing-key.pem`，它的公钥与仓库里的信任锚逐字相同
（指纹 `34a84e00af6fabe5`）。于是回退到原钥，只保留这一轮真正有价值的那部分——
出包工具在签名后拿自己导出的公钥与锚比一次，不一致就明说"客户端会拒收"。

## 37. 改了什么（回退后仍成立）

| 位置 | 改动 |
|---|---|
| `Tools/PCGGoldenRunner/PcgLivePackBuild.cs` | 结果新增 `TrustMatched` / `TrustNote`：签完先按自己的公钥自检，再比对"导出公钥 vs 锚"与 `KeyId`；摘要与命令行都写明结果 |
| `Tools/PCGGoldenRunner/PCGGoldenRunner.csproj` | 链接 `PcgSceneTrust.cs` / `PcgLiveTrust.cs`（纯常量）——工具与客户端**共用一份锚**，不再各记一份 `KeyId` |
| `Tools/PCGGoldenRunner/Program.cs` | 支持 `HUNDUN_PCG_SIGNING_KEY_FILE`（与 Silo 同一口径），并打印**密钥来源**（`--key` / 环境文件 / 环境 PEM） |
| `HundunWorld/Source/Game/PCG/PcgSceneTrust.cs` | 常量保持不变；注释写清私钥在本机的哪个路径、怎么配置、`KeyId` 算法与轮换步骤 |
| 私钥（仓库外） | `%USERPROFILE%\.hundun\pcg-scene-signing-key.pem`；本轮临时生成的 `pcg-signing-dev.pem` 已删除 |

## 38. 这一轮的真实教训

1. **"仓库里搜不到私钥" ≠ "私钥不存在"。** 它在本机用户目录、并已通过环境变量接进了 Silo；
   先看 `HUNDUN_PCG_SIGNING_KEY_FILE` 指向哪里，再谈换钥。
2. **换钥前先核对"新钥匙的公钥是否等于锚"。** 现在这件事是工具的一部分，不再靠人记得。
3. **环境变量也会过期。** 老终端里仍是旧路径；出包工具打印密钥来源，正是为了让
   "看起来配好了、其实用了另一把"一眼可见（本轮就是这样发现旧钥还在的）。

## 39. 本机配置（一次即可）

```powershell
# 用户级：Silo（场景文档签名）与出包工具都认这个环境变量
[Environment]::SetEnvironmentVariable('HUNDUN_PCG_SIGNING_KEY_FILE',
    "$env:USERPROFILE\.hundun\pcg-scene-signing-key.pem", 'User')

# 出包时也可以显式给路径
PCGGoldenRunner.exe --pack ... --key "$env:USERPROFILE\.hundun\pcg-scene-signing-key.pem"
```

已在运行的终端 / IDE / Silo 需要重启一次才会继承新值。

## 40. 验证证据

| 门 | 命令 | 结果 |
|---|---|---|
| PCG 黄金基线（含 M5.8 / M5.9 断言） | `dotnet run --project Tools/PCGGoldenRunner/PCGGoldenRunner.csproj` | **2894 通过 / 0 失败**（基线 2753；M5.5 42 + M5.6 32 + M5.7 28 + M5.8 12 + M5.9 27） |
| PCG 运行时插件 | `dotnet build HundunWorld/Plugins/PCG/Source/PCG.csproj -c Editor.Windows.Debug` | 0 错误 |
| 游戏客户端 | `dotnet build HundunWorld/Source/Game.csproj -c Editor.Windows.Debug` | 0 错误 |
| 真文档出包 | 环境变量指向原钥 | **已签名（34a84e00af6fabe5，与客户端信任锚一致）**，并打印密钥来源 |
| 反向验证 | 换一把临时钥匙出包 | 摘要与命令行都写"与信任锚不一致"，`TrustNote` 带锚指纹 |

断言：锚可解析且是 P-256、`KeyId == SHA-256(SPKI) 前 8 字节`、`KeyId` 为 16 位小写十六进制、
`PcgLiveTrust` 与 `PcgSceneTrust` 一致、公钥环里就是这把锚、**锚拒绝外来签名**、
出包不匹配时 `TrustNote` 带上锚的指纹且摘要写明"不一致"。

## 41. 仍缺（M5.8 之后）

| # | 缺口 | 说明 |
|---|---|---|
| 1 | 正式密钥与轮换入口 | 目前是开发密钥；多公钥轮换的配置 UI（§7 第 4 项）仍未做 |
| 2 | 游戏日历/天气源 | **M5.9 已做**，见 §42 |
| 3 | 旋转/缩放区域的忠实表达 | 未变（§28 第 3 项） |
| 4 | 增量包与删除 | 未变（§28 第 4 项） |

---

# M5.9：气候快照（游戏日历 + 天气系统 → 出包）

## 42. 一句话

出包工具的气候不再由人喂：游戏里 `/pcg climate export` 把当前区域的季节、节气、生态期与实测
温度/湿度/积雪/风速写进一份快照，工具用 `--climate-from` 读它——包里写的就是玩家看到的那片天气。

## 43. 为什么是"快照文件"

内容包在编辑器外构建，工具读不到游戏内存；而"世界现在什么天气"不该由构建者手填。
快照是两者之间唯一的接口：写它的（`PcgLiveClimateExport`）与读它的（`--climate-from`）
都走 `PCGLiveClimateSnapshot.ToClimate()`，不存在"两边各算一套"。

## 44. 三条口径

1. **实测优先，缺项才推算。** 快照里的 `NaN` 表示"这一项没有实测"，由模型补；而 `0` 是合法实测值
   （0°C、无风、无雪），拿它表示"不知道"会让冬天变成夏天。
2. **身份与数值分开。** 季节/节气/生态期决定内容键（`v1;s=..;t=..;e=..`），连续值只进参数。
   宿主的七个生态期原样写进 `e=`，另有一个四档模型值（晴/雨/雪/暴风雪）只为**缺测值**兜底。
3. **区域对不上就拒绝。** 快照来自区域 A、出包目标是世界 B 时直接报错，
   而不是把 A 的天气写进 B 的内容。

## 45. 接线

| 位置 | 改动 |
|---|---|
| `.../Live/PCGLiveClimateSnapshot.cs`（新） | 快照模型 + JSON（`NaN` 可写可读）+ `ToMoment`/`ToClimate` + `WeatherModelPhaseOf`（七个生态期 → 四档） |
| `HundunWorld/Source/Game/PCG/PcgLiveClimateExport.cs`（新） | 从 `WeatherDirector.CurrentEnvironment` 抓快照；写 `Saved/PCG/Climate/climate-<区域>.json` |
| `WorldScriptClient` | `/pcg climate`（只打印）、`/pcg climate export`（落盘）；`/pcg status` 多一行气候 |
| `PcgLivePackBuild` / `Program` | `ClimateSnapshot` 优先于 `ClimateMoment`；`--climate-from <快照.json>` |

```text
# 游戏里（PIE / 联机都可用，前提是天气已同步）
/pcg climate                 # 看一眼：季节/节气/生态期/温度/雪/风 + 内容键
/pcg climate export          # 写 Saved/PCG/Climate/climate-720001.json

# 出包
PCGGoldenRunner.exe --pack .../valley_north.pcgscene --world 720001 --chunk 500 \
    --out Content/PCG/Live --climate-from Saved/PCG/Climate/climate-720001.json
```

## 46. 验证证据

| 门 | 命令 | 结果 |
|---|---|---|
| PCG 黄金基线（含 M5.9 断言） | `dotnet run --project Tools/PCGGoldenRunner/PCGGoldenRunner.csproj` | **2894 通过 / 0 失败**（本轮新增 27 条） |
| PCG 运行时插件 | `dotnet build HundunWorld/Plugins/PCG/Source/PCG.csproj -c Editor.Windows.Debug` | 0 错误 |
| 游戏客户端 | `dotnet build HundunWorld/Source/Game.csproj -c Editor.Windows.Debug` | 0 错误 |
| 快照出包 | 真文档 + 手造快照（区域 720001 / 冬 / 节气19 / 生态期4 / -3.1°C / 雪90%） | 28 块 / 6937 字节；`v1;s=3;t=19;e=4`；签名与锚一致 |

新增断言：JSON 往返（含 `NaN`）、越界拒收（季节/节气/时刻/超大文本）、实测优先、
缺项回落到模型且不静默变 0、年度相位由"节气 + 节气内进度"算出、七个生态期逐个映射、
区域不符被拒、气候键下发到每块。

## 47. 仍缺（M5.9 之后）

| # | 缺口 | 说明 |
|---|---|---|
| 1 | 客户端实跑一遍 | `/pcg climate export` 需要 PIE 里有天气同步；本轮只验证了手造快照与编译 |
| 2 | 服务端权威 | 快照现在是**客户端**抓的；真联机时应由 Silo 按区域产快照，内容生产留在服务端 |
| 3 | 旋转/缩放区域的忠实表达 | 未变（§28 第 3 项） |
| 4 | 增量包与删除 | 未变（§28 第 4 项） |



