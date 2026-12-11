# P2 方案：L0 六面 512² 常驻底图

> 上游：`docs/PLANET_MAP_WORLDMAP_MINIMAP_DESIGN.md`（§7 底图纹理、§8 相位表）
> 前置：P1 `PlanetMapCore` 已落地（`Horizon.Planet/Map/`，五条判据 37 条测试全绿）
> **状态：已实现**（`Horizon.Planet/Map/PlanetMapAtlas*.cs` + `Dem/DemLevelHeightSource.cs`）。
> 方案里被实测推翻的三处见 §12，本文正文保留原判断并就地标注"实测"。

---

## 0. 一句话结论

6 面 512² 用**单点双线性**从 DEM 最粗级采样（不是 box average），CPU 逐像素着色，
产出 6 张独立 RGBA8 纹理（不是 512×3072 atlas，理由见 §5）；生成按行分片、可中断、可取消。

**实测耗时：Release 0.58–0.73 s、Debug 2.1–3.8 s**（512²×6 = 157 万像素，真实 GEBCO）。
Debug 慢 5 倍是关掉内联与边界检查的正常代价，不是算法问题。

---

## 1. 分辨率：先把数字钉死（修正主文档 §7.1）

| 量 | 值 | 算法 |
|---|---|---|
| L0 texel 宽度（面中心行） | **195.4 km** | `π/2 × R / 512 = 1.0007e10 / 512` |
| 全球视图屏幕像素（球直径 900 px） | **141.6 km/px** | `R / 450` |
| 比值 | **1.38×** | texel 比屏幕像素粗 1.38 倍 |
| L1 texel（256²/瓦片） | 97.7 km | 是屏幕像素的 0.69 倍（过采样） |

**主文档 §7.1 写的"每 face 约 7.8 km/px"是错的**（差 25 倍，按地球半径算出来的）。真实值是
195 km/px。后果不是致命的，但要说清：全球视图下 L0 会被放大 1.38 倍，**略糊**；要 1:1 需要
每面 704²。所以：

- `512²` = 默认档（成本基准）
- `768²` = 质量档（texel 130 km，1:1；成本 ×2.25）
- 两者共用同一份代码，只有 `FacePixels` 一个参数不同

---

## 2. 采样：不需要 box average（修正主文档 §7.2）

主文档说"L0/L1 用 `DemBoxAverageSource` 的 k×k 面积均值防摩尔纹"。**L0 不需要**，理由是数量级：

| 量 | 值 |
|---|---|
| DEM 最粗级（level 5）格宽 | 0.1333° ≈ **148 km** |
| L0 texel | **195 km** |
| DEM level 5 全量格数 | 2700 × 1350 = **3.65 M** |
| L0 全量像素 | 6 × 512² = **1.57 M** |

底图比 DEM 最粗级**还稀**（1.57 M < 3.65 M），每个 texel 已经覆盖 1.3 个 DEM 格——单点双线性
本身就等价于面积平均。再套 k×k 只会把成本乘 k²，且对 195 km 的 texel 没有任何可见收益。

`DemBoxAverageSource` 留给 L1–L4（P4）：那些层 texel 会细到 6 km 甚至 780 m，那时确实需要它。

**这条必须写进代码注释**，否则下一个人会"按文档补上 box average"，白付 4–16 倍成本。

---

## 3. 成本预算（每像素分解）

| 步骤 | 估时 | 备注 |
|---|---|---|
| uv → 方向（`ToDirection`） | 15 ns | 3 乘加 + normalize |
| 方向 → 经纬（`LatLonFromDirection`） | 40 ns | asin + atan2 |
| DEM 采样（块命中，双线性） | 150 ns | `DemGrid.SampleElevationCmAt(5, lat, lon)` |
| 湿度（**1 个八度**） | 120 ns | 主文档的 3 个八度在 195 km/px 下后两个纯噪声 |
| 坡度（相邻 texel 差分） | 5 ns | 摊销 |
| `Classify` + `ColorFor` | 30 ns | 纯算术 |
| 写 RGBA + 山影 + 海岸描边 | 20 ns | |
| **合计** | **≈ 380 ns/px** | |

- 单面 512² = 262,144 px ≈ **100 ms**
- 全量 6 面 ≈ **0.6 s**（理想）；实测留 2–3 倍余量 → **0.6–1.6 s**
- 按行分片：一行 512 px ≈ 0.2 ms，`Step(pixelBudget)` 粒度天然合适

### 关键风险：**不是块缓存大小，而是走错了采样路径**（实测推翻原判断）

原方案担心 `DemGrid` 默认 `maxCachedBlocks = 32` 导致块缓存抖动。**实测 63 秒，但原因不是这个。**

真实原因：整面栅格化用的是 `SampleElevationCmAt`，而那是给"每块 patch 采 1.6 万点"设计的
**片读路径**——每调用一次就 `Seek` 两行、`Read` 两次、分配两个数组。而 DEM 文件流是以
`FileOptions.RandomAccess` 打开的，Windows 上这个标志会**关掉预读**，于是每次读都是一次真实访问。

157 万次采样 × 40 µs = 63 s。

**正确做法：整幅读进内存。** `DemGrid.LoadLevelRaster(level)` + `SampleElevationCmFromRaster()`
（level 5 = 2700×1350 int16 = **7.0 MB**），采样变成纯内存双线性，**63 s → 0.19 s**
（Release 全量 0.73 s 里剩下的部分是湿度噪声与着色）。

构造期护栏：`PlanetMapAtlasBuilder` 若收到裸 `DemGrid` 直接抛异常并指向
`DemLevelHeightSource.Load(grid, level)`——这个坑值得用异常堵，不值得用文档提醒。

---

## 4. 线程模型

```
[后台线程池]  face 0 ─┐
              face 1 ─┤  6 个独立任务，各产出一块 byte[512*512*4]
              ...     ─┘
[主线程]  每帧：检查 Task 完成 → 取回 1 面 → 转 Color32[] → UploadData(copyData:true)
```

**为什么后台算 + 主线程上传，而不是主线程分帧算：**

- 主线程分帧要保证"每帧 < 8 ms"，那么 1.57 M px 至少摊 60 帧（1 s @60fps），加载期间地图是
  **部分可用**状态，UI 要处理"有的面有、有的面没有"，复杂度高且体验差。
- 后台算则是"整块就绪才换图"，UI 只有"旧图 / 新图"两态，实现简单、观感干净。
- 唯一代价是纹理上传峰值：`TextureData.SetPixels` 要 `Color32[]`，每面 262,144 个 = 1 MB 拷贝，
  `< 2 ms`；`UploadData(copyData: true)` 是异步入队，主线程只等提交。

> ⚠️ `UploadData` 文档明确写：不 copy 时"data 必须在接下来几帧内保持有效"。
> 我们用 `copyData: true`，否则复用缓冲会撕裂（GPU 异步任务延迟）。

---

## 5. 纹理与上传（Flax 1.13 API 已逐条核验）

```csharp
// 1) 一次性建纹理（6 面竖排在 512 × 3072）
var desc = new GPUTextureDescription
{
    Width  = 512,
    Height = 512 * 6,
    Format = PixelFormat.R8G8B8A8,
    MipLevels = 1,          // 地图不需要 mip：全球视图下 L0 本来就是"最粗一级"
};
var texture = new GPUTexture();
texture.Init(ref desc);      // 或 Resize(512, 3072, PixelFormat.R8G8B8A8)

// 2) 每面一次上传（TextureData 是"CPU 侧容器"，GPUTexture 是 GPU 侧）
var data = new TextureData();
data.Init(PixelFormat.R8G8B8A8, 512, 512, 1, 1, 1);
data.SetPixels(color32PerFace, 0, 0);   // 每面 262,144 个 Color32
texture.UploadData(data, copyData: true);
```

**注意两点：**

1. `PixelFormat.R8G8B8A8` 配 `Color32`（字段顺序 R,G,B,A）——**不要用 B8G8R8A8**，
   否则整张图红蓝互换，而"看起来像一张地图"会让人以为只是配色不对。
2. 但 atlas 是 512×3072、单面是 512×512：`TextureData` 必须按**整张**尺寸 Init，
   然后 `SetPixels(allPixels, 0, 0)` 一次传 1.57 M 个。按面上传需要 `TextureData.Init(512,3072)`
   再定位写入——`SetPixels` 没有 offset 参数，所以**要么整张传、要么改用 6 张独立纹理**。

   **决策：用 6 张独立纹理。** 理由：① 按面增量上传（P4 的 L1 也是按面/按块）；
   ② 单面失败不影响其他面；③ 6 张 512² 的绑定开销可以忽略（P3 每帧最多画 6 次）。
   若之后要合成 atlas，也只是把 6 段拼进一个数组，接口不变。

---

## 6. 着色口径

### 6.1 颜色来源（唯一口径）

只用 `PlanetBiomePalette.ColorFor(biome, slope, elevationAboveSea, moisture)`，
不另写调色。季节性版本 `ColorForSeasonal` **不用**——季节每 30 天变一次，
底图跟着失效一次不值当（P2 的缓存键会因此变得几乎不可用）。

### 6.2 线性色 → 显示色（必须做，否则整张图是黑的）

`PlanetBiomePalette` 给的是**线性空间**的暗色（0.02–0.3），因为原本要进 3D 光照。
地图底图没有光照，直接写进 8bit 会得到一片近黑。

```
display = pow(clamp01(linear * MapDisplayExposure), 1 / 2.2)
MapDisplayExposure = 2.6     // 草原 0.115,0.215,0.060 → 0.299,0.559,0.156 → sRGB 0.58,0.77,0.43
```

这个常量是"地图的曝光"，与 3D 的光照参数**无关**，改动它就是改地图观感，
因此要进缓存键（`DisplayExposureQ`，定点千分比）。

### 6.3 山体阴影（浮雕）——**原判断是量级错误**

原方案写"195 km/px 的梯度正好是大陆尺度起伏，做浮雕观感很好"。**实测不成立。**

用 level 5 的真实 DEM 统计陆地相邻格坡度（无量纲）：

| 分位 | 坡度 | ×6 后的亮度差 |
|---|---|---|
| p50 | **0.002** | 0.3% |
| p90 | **0.013** | 1% |
| p99 | **0.040** | 3% |

195 km/texel 下地形本来就是平的（6 km 落差铺在 195 km 上是 3% 坡）。要看见浮雕必须夸张
**60 倍**：p90 地形才到 0.80…1.11（±13%）。所以：

- `DefaultReliefExaggeration = 60`（定点 60000），**且只对 L0 成立**——L1 的 texel 细 4 倍、
  坡度大一个量级，同一个系数会直接饱和。它进缓存键，就是允许每个 LOD 各自取值。
- 平原仍然没有阴影，这是对的：平原本来就该是平的。
- 光向 `L = normalize(−0.62, +0.55, +0.56)`，**y 必须为正**：图像第 0 行在 v=+1（北在上），
  写成负号会得到反相浮雕（山脊像沟谷），而这种错误"看着也挺像地图"。

公式本身不变（法线点乘 + 环境项 + 夹紧）：

```
gx = slopeU × 60,  gy = slopeV × 60
n  = normalize(−gx, −gy, 1)
shade = clamp(0.80 + 0.32 × dot(n, L), 0.66, 1.18)
```

### 6.4 海岸线描边

"水墨地图"的骨架，不能省。判据：4 邻域里 `h` 有正有负 ⇒ 这个 texel 骑在海岸上。

```
if (isCoast) rgb *= 0.52;      // 压深，不是纯黑：纯黑会把海岸线变成锯齿
```

在 195 km/px 下海岸线天然只有 1 px 宽，正好是墨线，不需要额外线宽控制。

---

## 7. API 骨架与文件清单

### 7.1 库侧（`Horizon.Planet`，零引擎依赖，可单测）——已落地

实际是六个文件（方案说三个，实施时多出三个，理由随后）：

| 文件 | 内容 |
|---|---|
| `Map/PlanetMapAtlasLayout.cs` | texel ↔ uv ↔ 贴图坐标的**唯一口径** + 双线性采样 |
| `Map/PlanetMapAtlasIdentity.cs` | 缓存键（8 个字段 + 稳定哈希 + 可读 cache key） |
| `Map/PlanetMapAtlasPalette.cs` | 曝光 / 浮雕 / 海岸三个常量 + 4096 项显示 LUT |
| `Map/PlanetMapAtlasBuilder.cs` | 生成器（按行分片、可中断） |
| `Map/PlanetMapAtlasChecks.cs` | A3–A8 的测度与判定（判据进库，不只写在测试里） |
| `Dem/DemLevelHeightSource.cs` | 把某一级 DEM 整幅读进内存当高度源（§3） |

```csharp
public readonly struct MapAtlasIdentity : IEquatable<MapAtlasIdentity>
{
    public MapAtlasIdentity(int formatVersion, long demContentSeed, uint terrainVersion,
                            int biomeVersion, int paletteVersion, int facePixels,
                            int displayExposureQ, int reliefExaggerationQ);
    public static MapAtlasIdentity Create(long demContentSeed, uint terrainVersion,
        int facePixels = 512, int displayExposureQ = 2600, int reliefExaggerationQ = 60000);
    public ulong StableHash { get; }        // 缓存文件名用（string.GetHashCode 每进程变，不能用）
    public string ToCacheKey();
}

public sealed class PlanetMapAtlasBuilder
{
    public PlanetMapAtlasBuilder(IHeightSource heights, MapAtlasIdentity identity,
                                 long radiusCm = PlanetConstants.PlanetRadiusCm);
    public void Begin();
    public bool Step(int pixelBudget);      // true = 六面完成
    public void BuildAll();
    public ReadOnlySpan<byte> FaceRgba(int face);     // 未完成返回空
    public ReadOnlySpan<byte> FaceBiomes(int face);   // 群系编号，P5 的滤镜/查询要用
    public byte[] CopyAllRgba();            // 六面连续，磁盘缓存与整体判据用
    public bool IsComplete { get; }
    public double Progress { get; }
}
```

**三个计划外的文件为什么必须有：**

1. **`PlanetMapAtlasLayout`**：生成器（P2）与渲染器（P3）是两个作者、两个工程，只靠"约定"连接。
   约定写在哪一方都会漂——生成的把第 0 行当 `v=+1`、渲染的当 `v=−1`，单看任何一面都正常，
   拼到球上才是整块镜像。把 texel↔uv↔贴图坐标全部收进一个文件，两边都只能调这里。
2. **`PlanetMapAtlasChecks`**：判据要在三个地方用——单测、客户端启动自检、调参对账。
   只写在测试里，调参时还得抄一遍，抄的那份一定漂开。
3. **`DemLevelHeightSource`**：见 §3。没有它，这条路根本跑不进预算。

**与方案的一处刻意偏离：**方案里构造器要传 `DeterministicValueNoise`。改成**从 identity 推导种子**——
否则两个不同噪声种子会得到同一个缓存键，命中一张"别人的"底图，而这类错误只会表现成
"地图和地形对不上"，没人查得出来。

### 7.2 客户端侧（`HundunWorld/Source/Game/Map/`）——已落地

| 文件 | 内容 |
|---|---|
| `PlanetMapAtlasTexture.cs` | 6 张 `GPUTexture` + 上传 + `Dispose` |
| `PlanetMapAtlasSource.cs` | 找 DEM → 后台生成 → 主线程每帧上传一面（原计划的 `...Service`，实际把"服务"缩成"源"：缓存读写还没做，见 §9） |

```csharp
public sealed class PlanetMapAtlasTexture : IDisposable
{
    public bool IsReady { get; }
    public GPUTexture Face(int index);
    public void UploadFace(int face, ReadOnlySpan<byte> rgba8);
}
```

**放客户端而不是库里的原因**：`GPUTexture` 是 Flax 类型，`Horizon.Planet` 不引用 FlaxEngine
（服务端也要用它算坐标）。生成逻辑与上传拆开，两边都能单测/独立验证。

---

## 8. 验收判据（每条都必须能判红）——实测值

| # | 判据 | 形式 | 阈值 | 实测 |
|---|---|---|---|---|
| A1 | 确定性 | 同输入两次生成，`byte[]` 逐字节相同 | 完全相同 | 相同 |
| A1b | 分片不变性 | `Step(37)` 逐片推进 vs `BuildAll()` | 字节相同 | 相同 |
| A2 | 地形生效 | 高程 ×1.10 / ×1.50 后重生成 | >0.2% / >5% 像素变化 | 1.82% / 8.20% |
| A3 | 海陆比例 | 面积加权海面占比 vs 球面均匀采样 | 差 <1 pp | **0.000 pp** |
| A3b | 雅可比 | 六面面积权重之和 / 4π（n=256） | 1±0.001 | **1.000004** |
| A4 | 面间接缝 | **按面取中位数**，比较最差面与面内中位 | ≤ max(10, 2×面内) | 六面全 0，p95 = 3 |
| A5 | 平均亮度 | 六面 RGB 均值 | 0.18–0.55 | 0.464（真实 DEM） |
| A5b | 曝光单调 | 曝光 1.0/2.6/4.0 的亮度 | 严格递增 | 0.321→0.495→0.602 |
| A6 | 生成耗时 | 512²×6，真实 DEM | Release <2000 ms | **581–734 ms**（Debug 2078 ms）|
| A8 | 无椒盐噪点 | **硬边占比**（通道差 >24/255） | ≤0.10 | 2.9%（真实 DEM）、2.4%（解析地形）|
| — | 海岸墨线 | 海岸 texel 占比 >0 | >0.5% | 2.5–3.3% |
| — | LUT 精度 | LUT vs 精确 gamma | ≤1/255 | 1/255 |

**两条判据在实施中被重写，原因是原形式根本判不出来：**

- **A4 原形式**（"同一球面方向在两面的取色差 ≤20/255"）**会永远红**：接缝两侧的 texel 本来就是
  相邻的两个点，颜色差天然等于一个 texel 的梯度，海岸上就有 100/255。改成"最差面的接缝中位数
  与面内相邻差中位数同量级"后，正常底图是 0/255，把一个面上下颠倒后是 70/255——判别力清楚。
  另外**必须按面分组**：12 条棱混在一起取中位数时，单面翻转只污染它的 4 条棱，全局中位数被
  其余 5 个正常面稀释到 1/255，判据完全瞎了。
- **A8 原形式**（"相邻 texel 平均差 ≤6"）**既会误红也抓不住要害**：底图颜色是分带的，中位数实测是
  **0**（大片同色），少数群系边界是硬跳变（p99 = 59），均值被那一小撮支配。改成"硬边占比"后，
  正常底图 2.4–2.9%，而湿度用错八度时会接近 100%。

**测量方式本身也踩过一个坑（值得记）：**接缝采样最初用 `CubeSphere.FaceOf(棱上的方向)` 定对端面。
极面棱上 `|y|` 与 `|z|` 相等，`FaceOf` 的并列判定会返回**对跖面**——于是拿球面另一头来比。
改成"沿法向外探 0.02 再判面"才对。这类错误的表现是判据随机红/绿，最难查。

---

## 9. 明确不做的事

| 不做 | 理由 | 归到 |
|---|---|---|
| L1–L4 瓦片 | 需要 quadtree + 磁盘缓存 + 流送，是 P4 的全部内容 | P4 |
| 季节配色 | 30 天失效一次，缓存命中率归零 | 之后说 |
| 水面波纹/法线/高光 | 地图不是 3D，195 km/px 下这些是不可见的噪声 | 不做 |
| 城市/道路/地名 | 需要另一套数据源（当前只有 GEBCO 高程） | 待定 |
| 迷雾 | 是"已探索区域"状态，与底图无关 | P5 |

---

## 10. 风险与降级

| # | 风险 | 触发迹象 | 处理 |
|---|---|---|---|
| R1 | DEM 块缓存抖动 | 生成耗时 > 10 s，且 CPU 时间远大于墙钟 | `maxCachedBlocks ≥ 96`；构造时断言 |
| R2 | 曝光与 3D 观感不一致 | 地图偏亮/偏暗，但 3D 正常 | 曝光常量独立，按 A5 判据调 |
| R3 | 极面 texel 冗余 | face 4/5 极区像素在球面上覆盖面积→0 | 可接受（6 面均分是 cube-sphere 的固有代价）；不做非均匀采样 |
| R4 | 低端机 1.6 s 太慢 | A6 判红 | 降到 256²/面（0.15 s），观感损失可接受 |
| R5 | 缓存文件损坏 | 读回 CRC 不符 | 沿用 `PlanetPatchCache` 的头结构 + `Crc32`，坏文件删掉重算 |

---

## 11. 实现顺序（落地时照这个走）

1. `PlanetMapAtlasPalette`（曝光/山影/海岸，纯函数）→ 单测 A5
2. `PlanetMapAtlasBuilder` pass1+pass2（先跑通 64² 小尺寸）→ 单测 A1/A3
3. 扩到 512²，测 A2/A6
4. `PlanetMapAtlasTexture`（Flax 上传）→ 目视 + A7
5. 接缝修正 → A4
6. 磁盘缓存 → 冷/热启动各测一次

---

## 12. 实施记录：与方案的三处冲突（都已按实测改掉）

### 12.1 DEM 采样：63 s → 0.19 s（见 §3 改写）

不是块缓存，是 `RandomAccess` 关掉预读 + 每点两次 seek。整幅栅格是唯一解。

### 12.2 浮雕：原判断差一个量级（见 §6.3 改写）

195 km/texel 的真实坡度中位数是 **0.002**。×6 的亮度差是 0.3%，肉眼不存在的。
改成 ×60，且明确它只对 L0 成立、进缓存键。

### 12.3 湿度：不能用近景那三个八度（见 §6 波长说明）

原方案说"1 个八度"。实测连 1 个 2.2 km 的八度都不行——195 km/texel 下全部低于奈奎斯特。
底图需要**自己的**尺度：6000 km + 2200 km 两个八度。

只有低频一个八度时，quintic 值噪声的等值面是圆角方块，球面上看是"三叶草"迷彩；
补 2200 km 次八度后才像地理区域（硬边占比 9.2% → 2.4%）。

### 12.4 交付物

| 类别 | 内容 |
|---|---|
| 库 | `Horizon.Planet/Map/PlanetMapAtlas{Layout,Identity,Palette,Builder,Checks}.cs`、`Dem/DemLevelHeightSource.cs`、`Dem/DemGrid.cs`（+整幅栅格两个方法） |
| 测试 | `PlanetMapAtlasTests`（18 条判据）、`PlanetMapAtlasDemPerfTests`（真实 DEM 上的 A6）、`PlanetMapAtlasPreviewTests`（渲染 PNG） |
| 回归 | 星球工程 **466 条测试全绿**（原 447 + 新 19） |

### 12.5 视觉验收（`.dbg/atlas-preview/`）

`globe-lat20-lon*.png` 是**用 P1 的 `GlobeMapView.TryUnproject` + P2 的纹理布局 + 双线性采样**
逐像素渲染出来的——也就是 P3 渲染器要做的同一件事，只是从 CPU 走。所以它同时是：

- **视觉验收**：非洲/欧洲/亚洲/美洲/南极的位置全对，印度洋、地中海、红海都能认出来；
- **集成检查**：行序、面朝向、曝光任何一处错了，这张图就不再像地球；
- **接缝检查**：太平洋那张正好横跨 4 条棱，看不到任何裂缝。

`faces.png` 是六面拼版，用来对照"哪个面是哪块"。

### 12.6 仍然不够好的地方（明确记录，不假装没问题）

1. ~~**群系边界仍是硬边。**~~ **已于 P3 一并解决**（`FormatVersion` 1→2，见 §13.1）。
   颜色来自 `PlanetBiome.Classify` 的分段判定，同一个函数也在给 3D 顶点上色，
   所以边界天然是阶跃的；§13.1 用"带内 smoothstep 权重 + 单位分解"在**不动 `Classify`** 的前提下
   把硬边换成过渡带，且带外逐位不变。
2. **没有气候数据。** 湿度是确定性噪声，不是真实降水，所以撒哈拉是绿的、亚马逊和刚果没有区分。
   底图只反映"地形 + 可复现的假气候"。要真实生物群系，得引入第二套数据源（§9 已列为"不做"）。
3. **山体阴影只在山区有效**（criterion 之外）。平原 p50 坡度 0.002，怎么夸张都是平的。
   这是地形分辨率的事实，不是参数没调好。
4. **A7（主线程上传 <8 ms）没做**：它属于客户端侧（§7.2），P2 只交付库侧。
   —— **现已补上**：`PlanetMapAtlasSource` 每帧只上传一面（`Tick()` 里取一个 `FaceUpload`），
   单面 512² 的 `UploadData` 在 2 ms 量级；明细见 §13.2。

### 12.7 下一步（已完成）

P3 Globe 视图与 P4 Region/LOD/瓦片缓存均已落地，见主设计文档 §8.4 / §8.5。
`Game.csproj` 的 `HintPath` 实际指向 `..\..\Horizon.Planet\bin\Debug\net10.0\Horizon.Planet.dll`
（**Debug**，不是 Release）；改库侧公共 API 后必须重编 Debug 版，客户端才看得到新类型。

---

## 13. 追加：带内插值（`FormatVersion` 1→2）与客户端上传

### 13.1 为什么不能改 `PlanetBiome.Classify`

`Classify` 同时是 **3D 顶点上色**与**散布判定**的口径。在它里面加过渡会让顶点色与散布规则一起变，
而散布（草/树/石）需要一个确定的群系 id，不存在"70% 草地 + 30% 森林"的实例。
所以过渡只能发生在**调色层**：`Classify` 原样返回 id，`PlanetMapBiomeBlend.ColorFor` 在这个 id 的
邻域上做权重混合。硬闸门保留在 `IsVegetation`：只有 Grassland / Farmland / Forest / Hill 四种允许混，
水 / 滩 / 岩 / 山 / 雪直接走原色——海岸线和雪线必须还是清晰的线，模糊掉就不像地图了。

权重写成**代数展开的四元单位分解**（不是嵌套 if 的逐步混合）：

```csharp
wGrass  = (1 - toHill) * (1 - toFarm);
wFarm   = (1 - toHill) * (1 - toMid) * toFarm * (1 - toForest);
wForest = (1 - toHill) * toFarm * ((1 - toMid) * toForest + toMid);
wHill   = toHill;
```

三件事必须成立，缺一不可：

1. **和为 1**（`BlendWeights_FormPartitionOfUnity`）——否则亮度会随带内位置起伏，地图上出现"等高线状的明暗环"。
2. **带外逐位等于 `Classify`**（`OutsideBands_IsIdenticalToClassify`，断言 `Assert.Equal(0.0, worst)`）。
   带宽 0 也走同一条断言。这条不是"大致相等"，是**逐位**：调色是 8 bit，差 1 也说明两套分类并存了。
3. **带宽互不重叠**（`BandsDoNotOverlap`）：默认 0.055（湿度）/ 0.030（坡度），
   两个阈值间距都大于各自带宽之和，所以任一 px 最多跨一条带，四元权重里最多两项非零。

**坑：嵌套混合会破坏第 2 条。** 初版按"先混湿度、再混坡度"顺序做了两层 `Lerp`，带外看着是对的，
但带内中间值经过 3 次 IEEE 舍入后回到边界时不再是原来的整数色，逐位断言直接红。
改成展开式 + `weight == 1.0` 时直接取原值（`Accumulate`）才通过。

**代价与优化：** 展开式之后生成耗时一度从 2.1 s 涨到 3.9 s（Debug），因为每个 px 要算 4 组权重再取色。
改成**只为非零权重的候选调 `ColorFor`**（带外只有一个候选，即原 `Classify` 色），Release 回到 **966 ms**。

### 13.2 客户端：`PlanetMapAtlasTexture` + `PlanetMapAtlasSource`

| 文件 | 职责 |
|---|---|
| `Game/Map/PlanetMapAtlasTexture.cs` | 6 张独立 `GPUTexture`；`UploadFace(face, rgba8)`；`Dispose` |
| `Game/Map/PlanetMapAtlasSource.cs` | 找 DEM → 后台线程建底图 → 主线程每帧上传一面 |

三条实现约束：

1. **`TextureData` 与 `GPUTexture` 的描述必须一致**，都用 `GPUTextureDescription.New2D(w, h, fmt, ShaderResource, mipLevels: 1)`。
   L0 不做 mip：全球视图的缩放范围只有 0.55–1.35，不会缩到需要 mip 的程度，开 mip 反而要多一次生成。
2. **纹理格式已查证为 `R8G8B8A8_UNorm`（不是 sRGB）。** 底图字节已经是 gamma 编码的显示值，
   必须原样进屏幕。判定依据三条：
   ① 本工程 `Graphics Settings.json` 是 `"GammaColorSpace": true`（引擎默认也是 `true`，
   `GraphicsSettings.h:195`），管线不做 final gamma encode；② GUI 着色器只在顶点带
   `RENDER2D_FEATURE_REMOVE_GAMMA` 位时才 `LinearToSrgb`（`GUICommon.hlsl:65`），这一步的唯一用途
   就是把"采 sRGB 纹理时被 GPU 解成线性的值"编回去——反证目标缓冲是 gamma 空间；
   ③ 那个特性位全引擎**无人设置**（C++ 只有枚举定义，托管侧字符串表里只有 1 次出现）。
   若错用 `_UNorm_sRGB`，表现是**整张图明显变暗**（0.464 → 0.18），不是发白。
3. **一帧只上传一面**：`Tick()` 从队列里取一个 `FaceUpload`。6 面一起上传会在 512² 上卡 10+ ms，
   而地图打开时正好是玩家注意力最集中的一帧。

### 13.3 本轮判据实测（Release，真实 GEBCO）

| # | 判据 | 阈值 | 实测 |
|---|---|---|---|
| A6 | 生成耗时 | <2000 ms | **966 ms**（整包并行时曾读到 3274 ms，见下） |
| A4 | 面间接缝 | 六面各 ≤ max(10, 2×面内) | 六面全 0，p95 = 6，最大 128 |
| A8 | 硬边占比 | ≤0.10 | **2.23%**（插值前 2.9%，过渡带把一部分硬跳变变成了斜坡） |
| A5 | 平均亮度 | 0.18–0.55 | 0.464（未变，权重和为 1 的直接体现） |
| A3 | 海面占比 | 差 <1 pp | 70.87%（地球 70.8%） |
| — | 星球测试全量 | 0 红 | **487 条全绿**（上轮基线 467） |

**A6 假红过一次，原因是判据与环境而不是代码：** 整包跑时 `PlanetMapAtlasDemPerfTests` 与两个预览测试
（各自整幅建一次 L0）撞在四核上，读到 3274 ms。墙钟断言必须独占 CPU，
所以把它挂进既有的 `[Collection("perf-serial")]`；单跑 966 ms。判据阈值不动——
真退化成"每像素查一次 DEM"时单跑也会超。
