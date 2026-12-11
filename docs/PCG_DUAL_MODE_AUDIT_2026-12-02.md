# PCG 双模审计与升级：开发期构造场景 / 发布后 GM 实时更新

> 日期：2026-12-02
> 范围：`HundunWorld/Plugins/PCG`（客户端程序化生成插件）+ 与 GM 通道的接缝
> 结论：**"能生成"早就成立，"发布后还能改"的四格已全部补齐**；服务端分发按拍板口径（全服 / 256 KB / 修订权威在 Grain）落地，见 §7

---

## 1. 一句话结论

过去 PCG 只在**编辑期**成立：图和体积都是场景/磁盘里被烘死的东西，游戏打包之后世界长什么样已经定了，
GM 想改一片林子只能改代码重发版。

本次把"**一份文档描述一片世界**"这一层补上了：开发期读工程里的 `.pcgscene` 文件，发布后读热更目录或
GM 推来的同一份字节，走**同一条**落地路径（校验 → 修订裁决 → 差量 → 建/改/清体积 → 生成 → 审计）。
未变的区域一步都不动，改动可回滚（重放上一版），每次落地都留一条可读的审计。

| 能力 | 之前 | 现在 |
|---|---|---|
| 开发期构造场景 | ✅ 一个体积一个体积手摆 | ✅ 另可用一份文档描述整片（`PCGSceneDirector.ScenePath`） |
| 图从哪来 | 只认磁盘文件 | 磁盘文件 **或内存里的图**（含子图/分层），推送不必写玩家磁盘 |
| 发布后改世界 | ❌ | ✅ 热更目录 / 网络推送（GM 提交 → Grain 裁决 → 跨网关扇出 + 晚加入补发），每版带服务端签名 |
| 重复/乱序推送 | ❌ 无从分辨 | ✅ 修订号单调 + 同修订不同内容一律拒 |
| 落地留痕 | 只有 `Debug.Log` | ✅ 有界审计（修订/操作者/动作/原因），最新在前 |
| 回滚 | ❌ | ✅ 重放上一版（生成确定性，所以这是可证的而不是"试试看"） |

---

## 2. 现状审计（动手之前它到底有什么）

### 2.1 生成侧：能力远不止"撒点"

| 能力 | 落点 | 状态 |
|---|---|---|
| 三种产出模式 | `PCGVolume.Mode`：Bake / Runtime / Preview | ✅ Preview 真的不碰场景（`DryRun` + 不清理/不写地形） |
| 分区生成 | `PCGVolume.Partitioned` + `PCGPartitionPlanner/Runner` | ✅ 每格外扩再裁回，接缝可对齐 |
| 流式窗口 | `StreamRadius/KeepRadius/ChunkSize/Border/CellsPerRequest/MaxViewers` + `PCGStreamingDriver` | ✅ 含多视角并集、按块对齐、滞回、预算 |
| 级联层级 | `Hierarchical` + `PCGPartitionHierarchy` | ✅ 粗层只判定、细层才建东西 |
| 多层（一图一格） | `Layers` + `PCGPartitionLayer` | ✅ 层独立缓存与命名 |
| 结果缓存 | `PCGPartitionCache`（键含图结构哈希/覆盖版本/世界版本） | ✅ 复用与"拒绝复用"都有读数 |
| 地形合成 | `PCGTerrainWriter`（写在任何采样之前） | ✅ 写完把高度源交给上下文 |
| 子图 | `PCGSubgraphNode` + `PCGSubgraphInspector`（跨文件环检测） | ✅ 深度守卫 + 菱形复用不算环 |
| 描述式建图 | `PCGWorldSpec`/`PCGSpecCompiler`（一行一条指令） | ✅ 开发期文本 → 图 |
| 编辑器图工具 | `PCGGraphEditorWindow` + 参数面板 + 剪贴板 | ✅ |

**结论：生成能力不是瓶颈。** 单看 §2.1，"开发期构造场景"这一半其实已经成立（只是入口是一个体积一个体积地摆）。

### 2.2 运行时侧：四格空的

| # | 缺口 | 证据（改前） | 后果 |
|---|---|---|---|
| G1 | 图只能从磁盘加载 | `PCGVolume.GenerateOne` 里唯一的入口是 `PCGGraphFile.TryLoad`；`SubgraphLoader` 也只查文件 | 发布后的客户端没有工程 Content；就算有，也不该让 GM 往玩家磁盘写文件。**图不可变 ⇒ 世界不可变** |
| G2 | 一片区域 = 一个场景 Actor | `GraphPath/Seed/ParameterOverrides/Volume/...` 全是序列化字段 | 内容活在场景文件里，没有"可传输的一份描述"；改 20 个区域要改 20 个 Actor 的字段 |
| G3 | 没有修订/校验 | 无 | 重连补发、运维重复执行、两台网关乱序下发，都会把世界静默改回上一版 |
| G4 | 没有落地审计与回滚 | 只有 `Debug.Log` | 现场问"这是谁改的、改成了什么"时答不上来；改坏了只能再推一次（而不知道该推回哪一版） |

### 2.3 GM 侧：通道成熟，但没有 PCG 这一格

已有（`docs/DS_SCRIPTED_WORLD_SPAWN_DESIGN.md` §4）：`GmScriptCommandMessage` → 网关只认 `MessageHeader.AuthToken` 的身份 →
`IGmCommandGrain.TryConsumeScriptAsync` 裁决（权限位/配额/距离/模板白名单）→ 审计落 Redis + SQLServer。
它能做的是**世界实体**（怪/NPC/事件/触发区），执行体在 DS。

PCG 的场景内容在执行体上是**客户端**（生成发生在各客户端的场景里，DS 不渲染）。
所以 PCG 的 GM 通道不是"再加一个 `/spawn`"，而是"把一份文档分发给会话"——这是 §7 要拍板的那一格。

---

## 3. 设计：一份文档，两条来路

`PCGSceneDoc`（`Runtime/PCGSceneDoc.cs`）是这次新增的唯一"新概念"：

```
PCGSceneDoc
├─ Format / Name / Revision / IssuedAtUtcTicks / Operator / Note / Checksum
├─ Graphs[]  { Name, Json }              ← 随文档走的图（发布后自足，不依赖目标机器有文件）
└─ Areas[]   PCGSceneArea
   ├─ Id / Enabled / Graph / Mode
   ├─ Position / Rotation(欧拉角,度) / Scale / VolumeMin / VolumeMax / Seed
   ├─ Partition  { Enabled, CellSize, Padding, WorldVersion, Hierarchical, CoarseSize, Levels, MinCoarsePoints }
   ├─ Streaming  { Enabled, Center, Radius, KeepRadius, ChunkSize, Border, CellsPerRequest, MaxViewers }
   ├─ Layers[]   { Name, Graph, SeedOffset, CellSize, Padding }
   └─ Parameters[]{ Name, Kind(Float/Int/Bool/Vector), Number, Vector }
```

四个刻意的取舍：

1. **图 JSON 与 `Content/PCG/Graphs/*.json` 完全同格式。** 开发期把图文件内容贴进 `Graphs[]` 就是
   "自足的一版"，不用第二套格式、也不用导出工具。子图与分层都从同一份图谱解析，**不会出现"主图是新的、子图还是旧的"**。
2. **`Id` 是跨修订的身份，不是下标。** 改一个区域的字段就用同一个 id；删掉就真的没了。
   id 收紧到 `[A-Za-z0-9_-]`（≤48）——它同时进 Actor 名、日志与审计，允许空格只会让现场更难读。
3. **`Revision` 由签发方单调递增，接收方拒绝回退。** 见 §6.2 的裁决。
4. **`Checksum` 防传输损坏，不防篡改。** 它是无密钥 SHA-256，谁都能重算；防篡改必须靠服务端签名
   （与 `ScriptGrantTokenSigner` 同一套）。文档里写这句，是因为"把校验和当签名"是这类设计最常见的误读。
   工程文件与回滚**不校验**校验和——设计者在编辑器里手改之后还要重算哈希，只会让人把这个功能关掉。

正例见 `Content/PCG/Scenes/valley_north.pcgscene`（两区域：谷底分块流式 + 坡地整块）。

---

## 4. 应用计划：只动变的那部分

`PCGScenePlan.Build(current, next)`（`Runtime/PCGScenePlan.cs`）把两版文档折成动作清单：

- **判据只有一个**：区域的 `ContentSignature()` 是否逐字相同（内容指纹）。
- **图包也参与比较**：区域字段一个字没改、但 `Graphs[]` 里那张图换了内容，同样算一次变更
  （按 FNV-1a 64 比图 JSON，不是比字符串——百 KB 的图每次落地都逐字比会白花几十毫秒）。
  漏掉这一步的表现是"GM 推了新图、日志说与当前一致"，而两步都自称成功。
- **动作**：`Remove`（场景有、文档没有，或 `Enabled=false`）→ `Update` / `Add`（按文档顺序）。
- **顺序**：移除先做。否则"删掉 A、新增 B"在同名/同 id 边界上会撞到一件正在销毁的 Actor。
- 未变的区域**一步都不做**：不重编、不重算、不重建 Actor。

### 内容指纹为什么是唯一判据

先写成"逐字段 `if` 决定要不要重建"是更自然的写法，但那有一个沉默的失效模式：
新增字段时忘了加一条 `if` ⇒ **改了它、场景没动**。所以反过来：
指纹进 → 决定要不要重建；`ExplainChanges` 只负责**解释**（graph/seed/transform/volume/partition/streaming/parameters/layers），
说不清就报 `content`——行为仍然正确，只是理由诚实。

这条由离屏断言逐字段盯着（§9 第 6 组，28 个字段挨个改一遍，要求"指纹变 + 恰好一条 Update + 理由不是 content"）。

### 参数与层的顺序

- 参数按**名字**比较（数组顺序不是内容）：设计者把两行挪个位置不该让整片林子重算。
- 层按**下标**比较（顺序是内容）：层序号进产出命名与种子偏移，调换顺序得到的是另一套东西。

---

## 5. 审计：现场诊断，不是合规归档

`PCGSceneAuditLog`（`Runtime/PCGSceneAudit.cs`）：有界 128 条，最新在前，记
`修订号 / 结局 / 来路 / 操作者 / 校验和前 16 位 / 区域数 / 动作摘要或拒绝原因`。

- **被拒绝也留痕**：现场最需要事后核查的恰恰是"谁试过但被拒"。
- **有界是刻意的**：这是诊断记录；合规归档在服务端（Grain 的持久审计），两边用修订号 + 校验和对齐。
- **身份口径**：`ApplyDocument(..., authenticatedOperator, ...)` 传了传输层认定的身份就以它为准；
  文档里的 `Operator` 是自报的，只在没有权威身份时使用，且两者不一致时审计里写成
  `权威身份（文档自报 xxx）`——"谁签发的"只能有一个真值源。

---

## 6. 落地执行者：`PCGSceneDirector`

`Runtime/PCGSceneDirector.cs`，一个 Actor + 一个逐帧驱动 Script（与 `PCGStreamingDriver` 同一个分工理由：
Flax 的 update 钩子只挂在 `Script` 上）。

### 6.1 关键行为

| 行为 | 做法 | 为什么 |
|---|---|---|
| 所有权 | 体积是本导演的**子级**，名字 `PCG_Area_<id>` | 结构性所有权扛得住场景存盘与脚本重载（与 `PCGVolume.Clear` 同一条纪律） |
| 认领而不是重建 | 先按名字找已有子体积，再新建 | 场景存过盘之后这些体积是真实 Actor；无视它们会得到两套重叠产出，且有一套永远清不掉 |
| 生成预算 | `MaxGenerationsPerApply`（默认 4）+ 排队 + `ProcessPending` | 20 个区域在同一帧生成 = 客户端卡一整秒；排队不丢东西 |
| 图预检 | 落地前先确认每个引用都能解析（文档里或磁盘上） | 一半建成、一半缺图 = 既不是旧世界也不是新世界，回滚还得多来一次 |
| 失败口径 | 部分区域配置失败 → 结局记 `Failed` 并返回 false，但**已成功的部分保留** | 与"要么全成要么全不成"相比，这更接近现场想要的结果（能用的先用着），而审计把失败点名列出来 |
| 回滚 | 重放上一版（`_history` 最多 8 版，强制放行修订） | 生成是确定性的，所以"回到上一版"是可证的；反向操作账本会随代码演进失配 |
| 流式心跳 | `TickStreaming()` 逐帧调每个流式体积的 `UpdateStreaming()`；`StreamFollowActor` 指定跟谁 | 文档能写"窗口多大"，写不出"跟着谁"（那是运行期对象引用）。不调它，窗口会停在文档给的中心上 |
| 重新生成全部 | `RegenerateAll()`（丢掉编译产物与缓存） | 开发期改了**磁盘上的图文件**之后用：文档没变，差量正确地判成"没变"，而设计者要的是"用新图重跑一遍"。线上不该用 |
| 清空 | `ClearAll()`：清产出 → 销毁体积 → 忘掉当前文档 | 换场景/回编辑器时用 |

### 6.2 修订裁决

| 情况 | 结果 |
|---|---|
| 首次 | `Accept` |
| 更新（更大） | `Accept` |
| 相同且内容相同 | `Duplicate`：拒（重复推送） |
| 相同但内容不同 | `Duplicate`：拒，并告诉对方"改了内容就把修订号加一" |
| 更旧 | `Stale`：拒（网络重排/旧包），除非 `force`（只给回滚用） |

`Rollback` 走 `force`，因为它的语义就是"往回走"。

### 6.3 两条已有的来路 + 一条待接的

| 通道 | 入口 | 状态 |
|---|---|---|
| 工程文件（开发期） | `ScenePath` + `ApplyFromProject()`；`PCGSceneDirectorDriver.OnStart` 自动落地 | ✅ 可用 |
| 热更目录（发布后运维/联调） | `Saved/PCG/Live/*.pcgscene`，按"文件名 + 最后写入时间"轮询 | ✅ 可用（`AllowLiveUpdates` 可关） |
| 网络推送（GM） | `ApplyDocument(json, PCGSceneOrigin.Remote, authenticatedOperator, out error)`；上行 `/pcg push`，下行 `PcgSceneUpdateMessage` | ✅ 可用（服务端见 §7） |

热更轮询按 mtime 而不是每次读全文：它被逐帧调用。"同一秒内改两次会漏掉后一次"是刻意接受的代价。

**线程约束（必须写下来）**：`ApplyDocument` 会建 Actor、跑生成，**只能在场景/主线程调用**。
GM 消息处理器若不在主线程，必须先 marshal 过去。

---

## 7. 与 GM 通道的接缝（已落地）

三个产品问题已拍板，服务端与客户端全链接通。做法与契约：

| # | 拍板口径 | 落点 |
|---|---|---|
| Q1 | **全服** | `WorldScriptCommandHandler.PushPcgAsync` 走 `IPlayerPushService.GetOnlineCharacterIdsAsync()`（本网关在线角色），逐个写连接；`WorldPcgSync` 只补发给调用者本人 |
| Q2 | **256 KB 以内** | `PcgSceneLimits.MaxDocumentBytes = 256 * 1024`：客户端打包时先量、超限先剥 `EditorData` 再量；网关二次拦截（不进 Grain RPC）；Grain 按 UTF-8 字节数兜底（字符数会低估中文文档的带宽） |
| Q3 | **修订由 Grain 持有** | `PcgSceneGrain`（`IPcgSceneGrain`，Key = 0）持久化当前 `Revision / Checksum / Document / Operator / UpdatedAt`（Orleans `GameStore` → Redis）。提交按"当前 + 1"乐观并发，抢输的一方拿 `StaleRevision` 与当前修订号，重取再试 |

### 7.1 契约（与脚本通道同源，复用同一套身份与审计）

1. `ScriptOp` 增补 `WorldPcg = 8` / `WorldPcgSync = 9`；文档原文走既有 `GmScriptCommandMessage.SceneDocument` 字段，
   不新占 union tag。`PcgSceneUpdateMessage`（union tag 294，`MessageType.PcgSceneUpdate = 1111`）承担下行，
   广播与补发同一份字节、同一条落地路径。
2. `ScriptPermissionFlags.WorldPcg = 1u << 13`（`1u << 12` 已被 `SpawnWorldObject` 占用）。
   `RequiredFlagFor` 补了 `WorldPcg → WorldPcg` 与 `WorldPcgSync → 0`（补发只读，不需要换场景的权限）；
   `GameMaster` / `Admin` 档含这一位，`WorldDirector` 档**不含**——换世界外观的影响面与"脚下刷一只怪"不同量级。
3. `WorldScriptCommandHandler`：身份只取 `MessageHeader.AuthToken`（现有纪律），
   `WorldPcg` 交 `IPcgSceneGrain.SubmitAsync` 裁决（权限位 / 体积 / 修订并发），受理后由网关广播；
   `WorldPcgSync` 交 `GetCurrentAsync` 只回本人。两者都**不经 DS**——DS 不渲染场景内容。
4. 客户端：`PcgSceneMessageHandler`（下行转交）→ `PcgSceneClientBridge`（网络线程切主线程）→
   `PCGSceneDirector.ApplyDocument(..., Remote, operatorId, out error)`；
   `WorldScriptClient` 增 `/pcg push <文档> | sync | status`。
   **进入 GameWorld 时会自动静默补发一次**（`RequestPcgSyncSilently`）：广播只送达推送那一刻在线的人，
   晚加入/重连的客户端没有这一次补发就会与权威世界分叉；成功不刷聊天，失败才提示。

### 7.2 跨网关即时扇出（已落地）

"全服"不再等于"提交者那一台网关的在线集合"：

1. 每台网关启动时，`PcgSceneFanoutService` 以 `IGrainObserver` 向 `IPcgSceneBroadcasterGrain`（Key = 0）订阅，
   **每 30 秒重订一次**（Grain 会被回收、Silo 会重启、网关会重连；订阅是进程内状态，不持久化）。
2. GM 提交被 `IPcgSceneGrain` 受理后，提交方网关做两件事：
   **先直接写本网关在线连接**（自己也在"全服"里），再调
   `IPcgSceneBroadcasterGrain.PublishAsync(payload, excludeGatewayId: 本网关)` 推给其它网关。
   排除自己是避免同一批玩家收到两遍；即使订阅还没建立，本网关这一路也一定送达。
3. 每台收到广播的网关只写**自己的**在线连接；调用失败（网关已退出）的 observer 会被就地摘除，
   不影响同一版继续送往其它网关。

边界：订阅是内存态，网关进程崩溃重启后最多有 30 秒的"新版本收不到"窗口——这段时间内该网关的
玩家仍可通过入世自动补发或 `/pcg sync` 从 Grain 取回当前版本，不会永久分叉。

### 7.3 内容级防伪（已落地）

修订闸只能防"乱序 / 重推 / 两台机器并发抢同一版"，防不了"有人伪造一份修订更大的文档"。
现在补上了服务端签名这一格：

- **算法**：ECDSA P-256 / SHA-256，DER 签名，Base64 传输。
- **签名覆盖**：`Revision + Checksum + Document` 的规范字节（字段顺序、长度前缀、大端整数固定）。
  只签文档不签修订，旧文档可以配更大的修订号重放；只签修订不签文档，改内容不会被发现。
- **私钥**：只在服务端，来源三选一（优先级从高到低）：`PcgScene:SigningKeyPem` 配置原文 →
  `PcgScene:SigningKeyFile` 指向的 PEM 文件 → 环境变量 `HUNDUN_PCG_SIGNING_KEY_PEM`。
  **绝不允许写入仓库**；缺密钥时 `PcgSceneGrain` 直接拒绝受理（fail-closed），不会先收下再补签。
- **公钥**：客户端内置在 `PcgSceneTrust.PublicKeyBase64`（公钥泄露不构成风险）。
  客户端在**落地之前**验签；验不过就一步都不动，并往导演审计里写一条 `Rejected`。
- **轮换**：服务端换私钥 → 用 `PcgSceneSignature.TryExportPublicKey` 导出新公钥 →
  替换 `PcgSceneTrust` 并重新发布客户端。客户端不认识新公钥时会拒收并留痕，而不是安静显示旧世界。
- **失败口径**：客户端 `PcgSceneUpdateMessage.Signature` 为空、内容被改、修订被改、换了钥匙，
  全部拒绝。校验和仍由客户端按内容重算（`PCGSceneDoc.VerifyChecksum`），与签名一起构成两层检查。

密钥生成的参考做法（仓库外执行，公钥贴进客户端）：

```powershell
openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out "$env:USERPROFILE\.hundun\pcg-scene-signing-key.pem"
openssl pkey -in "$env:USERPROFILE\.hundun\pcg-scene-signing-key.pem" -pubout -outform DER | base64
```

本机开发若没装 openssl，可用任意 .NET 10 控制台执行
`ECDsa.Create(ECCurve.NamedCurves.nistP256)` 后 `ExportPkcs8PrivateKeyPem()` /
`ExportSubjectPublicKeyInfo()`，与此等价。

---

## 8. PIE 走查清单（这几步只能在活场景里看）

前提：`scene` 里放一个空 Actor → 加 `PCGSceneDirector`，`ScenePath = valley_north`，
再给它加 `PCGSceneDirectorDriver`（`Target` 指向导演）。图用 `demo_valley`。

1. **首次落地**：进 PIE → Console 出现 `落地 #1（Project）——新增 2、更新 0、移除 0（未变 0）`；
   场景树里出现 `PCG_Area_valley_floor` / `PCG_Area_valley_slope` 两个体积，各自带产出。
2. **未变不动**：再调一次 `ApplyFromProject`（或在 Console 里调 `ApplyDocument` 同一份）→
   日志为 `与当前一致，未做任何改动`，且**没有任何 Actor 被销毁重建**（看 `GeneratedActorCount` 前后一致）。
3. **改一处只动一处**：把 `valley_slope` 的 `Seed` 改掉、`Revision` 加一，存盘；
   热更目录丢一份同名文件（或直接调 `ApplyDocument`）→ 只有 slope 重生成，floor 一个 Actor 都没变。
4. **修订闸**：把 `Revision` 改回 1 再推 → 拒绝，`Status` 里能看到"被拒绝"，审计最后一条是 `Stale`。
5. **回滚**：`Rollback()` → 世界回到第 1 步的样子（确定性的：同样的文档 + 同样的种子）。
6. **关闭开关**：`AllowLiveUpdates = false` → 热更目录里的文件不再生效（工程文件仍可 `ApplyFromProject`）。
7. **流式跟着人走**：把导演的 `StreamFollowActor` 指向本地玩家 → 走出 `StreamRadius` 之后
   旧格子被收走、新格子被生成（日志里有 `cells ... executed/reused`）；不指它时窗口停在文档中心
   （`valley_floor` 的 `Streaming.Center`），看起来像"流式没生效"——这是刻意的默认，不是 bug。
8. **恢复干净**：`ClearAll()` → 两个体积连同产出一起消失，手摆的场景内容一个不动。
9. **改图文件的开发环**：改 `Content/PCG/Graphs/demo_valley.json` 后重新调用 `ApplyFromProject`，
   预期日志为"与当前一致，未做任何改动"（文档确实没变）；要让新图生效走 `RegenerateAll()`，
   或者选中那个体积点它自己的生成按钮。这是刻意的分工，不是漏了一条。
10. **网络推送（GM）**：`/pcg sync` 先对齐 → 改文档（`Revision` 与内容一起改）→ `/pcg push valley_north`；
    聊天回显 `已受理第 #N 版（本网关送达 M 个在线角色）`，按差量只动变了的区域。
    第二个客户端晚登录进世界时自动补发同一版（Console 有 `已落地（补发）`）；
    若手上版本落后，推送回 `StaleRevision` 并附当前版本号，`/pcg sync` 后重试。
    文档超 256 KB 时先剥图的 `EditorData` 再量，仍超限则客户端直接拒绝打包。
11. **验签闸**：抓一帧 `PcgSceneUpdateMessage`，把 `Document` 改一个字节再喂给客户端 →
    Console 报"验签失败，已拒绝落地"，世界**一步都不动**，`/pcg status` 的审计最后一条是
    `已拒绝 [Remote] … 验签失败`。把签名换成另一把钥匙签的也应得到同一结果。

---

## 9. 验证证据（本次实测）

| 门 | 命令 | 结果 |
|---|---|---|
| 插件编译 | `dotnet build Tools/PCGVerify/PCGVerify.csproj -p:EngineRoot="...Flax_1.13"` | **0 错误**，7 警告（与改前逐条相同，全是既有的 CS0618） |
| 离屏断言 | `dotnet run --project Tools/PCGGoldenRunner/PCGGoldenRunner.csproj -p:EngineRoot="...Flax_1.13"` | **2370 passed / 0 failed**（改前基线 2123 / 19；本次补 197 条 + 恢复示例后原 19 条转绿） |
| 示例文档 | `dotnet Tools/PCGGoldenRunner/bin/Debug/net10.0/PCGGoldenRunner.dll HundunWorld/Content/PCG/Scenes/valley_north.pcgscene` | `OK #1 valley_north: 2 个区域` + `首次落地将：新增 2、更新 0、移除 0（未变 0）` |
| 服务端规则 | `dotnet test Horizon.Game.Gateway.Tests --filter "FullyQualifiedName~PcgScene|FullyQualifiedName~WorldScript"` | **59 passed / 0 failed**（`PcgSceneGrainTests` 14 + `PcgSceneSignatureTests` 8 + `PcgSceneBroadcasterGrainTests` 5 + `WorldScriptCommandHandlerTests` 17 + `WorldScriptWireContractTests` 8 + `WorldScriptRoutingTests` 7；含签名往返/篡改/缺私钥、扇出/摘除死网关/排除提交方、提交/拒绝/超限/补发/兜底） |
| 客户端编译 | `dotnet build Source/Game.csproj -c Editor.Windows.Development -p:Platform=x64` | **0 错误**；`Game.CSharp.dll` 已更新。首跑报 `CS0246 PCG 命名空间不存在`，根因是 `Game.Build.cs` 缺 `PublicDependencies.Add("PCG")`（不是 ProjectReference 的问题），已补 |

### 9.1 一条命令重建重启整链

协议/接口改动后（本次的签名字段与广播 Grain 就是这种改动），三台服务必须一起换成新程序集，
且服务运行时 bin 里的 DLL 被占用、`dotnet build` 只会得到 MSB3027/MSB3021。用：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\rebuild-restart-chain.ps1 -DryRun   # 只看计划
powershell -ExecutionPolicy Bypass -File scripts\rebuild-restart-chain.ps1            # 停 → 编 → 起
powershell -ExecutionPolicy Bypass -File scripts\rebuild-restart-chain.ps1 -NoRestart # 只停 + 编
```

- 只停**本仓库路径下**的 Silo / Gateway / DsHost，不碰别处的同名进程；
- 编译顺序是 契约 → 接口 → 核心 → Grain → Silo → Gateway → DsHost，失败时指明是哪一个；
- 启动时自动注入 `PcgScene__SigningKeyFile` / `HUNDUN_PCG_SIGNING_KEY_FILE`
  （默认 `%USERPROFILE%\.hundun\pcg-scene-signing-key.pem`，可用 `-PcgSigningKeyFile` 覆盖）；
- 客户端默认不编；需要时加 `-BuildClient`，之后在 Flax 编辑器里再"重新编译脚本"一次。

新增的 197 条断言分六组：

1. **编解码 16 条**：全字段往返、中文操作者、往返后内容指纹逐字不变（否则每次推送都会全量重建）、
   同一模型两次序列化逐字相同（校验和才有意义）。
2. **结构校验 30 条**：高版本拒绝并说明上限、重复/非法 id、倒置体积、零缩放、NaN、
   格子为 0、流式无分区、无滞回、级联只有一层、未知 Mode、坏图、缺 `Areas`、空 `Areas` 合法……
3. **应用计划 18 条**：一致即空、只改文档级字段不重建、首次全 Add、增删顺序、`Enabled=false` 按移除、
   参数换序不算内容、图层换序算内容、只改随文档的图也要重生成（含"同一张图重发不算变更"、
   "从文件切到随文档带算变更"）、计划文本确定、空文档清空全部。
4. **修订裁决 7 条**：首次/更新/重复/同号不同内容/更旧/强制。
5. **审计 10 条**：有界丢最旧、倒序、计数、格式化、空审计、清空。
6. **指纹覆盖 28 条**（每条 3 个断言）：把 §3 里的每个内容字段挨个改一遍，要求"指纹变 + 恰好一条 Update + 理由不是兜底 content"。
   这一组是防止未来加字段忘了进签名的那道门。

### 原先的 19 条失败：已修复

改前基线是 2123 / 19，根因只有一个：**`Content/PCG/Specs` 不在仓库里**（示例 `.pcgspec` 被另一路移到了
`Tools/_before_specs`），于是 `SpecTests` 里那批"读仓库示例"的用例全部落到"夹具为空 / 找不到源码根"。

本次把 7 份示例恢复到 `Content/PCG/Specs`，并**按当前描述语言改到能真跑**（不是原样搬回）：

- **模型改成内建名字**（`Cone` / `Sphere` / `Cube` / `Plane`）：旧文件里既有 `Content/PCG/Models/*.flax`
  这类工程里不存在的相对路径，也有 `C:/Program Files (x86)/Flax/Flax_1.12/...` 这类钉死机器的绝对路径，
  两条都被"存量对账"那道门判红。
- **路面从 `model "Plane"` 改成 `geometry grid geometry-size`**：竖着的面片铺出来像一排墙，
  四道与示例相关的断言专门盯着这一点（"不再有第二条竖直面片的路"、"每一条路都改成了自己的水平网格"）。
- **密度抽签的期望件数补足**：`township` / `demo_township` 的林带与路肩灌木原先 `per-block 1.2/3`，
  `fade` 又把远处密度压到 0，整层期望件数不足 1 —— 引擎里一件都不摆，而别的门全绿。
  改成 `per-block 12/30` 后两条都真出东西。
- `demo_township` 补了第二道 `except`（城绕开村心 + 庄角晒谷场），让"每一处 except 都真的挖掉了地块"
  这条断言有东西可查，而不是空转。

改后这 19 条全部转绿（总计 2370 / 0）。

### 顺手记一个真实的坑

`Vector3` 不能直接交给 System.Text.Json：Flax 的 `Vector3` 除了 `X/Y/Z` 还有 `Normalized`、`IsNormalized`
这类**返回同类型的属性**，序列化器会顺着 `Normalized.Normalized.Normalized…` 一路写到深度上限，
抛 `A possible object cycle was detected … $.Areas.Position.Normalized.Normalized…`。
第一次跑离屏断言就在这里炸的（不是理论风险）。
现在 `PCGSceneDocJson` 带一个显式转换器：**写**成 `[x, y, z]`，**读**两种形状都认（数组与 `{X,Y,Z}`）。
`PCGGraphJson` 早就绕开了这件事——它用 `ValueRecord`（kind + 字符串）而不是引擎类型，所以没踩到。

### 环境说明

`Tools/PCGVerify` 与 `Tools/PCGGoldenRunner` 的 `EngineRoot` 默认写的是 `Flax_1.12`，而本机装的是 `Flax_1.13`。
未改这两个工程（避免在别的机器上反而坏掉），验证时用 `-p:EngineRoot="C:\Program Files (x86)\Flax\Flax_1.13"` 覆盖。
跑这两道门时请带上这个参数，否则会得到一堆 `CS0246 找不到 Vector3`——那是路径问题，不是代码问题。

---

## 10. 明确的边界（不做的，以及为什么）

1. **跨网关扇出有 30 秒的订阅窗口**（§7.2）：网关重启/集群抖动后重订阅最多晚 30 秒；
   这段时间内该网关玩家靠入世自动补发或 `/pcg sync` 收敛，不会永久分叉。
   订阅不持久化是有意的：持久化一个已死的 observer 只会让每次广播白等一次超时。
2. **文档不落库**：与脚本化世界生成同一条决定——GM 的即兴改版是运营动作，不是世界资产。
   要长期存在请把它变成工程里的 `.pcgscene`。审计链不受影响。
3. **不支持"同一个区域分属两个导演"的语义**：所有权按父子关系划分，跨导演同名 id 互不影响（各自是各自的孩子）。
4. **不做增量网格**：一次改版里"只重算变了的那几格"没有做——变的是整块区域，缓存按区域作废。
   分区层面的逐格复用仍在（`PCGPartitionCache`），只是同一区域参数一变就整片作废。
5. **热更目录不做文件监听**：用轮询（默认 1 秒），因为 Flax 的 `FileSystemWatcher` 回调线程不在场景线程，
   在那上面建 Actor 是错的。
