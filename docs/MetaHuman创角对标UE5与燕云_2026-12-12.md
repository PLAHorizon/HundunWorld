# MetaHuman 创角：对标 UE5.8 审计与燕云式补全（2026-12-12）

> 承接 `MetaHuman对标UE5.8_功能补全分析_2026-12-06` 与
> `MetaHuman对标UE5.8_表情链与材质落点_2026-12-11`。
> 本文只写今天在盘上、命令里能复跑的东西；没做的写在 §5。

## 0. 一句话结论

功能面（参数、求解、回溯、发布、同步）此前已对齐；今天补的是**玩家看得见的两个入口**：
「妆容」独立页签与「捏脸码」导入/导出（含可撤销的会话应用），并修掉一处一直在红的编译门。
离线门从 **2856/0/10 → 2888/0/10**，三个编译门 0 error。

## 1. 今日基线（实跑）

| 项 | 读数 | 来源 |
|---|---|---|
| 离线纯核门 | **2888 通过 / 0 失败 / 10 跳过** | `dotnet run --project Tools/MetaHumanVerify/MetaHumanVerify.csproj -c Debug` |
| 插件编译门 | 0 warning / 0 error | `dotnet build Tools/MetaHumanCompileCheck -c Debug` |
| 捏脸面板编译门 | 0 warning / 0 error | `dotnet build Tools/MetaHumanUIGate -c Debug` |
| 模板规模 | 脸 605 / 身 30，合计 635 条参数、1665 条效果 | `Template_*.json` |
| 表情落点 | 174 条 GUI 控制里 153 条可落到骨/morph | 12-11 生成的 `Raw_Joint_Drive.json` + 门禁 |
| 妆容参数 | 6 条（口红/眼妆/腮红 + 三条冷暖） | `Kind=Makeup` |

## 2. 对标 UE5.8（创角相关，只列判定）

| UE5.8 能力 | 本项目 | 判定 |
|---|---|---|
| 头部 GUI/raw 双通道、区域混合 | 605 参数 + 174↔251 映射 | 对齐（无 PCA identity） |
| 面部表情控制（CTRL_expressions） | 153/174 有落点，手工 7 条优先 | 近似 |
| BodyAttribute（围度/身高） | 30 条骨骼缩放/位移，身高走根骨 Y | 近似 |
| Presets：Add / Select / **Blend** | API 全有（`Session.BlendPresets`、`Character.BlendPresets`），界面只暴露 Select | 部分 |
| 妆容 / 唇部掩码 | 6 条参数 + 三通道掩码，材质链已重建 | 对齐（掩码质量未再验） |
| 皮肤 melanin / roughness / redness / stubble | 4 条材质参数有落点；18 条规格逐条判定（4 parameter / 3 graph / 11 declined） | 部分 |
| 任意步回溯 + 发布封存 | 31 步重放、封存后六个入口全拒 | 对齐 |
| 外观网络同步 / 入库 | 246–249 消息 + `meta_human_look` | 对齐 |
| DNA + RigLogic 真求值 | 用 OpenRigLogic 实测表替代官方求解器（12-11） | 近似 |
| MetaHuman Animator（音频口型/情绪） | 只有 UDP ARKit + 程序化眨眼 | 缺失 |
| Groom 发丝 / 布料 / 人群 | Flax 无载体，明确不做 | 不适用 |

## 3. 本轮补的缺口

### 3.1 妆容独立页签

- 数据侧：模板 6 条 `Kind=Makeup`（`makeup.lipstick / eye / blush` + `lip_tint / eye_tint / blush_tint`）。
  此前它们混在头部 605 条里，默认语义层虽可见，但被 592 根其他滑杆淹没。
- 界面：`MetaHumanSculptPanel` 页签改为 **头部 / 妆容 / 身体**；参数由
  `Template.InKind(MetaHumanParamKind.Makeup)` 决定，不接受调用方另记名单。
- 分区镜头：眼妆 → `eyes`、腮红 → `cheeks`、唇妆 → `head`（预览没有独立唇部机位，如实映射）。
- 色板：肤色/发色/瞳色只在头部页出现，切到妆容/身体不再占位。

### 3.2 捏脸码（导入 / 导出 / 分享）

- 新纯核 `Core/MetaHumanFaceCode.cs`：
  - 格式：`MHF1-` + Base64Url；负载 = 魔数 | 版本 | 标志 | 模板 Id | 模板参数数 | 条目数 |
    `[参数下标 ushort + 16 位量化值]…` | FNV-1a 校验和。
  - 解码必须过四道：校验和 → 模板 Id/参数数 → 下标在界内 → `MetaHumanLook.ValidateAgainst`
    （键存在、值在区间、校验和自证）。任何一道失败都返回点名原因，**不生成中性脸**。
  - 量化误差 < 0.001（测试实测），4 条差量的码长约 80 字符。
- 会话层 `MetaHumanSession.ApplyLook(look, label)`：导入作为**一步历史**应用，可撤销/回溯；
  封存后与其它编辑入口一样被拒。另加不记步的 `Capture()`：复制捏脸码不会多出一条「保存」。
- 角色层 `MetaHumanCharacter.ExportFaceCode / ImportFaceCode`：界面只调这两个。
- 界面：底部新增「复刻码 / 导入码」，走 `Clipboard`；剪贴板失败、码非法、模板不同代都会在状态栏说清楚。

### 3.3 顺带修掉的构建门

`Tools/MetaHumanUIGate` 没引 Newtonsoft，门一直在 `MetaHumanFaceTrackingReceiver.cs` 上报 CS0246。
12-11 只修了另外两个门，这个漏了。现已补引用，门回到 0 error。

### 3.4 审计发现：`MetaHumanParameter.Index` 会被 Merge 改写

`MetaHumanTemplate.Merge` 把各模板的参数对象**按引用**拼进合并模板，随后 `EnsureIndexed`
把 `Index` 改成合并后的位置；原模板因为条目数没变，不会重建索引，于是 `Index` 永久留在错值。
本轮实测：同一进程先跑合并测试后，脸模板的 `face.zone.cheek.l.tx` 下标读成 **605**（应为 0..604）。

捏脸码因此**不读 `Parameter.Index`**，改按当前模板 `Parameters` 的顺序自建 id→下标表。
其余消费方若依赖 `Index`（增量求解/紧凑快照）在「先合并再回原模板」的路径上仍有同类风险，
本轮未改，记入 §5。

## 4. 参照燕云十六声的落点

| 燕云创角要素 | 本项目现状 | 本轮动作 |
|---|---|---|
| 面容 / 发型 / 妆容 / 体态 分页 | 头部 / 身体两页，发型塞在头部页 | 加「妆容」页；发型仍是头部页一行按钮（6 套资产上限） |
| 捏脸码导入 / 分享 | 只有日志占位 | 真实编解码 + 剪贴板 + 可撤销 |
| 万相集（外观浏览/分享） | 无服务端画廊 | 未做；捏脸码可先作为站外分享的最小闭环 |
| 智能捏脸（照片生成） | 无算法后端 | 未做，不假装 |
| 拍照 / 姿势 | 无 | 未做 |
| 左右联动 / 分区镜头 / 随机 / 重置 / 逐步回溯 | 已有 | 保持 |

## 5. 未做 / 未验证（如实）

1. **没有 PIE 目视**：只到「离线断言绿 + 三个编译门 0 error」。妆容强度在真脸上的观感、
   捏脸码导入后左右对称是否与来源一致，必须在 Flax 编辑器里跑一次创角流程才算数。
2. **预设混合只有 API 没有界面**：`BlendPresets` 会话/角色两层都在、门禁覆盖，玩家侧仍是循环单选。
3. **音频驱动口型**未做（旧 P1 遗留）：要先定驱动源（角色语音 / 全局 BGM）。
4. **`Parameter.Index` 被 Merge 改写**未全局修：本轮只保证捏脸码不受影响。
5. **妆容掩码校验脚本** `Tools/VerifyMakeupMasks.py` 仍缺件，10 条跳过里有一条是它。
6. **万相集 / 智能捏脸 / 拍照姿势**是产品与后端能力，未在本轮范围。
7. LOD 生产资产仍单档；远端人群/服饰槽未做（与 12-06 判定一致）。

## 6. 复跑命令

```bash
dotnet run --project Tools/MetaHumanVerify/MetaHumanVerify.csproj -c Debug     # 2888 / 0 / 10
dotnet build Tools/MetaHumanCompileCheck/MetaHumanCompileCheck.csproj -c Debug # 0 error
dotnet build Tools/MetaHumanUIGate/MetaHumanUIGate.csproj -c Debug             # 0 error
```

## 7. 本轮改动文件

- 新增 `HundunWorld/Plugins/MetaHuman/Source/MetaHuman/Core/MetaHumanFaceCode.cs`
- `HundunWorld/Plugins/MetaHuman/Source/MetaHuman/Core/MetaHumanSession.cs`
  （`Capture` / `ApplyLook` / `ActivePresetId`）
- `HundunWorld/Plugins/MetaHuman/Source/MetaHuman/Runtime/MetaHumanCharacter.cs`
  （`ExportFaceCode` / `ImportFaceCode`）
- `HundunWorld/Plugins/MetaHuman/Source/MetaHuman.csproj`（登记新文件）
- `HundunWorld/Source/Game/UI/Ink/Pages/CharacterCreation/MetaHumanSculptPanel.cs`
  （妆容页签、分区镜头、复刻码/导入码、布局）
- `Tools/MetaHumanVerify/Program.cs`（捏脸码往返/拒收/确定性、面板入口契约、角色层转发）
- `Tools/MetaHumanUIGate/MetaHumanUIGate.csproj`（Newtonsoft 引用）
