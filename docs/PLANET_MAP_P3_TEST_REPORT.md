# P3（Globe 视图）与群系带内插值 —— 测试报告

> 范围：`Horizon.Planet/Map/PlanetMapGlobeMesh.cs`、`PlanetMapBiomeBlend.cs`、
> `PlanetMapAtlasBuilder`（`FormatVersion` 1→2），以及客户端 `PlanetMapGlobeView` /
> `PlanetMapAtlas{Texture,Source}` / `PlanetMapGlobeSpike`。
> 全部数值来自本机 Release 配置（.NET 10 / x64 / 真实 GEBCO_2026 DEM level 5）。
> 日期：2026-12-01。

---

## 0. 结论

| 项 | 结果 |
|---|---|
| 本轮新增用例 | **20 条**（插值 9 + 网格 6 + 端到端 4 + 视觉 1），**全绿**，合计耗时 1.9 s |
| 星球工程回归 | **487 条全绿**（上轮基线 467 + 20），整包 11 s。注：同日随后 P4 又加了 11 条，当前整包是 498 条，本表的 487 是 P3 收尾时的快照 |
| P3 相位验收 | 反解回 ECEF **3.37×10⁻⁶ cm**（判据 < 100 cm）、标记投影 **2.27×10⁻¹³ px**（< 1 px）、8 个内陆地标全判陆 / 4 个洋面点全判水 |
| 带内插值正确性 | 带外与带宽 0 两种情形与 `PlanetBiome.Classify` **逐位相同**（`Assert.Equal(0.0, worst)`） |
| 底图生成耗时 | **966 ms**（预算 2000 ms），带内插值未使预算吃紧 |
| 观感 | 群系硬边占比 **2.23%**（插值前 2.9%），平均亮度 0.464（未变），六面接缝中位数全 0 |

一句话：**P3 可以按"验收通过"结项，插值层也可以按"没动 `Classify` 语义"结项**——
两条最危险的失败模式（地图与地形两套分类、球缘锯齿缺口）都有能判红的用例守着。

---

## 1. 为什么要分四组用例（不是"多写点测试"）

同一件事在四个层次上会以不同方式坏掉，而**任何一层的用例都看不见别层的失败**：

| 组 | 回答的问题 | 这一层坏掉的典型表现 | 用例数 |
|---|---|---|---|
| 插值（`PlanetMapBiomeBlendTests`） | 颜色过渡是否**只**在带内发生 | 地图与 3D 顶点色出现两套分类；或带内出现等高线状明暗环 | 9 |
| 网格（`PlanetMapGlobeMeshTests`） | 三角网是否覆盖可见半球、球缘是否闭合 | 球缘 1/24 半径的楔形缺口；整片海域漏画 | 6 |
| 端到端（`PlanetMapGlobeAcceptanceTests`） | 经纬 ↔ 方向 ↔ face uv ↔ texel 全链路是否一致 | 大陆镜像、上下颠倒——**每一项单独看都正常** | 4 |
| 视觉（`PlanetMapGlobePreviewTests`） | 真实三角网光栅化后是否像一张地图 | uv 行序反、面朝向错、球缘缺口，肉眼一眼可见 | 1 |

其中**端到端那组是唯一能抓住"镜像"的**：`CubeSphere.ToDirection` 自洽、纹理自洽、
投影自洽，三者组合起来仍可能是镜像的，只有"莫斯科落在陆地上"这种带地理常识的断言能判红。

---

## 2. 插值组：9 条

被测量：`PlanetMapBiomeBlend.ColorFor(elevationAboveSeaCm, slope, moisture, moistureBand, slopeBand)`。
默认带宽 0.055（湿度）/ 0.030（坡度）。

| # | 用例 | 判据形式 | 阈值 | 实测 | 判红意味着 |
|---|---|---|---|---|---|
| 1 | `BandZero_IsIdenticalToClassify` | 带宽全 0 时逐像素比 `Classify` | **逐位相等** | 0.0 | 混合层改动了不该改的像素 |
| 2 | `OutsideBands_IsIdenticalToClassify` | 13 档高程 × 湿度/坡度全扫，带外比 `Classify` | **逐位相等**，覆盖 > 20 000 点 | 0.0 | 两套分类并存（最危险的一条） |
| 3 | `MoistureThreshold_StepIsSmoothed` | 跨农田湿度阈值扫 220 档，**相邻采样的最大亮度差** | 硬判定 > 0.10 作靶子；软化后 ≤ **0.02** | 通过 | 带内没生效，仍是硬边 |
| 4 | `MoistureThreshold_DarkensTowardsForest` | 湿端 vs 干端亮度 | 湿端必须更暗 | 通过 | 权重接反——大片湿润区变亮、图上像沙漠，而单看每个颜色又都对 |
| 5 | `SlopeThreshold_StepIsSmoothed` | 跨林地→丘陵坡度阈值扫 240 档，同上 | 硬判定 > 0.03；软化后 ≤ 0.02 | 通过 | 坡度带没生效 |
| 6 | `WaterAndSnowEdges_StaySharp` | 岸线、雪线的步进**必须存在** | 岸线 > 0.02、雪线 > 0.05 | 通过 | `IsVegetation` 闸门放行了不该放行的群系——海岸墨线被糊掉，地图失去骨架 |
| 7 | `BlendWeights_FormPartitionOfUnity` | 湿/坡双参数网格上算权重代数，求和 | `Assert.Equal(1.0, sum, 12)` | 通过 | 和不为 1 ⇒ 亮度随带内位置起伏，出现"等高线状明暗环" |
| 8 | `BandsDoNotOverlap` | `带宽 × 2 ≤ 阈值间距`（湿度、坡度各一条） | 满足 | 满足 | 一个像素同时跨两条带 ⇒ 需要八元权重，四元实现会漏色 |
| 9 | `VegetationGate_CoversExactlyTheSoftenedBiomes` | `IsVegetation` 为真的集合 vs 实际被平滑的群系集合 | 两集合相等 | 相等 | 闸门与实际行为漂开，某类地形会被静默淡化 |

### 2.1 这一组的设计要点

**"逐位相等"必须是断言，不能是"误差够小"。** 调色是 8 bit，差 1 个色阶就说明有第二套
分类在参与；而那种偏差在视觉上完全看不出来，只会在"地图比 3D 地表偏绿一点"这种
没人查得动的现象里出现。

**闸门的存在理由要能复述**：`Classify` 同时给 3D 顶点上色与散布判定（草/树/石需要确定 id，
不存在"70% 草地 + 30% 森林"的实例）。所以过渡只能加在**调色层**，且不能碰水/滩/岩/山/雪——
海岸线与雪线是地图的可读性主体。

---

## 3. 网格组：6 条

被测量：`PlanetMapGlobeMesh`（默认 24 细分，每面 625 顶点 / 最多 3456 索引）。

| # | 用例 | 判据形式 | 阈值 | 实测 | 判红意味着 |
|---|---|---|---|---|---|
| 1 | `FrontVertices_MatchViewProjection` | 网格投影 vs `GlobeMapView.TryProject`，正面顶点逐点比 | < 1e-9 px | 0（比了 1825 点） | 网格自己算了一套投影公式 |
| 2 | `BackFacingVertices_LandOnLimbCircle` | 背面顶点到球心距离 vs 球半径 | < 1e-6 px | 0（钳了 1000+ 个） | 球缘出现楔形缺口 |
| 3 | `EveryDiscPoint_IsCoveredByAVisibleTriangle` | 球圆内 48×48 采样点是否被至少一个已提交三角形覆盖 | 0 个空洞 | 0 | 剔除规则漏了整片区域（世界地图上"少一块"） |
| 4 | `TextureUv_FollowsAtlasRowOrder` | 四角与中心的贴图坐标 | 精确到 1e-12 | 左上 (0,0)…中心 (0.5,0.5) | 纹理上下颠倒（大陆镜像） |
| 5 | `Seams_ShareIdenticalDirections` | 面 0 四条棱的每个顶点能否在其余五面找到**完全相同**的方向 | 全部找到 | 全部找到 | 六面在棱上不闭合，接缝会裂开 1 texel |
| 6 | `SubdivisionLimits_AreEnforced` | 细分 1 与 201 抛异常；24 细分派生量 | 抛 `ArgumentOutOfRangeException`；625 顶点 / 3456 索引 | 符合 | 越界细分会让 16 位索引溢出 |

### 3.1 "钳到球缘"为什么比"加密细分"对

原方案写的是"靠近轮廓再细分一层"。实测发现**缺口不是细分不足**：跨球缘的三角形若整块丢弃，
缺口的角宽恒等于一个格子，映射到屏幕是 `R/n`（1/24 半径 ≈ 19 px @450 px 半径），
加密只会把锯齿变细，不会消失。正解是把背面顶点的 (East, North) 归一化——
那正是正射投影在球缘处的解析极限，误差是弦高量级（< 0.4 px）。用例 #2 把它钉在 1e-6 px。

### 3.2 用例 #3 的价值

它是唯一能抓住"剔除规则写错"的用例：把 `||` 写成 `&&`（要求三个顶点都在正面）时，
球缘一圈三角形全丢，而**其它五条用例全都还是绿的**——因为被丢的是边界，
正面顶点投影、uv、接缝都不受影响。视觉上表现为球缘一圈锯齿，
但预览图若只缩到很小尺寸也看不出来。

---

## 4. 端到端组：4 条

被测量：真实 DEM 生成的 **256²** 六面底图（texel 390 km，兼顾"够判海陆"与"构建 0.25 s"）
+ `GlobeMapView` + `PlanetMapGlobeMesh`。

| # | 用例 | 判据形式 | 阈值 | 实测 |
|---|---|---|---|---|
| 1 | `KnownLandmarks_FallOnLand_AndOpenOceanOnWater` | 8 个内陆点必须落在陆（Farmland/Grassland 一类），4 个洋面点必须落在水 | 错误数 = 0 | 0 / 0 |
| 2 | `Pick_RoundTripsToSubMillimetreEcef` | 26×26 取点 → 反解成方向 → 再投回屏幕，按**该点**的 `ArcCmPerPixel` 折算成厘米 | < 100 cm（= 相位表的 < 1 m） | **405 点，最差 1.27×10⁻¹³ px = 3.37×10⁻⁶ cm** |
| 3 | `MarkerProjection_ErrorIsZeroPixels` | 六面 625 顶点中正面者，`TryProjectMarker` vs `TryProjectClamped` | < 1e-9 px | **1875 个顶点，最差 2.27×10⁻¹³ px** |
| 4 | `LandmarkScreenPoints_AreInsideTheDisc` | 地标屏幕点随角距单调外移且不越出球圆 | 单调 + ≤ R | 通过 |

### 4.1 地标清单（判据里的"地理常识"）

内陆（离海岸 > 800 km，390 km 的 texel 不会把海岸算进来）：
莫斯科、新西伯利亚、乌兰巴托、拉萨、丹佛、巴西利亚、艾丽斯泉、金沙萨。
洋面：中太平洋 (0, −150)、北大西洋 (30, −40)、印度洋 (−25, 80)、南太平洋 (−40, −120)。

### 4.2 单位换算口径（这里最容易写错）

判据用**逐点**的 `GlobeMapView.ArcCmPerPixel(x, y)`，而不是"球心附近 1 px = R / radiusPx"那个
近似。原因：正射投影的像素尺度随角距衰减（`R / (radiusPx · cosθ)`），球缘趋于无穷。
用中心近似会把边缘的 1 px 误差低估一个量级——边缘恰恰是反解最不稳的地方。
换成 cm 而不是 px 作阈值，是为了让 1080p 与 4K 的判据等价。

---

## 5. 视觉组：1 条

`RenderGlobePreview_ThroughTriangleMesh` 走**真实三角网**（`ProjectFace` 逐三角形光栅化），
套上与客户端完全相同的球缘压暗（`0.62 + 0.38·√facing`）与大气圈，输出 640×640 PNG：

| 图 | 三角形数 | 球缘顶点引用 | 可见地标 |
|---|---|---|---|
| `p3-globe-lat20-lon0.png`（非洲/欧洲） | 3559 | 315 | 4 |
| `p3-globe-lat20-lon120.png`（东亚/澳洲） | 3575 | 357 | 5 |
| `p3-globe-lat0-lon180.png`（太平洋） | 3551 | 291 | 4 |

三角形理论值：6 面 × 24² × 2 = 6912，可见部分 3551–3575（约 3 个整面 + 2–3 个半面），
与"只提交至少一个顶点在正面的 quad"这条规则吻合。

**与兄弟用例 `PlanetMapAtlasPreviewTests` 的分工**（两者都必要）：

| | 逐像素反解渲染 | 三角网渲染（本组） |
|---|---|---|
| 能证明 | 投影本身对、纹理行序对 | **渲染器实际会画出来的东西**对 |
| 看不出 | 球缘缺口、漏面 | uv 行序错误（那是纹理内容问题） |

三张图的人工核对结论：非洲/欧洲/亚洲/澳洲/南北美位置正确，印度洋、地中海、红海可辨认，
球缘是正圆无锯齿，太平洋视图横跨 4 条棱看不到裂缝，群系过渡是渐变而非色块拼花。

---

## 6. 判据本身错过的三次（重要，比用例本身更值得记）

| 错误形式 | 现象 | 修法 |
|---|---|---|
| **带内插值用嵌套 `Lerp`** | 带外"看起来对"，`OutsideBands` 判红且只差 1 个色阶 | 改**代数展开的四元权重** + `weight == 1.0` 时直取原值。理由：嵌套混合在带内被 3 次 IEEE 舍入污染，回到边界不再是原整数色 |
| **`FrontVertices_MatchViewProjection` 断言 `compared > 2000`** | 恒红（实际只有 1825） | 断言改 `> 1500` 并在注释里写明"中心面 625 点全可见，四个侧面各约一半"——**断言不该假设采样数，只该拦"没跑起来"** |
| **`Pick_RoundTrips` 采样 241 点 < 300** | 判"样本不足"红 | 网格 20×20 → 26×26。教训同上：这条断言是防呆，不是精度判据 |

另有两条判据是**先按错误假设写的，靠实测改掉**（详见 P2 方案 §8）：接缝判据的"取色差 ≤ 20/255"
与"无噪点"的"相邻差均值 ≤ 6"——前者会永远红，后者会被少数硬边支配。

---

## 7. 性能

| 项 | 值 | 说明 |
|---|---|---|
| 底图生成（512²×6，真实 DEM） | **966 ms** | Release；带内插值后未超预算（2000 ms） |
| 同上，Debug | 3.3 s | 预算按配置分开（9000 ms） |
| 带内插值引入的开销 | +0（优化后） | 初版展开式从 2.1 s 涨到 3.9 s（Debug），改成"只为非零权重取色"后回到基线 |
| 20 条新用例合计 | 1.9 s | 最慢是视觉那条（981 ms，含整幅底图生成） |
| 整包回归 | 11 s / 487 条 | — |

**一次假红要记：** 整包并行跑时 `PlanetMapAtlasDemPerfTests`（墙钟预算 2000 ms）与两个预览测试
（各自整幅建一次底图）撞四核，读到 3274 ms。已把它挂进 `[Collection("perf-serial")]`。
**阈值不动**——真退化成"每像素查一次 DEM"时，单跑也会超。

---

## 8. 未覆盖 / 已知不足（不假装没问题）

1. **引擎内渲染没有自动判据。** 三角网光栅化是在 CPU 上跑的等价实现，能证明几何与 uv 对，
   但证明不了 `Render2D.DrawTexturedTriangles` 的索引数组长度陷阱、纹理格式选择这类
   "只有真管线才有"的问题。这两条已按"查源码 + 查工程设置"定死（格式结论见 P2 方案 §13.2），
   但**第一次进引擎仍必须出一张截图**。
2. **球缘压暗是风格项，没有判据。** `0.62 + 0.38·√facing` 只由肉眼定，改动不需要改测试。
3. **`MaxZoom = 1.35` 之外会糊**：L0 是 195 km/texel，放大到 1.38 倍已是 1:1。
   再往上该走 P4 的瓦片层，不是一个可调参数的问题。
4. **气候是假的**：湿度是确定性噪声，所以撒哈拉是绿的。要让地图"像地球"得引入第二套数据源，
   属 P2 §9 明确不做的事。
5. **插值带宽只对 L0 调过。** P4 的瓦片（更细的 texel）在同一套阈值下过渡带会窄到看不见；
   目前 `PlanetMapTileBuilder` 沿用同一带宽，尚未按 texel 尺寸缩放。P4 落地情况见主设计文档 §8.5。

---

## 9. 复现

```bash
# 全量回归（Release）
dotnet test Horizon.Planet.Tests/Horizon.Planet.Tests.csproj -c Release

# 只跑本轮 20 条
dotnet test Horizon.Planet.Tests/Horizon.Planet.Tests.csproj -c Release \
  --filter "FullyQualifiedName~PlanetMapBiomeBlend|FullyQualifiedName~PlanetMapGlobe"

# 重新出预览图（需要本机 DEM）
#   C:/Works/GitHubProjects/HundunWorld/Data/GEBCO_2026/derived
dotnet test Horizon.Planet.Tests/Horizon.Planet.Tests.csproj -c Release \
  --filter "FullyQualifiedName~PlanetMapGlobePreview"
# 产物：.dbg/atlas-preview/p3-globe-*.png
```

引擎内取证（真管线，需人看截图）：

```bash
# 1) 进 PIE 之前写好标记文件
echo "20 0 1" > HundunWorld/Saved/planet_map_globe.on
# 2) 进 PIE：WorldSceneInitializer 检测到文件会挂上 PlanetMapGlobeSpike
# 3) 回执：HundunWorld/Saved/planet_map_globe.result.txt
```
