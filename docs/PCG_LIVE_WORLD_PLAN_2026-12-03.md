# PCG 实时世界方案：发布后由 GM 编辑地形 / 城市 / 生物群落并同步到全服

> 日期：2026-12-03
> 范围：`HundunWorld/Plugins/PCG`、`Horizon.Planet`、`Horizon.Game.Message`、`Horizon.Orleans.*`、`Horizon.Game.Core`、客户端 `Source/Game`
> 状态：**待确认**（本文只出方案，未动产品代码）
> 前置阅读：`docs/PCG_DUAL_MODE_AUDIT_2026-12-02.md`（文档通道已落地）、`docs/PLANET_10X_TERRAIN_DESIGN.md`（世界地形底座）

---

## 0. 一句话结论

**"把一份文档发给全服"这件事已经做完了；"GM 改的东西就是玩家脚下那片世界"这件事还没开始。**

现有 `PcgSceneGrain → 网关扇出 → PcgSceneClientBridge → PCGSceneDirector` 是一条完整、带签名、带审计的分发链，
但它落地的对象是**场景里的 PCG 体积**。而真实 MMORPG 世界的地形来自 `Horizon.Planet` 的高度场，
`World.scene` 里既没有 `PCGSceneDirector`，也没有 `Terrain`，只有两个名为 `pcgtest`/`pcgtest2` 的空体积。
`PlanetBiome` / `PlanetScatter` 有算法、有测试，但**没有任何客户端消费者**。

所以本次不是"再加几个节点"，而是把 PCG 从"场景里的生成器"抬成"世界内容的编辑与分发层"，
并让它与星球地形、群系、散布共用同一条采样链——那条链已经是双端共享的 `Horizon.Planet`。

---

## 1. 视频与 UE 5.7 PCG 研究结论

### 1.1 视频是什么

B 站 `BV1MWdqBZEtQ` 是 **CG干货铺** 的《UE5.7-PCG 从入门到精通系列教程》第 01 集《基础介绍-什么是PCG》
（2026-04-20 发布，21 分 10 秒）。同系列共 11 集：

| 集 | 标题 | 对应能力 |
|---|---|---|
| 01 | 基础介绍-什么是PCG | 图 / 点 / 属性 / 执行模型 |
| 02 | 使用PCG制作草地系统 | 表面采样 + 密度 + 植被生成 |
| 03 | 使用地形遮罩控制草地生成位置 | **地形层遮罩采样** |
| 04 | 为地形添加多个细节网格 | **加权多网格生成** |
| 05 | PCG程序化生成森林 | 密度/坡度/重叠控制 |
| 06 | 为树木添加泥土和树根 | 贴花/贴地对齐 |
| 07 | 使用样条线作为边界 | 样条裁剪/多边形区域 |
| 08 | 沿一条样条线生成物体 | 样条采样 + 沿样条布件 |
| 09 | 高效放置岩石 | 变换/缩放/朝向 |
| 10 | 自动生成带苔藓的岩石 | 朝向/材质遮罩 |
| 11 | 过滤重叠对象 | 自剪枝/最小间距 |

这是一套**操作教学**，不含"发布后 GM 实时改世界"的任何方案。它的价值在于：它把 UE 侧
"从地形到植被"的每一条数据通路都走了一遍，正好可以逐条对照我们的节点库缺什么（见附录 A）。

### 1.2 UE 5.7 带来的、真正与本需求相关的三件事

来自 5.7 发布说明（PCG 转生产可用）：

1. **PCG Editor Mode**：把"画样条 / 刷点 / 建体积"做成工具库，每个工具绑定一张图，
   参数改动实时回viewport，且**可脱离编辑器模式独立执行图**。
   → 这正是"GM 在游戏里改世界"应有的形态；我们现在只有 `/pcg push <文件名>`。
2. **Polygon2D 数据类型 + 布尔/偏移/样条切割**：街区切分、道路裁剪、建筑退界有了标准算子。
   → 我们的 `PCGPolygon` 只有 `Contains/Bounds/Area`，没有布尔与偏移。
3. **GPU 计算与 GPU 参数覆盖**：生成速度约为 5.5 的两倍。
   → 我们不做 GPU。理由：客户端生成的产物必须**逐位可复现**（否则同一份文档在不同显卡上长出两片林子），
   GPU 浮点归约顺序不保证这一点。性能用"预算 + 分帧 + 脏区重建"解决，不用 GPU 换确定性。

### 1.3 不能照搬的两件事

- **不要把图塞进每次下发的文档**。现有 `PCGSceneDoc.Graphs[]` 让文档自足，但一张图动辄几十 KB，
  256 KB 上限就是这么被吃掉的。世界级编辑应当是"图随版本发布、文档只带 `graphId@version` + 参数"。
- **不要用"逐顶点雕刻高度图"做地形编辑**。Flax 托管侧地形只写不读、运行时 patch 必须预先存在，
  传一张 509² 的高度图既贵又不可审计。地形编辑应当落到**采样层的覆盖算子**上（见 §6）。

---

## 2. 现状审计（只写有证据的）

### 2.1 已经成立的

| 能力 | 证据 |
|---|---|
| PCG 图执行 / 59 个节点 / 分区 / 流式 / 层级 / 图层 | `Plugins/PCG/Source/PCG/{Execution,Nodes,Graph}` |
| 描述式建图（`.pcgspec`）与编辑器图工具 | `Graph/PCGSpecCompiler.cs`、`PCGEditor/PCGGraphEditorWindow.cs` |
| 场景文档 + 差量计划 + 审计 + 回滚 | `Runtime/PCGSceneDoc.cs`、`PCGScenePlan.cs`、`PCGSceneAudit.cs`、`PCGSceneDirector.cs` |
| 修订裁决 / 签名 / 跨网关扇出 / 晚加入补发 | `PcgSceneGrain`、`PcgSceneBroadcasterGrain`、`PcgSceneFanoutService`、`PcgSceneSignature` |
| GM 权限位与审计 | `ScriptPermissionFlags.WorldPcg = 1<<13`、`WorldScriptCommandHandler` |
| 双端共享的地形/群系/散布库 | `Horizon.Planet/{PlanetHeightField,HeightSampler,PlanetBiome,PlanetScatter}.cs` |
| 区域权威 / AOI / 换区 | `Horizon.Orleans.Interface/IPlanetRegionGrain.cs`、`Horizon.Planet/PlanetRegionAoi.cs` |

### 2.2 三个致命断点

| # | 断点 | 证据 | 后果 |
|---|---|---|---|
| B1 | **世界场景里没有 PCG 导演，也没有地形** | `World.scene` 中 `PCGVolume` 只有 `pcgtest`/`pcgtest2`（未配 GraphPath），`PCGSceneDirector` 数量为 0，`FlaxEngine.Terrain` 数量为 0 | 现在 `/pcg push` 落地后，玩家看不到任何变化；地形由 `PlanetNearFieldDriver` 运行时创建 |
| B2 | **地形不是 PCG 合成的 Flax Terrain** | `PCGTerrainWriter` 只认 `PCG_Terrain` 前缀或场景里那张 Terrain；真实世界走 `PlanetHeightField → PlanetPatchSampler.FillPatchHeights → PlanetTerrainUploader` | PCG 的 `TerrainRecipe` 改了不影响世界地形；"GM 改地形"没有着力点 |
| B3 | **生物群落有算法没消费者** | `PlanetBiome` / `PlanetScatter` 仅在 `Horizon.Planet.Tests` 出现；`PlanetNearFieldDriver` / `PlanetShellDriver` 无引用 | 群里说"改生物群落"时，改不到任何实际散布 |

### 2.3 通道层的四个"够用但不够好"

- 整份文档全量替换：`ApplyDocument` 只做区域级 diff，文档级任何字段变了都要全量重算指纹。
- 全服广播：`PushPcgAsync` 写"本网关全部在线角色"，与玩家在哪无关。
- 256 KB 上限：`PcgSceneLimits.MaxDocumentBytes`，一份"城市 + 群落"的世界文档远远超。
- 两个 GM 并发只在提交时才发现：修订闸是乐观并发，没有编辑租约。

---

## 3. 差距清单

| # | 差距 | 归属 |
|---|---|---|
| G1 | 世界场景未装配 PCG 导演/区域内容运行时 | 客户端 |
| G2 | 没有游戏内 GM 编辑工具（只有改文件 + /pcg push） | 客户端 |
| G3 | 没有区域级文档 / 清单 / 哈希；整份全量、全服广播 | 协议 + 服务端 |
| G4 | 地形不可编辑（没有采样覆盖层，PCG 写的是另一张 Terrain） | Horizon.Planet |
| G5 | 群系阈值是常量、物种表无区域覆盖、PCG 的 5 类地貌与世界 9 群系是两套 | Horizon.Planet + 插件 |
| G6 | 城市只有几何，没有服务端可消费的语义（POI/街区/道路锚点） | 数据模型 |
| G7 | 服务端不落库、无历史版本、无语义校验、无编辑租约、无漂移检测 | 服务端 |
| G8 | 插件节点缺口：地形层遮罩、加权多网格、Polygon2D 布尔/偏移、样条切割 | 插件 |
| G9 | 执行无硬预算（点数/节点/耗时），一份坏文档可让全服客户端卡死 | 插件 + 服务端 |

---

## 4. 目标架构

### 4.1 三层，各管一件事

```
┌──────────────────────────────────────────────────────────────────┐
│ L3 权威层（Orleans）                                              │
│  PcgWorldIndexGrain(0)      区域清单：revision / hash / 大小       │
│  PcgRegionDocGrain(region)  区域文档：当前版 / 租约 / 历史 / 签名   │
│  PcgRegionFanoutGrain       按区域订阅的网关扇出                    │
│  PlanetRegionGrain          玩家归属 / AOI（已有）                  │
└───────────────▲──────────────────────────────┬───────────────────┘
                │ 提交 / 取回                    │ 定向下发
┌───────────────┴──────────────────────────────▼───────────────────┐
│ L2 内容层（Horizon.Planet.Content，无引擎依赖，双端共享）          │
│  PcgRegionDoc { TerrainOverlay, BiomeRules, CityPlan[], Layers[] } │
│  HeightOverlay  ── 叠进 HeightSampler（地形/物理/刷怪同一口径）     │
│  BiomeRules     ── 叠进 PlanetBiome / PlanetScatter                │
│  RegionDocValidator ── 结构 + 语义 + 预算（服务端也跑）             │
└───────────────▲──────────────────────────────┬───────────────────┘
                │ 采样                            │ 采样
┌───────────────┴──────────────┐  ┌────────────▼───────────────────┐
│ L1a 客户端（Flax）            │  │ L1b 服务端（Horizon.DsHost）    │
│  PlanetNearFieldDriver        │  │  地面约束 / AOI / 刷怪点        │
│  PCGSceneDirector（按区域）    │  │  （同一 HeightSampler + 同一 doc）│
│  PCG 图：植被/建筑/岩石/道路   │  │  只算语义，不渲染                │
└───────────────────────────────┘  └────────────────────────────────┘
```

**关键取舍：地形与群系不走 PCG 图，走 `Horizon.Planet` 的采样链。**

理由有三条，且都能验证：

1. `PlanetPatchSampler.FillPatchHeights(frame, terrain, heights, sampler)` 已经用 `HeightSampler` 填近景高度图；
   把覆盖层做进 `HeightSampler`，**近景地形、中景 mesh、服务端地面约束自动同步**，不需要第二套地形通路。
2. 服务端（`Horizon.DsHost`，纯 C#、无 Flax）本来就引用 `Horizon.Planet`；同一份 doc + 同一个采样器，
   服务端能独立算出"GM 改完以后地面在哪"，不必信任客户端。
3. 高度图传输被彻底省掉：一次笔刷是几十字节的算子，不是 1 MB 的 509² float。

### 4.2 一次编辑的完整时序

```
GM 客户端                     网关                    Grain                  其他客户端
  │ /gm pcg edit R123          │                       │                        │
  ├───────────────────────────►│  BeginEdit(R123)      │                        │
  │                            ├──────────────────────►│ 租约 10min             │
  │◄──── lease + doc + rev ────┤◄──────────────────────┤                        │
  │ 本地编辑（只改本地采样器）   │                       │                        │
  │ 预览：脏 patch 重建，限帧    │                       │                        │
  │ /gm pcg commit <patch>     │                       │                        │
  ├───────────────────────────►│ Commit(baseRev, patch)│                        │
  │                            ├──────────────────────►│ 校验→签名→rev+1        │
  │                            │◄──── verdict ─────────┤                        │
  │                            ├──── 只发订阅 R123 的连接 ──────────────────────►│
  │                            │                       │   验签→应用→脏 patch 重建│
  │◄──── 受理回执（含影响人数）─┤                       │                        │
```

未订阅 R123 的玩家不收包；他进入 R123 时用清单里的 hash 比对，落后才拉全量。

---

## 5. 数据模型

### 5.1 为什么区域文档必须无引擎依赖

`PCGSceneDoc` 定义在插件里，用 `FlaxEngine.Vector3`，服务端引用不了；而"服务端要能独立校验与采样"
是这套方案成立的前提。所以新模型放 `Horizon.Planet/Content/`（`namespace Horizon.Planet.Content`）：

- 双端已在引用同一个 `Horizon.Planet` 程序集（`Horizon.Planet.csproj` 为 net10.0，无 Flax 依赖）；
- 文档与高度场/群系/散布放在一起，才不会出现"两份阈值口径"；
- 客户端插件把 `RegionDoc` **适配**成 `PCGSceneArea`，不改现有图执行器。

### 5.2 `PcgRegionDoc`

```csharp
public sealed class PcgRegionDoc
{
    public int    Format;              // 1
    public long   RegionId;            // RegionKey 的 level 13/14 编号
    public int    Revision;            // 单调递增，权威在 Grain
    public string BaseHash;            // 上一版内容哈希（链式签名）
    public long   IssuedAtUnixMs;
    public long   OperatorCharacterId;
    public string Note;

    public TerrainOverlay  Terrain;
    public BiomeRules      Biome;
    public CityPlan[]      Cities;
    public ContentLayer[]  Layers;     // 对应现有 PCG 体积（图层）
    public PoiAnchor[]     Pois;       // 服务端权威锚点

    public string ContentHash;         // 由 CanonicalBytes 计算
}
```

字段都是基元/数组，JSON 由显式写入器生成（字段顺序固定），哈希走无密钥 SHA-256。
**不复用 `PCGSceneDoc` 的 JSON**：那份文档允许图内嵌，这份不允许（见 5.3）。

### 5.3 图不进文档

```csharp
public sealed class ContentLayer
{
    public string Id;            // "r123_forest_a"（区域前缀 + 图层名，全局唯一）
    public string GraphId;       // "forest_mixed"
    public int    GraphVersion;  // 客户端内置的图版本号
    public Box3   Bounds;        // 区域局部切线坐标（米）
    public int    Seed;
    public Param[] Params;       // name + float/int/bool/vec3
}
```

- 图资产随客户端版本发布；服务端持一份 `graphId → 允许的 version` 白名单（`PcgGraphCatalog`）。
- GM 只能选白名单里的图、改参数；要加新图 = 发版本。这同时解决了 256 KB 与"文档注入未知图"两个问题。
- 兼容：`PCGSceneDoc.Graphs[]` 保留，作为"整场景导入/热修"的旁路，默认关闭。

### 5.4 随机序列必须与文档解耦

编辑一块城区不该让整片森林重新摇一遍。规则：

> **随机序列只由 `(RegionId, PatchKey, terrainVersion, scatterAlgorithmVersion)` 决定；
> 文档只参与"接受/拒绝"和"缩放"，不参与序列生成。**

所以 `PlanetScatter.BuildPatch` 增加的是 `ScatterRules`（过滤与缩放），而不是把 `RegionDoc.Revision` 拌进种子。
这条要写成测试：改城市多边形后，城区外 1 km 的树点集必须逐点不变。

---

## 6. 地形：覆盖算子，不是高度图

### 6.1 采样链只加一层

```
DemGrid + HybridHeightSource
        │
        ▼
   HeightSampler.SampleElevationCm(unitDir) ──► base
        │
        ├── HeightOverlay.DeltaCm(unitDir, base)  ← 新增（默认 null，零开销）
        ▼
   elevation = base + delta
```

`HeightSampler` 增加可选构造参数 `IHeightOverlay? overlay`；`SampleElevationCm` 末尾加一次 `delta`。
现有所有调用点（`PlanetHeightField`、`PlanetPatchSampler`、`PlanetScatter` 的高度入参）自动获得编辑后的地形。

### 6.2 算子形态

```csharp
public enum HeightOpKind : byte { Raise, Lower, Flatten, Ridge, Carve, Plateau }

public sealed class HeightOp
{
    public HeightOpKind Kind;
    public float X, Z;          // 区域局部切线坐标（米）
    public float Radius;        // ≤ 4000
    public float Falloff;       // 0..1，边缘羽化比例
    public float Strength;      // Raise/Lower/Carve 为米；Flatten/Plateau 为目标高程
    public int   Seed;          // Ridge 用
}
```

- 全 double 运算，`smoothstep` 羽化，结果与平台无关。
- **空间索引**：按 1 km 网格把算子分桶；一个 patch 只取相交的算子（通常 0–4 个）。
  不做索引的话 509² × 512 次距离判定会让一次重建卡到秒级。
- **边界规则**：算子必须完整落在区域内，靠近边界自动羽化到 0；跨区编辑请分别提交两个区。
  这样"两个区的接缝"永远等于基础地形，不会出现一条断崖。
- 上限：单区 ≤ 512 个算子、半径 ≤ 4 km、抬升/压低 ≤ ±300 m（配置项，默认值可调）。

### 6.3 近景地形怎么重建

不新开引擎写入通道：

1. 提交成功后，客户端算出受影响 patch 集合（算子包围盒 → `PatchKey`）；
2. `PlanetTerrainStreamer` 增加 `Invalidate(PatchKey)`：把该 patch 从 resident 摘掉、发回生成队列；
3. 重新生成时 `FillPatchHeights` 用的是带 overlay 的 sampler；
4. 上传仍走 `PlanetTerrainUploader`（容量 4、限帧），碰撞烹饪自然跟着 patch 走。

磁盘缓存仍只存基础高度，overlay 在采样时叠加——所以**改地形不产生新缓存目录，也不会写玩家的资产**。

**待验证（M0）**：打包环境里 `AddPatch` 的碰撞烹饪是同步的，一次重建 9 个 patch 会不会掉帧；
按现有 `PlanetTerrainUploader(capacity: 4)` 的节奏应可接受，但要实测。

---

## 7. 生物群落与城市

### 7.1 `BiomeRules`：把常量变成可编辑的口径

```csharp
public sealed class BiomeRules
{
    public float[] DensityScale;          // 9 个群系，0..4
    public SpeciesOverride[] Species;     // speciesId → 权重/坡度/高程/缩放
    public BiomePolygon[] Forced;         // 多边形内强制某群系（水面/雪线/沼泽）
    public float WaterLevelOffsetCm;      // 局部水位微调
}
```

- `PlanetBiome.Classify` 增加可选 `BiomeRules`：先按阈值判，再用 `Forced` 多边形覆盖；
- `PlanetScatter.BuildPatch` 增加 `ScatterRules`：按群系缩放密度、按 species 覆盖权重与坡度上限；
- 客户端与**服务端**都调同一函数，所以"哪里长什么"双端一致，服务端可以据此定刷怪表。

### 7.2 城市：语义作者写，几何 PCG 生成

```csharp
public sealed class CityPlan
{
    public string Id;
    public Vec2 Center;            // 区域局部（米）
    public float Radius;
    public Vec2[][] Blocks;        // 街区多边形（可含洞）
    public SplineDef[] Roads;      // 道路中心线
    public string Grammar;         // "city_default@v3"
    public Param[] Params;         // 街区尺寸/层高/密度/风格
    public PoiAnchor[] Pois;       // 城门/广场/传送点/任务点/商店
}
```

- **服务端只认 `Pois` 与 `Blocks`**（NPC/任务/传送/导航需要的是锚点与可达区域）；
- 建筑体块由 `PCGGrammarNode` / `SplitGrammar` 在客户端生成，服务端不参与；
- 这样"城市被 GM 挪了 200 米"时，服务端的 NPC 与传送点跟着 `Pois` 走，不会与视觉错位。

### 7.3 生态栅格（服务端消费的那一份）

提交时服务端用同一 `HeightSampler + BiomeRules` 在区域上打一张 64×64 的栅格：

```
EcologyTile { RegionId, Revision, CellSize, BiomeId[4096], Density[4096] }
```

- 只存内存（Grain）+ 随文档一起持久化；
- 刷怪点、NPC 分布、任务点校验都查它；
- 客户端不消费它（客户端自己算，视觉用），但它可以用于世界地图着色。

---

## 8. 协议与分发

### 8.1 消息

不新增 union tag（`MessageType.cs` 当前有并行会话的未提交改动，尾部区间不安全）。
沿用现有 `GmScriptCommandMessage` 与 `PcgSceneUpdateMessage`，用字段承载：

| 用途 | Op | 载荷 |
|---|---|---|
| 开始编辑 | `WorldPcgEdit = 10` | `RegionId`，返回租约 + 当前 doc + revision |
| 提交 | `WorldPcgCommit = 11` | `RegionId`、`BaseRevision`、`Patch`（JSON）、`Checksum` |
| 取消 | `WorldPcgCancel = 12` | `RegionId` |
| 取区域清单 | `WorldPcgManifest = 13` | 空，返回所有区域 revision/hash |
| 取区域文档 | `WorldPcgRegionSync = 14` | `RegionId`，只回本人 |
| 订阅 | `WorldPcgSubscribe = 15` | `RegionId[]`（换区时更新） |

下行仍用 `PcgSceneUpdateMessage`，新增两个字段（`MemoryPackOrder` 续 10/11）：
`RegionId`、`BaseHash`。整份 `PCGSceneDoc` 的旧路径（Op 8/9）保留不删。

> 若并行会话合并后 tag 区间空出来，再把这些升级为独立消息；字段承载只是为了让 M1 不被阻塞。

### 8.2 修订 / 哈希 / 签名

- 区域修订：`PcgRegionDocGrain` 按 `BaseRevision == 当前` 乐观并发；
- 内容哈希：`SHA-256(CanonicalBytes(doc) without ContentHash)`；
- 签名：复用 `PcgSceneSignature`，域分离串为
  `"PCG-REGION\0" + RegionId + Revision + BaseHash + ContentHash + Document`；
- 客户端验签在自己落地之前，失败即拒并留审计（沿用现有口径）；
- **链式**：`BaseHash` 必须等于上一版 `ContentHash`，否则拒绝——防止"拿旧文档配新修订"重放。

### 8.3 AOI 订阅与晚加入

- 客户端在换区/进世界时发 `WorldPcgSubscribe(regionIds)`（当前区 + 邻区，与 `PlanetRegionAoi` 同集合）；
- 网关按连接维护 `HashSet<long> regions`；
- `PcgRegionFanoutGrain` 只推给订阅了该区的连接（跨网关仍走 observer，模式复用 `PcgSceneBroadcasterGrain`）；
- 进区时先比对清单 hash：一致则不拉包，不一致才 `RegionSync`；
- 断线重连：订阅随连接重建，补发走 `RegionSync`，不依赖"广播那一刻在线"。

### 8.4 限额（服务端与客户端各一道）

| 项 | 上限 | 说明 |
|---|---|---|
| 单区文档 | 64 KB | 不含图；正常编辑 8–24 KB |
| 单次 patch | 16 KB | 一次笔刷/一个图层 |
| 地形算子 | 512 个/区 | 半径 ≤ 4 km，位移 ≤ ±300 m |
| 多边形顶点 | 512/个，8 个/区 | 街区、强制群系 |
| 图层 | 64/区 | 与现有 `MaxAreas` 对齐 |
| 图节点数 | 512/图 | 服务端按 `graphId@version` 白名单静态表校验 |
| 执行点数 | 200k/图层 | 客户端硬顶，超限中止该图层并审计 |

---

## 9. GM 编辑体验

### 9.1 工具集（对标 UE 5.7 PCG Editor Mode）

| 工具 | 做什么 | 落点 |
|---|---|---|
| 区域选择 | 框选 RegionKey / 子块，显示当前 revision 与订阅人数 | `PcgEditorPage` |
| 地形笔刷 | 抬升/压低/压平/山脊/挖河；滚轮调半径，Shift 反向 | `HeightOp` 预览 |
| 群落笔刷 | 刷"强制群系"多边形；调 9 群系密度与物种权重 | `BiomeRules` |
| 城市工具 | 放定居点锚点、画街区多边形、画道路样条、挂 POI | `CityPlan` |
| 图层工具 | 放/缩放 PCG 体积，选 `graphId@version`，改参数 | `ContentLayer` |
| 检查器 | 显示受影响 patch 数、预计下发字节、影响玩家数 | 提交对话框 |

UI 放 `HundunWorld/Source/Game/UI/Ink/Pages/Gm/PcgEditorPage.cs`，由 `/gm pcg edit` 打开；
笔刷预览用 `DebugDraw`（Flax 现成），不引入新渲染管线。

### 9.2 预览 / 提交 / 撤销

- 预览：只改本地 `HeightOverlay` + 触发脏 patch 重建，**不发包**；
- 提交：把"自上次提交以来的算子/字段"打包成 patch，先本地跑一遍 `RegionDocValidator`，再上行；
- 撤销：客户端 op 栈（保留 32 步），撤销即重新计算 overlay 并重建脏 patch；
- 服务端回滚：选历史 revision → 以"内容回滚"的方式生成新 revision，审计里写明回滚自哪一版。

### 9.3 编辑租约

- `BeginEdit` 发 10 分钟租约（可心跳续期），同一区域同时只允许一个编辑者；
- 第二个人拿到 `EditLocked` + 持有者名字 + 剩余时间，而不是提交时才发现冲突；
- 租约到期自动释放；Grain 失活即失效（`IGrainReminder` 不必要，按 `UpdatedAt` 判定即可）。

**已修复事故（2026-12-05）：租约请求"发出去没回执"。**
GM 面板点「开始编辑」后一直停在"未开始编辑"——请求包确实上行到网关、服务端也受理了，
但 `GmScriptResultMessage` 永远到不了客户端。根因不在租约/权限/令牌，而在**回包没发**：
`WorldScriptCommandHandler.HandleAsync` 重写了全部业务、绕开了基类
`MessageHandlerBase.HandleAsync`（那里才有 `PrepareResponsePacket → client.SendAsync`），
而网关分发层 `ClientPacketPipeline` 只把 response 交给响应拦截、不会替 handler 发包。
修法是让 `HandleAsync` 在 client 非空时走与 `QuestHandler`/`ChatHandler` 相同的发包口径，
业务下沉到 `HandleCoreAsync`；回归测试 `回执确实发回请求连接且保留请求关联` 锁住这帧。
**纪律：任何 handler 若 override `HandleAsync`，必须调用基类或自行 `SendAsync`，否则指令"静默无回执"。**

---

## 10. 一致性与安全

### 10.1 漂移证明

客户端应用完一版后，在固定格点上采样 64 个点（高程 + 群系），算 `RegionProof` 上报。
服务端用自己的 `HeightSampler + BiomeRules` 重算同一组点：

- 一致 → 记一条 `Verified`；
- 不一致 → 记 `Drift`，把该区域标成"待重同步"，并回一份全量文档；
- 连续两次不一致 → 该区域降级为"只读基础地形"，避免玩家站在两个世界里。

这条是"双端浮点/版本错位"的早期预警，不是合规审计。

### 10.2 预算硬顶（防一份坏文档卡死全服）

插件执行器增加 `PCGExecutionBudget`：节点数、点数、毫秒数三条硬顶，超限立刻中止当前图层、
保留已完成部分、写一条 `BudgetExceeded` 审计。服务端在提交时按静态表预判（节点数 × 单节点点数上限），
明显超限的直接拒，不进扇出。

### 10.3 服务端校验（不信任客户端）

`RegionDocValidator`（`Horizon.Planet.Content`，双端共用）：

1. 结构：字段范围、id 字符集、数组长度、NaN/Inf；
2. 语义：算子在区内、多边形自交、道路在区内、`GraphId@Version` 在白名单、POI 不重叠；
3. 采样：区域内 256 个点采样，高程有限、坡度不超过 80°、水位不高于最高峰；
4. 冲突：与保护区（出生点、主城、副本入口）相交时要求显式 `force` 标志。

服务端跑完整校验（不跑图），客户端跑同一份校验给即时反馈。

---

## 11. 插件增补清单（节点级）

按视频与 UE5.7 对照，需要的**新增节点**（现有 59 个不动）：

| 节点 | 对应 | 为什么必须有 |
|---|---|---|
| `TerrainLayerSampler` | 视频 03 | 现有 `TextureSampler` 采样的是图片，不是地形层权重；"草地只长在草地层"做不了 |
| `WeightedMeshSpawner` | 视频 04 | 现 `SpawnStaticModel` 只能一个模型；多细节网格要靠多份图硬拼 |
| `PolygonBoolean` | UE5.7 Polygon2D | 街区切分、道路裁剪、建筑退界；现 `PCGPolygon` 只有 `Contains` |
| `PolygonOffset` | UE5.7 Offset Polygon | 建筑退界/围墙内缩 |
| `SplineSplit` | UE5.7 Spline ops | 用道路样条把地块切成街区 |
| `BiomeRuleTable` | 本方案 §7.1 | 读 `BiomeRules`，把"9 群系 + 物种权重"变成图的输入 |
| `PointStamp` | 视频 02 / Editor Mode | GM 刷的点作为一等输入（带 authoring id，可撤销） |

另外两项非节点改造：

- `PCGSceneDirector` 增加 `ApplyRegion(RegionId, doc)`：按区域前缀 `r{regionId}_` 做局部 reconcile，
  不再"文档里没有就删"，避免一个区域的提交把别的区域的体积删掉；
- `PCGScenePlan` 增加"图层级 diff"：同一区域里只重建变了的图层（现在是整区作废）。

---

## 12. 里程碑与验收

### M0 可行性（不写产品代码）

- 打包环境里 `AddPatch` + `FillPatchHeights` + 碰撞的耗时实测（9 patch 一次）；
- `HeightSampler` 加 overlay 后，`Horizon.Planet.Tests` 全绿、黄金采样点逐位不变（overlay=null 时）；
- `World.scene` 手工挂一个 `PCGSceneDirector` + 一个图层，验证现有链路能在真实世界里出东西。

**出口**：一份数据（帧耗时、patch 重建预算、链路是否通）。

### M1 区域文档 + 地形/群落落地（无 UI）

- `Horizon.Planet/Content/*`：`PcgRegionDoc`、`HeightOp`、`HeightOverlay`、`BiomeRules`、`RegionDocValidator`、canonical JSON + hash；
- `HeightSampler` / `PlanetBiome` / `PlanetScatter` 接入覆盖层；
- `PlanetTerrainStreamer.Invalidate` + 脏 patch 重建；
- `PcgRegionDocGrain` / `PcgWorldIndexGrain` + 签名 + 修订；
- 客户端 `RegionContentRuntime`：收包 → 验签 → overlay → 脏区重建 → 审计；
- `/gm pcg edit|commit|sync` 命令（纯文本 patch，先用 JSON 手写验证）。

**验收**：两个客户端同时在线，GM 提交"抬升 50 m + 森林密度 ×2"；
3 秒内两边地形与树密度一致；第三个客户端后登录进同一区域，看到同一版；
修改城市多边形后，城外树点集逐点不变；非法文档（NaN、超半径、未发布图）被拒且客户端不卡。

### M2 GM 游戏内编辑器

- `PcgEditorPage` + 笔刷 + 城市工具 + 图层工具 + 提交对话框；
- 本地预览（DryRun）+ op 栈撤销 + 预算显示；
- 租约与冲突提示。

**验收**：不用改任何文件，GM 在游戏里刷一片山、改一条街、加一片林子，提交后另一个客户端可见；
两个 GM 同时编辑同一区，第二个人被明确拒绝并看到持有者。

### M3 AOI 定向分发 + 晚加入

- 订阅/清单/hash 比对；跨网关按区域扇出；
- 漂移证明与降级。

**验收**：区域外玩家不收包（抓包验证）；跨区飞行时按清单拉包；断线重连只补差异。

**已落地补记（2026-12-05）：跨网关扇出从"全网关"收紧成"按区域"。**
此前 `PcgSceneFanoutService` 已在本地按 `IPcgRegionSubscriptionStore` 过滤在线连接，
但 `PcgSceneBroadcasterGrain` 仍把每一版推给所有已订阅网关——多网关部署下相当于每台网关
都收到无关区域的文档，再在本地丢弃。现在补上两端：

| 位置 | 变化 |
|---|---|
| `Horizon.Game.Core/Handlers/PcgRegionSubscriptions.cs` | `GetSubscribedRegions()` 给出本网关所有在线连接的区域并集（含 OwnerRegion）；`Changed` 事件在换区/断开时触发 |
| `Horizon.Orleans.Interface/World/IPcgSceneGrain.cs` | `SubscribeAsync(gatewayId, observer, regionIds)` 携带区域集合；`/pcg sub` 换区后由网关立即重报 |
| `Horizon.Orleans.Grains/World/PcgSceneBroadcasterGrain.cs` | 区域更新只推给登记该区的网关；**一台都没登记时退回全部**（与本地"没有订阅就退回全服"同一口径，避免客户端尚未上报时静默丢版） |
| `Horizon.Game.Gateway/Services/PcgSceneFanoutService.cs` | 订阅循环带区域集合，30 秒幂等刷新；收到 `Changed` 立即打断等待重报；`StopAsync` 退订事件 |

网关侧仍保留原有的"没有订阅就全服兜底"：区域定向只减少无关流量，不改变"提交一定送达"的语义。

**顺带修掉的静默故障**：上线核对日志时发现 `PcgSceneFanoutService.SubscribeLoopAsync` 把
`_cluster.GetGrain<IPcgSceneBroadcasterGrain>(0L)` 放在 `try` 外。启动早期 ClusterManifest 尚未下发，
这一句会同步抛 `Could not find an implementation for interface…`，后台 Task 直接 fault，
之后再也不订阅，而且**一条日志都没有**。现在改为在循环内惰性取值并纳入重试；
运行日志能看到明确的 2 秒重试告警，清单就绪后自动收敛。排查同类"后台服务像没启动"的问题时，
先确认循环外的初始化调用是否也会抛。

### M4 玩法挂钩

- 生态栅格 → `SpawnDirectorCore` 刷怪点与刷怪表；
- `Pois` → NPC/传送/任务锚点；
- DS 与客户端同一 `HeightSampler`，地面约束一致。

**验收**：把某区域改成"雪原"，怪物刷新表随之变化；把城市挪 200 m，NPC 与传送点跟着走；
服务端采样与客户端 `RegionProof` 一致。

#### M4 落地补记（2026-12-05）

生态栅格→刷怪（kind=17）与 POI→NPC/传送（kind=18）两条链路均已端到端接通，形态同构：

- **生态**：`IPcgRegionDocGrain.GetEcologyAsync` → `DsEcologyPlanBuilder` → `IDsEcologyDispatcher` → DS `ReconcileEcologySpawnPoints`（ID 段 `-3_000_000`，按区域 256 子段）。
- **POI**：`IPcgRegionDocGrain.GetPoisAsync` → `DsPoiPlanBuilder` → `IDsPoiDispatcher` → DS `ReconcilePoiAnchors`（NPC ID 段 `-4_000_000`，与生态段隔离）。
  - Grain 从已验签文档的 `doc.Pois` + `CityPlan.Pois` 提取锚点：`teleport/gate` 只要坐标，`npc/quest/shop` 经 `PcgRegionOptions.PoiTemplates`（templateKey:templateId）解析模板。
  - **坐标口径**：POI 与生态共用 `EcologyMapEnabled/OriginX/OriginY` 映射——城市挪动时两类锚点落在同一个 DS 世界坐标系，不会出现"怪走这边、传送点走那边"。`Mapped=false` 一律不下发。
  - **权威传送**：DS 维护 `PoiTag → 权威坐标` 目录，`HandleFastTravelFromClient` 命中时用服务端验签后的坐标覆盖客户端自报值（客户端手里的 POI 位置是旧文档的），未命中时保持原行为（前向兼容）。
  - 两类提交/回滚/晚加入补发都复用同一条 DS 上行连接反向下发；下发失败不挡提交，只在回包里如实说明。
- **配置**：Silo `PcgRegion` 节增加 `PoiEnabled`（默认 true）与 `PoiTemplates`；未配坐标映射时 POI 与生态都不下发（既有部署现状，非代码缺陷）。
- **门禁**：`PcgRegionDocGrainTests` / `PcgRegionPoiDispatchTests` / `PcgRegionEcologyDispatchTests` / `PcgPoiAuthorityTests` / `WorldScriptCommandHandlerTests` 过滤跑 97 通过 0 失败；全链 0 编译错误。

### M5 运维与插件补全

- SQL 历史（`pcg_region_revision`，每区保留 50 版）+ 任意版回滚 + 审计查询；
- 配额（每 GM 每日提交次数/字节数）；
- §11 的节点补全与 `ApplyRegion` 局部 reconcile。

**验收**：回滚到 3 版前，全服一致；审计能回答"谁在什么时候改了哪片地、多大、影响了多少人"。

#### M5 落地补记（2026-12-05 夜）

**验收所需的服务端两件（回滚 + 审计）与防滥用一件（配额）已齐**：

| 项 | 位置 | 说明 |
|---|---|---|
| 每 GM 每日配额 | `IPcgCommitQuotaGrain` / `PcgCommitQuotaGrain`（主键 = 操作者角色 id） | 次数 + 字节双闸；跨北京时间自然日重置；`PcgRegion:DailyCommitLimit`（默认 200）、`DailyCommitBytes`（默认 64 MiB），0 = 不限 |
| 扣额时机 | `PcgRegionDocGrain.CommitAsync` | **全部校验通过之后、状态落库之前**；校验被拒的提交不消耗额度（否则手抖几次就废掉当天配额）。配额服务不可用时 **fail-open**（配额是防滥用，授权边界仍是 `WorldPcg` 位） |
| 拒绝语义 | `ScriptRejectReason.QuotaExhausted`（=10） | 复用既有配额码，不重排线上枚举 |
| 审计查询 | `IPcgRegionDocGrain.ListAuditAsync` → `PcgRegionHistoryStore.ListAuditAsync` | 只取摘要（修订/时间/操作者/字节数/哈希/备注），**不带文档正文**——50 版正文一次拖过线路既没用又慢 |
| 审计权限 | Grain 内 `CheckPermissionAsync` | 审计带别人的操作记录，需 `WorldPcg` 位；未配历史库回 `Disabled`，没权限回 `InsufficientPermission`（客户端文案不同） |
| 入口 | 脚本指令 `ScriptOp.WorldPcgAudit = 19`，客户端 `/pcg audit <区域> [条数]` | 回执走 `GmScriptResultMessage.RegionAudit`（新增 `[MemoryPackOrder(18)]`，不动既有字段号） |
| 存量库迁移 | `PcgRegionHistoryStore.EnsureSchemaAsync` | `COL_LENGTH` 检测后 `ALTER TABLE ... ADD DocumentBytes`，老行按 0 读，不阻塞历史功能 |

**`ApplyRegion` 局部 reconcile 已经先行落地**：`PCGSceneDirector.ApplyRegionDocument` 按 `r{regionId}_` 前缀
只比较本区子集，前缀外的图层直接拒——"一个区域的提交把别的区域的体积删掉"这条风险已关掉。

**仍未做：§11 的 7 个新节点**（`TerrainLayerSampler` / `WeightedMeshSpawner` / `PolygonBoolean` /
`PolygonOffset` / `SplineSplit` / `BiomeRuleTable` / `PointStamp`）。这批是视频对齐项，不是 M5 验收项；
现有 62 个节点已足够跑通"GM 实时改地形/城市/群落并全服同步"的主链路。

**门禁**：`PcgCommitQuotaGrainTests`（5）、`PcgRegionAuditCommandTests`（4）、`PcgRegionDocGrainTests`（含配额 4 条）
等 PCG 相关过滤跑 **113 通过 0 失败**；全链 0 编译错误。

---

## 13. 风险与待决

| # | 风险 | 处置 |
|---|---|---|
| R1 | 近景 patch 重建卡顿（碰撞同步烹饪） | M0 实测；必要时只重建高度图、碰撞延后一帧，或把笔刷限制在 4 patch 内 |
| R2 | 双端浮点差异导致地形不一致 | 全 double + 整数哈希；`RegionProof` 抽样告警；连续漂移降级 |
| R3 | 图版本与客户端不一致 | `graphId@version` 白名单；版本不匹配的图层拒绝并列出缺失项 |
| R4 | 消息 tag 被并行会话占用 | M1 用字段承载现有消息，不新增 tag |
| R5 | 现有 `PCGSceneDoc` 通道与新通道并存造成两套真相 | RegionDoc 为主；旧通道仅作"整场景导入"，文档里写明并在 UI 标注 |
| R6 | 服务端没有 DEM（部署环境） | 复用 `PlanetHeightField.TryCreateFromDirectory`；缺失时该区域拒绝提交而不是静默降级 |

**需要拍板的四件事**

1. **地形编辑落点**：A 只做采样覆盖层（推荐）/ B 覆盖层 + 近景 Terrain 重建（本方案）/ C 另做高度图雕刻（不推荐）。
2. **首版分发范围**：A 区域定向（M3，推荐）/ B 先全服广播跑通（M1 更快，但 64 KB × 全服仍是压力）。
3. **生物群落是否驱动服务端刷怪**：A 是（M4，MMO 必需）/ B 先只做视觉。
4. **编辑入口**：A 游戏内 GM 面板（推荐）/ B 外部编辑器 + 命令 / C 两者。

---

## 附录 A：视频集数 → 现有插件能力对照

| 集 | 能力 | 现状 | 结论 |
|---|---|---|---|
| 01 | 图/点/属性 | `PCGGraph`、`PCGPoint`、`PCGAttributeSet`、`PCGGraphExecutor` | ✅ 有 |
| 02 | 草地系统 | `PCGLandscapeSamplerNode` + `PCGSpawnFoliageNode` | ✅ 有（缺 GPU，不需要） |
| 03 | 地形遮罩 | 只有 `PCGTextureSamplerNode` | ❌ 缺 `TerrainLayerSampler` |
| 04 | 多细节网格 | `PCGSpawnStaticModelNode` 单模型 | ❌ 缺 `WeightedMeshSpawner` |
| 05 | 森林 | 密度/坡度/高度/自剪枝 | ✅ 有 |
| 06 | 泥土树根 | `PCGSpawnDecalNode` + 表面对齐 | ✅ 有 |
| 07 | 样条边界 | `PCGPolygonFilterNode`、`PCGSampleSplineNode` | ✅ 有 |
| 08 | 沿样条生成 | `PCGSplineSamplerNode` + `PCGSpawnSplineMeshNode` | ✅ 有 |
| 09 | 岩石 | 变换/缩放/旋转节点 | ✅ 有 |
| 10 | 苔藓岩石 | 朝向 → 材质/贴花 | ✅ 基本有（缺按朝向的遮罩，可用属性数学补） |
| 11 | 过滤重叠 | `PCGSelfPruningFilterNode` | ✅ 有（需核对半径语义与"点半径"是否一致） |
| — | Polygon2D 布尔/偏移/切割 | `PCGPolygon` 仅 Contains/Bounds/Area | ❌ 缺三个算子 |
