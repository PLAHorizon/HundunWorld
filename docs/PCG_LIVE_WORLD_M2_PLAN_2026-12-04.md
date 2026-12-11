# PCG 实时世界（第二轮方案）：城市、群落与编辑手感

> 日期：2026-12-04
> 状态：**已确认并实施**（记录见 `docs/PCG_LIVE_WORLD_M2_2026-12-04.md`）
> 前置：`docs/PCG_LIVE_WORLD_PLAN_2026-12-03.md`（架构与取舍）、`docs/PCG_LIVE_WORLD_M1_2026-12-03.md`（已落地与验证）
> 参考视频：
> - A：`BV1sCARzpEht`《UE5 程序化多层次植被分布蓝图工具 PCG向》
> - B：`BV1Xmui6EERj`《PCG 核心基础知识全集 01-16》

---

## 0. 一句话结论

地形这条链已经通了（算子覆盖层 → 脏 patch 重建 → 区域签名下发 → 晚进区补发）。
现在挡在"完整需求"前面的不是通道，而是**三块内容里有两块没有出口**：

- **城市**：文档里有 `Cities[]`，客户端没有任何消费者；街区/道路也没有进入 PCG 图的通道。
- **群落**：数据模型（物种覆盖、强制群系、排除区）齐了，但面板只有"森林 ±0.5 / 草地 ±0.5"四个按钮。
- **远景**：中远景 mesh 只在相机移动时重建，编辑后"近处变了、远处没变"，走近才突然长出来。

再加上两件运营必需的事没做：**改坏了不能回滚**、**提交前不知道影响多大**。

---

## 1. 两个视频拆解（只取与本需求相关的）

### 1.1 视频 A：多层次植被分布工具

它的核心不是"又一套植被节点"，而是**把工具做成可拖入场景、只带参数的东西**：

| 视频里的做法 | 我们的对应 | 结论 |
|---|---|---|
| 一个蓝图工具实例，暴露密度/层高/坡度/物种集/种子 | `ContentLayer` = graphId@version + Params + Bounds | ✅ 形态已对上 |
| 乔木 / 灌木 / 草本 / 地被 分层，各层独立间距与缩放 | `SpeciesRule`（Weight/Slope/Elevation/Scale）+ `PlanetScatterCatalog` | ⚠️ 字段齐，**没有编辑器入口**；物种表写死在代码里 |
| 遮罩：地形层、坡度、高度、噪声、样条 | 坡度/高程/湿度/排除区已有；**地形层与样条遮罩没有** | ⚠️ 差两类遮罩 |
| 同种子同结果、可局部重生成 | 随机序列只由 `(seed, species, patch, cell, stream)` 决定，文档不参与 | ✅ 已满足（有测试） |

**要照搬的**：工具的"参数面"必须覆盖到物种层，而不是只到群系层。
**不照搬的**：GPU 与蓝图驱动（我们要双端逐位一致）。

### 1.2 视频 B：16 集核心基础 → 逐集对照

| 集 | 主题 | 我们的现状 | 缺口 |
|---|---|---|---|
| 01 | Datasets/Points/Bounds/Inspect | `PCGData`/`PCGPoint`/`PCGNodeInspection` | ✅ |
| 02 | 建点-过滤-生成的流程 | 节点库 59+ | ✅ |
| 03 | Create Points | `PCGPointListNode`/`PCGVolumeSamplerNode` | ✅ |
| 04 | Surface/Spline/Texture/Volume 采样 | 四类采样节点都在 | ✅ |
| 05 | Filter Points | 属性/坡度/高度/距离/密度/自剪枝 | ✅ |
| 06 | Attributes 控制一切 | `PCGAttributeSet` + 数学/重映射节点 | ✅ |
| 07 | 参数化、别硬连线（Actor Data） | `PCGSceneParam` + `ContentLayer.Params` | ⚠️ 只有 4 种标量/向量，**传不了几何** |
| 08 | 投影与射线命中 | `PCGWorldRayProjectNode`（图内）；**编辑笔刷没用射线** | ⚠️ 笔刷还锚在玩家脚下 |
| 09 | Spawn 的实用设置（cull/LOD/collision） | `PCGSpawnFoliageNode` 有 CullDistance；世界散布渲染器没有 | ⚠️ 散布层缺视距策略 |
| 10 | 性能与调试 | `PCGNodeTimingReport`、`PCGExecutionPlan` | ⚠️ 面板没有"这刀下去多重"的预估 |
| 11 | Level Instances | 不需要 | — |
| 12 | World Partition | 区域文档 + 按区分发 | ✅（我们自己的等价物） |
| 13 | Hi-Gen 大世界分区 | `PCGPartitionHierarchy`/`Runner` | ✅ |
| 14 | Grammar 结构化生成 | `PCGGrammarNode`/`PCGSplitGrammarNode`，且有 `demo_city` 图 | ⚠️ **区域文档喂不进街区/道路** |
| 15 | Geometry Script | `PCGGeometryNode`/`MeshBoolean`/`MeshCut` | ✅ |
| 16 | HLSL | 不做（确定性优先） | — |

**真正值得补的只有四件事**：笔刷射线（08）、生成设置（09）、影响面预估（10）、几何参数通道（07/14）。

---

## 2. 现状复核（有证据）

### 2.1 已经能用的

| 能力 | 证据 |
|---|---|
| 地形算子覆盖层 + 脏 patch 重建 | `Horizon.Planet/Content/HeightOverlay.cs`、`PlanetNearFieldDriver.RegeneratePatchesInRect` |
| 区域文档 / 修订 / 链式哈希 / 签名 / 租约 | `PcgRegionDocGrain`、`PcgRegionSignature` |
| 按区域订阅下发 + 晚进区补发 | `PcgSceneFanoutService`（按 `IsSubscribed(characterId, regionId)` 过滤）、`WorldScriptCommandHandler` 六个分支 |
| 群落规则驱动散布（密度/排除区/物种覆盖） | `PlanetScatter.BuildPatch(..., BiomeRules)`、`PlanetScatterRenderer` |
| 生态栅格 → DS 刷怪锚点 | `PcgRegionDocGrain.BuildEcology`、`PcgEcologyBackfillSource`、`SpawnDirectorCore` |
| 图层（体积）按区域局部重建 | `PCGSceneDirector.ApplyRegionDocument`、`RegionLayerAdapter` |
| GM 面板（最小版） | `Source/Game/UI/Ink/PcgGmPanel.cs` |

### 2.2 四个新断点

| # | 断点 | 证据 | 后果 |
|---|---|---|---|
| B4 | **城市是死数据** | `Cities` 在客户端只出现在 `RegionContentRuntime.StatusText()` 的计数里；`RegionParam.Kind` 只允许 `Float/Int/Bool/Vector`（`RegionContentTypes.cs:64`）；`PCGSceneParam` 同样只有 4 种（`PCGSceneDoc.cs:22`） | GM 放的城市既不出几何，也不出 NPC/传送点；`demo_city` 图只能当演示 |
| B5 | **群落编辑面过窄** | 面板只有森林/草地各两个按钮（`PcgGmPanel.cs:133-136`）；`SpeciesRule` 的 6 个字段没有任何写入方；`BiomeRegion` 多边形没有绘制工具；物种表写死在 `PlanetScatterCatalog.cs` | 需求里的"生物群落实时编辑"目前只能改两个群系的整体密度 |
| B6 | **远景不跟随** | `PlanetShellDriver` 只在初始/相机跟随/高度切换时 `RebuildPlan`（`PlanetShellDriver.cs:243/291/312/326`）；`RegionContentRuntime.ApplyToDriver` 只重建近景 patch | 山抬起来以后，中远景还是旧形状，玩家走近才"长出来" |
| B7 | **没有后悔药、没有影响面** | 无历史表/回滚（方案 §12 M5 未做）；提交对话框不存在；无 `RegionProof` 漂移比对 | 发布后改坏一片地只能靠"再抬回去"；也不知道这刀影响多少人、多少字节 |

---

## 3. 方案：M2 分四步

> 原则不变：**地形走采样覆盖层，城市走语义 + 图，群落走规则表，双端同一份实现**。
> 每一步都能独立验收，前一步不依赖后一步。

### M2.1 编辑手感（对标视频 B-08/09）

**做什么**

1. 笔刷落点从"玩家脚下"改成"鼠标射线命中地形"：
   `Physics.RayCast(Camera.Main.ViewportPointToRay(...))` 失败时回退到高度场采样点（保证空中也能画）。
2. `DebugDraw` 画落点圆环 + 强度箭头（`AOEIndicatorSystem` 已有现成画法）。
3. 半径 10–500 m（滚轮）、强度 1–100 m（Shift/Ctrl 微调）、`Shift` 反向（抬升↔压低）。
4. 连续涂抹：左键按住每 0.15 s 落一个算子，同一笔内相邻算子合并（距离 < 半径 0.35 倍时只加一次强度，避免一拖动就几百个算子撞 512 上限）。
5. 撤销栈从"删最后一个算子"升级为 32 步快照（算子数组 + 群落规则），撤销只重建脏 patch。
6. 提交前预览面板：受影响 patch 数、文档字节数、算子数/上限、本区在线人数（人数由服务端回执给）。

**改哪里**

| 文件 | 改动 |
|---|---|
| `Source/Game/PCG/RegionBrush.cs`（新） | 射线落点、圆环绘制、笔刷参数、涂抹节流与合并 |
| `Source/Game/PCG/RegionContentRuntime.cs` | 增加 `AddOpAt(x,z,...)`、`Preview(rect)`、快照式撤销 |
| `Source/Game/UI/Ink/PcgGmPanel.cs` | 工具条（抬升/压低/压平/挖河/山脊）、半径与强度滑杆、撤销 |
| `Source/Game/UI/UIMouseCapture.cs` | 面板打开时不吃世界点击（已有约定，核对一遍） |

**验收**：不用传送、对着山坡任何位置画，1–2 秒内该处起伏；按住拖动不会卡帧、不会产生 >32 个算子/笔。

### M2.2 城市（核心，对标视频 B-07/14）

分两小步，先让城市"能出现并有语义"，再让"作者画的街区真的生效"。

**M2.2a 城市落地（不新增参数种类）**

1. `CityPlan → ContentLayer`：`RegionCityAdapter` 生成一个 `Id=r{region}_{cityId}` 的图层，
   `GraphId = city.Grammar`、`BoundsMin/Max` 由 `Center`+`RadiusM` 推出、`Params` 透传。
2. `CityPlan.Blocks` → `BiomeRules.Polygons` 中的**排除区**（城区不长树、不撒草）。
3. `CityPlan.Pois` → 服务端：提交时写进 `PcgRegionDoc`，回执带 POI 列表；
   网关把 `teleport/npc/quest/shop` 类锚点按区域下发给对应 shard（复用生态锚点通道）。
4. GM 面板"城市"页：放点（射线落点）、半径、街区数/街宽/层高/风格（透传到 `Params`）、删城。

**M2.2b 几何参数通道（作者街区/道路进图）**

1. `RegionParam` 增加 `Kind = "Polygon" | "Spline"`，载荷是规范化文本 `x z; x z; …`（米）；
   `PCGSceneParam` 同步增加 `Text` 载荷。
2. 插件新增两个节点：
   - `PCGParameterPolygonNode`：从场景参数按名字取多边形，输出**点集 + 边界**；
   - `PCGParameterSplineNode`：从场景参数取折线，输出样条点。
   （复用 `PCGPolygon.TryParse` 与 `PCGSpline`，不改图执行器语义。）
3. `RegionCityAdapter` 把 `Blocks`/`Roads` 按参数名注入；`demo_city` 图改为从参数取边界，
   图内仍负责切分与摆件。
4. 校验：多边形顶点 ≤512、自交拒绝、必须落在区内（服务端与客户端同一份 `RegionDocValidator`）。

**验收**
- 面板放一座城，提交后同区第二个客户端 3 秒内看到同一座城（几何、朝向一致）。
- 城里没有植被（排除区生效），城外树点集逐点不变。
- 服务端回执里能查到该城 POI，DS 侧可读到锚点。
- 把城挪 200 m，NPC/传送锚点跟着走。

### M2.3 群落（对标视频 A）

**做什么**

1. 物种表从 4 种扩到 8 种（针叶/阔叶/灌木/草簇/芦苇/岩石/碎石/枯木），仍是**客户端白名单**；
   模型先继续用内建图元，真模型只改 `PlanetScatterCatalog` 的模型名表。
2. 面板"群落"页：
   - 9 个群系密度（-3..+3 步进，落到 `DensityScale`）；
   - 每个物种的权重/坡度窗口/高程窗口/缩放（落到 `SpeciesRule`，`null` 表示沿用默认）；
   - 排除区与强制群系多边形：左键加点、右键闭合、Esc 取消、选中可删；
   - 群落层开关：乔木/灌木/地被/岩石四层可见性（本地预览用，不提交）。
3. 生态联动：提交回执带 `EcologyAnchors` 数量与摘要，面板显示"本区刷怪点 N 个"，
   让 GM 看到"改群落 → 生物分布跟着变"。
4. 散布渲染器加视距：按 patch 距离设 `CullDistance`（对标 09），远景不摆草/灌木。

**改哪里**：`PlanetScatterCatalog.cs`、`PlanetScatterRenderer.cs`、`PcgGmPanel.cs`、
`RegionContentRuntime`（物种规则写入与草稿合并）、`RegionDocValidator`（新字段范围）。

**验收**：森林密度改 0 后树消失、岩石权重改 0 后石头消失；刷强制"雪原"多边形后区内树换成雪地物种；
城外/区外逐点不变；面板显示的锚点数量随群落变化。

### M2.4 远景跟随 + 运维

1. `PlanetShellDriver.Invalidate(minX,minZ,maxX,maxZ)`：把相交 tile 标脏，每帧重建 ≤4 块；
   `RegionContentRuntime` 在地形落地后调用。**这是"远处也变了"的唯一入口。**
2. `pcg_region_revision` 历史表（SQL，每区保留 50 版）+ `/pcg rollback <region> <rev>`：
   回滚 = 以历史内容生成新修订，审计写明回滚自哪版。
3. `RegionProof` 漂移证明：客户端在格点上采 64 点（高程+群系）随提交后回执上报；
   服务端用同一 `HeightSampler+BiomeRules` 重算比对，连续两次不一致则该区降级为只读。
4. 配额：每 GM 每日提交次数/字节上限（配置项，默认宽）。

**验收**：抬一座 200 m 的山，退出 3 km 再回看，山的轮廓在整个近中远景一致；
回滚到上一版后两个客户端同时收敛；构造一份被篡改的文档，服务端拒绝且客户端不进 `Drift`。

---

## 4. 明确不做的

| 不做 | 理由 |
|---|---|
| GPU / HLSL 生成 | 双端逐位一致优先，GPU 浮点归约顺序不保证 |
| 逐顶点高度图雕刻与下发 | 一次编辑几十字节 vs 1 MB 高度图；且服务端无法独立复算 |
| 客户端生成怪物 | 生物分布权威在 DS，客户端只显示"服务端会在这里刷" |
| 任意 `graphId` 上传 | 图随版本发布，服务端白名单；否则等于给客户端执行任意图 |
| 城市建筑美术资产替换 | 本轮只保证"语义→几何→同步"闭环，观感替换只改模型表 |

---

## 5. 风险

| # | 风险 | 处置 |
|---|---|---|
| R1 | 笔刷连续涂抹撞 512 算子上限 | 同笔合并 + 面板显示余量；接近上限时禁用画笔并提示 |
| R2 | 远景 tile 重建导致掉帧 | 每帧 ≤4 tile + 只在提交/预览时触发，涂抹过程只重建近景 |
| R3 | 城市 grammar 图版本漂移 | 沿用 `graphId@version` 白名单，版本不符拒绝并列缺失项 |
| R4 | 新参数字段破坏旧客户端 | `RegionParam.Kind` 新增值向后兼容（未知 Kind = 拒绝该字段而非整份拒绝），旧客户端只丢城市几何 |
| R5 | 历史表写放大 | 只存 `ContentHash` + 文档 JSON 压缩体，保留 50 版，超限按最旧淘汰 |

---

## 6. 需要拍板的四件事

1. **本轮范围**：A 全部按 M2.1→M2.4；B 先 M2.1+M2.2（手感+城市）；C 先 M2.1+M2.3（手感+群落）。
2. **城市几何**：A 复用 `demo_city` grammar 图 + 参数（最快）；B 代码内建街区切分（不依赖图资产）；C 两者都要（A 先行、B 作兜底）。
3. **物种表现**：A 继续内建图元但扩到 8 种；B 本轮就接真实模型资产（需要美术给路径/占位包）。
4. **历史与回滚**：A 本轮做（M2.4）；B 推迟到下一轮。

---

## 7. 建议顺序与验证门

1. M2.1（手感）→ 客户端 0 CS 错误，PIE 画山不卡。
2. M2.2a（城市落地）→ `Horizon.Planet.Tests` 全绿 + 两客户端同区一致。
3. M2.3（群落）→ `PCGGoldenRunner` 不回归（2370 项）+ 面板改密度即时可见。
4. M2.2b（几何参数）→ 新增节点单测 + `demo_city` 从参数出街区。
5. M2.4（远景/历史）→ 远景一致性目视 + 回滚两端收敛 + 篡改拒收。

> 每一门都要留证据（命令 + 结果），写法沿用 `docs/PCG_LIVE_WORLD_M1_2026-12-03.md` §4。
