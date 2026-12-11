# MetaHuman × RigLogic 对接：A/B 方案与验收口径（2026-12-06）

> 目的：决定"头部/表情求值"要不要从现有自建骨表换成 UE 同源求解器，并且**先量误差再决定**，
> 不允许"先接上再说效果"。本文只给方案与判据，未改任何运行时代码。

## 0. 背景：为什么现在有这个选项

- 现状（A 基线）：605 条头部参数 → 552 条直写 `FACIAL_*` 骨位移 + 33 条经桥表走 morph + 16 条只挂材质；
  身体 30 条走骨缩放。全部是"按参数推骨"的自建近似，**不是 UE 的 rig 求值**。
- 变化：UE 5.8 把 RigLogic 与 DNA 以 **MIT** 开源（`EpicGames/OpenRigLogic`，稳定分支 `5.8`，C++11 + CMake，
  Windows/Linux/macOS/主机/移动，附 Python 绑定），求值语义与 UE 运行时一致。
- 因此"DNA 二进制不可移植"这条旧结论作废。真正的未知只剩两件：
  1. 我们的自建表离 UE 到底差多少（**没人量过**）；
  2. Flax 能不能稳定承载 native 库（本项目至今 0 个 `.cpp`，没趟过这条路）。

## 1. 三条路线（先分清"产品路线"与"测量仪"）

| | A 自建骨表（基线） | B 运行时 RigLogic（native） | C 离线对照（测量仪，不发布） |
|---|---|---|---|
| 做法 | 现有 `MetaHumanSolver` + 骨表 | OpenRigLogic DLL 进运行时，参数→RigLogic→关节局部变换 | 同一份 DLL 只在离线/编辑器侧跑，产出对照数据，不参与游戏 |
| 精度 | 未知（正是要量的） | 与 UE 运行时同源 | 同 B（它就是 B 的求值核） |
| 依赖 | 无 | `.dna` + native 编译 + 打包 | `.dna` + native 编译（不进游戏包） |
| 风险 | 已有（表情幅度、联合非线性） | 高：native 链路、打包、热更 | 低：失败不污染产品 |
| 工期估计 | 0 | 3–5 天 spike + 2 天接入 | 1–2 天 |
| 产物 | 现状 | `MetaHumanRigLogic.cs` + `MetaHumanNative` 模块 | `riglogic_ab/*.csv` + 汇总 |

**关键判断：C 不是"便宜的 B"，它是给 A 打分的尺子。** 没有 C，B 接上以后也没有判据说"变好了"；
有了 C，B 只是把尺子搬进运行时。所以顺序是 **C → 决策 → B**，不是二选一。

## 2. 硬前置（现在缺的那一件）

| 前置 | 现状（2026-12-06 实测） | 获取路径 |
|---|---|---|
| `head.dna` / `body.dna` | **仍缺**：盘上一份都没有（`docs/metahuman/dna/` 已不在） | ①Fab「OpenRigLogic Sample Content」（免费，需 Epic 账号登录）；②MetaHuman Creator → Export → DCC Export |
| OpenRigLogic 源码 | **已就位**：`5.8` 分支浅克隆到 `.dbg/OpenRigLogic` | `git clone --depth 1 -b 5.8 https://github.com/EpicGames/OpenRigLogic.git .dbg/OpenRigLogic` |
| C++ 工具链 | **已验证**：VS 18 Enterprise + 自带 CMake 4.3.1/Ninja + MSVC 14.51；`cmake` 不在 PATH | 见 §4.1 的可复算步骤 |
| 对照输入 | 605 参数已在模板里 | 直接用 `Template_Face_Archetype.json` 抽样，不另造 |

没有 DNA 就没有 P2。这是唯一的外部阻塞项，其余都能在本地做。

## 3. A/B 实验设计（同输入、同输出、可复算）

### 3.1 输入（参数向量集）

| 组 | 内容 | 目的 |
|---|---|---|
| S0 基线 | 全部参数取模板默认值 | 检查两边"静息"是否一致（最容易被忽略、也最能暴露坐标/单位错） |
| S1 单参数扫 | 每个区各取 2 条 × {0, 0.5, 1}（约 11 区 × 2 × 3 ≈ 66 例） | 暴露**方向/符号/量级**错，不靠肉眼 |
| S2 多参数耦合 | 同区 3 条同时取极值（对称/非对称各一组，约 20 例） | 暴露线性近似在耦合下的偏差 |
| S3 表情 raw | 从 251 条 raw 控制里抽 30 条，各取 1 | 检查表情通道是否也同源 |
| S4 边界 | 参数钳位边界（min/max）与非法值 | 检查钳位语义是否一致 |

样本落盘：`riglogic_ab/inputs.json`（参数 id + 值 + 期望钳位），可复算。

### 3.2 输出（比较对象）

- 关节：876 节点（含 843 个 `FACIAL_*`）的**局部变换**（位置 cm / 旋转四元数 / 缩放）。
- 形态：morph 曲线权重（RigLogic 若驱动 blendshape，按名字对齐）。
- 两者都按**名字**对齐，不按索引（索引在不同资产间不稳）。

### 3.3 指标（全部落 csv，禁止只看截图）

| 指标 | 定义 | 记录粒度 |
|---|---|---|
| `pos_p90` / `pos_max` | 逐骨位置偏差（RigLogic − A），cm | 每例一行 + 汇总 |
| `rot_p90` / `rot_max` | 逐骨旋转夹角偏差，度 | 同上 |
| `vert_p95` / `vert_max` | 抽样 2000 顶点（按 4 骨权重加权）的蒙皮位置偏差，mm | 每例 |
| `morph_max` | 同名 morph 权重最大差 | 每例 |
| `eval_us` | 单次全量求值耗时（RigLogic vs A） | 每例 ×100 次 |
| `pkg_mb` | DLL + `.dna` 增量体积 | 一次 |

### 3.4 判据（先定死，再跑）

| 结论 | 条件 | 后续 |
|---|---|---|
| **A 够用** | `pos_p90 ≤ 2mm` 且 `pos_max ≤ 10mm`，且 `vert_p95 ≤ 3mm` | 不接 B；把这份对照写进报告，作为"自建表已够"的证据；精力转 P1（表情覆盖） |
| **B 值得切** | `pos_p90 > 2mm` 或 `vert_p95 > 3mm`，且 B 的 `eval_us ≤ 200µs` | 接 B（见 §5），A 保留为回退 |
| **先修表** | 偏差集中在**个别骨**（<10 根占 80% 误差） | 不接 B，先按 C 的差异清单修骨表；修完复测 |
| **B 不可行** | native 链路两次 spike 失败（编译/打包/加载） | 写死"不移植"，回到 A + P1；不再反复试 |

> 200µs 这个上限的依据：全量 605 参数求值在 UE 侧是"每帧一次"的量级；Flax 侧我们要在同一帧内同时驱动
> 本地+远端多个角色，单角色预算按 200µs 留 50× 余量（同屏 4 人 ≈ 0.8ms）。

## 4. 执行顺序（C 先跑，B 后议）

### P2-0 取数（前置）

1. 拿 `head.dna` / `body.dna`（DCC Export 或 Fab 样例）→ 放到 `.dbg/OpenRigLogic/sample/`；
   `Tools/RigLogicAbProbe.py` 会递归找 `*.dna`，也可以 `--dna` 显式指定。
2. 拉 OpenRigLogic `5.8` 分支（已完成）：

```bash
git clone --depth 1 -b 5.8 https://github.com/EpicGames/OpenRigLogic.git .dbg/OpenRigLogic
```

3. 构建 + 探针（已跑通，一条命令）：

```powershell
powershell -NoProfile -File Tools\build-openriglogic.ps1
# 产物：.dbg\OpenRigLogic\build\riglogic413_2_9.lib、.dbg\rigprobe\rigprobe.exe
```

4. 自检（DNA 到位后才算完）：

```bash
python Tools/RigLogicAbProbe.py --check      # GUI 174 / raw 251 / FACIAL 覆盖率
```

### §4.1 本机踩到的三个坑（都已固化进脚本）

| 坑 | 现象 | 处置 |
|---|---|---|
| `cmake` 不在 PATH | `cmake --version` 空 | 用 VS 自带：`…\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe` |
| VS 生成器认不出编译器 | `-G "Visual Studio 18 2026"` 报 *No CMAKE_C_COMPILER* | 改 Ninja + 手工设 `INCLUDE`/`LIB`（vcvars 只能走 cmd，而工具层拦截 cmd.exe） |
| 链接 `__imp__aligned_malloc` | 库是 `/MD` 编的，`cl` 默认 `/MT` | 编译探针显式加 `/MD` |

验证读数：`rltests.exe` **1229 项 / 1208 通过**（其余 skip，属 CPU 特性分组），
`rigprobe --help` 正常；`RigLogicAbProbe.py --check` 在缺 DNA 时给出放置路径并以退出码 2 结束（不静默）。

### P2-1 C 对照（给 A 打分）
4. 写 `Tools/RigLogicAbProbe.py`（Python 绑定优先，避免先趟 native 集成）：读 DNA → 逐例求值 →
   与 A 的骨表结果比 → 出 `riglogic_ab/*.csv` + `summary.json`。
   A 侧的结果从哪来：`MetaHumanVerify` 的解法导出（已有 `CollectMorphReceipt`/`Solution`，加一个 `--dump-solution` 即可）。
5. 跑 S0–S4，按 §3.3 出表；对照 §3.4 给结论。

### P2-2 决策
6. 一次评审，只回答一个问题：A 够用 / 修表 / 接 B / 不可行。结论写进本文"结论"节，附 csv 路径。

### P2-3 若接 B（spike，限时）
7. 两种承载方式，按风险从低到高试：
   - **B1 P/Invoke 独立 DLL**：RigLogic 编成 `MetaHumanRigLogic.dll` 放 `Output/Windows`，C# 侧 P/Invoke。
     不改 Flax 构建链，风险最低；缺点是打包要单独带 DLL。
   - **B2 Flax native 模块**：插件加 C++ 模块（本项目首个 `.cpp`），把 OpenRigLogic 源码并入。
     体验最好，但要趟 Flax.Build 的 native 链路（Editor/Game 两个 target）。
8. 接入点（不改模板格式）：`MetaHumanApplier.Apply()` 前加一层 `IRigEvaluator`：
   `BoneTable`（现状）与 `RigLogic`（新）二选一，特性开关控制；求值失败自动回落 A 并 `LogError`。
9. 验收：P2-1 的同一批样本，走运行时求值，与 C 的结果**逐骨一致**（同源库，差异应为 0）；
   再加一帧内 4 角色 × 60 帧的耗时采样。

## 5. 风险与回退

| 风险 | 影响 | 缓解 |
|---|---|---|
| 拿不到 DNA | P2 直接停 | 先做 C 的工具与脚本骨架（不依赖 DNA 的部分），DNA 到手即跑 |
| Flax native 链路不可用 | B 只剩 B1 | B1 先做；B2 失败就固定用 B1 |
| `.dna` 体积/打包 | 包体与热更 | 先量：单份 head/body DNA 大小；模板共享一份，不随角色复制 |
| 求值线程 | 动画帧预算 | RigLogic 无状态求值，可放游戏线程；先在 spike 里量 `eval_us` |
| MIT 合规 | 法务 | 随包附 `LICENSE` 与版权声明；不改其源码即无衍生义务争议 |
| 既有回归 | 已封存角色的外观 | 特性开关默认**关**；开启后跑一遍封存/回溯/网络回环三组门禁 |

## 6. 决策点（需要你拍板的三件事）

1. **DNA 来源**：走 MetaHuman Creator 的 DCC Export，还是先用 Fab 的 OpenRigLogic 样例资产做 spike？
   （影响：前者是"我们的角色"，后者只是"能跑通"）
2. **native 承载**：只接受 B1（独立 DLL、P/Invoke），还是允许 B2（插件内 C++ 模块）？
3. **移动端**：HundunWorld 当前只有 Windows 输出；若将来要 Android/iOS，B 的 native 库要按平台各编一份，
   这会改变工期估算（+50%）。

## 7. 结论（待 P2-1 填）

> 本节现在为空，不允许先写结论再跑实验。P2-1 完成后填入：
> A/B 偏差表摘要、判定（够用/修表/接B/不可行）、csv 路径、以及"如果重来一次会在哪一步省时间"。

### §4.2 样例获取与当前阻塞（2026-12-06 12:20 实测）

| 路线 | 结果 | 备注 |
|---|---|---|
| Fab「OpenRigLogic Sample Content」 | **未取到**：需 Epic 账号登录，站点是 SPA，无免登录直链 | **首选**：它与 5.8 同代绑定，`--check` 的 174/251 才有意义 |
| GitHub `EpicGames/MetaHuman-DNA-Calibration` 自带 `data/dna_files/Ada.dna`（73.7 MB） | **只下到 61.3 MB**：raw 端点单连接约 61 MB 后断流，`-C -` 续传第 3 轮起服务端不再发送（3 轮 0 字节）；jsDelivr 403（LFS 文件不代理）、githack 502 | 已把半成品留在 `.dbg/OpenRigLogic/sample/Ada.dna.partial`（**不可用**：截断文件实测报 `Invalid data in DNA`，但证明失败路径干净、不崩） |
| MetaHuman Creator → Export → **DCC Export** | 未试（本机无 UE MetaHuman 内容） | 若手上有工程，这是**最快**的一条：导出包自带 head/body `.dna` |

结论：**代码侧已无阻塞，卡在"拿一份 `.dna`"这一步**。拿到后一条命令即可：

```bash
python Tools/RigLogicAbProbe.py --check      # 自动在 .dbg/OpenRigLogic/sample/ 下找 *.dna
python Tools/RigLogicAbProbe.py --make-cases # 生成 S0 全零 / S1 全 raw 半值 / S2 单通道扫
python Tools/RigLogicAbProbe.py --eval .dbg/riglogic_ab/inputs_s1_half_all.txt --out .dbg/riglogic_ab/joints_half.csv
```

`--check` 现在的判据是硬的：GUI=174、raw=251、模板引用的 419 个 `FACIAL_*` 全覆盖；
换一份不同代的 DNA（例如 Ada 那代 DHI）会如实 FAIL 并点名缺哪些骨，不会"跑绿了但对着另一套绑定"。

### §4.3 样例跑通结果（2026-12-06 13:0x，Ada.dna）

样例来源：Epic `MetaHuman-DNA-Calibration` 仓库自带 `data/dna_files/{Ada,Taro}.dna`（LFS，73.7 MB / 73.8 MB，
浅克隆 + sparse-checkout 最终把实体拉全；直连 raw 端点会在大约 61 MB 处断流，别走那条）。

| 读数 | Ada.dna | Taro.dna |
|---|---|---|
| dna_name | Archtype | Archtype |
| gui / raw 控制 | **168 / 258** | 168 / 258 |
| 关节 | **865** | 865 |
| blendShape 通道 | 687 | 687 |
| animatedMap | 82 | 82 |
| LOD | 8 | 8 |
| 关节输出步长 | **9**（translation 3 + rotation 3（欧拉，度）+ scale 3，**均为相对 neutral 的增量**） | 9 |

求值实测（同一批输入 `inputs_s1_half_all.txt`：258 条 raw 全给 0.5）：

| 项 | 读数 |
|---|---|
| S0 全零 | 865 关节全 0（只有 neutral 偏移，符合"增量"语义） |
| S1 全 raw=0.5 | **833/865 个关节有变化**，最大分量 81.85（欧拉角，度）；样例 `FACIAL_C_NeckB` = `(-0.08, 0.39, -0.84, 25.34, 5.81, -5.61, 0, 0, 0)` |
| 单次全量求值（**AVX**） | **90–115 µs**（300 次 × 3 轮，min 90.4） |
| 单次全量求值（**无 AVX**） | **389–447 µs**（300 次 × 3 轮，min 388.8）→ AVX 约快 **4.3×** |

> 结论：**200 µs 预算必须建立在 AVX 构建上**；不开 AVX 是 389 µs，光求值就超预算近一倍。这条已写进 `Tools/build-openriglogic.ps1` 默认参数。

与模板对表（`--check`）：

| 项 | 读数 | 判定 |
|---|---|---|
| GUI / raw | 168 / 258 vs 模板期望 174 / 251 | **不同代** |
| 模板引用的 `FACIAL_*`（419 个）覆盖率 | **414/419 = 98.8%** | 缺 5 根，全是舌骨：`FACIAL_C_TongueUpper1`、`FACIAL_L/R_TongueSide1`、`FACIAL_L/R_TongueSide4` |
| 脚本行为 | `FAIL: 与模板不同族`，退出码 1 | 符合设计：不拿另一套绑定"跑绿" |

**定性（别混）**：Ada/Taro 打通的是**读取→构造→求值→落 CSV**这条链，证明工具链与输出语义可用；
它们**不是**我们模板的同族（少 6 个 GUI、多 7 个 raw、少 5 根舌骨），所以**不能**用它做 A/B 数值对照。
真正的 P2-1 偏差表仍要 Fab 的 5.8 样例（或 DCC Export 的 head.dna）。

### §4.4 A 侧工具链补齐与"同输入"前提核查（2026-12-06 15:4x）

**A 侧导出器已建**：`Tools/MetaHumanAbDump/`（`dotnet build` 0 error）。
`MetaHumanSolver.Solve(state)` → 每骨 `joint,tx,ty,tz,rx,ry,rz,sx,sy,sz`，列与 rigprobe 完全一致。
口径：平移 cm（相对静止位增量）、旋转欧拉 XYZ 度、缩放增量（FinalScale-1）——与 RigLogic 的 9 分量语义对齐。
实测：`face.zone.cheek.l.tx=1` + `face.jaw.c.tz=1` → 363 骨中 11 根非零（5 对 cheek/nasolabial 各 0.06cm + C_Jaw 0.02cm），
37 个 morph；`--zero` → 363 骨全 0。

**比较器已建**：`Tools/RigLogicAbCompare.py`（按 joint 名对齐，不按索引；旋转用四元数夹角避 gimbal）。
- S0 静息对照（两侧零输入，同输入）：358 共同骨 pos/rot/scale **全 0**，机制自检通过。
  仅 A 5 骨 / 仅 B 507 骨——独有骨单列，不伪装成"偏差 0"。
- 非同源输入（A=face.zone 语义 / B=CTRL raw）→ `pos_p90=2.12cm`，比较器**拒绝判定**
  （`decision: N/A（输入不同源）`），必须显式 `--same-input` 才给判据。

**关键发现：两侧输入空间零交集，方案 §3.1 的"同输入"要重新定义。**

| 项 | A 侧（自建骨表） | B 侧（RigLogic） | 交集 |
|---|---|---|---|
| 参数/控制名 | `face.zone.*`（605 条语义，589 HeadShape） | `CTRL_*` gui 174 + raw 251 | **0** |
| Face_Control_Table 的 Id | 91 个取值（多为 `expr.ctrl_*`） | — | 与 A 参数仅 **1/91** 命中 |
| 表情通道 | Expression_Rig 解析 **7 条**（其余在 `pending`/174 GUI 未解析） | 174 GUI 全解析 | 7 |
| 骨名（输出侧） | 363 target | 865 joint | **358** |

含义（别混）：
1. **S0/S1/S2 头部形状对照可做**，但只能在**骨输出空间**对齐——给 A 一个语义参数、给 B 一组能产生同名骨位移的 raw，
   这两组输入不是"同一个值"，而是要凑出"同一个目标骨位移"。方案 §3.1 写的"同输入"要改成"**同目标骨位移**"。
2. **S3 表情 raw 对照目前不成立**：A 侧只解析 7 条表情控制（blink/eyelid/jaw），其余 167 条在 pending；
   要跑 S3 得先做 P1 的表情补骨（84 条 CTRL → 骨映射），否则 A 侧对 167 条 raw 的输出恒为 0，
   比较出来的"大偏差"是 A 侧没实现，不是骨表精度问题。
3. **Ada/Taro 即便同代也不能直接当"同输入"**：它们 gui/raw=168/258，是另一代绑定，
   `--check` 已如实 FAIL。真 A/B 的骨输出对照仍需 Fab 5.8 样例或 DCC Export 的同代 head.dna。

**当前可判定的唯一结论**：S0 静息态两侧一致（全 0），坐标/单位口径对齐正确；
其余 S1–S4 的前置是"同目标骨位移的构造" + P1 表情补骨 + 同代 DNA，三者齐备才能出有效偏差表。

### §4.5 用 RigLogic sweep 反推表情骨映射（2026-12-06 15:5x）

A 侧 84 条表情缺口没有 morph 目标可复用，但可以用 RigLogic 求值当 ground truth 反推。

**工具**：
- `Tools/riglogic_probe.cpp` 新增 `--sweep`：一次加载 DNA，GUI/raw 每条单独取 +1 求值，
  输出每条控制驱动的骨与 9 分量（joint-major，`j*stride+k`，与 dumpJointCsv 一致）。
- `Tools/MetaHumanSweepExtract.py`：TSV → `sweep_raw_bones.json` + 与 Face_Control_Table 对齐的 `sweep_align.json`。

**实测读数（Ada.dna）**：
| 项 | 值 |
|---|---|
| GUI 控制有骨驱动 | **0 / 168** |
| raw 控制有骨驱动 | **247 / 258** |
| 与 A 侧 Face_Control_Table 对齐 | 225 条（26 条 raw 名不在 sweep——不同代命名差异） |
| A 侧无 Effects 但 sweep 有骨驱动 | **110 条**（含 8 条 raw_morph 占位 + brow/eyelash 等） |
| 110 条中 top8 骨全在 A 侧骨表 | 23 条；部分 80 条；全不中 7 条 |

两个必须写死的口径：
1. **GUI 设值对 RigLogic 无效**（summary 全 0）——GUI→raw 是静态映射表，
   RigLogic 求值只吃 raw。所以 GUI 174 条要先经 `Gui_To_Raw_Map.json` 转 raw 才能参与对照。
2. **sweep 的骨名是 Ada 那代的**（含 `FACIAL_L_12IPV_ForeheadOut30` 等密集骨，A 侧模板没有）。
   A 侧骨表 363 vs Ada 865；110 条里只有 23 条 top8 全落 A 侧骨表。
   **所以 sweep 结果只能当"待补映射的候选与量级参考"，不能直接写回产品数据**——
   写回会引入 A 侧不存在的骨名，等于把 A 侧骨表换成 Ada 的绑定（那不叫补骨，叫换骨架）。

**真正可写的条件**：拿到与模板同代的 head.dna（Gui=174/raw=251/FACIAL 全覆盖，见 §4.2），
重跑 `--sweep`，那时骨名与 A 侧骨表同源，110 条缺口里落在 A 侧骨表的部分才能直接生成 Effects。
在那之前，P1 表情补骨只能做"结构准备"（参数 Id 独立化：8 条 raw_morph 的占位 `face.underchin.r.tx`
先拆成 8 个独立 Id），不能做"数值填充"。
