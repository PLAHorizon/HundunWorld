# MetaHuman 表情链 / 导入链 / 材质落点：本轮落地（2026-12-11）

> 接 12-06 的 `MetaHuman对标UE5.8_功能补全分析` 与 `MetaHuman_RigLogic对接_A-B方案`。
> 本文只写今天在盘上能复跑的东西；每条都带命令与读数，做不到的写在 §5。

## 0. 一句话结论

12-06 已经把「UE 真求值」的量尺（OpenRigLogic + `rigprobe --sweep`）跑通了，但结果只躺在 `.dbg/`。
本轮把量尺的结果**接回产品**：raw 控制 → 关节的实测增量变成了模板里的一张表，运行期按 UE 的链路
（GUI→raw→关节）真驱动，表情控制的有效落点从 **7 条手工通道** 扩到 **153/174**。
另外补了两处工程缺口：编辑器能判定 `.dna` 同代（不再拿别的骨架的 DNA 出数写产品），
头部材质 18 条参数从「4 有落点 + 11 条灰」变成「18 条逐条有判定」。

## 1. 表情链：raw → 关节（本轮主体）

### 1.1 新增的东西

| 产物 | 作用 |
|---|---|
| `Tools/MetaHumanRawJointDrive.py` | 读 `rigprobe --sweep` 的 TSV，按「只保留模板骨架里存在的骨」过滤后生成模板表；`--check` 校验同源 |
| `Content/Templates/Raw_Joint_Drive.json` | **221 条 raw / 5439 根骨**的实测驱动（542,814 字节），每条骨带 `r:[rx,ry,rz]°` 与 `t:[tx,ty,tz]cm` |
| `Core/MetaHumanRawJointDrive.cs` | 表的解析与按 raw 名索引（点号/下划线两种写法归一） |
| `Core/MetaHumanSolver.cs` | `MetaHumanBoneOp` 新增 `LocalTranslate` / `LocalRotation`；新增 `MetaHumanRigJointDelta` |
| `Core/MetaHumanTypes.cs` | `MetaHumanQuat.FromEulerDegrees`（XYZ 顺序） |
| `Runtime/MetaHumanFaceAnimator.cs` | `ApplyRawJointDrive` + 三个诊断计数（`RigDriveControlsLastPass` / `RigDriveBonesLastPass`） |
| `Runtime/MetaHumanAppearanceApplier.cs` | 父骨空间的增量落地（平移按父朝向换轴、旋转绕骨自身原点） |
| `Runtime/MetaHumanTemplateStore.cs` | `RawJointDrive` 装载（散文件优先、内嵌兜底、都缺才报错） |

### 1.2 口径（都是踩出来的，别改）

1. **列序**：`sweep.tsv` 的数值从第 4 列（下标 **3**）开始。早先 `Tools/MetaHumanSweepExtract.py`
   用下标 4，整表错位一列（把 `rx` 当 `tz`）——所以本轮生成器**不读那份 JSON，直接从 TSV 重算**。
   体检读数：修正后单条 raw 取 1 时最大旋转 73.57°、最大平移 2.913cm，落在人脸可信区间；
   错位版本会给出「平移 73cm」这种一眼假的数。
2. **只留我方骨架的骨**：Ada 有 865 关节，模板骨架是 363 根。过滤后 31,885 条骨记录里丢掉
   21,062 条（骨架外）+ 535 条（阈值以下），保留 7,075 条，再按 `score = max|rot| + 10·max|trans|` 取 top-32、
   按 raw 归并 → 5,439 条。**不这么做的后果**：写回端只会把它们记成 `skipped`，日志看着"有数据"、脸上没变化。
3. **两条骨通路的坐标系不同，不能混**：
   - `Expression_Rig.json` 的手工通道是**模型空间绕支点**（眼睑绕眼球中心转，实测过）。
   - riglogic 的关节增量是**父骨空间**（平移在父骨轴上、旋转绕骨自身原点、轴取父骨朝向）。
   混写的典型症状是方向对、量级对、骨整体飞走。
4. **手工通道优先**：眨眼/上下眼睑/张口这 7 条在 `Expression_Rig.json` 里有专门实测的表，
   它们按设计**跳过** raw 驱动（`skipJointDrive`）；否则同一动作在骨上动两遍（眼睑 110°+40°）。
   同理，控制表里"沿控制轴整块平推所有 Joints"的旧粗落点，在 raw 驱动已经承重时也不再叠。
5. **旋转合成顺序 = XYZ**：riglogic 的真实顺序在 DNA 的 behavior 里（`tdm::rot_sign` / `rot_seq`），
   探针没取。三轴同时非零的骨会有几度内偏差，如实写在表的 `rotationOrder` 字段里，不假装精确。

### 1.3 覆盖读数（可复跑）

| 指标 | 12-06 | 今天 |
|---|---|---|
| `Expression_Rig` 手工通道 | 7 | 7（不变，仍是例外优先） |
| 174 条 GUI 控制里能落到骨上的 | 98（47 关节 + 43 morph + 8 占位） | **153**（+72 条原本 `unresolved` 的控制被救回） |
| 251 条 raw 里有实测骨驱动的 | 0 条进产品 | **221**（30 条在 Ada 里没有：舌 4 组 + 唇厚薄 8 条等） |
| 落在模板骨架外的骨 | — | **0**（生成器过滤 + 门禁逐条断言） |

### 1.4 复跑命令

```bash
# 1) 有 rigprobe 就能重跑实测（DNA 换了要重跑）
.dbg/rigprobe/rigprobe.exe --dna .dbg/OpenRigLogic/sample/Ada.dna --sweep > .dbg/riglogic_ab/sweep.tsv

# 2) 重生成驱动表（只保留当前模板骨架里的骨）
python Tools/MetaHumanRawJointDrive.py
python Tools/MetaHumanRawJointDrive.py --check    # 必须 PASS

# 3) 重烘内嵌表（10 份，1,695,392 字节）
python Tools/MetaHumanBakeTables.py
python Tools/MetaHumanBakeTables.py --check       # 必须 PASS
```

## 2. 导入链：编辑器能判 `.dna` 同代了

`Source/MetaHumanEditor/MetaHumanDnaProbe.cs`（新增）+ 窗口新增 **④ DNA 同代校验** 与 **表情链自检**：

- `ResolveProbePath`：显式路径 → 按仓库布局找 `.dbg/rigprobe/rigprobe.exe`（缺失时给构建命令，不静默）。
- `Run`：`rigprobe --dna <file> --names`，120 秒超时，解析 `key=value` 头 + `gui/raw/joint` 名录。
- `Compare`：判据写死 —— **raw 覆盖 ≥ 98% 且关节覆盖 ≥ 98% ⇒ 同代**；否则明写
  「不要拿它的 sweep 结果写回产品表」。同代时直接给下一步命令。
- `ExpressionChainReport`：数 174 条控制里多少条有 raw 驱动、多少条原本无落点、多少条骨的骨架对不上。

实测样例（Ada.dna）：`gui=168 / raw=258 / joints=865 / blend=687 / lod=8` → 判**不同代**，
控制表 raw 命中率不足、关节名录缺 5 根舌骨——这正是 12-06 那条「不能用 Ada 做真 A/B」的判定被固化进工具。

## 3. 材质与量产：18 条逐条有判定

`Content/Templates/Head_Material_Spec.json` 每条参数新增 `channel`：

| 档位 | 条数 | 含义 |
|---|---|---|
| `parameter` | 4 | 有运行时参数通道：`Skin_Roughness`、`Skin_Redness`（消费 FoundationBlusherMask）、`Skin_Stubble`（消费 groom 掩码派生）、`Lipstick`（唇妆，掩码走 `LipMask_Ada.flax`） |
| `material-graph` | 3 | 预期由 MH_Head 材质图静态采样（`Color_MAIN` / `Cavity_MAIN` / `Normal_MAIN`）。**材质资产当前不在盘上**，属手工步骤，措辞已如实写进 detail |
| `declined` | 11 | 带理由的刻意不做：CM1..3 与 WM1..3 卡在层间混合链、`Normal_MICRO`/`HighlightsMask`/`SecondaryColorsTexture`/`Normal_BAKED` 是共享库未导出或 UE 着色器工具贴图、`BakedGroomAttributeMap` 无消费方 |

新品量产入口补了一个洞：`MetaHumanCharacter.BlendPresets(a, b, weight, label)`
（会话层早就有 `Session.BlendPresets` 且已门禁覆盖，缺的只是角色这层的转发；
没有它，NPC 按谱系插值就只能绕过角色去摸 Session）。

## 4. 门禁读数

| 项 | 12-06 收尾 | 今天 |
|---|---|---|
| `dotnet run --project Tools/MetaHumanVerify` | 2829 / 0 / 10 | **2856 / 0 / 10** |
| `python Tools/MetaHumanBakeTables.py --check` | PASS（9 份 1,152,578 字节） | **PASS（10 份 1,695,392 字节）** |
| `python Tools/MetaHumanRawJointDrive.py --check` | — | **PASS（221 条 / 5439 根骨）** |
| `dotnet build Tools/MetaHumanCompileCheck` | 0 error（Newtonsoft 缺失时会红） | **0 error / 0 warning** |
| `dotnet build Tools/MetaHumanEditorCompileCheck` | 同上 | **0 error / 0 warning** |

新增断言（18 条）：驱动表骨名 ⊆ 模板骨架、`kept` 与条数一致、量级在可信区（≤90°/≤5cm）、
点号与下划线归一后同一条、查不到返回 null、控制覆盖下限（≥150 条 / 原本无落点里 ≥65 条救回）、
`FromEulerDegrees` 与绕轴角等价、`BoneOp` 只有局部旋转时不算恒等、角色层 `BlendPresets` 必须转发到 Session、
材质 18 条逐条判定（档位合法 / declined 带理由 / parameter 点名的是模板里真有的目标）。

顺手修的两处构建门缺陷（本轮之前就红着）：
`Tools/MetaHumanCompileCheck` 与 `Tools/MetaHumanEditorCompileCheck` 都没引 Newtonsoft，
门会在 `MetaHumanFaceTrackingReceiver.cs` 上报 CS0246 —— 那不是本次改动带来的，但会让门永远红。

## 5. 没做 / 没验证的（如实）

1. **没有目视验证**：本轮只到「编译 0 error + 离线断言绿」。脸的观感（表情幅度、左右对称、是否抽搐）
   必须在 Flax 编辑器里跑一次 PIE 才算数；旋转合成顺序（XYZ）与父骨空间假设的误差也只会在那里现形。
2. **`rigprobe --sweep` 用的是 Ada.dna（不同代）**：所以这张表是「同族骨架的实测近似」，
   不是同代真值。拿到同代 `head.dna`（DCC Export / Fab 5.8 样例）后重跑 §1.4 的三条命令即可替换，
   生成器与门禁都不用改——这也是本轮把生成器写成可复跑脚本的原因。
3. **30 条 raw 在 Ada 里没有**（舌 4 组、唇厚薄 8 条等）：它们继续走 morph 或粗落点，没有硬造数据。
4. **材质混合链**（CM1..3 混 BaseColor、WM1..3 混 Normal）仍是未支持项：那要在 Flax 材质图里搭链，
   不是改 JSON 能解决的，所以 11 条按 declined 记账，而不是标成"待办"混在灰条里。
5. **音频驱动口型**仍未做（P1 遗留）：要先定驱动源是角色语音还是全局 BGM。

## 6. 给下一次的提醒

- 改 `Raw_Joint_Drive.json` 之后**必须**跑 `python Tools/MetaHumanBakeTables.py`，否则门禁的同源断言立刻红
  （这是设计如此：内嵌与散文件分叉意味着 cooked 包与编辑器看到的不是同一张表）。
- 加一张新模板表要同时改三处：`Tools/MetaHumanBakeTables.py` 的 `FILES`、
  `Tools/MetaHumanVerify` 里 `TestBakedTables` 的「文件清单 / 内嵌属性清单」平行数组、以及 `MetaHumanTemplateStore` 的装载属性。
- 别把「骨架外的骨」当成"最多记个 skipped"：写回端 `_faceOnly` + 索引解析失败会把整根骨静默丢掉，
  所以生成器必须在**生成期**按当前骨架过滤，而不是运行期兜底。
