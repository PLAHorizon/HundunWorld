# 超大星球地形的大地图 / 小地图设计方案（以 NarrativePro 导航模块为改造对象）

**版本：** 0.1（研究稿 · 未动代码）
**日期：** 2026-12-01
**前置文档：**
- `docs/NARRATIVE_PRO_MAP_NAVIGATION_DESIGN.md`（插件导航侧 P1~P5 已落地，**全部建立在"平面方图"假设上**）
- `docs/PLANET_10X_TERRAIN_DESIGN.md`（R = 63,710 km、cube-sphere、level 14、GEBCO 15″ 基场）
**本文要回答：** 在一个半径 10 倍地球的球面上，"打开大地图 / 看小地图"这件事，NarrativePro 的哪些模块能留、哪些必须换掉、按什么顺序换。

---

## 1. 结论先行

| # | 判断 | 依据 |
|---|---|---|
| **J1** | **绘制层不用动，投影层必须重写。** NarrativePro 的瓦片只提供"贴图路径 + 世界位置"，从不自己画（`MapTile.MarkerOnPaint` 是空实现，`MapTileMarker.bWantsOnPaint = false`）。所以换成球面投影时，`MapTileMarker` / `MapTileSet` 的数据形状可以留，`NavigatorStatics` 的投影函数必须换。 | `Navigation/MapTile.cs:15,29-33,74-76` |
| **J2** | **第一性的障碍不是"怎么画球"，而是"两个点的坐标不可比"。** 插件里 `POIData.POILocation` 是 `Vector3`（自己那块区域的切平面厘米），不同区域的两个 POI 相减没有任何意义；而 `WorldMapPage` 现在拿的是归一化 `0~1`（`MapMarkerView.Normalized`）。**在任何投影之前，必须先把 (RegionId, local) 归一成 ECEF double。** | `MapTileBounds.cs:106`、`PluginNavigationBridge.cs:11-36`、`RegionFrame.cs:89` |
| **J3** | **大地图的正确形态是"球面 LOD 视图 + 区域平面视图"两级，不是一张全球方图。** 全球 1.6×10⁹ 个 level-14 区域（`PlanetConstants.DefaultRegionLevel = 14`）不可能用固定 `NumTiles²` 均匀格覆盖；而且 `MapTileBoundsActor.MaxTilesPerSide = 32` 就已经把上限钉死了。 | `PlanetConstants.cs:21`、`MapTileBounds.cs:170` |
| **J4** | **旧的瓦片烘焙路径（正交相机 + `Screenshot.Capture`）在球面上不成立**，必须改成"从高度函数直接采样栅格化"。正交相机拍不出 90°×90° 的 cube face 而不产生透视/尺度畸变，而我们要的正是 face 的 uv 网格。 | 旧文档 §4.1.5（P4 已落地）、`CubeSphere.cs:50` |
| **J5** | **引擎侧通路是通的，而且不需要新开 3D 场景。** `Render2D.DrawTexturedTriangles(GPUTexture, UInt16[], Float2[], Float2[], Color[])` + `GPUTexture.UploadData(TextureData, bool)` 已核验存在（Flax 1.13），意味着**球面可以在 UI 里用 3000 个三角形 + 6 张 face 贴图画出来**。这比"独立 3D 场景"更省、也天然绕开 §13.21 的 float32 精度坑——ECEF 全程留在 CPU 的 double 里，从不进引擎空间。 | 本文 §4 |

---

## 2. 现状盘点：NarrativePro 导航模块

### 2.1 可以直接留用的（与投影无关）

| 模块 | 留用理由 |
|---|---|
| `MapMarker` 设置体系 | 五套覆盖（Default / WorldMap / Minimap / Compass / Screenspace）+ 域过滤 + `ZOrder` + `bPinToMapEdge`，与投影零耦合。`MapMarker.cs:86-125` |
| `MarkerStartFadeOutDistance` / `FadeInDistance` | 罗盘距离淡出，语义可以直接换成**大圆距离**，数值口径不变。`MapMarker.cs:119-122` |
| `POIMapMarker` / `CustomWaypointMarker` | 只是"标记的特化 + 域标签"，与坐标无关。`POIMapMarker.cs:19-21` |
| `NarrativeNavigationComponent` 的标记注册/发现/快速旅行 | 发现是距离判定（XZ），传送是事件下发；两者都在**单区域局部坐标**内成立。`NarrativeNavigationComponent.cs:366-378,420-465` |
| `SetMapLayer` 多层级切换 | 换的是"瓦片贴图路径"，与投影无关。`NarrativeNavigationComponent.cs:344-363` |
| `NavAreaSystem` / `NavCostGraph` / 面包屑 | 地面导航，不是地图渲染。 |
| `NavigationSubsystem` 的 POI 注册表 | 结构可留，**但需要从"单场景单边界"扩成"多 region"**（见 D4）。`NavigationSubsystem.cs:14,44` |

### 2.2 必须替换的（平面假设写死在数学里）

| # | 现状 | 位置 | 球面上的后果 |
|---|---|---|---|
| **D1** | `POIData.POILocation : Vector3`（局部厘米），无 RegionId、无 ECEF | `MapTileBounds.cs:106` | 两个不同区域的 POI 无法同框。跨大陆地图做不出来。 |
| **D2** | `WorldToNormalizedMapPosition(world, origin, mapWidth)` → `[0,1]²` 方图 | `NavigatorStatics.cs:62-69` | 球面只能投影一次到平面；对跖点折叠到边角，极区拉伸。 |
| **D3** | `MapTileBoundsActor`：`MapWidth` 正方形 + `NumTiles ≤ 32` 均匀格 | `MapTileBounds.cs:185-200` | 分辨率与视野解耦失败：全球视图要么糊，要么 32² 块全开。 |
| **D4** | `NavigationSubsystem.MapTileBounds` 单例；`NavigationSubsystem.Instance` 静态单例 | `NavigationSubsystem.cs:14,44` | 玩家换区后 `MapOrigin` / `MapWidth` 整体失效，插件不知道，UI 也不知道。 |
| **D5** | 方位 = `atan2(dx, -dz)`；距离 = `sqrt(dx²+dz²)` | `CompassPage.cs:653`、`InkMinimap.cs:259-260` | 本区内误差可忽略（5 km 处 < 0.01°），但**跨区无定义**——500 km 外的目标没有"局部 XZ"。 |
| **D6** | 瓦片贴图 = 正交相机离屏截图 | 旧文档 §4.1.5、`NarrativeProEditor/Navigation/MapTileBaker.cs` | cube face 的 uv 不是正交视角下的平面；这条路径在球面上产出的是"透视照片"而非"地图"。 |
| **D7** | 瓦片可视化用 `DebugDraw` | `MapTileRenderingComponent.cs`、`POIRenderingComponent.cs` | §13.21 实测：`DebugDraw` 在 PIE 游戏画面里 **0 像素**。这些组件只能当编辑器辅助，不能当地图。 |

### 2.3 游戏侧现状（UI 已经有壳，数据是假的）

| 文件 | 现状 | 与球面的差距 |
|---|---|---|
| `WorldMapPage.cs`（3099 行） | `MapCanvas` 自绘，`DemoMarkers` 是写死的 `0~1` 归一化坐标；`ToView/FromView` 管缩放平移（0.6~2.0）；点击反投影走 `TryUnprojectWorldMapNormalized` | 整个画布假设"一张方图"，没有任何球面/多 face 概念。`WorldMapPage.cs:1765,1805,2184` |
| `InkMinimap.cs`（597 行） | 圆盘 + `(world.X-player.X)/NavigationRange` 线性映射；`NavigationRange` 夹 200~8000 cm；圆内透明，让 3D 场景透出 | 半径 8 km 内线性映射物理上成立（曲率下垂 0.5 m 可忽略），**但跨区标记、远处 POI、北向定义都会错**。`InkMinimap.cs:138-155,251-260` |
| `CompassPage.cs`（838 行） | 方位 = `atan2(dx, -dz)`，北 = −Z | 只在本区帧内正确。跨区要换成大圆初始方位。`CompassPage.cs:489-493,653` |
| `PluginNavigationBridge.cs` | `MapMarkerView{WorldPosition, Normalized}`；`TryGetMapProjection(origin, mapWidth)` | 桥的形状本身就是 D2 的产物，需要加 ECEF 出口。`PluginNavigationBridge.cs:11-36,75` |

---

## 3. 问题的第一性：三层坐标，只允许在边界换一次

星球侧已经把这件事想清楚了，地图只需要接上，不能另立口径：

```
权威层   (RegionId, localCm:float)     ← 网络 PlayerStatePacket 就是这个形状
           ↓ RegionFrame.GlobalFromLocalCm   （double，只在 CPU）
全球层   ECEF cm : PlanetVector3        （double，绝不进 Flax 的 Vector3）
           ↓ normalize → CubeSphere.ToFaceUv / Geodetic.LatLonFromDirection
球面层   (face, u, v) ∈ [0,5] × [−1,1]²  或  (lat, lon)
           ↓ 视图变换（本文 §6）
屏幕层   Float2 px                      （UI 里唯一允许的浮点空间）
```

**证据：**
- `PlayerStatePacket{ RegionId, LocalXCm, LocalYCm, LocalZCm }` —— 位置天然带 region，说明网络层已经具备全球表达。`Wire/PlanetWire.cs:85-97`
- `RegionFrame.GlobalFromLocalCm / LocalFromGlobalCm` —— 双向纯函数，双端可复算。`RegionFrame.cs:79-93`
- `CubeSphere.ToFaceUv / ToDirection / GreatCircleCm` —— 方向 ↔ uv ↔ 角距。`CubeSphere.cs:50-84`
- `RegionKey.FromDirection(dir, level)` —— 任意方向归到区域，用于瓦片查找。`RegionKey.cs:84-95`

**结论：** 地图模块不该自己发明坐标。它的唯一合法输入是 `(RegionId, localCm)` 或 `PlanetVector3(ECEF)`，唯一合法输出是屏幕像素。中间任何一步"用 Flax Vector3 存全球坐标"都会重演 §3.3 的 float32 ULP（在 R 处 5.12 m）。

---

## 4. 引擎能力核验（Flax 1.13，本轮实测口径）

| API | 签名 | 用途 | 核验 |
|---|---|---|---|
| `Render2D.DrawTexture` | `(GPUTexture, Rectangle[, Color])` | 画整张底图 / 区域瓦片 | ✅ `FlaxEngine.CSharp.xml`（1.13 Development） |
| **`Render2D.DrawTexturedTriangles`** | `(GPUTexture, UInt16[] indices, Float2[] vertices, Float2[] uvs, Color[] colors)` | **把球面当三角形带贴图，UI 里直接画球** | ✅ 同上，5 个重载 |
| `Render2D.PushTransform` | `(Matrix3x3)` | 地图整体缩放/旋转（不重算顶点） | ✅ |
| `Render2D.PushClip` | `(ref Rectangle)` | 裁剪到画布（面包屑已有先例） | ✅ `MapMarker.cs:588` |
| `GPUTexture.Init` | `(ref GPUTextureDescription)` | 建渲染目标/纹理；**返回 true = 失败** | ✅ 且已有反向语义实证 `CharacterPreview3D.cs:803-806` |
| **`GPUTexture.UploadData`** | `(TextureData, bool)` | **CPU 生成的底图像素 → GPU** | ✅ |
| `GPUTexture.Resize` | `(int, int, PixelFormat)` | 视图尺寸变化时重建 | ✅ |
| **`TextureData`** | `.Init(fmt, w, h, …)` / `.SetPixels(Color32[], …)` / `.GenerateMip` | 底图栅格的内存形态 | ✅ |
| `Content.CreateVirtualAsset<Model>()` | 运行时程序化网格（球壳） | 若走 3D 球方案 | ✅ 已实测有像素（planet 文档 §13.23，0.27–0.32 ms/tile） |
| `DebugDraw.*` | — | **不可用于游戏画面** | ❌ §13.21 实测 0 像素 |

三条由此确定的硬约束：

1. **地图必须走 `Render2D`（UI 自绘）或虚拟 Model（3D），没有第三条路。** `DebugDraw` 那条已被实测否掉。
2. **像素只能在主线程上传。** 栅格化可以在后台线程算 `Color32[]`，但 `GPUTexture.UploadData` 必须回主线程（与 §13.26「单 worker 上传、主线程帧不受影响」同一纪律）。
3. **不需要新开 3D 场景。** UI 自绘方案里 ECEF 从不出现在引擎空间中，§13.21 量到的 "按局部厘米画到对端 ULP = 1520 cm" 这个坑**不适用**。

---

## 5. 架构方案

### 5.1 分层

```
┌─────────────────────────────────────────────────────────────────────┐
│ L4  UI（游戏侧 Ink，自绘）                                            │
│   PlanetMapCanvas（WorldMapPage 内置换掉 MapCanvas）                  │
│     · Globe 模式：球面三角形贴图 + 大气光圈 + 缩放惯性                │
│     · Region 模式：单 face 平面 LOD 图（放大到阈值自动切换）          │
│     · Atlas 模式（可选）：6 面展开图，给"传统世界地图"观感            │
│   InkMinimap：切平面 + 大圆方位；跨区目标贴边箭头                     │
│   CompassPage：方位改大圆初始方位                                     │
└───────────────┬─────────────────────────────────────────────────────┘
                │ 只吃 MapMarkerScreen{x,y,visible,clamped} 与 PlanetMapView
┌───────────────▼─────────────────────────────────────────────────────┐
│ L3  PlanetMapCore（纯逻辑，零引擎依赖，可单测）                        │
│   PlanetMapProjection   ECEF ↔ (face,u,v) ↔ 屏幕点 / 反解             │
│   PlanetMapView         {Mode, CenterDir, Face, UvRect, Zoom}         │
│   PlanetMapLod          屏幕空间误差选瓦片（复用 AllowedSagCm 判据）   │
│   PlanetMapBearing      大圆初始方位 + 大圆距离                       │
│   PlanetMapMarkerKind   标记域/迷雾/过滤（纯数据）                     │
└───────────────┬─────────────────────────────────────────────────────┘
                │ 要 (RegionKey, 尺寸) → Color32[]
┌───────────────▼─────────────────────────────────────────────────────┐
│ L2  PlanetMapAtlas（纹理生产与缓存，主线程 UI + 后台栅格化）           │
│   Face L0：6 × 512²，一次生成常驻（≈1.6 M px）                        │
│   Region tile：256²，按 LOD 需求生成，LRU + 磁盘缓存                  │
│   着色：IHeightSource 高程 + PlanetBiome.Classify + PlanetBiomePalette │
│   海岸线：降采样栅格上 0 等值线（marching squares），描边 1 px         │
└───────────────┬─────────────────────────────────────────────────────┘
                │
┌───────────────▼─────────────────────────────────────────────────────┐
│ L1  Horizon.Planet（已有，不改口径）                                  │
│   CubeSphere / RegionKey / RegionFrame / PlanetTerrain / DemGrid       │
│   PlanetShellPlanner（像素判据 LOD，地图直接复用同一份计划器）         │
└─────────────────────────────────────────────────────────────────────┘

┌─────────────────────────────────────────────────────────────────────┐
│ L0  NarrativePro 插件（最小改动）                                     │
│   POIData / MapMarker：新增 RegionId + ECEF（可缺省）                 │
│   MapTileBoundsActor：MapWidth 语义改为"该 face 矩形的弧长"            │
│   MapTileBaker：改为采样栅格化（不再用正交相机）                       │
│   其余（域/覆盖/ZOrder/发现/快速旅行/面包屑）不动                      │
└─────────────────────────────────────────────────────────────────────┘
```

### 5.2 为什么把 L3 抽成"零引擎依赖的纯逻辑"

- 判据可以写成断言而不是截图。地球尺度上"看起来对"是最不可靠的验收方式（§13.24 就栽在"用像素轮廓判起伏"这条量法自带 1% 系统误差）。
- 同一份投影要同时给大地图、小地图、罗盘、POI 排序、快速旅行距离提示用。四处各写一遍 = 四套口径（旧文档 G14 已经吃过一次坐标平面不一致的亏）。

### 5.3 球面视图怎么画（关键实现选择）

**用 `DrawTexturedTriangles` 画凸球的正面半球，6 张 face 贴图当 UV 源。**

- 细分：每 face `24×24` quad → 全球 6912 三角形；只提交"至少一个顶点在正面"的 quad，
  实测 3551–3575 个（视野含 3 个整面 + 2–3 个半面）。
- **不需要深度排序**：凸球正面半球内的三角形在投影后互不重叠，背面剔除后绘制顺序无关。
- **球缘不做加密细分，改为把背面顶点钳到球缘圆**（P3 落地时改的方案，见 §8.4）。
  原方案"靠近轮廓再细分一层"是错的：缺口不是细分不足，而是跨球缘的三角形被整块丢弃，
  锯齿的幅度是 `R/n`（1/24 半径 ≈ 19 px），加密只能把锯齿变细，不能消除。
- 贴图过滤：`mipLevels = 1`。全球视图的缩放上限是 1.35，永远不会小到需要 mip；
  开 mip 只会多一次生成和一次显存占用。

代价估算：~3550 三角形 × `DrawTexturedTriangles` 一次提交，量级与现有 `InkParticleSystem` 同档；球面顶点在**每次视图变化时**重算（不是每帧），拖拽时 60 fps 无压力。

**为什么不走 3D 场景：**
| 项 | UI 自绘球面 | 独立 3D 场景（planet 文档 §4.2 原设想） |
|---|---|---|
| 精度 | ECEF 全程 double，无坑 | 需缩放/相对空间方案（§13.24 已证明可行，但要多一层） |
| 视觉一致性 | 与 Ink 水墨主题同源，可直接套 token | 需要另配光照/后处理/雾，容易和 HUD 两个世界 |
| 交互 | 命中测试是 2D 反投影，精确到像素 | 需要射线拾取 + 场景相机管理 |
| 成本 | 一个 Control | 一个 SceneRenderTask + Camera + 场景切换 + 远平面 |
| 表现力 | 平面着色（可用群系色 + 山体阴影近似） | 真实地形起伏 + 光照 |

**建议：** P1 先做 UI 自绘（可交付、可验收）；如果之后要"入轨/过场"的写实球，再把已经验证的虚拟 Model 球接上，复用同一份 L3 投影与同一份 L2 纹理——两者不是二选一，而是同一数据的两套渲染器。

---

## 6. 投影数学（要写的具体函数）

### 6.1 三种视图

| 视图 | 输入 | 输出 | 用途 |
|---|---|---|---|
| **Globe**（球面） | 中心方向 `C`、缩放 `z`、屏幕矩形 `R` | 球面正射投影：`p = C×z + 切平面偏移`，可见性 `dot(d, C) > 0` | 全球/洲际 |
| **Region**（区域平面） | `(face, u0, v0, du, dv)`、屏幕矩形 | cube face 的 uv 线性映射（`u`→x, `v`→y） | 20 km~500 km |
| **Local**（小地图） | 玩家 `RegionFrame` 局部坐标 | `ΔX/range`、`ΔZ/range` | < 8 km（现状即可，只需补跨区分支） |

三者共用 `PlanetMapProjection.Direction`（ECEF → 单位方向）与 `ToFaceUv`，差别只在最后一步的线性变换。

### 6.2 必须逐条钉住的判据

| 判据 | 断言形式 |
|---|---|
| 往返同余 | `Screen(Unproject(p)) − p` 的像素误差 < 0.5 px（Globe/Region 各一遍，取 1024 个均匀采样方向） |
| 不折叠 | 任意两个不同方向 → 不同屏幕点（除背面）；对跖点不得映射到同一点 |
| 尺度单调 | 沿同一大圆的等弧长采样点，屏幕间距的极差 / 均值 < 3%（Region 视图 uv 线性区） |
| 方位一致 | 局部 `atan2(dx,−dz)` 与大圆初始方位，在 5 km 内差 < 0.01°（回填 §2.2 D5 的"现状其实是对的"这一结论） |
| 跨区连续 | 相邻区域边界两侧 100 m 的两个点，屏幕距离 / 100 m 的比例误差 < 0.5% |

### 6.3 方位与距离（替掉 D5）

```
initialBearing(从 a 到 b) = atan2( sinΔλ·cosφ₂ ,  cosφ₁·sinφ₂ − sinφ₁·cosφ₂·cosΔλ )
distanceCm = CubeSphere.GreatCircleCm(a, b, R)     // 已有
```
局部近似仍保留为快速路径（`|d| < 50 km` 时直接用 `atan2(dx,−dz)`，误差 < 1e-4 rad），避免每帧对 200 个标记做三角函数。

---

## 7. 底图纹理：谁生成、多大、花多久

### 7.1 分辨率阶梯（对齐"屏幕上几个像素"而不是"世界几米"）

| 层 | 载体 | 分辨率 | 何时可见 | 数量 |
|---|---|---|---|---|
| L0 | 6 × face 512² | **195 km/texel**（面中心行） | 全球视图（球面） | 6 张，常驻 |
| L1–L4 | region tile 256²，quadtree | 由屏幕空间误差决定 | 放大到洲/省 | 视图内 30–80 张 |
| Local | 小地图 256²（可选） | 约 8 m/px @ 2 km 视野 | 常驻（HUD） | 1 张，移动 >100 m 重生 |

> **修正（P2 方案实测）**：这里原来写"7.8 km/px"，是按地球半径算的，真实值是 **195 km/texel**
> （`π/2 × 63,710 km / 512`）。全球视图（球直径 900 px）的屏幕像素是 141.6 km，所以 L0 会被放大
> 1.38 倍、略糊；要 1:1 需要每面 704²。详见 `PLANET_MAP_ATLAS_P2_PLAN.md` §1。

L0 全量 1.57 M px；每 px = 单点双线性 + `PlanetBiome.Classify`（含 1 个八度的 `Moisture`）+ 配色查表。按 380 ns/px 估 ⇒ 全量 **0.6–1.6 s**，走后台线程算 + 主线程按面异步上传（P2 方案 §3–§4 有完整分解）。

> **修正**：原写"4 抽头双线性 0.2–0.5 µs/px"。底图（1.57 M px）比 DEM 最粗级（level 5，3.65 M 格）
> 还稀，单点采样已经等价于面积平均，不需要 4 抽头；只有 L1–L4 才需要 box average。

### 7.2 着色口径（必须与 3D 地表同源）

- 颜色只从 `PlanetBiomePalette` 取，禁止地图侧另写一套调色（该文件自己就写着"这是地表看起来像什么的唯一口径"）。
- **线性暗色要换到显示色**：该调色板给的是线性空间的 0.02–0.3，原本要靠 3D 光照提亮；地图没有光照，
  直接写进 8bit 会得到一张近黑图。统一乘一个地图曝光常量（初值 2.6）再做 `1/2.2` gamma，见 P2 方案 §6.2。
- 粗分辨率下坡度会失真：**L1–L4** 用 `DemBoxAverageSource` 的 k×k 面积均值（§13.10 已证明单点采样在粗格上会产生摩尔纹——山随视角忽有忽无），k 按"tile 像素 ≫ 基场 4.63 km"反算。**L0 例外**：它的 texel（195 km）比 DEM 最粗级格宽（148 km）还粗，单点已等价于面积平均。
- 海岸线用降采样栅格上 `h = 0` 的等值线描边，这一段是"水墨地图"的观感主体，不能省。
- 山体阴影：用高程梯度对固定光向做一次 Lambert 近似（纯 CPU，一次算完烤进颜色），比真实光照便宜且风格统一。
  **但要注意尺度**：195 km/texel 下实测陆地坡度中位数只有 0.002、p90 只有 0.013，
  1:1 光照的亮度差 <1%（不存在）。P2 实现里用 ×60 夸张才让山脊立起来，且该系数**只对 L0 成立**，
  已进缓存键按 LOD 分开取值（见 `PLANET_MAP_ATLAS_P2_PLAN.md` §6.3）。

### 7.3 缓存

沿用 `PlanetPatchCache` 的头结构（`magic / formatVersion / seed / terrainVersion / regionId / crc32`），键换成 `face, level, x, y, pixels`。`terrainVersion` 变更即整层失效——这条不能省，否则改了地形地图不变（同 `PlanetPatchCache.cs:33-42` 的口径）。

---

## 8. 分阶段与验收

| 相位 | 内容 | 验收（必须可判红） |
|---|---|---|
| **P0** | 本文 + 决策拍板（§9） | 四个待拍板项各有结论 |
| **P1** | `PlanetMapCore`：投影 / 视图 / 方位 / LOD（纯逻辑 + 单测） | §6.2 五条判据全绿；不依赖引擎即可跑 |
| **P2** ✅ | `PlanetMapAtlas`：L0 六面生成 + 着色 + 上传（含群系带内插值） | 单帧耗时 < 100 ms（分摊后）；`terrainVersion` 变更后底图确实变化（像素差异判据）→ 见 §8.3 |
| **P3** ✅ | 大地图 Globe 模式：绘制 / 缩放旋转 / 标记投影 / 点击反解 | 反解回 ECEF 误差 < 1 m；标记投影误差 < 1 px；截图与"已知地标经纬"对得上 → 见 §8.4 |
| **P4** ✅ | 大地图 Region 模式 + LOD 切换 + 瓦片缓存（深缩放细节已接混合地形） | 瓦片数 ≤ 80；显存 ≤ 40 MB；缩放到 1 km 视野不糊 → 见 §8.5 |
| **P5** ✅ | 小地图：跨区标记（贴边箭头）+ 迷雾 + 区域名 | 跨区目标方位与 §6.3 一致（误差 < 1°）；换区后不丢标记 → 见 §8.6 |
| **P6** ✅ | 插件侧：POI 带 RegionId/ECEF；烘焙器改采样栅格化；旧场景兼容 | 旧 `MapWidth` 平面场景行为不变（回归）；新字段缺省时不崩 → 见 §8.7 |

**关键：P1 必须先做。** 它没有引擎依赖、纯函数、可单测，是后面五个相位共同的尺子。跳过它直接做 UI，就会变成"每次改一点界面就看一眼截图"——本项目已经因为这种验收方式付过代价（§13.24 那条 1% 系统误差）。

### 8.1 P1 已落地（2026-12-01）

代码在 `Horizon.Planet/Map/`（零引擎依赖），测试在 `Horizon.Planet.Tests/PlanetMap*Tests.cs`，
**37 条测试全绿，整套星球测试 447 条无回归**。

| 文件 | 内容 |
|---|---|
| `PlanetMapView.cs` | `IMapView` + `GlobeMapView`（正射）/ `RegionMapView`（face uv）/ `LocalMapView`（小地图，可绕轴旋转） |
| `PlanetMapGeodesy.cs` | 大圆初始方位、局地方位、跨区目标方位（自动选快路径/大圆） |
| `PlanetMapLod.cs` | 按"每 texel ≤ 每屏幕像素"选层，与 `PlanetShellPlanner` 的弦高判据**不是**一回事 |
| `PlanetMapCriteria.cs` | §6.2 五条判据的测度 + 上限常量 + 可渲染的验收报告 |
| `PlanetMapSampling.cs` | 确定性低差异采样（判据必须可复现，不许 `Random`） |

实测值（`RunGlobe` / `RunRegion` / `RunLocal`，1080p 视口）：

| 判据 | Globe | Region(L14 瓦片) | Local(8 km) |
|---|---|---|---|
| 往返同余 | 0 px | 0 px | 0 px |
| 不折叠 | 0 对 / 8125 对 | 0 对 / 32640 对 | 不适用 |
| 尺度单调 | 0.97% | 0.00% | 0.00% |
| 方位一致 | 0.000° | 0.000° | 0.000° |
| 跨区连续 | 0.000 | 0.000 | 由 P5 处理 |

判据的"可判红"也做了证明——三条靶子视图各自只打红该红的那条：
`ShiftedProjection`（投影平移 2 px）→ 只红往返；`NonLinearUvView`（x 走平方曲线，可逆）→ 只红尺度；
`QuantizedProjection`（屏幕对齐 100 px 网格）→ 红折叠。

### 8.2 P1 暴露的两个必须记住的结论

1. **区域视图必须判正反面。** `CubeSphere.TryToUv` 只查 uv 范围，对跖点在数学上也落在
   `(u,v)=(0,0)`，于是 `RegionMapView` 一开始把对跖点判成"可见"——是折叠判据抓到的。
   现在 `TryProject` 先查 `dot(d, FaceNormal) > 0`。

2. **45° 以上纬度全部落在 ±Z 两个极面，那里局地方位不可用。** `RegionFrame.ComputeEast`
   为保面内连续，在极面改用"面 u 投影"（§13.47 的设计），于是极面的"局部东"不是地理东，
   局地 `atan2` 方位与罗盘会差最多 45°。**P5 的小地图在极面的目标方位必须直接走大圆**
   （`PlanetMapGeodesy.BearingToTargetRadians` 在 >50 km 时已经这么做，50 km 以内仍需特判）。
   这是 cube-sphere 布局的固有代价，不是 bug。

### 8.3 P2 已落地（2026-12-01）

库侧 `Horizon.Planet/Map/PlanetMapAtlas*.cs` + `Dem/DemLevelHeightSource.cs`，客户端
`HundunWorld/Source/Game/Map/PlanetMapAtlas{Texture,Source}.cs`。完整方案、六条判据实测、
与方案的四处冲突都在 `PLANET_MAP_ATLAS_P2_PLAN.md`（该文 §13 是落地后的追加）。
这里只留三条会影响**后续相位**的结论：

1. **L0 是 195 km/texel，不是 §7.1 原写的 7.8 km/px。** 全球视图（球直径 900 px）每屏幕像素
   141.6 km，所以 L0 会被放大 1.38 倍、略糊。要 1:1 得每面 704²。这条决定了 P4 必须在
   1.4 倍缩放以内就把 L1 瓦片接上，否则"放大看海岸线"这一段是糊的。
2. **群系边界原来全是硬阶跃**（图上像色块拼花）。已在同一相位内解决，做法是给调色层加
   **带内 smoothstep 权重**（`PlanetMapBiomeBlend`），`PlanetBiome.Classify` 一行未改——
   它还在给 3D 顶点上色与散布判定，改它等于同时改了"树长在哪"。
3. **底图必须上传成 `_UNorm`，不能是 `_UNorm_sRGB`**（已查证，不是观感猜测）。
   本工程 `GammaColorSpace: true`，且 GUI 着色器的 `REMOVE_GAMMA` 特性位全引擎无人设置，
   目标缓冲是 gamma 空间——`_UNorm_sRGB` 会让 GPU 采样时把显示值解成线性，图整体变暗约 2.5 倍。
   证据链见 P2 方案 §13.2。

### 8.4 P3 已落地（Globe 视图，2026-12-01）

代码：`Horizon.Planet/Map/PlanetMapGlobeMesh.cs`（库，三角网 + 钳球缘）、
`HundunWorld/Source/Game/UI/Ink/Components/PlanetMapGlobeView.cs`（控件，交互 + 绘制）、
`HundunWorld/Source/Game/Map/PlanetMapGlobeSpike.cs`（引擎内取证入口）。
完整测试报告见 `PLANET_MAP_P3_TEST_REPORT.md`（20 条用例的判据形式、阈值、实测与"判红意味着什么"）。

**渲染方式**（即 §5.3 的选择，未变）：
`Render2D.DrawTexturedTriangles(faceTexture, indices, screenXY, texUV, colors)` 逐面提交，
CPU 侧 double 投影 + 背面剔除，凸球无需深度排序。

| 判据（§8 相位表原文） | 阈值 | 实测 |
|---|---|---|
| 反解回 ECEF 误差 | < 1 m | **3.37×10⁻⁶ cm**（405 点，最差 1.27×10⁻¹³ px，按逐点 `ArcCmPerPixel` 折算） |
| 标记投影误差 | < 1 px | **2.27×10⁻¹³ px**（1875 个正面顶点） |
| 截图与已知经纬对得上 | 目视 | 8 个内陆点全判陆（Farmland/Grassland）、4 个洋面点全判 Water；`p3-globe-*.png` 三张方位正确 |
| 球缘无缺口 | 目视 | 钳到球缘的误差 < 10⁻⁶ px；三张图球缘是圆，没有锯齿楔形 |
| 三角网规模 | — | 3551–3575 个三角形（6×24²×2 = 6912 中可见部分） |

**四条落地时才发现的事（都会以"看不出来但就是不对"的形式出现）：**

1. **`Render2D` 的索引数组按长度全消费。** 六面共用一个 `ushort[]` 缓冲、只填前 count 个提交，
   会把后面上一面残留的索引也画出来——表现为球上零散几个错位的三角形，且随面数变化。
   正解是每面单独裁一份 `ushort[count]`（每面各缓存一个，因为面间的 count 不同）。
2. **`FlaxEngine.GUI.Control` 不是 `FlaxEngine.Object`。** 拆 UI 时不能 `Object.Destroy(control)`，
   只能 `Dispose()`；要销毁承载它的 `UICanvas` 得自己记 `EmptyActor`。
3. **背面顶点必须钳、不能丢。** 见 §5.3 那条改写：丢一个跨球缘的三角形 = 1/24 半径的楔形缺口。
   钳法是"把背面向量的 (East, North) 归一化"——这正是正射投影在球缘处的解析极限。
4. **`System.Diagnostics.Debug` 与 `FlaxEngine.Debug` 同名。** 客户端文件里只要有一个 `using System.Diagnostics`，
   所有日志调用就会歧义。统一写全限定 `FlaxEngine.Debug.Log*`，不要靠删 using 解决（删了 `Stopwatch` 又没了）。

**引擎内取证入口**（本机验证用，不进发布）：
`<Project>/Saved/planet_map_globe.on` 写 `"<lat> <lon> [zoom]"`（缺省 `20 0 1`），
**进 PIE 之前**写好（脚本在 `OnStart` 读，跑完会吃掉标记），`WorldSceneInitializer.OnStart`
检测到文件就 `AddScript` 挂上、把两条判据的实测值写到 `Saved/planet_map_globe.result.txt`。

> 这里有个容易空转的坑：`Script` 只有挂在场景 Actor 上才会被引擎创建，所以"写了入口类"≠"有入口"。
> 但把取证件挂进 `World.scene` 又会让每个人都背上一份。折中是**场景初始化器代挂**——
> 没有标记文件时只多一次 `File.Exists`。这是让"判据能在真实渲染管线上跑一遍"的最小代价做法，
> 比在客户端里开一个调试面板便宜，也不会被误提交。

### 8.5 P4 已落地（Region 视图 / LOD / 瓦片缓存，2026-12-01）

**库侧**（零引擎依赖）：`PlanetMapMoisture`（把湿场从 L0 抽出来共用）、
`PlanetMapTileBuilder`（256² 瓦片 + 1 texel 裙边）、`PlanetMapTilePlanner`（选层/预算/覆盖/尺度交接）、
`PlanetMapTileCache`（磁盘缓存：64 B 头 + CRC + identity + LRU）。
**客户端**：`Map/PlanetMapTileTexture`（64 槽 GPU 池，一块一纹理）、
`Map/PlanetMapTileSource`（常驻后台线程 + 每帧上传 2 块）、
`UI/Ink/Components/PlanetMapRegionView`（区域平面视图）、
`UI/Ink/Components/PlanetMapWorldView`（组合控件 + Globe↔Region 切换）、
`Map/PlanetMapRegionSpike`（引擎内取证）。

**测试**：新增 `PlanetMapTileTests` 11 条，全量 **498 条全绿**（P3 收尾 487 + 11）。

| 判据 | 阈值 | 实测 |
|---|---|---|
| **L1 四块瓦片拼起来 = L0 同一面** | 逐位相同 | **0 通道不一致**（6 面 × 128² × 3 通道） |
| 瓦片接缝无尖峰 | 缝差 ≤ 3× 内部差 | **0.48 倍**（缝比内部还平） |
| 瓦片数 | ≤ 80 | 1280×720 … 3840×2160、2000 km…0.5 km 视野扫过，最坏 **48**（默认预算 64） |
| 显存 | ≤ 40 MB | 64 块 × 256² × 4 B = **16 MB** |
| 切换不跳尺度 | 前后 cm/px 差 < 5% | 面中心与面角落均 **0%** |
| 缓存 | 命中/坏文件/预算淘汰/身份失效 | 4 条全绿 |

**「L1 = L0 逐位相同」是这一相位最重要的判据**：L1 每面 2×2×256 = 512，与 L0 网格完全重合。
它成立就证明瓦片层没有偷偷换一套着色、湿场或浮雕；不成立则放大时接缝露色差，而"看起来还行"的截图不算数。

**四条落地才发现的坑：**

1. **裙边跨度按 apron 下标差算会错 66 倍。** apron 每行跨 `n+2` 个下标，
   `dhdv` 的跨度必须换算成 texel 数。错的时候表现**极其隐蔽**：L1 与 L0 有 38% 像素差 1 个色阶、
   最大差 12，肉眼看两张图完全一样。靠"逐位相同"断言才抓到，靠截图永远抓不到。
2. **`RegionKey.Y` 与 v 同向增大，而图像第 0 行是 v = +1。** 拼版、上下接缝、瓦片→屏幕行映射
   都要翻一次。写反的表现是"整张地图上下颠倒"，但**单看任何一块瓦片都完全正常**。
3. **相邻瓦片的边不是同一个 texel。** 共享边在两个 texel 之间，所以"边列逐位相同"是错的判据；
   正确的是"跨缝色差与瓦片内部相邻差同量级"。
4. **LOD 切换必须清掉旧层驻留**，但只能清 `state == ready` 的：正在排队的若被删掉状态，
   worker 完成后 `TryUpdate` 失败 → 纹理明明上传了却永远判"不可用" → 反复重传。

**「缩放到 1 km 视野不糊」已补上（2026-12-01 当晚）：**
本机 GEBCO 金字塔最细是 15″，**在本星球的 10× 半径口径下是 4.63 km/格**（不是地球的 460 m），
而 1 km 视野 / 1000 px 时 1 屏幕像素 ≈ 1 m。DEM 栅格不可能给出这个细节。
解法是 `PlanetMapHybridHeightSource`（带限适配器）：低频仍由整幅 DEM 栅格 O(1) 提供，
细节用 `HybridHeightSource` 的带表/噪声种子/平原闸门，**按瓦片 texel 尺寸过奈奎斯特**
（只保留 λ ≥ 2×texel 的带）。这也让连续性免费成立：L0 的 texel 195 km 把所有带滤掉，
输出逐位不变；放大到深缩放时才逐层显现细节。客户端 `PlanetMapTileSource.CreateFromDem`
优先装配混合源，装配失败自动降级为纯 DEM。

实测：纯 DEM 瓦片在深缩放是常数；接上混合源后 **100% 像素改变、17 种颜色、10 条细节带生效**
（`PlanetMapHybridHeightSourceTests`，7 条全绿）。

**已知口径差（不假装解决）：**3D 地形把 DEM 米→厘米后再乘 `TerrainElevationScale = 10`，
`PlanetBiome` 的雪线/山地阈值也按这个倍率；而 L0 底图用的是未放大的 DEM 厘米值（P2 既定）。
混合源的细节带是 10× 口径，若原样叠加会让深缩放比 L0 高出几公里、海岸线跳变。
适配器默认把细节乘 `1/TerrainElevationScale`，**整条地图链路统一 L0 口径**。
要连 3D 口径一起修，就得同时重做 L0 六面与全部观感判据，属独立工作。

**另一处诚实说明**：瓦片数/显存判据目前是**库侧推演**（按视口与规划器算），
真实渲染管线的驻留数由 `Saved/planet_map_region.result.txt` 的 `region_ready/gpu_mb` 回执核对；
那条回执需要进一次 PIE 才有，尚未在本机跑过。

### 8.6 P5 已落地（小地图：跨区箭头 / 迷雾 / 区域名，2026-12-01）

**库侧**：`PlanetMapMinimapProjection`（视野内局地投影 / 视野外贴边 + 大圆方位 + 大圆距离）、
`PlanetMapMinimapFog`（球面区域格探索状态 + 存档往返）、
`PlanetMapRegionNames`（可注入真名 + 稳定回退名）、
`PlanetMapMinimapMarkerStore`（以稳定 Id 为键，与玩家区域无关）。
**客户端**：`UI/Ink/Components/PlanetMapMinimapView`（圆盘小地图、贴边箭头、指北针、迷雾遮罩、
区域名、可选圆盘贴合底图）；已挂进 `PlanetMapRegionSpike`，回执写到
`Saved/planet_map_region.result.txt`（`verdict=P4_P5_OK`）。

**测试**：`PlanetMapMinimapTests` 8 条 + `PlanetMapMinimapPreviewTests` 1 条，全量 **514 条全绿**。

| 判据 | 阈值 | 实测 |
|---|---|---|
| 跨区目标方位 vs 大圆 | < 1° | **0.00000°**（24 个目标，含极面出发） |
| 局地方位的误差（对照组） | 必须明显 > 1° | **最差 123.68°**——证明贴边箭头不能用 `atan2(dx,−dz)` |
| 贴边落点 | 圆盘边缘 + 方向一致 | 精确到 1e-6；yaw 0→90° 箭头正好转 90.000° |
| 换区后不丢标记 | 快照逐项相同 | 12 个标记、换到球对面后 12/12 保留 |
| 迷雾存档往返 | 逐项相同 | 20 格全保留，未访问格不误判 |
| 区域名 | 稳定唯一 + 可覆盖 | 注册真名后真的替换回退名 |

**为什么贴边箭头必须用大圆**：P1 §8.2 量到 45° 以上纬度全落在 ±Z 极面，
那里 `RegionFrame.ComputeEast` 改用面 u 投影，局地方位与罗盘最多差 45°；
而"几万公里外的目标"恰恰是最需要贴边箭头的场景。实测对照最差 123.68°，这条不是理论担忧。

**还没有的部分（明确列出）**：① 区域名没有服务端数据源，当前显示稳定回退名并标注"地名未接入"；
② 迷雾没有服务端探索状态（`NarrativeNavigationComponent.DiscoveredPOIs` 是 POI 级、不是区域级），
模型与存档往返已就绪但由宿主决定何时标记；③ 小地图底图 `BaseMap` 是可选入口，
当前取证里没塞贴图，画的是水墨底纹（同心圆 + 十字 + 迷雾格）。

### 8.7 P6 已落地（插件侧字段 / 烘焙器 / 旧场景兼容，2026-12-01）

**库侧**：`PlanetMapP6Compatibility`（球面身份 `PlanetMapGeoReference` + 旧平面投影 +
ECEF 投影 + `bPinToMapEdge` 贴边语义）。
**插件侧**：`POIData` / `POIActor` 新增可缺省的 `RegionId`（long，0=未配置）与
`EcefXCm/YCm/ZCm`（double 三元组，全 0=未配置）；`Clone()` 同步复制；
`PluginNavigationBridge.Collect` 只在两者齐全时走 ECEF，否则**一行不改地**调用旧的
`NavigatorStatics.WorldToNormalizedMapPosition`。
**烘焙器**：`MapTileBakeJob` 增加采样栅格化路径（复用 P4 的 `PlanetMapTileBuilder`），
菜单 `StartBake` 时反射安装游戏侧实现，失败自动退回旧正交相机。
**测试**：`PlanetMapP6CompatibilityTests` 7 条 + 插件自检 `TestP6PoiCompatibility` 5 条断言；
全量星球测试 **521 条全绿**，插件自检 **307 项 0 失败**，
离线编译门 `Tools/NarrativeProEditorCompileCheck` 与 Game 工程均通过（仅既有 MSB3073 编辑器锁）。

| 判据 | 阈值 | 实测 |
|---|---|---|
| 旧场景路径 | 与旧公式**逐位**相同 | **500 组全部相同**（含 `mapWidth=0` 回退） |
| 新字段缺省 | 走旧路径、不崩 | 半套字段 / NaN / 非法 RegionId 全部安全回退 |
| 球面投影往返 | < 1 px | **0.00000 px**（225 点） |
| 新字段 Clone | 逐项保留 | 自检通过 |
| 旧烘焙路径 | 保留可用 | 未安装采样实现时自动退回正交相机 |

**两个实现决策值得记：**

1. **烘焙器用委托注入而不是给插件加程序集引用**：`NarrativeProEditor` 的源在整工程构建链里
   解析不到 `Horizon.Planet`（离线编译门能解析，因为它的引用集不同）。于是插件只声明
   `MapTileBakeJob.TileRasterizer` 委托，Game 侧 `PlanetMapRasterBakeHook` 用 P4 生成器实现它，
   插件菜单再反射安装。两边都零编译期依赖，且"安装失败→旧相机"天然满足兼容判据。
   建新类时**不要**放进 `HundunWorld.Game.World` 命名空间——那会让 ECS 里所有 `World`
   类型解析成命名空间（CS0118），已踩并修到 `HundunWorld.Game.Map`。
2. **ECEF 用三个 double 而不是 Flax 的 Vector3**：半径 6.37e8 cm 下 float 的 ULP 上千米，
   会把 POI 挪到错误的区域里。

### 8.8 服务端数据源：区域名目录 + 角色探索（迷雾）（2026-12-01）

结清 §8.6 列的两条"还没有的部分"——**区域名**与**迷雾**都改由服务端提供。

| 层 | 文件 | 内容 |
|---|---|---|
| 名字生成 | `Horizon.Planet/Map/PlanetRegionNameGenerator.cs` | 按区域号确定性生成中文名（splitmix64 混合 + 层级决定后缀：L≥12 村/谷，L10–11 镇/关，L8–9 郡/城，更粗 州/原/海）；`IsValidRegionId` 自己拆位判合法，**不借 `RegionKey.FromId`**（它会抛异常，线上裸 long 会把处理器打挂） |
| 存储接口 | `Horizon.Core.Abstract/Storage/IRegionNameStore.cs`、`IRegionExplorationStore.cs` | 目录读/写/批量回填；每角色每层的探索集合（新增数 + 是否到上限） |
| 存储实现 | `Horizon.Strategy.Storage.Redis/RedisRegionNameStore.cs`、`RedisRegionExplorationStore.cs` | 名字：`planet:regionnames` Hash；迷雾：`character:explored:{characterId}:{level}` Set。降级纪律同 `IMapMarkerStore`（读空、写失败记日志，不抛异常） |
| 解析服务 | `Horizon.Game.Core/Map/RegionNameService.cs` | 读目录 → 缺失则生成 → **批量回填**（一次 RTT）→ 返回与输入同序的名字表；写失败仍返回生成名 |
| 协议 | `Horizon.Game.Message/Network/PlanetMapStateMessages.cs`、`Enums/MessageType.cs`、`MessageUnion.cs` | `PlanetMapStateSyncMessage`（tag **293**、`MessageType.PlanetMapState = 1411`），`Op ∈ {Snapshot, Report}`，请求带 `FogLevel + RegionIds`，回执带**全量** `ExploredRegionIds` 与本次涉及区域的 `NameRegionIds/RegionNames` |
| 网关 | `Horizon.Game.Core/Handlers/PlanetMapStateHandler.cs`、`Horizon.Game.Gateway/Program.cs` | 身份校验同 `MapMarkerHandler`；层级不符/非法区域号一律丢弃并计数；上报但存储不可用时**如实回失败**（假装成功会让玩家下次登录发现迷雾变黑却无从判断） |
| 客户端 | `Network/PlanetMapStateClientService.cs`、`Network/MessageHandlers/PlanetMapStateMessageHandler.cs`、`Planet/PlanetRegionWatches.cs` | 归属区域变化（`NoteCrossed` / 快照回执校正）→ L14 中心方向换到 L12 → 同一格子不重复上报；回执**整体替换**本地集合；`Reset()` 随 `PlanetRegionWatches.Reset()` 清账 |

几条必须记住的判据与理由：

1. **名字的真相在服务端、且要落库**：生成器保证"同一块区域永远同一个名字"，落库才让"覆盖"有落点；
   客户端只做缓存，查不到时回退到稳定编号（`PlanetMapRegionNames.Resolve` 的 `isFallback`）。
2. **层级换算只在客户端做一次**：上报的号必须已经是 `FogLevel`（默认 L12）的号；服务端只校验"层级对得上"。
   让 L14 的号混进 L12 集合，会把整块大陆并成一个小格，表现是"探索过的地方突然全黑"。
3. **两件事共用一条消息**：触发时机完全重合（进世界/换区/开图），拆开就会出现"有名字没迷雾"的中间帧。
4. **迷雾按角色 + 层级分键**：换层级看地图就是换一份集合，服务端不做层级换算；上限 20000 块/层，防上报洪水。
5. **写回填是尽力而为**：Redis 抖动时名字照给（生成名），地图不该因为存储故障而没有地名。

部署：**改了共享协议，网关必须重启**（新 handler 与 DI 才生效）；客户端要重启编辑器才加载新程序集；
`Horizon.Game.Message.dll` 需同步到 `Flax Tools` 与 `Binaries/GameEditorTarget/.../Development`。

### 8.9 界面接线（同轮）

| 界面 | 位置 | 接线内容 |
|---|---|---|
| 战斗 HUD·小地图坐标条 | `CombatHudTraditionalPage._areaLabel` | 原本写死「洛阳城」，现在按 0.25 s 节流读 `PlanetMapStateClientService.TryGetCurrentRegionName`；拿不到回执显示「—」，不拿样例地名顶着 |
| 世界地图·右栏「当前区域」 | `WorldMapPage._infoRegName` | 同上一条来源；切区域标签时不再写设计稿样例名（免得闪出一个不存在的地名），大标题只由服务端名字驱动 |
| 世界地图·右栏「区域探索」 | `WorldMapPage._infoProgress` | 值＝已探索块数（`ExploredCount`），副标＝`迷雾 L{FogLevel} · 服务端记录`；未拿到快照时显示「—／正在同步探索记录」 |
| 世界地图·开页刷新 | `WorldMapPage` 构造 | `EnsureAttached()` + `RequestSnapshot(当前区域号)`，与地图标记同一套"服务端即真相" |

**迷雾为什么这一轮没有画到小地图上（重要，不是漏做）：**

迷雾按 L12 记，而 L12 一格 ≈ **24.4 km**（面边 ≈ 10 万 km ÷ 4096）。而游戏内两张图的视野：

- 战斗 HUD 小地图：默认 12 m，最远 5 km（`MaxNavigationRange = 500000 cm`）；
- 世界地图：`MapTileBounds` 的 `MapWidth = 4000 cm`（40 m）。

两者都**小于一格**，而且玩家必然站在"已探索"的那一格里 —— 画出来的迷雾永远是"整片已探索"，
等于没有。要让它有可见效果，必须先定一件事：

1. 把迷雾层级降到 **L15**（≈3 km）：小地图最远视野 10 km ≈ 3.3 格，走出已知区域会看到边缘变暗。
   代价：探索集合从"每 24 km 一格"变成"每 3 km 一格"，同一片地区的记录条数 ×64；
   而且需要把屏幕采样点按 `RegionFrame` 反投影到方向才能取格（现在数据层已就绪，缺的是这段投影 + 目视迭代）；
2. 或者维持 L12，只把迷雾当"去过哪些区域"的记录（世界地图右栏的块数就是它的口径），不做遮罩。

**已拍板（2026-12-01）：维持 L12，不做遮罩**——迷雾只当"去过哪些区域"的记录，
口径就是世界地图右栏的已探索块数。L15 + 屏幕采样反投影那条路已经实现过一版并撤回
（采样本身可行：区域帧局部轴 X=东/Y=上/Z=南，与 Flax 世界同口径，不需要换轴），
撤的原因是"为一个只在 5 km 极限视野下才看得见的遮罩"把记录粒度整体 ×64，性价比不成立；
真要回头做，`FogLevel` 是请求字段、服务端只校验层级一致，客户端改一个默认值即可。

**探索块的"完成度"口径**：分母是整个星球在该层的格子数（L12 为 1.0×10⁸ 级），对单个角色永远接近 0，
所以右栏显示的是**绝对块数**而不是百分比——百分比会让所有人看起来都像没探索过。

### 8.10 四形态接入世界地图（2026-12-01，按验收返工后）

`WorldMapPage` 的地图区域左上角形态条：`舆图 / 球体 / 展开`。
**舆图是首屏**，就是"玩家在地图中心"的当前区域平面图（不再单列"玩家""局部"形态）。

| 形态 | 控件 | 数据 / 中心口径 |
|---|---|---|
| 舆图 | 原 `MapCanvas` | 以玩家归一化位置为视图中心；底图换成玩家周围 L14 地形瓦片（真实 DEM/混合地形），标记/筛选/地点卡/右键菜单保持原行为 |
| 球体 | `PlanetMapWorldView`（Globe） | L0 六面底图；中心取玩家方向 |
| 展开 | `PlanetMapWorldView`（Region） | 玩家所在 cube face 的**整面**展开；放大到上限自动回球体 |

- 舆图的地形底图与展开共用一份 `PlanetMapTileSource`；舆图按"瓦片角点方向 →
  区域局部坐标（X=东/Z=南）→ 归一化地图坐标"投影，与导航标记同一套映射，不另写坐标口径。
- **舆图平移不设边界**：右键拖动多少，地图跟着走多少（缩放只夹 0.6~2.0）；瓦片按当前屏幕中心
  （含平移）求方向并流式加载，拖到哪都能继续铺真实地形。
- 玩家方向优先取服务端归属区域（`PlanetRegionWatches.OwnerRegionId` / 迷雾区号）；
  未就绪时读场景里的 `PlanetShellDriver` / `PlanetNearFieldDriver` 的区域帧
  （世界坐标基本来就是它自己的 `RegionFrame`），仍然拿不到才放弃，不猜位置。
- 数据源在页面首次 `Update` 就启动（舆图需要底图），球体底图仍按需逐帧上传。
- **纹理上传修正（本轮根因）**：`TextureData` 是 `FlaxEngine.Object`，长期持有会被引擎 GC
  回收掉 native 对象，之后 `SetPixels` 全部以空引用失败（实测球体只出 1/6 面、展开只有 1 块瓦片）。
  改为每次上传现建 `TextureData`、`UploadData(copyData: true)` 后立即销毁。
- 已知限制：舆图的地形底图按 L14 瓦片铺 5×5（约 3 km 覆盖），1 km 视窗内约 2.4 m/texel；
  更深处仍是插值放大。

---

## 9. 待拍板（会影响后续所有实现，必须先定）

| # | 问题 | 选项 | 倾向 |
|---|---|---|---|
| **Q1** | 大地图是"球"还是"平面展开图"？ | (a) 球面为主、放大进平面 (b) 只有平面展开图（6 面×3 格） | (a)。"超大星球"的核心卖点就是能看见弧度，放弃球等于放弃设定。 |
| **Q2** | 底图运行时生成还是美术离线出图？ | (a) 运行时从基场采样 (b) 离线烘 PNG 进 Content (c) 两者并存，美术图优先 | (c)。数据驱动保证"地形改了地图就对"，美术图只在需要风格化时覆盖。 |
| **Q3** | 世界地图是否仍是"独立场景"（planet 文档 §4.2 原设想）？ | (a) UI 自绘 (b) 独立 3D 场景 | (a) 先做（理由见 §5.3 表）；3D 球留作入轨/过场。**这意味着要修订 `PLANET_10X_TERRAIN_DESIGN.md` §4.2 那一行**。 |
| **Q4** | 跨区标记（几万公里外的目标）在地图上怎么表达？ | (a) 贴边箭头 + 大圆距离 (b) 直接不显示 | (a)。`bPinToMapEdge` 字段本来就是这个语义，插件侧无需新增概念。 |

---

## 10. 风险

| # | 风险 | 应对 |
|---|---|---|
| R1 | `DrawTexturedTriangles` 无深度缓冲：轮廓附近三角形拉伸 | 背面剔除后凸球无重叠，不需要排序；球缘靠"背面顶点钳到球缘圆"消除楔形缺口（**不是**加密细分，见 §8.4） |
| R2 | 后台栅格化 + 主线程上传的线程纪律 | 与 §13.26 同一条：只允许一个 worker 算像素，`UploadData` 回主线程；禁止并发写纹理 |
| R3 | 插件新增字段破坏既有场景/存档 | 沿用 `GameplayTag` 的教训（旧文档 G16）：新字段一律可缺省，读取侧"无效则回退旧路径" |
| R4 | `Horizon.Planet` 是 **Release** DLL 引用（`Game.csproj:446`） | 新增投影 API 后必须重编 Release 并同步到 `Output/Windows` 与 Flax Tools 目录，否则客户端看到的是旧 API（本项目已多次踩） |
| R5 | 底图分辨率与"地图要好看"冲突 | L0 只求轮廓；观感靠海岸线描边 + 水墨调色，不靠堆像素。**山体阴影在 L0 只能覆盖山区**（平原坡度 p50=0.002），别指望它给整张图加层次 |
| R6 | 小地图 `NavigationRange` 上限 8000 cm（80 m）太近，"超大星球"感缺失 | 上限提到 50 km 量级，并在 >8 km 时切到"球面测地"分支（D5 的修法） |
| R7 | 视觉验收不可靠 | 优先用 §6.2 的数判据；截图只作辅助，且必须带"已知坐标地标"作参照 |

---

## 11. 与既有文档的差异（需要回写的两处）

1. **`PLANET_10X_TERRAIN_DESIGN.md` §4.2** 的"轨道/地图 = 独立缩放场景（1 单位 = 1 km）"应改为"UI 自绘球面（默认）+ 可选的独立 3D 场景（入轨/过场）"。理由见 §5.3。
2. **`NARRATIVE_PRO_MAP_NAVIGATION_DESIGN.md` §4.1.5 / §9 P4** 的"正交相机离屏烘焙瓦片"已在 P6 改为
   "按 cube face uv 采样栅格化（委托注入 P4 生成器）+ 旧相机路径回退"。理由见 J4，落地见 §8.7。

---

## 12. 一句话总结

**NarrativePro 的地图模块已经把"标记、域、层级、发现、传送"这些真正难的产品逻辑做完了；它唯一没做对的是"世界是一个平面"。**
下一步不是重写插件，而是在它下面垫一层 `PlanetMapCore`（投影）+ `PlanetMapAtlas`（底图），把它喂给现在的 `MapMarker` 体系；
插件侧只需长出两个字段（RegionId、ECEF）和一种新的瓦片边界（face + uv 矩形）。
