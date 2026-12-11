# MetaHuman 插件对标 UE5.8：功能补全分析（2026-12-06）

> 本文只写今天能在盘上、命令里复现的事实。旧报告里的数字（1634/0/0）是**夹具齐备时**的读数，
> 今天重跑已不同；差异本身是本文第一个结论。

## 0. 今日基线（实跑，不引旧报告）

| 项 | 读数 | 来源 |
|---|---|---|
| 插件规模 | 44 个 `.cs`，约 13.4k 行（Core / Runtime / Editor / Tests） | `find Plugins/MetaHuman/Source -name *.cs` |
| 模板数据 | 11 份 JSON；脸 **605** 参数 / 身 **30** 参数 / 表情控制表 174 条 / GUI→raw 174↔251 / ARKit 60 条 / morph→GUI 33 条(+4 declined) / 头部材质规格 18 条 | `Content/Templates/*.json` |
| 离线纯核门 | 起始 **1262 通过 / 4 失败 / 7 跳过** → P0 收尾 **1263 / 0 / 10**（全过程见 §8） | `dotnet run --project Tools/MetaHumanVerify -c Debug` |
| 4 条失败 | ①`docs/metahuman/head_params_from_dna.json` 缺失 ②`docs/metahuman/dna/body_model_desc_0.json` 缺失 ③`Tools/VerifyMakeupMasks.py` 缺失 ④资产完整性：`guai_monster.prefab` 引用的 SkinnedModel `5ed22d58…` 在盘上不存在 | 同上；④的真因是**门禁解析口径错**，见 §8.2 |
| 7 条跳过 | 全部是「缺 `.dna` 名字清单 / 黄金样例 / 规格表输入」导致的**对照类断言整组不跑** | 同上 |

**这批失败的性质不是"环境坏了"**：`docs/metahuman/dna/` 整个目录已不在盘，`Tools/` 下
`MetaHumanDnaExtract.py`、`MetaHumanBuildTemplates.py`、`MetaHumanBakeTables.py`、`MetaHumanWireNormalWeights.py`、
`MetaHumanHeadBoneSweep.py`、`ImportExpressionSafeHead.py` 全部不在盘、也**不在 git**（`git ls-files "*.py"` 40 个里没有它们）。

后果分三层，别混：

1. **运行时能力没退化**：模板仍以内嵌表（`Core/MetaHumanBakedTables.cs`，由 Base64 承载 11 份 JSON）为权威，
   与盘上 JSON 逐字节一致，同源断言今天仍是绿的。
2. **改模板的流程断了**：改 JSON 后没有烘焙器，`BakedTables.cs` 只能手改 → 内嵌与文件会分叉 → 同源断言立刻红。
3. **"适配 UE 资源"这件事失去了可追溯性**：`Template_Face_Archetype.json` 的 605 条来自 `SKM_Face.dna`，
   抽取脚本与抽取产物都没了，等于**从 DNA 到模板这一段今天无法重放**。
   唯一可反解的是模板本身——内嵌表里有完整 Base64，可无损还原出 JSON；DNA 侧的对照数据不可反解。

结论：**功能面（能力）与可复现面（证据链）要分开评估**。四项原始目标沿用 10-22 的判定
（④ 达成 / ③ 基本达成 / ② 部分达成 / ① 未达成），今天没有任何一条证据被推翻；但"可复现"这一维度掉了半档。

## 1. UE5.8 侧的功能面（对标对象）

5.8 是本代改动最大的一次，且恰好改到了我们此前的两条"硬差异"：

| 子系统 | 5.8 的能力 | 对本项目的意义 |
|---|---|---|
| MetaHuman Creator（`MetaHumanCharacter`） | 头部 `State`（GUI/raw 双通道 + region 混合）、`BodyAttribute{Skeleton,Shape}`、presets（Add/Select/**Blend**）、`FMetaHumanVersion`、LOD0–7、pipeline 装配（头/身/发/服装槽） | 我们的模板三层（GUI→raw→效果）+ 装配槽位与之同构 |
| MetaHuman Animator | 视频/深度/音频驱动；**5.8 全身 markerless**、音频驱动 + 情绪检测 + 程序化眨眼 | 我们只有 UDP ARKit（60 通道）+ 自写动画器 |
| MetaHuman Collections / Crowd（5.8 新） | 模块化装配 + Mass + Nanite + 高保真 Actor ↔ ISKM 无缝切换，千级人群 | 我们只有渲染档位策略，无实例化人群 |
| Mesh to MetaHuman（5.8 支持全身） | 任意拓扑 → MH 拓扑 + 全绑定 | 我们靠 `SkeletonSlotMap` + 重定向，不做拓扑拟合 |
| MetaHuman SDK | 程序化创建/导入导出、批量 | 我们只有编辑器窗口 + C# 导入器 |
| **OpenRigLogic + DNA（5.8 开源，MIT）** | C++ 库（Python 绑定），**与 UE 运行时同等的 rig 求值** + DNA 读写；稳定分支 `5.8` | ⚠️ 这条把"D5/DNA 不可移植"的旧结论作废了 |
| HairStrands / ChaosCloth / SubsurfaceProfile | Groom 发丝、布料模拟、次表面皮肤 | 引擎级能力，Flax 侧只有卡片毛发 |
| 未烘焙材质与贴图（5.8 一等公民） | 可导出未烘焙贴图/材质到 DCC 改 | 我们的"贴图参数 + 材质参数"路线因此不算偏门，但缺往返 |

## 2. 能力矩阵（我们 vs UE5.8）

判定口径：**对齐**＝同语义同结果；**近似**＝目标一致、手段不同且已如实记差异；**部分**＝主链通、支路缺；**缺失**＝无实现；**不适用**＝不该做。

| # | UE 能力 | 我们的实现 | 证据锚点 | 判定 |
|---|---|---|---|---|
| 1 | 头部区域参数（11 区 × 镜像对） | 605 条参数：552 条直指 FACIAL 骨、33 条经桥表走 morph、4 条 declined、16 条只挂材质 | `Template_Face_Archetype.json`；审计 §5 ① | 近似（无 PCA identity 模型） |
| 2 | 头部 GUI→raw 换算 | `Gui_To_Raw_Map.json` 174↔251、259 条映射、含区间/默认值 | 门禁"通道落点普查 635/1665 全有写入" | 对齐 |
| 3 | 表情控制（CTRL_expressions） | `Expression_Rig.json` **7 通道、1 条 pending**；脸控制表 174 条里 **84 条未解析** | 同上 | 部分（缺眉毛外侧/噘嘴/吸吹类） |
| 4 | 表情驱动落点 | `MetaHumanFaceAnimator`（1019 行）：morph 权重 + 关节偏移双通道；眨眼/张口已改骨骼通道 | `Runtime/MetaHumanFaceAnimator.cs`；§6a3i | 对齐（手段不同） |
| 5 | 实时面捕（LiveLink Face） | `MetaHumanFaceTrackingReceiver`：UDP 11111 + ARKit 60 通道 → 表达式 | `Runtime/MetaHumanFaceTrackingReceiver.cs` | 近似 |
| 6 | 音频驱动 / 程序化眨眼 | 无音频口型；无程序化 idle 眨眼层 | — | 缺失 |
| 7 | 身体参数（围度 30 项） | 30 条：骨骼缩放/位移（`BoneScale`），身高走根骨 Y 等比 | `Template_Body_Base.json`；§6a3x 30/30 动骨 | 近似（UE 用 morph，幅度天生更大） |
| 8 | 皮肤：melanin / roughness / redness / stubble | 4 条映射：`SkinTint`(1.15↔0.45) / `SkinRoughness`(0.4↔1.6) / `SkinRedness`×0.15 / `Skin_Stubble` | 门禁"材质目标 9 声明 / 4 映射 / 1 declined" | 部分（18 条规格里 4 条有落点） |
| 9 | 妆容（眼妆/腮红/口红）与唇部掩码 | 三分通道已通；唇部掩码曾整张全空，靠重导出解 | §6a2f / §6a3b | 部分（掩码质量决定观感） |
| 10 | 眼/齿/唾液/睫毛分槽 | 9 槽拆开：`MH_Head_New` / `MH_Eye`(虹膜乘色) / `MH_EyeShell`(透明) / `MH_Eyelashes` + 牙齿唾液专用材质 | §6a2d / §6a2s | 部分（`eye.pupil_size` 是死通道） |
| 11 | 毛发（Groom 发丝） | 6 套卡片发型 + `HairColor`，`MetaHumanHairBinder` 换模；**Flax 无 strands** | `MetaHumanCharacter.HairStyle` | 近似（如实记差异） |
| 12 | 服装 / 布料 | 无 MetaHuman 槽位级服装；走既有装备外观 | grep `Cloth/Wardrobe` = 0 | 缺失 |
| 13 | LOD（LOD0–7，逐 LOD morph） | `MetaHumanLodPolicy`：四画质档 4/3/2/1，**带形状时锁 LOD0**；生产资产仍单 LOD | `Core/MetaHumanLodPolicy.cs` | 部分（策略有、资产无） |
| 14 | Presets（含 BlendPresets） | `ApplyPreset(id)` 单取 + `Randomize(seed)`；无 preset 混合 | `MetaHumanCharacter.ApplyPreset/Randomize` | 部分 |
| 15 | 版本化 | 模板 `Version{Major,Minor,Revision}` + Look 修订号 + 校验和 | `MetaHumanLook.cs` | 对齐 |
| 16 | 任意步回溯 + 发布封存 | `MetaHumanHistory`（最长 31 步重放）；`Publish()` 封存后 Commit/Undo/JumpTo 全拒 | 门禁"重放代价 31/14"、封存往返 | 对齐 |
| 17 | 外观网络同步 + 入库 | `MetaHumanAppearanceMessages` 246/247/248/249；`meta_human_look` 落库（MHLK blob）；落库即推送 | `Gateway.Tests/MetaHumanAppearance*Tests`；§6a8 | 对齐 |
| 18 | 资源导入（描述 JSON + FBX + 贴图组） | `MetaHumanUEImporter`：强制 `ImportBlendShapes`、`ModelTool.Options.Default` 底座、导入后刷库校验类型 | `Editor/MetaHumanUEImporter.cs` | 对齐 |
| 19 | DNA 读写 | 曾逆向 22 份 `.dna`（容器格式已破），**今日源文件与抽取产物均不在盘** | `docs/metahuman/template_provenance.md` | 缺失（且不可重放） |
| 20 | RigLogic 求值 | 自建「骨位移 + morph 桥 + warp 表」替代；无官方求解器 | `GuiToRawMap/MorphGuiMap/WarpShapeMap` | 缺失 |
| 21 | 人群（Collections/ISKM） | 无 | — | 缺失 |
| 22 | 自动绑骨 + 动画重定向 | 编辑器「核对绑定/回填 morph/写入 SkeletonRetargets」；重定向 872 节点、镜像 391 | `Editor/MetaHumanAnimationBinder.cs` | 对齐 |
| 23 | 编辑器量产（批量/装配/校验） | 模板窗口 3 组（导入 / 绑骨 / 环境自检 4 键）+ 动画重绑 | `MetaHumanTemplateEditorWindow.cs`（1064 行） | 部分（无批量） |
| 24 | 资产完整性门 | 检查所有预制体引用是否悬空 | 今日 1 条红，已定性为门禁 GUID 解析口径错并修正（§8.2） | 对齐（收尾后 0 悬空） |

## 3. 差距定性（三类，别混着排期）

### A. 已经**不是**架构缺口的（口径变了，重估优先级）

- **DNA + RigLogic**：5.8 把两者 MIT 开源（`EpicGames/OpenRigLogic`，稳定分支 `5.8`，C++11 + CMake，Windows/移动/主机，
  Python 绑定）。旧结论「`.dna` 二进制不可解析 → 只能等价路径」**作废**。
  现在的判断是：**能不能把 native 库塞进 Flax 插件**，而不是"能不能读懂 DNA"。
- **皮肤质感的"神经合成 vs 参数化"**：5.8 把未烘焙贴图/材质升为一等公民，说明"参数化 + 可换贴图"是官方也走的路，
  我们的 `SkinTint/SkinRoughness/SkinRedness` 不再是"将就"，只是**落点覆盖不足（4/18）**。

### B. 真架构缺口（代价极高或不该做，明确写死）

1. **TS-1.3 神经纹理合成**（albedo×4 / normal×4 / cavity + gain 通道）——闭源模型，无移植路径。
2. **Groom / HairStrands**——Flax 无发丝渲染与 groom 资产格式，DCC 导出包也不含 groom。
3. **MetaHuman Animator 的 ML 部分**（markerless 全身、情绪检测）——视频/深度到动画的模型链，不在工程可控范围。
4. **Mesh to MetaHuman**——依赖 Epic 的 MH 数据库与拓扑拟合服务。
5. **Collections/ISKM 的原生实现**——Flax 无实例化蒙皮网格；要做只能是"降级替身 + 分档"，不是对标。

### C. 工程缺口（可补，按 ROI 排序）

| 序 | 缺口 | 为什么值得先补 | 判据（可测） |
|---|---|---|---|
| C1 | 生成/烘焙工具链不在盘、不在 git | 改模板的唯一通路断了；今天 4 红 7 跳就是它的下游症状 | 重建 3 个脚本后，`重烘 → 只动 BakedTables.cs → 同源断言绿 → gate 回到 0 失败` |
| C2 | DNA 源链断（无 `.dna`、无抽取产物） | "适配 UE 资源"这句没有可重放证据 | 用 1 份 DCC Export 的 head/body DNA 重跑抽取，产出与现有模板逐字段差异报告（允许差异，但必须点名） |
| C3 | 84/174 表情控制未解析 | 表情表现力直接少一半；UE 侧是 251 raw 全覆盖 | `Expression_Rig` 通道 7 → 覆盖 174 条中 ≥160 条；每条至少驱动一个 morph 或关节 |
| C4 | 无程序化眨眼/微表情/音频口型 | 静息状态"像假人"，UE 5.8 默认就有 | 无输入 30s 内眨眼 ≥8 次；给定 wav 时 `jaw_open` 曲线与音素包络相关 > 0.5 |
| C5 | 材质规格覆盖 4/18 | 肤色/皱纹/胡茬只能到"能调"，到不了"像" | 18 条逐条：有落点 或 显式 declined（当前 4 + 1 + 2，剩 11 条灰） |
| C6 | LOD 生产资产单档 | 远距离要么掉形状要么全精度 | 导出 LOD1–3 带 morph；`MetaHumanLodPolicy` 放开非编辑角色到 LOD2 且形状不消失 |
| C7 | preset 无混合 | UE 的 Add/Select/Blend 是量产基础 | 两 preset 按权重混合，产物落 `Look` 且可回溯 |
| C8 | 无服饰槽 / 无人群 | 随游戏需求（NPC 数量、换装）决定，不是刚需 | 先量化：同屏 NPC 目标数、是否需要布料 |
| C9 | `guai_monster.prefab` 悬空引用 | 让资产门先全绿，避免"红着习惯" | 已完成（真因是解析口径，见 §8.2） |

## 4. 补全路线（按杠杆排序，不是按"缺什么补什么"）

### P0 复原可复现性（1–2 天，无外部依赖）

1. 重建 `Tools/MetaHumanBakeTables.py`：读 `Content/Templates/*.json` → 生成 `Core/MetaHumanBakedTables.cs`（Base64 + 字节数注释）。
   判据：连续跑两次产物一致；`git diff` 只动这一个文件；同源断言绿。
2. 从内嵌表**反解**出 11 份 JSON，与盘上 JSON 逐字节比对，确认"模板源"可无损恢复（DNA 侧不可反解，如实记）。
3. 修 C9：`guai_monster.prefab` 要么重导对应 SkinnedModel，要么清掉悬空槽；判据：gate 资产完整性 0/0。
4. 把 gate 的 4 红 7 跳**分类写进报告**（缺件 vs 真缺陷），避免下次把 1262 当回归。

### P1 表情与静息质量（性价比最高，纯 C# 可做）

- C3：用 `Face_Control_Table` 的 84 条未解析项，按 `Gui_To_Raw_Map` 的 raw 通道补骨映射（`brow_lateral/tweaker/suckBlow` 这批
  在 UE 是 raw 控制直驱关节，可仿 `face.zone.*` 的做法落到 FACIAL 骨）。
- C4：加 `IdleExpressionLayer`（眨眼泊松分布 + 微 saccade + 呼吸），与玩家驱动值**相加后钳位**，不进 History（避免污染回溯）。
- C4b（可选）：wav → 能量包络 → `jaw_open/lip_*` 映射，先做"能对上嘴动"，不做音素级。

### P2 RigLogic 试点（最大杠杆，也是最大风险，一次 spike 定生死）

- 目标：用 `OpenRigLogic` 5.8 分支编出 Windows DLL，在 Flax 插件里通过 native 模块（或 P/Invoke）跑
  `DNA → rig 求值 → 关节局部变换`，与现有 605 参数骨表做 **A/B**。
- 前置：拿到 1 份 DCC Export 的 head/body `.dna`（当前盘上没有，这是硬前置，不是可选）。
- 判据：同参数下，RigLogic 输出关节矩阵 vs 现有骨表，**逐骨最大偏差 < 1cm 且 90% 骨 < 2mm**；
  若偏差大，说明现有表是近似，把偏差写成报告再决定是否切换。
- 风险：Flax 插件 native 编译链、移动端二进制、`.dna` 打包与热更、GPL/MIT 合规（MIT，可商用）。
- 若 spike 失败：结论写死"RigLogic 不移植"，回到 P1/C5 打磨，不再反复试。

### P3 规模化（等产品口径，不抢先做）

- C6 LOD 资产 → C7 preset 混合 → C8 服饰槽/人群（先要同屏 NPC 目标数与是否需要布料）。

### P4 资产适配收紧

- C5：18 条材质规格逐条给"落点 / declined / 待定"，把 11 条灰的清零；
- 贴图导出改成"单程 + 清单校验"（`Head_Material_Spec.json` 已有 13 条 Flax 路径，缺校验脚本 `VerifyMakeupMasks.py`）。

## 5. 明确不做的（避免重走）

| 不做 | 理由 |
|---|---|
| TS-1.3 神经纹理合成 | 闭源，投入无上限 |
| Groom 发丝渲染 | Flax 无载体，DCC 导出也不含 groom |
| markerless 全身动捕 | ML 链，非工程可控 |
| Mesh to MetaHuman | 依赖 Epic 数据库 |
| 原生 ISKM 人群 | 引擎不具备，只能降级替身 |
| 用 `Editor.Import` 重导生产头 | 会换 GUID，历史已踩（口径：加载优先、GUID 回退） |

## 6. 口径提醒（写给下一次的自己）

1. **1262 ≠ 回归**：4 红里有 3 条是缺夹具，1 条是真悬空引用。缺件的断言应显式标"未跑"，不要算进"通过率"。
2. **能力与证据要分开报**：能力今天还在（运行时绿），证据链今天断了（生成/抽取不可重放）。
3. **"适配 UE 资源"这句话，今天只能说到"吃导出物"**：吃 DCC Export 的描述 JSON + FBX + 贴图组可以；
   吃 `.dna` 要等 P2；吃 groom/服装，5.8 的导出包里本来就没有。
4. **别把提案当完成**：本文 P0–P4 全部是待办，盘上代码未动。

## 7. 今天就能开的第一批（4 件，互不阻塞）

```bash
# 1) 现状复核（已有读数，重跑确认）
dotnet run --project Tools/MetaHumanVerify/MetaHumanVerify.csproj -c Debug     # 1262/4/7

# 2) 内嵌表反解 → 确认模板源可无损恢复
#    读 Core/MetaHumanBakedTables.cs 的 Base64 → 写回临时目录 → 与 Content/Templates/*.json 比字节

# 3) 重建烘焙器（P0.1），跑通「改 JSON → 重烘 → 同源断言绿」

# 4) 清 guai_monster.prefab 悬空引用（P0.3），让资产门 0 悬空
```

外部依赖只有一条：**P2 需要一份 MetaHuman Creator 的 DCC Export（head.dna + body.dna）**，
本地 UE 安装的 MetaHuman 插件内容已不在（只剩 `Intermediate` 构建残留），Fab 的 OpenRigLogic Sample Content 可作替代来源。

## 8. P0 执行结果（2026-12-06 当天闭环）

### 8.1 模板烘焙工具链重建

新增 `Tools/MetaHumanBakeTables.py`（生成 / `--check` / `--extract` 三种模式）。判据与读数：

| 判据 | 读数 |
|---|---|
| 与盘上 `MetaHumanBakedTables.cs` 逐字节同源 | `--check` **首次即 PASS**，九份合计 **1,152,578 字节** |
| 重烘幂等 | 生成一次后 `git diff --stat` **为空** |
| 模板源可无损反解 | `--extract .dbg/mh_extract` → **9/9 一致** |

被固化的口径（都是这次踩出来的，写进脚本注释）：

- 模板盘上是 **CRLF**、内嵌是 **LF**：不归一化，字节数就对不上。`Template_Face_Archetype.json` 是唯一本身就是 LF 的一份
  （719111 两边相等），最容易让人误判"不用归一化"。
- Base64 每行 **4096 字符**，除末行外以 ` +` 结尾；`BakedTotalBytes` = 九份归一化后字节之和。
- 仓库 `core.autocrlf=true`：生成器**沿用工作副本行尾**写回、`--check` **归一化行尾后再比**；
  否则一次 checkout 就会把整文件报成差异。

### 8.2 今天那条"悬空引用"，是门禁自己错了

- 门禁用 `new Guid(bytes[28..44])`（**.NET** 字节序）解析 `.flax` 头 GUID。
- Flax 的 `Guid` 是 **4 个 `uint32`**（`Source/Engine/Core/Types/Guid.h` 的 union：A/B/C/D），
  `Guid::ToString("N")` 就是四个 uint32 各打 8 位十六进制（`Guid.cpp:14`）。
- 实测 `guai.flax` 头字节 `58 2d d2 5e | 2c 7f e4 43 | 88 18 ab 7a | 91 62 55 e0`：
  - Flax 口径 → `5ed22d5843e47f2c7aab1888e0556291`（**正是预制体引用的值，引用是对的**）
  - .NET 口径 → `5ed22d587f2ce4438818ab7a916255e0`（对不上任何真实资产）
- 所以旧断言只认「某个已删脚本用 .NET 口径写出来的错误拼法」。改判后真相是 **2 份**预制体真的悬空：

| 预制体 | 盘上的字符串（错） | 真实 Flax GUID | 本应指向 |
|---|---|---|---|
| `CharacterRoot-1.prefab` | `cd903411b6f14e55a210a5f6036851d5` | `cd9034114e55b6f1f6a510a2d5516803` | `Character_1.flax` |
| `MH_TemplateBaseMats.prefab` | `510c7bce30f84821b19538396cf21276` | `510c7bce482130f8393895b17612f26c` | `head.flax` |

- 修法：门禁加 `ReadFlaxAssetId()`（4×uint32 小端），两份预制体改指真实 GUID。
  这两份的错误来源是 `RepairCharacterPrefabModels.py`（已不在盘、不在 git），它当年就是用 .NET 口径修的。

### 8.3 缺件断言改成显式"未跑"

三处 `True(false, "缺件…")` → `Skip("…缺件（未跑）…需从 … 重抽 / 重建")`：
DNA 两条（morph 名录、身体量程）与掩码校验脚本一条。
理由：**缺件不是缺陷，但也不能算通过**；一直红着会训练人忽略红。

### 8.4 收尾读数

`1262 / 4 / 7` → **`1263 / 0 / 10`**，10 条跳过逐条点名缺件与恢复路径（不再是"环境问题"四个字）。

### 8.5 P0 范围外、留给 P1/P2 的

- DNA 源链（`docs/metahuman/dna/`）依旧不在盘 → P2-0 的前置，见
  `docs/MetaHuman_RigLogic对接_A-B方案_2026-12-06.md`。
- `VerifyMakeupMasks.py` 未重建：要先定"掩码质量"判据（非空 / 覆盖率阈值），否则重建出来也是空跑。
- 编辑器若缓存了旧 GUID，需清 `Cache/AssetsCache.dat` 再启动才会重新解析这两份预制体。

## 9. P1 程序化待机层（2026-12-06 16:2x，不依赖 DNA）

**新增** `Source/MetaHuman/Core/MetaHumanIdleExpression.cs`（纯逻辑，无 Flax 依赖）：
眨眼 / 微扫视 / 呼吸三类待机贡献，由 `Advance(deltaSeconds)` 单向推进。

| 口径 | 实现 | 为什么 |
|---|---|---|
| 确定性 | 时间只由 Advance 累加；随机用内部 LCG（seed 可设） | 离线断言能逐帧复算；不用 System.Random（跨版本不稳） |
| 眨眼包络 | 闭合 40% / 张开 60%，两段 smoothstep 在 t=0.4 峰值 1、导数 0 | 原 `UpdateAutoBlink` 的对称正弦闭合/张开同速，不像真人 |
| 左右眼 | 右眼延迟 min(40ms, 20% 时长) | 避免机械同步，固定量不随机，仍可复算 |
| 微扫视 | LCG 选四方向，幅度 ≤ 0.015cm（Y 半幅），间隔 1.8–4.5s | 默认关，需显式给 `FACIAL_L/R_Eye` 骨名 |
| 呼吸 | 定点低频正弦，周期 4s，幅度 ≤ 0.01cm | 默认关，需显式给骨名；不用随机避免长时间漂移 |
| History | 只产出 control 值 + offset 字典，走 `PushExpression` | Session.Commit 才写 History；待机层每帧重算，不进回溯 |

**接入** `Runtime/MetaHumanFaceAnimator.cs`：
- 保留 `AutoBlink` / `BlinkIntervalMin/Max` / `BlinkDuration` 作为配置源（不改序列化数据），每帧同步进 `_idle`；
- 删除旧 `UpdateAutoBlink`（对称正弦）与 4 个私有字段，无残留引用；
- `_idle.Offsets` 在 `_layered` 循环之前并入 `_offsets`，显式动画/manual 可覆盖；
- 微扫视/呼吸默认关（`IdleSaccade=false` / `IdleBreath=false`），不给骨名绝不写。

**验证**：
- 离线门禁新增 `TestIdleExpression`，**2829 通过 / 0 失败 / 10 跳过**（新增约 1566 项逐帧断言：值域、单调性、确定性、Reset 复现、幅度上限、负时间步拒绝）。
- Flax 客户端 `Editor.Windows.Debug` 构建 **0 error**（389 个既有警告）；`MetaHuman.CSharp.dll` Debug/Development 均重编。

**未做（如实）**：真值来源只有现有 7 条表情通道；音频包络驱动 jaw 没做——P1 原计划里的 wav 能量包络要先定"哪路音频"（角色语音 / 全局 BGM），避免驱动错源。
