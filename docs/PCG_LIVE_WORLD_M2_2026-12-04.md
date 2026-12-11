# PCG 实时世界 M2 实施记录：城市、群落、远景与回滚

> 日期：2026-12-04
> 对应方案：`docs/PCG_LIVE_WORLD_M2_PLAN_2026-12-04.md`（用户已确认：四步全做、城市图/代码双路、物种 8 种、本轮做历史回滚）
> 状态：**代码完成并通过编译/单测门禁**；PIE 观感与需要重启服务的门禁见 §6

---

## 1. 一句话

GM 现在可以在游戏里**对着鼠标画地形**、**放城市**、**调每个物种的权重**、**画强制群系/排除区多边形**；
提交后同区玩家看到同一份结果，**中远景也会跟着变**；改坏了可以用 `/pcg rollback <区> <版本>` 回滚。

---

## 2. 这一轮新增/修改

### 2.1 M2.1 编辑手感

| 文件 | 内容 |
|---|---|
| `HundunWorld/Plugins/PCG` 无改动 | — |
| `Source/Game/PCG/RegionBrush.cs`（新） | 鼠标射线落点（物理射线 → 地形基准平面回退）、`DebugDraw` 圆环+强度杆、滚轮改半径、Shift 反向、按 0.15 s 节流的连续涂抹 |
| `Source/Game/Planet/PlanetNearFieldDriver.cs` | `RegionOriginWorld`、`TryWorldToRegionM`（世界厘米 → 区域局部米，与 `FollowPlayer` 同一份口径） |
| `Source/Game/PCG/RegionContentRuntime.cs` | `AddOpAt(east,south,...)`、同笔合并（距离 < 半径 35% 不重复落点）、32 步快照撤销（算子+密度+城市）、`Preview(rebuildScatter)` |
| `Source/Game/UI/Ink/PcgGmPanel.cs` | 笔刷开关、六种笔刷、半径/强度增减、落点与撤销深度显示；按下鼠标时不再抢世界点击（面板区域除外） |

### 2.2 M2.2 城市

| 文件 | 内容 |
|---|---|
| `Source/Game/PCG/RegionCityAdapter.cs`（新） | `CityPlan → BlocksOf/RoadQuadsOf`（作者没写街区时按 70 m 网格切、8 m 退界）、城市块/路面派生为**排除区**、`Grammar` 非空时派生 `ContentLayer`、几何参数约定 `block0..N`/`road0..N` |
| `Source/Game/PCG/RegionCityRenderer.cs`（新） | 代码兜底：无 grammar 的城市用内建 Cube 摆体块，整城一个容器 Actor，改一次整体重建；地面高度取自 `PlanetTerrain.ElevationCm` |
| `Source/Game/PCG/RegionLayerAdapter.cs` | 新增 `TryBuild(regionId, layers, ...)`：派生图层与文档图层走同一条落地路径，且不回写文档 |
| `Source/Game/PCG/RegionContentRuntime.cs` | `AddCity/RemoveLastCity/ApplyCityVisuals`、`CityCount/PoiCount`、`ActiveBiomeRules` 改为经城市排除区派生 |
| `Horizon.Planet/Content/RegionDocValidator.cs` | 城市 `Grammar` 允许为空（空 = 代码兜底），只有非空时才要求 `GrammarVersion > 0` |
| `Source/Game/UI/Ink/PcgGmPanel.cs` | 城市区：放城 200 m（笔刷落点或玩家脚下）、删最后城、城市用图开关、建筑/POI 计数 |

### 2.3 M2.2b 几何参数通道

| 文件 | 内容 |
|---|---|
| `Horizon.Planet/Content/RegionContentTypes.cs` | `RegionParam.Text`；`Kind` 新增 `Text/Polygon/Spline` |
| `Horizon.Planet/Content/PcgRegionDoc.cs` | `MaxParamTextChars = 16 KB` |
| `Horizon.Planet/Content/PcgRegionDocJson.cs` | `Text` 读写；**仅在有内容时写出**，老文档的规范化字节与哈希保持逐字不变 |
| `Horizon.Planet/Content/RegionDocValidator.cs` | 文本长度上限 + 顶点串格式校验（Polygon ≥3 点、Spline ≥2 点） |
| `Plugins/PCG/Source/PCG/Runtime/PCGSceneDoc.cs` | `PCGSceneParam.Text`；`Kind` 支持 `Text/String/Polygon/Spline` → `FromString` |
| `Plugins/PCG/Source/PCG/Runtime/PCGScenePlan.cs` | 参数比较把 `Text` 计入（改街区会让图层重建） |
| `Plugins/PCG/Source/PCG/Nodes/PCGTextPointsNode.cs`（新，节点 62） | 读 `"x z; x z; …"` 写点；单位换算参数（默认 100 cm/米）；严格解析，坏文本整体失败并给出可读错误 |
| `Plugins/PCG/Source/PCG/Runtime/PCGNodeRegistration.cs` | 注册「文本点源」 |
| `Plugins/PCG/Source/PCGEditor/PCGParameterLabels.cs` | 新增两处中文标签（门禁要求） |

**图侧约定**：街区导出为 `block0..block7`（Polygon，米），道路导出为 `road0..road7`（Spline，米）。
图里把 `TextPoints.Text`（或 `PolygonFilter.Vertices`）标记为暴露参数并命名为 `block0`，即可吃到 GM 画的街区；
名字对不上时执行计划会输出一条"未匹配到暴露参数"的告警，而不是静默不生效。

### 2.4 M2.3 群落

| 文件 | 内容 |
|---|---|
| `Source/Game/Planet/PlanetScatterCatalog.cs` | 物种 4 → 8（针叶/阔叶/芦苇/碎石）+ 每物种视距 `CullDistanceOf` |
| `Source/Game/Planet/PlanetScatterRenderer.cs` | Foliage 类型按物种设 `CullDistance`（草 600 m、芦苇 800 m、树 3 km） |
| `Source/Game/PCG/RegionCityAdapter.cs` | `InvalidateBiomeCache()`：原地改密度/物种/多边形后必须显式失效 |
| `Source/Game/PCG/RegionContentRuntime.cs` | `SetSpeciesWeight/SpeciesWeight`、`AddBiomePolygon/RemoveLastBiomePolygon`、多边形计数 |
| `Source/Game/PCG/RegionPolygonTool.cs`（新） | 左键加点、右键闭合、Esc 取消；顶点按地面高程画线；语义由 `BiomeId` 正负决定（≥0 强制群系、<0 排除区） |
| `Source/Game/UI/Ink/PcgGmPanel.cs` | 物种循环选择 + 权重 ±0.5、多边形模式（排/林/雪/草）、闭合/取消/删除 |

### 2.5 M2.4 远景与回滚

| 文件 | 内容 |
|---|---|
| `Horizon.Planet/PlanetShellStreamer.cs` | `Invalidate(match)`：把匹配的块从"已建"账本摘掉并交给回收，下一次 `Step` 用**当前**高度源重建 |
| `Source/Game/Planet/PlanetShellDriver.cs` | `SetHeightOverlay(overlay)`（壳自己建了一份高度场，必须显式接覆盖层）、`InvalidateAround(east,south,radius)`（按各层级区域键 ±1 圈定 3×3） |
| `Source/Game/PCG/RegionContentRuntime.cs` | 应用权威版时接覆盖层并作废编辑范围内的壳块 |
| `Horizon.Orleans.Grains/World/PcgRegionHistoryStore.cs`（新） | SQL `pcg_region_revision`（同区同修订唯一）、自动建表、每区保留 50 版、读/列表；**所有失败只记日志** |
| `Horizon.Orleans.Interface/World/IPcgRegionDocGrain.cs` | `RollbackAsync`、`ListHistoryAsync` |
| `Horizon.Orleans.Grains/World/PcgRegionDocGrain.cs` | 受理后写历史；回滚 = 以旧内容生成**新**修订（版本号仍只增），复用 `CommitAsync` 的校验/签名/生态/审计 |
| `Horizon.Orleans.Silo/Program.cs` | 注册历史服务：`PcgRegion:HistoryConnectionString`，未配则回退主库 `DatabaseOptions:Game` |
| `Horizon.Game.Message/Network/WorldScriptMessages.cs` | `ScriptOp.WorldPcgRollback = 16`（追加，不动 10–15） |
| `Horizon.Game.Core/Handlers/WorldScriptCommandHandler.cs` | 抽出 `PublishRegionAsync`（提交/回滚共用下发口径）+ 回滚分支 |
| `Source/Game/Social/WorldScriptClient.cs` | `/pcg rollback <区域ID> <目标修订>` + `RollbackPcgRegion` |

---

## 3. 顺手修掉的一处编译断点

`Horizon.Game.Core/Handlers/QuestHandler.cs:485` 用了未限定的 `GrainKeyMapper`（同文件 703 行是限定写法），
在整链重编时会报 CS0103。已改为 `Horizon.Game.Core.Sim.Server.GrainKeyMapper.ToInventoryKey`。

---

## 4. 验证证据

| 门 | 命令 | 结果 |
|---|---|---|
| Planet 全量 | `dotnet test Horizon.Planet.Tests` | **554 通过 / 0 失败**（原 547；含参数文本与城市 Grammar 放宽相关用例） |
| PCG 黄金基线 | `dotnet run --project Tools/PCGGoldenRunner` | **2370 通过 / 0 失败**（新增节点后节点表断言 61 → 62、补两处中文标签） |
| PCG 插件编译 | `dotnet build HundunWorld/Plugins/PCG/Source/PCG.csproj` | 0 错误 |
| 客户端 C# | `dotnet build HundunWorld/Source/Game.csproj -c Editor.Windows.Development -p:Platform=x64` | **0 个 CS 错误**（收尾 `MSB3073` 是 Flax 原生步被编辑器占用，属预期） |
| 服务端 | `Horizon.Game.Core` / `Horizon.Orleans.Grains` / `Horizon.Orleans.Silo` | 编译 0 错误（Silo 最后是文件拷贝被运行中的 Silo/VS 锁定，非编译错误） |

---

## 5. 本轮明确没做的

| # | 缺口 | 原因 |
|---|---|---|
| 1 | `demo_city` 图内部改成消费 `block0..N` | 图是资产（JSON/Visject），要在图编辑器里给节点标记暴露参数；数据通道与命名约定已就绪，见 §2.3 |
| 2 | 城市道路画线工具 | 当前道路来自 `CityPlan.Roads`（作者/后续工具写入）；本轮先把"街区+排除区"跑通 |
| 3 | 群落多边形的洞（挖洞） | `BiomeRegion` 目前是单环；挖洞需要环列表，等实际需求 |
| 4 | 历史列表 UI | 只有 `/pcg rollback`，没有 `/pcg history` 面板；服务端 `ListHistoryAsync` 已备好 |

---

## 6. 需要人跑一遍的门禁（环境被占用）

1. **Horizon.Planet.dll 同步**：`HundunWorld/Binaries/GameEditorTarget/.../Development/Horizon.Planet.dll` 被运行中的编辑器锁定，
   需关闭编辑器后重新构建客户端（或手动把 `Horizon.Planet/bin/Debug/net10.0/Horizon.Planet.dll` 覆盖过去）。
2. **服务端测试**：`Horizon.Game.Gateway.Tests` 依赖 DsHost/Silo 产物，当前被运行中的服务锁定；停服务后跑
   `--filter "FullyQualifiedName~PcgRegion|FullyQualifiedName~WorldScript"`。
3. **PIE 观感**（对着代码可验的预期）：
   - `/pcg panel` → 开始编辑 → 笔刷：抬升/压低：鼠标指哪儿抬哪儿；拖动不掉帧；松手后植被重摆一次。
   - 放城：城里出现体块、城里不长草；把城删掉后体块消失。
   - 物种权重改 0：对应物种消失；画"林"多边形：区内变成森林密度。
   - 提交后：第二个客户端同区看到同一结果；退出 3 km 再回看，山形在近中远景一致。
   - `/pcg rollback <区> <上一版>`：两个客户端同时收敛到旧地形的新修订。

---

## 7. 追加：World 出生点「四季森林」Demo

### 7.1 是什么

在 World 场景的默认出生点（Flax 世界原点，新手村）挂一个 `SeasonForestDemo`：
运行时在原点周围 240 m × 240 m 的范围内用 PCG 生成一片林子，
按 F6 或 `/pcg season` 切季——**整片重掷**，同时换掉太阳颜色/亮度与雾色。

### 7.2 内容与代码

| 文件 | 内容 |
|---|---|
| `Content/Maps/World.scene` | 新增 `SeasonForestDemo`（EmptyActor + 脚本），位于 (0,0,0) |
| `Source/Game/PCG/SeasonForestDemo.cs` | 运行时建 `PCGVolume`（`Mode=Runtime`、不分区）、等近景地形就绪后 `Generate()`、切季换图重生成、按季改 `DirectionalLight` 与 `ExponentialHeightFog`；F6/聊天指令入口 |
| `Content/PCG/Specs/forest_{spring,summer,autumn,winter}.pcgspec` | 四季描述：树/灌木/地被/岩石的密度、坡度、缩放、输出形态（地被 `output instanced` 进 Foliage，其余逐点 Actor） |
| `Content/PCG/Graphs/forest_{spring,summer,autumn,winter}.json` | 由描述编译出的图（体积按名字读它） |
| `Tools/PCGGoldenRunner/Program.cs` | 新增 `--emit <描述> <图.json>`：不开编辑器把描述编译成图文件 |
| `Source/Game/Social/WorldScriptClient.cs` | `/pcg season spring|summer|autumn|winter|next`（也认 春/夏/秋/冬）；`/pcg status` 多一行 Demo 状态 |

### 7.3 四季的差别（都能在画面上读出来）

| 季 | 树 | 灌木 | 地被 | 岩石 | 光照/雾 |
|---|---|---|---|---|---|
| 春 | 0.18 块/千平，小 | 0.35，密 | 8.0，盛 | 24 点 | 暖白阳光、淡绿雾 |
| 夏 | 0.24，高（1.55×） | 0.30 | 12.0，最盛 | 16 点 | 最亮、淡蓝雾 |
| 秋 | 0.16，中 | 0.40，密 | 4.0，转稀 | 30 点 | 金色阳光、琥珀雾 |
| 冬 | 0.06，稀 | 0.05，几乎无 | 无 | 48 点，更大 | 冷白阳光、冷白浓雾 |

每条散布都写了 `except -800 -800 800 800`：出生点 ±8 m 不长树，角色不会出生在树干里。

### 7.4 怎么用

1. 进 World（PIE 或打包），脚本会先等近景地形铺出第一块 patch，再生成当季林子。
2. `F6` 切下一季；或聊天框 `/pcg season 秋`、`/pcg season next`。
3. `/pcg status` 会多一行：`四季森林：春，半径 120 m，Actor N，生成 成功`。

### 7.5 生成与验证

| 门 | 命令 | 结果 |
|---|---|---|
| 四张图编译 | `PCGGoldenRunner --emit ...` ×4 | 春/夏/秋 各 20 节点、冬 15 节点，全部 OK |
| 黄金基线 | `dotnet run --project Tools/PCGGoldenRunner` | **2370 通过 / 0 失败**（新增 `--emit` 未影响断言） |
| 客户端 C# | `dotnet build HundunWorld/Source/Game.csproj -c Editor.Windows.Development -p:Platform=x64` | **0 个 CS 错误**，`Game.CSharp.dll` 已更新 |
| 场景 JSON | `ConvertFrom-Json` | 61 个对象，`SeasonForestDemo` 与脚本组件都在 |

### 7.6 已知边界

- 模型仍是引擎内建图元（Cone/Sphere/Capsule/Cube）：这一版验证的是"季节切换 → 密度/构成/光照实时变化"，不是最终植被观感；换真模型只改 spec 里的 `model "..."`。
- 季节差异主要靠构成与光照/雾；没有做逐实例换色（FoliageType 没有材质入口，逐 Actor 换材质需要美术材质资产）。
- 首次生成依赖近景地形先就绪；如果 PIE 里一开始什么都没有，等 1–2 秒或按一次 F6。

---

## 8. 追加：「无法开始编辑」的诊断与修复

### 8.1 根因（日志证据）

网关日志同时出现两条：

- `[ScriptedSpawn] Enabled=False … 功能处于关闭态：全部指令会被 Grain 以『脚本化生成功能未开启』拒绝`
- `脚本指令被拒：无法从 AuthToken 解析操作者身份` / 区域编辑回执为“没有任何脚本授权记录”

即：**服务端以脚本化世界关闭的状态启动，且该角色没有 WorldPcg 授权**。
租约请求被 Grain 拒绝，而面板只写了“已请求…”，不显示服务端回执，于是看起来像卡死。

### 8.2 代码修复

| 文件 | 改动 |
|---|---|
| `PcgGmPanel.cs` | 会话行显示三种状态：等待回执（>5 秒提示“服务端可能未启用 ScriptedSpawn/无 WorldPcg”）、被拒原因、未开始；回执到达后提示“会话已就绪” |
| `RegionContentRuntime.cs` | 新增 `LastEditError` / `EditPending` / `EditPendingSeconds` 与 `OnEditRejected`：拒绝时结束半开会话并把原因留给面板 |
| `WorldScriptClient.cs` | `/pcg edit` 回执失败时调用 `OnEditRejected`（不再只写聊天日志） |
| `PcgRegionDocGrain.cs` | 拒绝文案改成可操作提示（`/grant <ID> 28671`）；租约占用、缺 WorldPcg、无授权记录都落日志 |
| `scripts/rebuild-restart-chain.ps1` | 新增 `-EnableScriptedSpawn -BootstrapAdminIds <ID>`：本地链以“可编辑世界”状态启动，脚本化密钥自动生成到 `%USERPROFILE%\.hundun\scripted-spawn.key`（不进仓库） |

### 8.3 启用步骤（本地开发）

```powershell
# 1) 重建并重启整条链（会停掉本仓库路径下的 Silo/Gateway/DsHost）
powershell -ExecutionPolicy Bypass -File scripts\rebuild-restart-chain.ps1 `
    -EnableScriptedSpawn -BootstrapAdminIds 78

# 2) 进游戏后在聊天框授权（28671 = GameMaster，含 WorldPcg=8192）
/grant 78 28671 0

# 3) 打开编辑面板
/pcg panel   →   “开始编辑”
```

角色 ID 换成自己的；`0` 表示不过期。重启后仍失败时，面板第一行会直接写服务端的拒绝原因。
