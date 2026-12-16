# MetaHuman：UE5 → Flax 资产导出与落地（2026-12-12 实跑）

> 承接 `MetaHuman身体资产_导出检查单.md`（该文的五条验收标准）。本文只写今天在盘上、能复跑的东西：
> 导出管线四个脚本、实测数字、踩到的坑，以及已经落到 Flax 里的资产。
> 环境：UE **5.9.0-60738873**（`C:\Works\MetaHuman` 官方 MetaHuman 样例工程，Ada/Taro）+ Flax 1.13（编辑器内桥 `localhost:21901`）。

## 0. 结论

1. **身体几何这次是对的**：`f_med_nrw_body_preview` 导出 32,334 顶点 / 60,816 三角面，骨架 head 骨 143.36cm、颈 132.99cm，
   网格顶 130.9cm —— 与骨架同一度量系，不再有「网格 0.67×」问题；离屏渲染十指齐全、无悬浮手、无拉丝。
2. **权重合规**：导出时每顶点 12 影响（UE 允许 12，glTF 只认 4 组），已压到 **4 影响、权重和 0.996–1.008**（uint8 量化误差）。
3. **脸部 821 个 blendshape 带名字进引擎**（`head_lod0_mesh__brow_down_L` 这一套，与插件 `Ue_Morph_To_Gui_Map.json` 的键完全一致）。
4. **真皮肤贴图**：BodyBaseColor / Normal / Cavity / Roughness 从 UE 直接导出（原 8K，落盘 4K），身体渲染出肤色与内衣细节。
5. 生产口径已切到新资产（`EquipmentDatabase.TemplateSkinnedBodyModelPath`），`MetaHumanGameGate` 编译门 **0 error**。

## 1. 管线（四个脚本）

| 环节 | 脚本 | 跑法 |
|---|---|---|
| UE 侧导出 | `Tools/ue_mh_export.py` | `UnrealEditor-Cmd.exe C:/Works/MetaHuman/MetaHuman.uproject -ExecutePythonScript=...ue_mh_export.py -DisablePlugins=Fab -unattended -nosplash -nop4 -nullrhi -stdout` |
| morph 名录 | `Tools/ue_mh_dump_morphs.py` | 同上换脚本名 |
| GLB 体检/修数据 | `Tools/mh_glb_doctor.py` | `python Tools/mh_glb_doctor.py inspect|fix4|inject ...` |
| 灌进 Flax | `Tools/mh_apply_to_flax.py` | `python Tools/mh_apply_to_flax.py import|verify|render|bindhead` |

产出目录：`Output/mhbaked_ue59/`（`body/` `face/` `body_preview/` `textures/` `textures_4k/` `fixed/` `manifest.json` `export_log.txt`）。

## 2. 实测数字

| 资产 | 顶点 | 面 | 骨骼 | morph | 高度（head 骨 / 网格顶） | 权重和 |
|---|---|---|---|---|---|---|
| `body_preview/f_med_nrw_body_preview.glb` | 32,334 | 60,816 | 354→导入 254 | 0 | 143.36 / 130.92 cm | 0.996–1.008 |
| `face/Ada_FaceMesh.glb`（LOD0） | 24,408（prim0） | — | 875→导入 484 | **821（有名）** | 143.36 / 159.14 cm | 0.996–1.004 |
| `body/f_med_nrw_body.glb` | 13,164 | — | 354→214 | 0 | 143.36 / 96.56 cm | 0.996–1.004 |

`f_med_nrw_body` 只有 96.5cm 且**不含躯干**（四肢壳），与 `EquipmentDatabase` 里 10 月的注释一致：
完整身体只有 `f_med_nrw_body_preview`。所以身体默认用 preview，不要用 `f_med_nrw_body`。

## 3. 这次踩到的坑（都会静默失败，不会报错）

| # | 现象 | 根因 | 处置 |
|---|---|---|---|
| 1 | 脚本一行没跑，进程直接退出 | 样例工程 `Fab` 插件缺模块 → 弹模态框 → `EngineExit()` | 命令行加 `-DisablePlugins=Fab` |
| 2 | `-run=pythonscript` 什么都不执行 | 该 commandlet 在本版本不认 `-script=` | 改 `-ExecutePythonScript=<绝对路径>` |
| 3 | `Class 'GLTFExporter' is abstract` | 5.9 里 GLTFExporter 是抽象基类 | 用 `GLTFSkeletalMeshExporter` |
| 4 | 导出来 130 米高的巨人 | `export_uniform_scale` 是 **Float**（不是 bool）；UE 单位 cm、glTF 是 m | 给 `0.01` |
| 5 | morph 一条没有 | 脸按 LOD1 导出 → LOD1 没有 target（2.4MB/0 形状；LOD0 693MB/821 形状） | 脸固定 LOD0 |
| 6 | 821 个形状全是匿名 | 5.9 导出器不写 `mesh.extras.targetNames` | `ue_mh_dump_morphs.py` 取名录 → `mh_glb_doctor.py inject` 注回 |
| 7 | 手飞在身体两侧 | `JOINTS_1/2` 超集 + 权重和最大 6.675 | `mh_glb_doctor.py fix4`（压 4 + 归一 + 超集清零） |
| 8 | 连续改同一材质多个参数，先改的那几条**被后一次保存回退** | `material_set_param` 走编辑器材质窗口保存（`savedVia:editor-window`），窗口 surface 可能带着旧快照 | 每次改完再读一遍：回执 `valueBefore == valueAfter` 才算落盘；`bindhead` 就是按这个写的 |
| 9 | 按"和 UE 同名"把 3 路掩码改指 UE 原图，等于改掉既有妆容/胡茬 | 那 3 路（`EyeLipstickMask` / `BakedGroomRootTipGradientRegionMasks` / `BakedGroomAttributeMap`）被刻意指到派生掩码 | 先看 `valueBefore` 再用回执原值回滚，见 §5.5 |

## 4. 已经落到 Flax 的资产

```
Content/Character/MetaHuman_Ada/
  f_med_nrw_body_preview.flax     32,334 顶点 / 280 骨 / 1 材质槽（MH_Body2）
  Ada_FaceMesh_named.flax         876 节点 / 484 骨 / 821 named blendshape / 1 材质槽（MH_Head_New）
  f_med_nrw_body.flax             四肢壳，仅留作对照
  Textures/body_{basecolor,normal,cavity,roughness}.flax   4K
  MI_AdaBody.flax                 基于 MH_Body2 的实例
```

- 身体材质槽已指到 `Content/Character/Materials/MH_Body2.flax`（该材质的 `BodyBaseColor` 默认值本来就连着
  `Content/Character/Skin/BodyBaseColor.flax`，正是同一张 UE 贴图，所以渲染直接出肤色）。
- ~~`EquipmentDatabase.TemplateSkinnedBodyModelPath` → `Content/Character/MetaHuman_Ada/f_med_nrw_body_preview.flax`~~
  **2026-12-12 已回退**：这具新资产导入后只有 **254 根骨**（同拓扑的 `Ada_BodyPreview4.flax` 是 **282 根**），
  少的 28 根全是 `ankle_*` / `clavicle_out_*` / `*_side_inn|side_out_*` / `*_metacarpal_slide_*` / `thumb_02_in_*`
  这类矫正与滑动骨。GLB 侧几何、权重、关节名与旧资产逐项一致（32,334 顶点、342 关节、顶点骨索引逐位相同），
  所以缺陷只在「导入后的骨架」——静止站姿看不出来，一挂动画图或 GASP，肩、手、脚就被拉成尖刺（实机复现）。
  生产路径已改回 `Content/Character/MetaHuman_Conform_Topology/Ada_BodyPreview4.flax`。
- 导入门禁（同一轮新增）：`python Tools/mh_apply_to_flax.py checkskeleton --model <flax>` 按骨名与
  `Tools/mh_body_skeleton_baseline.json`（282 骨基线）逐根比对，缺骨即非零退出；`import` 与 `verify` 动作
  内部也默认跑这道门，缺骨资产直接红、不再静默上线。基线重生成：`... baseline --model <已验收资产>`。
- `MetaHumanGameGate` 编译门 **0 error**（22,678 条既有 warning，非本次引入）。
- 客户端要在游戏里看到，仍需按常规跑一次 `scripts/build-client.ps1`（编辑器占着 dll 时不构建）。
- 2026-12-12 续：新脸模导入后槽 0 是 glTF 自动生成的空壳 `JoinedMaterial_#1.flax`，
  已用 `model_material_slots_assign(apply=true)` 改指 `MH_Head_New.flax`；
  `model_offscreen_render` 出图 `Output/mh_face_ue_verify.png` 能看到肤色/眼/眉（484 骨走离屏通道没有再撞 `#76`）。

## 5. 未完成 / 未验证（如实）

1. **没有 PIE 目视**：只到「离线数字绿 + 离屏渲染图绿」。当时 484 骨的头部走不了编辑器内预览（`#76` 骨骼缓冲断言：
   484×48×2=46464B > 32KB 冷缓冲，上限约 341 骨）。**2026-12-12 复测有反转**：`model_offscreen_render`
   对 484 骨的新脸模（`Ada_FaceMesh_named.flax`）出图成功（`boneCount:484`，`Output/mh_face_ue_verify.png`），
   所以这条限制至少对离屏通道已不成立；PIE 目视仍未做。
2. **morph 未在渲染里生效**：资产里 821 个形状有名（`model_inspect`/导入回执都读得到），但
   `model_offscreen_render` 的 `morph` 参数加 `head_lod0_mesh__eye_blink_L=1` 渲染看不出闭眼 ——
   该通道只对预览 Actor 改权重，不等于运行期 `AnimatedModel` 通路。要证这条得走 PIE + `MetaHumanMorphBridge`。
3. ~~模板 morphCatalog 与新资产不同源~~ → **2026-12-12 已修（含两处口径错）**：
   - 真身不是"没接"，而是**核账只量了一族**：模板写 `.dna` 形变族名（`head_wm1_blink_L`），
     资产里是 UE 网格族名（`head_lod0_mesh__eye_blink_L`），`MetaHumanBinding.Bind` 按字面比 ⇒ 报「命中 morph 0 / 缺 37」，
     而运行期写回端一直走 `MetaHumanMorphBridge`（实读：已写 33 / 经表翻译 33）。
     修法：`Bind` 增加可选 `resolveMorph` 委托，由 Runtime 侧 `MetaHumanRigBinder.MorphResolver()` 接上
     与写回端同一套桥（.dna 表 + UE 表 + warp→形状表）。编辑器核账、装载诊断、引擎自检三处共用。
     回执新增 `bridgedMorphs / bridgedMorphPairs`，"经翻译命中"与"同名直连"分开报。
   - 4 条 `head_wm13_lips_*`：控制表里它们是 **22 个唇部控制共同驱动的聚合形变**（lipsBlow / lipsPressU /
     lipsTogetherU,D / lipSticky / lipsTowardsTeeth / lipShift / lipsRoll…），UE 侧没有单一同义形状。
     经用户拍板接成四角齐全的 `mouth_lipsTighten_*`，在 `Warp_To_Shape_Map.json` 里记为 `basis: "authored"`
     （该档位同时加进 `MetaHumanWarpShapeMap.Validate` 的白名单），note 写明依据与回退方式 —— 待美术目视确认。
   - 模板形状名录**回填到 821 条原子形状**（`metahuman_template backfill` + `save`）：
     名录 37 → **858**（37 条 .dna 族名 + 821 条资产真名：700 条 `head_lod0_mesh__…`、
     76 cartilage、41 teeth、4 眼），参数 605 → **1426**，`Group` 统一 `advanced`；
     `Tools/MetaHumanBakeTables.py` 重烘内嵌表（`--check` PASS，10 份合计 2,477,352 字节）。
     创角面板的排除前缀从 `morph.head_` 放宽到 `morph.`（否则新增的一百多条怪名字会混进页签）。
5. **头部材质贴图：原判「未接」是错的，实为已接**（2026-12-12 复核）。
   `python Tools/mh_apply_to_flax.py bindhead` 逐参数回执 `valueBefore == valueAfter`，12 路全部命中：
   `Color_MAIN / Color_CM1..3 / Cavity_MAIN / Roughness_MAIN / Normal_MAIN / Normal_WM1..3 / Normal_MICRO /
   FoundationBlusherMask` → `Content/Character/Skin/Face*.flax`（与本次 UE 导出同源、同分辨率：
   颜色 2K、法线/Cavity 8K、粗糙度 4K）。另有 **3 路是刻意不接 UE 原图**的，别再"顺手补齐"：
   - `EyeLipstickMask` → `MakeupMasks_Ada.flax`（多路妆容合并掩码，不是单通道唇部掩码）
   - `BakedGroomRootTipGradientRegionMasks` → `StubbleMask_Ada_v2.flax`（派生胡茬掩码，供 `Skin_Stubble`）
   - `BakedGroomAttributeMap` → `Skin/Masks/T_head_wm13_msk_01.flax`（WM1.3 掩码，备用）
   踩坑记录：本轮一度按 UE 参数名把这三路也改指原图，等于改掉既有妆容/胡茬行为，已按回执 `valueBefore` 逐条回滚。
   ⇒ 结论：**改材质参数前先看 `valueBefore`，不要把"和 UE 同名"当成"该指 UE 原图"。**
6. **Groom 发丝 / 睫毛 / 眉毛**：Flax 无载体，本次未导（旧结论：明确不做）。
7. **无效滑杆的 UI 标注**（2026-12-12 新增）：`MetaHumanCharacter` 装载期逐参数记
   "在哪几具写回资产里写不出来"，全都不行才算无效（`IsParameterServable` / `UnservableParameterCount`）；
   创角面板把这类滑杆标灰 + 后缀「（无目标）」+ 禁用，状态行报总条数。
   踩过的坑：**照搬模板声明的名字去核账会报假阴性**（见第 3 条），所以这套判定必须走同一条跨族桥。

## 6. 复跑命令

```bash
# 1) UE 侧导出（约 2 分钟，脸 LOD0 会写 693MB）
"C:/Program Files/Epic Games/UE_5.9/Engine/Binaries/Win64/UnrealEditor-Cmd.exe" \
  "C:/Works/MetaHuman/MetaHuman.uproject" \
  -ExecutePythonScript="C:/Works/GitHubProjects/HundunWorld/Tools/ue_mh_export.py" \
  -DisablePlugins=Fab -unattended -nosplash -nop4 -nullrhi -stdout

# 2) morph 名录
... -ExecutePythonScript=".../Tools/ue_mh_dump_morphs.py" ...

# 3) 体检 / 压 4 影响 / 注名字
python Tools/mh_glb_doctor.py inspect Output/mhbaked_ue59/body_preview/f_med_nrw_body_preview.glb
python Tools/mh_glb_doctor.py fix4 Output/mhbaked_ue59/face/Ada_FaceMesh.glb Output/mhbaked_ue59/fixed/Ada_FaceMesh.glb
python Tools/mh_glb_doctor.py inject Output/mhbaked_ue59/fixed/Ada_FaceMesh.glb \
       Output/mhbaked_ue59/fixed/Ada_FaceMesh_named.glb Output/mhbaked_ue59/morph_names.json Ada_FaceMesh

# 4) 导入 + 验几何 + 出图
python Tools/mh_apply_to_flax.py import
python Tools/mh_apply_to_flax.py verify --model Content/Character/MetaHuman_Ada/f_med_nrw_body_preview.flax
python Tools/mh_apply_to_flax.py render --model Content/Character/MetaHuman_Ada/f_med_nrw_body_preview.flax

# 5) 头部 12 路贴图接线复核（幂等：回执 valueBefore 必须等于 valueAfter）
python Tools/mh_apply_to_flax.py bindhead
```
