# PCG 实时世界 M1 实施记录

> 日期：2026-12-03
> 对应方案：`docs/PCG_LIVE_WORLD_PLAN_2026-12-03.md`
> 范围：M1「区域文档 + 地形/群落数据落地 + 服务端权威 + 命令式入口」
> 状态：**M1 已完成并验证**；M2（游戏内 GM 面板）与 M3/M4 见 §5

---

## 1. 这一轮到底做了什么

一句话：**GM 现在能在发布后的世界里改一块地的地形，改动会按区域发给关心该区的玩家，晚进区的玩家也能收敛到同一版。**

方案里最关键的取舍已经落地——地形编辑不改高度图，而是给采样链加一层"算子覆盖层"：

```
DemGrid + HybridHeightSource
        ↓
HeightSampler.SampleElevationCm(unitDir)     ← 基场 + 细节
        ↓
HeightOverlay.DeltaCm(本地 east/south, 基高程) ← 新增：GM 的抬升/压低/压平/挖河/山脊
        ↓
近景 Terrain patch / 中景 mesh / 服务端地面约束  ← 同一条链，双端一致
```

服务端（`Horizon.DsHost`，无 Flax）与客户端引用同一份 `Horizon.Planet`，
所以"GM 改完以后地面在哪"两端各算一遍也不会分叉。

---

## 2. 新增/修改的文件

### 2.1 共享内容层（`Horizon.Planet`，无引擎依赖）

| 文件 | 内容 |
|---|---|
| `Content/RegionContentTypes.cs` | `RegionVec2/3`、参数、多边形数学（面积/包含/包围盒） |
| `Content/PcgRegionDoc.cs` | 区域文档模型、上限、内容哈希（`Seal/Verify`） |
| `Content/PcgRegionDocJson.cs` | 手写规范化 JSON（固定字段顺序）+ 解析 |
| `Content/HeightOverlay.cs` | 地形算子求值 + 512 m 空间索引 + 边界羽化 + 原子快照 |
| `Content/RegionDocValidator.cs` | 结构/边界/体积/参数/图白名单前置校验 |
| `HeightSampler.cs` | 可选覆盖层 + `SetOverlay`（换区时只换引用） |
| `PlanetPatchSampler.cs` | patch 填充直接用局部坐标求覆盖层增量；并行采样器带上覆盖层 |
| `PlanetTerrainStreamer.cs` | 覆盖层生效时绕过磁盘缓存（缓存键不含区域内容哈希） |
| `PlanetHeightField.cs` | `TryCreate*` 重载：装配时把覆盖层装进采样链 |
| `PlanetBiome.cs` | `Classify(..., BiomeRules, eastM, southM)`：强制群系多边形覆盖 |
| `PlanetScatter.cs` | `BuildPatch(..., BiomeRules)`：排除区、密度缩放、物种阈值覆盖 |

### 2.2 服务端

| 文件 | 内容 |
|---|---|
| `Horizon.Game.Message/Security/PcgRegionSignature.cs` | 区域签名域分离（`region:` 前缀），复用 P-256 |
| `Horizon.Game.Message/Network/WorldScriptMessages.cs` | `ScriptOp` 10–15；`PcgSceneUpdateMessage.RegionId/BaseHash`；GM 命令 `RegionId/RegionIds`；结果消息带区域文档/清单 |
| `Horizon.Orleans.Interface/World/IPcgRegionDocGrain.cs` | 区域文档 Grain / 世界清单 Grain / DTO / 选项 |
| `Horizon.Orleans.Grains/World/PcgRegionDocGrain.cs` | 修订、BaseHash 链、内容哈希、校验、签名、租约、审计、清单更新 |
| `Horizon.Game.Core/Handlers/PcgRegionSubscriptions.cs` | 连接级区域订阅登记 |
| `Horizon.Game.Core/Handlers/WorldScriptCommandHandler.cs` | edit/commit/cancel/manifest/sync/subscribe 六个分支；按区过滤下发 |
| `Horizon.Game.Gateway/Services/PcgSceneFanoutService.cs` | 扇出时按区域订阅过滤；消息带 RegionId/BaseHash |
| `Horizon.Game.Gateway/Program.cs` | 注册订阅登记 |
| `Horizon.Orleans.Silo/Program.cs` | 注册 `PcgRegion:AllowedGraphs` 白名单 |

### 2.3 客户端

| 文件 | 内容 |
|---|---|
| `Source/Game/PCG/RegionContentRuntime.cs` | 收包 → 验签 → 校验 → 版本链 → 换覆盖层 → 重建脏 patch；区域文档缓存与 `Saved/PCG/Regions/*.pcgregion` |
| `Source/Game/Planet/PlanetNearFieldDriver.cs` | 建覆盖层并接入高度场；`Overlay/CurrentFrame/EngineTerrain`；`RegeneratePatchesInRect/RegenerateAllPatches`；换区换覆盖层并通知区域运行时 |
| `Source/Game/Network/MessageHandlers/PcgSceneMessageHandler.cs` | 按 `RegionId` 分流：区域 → 区域运行时，整场景 → 旧桥 |
| `Source/Game/Social/WorldScriptClient.cs` | `/pcg edit|pull|commit|manifest|sub`；换区静默订阅 + 补发 |

---

## 3. 协议与语义（本轮定稿）

| 项 | 口径 |
|---|---|
| 区域键 | `RegionKey.ToId()`（level 13/14），Grain Key |
| 修订 | 每区独立、单调；提交必须 `BaseRevision == 当前` 且文档 `Revision == 当前 + 1` |
| 链 | 文档 `BaseHash` 必须等于上一版 `ContentHash`（防旧文档配新修订重放） |
| 内容哈希 | 只覆盖内容（Format/RegionId/地形/群落/城市/图层/POI），不含作者/时间/备注 |
| 签名 | `PcgRegionSignature`：`region:` + ContentHash 作为 checksum，覆盖 revision + checksum + 文档 |
| 体积 | 单区文档 ≤ 64 KB；算子 ≤ 512；半径 ≤ 2 km；位移 ≤ ±300 m |
| 图 | 不进文档，只带 `graphId@version`；服务端可配 `PcgRegion:AllowedGraphs` 白名单 |
| 租约 | 10 分钟，内存态；提交成功即释放；第二人拿到持有者与剩余秒数 |
| 分发 | 客户端换区上报关注区域；网关只写订阅了该区的连接；无人登记时退回全服（客户端忽略非本区） |

---

## 4. 验证证据

| 门 | 命令 | 结果 |
|---|---|---|
| Planet 全量 | `dotnet test Horizon.Planet.Tests -c Debug` | **547 通过 / 0 失败**（原 532 + 新增 15） |
| 新增区域内容测试 | `--filter RegionContentTests` | 15 通过：哈希忽略元数据/篡改检测、JSON 往返逐字相同、算子边界与羽化、索引与暴力求值逐点一致、强制群系、排除区只删区内且区外逐点不变 |
| 服务端规则 | `--filter PcgRegionDocGrainTests` | 10 通过：首次受理/签名可验、BaseHash 链、内容哈希篡改、区域外算子、旧修订、租约互斥与释放、空基线、图白名单、权限位 |
| 既有 PCG/脚本通道 | `--filter PcgScene|WorldScript` | 59 通过（协议新增字段未破坏旧通道） |
| Grain 编译 | `dotnet build Horizon.Orleans.Grains` | 0 错误 |
| 网关/DS 编译 | `dotnet build ... -p:DebugType=None` | 0 错误（VS 锁 PDB 时用这条） |
| 客户端 C# | `dotnet build HundunWorld/Source/Game.csproj -c Editor.Windows.Development -p:Platform=x64` | **0 个 CS 错误**；`Game.CSharp.dll` 23:49 更新，含 `RegionContentRuntime`/`TryBuildCommit`。收尾 `MSB3073` 是 Flax 编辑器占用打包产物，属预期 |
| 服务链 | `scripts/rebuild-restart-chain.ps1 -NoBuild` | Silo 23220 / Gateway 19496 / DsHost 9200 全部就绪 |

> 环境备注：本机 PowerShell 的 `HTTPS_PROXY`/`https_proxy` 同时存在会让 `Start-Process` 抛
> "字典中的关键字重复"。启动脚本前先清一遍进程级代理变量即可（本轮已用这条办法重启）。

---

## 5. 本轮明确没做的（下一轮）

| # | 缺口 | 为什么先留 |
|---|---|---|
| 1 | **游戏内 GM 面板**（决策 A） | 当前入口是 `/pcg edit|pull|commit` + `Saved/PCG/Regions/*.pcgregion`（决策 B 已可用）；面板要接 Ink 布局/路由，单独一轮做才不把协议改动和 UI 搅在一起 |
| 2 | **城市几何 / PCG 图层落地** | 区域文档已带 `Cities[]`/`Layers[]`，但 `PCGSceneDirector` 目前只支持整文档 reconcile；需要先加 `ApplyRegion`（按 `r{regionId}_` 前缀局部重建），否则一个区的提交会删掉别的区的体积 |
| 3 | **生物群落的视觉消费** | `PlanetScatter` 有算法、有规则入口，但客户端没有散布渲染器（物种→模型目录也还没有）。当前群落规则已能到达服务端（生态栅格的前置），视觉要等散布渲染器 |
| 4 | **服务端玩法挂钩** | 生态栅格 → `SpawnDirectorCore`、POI → NPC/传送锚点，排在 M4 |
| 5 | **SQL 历史与回滚** | 当前权威在 Grain（Redis 单版）；任意版回滚排在 M5 |
| 6 | **M0 打包环境实测** | 近景 patch 重建在打包构建里的耗时/碰撞预算还没量；开发环境已能跑通 |

---

## 6. 下一轮建议顺序

1. `PCGSceneDirector.ApplyRegion(regionId, doc)` + 客户端把 `Layers[]` 适配成 `PCGSceneArea`（城市/建筑先可见）。
2. `PcgEditorPage`（Ink）：区域信息、以玩家为中心的抬升/压低/压平、群落密度、撤销、提交、租约冲突提示。
3. `PlanetScatterRenderer`：物种模型目录 + Foliage 实例，群落规则才有画面。
4. M4：生态栅格进 `SpawnDirectorCore`。
5. M5：`pcg_region_revision` SQL 历史 + 回滚 + 配额。

---

## 7. 追加：图层可见 + GM 面板（同日第二轮）

### 7.1 图层可见

| 文件 | 内容 |
|---|---|
| `Plugins/PCG/Source/PCG/Runtime/PCGSceneDirector.cs` | 新增 `ApplyRegionDocument(json, regionId, ...)`：只比较 `r{regionId}_` 前缀的区域子集，前缀外原样保留；提交后合并回整份 `Current`。`AreaPrefix/FilterAreas` 收口前缀规则 |
| `Source/Game/PCG/RegionLayerAdapter.cs` | `ContentLayer[]` → `PCGSceneArea[]`（米→厘米、id 补前缀、参数转换、`Mode=Runtime`），空文档用于清区 |
| `Source/Game/PCG/RegionContentRuntime.cs` | 地形落地后调 `ApplyLayers`；换区先 `ClearLayers(旧区)`；场景里没有导演时自动 `new PCGSceneDirector` 并挂 `PCGSceneDirectorDriver`（否则排队到第 3 个图层就停） |

为什么必须做"局部 reconcile"：导演原本按整份文档 diff，区域文档里没有的体积会被判成 Remove。
一次区域提交就会把别的区的林子删掉——这不是理论风险，是整文档语义的直接后果。

### 7.2 游戏内 GM 面板

`Source/Game/UI/Ink/PcgGmPanel.cs`（挂在 `MainUIManager.InkUiRoot`，由 `HundunWorldGame` 每帧 Tick）：

- 打开：聊天框 `/pcg panel`（也可由后续快捷键接）。
- 信息：当前区域、已落地版本/算子/图层/城市数、会话基线。
- 操作：开始编辑（取租约）、抬升 +20 m、压低 -20 m、挖河 -12 m、山脊 +15 m、撤销、重放预览。
- 群落：森林/草地密度 ±0.5（进 `BiomeRules.DensityScale`，随提交下发）。
- 提交/放弃：提交走 `WorldPcgCommit`；放弃把本地预览撤回到服务器当前版。
- 算子固定以玩家脚下为中心（`PlanetNearFieldDriver.LocalXCm/LocalZCm`）、半径 80 m；先做"能改对"，笔刷 gizmo 另起一轮。

配套：`RegionContentRuntime` 增加会话 API（`StartEdit/EndEdit/AddOp/UndoOp/SetDensity/Preview/Commit`），
`WorldScriptClient` 增加 `RequestPcgRegionEdit/CommitPcgRegion`，`UIMouseCapture` 在面板打开时不吃世界点击。

### 7.3 追加验证

| 门 | 结果 |
|---|---|
| PCG 插件编译 | 0 错误 |
| `PCGGoldenRunner` | **2370 passed / 0 failed**（导演新增方法未改变既有语义） |
| 客户端 C# | **0 CS 错误**；`Game.CSharp.dll` 00:26 更新，含 `PcgGmPanel`、`ApplyRegionDocument` |

### 7.4 还需要在编辑器里看的

1. World 场景进 PIE → `/pcg panel` → 开始编辑 → 抬升：脚下地形应在 1–2 秒内抬起（patch 重建受 `LoadsPerFrame` 限制）。
2. 第二个客户端同区：提交后应看到同一处地形；区域外客户端不收包。
3. 放一个 `Layers[]` 区域文档（graphId 指向 `Content/PCG/Graphs` 里已有的图）→ 提交 → 体积与生成物出现；清空图层 → 体积消失。
4. 群落密度目前只进文档与服务端规则，客户端还没有散布渲染器，画面上不会有树的变化（见 §5 第 3 条）。

---

## 8. 追加：群落可见（散布渲染器）

### 8.1 做了什么

| 文件 | 内容 |
|---|---|
| `Source/Game/Planet/PlanetScatterCatalog.cs` | 物种目录：树(Cone)/灌木(Sphere)/岩石(Cube)/草簇(Capsule)，含间距、缩放、各群系密度、坡度/高程约束、单块上限 |
| `Source/Game/Planet/PlanetScatterRenderer.cs` | 把 `PlanetScatter` 的结论摆成 Flax Foliage 实例；一块 patch 一个 Foliage Actor |
| `Source/Game/Planet/PlanetNearFieldDriver.cs` | 暴露 `DesiredPatches/IsPatchReady/EngineTerrain`；上传成功时保留一份高度图（`TryGetUploadedHeights`），卸载/换区清理；世界形态自动挂渲染器 |
| `Source/Game/PCG/RegionContentRuntime.cs` | `ActiveBiomeRules`（编辑草稿优先）；提交/预览/撤回/群系密度变化都 `RequestRebuild`；首次进世界的订阅+补发改为每帧重试到成功一次 |

### 8.2 三条设计取舍（都是被性能/一致性逼出来的）

1. **一块 patch 一个 Foliage Actor，而不是一个全局 Foliage。**
   Foliage 的实例是扁平数组，删中间一个要整体搬移；玩家每走一格卸 5 块，逐条 `RemoveInstance` 会退化成 O(n²)。
   整块 Actor 销毁是 O(1)，重建一块最多几千实例，成本可控。
2. **散布高度用"已经上传到引擎的那份"，不在主线程重采样。**
   一块 509² patch 采样接近 180 ms（§4.3 实测量级），放在帧里必然卡顿。
   `TerrainUploadTarget.Upload` 成功后复制一份高度（上传缓冲池会复用），渲染器按帧取用；
   没有就下一帧再来——`IsPatchReady` + 高度存在是硬门槛。
3. **规则读区域文档，且编辑草稿优先。**
   `ActiveBiomeRules = EditDoc?.Biome ?? CurrentDoc?.Biome`：GM 调密度立刻能看到，
   提交后切到权威版；排除区（城市/广场/路面）与强制群系也随之生效。

### 8.3 性能参数

- 窗口 5×5 patch（2.5 km），`PatchesPerFrame = 2`：整窗重摆约 13 帧，不会卡住一帧。
- 每个物种单块上限：树 900 / 灌木 700 / 岩石 400 / 草 1200。
- 模型先解析一次（`PCGAssetLoading`），失败只跳过该物种并告警，不会让整块 patch 失败。

### 8.4 已知边界

- **模型是引擎内建图元**（Cone/Sphere/Cube/Capsule），不是美术资产：这一轮验证的是"密度/群系/排除区
  改完画面上读得出来"，不是最终观感。换真模型只改 `PlanetScatterCatalog` 的模型名表。
- 内建图元来自引擎 `Content/Editor/Primitives`；打包构建若不包含编辑器内容，需要把模型复制进工程
  `Content`（这是发布前必须验的一项）。
- 目前没有对 Foliage 做额外的 LOD/视距策略，用的是引擎默认 culling。

### 8.5 验证

| 门 | 结果 |
|---|---|
| 客户端 C# | **0 CS 错误**；`Game.CSharp.dll` 07:58 更新，含 `PlanetScatterRenderer` |
| `Horizon.Planet.Tests` | **547 通过 / 0 失败** |
| PIE 观感 | **未跑**（需要编辑器会话；下面是对着代码可验的预期） |

进 PIE 的验法：
1. 进 World，等近景窗口铺满（`/pcg status` 里应出现 `N 块 patch / M 个实例`）。
2. 平地应看到草簇/灌木，林区（Forest 群系）树明显变密，岩区/山顶出现石头。
3. `/pcg panel` → 开始编辑 → 森林 -/森林 +：树密度应随按钮变化（本地预览）。
4. 提交后第二个客户端同区应看到同一密度；区域外客户端不变。
