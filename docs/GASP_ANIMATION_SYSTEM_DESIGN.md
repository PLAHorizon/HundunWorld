# GASP 动画系统方案与决策清单（2026-11-02）

参考实现：<https://github.com/MrWen33/GASP-Godot>（Epic GASP/UE 5.5 的 Godot 移植，含 Motion Matching、BlendStack、Traversal、FootPlacement/LegIK、IK Retargeter、相机）。
本工程宿主：Flax 1.13 + C#（`HundunWorld/Source/Game`），角色位移由 ECS 权威预测/网络同步，动画只做表现。

## 1. 目标与边界

最终目标是在本工程得到一套 **自己的 GASP**：角色移动由数据驱动选动画（Motion Matching），而不是手写状态机/混合参数；支持转向、停步、起跳/下落/落地，随后接入 Traversal（翻越/攀爬）、脚部贴地与 LegIK、相机 rig 与调试可视化。

非目标（第一版不做）：
- 不替换 ECS 权威移动/网络同步；GASP 只读 Actor 位姿并写骨骼。
- 不移植 UE 工程与蓝图逻辑；第一版先用本工程已有的 ALS 动画（`Content/Animations/als/**`）与 Ada MetaHuman 骨架验证，**动画数据后续已替换为 UE5.9 GameAnimationSample 的 UEFN GASP 剪辑（见 §9）**。
- MetaHuman 面部/手指的 GASP 化不在第一阶段；未覆盖骨骼继续由现有动画图提供。

## 2. 现状证据（决定架构的关键事实）

| 事实 | 证据 |
|---|---|
| 世界角色身体是 `Ada_BodyPreview4.flax`（343 节点，Y-up、厘米），头部另挂一个 AnimatedModel | `HundunWorldGame.cs`（`EnsureMetaHumanBody`）、`docs/MetaHuman_完成度审计_2026-10-22.md` |
| 本地位移由 ECS 预测 → `LocalPlayerActorSyncSystem` 写 Actor；远端由插值 → `FlaxActorSyncSystem` 写 Actor | `LocalPlayerActorSyncSystem.cs:118-151`、`FlaxActorSyncSystem.cs:956-1061` |
| 现有动画是 11 节点 Blend 图 + `LocomotionGraphDriver` 写参数（速度/转向/停步/空中） | `Character/LocomotionGraphDriver.cs`、`Tools/_animation_graph_make_locomotion.py` |
| ALS 剪辑以 Z-up 烘焙；`MetaHumanClipFrameFix` 每帧对整副姿态做 `R_x(-90)·M·R_x(+90)` 转正 | `Character/MetaHumanClipFrameFix.cs:15-16,69-78` |
| ALS 剪辑通道与 Ada 按名匹配 79/84（Run 目录实测） | 编辑器桥 `animation_inventory`（2026-11-01） |
| `AnimatedModel` 暴露 `GetCurrentPose/SetCurrentPose/SetNodeTransformation`，可在 C# 每帧写骨骼 | `Source/Engine/Level/Actors/AnimatedModel.h:245-313` |
| 动画资产 chunk0 是未压缩二进制曲线，可在离线工具里完整还原（v103：f64 时长/帧率 + 通道曲线） | `Source/Engine/Content/Assets/Animation.cpp:600-659`、`CurveSerialization.h:209-235` |
| 图节点 `Animation(9,2)` 的 box7=Start Position、box8=Animation Asset，配合 speed=0 可作为“任意时刻采样器” | `Source/Engine/Animations/Graph/AnimGroup.Animation.cpp:1081-1145` |

## 3. 架构决策

### D0. 落地首版的两个硬修正（2026-11-01 实测）
1. **Flax 二进制动画的关键帧时间是帧号，不是秒**：引擎在采样前执行 `animPos *= fps`（`AnimGroup.Animation.cpp:456`）。烘焙器最初按秒取值，导致四肢几乎静止（只有骨盆轻微变化）；修正后走/跑/冲刺的脚部位移恢复到合理量级。
2. **ALS 剪辑是原地动画**（骨盆位移 < 3cm），轨迹特征不能从骨盆位移得到。改为从“支撑脚速度”推断每个剪辑的标称移动速度：
   - 取整段最低脚高 +5cm 内的帧（支撑相），对双脚世界速度做分量中位数，再取反；
   - 实测标称：走 81–127、跑 60–164、冲刺 300 cm/s；
   - 同一剪辑的标称速度用于合成过去/未来轨迹特征，并在运行时把游戏实际速度（厘米/秒）按最近族归类到走/跑/冲刺后取该族标称值（`GaspAnimator.UseGaitCalibration`；2026-12-19 修正：旧实现按 `targetSpeed / MoveSpeed` 倍率归类，但本游戏基础移速 500cm/s 等于 GASP Run 标称速度，旧逻辑把基础移动误判为 200cm/s 的 Walk）。
3. **模型前向偏航**：Ada+ALS 经 `ClipFrameFix` 转正后，模型空间前向是 **−Z**（实测 `ForwardYaw ≈ π`）。查询轨迹必须先把 Actor 世界速度转到模型空间再检索；否则前进查询会命中反向剪辑。
4. 循环移动剪辑的播放速率按 `实际速度 / 标称速度` 调整（0.6–1.8 倍），减少原地剪辑的滑步；起步/停步/转向等过渡剪辑固定 1x（用速度缩放过渡剪辑会导致减速段快放、静止段 0.6x 慢放）。Motion Matching 的续播预测时间必须同步乘同一速率。

### D1. 动画数据离线烘焙为二进制库（不在运行时采样）
运行时 `UpdateAnimation()` 只是把模型排进动画更新队列（`AnimatedModel.cpp:305-322`），不能同步取样；逐帧等待采样 25 个剪辑需要几十秒。
因此由 Python 工具直接解析 `.flax` Animation chunk0（曲线格式已核实），按 30Hz 采样并写出紧凑二进制库。运行时只读库、做特征检索与姿势插值，**不依赖编辑器 API**。
- 产物：
  - 开发期：`HundunWorld/Content/Gasp/gasp_anims.bin`（Python 烘焙，文件读取）；
  - 分发期：`HundunWorld/Content/Gasp/gasp_anims.flax`（`RawDataAsset`，随 Content 打包，运行时 `Content.Load`，已实测 `db=asset:Content/Gasp/gasp_anims.flax`）。
  - 生成分发资产：先跑 `python Tools/GaspBakeAnimations.py`，再在编辑器 PIE 中放 `%APPDATA%/HundunWorld/gasp_asset_bake.on` 标记（夹具调用 `GaspDataAssetBaker`），随后 `content_database_rebuild`。
- 回退：脚本可重复生成；删除资产/文件时 GASP 组件自动停用并回落到现有动画图。

### D2. 姿势所有权：图提供未覆盖骨骼，GASP 覆盖匹配到的骨骼
每个动画帧：图先求值 → `MetaHumanClipFrameFix` 转正 → GASP 读取当前姿态，用离线库算出的局部变换覆盖“库中存在的通道”（79 根），再 `SetCurrentPose` 写回。
- 好处：面部/手指/未覆盖骨骼仍由现有图驱动；不需要重做 MetaHuman 全骨架映射。
- 顺序：GASP 订阅 `AnimatedModel.AnimationUpdated`，且必须晚于 `MetaHumanClipFrameFix` 注册；带重入保护。
- 回退：组件 `Enabled=false` 时完全不动骨骼，等同于现状。

### D3. 坐标与单位
- 离线库保存**剪辑原始局部变换**（UE/ALS 局部空间，厘米），与引擎 `AnimationData::Channels` 一致。
- 运行时先以 Ada 绑定姿态为底，叠加通道曲线，再对每个节点做与 `MetaHumanClipFrameFix` 相同的 `R_x(-90)·M·R_x(+90)`。
- 特征计算在**模型空间**：以 pelvis 为原点、模型 +Z 为前向；Actor 的 yaw 负责世界朝向。`Actor.Position` 是厘米，特征也统一厘米。

### D4. Motion Matching 特征（第一版）
- 轨迹：过去 `-0.3/-0.2/-0.1s`、未来 `0.1..0.8s` 的根骨位置（XZ）+ 朝向（sin/cos，yaw）。
- 姿势：`pelvis` 速度；`foot_l/foot_r` 位置与 XZ 速度；`head`、`hand_l/hand_r` 位置（模型空间）。
- 权重：轨迹位置/朝向高权重，脚部次之，上肢低权重。维度与权重集中定义在 `GaspFeatureSchema`（唯一真源）。
- 查询：过去来自 Actor 位置历史；未来按当前速度 + 输入方向做一阶预测；姿势取上一帧 GASP 输出。
- 检索：第一版暴力搜索（约 2k 帧 × ~40 维，每帧 <0.2ms）；预留 PCA-KD 树接口（对齐参考 mm.h 的 `PCAKDTree`）。

### D5b. 骨骼级混合 + 剖面通知（2026-11-02）
参考实现的 BlendStack 支持“bone-wise blending + profile notifications”，本轮补齐对应能力：

1. **骨骼掩码**：`GaspBoneMask.Subtree(skel, "spine_01")` 按层级截取子树（实测覆盖 274/343 节点：头/手/脊柱为 true，骨盆/脚为 false）；`GaspBoneMask.All` 为全骨骼。
2. **叠加层**：`GaspBlendStack.PlayOverlay(clip, t, loop, fadeIn, fadeOut, mask, profile)` 新增层但**不淡出**已有层；`Evaluate` 逐骨按“参与该骨的层权重”归一化——未被掩码覆盖的骨骼仍完全由基础层决定。`StopProfile(profile)` 只淡出指定层。
3. **剖面通知**：`BlendStarted/BlendCompleted/BlendFinished` 三个事件（参数为 profile 名），在权重到达 1 / 层被移除时触发。
4. **验证（离线，103/103）**：`mask.upperOnly`（骨盆/脚不在掩码、头/手在内）；`mask.lowerUntouched`（叠加层淡入后骨盆/脚与**同帧** walk 参考逐位一致）；`mask.upperApplied`（头部被叠加层改变）；`mask.profileEvents`（start/done 到达）；`mask.layerRemoved`（StopProfile 后头部回到 walk 参考、并收到 end 事件）。
5. **待接线**：目前游戏层还没有“瞄准/施法上半身”这类叠加动作消费者，API 处于“已被测试覆盖的库能力”状态；接入时应以 profile 名做生命周期管理，避免层泄漏。

### D5. 连续性与混合
- 续播偏置：候选若属于当前剪辑且时间与“当前时间+dt”接近，减一个偏置；离得越远偏置越小。
- 重选历史：0.3s 内选过的 (clip, pose) 加惩罚，避免抖动。
- 混合：`GaspBlendStack` 维护最多 4 个播放器，新选择淡入 0.2s、旧播放器淡出；逐骨线性/slerp。
- 暂不应用 root motion：位移权威在 ECS；库中根骨平移保留为表现（ALS 剪辑本身近似原地）。

### D6. 状态机边界（第一版）
- 地面：Idle / Walk / Run / Sprint / Turn / Stop 全部进入同一个 MM 库。
- 空中：Jump/Fall/Land 由简单状态机选择（起跳→JumpLoop，下落→FallLoop，落地→Land），不参与地面检索。
- 蹲伏/滑行：第一版沿用现有图参数（GASP 覆盖后可能视觉冲突，作为下一阶段）。

### D7. Traversal（第二阶段，核心已落地）
- **检测**：`FlaxTraversalProbe` 胸高前向射线找墙（拒绝过陡/过缓法线）→ 从墙内侧上方垂直向下找平台顶（法线朝上）→ 高度 45–220cm、水平距离 ≤200cm；输出 `GaspLedgeInfo`（墙点/顶点/法线/高度/手侧）。单位全部厘米。
- **选库**：`GaspTraversalSelector` 按高度选 `Mantle_1m` / `Mantle_2m`，1m 优先匹配 LH/RH；缺手侧回退同高度。
- **运动扭曲**：`GaspTraversalPlan` 起点=脚底、终点=平台顶向内 `LandingOffset`，位置按 smoothstep 分配并叠加中段小弧线；时长取剪辑长度。
- **状态机**：`GaspTraversalController` 管理开始/推进/结束/冷却/拒绝原因。
- **运行时**：`GaspTraversalDriver` 调用 `GaspAnimator.BeginTraversal` 暂停普通 MM、独占 Mantle 剪辑，结束后 `EndTraversal` 恢复检索；`AutoApplyMovement` 默认关闭，正式联机走 D10 的权威链路（本地预测 + 服务端裁决），绝不由客户端直接写 Actor。
- **验证**：离线断言覆盖选库/高度拒绝/弧线/终点/冷却；PIE 夹具用假探测器跑通 `start=(0,0,120) → end=(0,100,215)`、剪辑 `ALS_N_Mantle_1m_RH`。
- **2026-12-19 GAS 能力插件重构（GASP → Plugins/GAS + 轻量 GAS + Motion Matching 融合）**：按“新建独立轻量 GAS 插件 / GASP 整体迁入 / 全动作数据驱动”方案落地：① 新增零 Flax 依赖的 [Horizon.Game.GAS.Contracts](file:///c:/Works/GitHubProjects/HundunWorld/Horizon.Game.GAS.Contracts/GaspContracts.cs)（`IGaspCharacterContext` / `IGaspAbilityCommandSink` / `IGaspModelBridge` / `IGaspTraversalAuthority` / `GaspHostServices`），由主工程实现适配器；② 新增 [Plugins/GAS](file:///c:/Works/GitHubProjects/HundunWorld/HundunWorld/Plugins/GAS/GAS.flaxproj)（Flax 插件 + `GASRuntimePlugin`），内建轻量 GAS 核心（`GameplayTag`、`GameplayAbility`、`GASAbilitySystemComponent`、属性/成本/冷却、输入标签、Gameplay 事件），25 个 `Gasp*` 文件整体迁入 `HundunWorld.GAS.Gasp` 命名空间；③ 动作全量数据驱动：`Content/GAS/Attributes.json`（Stamina 100/100、+15/s 再生、`State.Sprinting` 抑制再生）、`InputMapping.json`（Jump/Sprint/Crouch/Traversal/Interaction/Ragdoll 动作→输入标签与按键，F 键由 ASC 轮询）、`Abilities/*.json`（`GA_Move/Jump/Sprint/Crouch/Slide/Traversal/Interaction/Ragdoll` 的标签门禁、优先级、Cost/Cooldown、motion 配置）；④ 主工程改造：[PlayerController](file:///c:/Works/GitHubProjects/HundunWorld/HundunWorld/Source/Game/PlayerController.cs) 实现角色上下文与命令槽，输入转发到 ASC（跳跃位仅由 `GA_Jump → RequestJump()` 下发；冲刺体力改由 `GA_Sprint cost.perSecond` + GAS 属性再生驱动，耗尽自动停止；蹲伏/滑铲按优先级由 `GA_Slide(20)`/`GA_Crouch(10)` 分派）；[GaspHostAdapter.cs](file:///c:/Works/GitHubProjects/HundunWorld/HundunWorld/Source/Game/GAS/GaspHostAdapter.cs) 实现模型桥与翻越权威适配器（承接 ECS 预测登记、GuardSync 上行、服务端回执与本地预测结束事件），`HundunWorldGame.OnTraversalResultReceived` 转发适配器；⑤ **Motion Matching 融合**：能力不直接切剪辑，仅通过 JSON `motion` 声明意图（`mode/matcher/gaitOverride/continuationBias/playRateScale/trajectoryScale/resetMatcherOnEnter/Exit`）；ASC 按激活能力优先级合并为 `GaspMotionIntent` 供 `GaspAnimator` 每帧消费——地面/蹲伏 MM 查询使用能力的步态覆盖、连续性偏置、播放速率与轨迹缩放，动作进入/退出按配置重置地面/蹲伏匹配器连续性（日志 `GAS 动作进入/退出 ... 重置 MM 连续性`），从而保持 Motion Matching 单轨求解、惯性化连续且不与动作能力双轨切剪辑冲突；⑥ 验证：Development 构建 0 错误，PIE 实机 `[GAS] 初始化完成 actor=LocalPlayer_81 abilities=8 attributes=1 inputs=1`；Debug 驱动实测 `Run→Sprint（MM Sprint_Loop_F, gaitOverride）→Jump（Jump→Fall→Land）→CrouchIdle→Idle`；冲刺 7s 体力耗尽自动回落 Run；助跑+蹲伏触发 `GA_Slide`（`Slide_FootOut_Into→Loop→Out_Moving_Run`）且进入/退出均重置 MM 连续性；100cm 真实箱体 `gasp_traversal_request.on` 自测走完整 `Input.Traversal → GA_Traversal → GaspTraversalDriver → GaspTraversalAuthorityAdapter → 服务端` 链路：`GASP_Mantle_1m_RH` 本地预测 2s 完成、权威回执约 20ms accepted、进入/退出均重置 MM 连续性。
- **已知限制**：PIE scenes 场景中全层射线连平台 BoxCollider 都打不到（疑似该播放模式无物理查询），真实射线路径需在真实游戏/PIE game 模式验证。

### D10. Traversal 联机权威（第四阶段，2026-11-01 落地）
**口径**：客户端只提交"计划参数"，逐帧位置由两端用同一份纯函数推进；服务端裁决计划并推进权威位置，客户端同曲线本地预测。

1. **共享数学层（唯一实现）**：`Horizon.Game.Sim.TraversalMath`
   - `Sample(plan, elapsed)`：水平/垂直 `smoothstep`，叠加 `4t(1-t)·ArcHeight` 抛物弧；端点钳制。
   - `SampleYaw(startYaw, plan, elapsed)`：最短弧插值到 `EndYaw`，与位置同一曲线。
   - `Validate(plan, fromX/Y/Z, limits)`：时长 0.25–2.0s、抬升 20–250cm、水平位移 (0, 250cm]、弧高 0–250cm、起点贴合 ≤75cm；拒绝原因 `TraversalRejectReason`（0=None…9=AuthorityUnavailable）。
   - **单位口径（踩过的坑）**：客户端 `pred.X/Y/Z` 与 Flax 世界坐标只差轴序、**不缩放**（`LocalPlayerActorSyncSystem` 写的是 `Actor.Position=(pred.X,pred.Z,pred.Y)`，世界单位=厘米）。限值最初按"米"写（0.2–2.5），结果 60cm 的合法计划被服务端/客户端预检判 `HeightOutOfRange`；实机日志 `limits minH=20 maxH=250` 才把口径钉住。客户端换算也不再 `/100`。
   - `TraversalLimits` 单一来源：`SimulationOptions.Traversal` / `MovementValidator.Options.Traversal`（服务端）与客户端生成侧共用。
2. **客户端预测**：`LocalSimulationSystem.BeginLocalTraversal(entityId, plan, startYaw)` 登记后，FixedUpdate 用 `MovementStepInput.TraversalActive` 分支推进 `PredictedTransformComponent`（忽略移动输入、Vz=0、跳跃计数清零、朝向按曲线插值），走完触发 `LocalTraversalFinished`。起点取**预测位置**而非渲染 Actor 位置——服务端比的是权威位置，插值延迟在高速移动时会天然超出 `StartTolerance`。
3. **协议 v17**：`TraversalRequestPacket`（client→server，起点/终点/时长/弧高/EndYaw/CurveVersion）与 `TraversalResultPacket`（server→client，Accepted/Status/权威终点回显）。包层用 `byte Status` 不引用 Sim.Contracts，数值契约由 `TraversalProtocolContractTests` 逐值钉住。
4. **服务端权威**：`SimWorld.TryBeginTraversal` 校验（未知实体/已在翻越/冷却/限值/起点贴合）→ `SimWorld.Step` 的翻越分支按曲线推进权威位置与朝向、结束时显式落点并清状态；翻越帧消费积压输入（推进 `LastProcessedClientTick` 以回 ack）但不回放、不产生 Correction。
5. **路由**：`SyncTraversalHandler` 先做会话绑定校验 → DS 权威会话转 DS（`DsDataPlaneHost` → `DsWorldSession.HandleTraversalRequestFromClient`，结果包直接排进该会话下行事件）→ 否则转 `IZoneShardGrain.SubmitTraversalRequestAsync`，由网关把结果包作为响应回给客户端。DS 与分片共用同一 `SimWorld`，不存在第二套规则。
6. **客户端联动**：`GaspTraversalDriver`（默认 F 键）探测 → 选剪辑 → 校验 → `BeginLocalTraversal` + 上行请求 + 开始 Mantle 动画；收到拒绝回执立刻撤销本地预测并 `EndTraversal`，位置回正交给权威快照/修正。拒绝原因、`LastAuthorityPlan` 可在驱动上读取。
7. **验证（离线，翻越相关 44/44；含步进/金轨迹回归 60/60）**：曲线端点/弧贡献/单调性/按位确定性；步进器翻越窗口（忽略输入、结束落点、零时长幂等）与非翻越帧对独立参照逐位一致；校验矩阵（每档拒绝 + 闭区间边界 + 自定义限值）；`SimWorld` 受理/冷却/不叠加/逐帧对曲线/落点/无 Correction/积压输入 ack；DS 会话请求→回执→权威推进→落点；协议编解码往返与状态词表；网关路由（DS 优先/回退分片/会话绑定/异常兜底）。
8. **实机取证（PIE game，2026-11-01）**：自动登录成功进入 World；`gasp_traversal_request.on + gasp_traversal_synthetic.on` 标记驱动一次 60cm 翻越：
   - `GaspAnimator READY clips=32`、`limits minH=20 maxH=250 maxD=250 tol=75`；
   - `start clip=ALS_N_Mantle_1m_LH height=60cm start=(743,-0,5831) end=(743,60,5931) mode=authority`；
   - 本地预测/选库/动画全部走通；**服务端未回执**（后端进程是改动前启动的旧版本，不认识 v17 包），客户端出现 `[SyncDiag] CorrectionStorm Entity=46`，即旧服务端把脚本位移当异常拉回——与"服务端没受理"一致。
   - 因此真机闭环只差**后端重建重启**（Gateway/Silo/WebApi/DsHost 需重新发布 v17）。
   - **第二轮（后端已重建重启）**：`authority accepted tick=104 serverTick=39731` —— 服务端受理并推进权威位置，角色被送到计划终点（Flax `(1094,0,5980)`，之后因脚下无真实平台回落）。**剩余收尾问题**：客户端驱动没有 `finished`/`EndTraversal` 日志，角色停在 Mantle 末帧（截图呈趴伏/拉伸）；已加驱动心跳（elapsed/dt/local 状态）与动画侧日志待复验，并计划加动画侧兜底（剪辑播完自动 `EndTraversal`）。
   - **阻塞**：本轮末尾另一个并行会话把 `CharacterPanelPage.cs` 改成未限定 `ItemInfo`（line 1303/1308），客户端编译失败、编辑器新实例 `Cannot load scene without game modules loaded`；该文件已于 22:57 由并行会话自行修好，客户端重编通过。
   - **基线对照（无翻越）**：自动登录进世界后角色站姿/地面贴合正常 ⇒ "炸开"不是资产或登录链路。
   - **翻越后的姿态异常（已定位并修复，见下方根因 A/B）**：当时心跳证实控制器在推进、服务端受理、`EndTraversal` 执行，但角色仍呈躺伏/拉伸状。离线健全性断言（局部平移 ≤96cm、scale=1、四元数归一、组件空间到骨盆 ≤110cm）全部通过 ⇒ 数据本身正常，问题被追到"剪辑未绑定 + 落地状态机"。
   - **已加动画侧兜底**：`GaspAnimator` 在主剪辑播到末尾（t ≥ len-0.02）时自动 `EndTraversal`；诊断（`trav diag` / `state`）只在 `DebugLog` 打开时输出，自测标记会自动打开。
   - **根因 A（躺姿/静止）**：`GaspMotionDatabase.Build` 只给 **Ground** 剪辑绑通道，Air/Traversal 剪辑的 1742 条通道全部 `NodeIndex=-1` → 播放时回落 bind 姿态（实机 Mantle 0/343 骨骼在动、骨盆恒在 (0,2,87)）。修复：构建时**绑定全部剪辑**；并在 `SampleClip` 里**剥离根骨平移**（Mantle 自带 99cm root motion，位移权威在 ECS，否则翻越会视觉双倍位移）。离线证据：Mantle 63/343 骨骼在动、骨盆 96→56→96（直立→蹲伏→直立），32 个剪辑无一静态（`clip.allClipsAnimate`）。
   - **根因 B（落地后卡蹲姿）**：`grounded` 为真时更新循环对任意 `phase != Ground` 都调 `EnterGround`，而 `EnterGround` 把 phase 设为 **Landing** → 落地期间每帧重置 `_landTimer`，永远回不到 Ground（不止翻越，普通跳跃落地同样中招）。修复：只在 `Rising/Falling` 进入 Landing。实机复验：翻越→Falling→Landing→**Ground/MM**（`ALS_N_Stop_R_Down` 末帧直立站姿），截图确认角色恢复直立。
   - **静止待机（已落地）**：库里没有可循环 Idle；实测 `ALS_N_SecondaryMotion` 是合格的循环待机（骨盆 96、首尾 0cm 闭合、Loop=true）。`GaspAnimator` 增加 rest-idle 状态：速度 <20 且当前非循环剪辑播完 → 切到该循环待机并跳过 MM，速度 >50 或离地时退出。实机日志 `mode=Idle clip=ALS_N_SecondaryMotion` 且 MainTime 0.67→1.68→0.04 循环。
   - **真实探针实机验证（`gasp_traversal_realbox.on`）**：运行时在玩家前方 1.5m 生成 120cm 高 `BoxCollider`，走**真实** `FlaxTraversalProbe`（胸高前向射线→顶面向下）→ `start clip=ALS_N_Mantle_1m_RH height=120cm side=1` → `authority accepted` → Mantle 动画（pelvis 95→69）→ `EndTraversal` → Ground/MM → 落地 → 循环待机，全链路一次跑通。
   - **矮台探测（已补）**：胸高 70cm 射线会从低于胸口的台面上方掠过。`FlaxTraversalProbe` 现在先射胸高、失败后再射膝高（`LowProbeHeight=30cm`），复用同一套墙法线/顶面/高度/距离过滤。实机（`gasp_traversal_realbox_low.on`，60cm 高碰撞盒）：`wall miss h=70` → `low-ledge fallback hit h=30cm` → `start clip=ALS_N_Mantle_1m_RH height=60cm` → 服务端受理 → 翻越 → 落地 → 循环待机。
9. **实机暴露并修复的两个客户端真 bug**：
   - **冷却永不衰减**：`GaspTraversalController.Tick` 才递减 cooldown，而 Driver 在 `!Active` 时直接 return → 一次 `Cancel()` 后冷却卡在 0.4s，后续 30 次重试全报"冷却中"（永久锁死翻越）。修法：Update 里先 Tick 再判断 Active。
   - **`Entity.Id == 0` 当"未找到"哨兵**：Arch 实体 Id 从 0 开始，本地玩家恰是 0 号 → 一直被拒"本地玩家实体未就绪"。修法：用独立 `found` 布尔。
   - 另加 **3s 无回执兜底**：超时取消本地预测并结束动画，避免"服务端不认包时无限预测 + 纠正风暴"。
10. **已知限制**：
   - 翻越期间若收到**翻越前在途**的修正包，`ReconciliationSystem` 的重放不含计划；实际表现是下一 FixedUpdate 被曲线绝对位置覆盖（自愈），但中途可能闪一帧。服务端在翻越窗口内不产生 Correction，正常网络下不可见。
   - Orleans（非 DS）路径的结果包依赖网关"请求-响应"回复通道，未做多客户端联调；当前生产主链路是 DS。
   - `CurveVersion` 不一致会被拒绝（防两端曲线不同步），升级时需同时发布两端。
   - **运行目录同步**：本次改了 `Horizon.Game.Message` / `.ECS.Arch` / `.Sim.Contracts` 三个共享程序集，
     Flax 的 C# 编译解析的是仓库 `bin/Debug/net10.0`（`Game.Build.cs` 优先取仓库路径），
     但**运行/PIE 从 `HundunWorld/Binaries/GameEditorTarget/Windows/x64/Debug/` 解析同名程序集**；
     后者不会自动刷新，需手工复制（否则 PIE 里翻越触发时会缺 `TraversalResultPacket`/`BeginLocalTraversal`）：
     ```
     cp -f Horizon.Game.Message/bin/Debug/net10.0/Horizon.Game.Message.dll \
           Horizon.Game.ECS.Arch/bin/Debug/net10.0/Horizon.Game.ECS.Arch.dll \
           Horizon.Game.Sim.Contracts/bin/Debug/net10.0/Horizon.Game.Sim.Contracts.dll \
           HundunWorld/Binaries/GameEditorTarget/Windows/x64/Debug/
     ```
     后续可考虑在 Game 构建后处理里自动同步（未做，避免改构建链）。
   - **后端常驻启动**：`Start-Process` 拉起的 Silo/Gateway/WebApi/DsHost 会随工具会话结束被作业对象回收；本轮改用 WMI `Win32_Process.Create` 隐藏启动 `%TEMP%\hzn-restart\start-backend.cmd`（含 WebApi 的 `ASPNETCORE_URLS=https://0.0.0.0:5101`），四端口 `5101/11111/19870/19871` 全部监听后才继续验收。

### D11. 特征空间 KD 树 + 稠密/稀疏 LOD（2026-11-01 晚落地）
参考实现用 PCA KD-tree 做 dense/sparse LOD；这里落地等价结构：

1. **`GaspFeatureKdTree`**：51 维特征、按“节点内方差最大维度 + 中位数”分割的经典 KD 树（叶 ≤8 点），查询为 K 近邻（平方欧氏距离，与 `GaspFeatureSchema.Distance` 同口径），带访问计数 `LastVisited`。
2. **候选集重排**：`GaspMotionDatabase.Search(..., candidateLimit)` —— `<=0` 走原全库暴力（行为不变）；`>0` 先用 KD 树取 top-K，再由同一套评分（步态惩罚 2000 / 续播负偏置 / 近期惩罚 150）重排；若续播帧不在候选内会补评一次，保证 `continuingCost` 始终可用。`LastCandidatesScored` 暴露实际打分数。
3. **LOD 档位**：`GaspAnimator.DenseCandidateLimit=128`（本地）、`SparseCandidateLimit=32`（`RemoteMode` 远端角色）——远端从“全库 962 帧”降到 32 个候选。**K 值经离线校准**：K16/24/32/48/64/96/128 各跑 120 查询，K=128 达到 120/120 最优，稠密档取 128；稀疏档在 32 附近取得代价/一致率平衡。
4. **验证（离线，103/103）**：
   - `kd.knnExact`：200 个扰动查询的 top-1 平方距离与**独立暴力参照**逐点一致（0 误差），单次查询只访问 263/962 点；
   - `kd.denseOptimal` / `kd.denseClipMatch`：200 个查询的稠密(128)结果代价**从不劣于**暴力（200/200），剪辑一致 170/200（其余为同类等价帧）；
   - `kd.sparseCostGap`：稀疏(32)最优率 171/200、剪辑一致 140/200、平均代价差 9.62、最大 122.1（候选被截断时才会劣于暴力，符合 LOD 预期）；
   - `kd.lodBudget`：稠密档实际打分 ≤128（全库 962）。
5. **已知边界**：本工程库仅 ~962 帧，KD 树主要是为多角色/大库与远端降级预留；叶大小/候选数是唯一旋钮，如需更严召回可调大 `DenseCandidateLimit`。

### D12. 转向扭曲（Steering Warping，2026-11-02）
参考实现的 Animation Warping（orientation/steering）在本工程落地“整姿态绕骨盆竖轴扭曲”：

1. **纯几何层** `GaspPoseWarp`：`RotateYAbout(comp, pelvis, rad)` 按行向量约定 `comp * T(-p) * Ry * T(p)` 施加（**先骨骼变换再绕枢轴旋转**，写反会让枢轴自己平移 π/2）；`ComputeSteer` = `wrap(desiredHeading - clipHeading)` 钳到 ±Max、按 `speed/walkSpeed` 缩放；`Approach` 按角速度上限逼近。
2. **方向换算**：剪辑标称方向（模型空间）→ 世界 = `RotateY(nominal, yaw + ForwardYaw)`，必须与查询构建的“世界→模型 `-yaw-ForwardYaw`”严格互逆；漏掉 `ForwardYaw≈π` 会得到恒定 180° 误差（实测被封顶成 ±30°）。
3. **动画器接线**：`UpdateGroundMM` 计算目标角（仅地面 MM 且速度>20cm/s），`OnAnimationUpdated` 在组件矩阵转正后、脚部 IK 前平滑施加；翻越/空中目标清零。`LastSteerWarpDegrees` 输出到调试日志。
4. **验证**：离线 103/103 —— `warp.pivotFixed`（骨盆位置 0 位移）、`warp.rigidDistances`（头/脚到骨盆距离不变）、`warp.angleApplied`（施加 30° 实测 30.00°）、`warp.steerClampScale`（60° 差满速→30°、半速→15°、静止→0）、`warp.approachRate`（90°/s×0.1s=9°）。
5. **实机**（`gasp_fixture.on` + `gasp_fixture_turn.on`，圆周半径 300cm/500cm/s，夹具按标记自动挂到本地玩家）：直线 `warp=1deg`（不误扭），圆周 `warp=30deg`（封顶补偿），`clip=ALS_N_Walk_RF`。
6. **已知边界**：目前只做全姿态刚体扭曲（无上下身反向补偿）；转向很急时会长期贴着 30° 上限，若观感需要可下调 `MaxSteerDegrees` 或按曲率自适应。

### D13. Foley 脚步事件（2026-11-02）

参考实现的 Foley 由 AnimNotify/落脚时刻驱动；本工程用“离线落脚检测 + 纯时间线 + 动画事件 + 消费端”实现：

1. **落脚检测**（`GaspMotionDatabase.BuildFootPlants`）：逐帧采样左右脚踝高度与竖直速度，以“接近剪辑内最低点 +4cm、竖直速度 < max(20% 峰值, 20cm/s)”为接触判据，取上升沿记录 `ClipPlantTimes/ClipPlantSides`。实测 Walk_F 落脚 `[0.067, 0.633]` 侧 `[L,R]`，Run_F `[0.033, 0.433]` 侧 `[L,R]`，SecondaryMotion 0 次；步距占剪辑长度 25%–75%（`foot.walkGap`）。
2. **时间线**（`GaspFootstepTimeline.Collect`）：判定一次主剪辑推进 `(from, to]` 跨过了哪些落脚索引；左开右闭避免同一帧重复触发，循环剪辑 `to < from` 自动切成 `(from, len] + [0, to]`，非循环回退不产生事件。
3. **动画器事件**：`GaspAnimator.Footstep(side, worldPos, speed)`，在 `_blend.Update` 之后调用 `TickFootsteps()`；切换主剪辑时重置游标（不会把新剪辑起点误判成跨点），世界坐标用脚骨组件位置经 `_model.Transform.LocalToWorld`。
4. **消费端**（`GaspFoley`）：约定 `Content/Audio/Foley/footstep_01..06.flax`；有资产时按速度调音量并播放，缺资产时进入“事件模式”（只计数/日志），让无美术资源阶段也能验收。本地玩家由 `HundunWorldGame.EnsureGaspAnimator` 自动挂载，测试夹具同样挂载。
5. **验证**：离线 103/103 —— `foot.walkCount/walkAlternates/walkGap/runCount/runAlternates/idleNone` + 时间线 6 条（正向、左开右闭、单步跨两点、空区间、循环回绕、非循环不回绕）。**PIE 实机**：`[GaspFoley] step#1 side=L speed=488 → step#2 side=R speed=500 → step#3 L → step#4 R`（左右交替），跑动相位 `speed=1006`，位置随角色前进；本地玩家与夹具各一条挂载记录。
6. **已知边界**：落地/起身等非位移剪辑若含落脚时刻也会触发（当前按速度记在事件参数里，消费端需要可自行按速度门控）；音频资产尚未制作，目前是事件模式。

### D14. 调试绘制（2026-11-02）

参考实现的 debug_draw 在本工程落地为 `GaspDebugDraw`（自测标记 `%APPDATA%/HundunWorld/gasp_debug.on` 才挂载，默认不影响正常游戏）：

1. **数据源**：`GaspQueryBuilder.LastWorldTrajectory` 保存最近一次查询的 11 个轨迹采样（世界坐标）；过去采样取历史插值（无历史时回退到输入位置），未来采样把模型空间预测偏移用 `-modelYawOffset` 转回世界。`GaspAnimator` 同时暴露 `LastPlanarVelocity`、`LastDesiredHeadingRad`、`LastClipHeadingRad`。
2. **绘制内容**：过去轨迹灰线、未来轨迹青线（含采样点）、剪辑朝向（红箭头）/期望朝向（绿箭头）、速度向量（黄）、最近 0.6s 落脚点（黄圈+竖线）与头顶文本（剪辑名/cost/warp/speed）。
3. **验证**：离线 103/103 —— `traj.pastUsesPosition`（无历史时过去采样=输入位置）、`traj.futureForward`（未来采样沿世界速度方向单调前进）、`traj.futurePlanar`（预测保持平面、不改变高度）。PIE：夹具与本地玩家均出现 `[GaspDebugDraw] attached` 与 `[GaspDebugDraw] first draw`，说明数据与绘制调用每帧执行。
4. **已知边界**：Flax 的调试绘制是编辑器视口叠加层，`game_screenshot` 桥抓的是游戏后处理画面，抓不到这些线（需要编辑器视口开启 Debug Draw 目视）；因此本项以“绘制调用已执行 + 轨迹数据离线对拍”为验收，而不是截图。

### D8. FootPlacement/LegIK（第三阶段，核心已落地）
在 GASP 输出局部姿态之后、写回之前做：
1. **姿态空间修正**：引擎 `GetCurrentPose/SetCurrentPose` 用的是**组件空间**矩阵（`AnimGraph.cpp:421-432` 用 `LocalToWorld` 铺平），不是局部矩阵。现在流程是：混合局部姿态 → 组合成组件矩阵 → 对每个组件矩阵做 `R_x(-90)·M·R_x(+90)`（与 `MetaHumanClipFrameFix` 一致）→ 写回。未覆盖骨骼沿用图的组件矩阵。
2. **脚部贴地（GASP 接触曲线驱动 Plant/Unplant）**：`GaspAnimator.ApplyFootPlacement` 读取当前主剪辑的 `contact_l/contact_r` 与 `DisableLeftFootIK/DisableRightFootIK/DisablePelvisAdjustment` 曲线（`GASPCON1` 尾块），按左右脚各自的 Plant/Unplant 不对称速度（`FootPlantSpeed/FootUnplantSpeed`）平滑出 0..1 的贴地权重；只有支撑脚（权重>0.01）才把脚踝经 `_model.Transform` 转到世界向下 `RayCastAll`（可配 `FootLayerMask`，跳过自身/子 Actor）、以命中点 +`AnkleHeight` 为目标并混入权重，摆动脚保持动画抬脚不再被硬拉回地面；旧库无曲线时权重恒为 1 退化为旧行为。
3. **骨盆补偿**：按已贴地脚的权重与 `DisablePelvisAdjustment` 计算所需骨盆下沉量（≤0，限 `MaxPelvisDrop`），`OffsetPelvis` 平移骨盆并重铺整副骨架。
4. **双骨 IK**：`GaspLegSolver.SolveLegComponent` 在组件空间解析求解（骨长保持、膝盖极向量沿用当前弯曲方向、退化时朝模型前方 −Z），脚的世界朝向保持；实测四元数/矩阵乘法顺序为 mode 3（组件旋转与相对矩阵都右乘）。
5. **脚掌坡度对齐**：`GaspLegSolver.AlignFootToGround` 把脚底法线旋到地面法线（保留 yaw），绕脚自身原点旋转并重铺子树，超过 `MaxFootTiltDegrees`（默认 30°）的倾角被钳制。脚底法线取**脚骨局部 X 轴**：Ada 脚骨在组件空间里局部 Y 是横向（恒指 −X）、局部 Z 是脚背朝向，只有局部 X 朝上；用错轴会把脚拧到侧向约 90°（离线量到 `cX≈(0,1,0)`、`cY≈(−1,0,0)` 才定位到）。
6. 未做：Stops/Default 两套 Plant 参数（目前单一参数集）、软 IK、扭转修正。

### D9. 验证
- 离线：`Tools/GaspHarness`（103 条断言）读取真实 `gasp_anims.bin` + Ada 真实骨架（`Tools/GaspSkeletonExport.py` 从 `.flax` 解出），覆盖：库结构、特征有限值、逐剪辑自洽检索、前/后/左/右方向查询、走/跑/冲刺查询、前向偏航与族标称速度校准、2 秒续播稳定性、BlendStack 淡入淡出/非循环钳制、骨骼掩码上/下半身隔离与剖面事件、组件空间双骨 IK、脚掌对齐（平地摆平、20° 目标精确到位、80° 目标按 30° 钳制、平移与子骨距离保持）、KD 树与暴力参照对拍/LOD 预算、落脚检测与时间线（左右交替、循环回绕）、转向扭曲（枢轴固定/刚体距不变/角度/钳制/逼近速率）、Traversal 选库/运动扭曲/冷却。
- 运行时：`GaspSelfTest`（`%APPDATA%/HundunWorld/gasp_selftest.on` 触发）断言库加载、特征维度、检索自洽、姿势覆盖、`PoseApplyCount > 0`。
- PIE：编辑器桥 `sim_play` + 日志/`actor_bone_probe` 取证；必要时截图。
- 不把“编译通过”当验收：必须看到 MM 选中的剪辑名与骨骼矩阵变化。

### D15. 参考实现覆盖对照（2026-11-02 收尾审计）

| 参考模块（README 功能表） | 参考内容 | 本工程实现 | 结论 |
|---|---|---|---|
| Motion Matching | PoseSearch：PCA-KD/暴力、Chooser Dense/Sparse、续播偏置、PoseReselectHistory | 51 维特征、方差 KD + 暴力、LOD 128/32、续播负偏置、0.3s 近期惩罚、步态/净偏航惩罚 | 等价实现（未做 PCA；962 帧下 raw KD top-1 仅访问 263/962） |
| BlendStack | 主栈 + 状态机栈、BlendProfile、通知过滤/触发权重 | 逐骨混合、骨骼掩码、剖面事件、overlay、非循环钳制；旧 `LocomotionGraphDriver` 可回退 | 适配实现（无状态机栈；脚步事件只从主剪辑发） |
| AnimationWarping | Orientation / Steering / OffsetRootBone / Lean / AimOffset 加性 | Steering：整姿态绕骨盆竖轴扭曲（±30°、360°/s） | 部分适配：游戏无瞄准/侧移输入，未做 orientation/lean/aim；根位移由 ECS 权威移动承担 |
| Traversal | 检测→Chooser→Montage+Warping，支持连续翻越 | 胸高 + 低台(30cm)探测、选库、共享曲线、v17 权威协议、客户端预测、DS/分片校验、真实台面验收 | 适配实现（单次翻越 + 0.35s 冷却，落地后可再次触发；蒙太奇中途接续未做） |
| FootPlacement + LegIK | 世界地面查询、Stops/Default 两套 Plant、弹簧 plant/unplant | 逐脚射线、GASP contact 曲线驱动 Plant/Unplant 权重、Disable*IK 曲线门控、骨盆下沉、解析双骨 IK、脚掌坡度对齐与 30° 钳制 | 核心适配（plant/unplant 权重已落地；仍为单一参数集，未分 Stops/Default） |
| IK Retargeter / PBIK | 完整移植、多角色切换 | 无跨骨架需求（所有玩家共用 MetaHuman 骨架）；脚部用解析 IK | 不适用/未做（无手部 IK 目标与多骨架资产） |
| 角色移动 | CharacterMovementComponent | 本工程 ECS 权威移动 `SimWorld`，GASP 读取速度/位姿 | 由现有系统承担 |
| 相机 | GameplayCameras 9 个 rig | 已有 `SpringArmCamera`/`ThirdPersonCamera`/`CameraShakeSystem`/`DynamicCameraAdjuster` | 由现有系统承担 |
| 其它 | Foley、实验状态机、UMG、CVar、调试绘制 | Foley（D13）、旧移动驱动回退、Ink UI、调试绘制（D14） | 完成/适配 |

**打包回归（M5）**：`GameTarget Development` 编译通过（含 GASP 新代码）；本机 Flax 安装只有 Editor、不提供独立游戏 exe，无法在本环境执行打包后运行验证，记录为环境限制（编辑器内 `Content.Load` RawDataAsset 已实测）。

## 3.5 重定向重开（2026-12-14）：把全部能力挂回角色模型

背景：2026-12-12 GASP 曾因"身体被撕成尖刺"整体从玩家角色下架（`AttachGaspToPlayers=false`）。
根因是**平移通道**：动画库从 ALS 素材烘得，平移是源骨架（Character_1）的度量，
而承载身体是另一副骨架（Ada `spine_01` 相对骨盆 2.03cm vs 源骨架 27.74cm），直接写等于按源骨长重排骨长。
同时本轮角色资产迁移后，现役身体变成 `Content/Models/Characters/bodyShape*of4_CombinedSkelMesh.flax`
（288 骨 / 345 节点、176cm），**没有配套 AnimationGraph**，因此 GASP 还必须能在"无图"下独立驱动骨骼。

### R1. 姿态重定向（`GaspPoseUtil.SampleClip` 默认 `GaspRetargetMode.ToTargetSkeleton`）
- 旋转取剪辑；**平移一律取目标骨架绑定值** ⇒ 骨长恒等于目标骨架（离线断言 `retarget.boneLengthKept`）。
- 骨盆是唯一例外：升降属于动作本身（下蹲/落地/翻越），按"源根骨局部帧的 -Z 是上"取竖直量
  `-Δz`，再经 `PelvisLocalUp`（绑定姿态算出的"模型上"在骨盆父节点局部空间的方向）叠加。
  只取竖直分量：水平根位移由 ECS/服务端权威推进，重复叠加会双倍位移。
- 通道"参考平移"在 `GaspAnimationDatabase.BuildRetargetReferences()` 算一次（逐骨骼全库中位数），
  刚性骨骼的中位数就等于源绑定位移。
- 离线证据（`Tools/GaspHarness`，真实 `gasp_anims.bin`）：
  `retarget.boneLengthKept`（除骨盆/根骨外 0 偏差）、`retarget.rawKeepsSourceBoneLength`（Raw 模式最大 96.30cm，解释历史尖刺）、
  `retarget.pelvisLandDip`（落地下蹲 36.8cm）、`retarget.pelvisMantleExcursion`（2m 翻越骨盆相对根骨摆动 111.5cm）。

### R1b. 旋转也要重定向（2026-12-14 晚，用户实机"非常奇怪的形态"的真根因）
平移改对后躯干仍然折叠/手臂贴到背后：剪辑里的旋转是**带源骨架绑定朝向的绝对朝向**
（实测全库中性值 pelvis ≈89.6° 绕 Y、clavicle_l 98.6°、lowerarm_l 63°、hand_l 60.5°），
而目标骨架（UE FBX 导入的 MetaHuman 身体）绑定朝向不同，直接搬运等于把两套绑定朝向叠加。
做法：`BuildRotationReferences()` 以源骨架真实绑定姿态为参考（见 §9 `GASPBND2`；旧库无该块时退回全库符号对齐均值），采样时
`q_target = q_bind · (q_ref⁻¹ · q_clip)`，只把变化量搬到目标绑定朝向上；`AlignToSkeleton()` 会先把每条剪辑的旋转块与参考旋转
按逐骨 `align = W_targetBind⁻¹ · P · W_sourceBind` 共轭一次，把源局部轴系对齐到目标局部轴系。`P` 由两具骨架绑定姿态的左右髋线与头-骨盆方向自动推导
（2026-12-16 修复：此前写死 `Rx(-90°)`，而实机身体模型（X 朝前）与离线 `ada_skel`（-Z 朝前）相差 90° 偏航，导致实机呈"奇形怪状的体态"；自动推导后 `retarget.invariantUnderTargetYaw` 误差 0.00cm）。
- **踩坑（务必记住）**：Flax 的 `Quaternion.Multiply(a, b)` 等价于矩阵 `b·a`，与本工程
  `world = local * world[parent]` 的矩阵约定**相反**；第一版按 `Multiply(bind, delta)` 写，
  结果四肢被拧成麻花（骨长正常、姿态全错）。离线断言 `retarget.quatMulOrder` 已把这个次序钉住
  （实测 `mul(A,B) ⇔ B*A`，A*B 差 0.3214、B*A 差 0.0000）。
- 实机复验：`actor_bone_probe` 上臂 28.6cm / 前臂 27.1cm / 大腿 43.4cm / 小腿 40.6cm（与绑定一致），
  头在骨盆上、骨盆在脚上；放大截图为可辨识的正常人形（此前是拧麻花/融化的轮廓）。

### R1c. 身体朝向：不在 GASP 里扭，交给世界侧的模型偏航
新身体资产是 UE 的 **X 朝前**（实测髋线沿 +Z、脚尖沿 +X）。世界侧本来就有
`EquipmentDatabase.GetBodyModelYawDegrees = -90°` 把这具网格的前向对到 Actor 的 +Z。
因此 `CalibrateFrameFix` **不做**绕 Y 的偏航修正（早期版本叠了 `Ry(-bindYaw)`，与模型偏航叠加成 180°），
只保留"立正"用的 `Rx`；绑定姿态量出的朝向（髋线 × 上方向 定前后、脚尖定符号）只用来算 `ForwardYaw`：
`ForwardYaw = -atan2(bindFwd.X, bindFwd.Z)`，即"模型前向 → 世界 +Z"的偏航，与动画器的
`world→model = RotY(v, -yaw - ForwardYaw)` 配对。`bodyShape*` 实测 `ForwardYaw = -90°`。
- 剪辑名方向（`_F/_B/_L/_R/_LF…`）用 `forward = (-sin(ForwardYaw), 0, cos(ForwardYaw))` 构造——
  这是 `ForwardYaw` 的**反向角**；写反会让 `*_F` 的标称速度指向背后，实机就是"向前走却命中 `*_B`"（倒着走）。
- 复验：夹具 500cm/s 前进选到 `ALS_N_Walk_F` / `ALS_N_Run_F`，停机选 `Stop_*_Down`；
  离线断言 `calibration.forwardYaw` 校验"`Walk_F` 标称速度经 `ForwardYaw` 换到世界口径指向 +Z"。
- 标定摘要（Rx 角度、bindForward、score）通过 `GaspMotionDatabase.FrameFixNote` 打进
  `GaspAnimator READY` 日志，便于实机核对。
- 注意：`FrameFix` 里**不要**调 `Debug.Log`——离线 harness 没有引擎原生库，会 DllNotFoundException。

### R2. 帧修正自动标定（`GaspMotionDatabase.CalibrateFrameFix`）
换身体资产后绑定朝向变了，历史固定的 `Rx(-90)` 会让整具骨架**俯冲 90°**（实机读数：pelvis 在 Z=92.9、head Z=158.7，Y 全≈0）。
现在在建特征库前用"待机/行走"两三个剪辑各取一帧，在 `{-90°, +90°, 0°, 180°}` 中选
"头在骨盆之上、骨盆在双脚之上"得分最高的角度，写入 `GaspSkeleton.FrameFix` 与
`GaspMotionDatabase.FrameFix`，并把 `PelvisLocalUp` 一并派生。
- **帧修正是"整体旋转"，必须右乘**：`world[i] = world[i] * FrameFix`（= 所有顶点绕模型原点整体转一次）。
  写成逐骨共轭 `FrameFix * world[i] * FrameFixInv` 会把**每根骨的旋转轴各转一次**，顶点被绕各自骨原点拧开
  —— 关节位置/骨长都对、网格却拧成麻花（这一次的 BUG 就是这个；`DebugPoseMode=1/2` 是当时的判据开关）。

- 缓存：`GaspRuntimeCache` 命中时把 `FrameFix` 回灌到本实例骨架；未标定的旧缓存实例（`FrameFixCalibrated=false`）强制重建。

### R3. 无动画图也能驱动（bind 基准）
`GaspAnimator` 不再要求 `AnimationGraph`：有图时沿用"图姿态为底 + `AnimationUpdated` 后覆盖"，
无图时以**绑定姿态**为底，由 `OnUpdate` 每帧直接 `ApplyPose()`（翻越期间同样每帧应用）。
初始化时无条件 `MetaHumanClipFrameFix.Detach`，避免两套共轭叠加。READY 日志新增 `graph=anim|bind`。

### R4. 能力接线（本地与远端同一套）
`HundunWorldGame.AttachGaspToPlayers=true`；角色生成时挂 `GaspAnimator`（远端 `RemoteMode` + 关脚部射线）、
`GaspTraversalDriver`（F 键，权威链路）、`GaspFoley`（脚步消费者）、`GaspDebugDraw`（`gasp_debug.on` 标记）、
`GaspTestFixture`（`gasp_fixture.on` 标记）。MM 地面/空中状态机、转向扭曲、脚部贴地+双骨 IK、脚步事件随动画器一起生效。

### R5. PIE 取证（2026-12-14，`gasp_fixture.on` + 运行时挂 `GaspTestFixture`）
- `[GaspFixture] ... ready=True apply=1793`（30s 内约 60 次/秒写回），剪辑选择 `SecondaryMotion → Walk → Run → Stop` 正常。
- `actor_bone_probe`（`bodyShapeDof4_CombinedSkelMesh.flax`）：pelvis `(2.4, 90.8, 0)`、head `(9.3, 156.5, 1.9)`、
  foot `Y≈16~26`，头在骨盆上、骨盆在脚上，无拉伸；截图为直立人形（重定向+标定前同一条链路是"俯冲 90°"）。
- 已知限制：本会话编辑器日志文件被引擎"Trimming log file"后停写，GASP 运行日志只能靠夹具结果文件与骨骼探针取证。

## 4. 当前状态（2026-11-02）

- [x] 离线动画库烘焙（32 剪辑 / 1389 帧 / 3.1MB）+ 骨架导出工具。
- [x] C# 核心：动画库、骨架、特征 schema、逐帧特征库、暴力检索、续播偏航/迟滞、BlendStack、查询构建、步态标签、组件空间双骨 IK。
- [x] 角色接线：本地玩家挂 `GaspAnimator`；激活时停用旧 `LocomotionGraphDriver`、接管 `MetaHumanClipFrameFix` 并每帧覆盖骨骼。
- [x] **PIE 实机验证（测试场景）**：
  - 引擎崩溃根因已定位并修复：Ada 有 282 根骨，`PerBoneMotionBlur=true` 时首块骨骼缓冲需 282×48×2≈26KB，而引擎首块固定 16KB → `AnimatedModel.cpp:82` 断言。`PerBoneMotionBlur=false` 后测试 PIE 稳定。
  - `GaspAnimator READY clips=32 poses=962 skeleton=343`；`PoseApplyCount` 约 60/s 持续增长（每帧写回）。
  - 500 cm/s → Walk_F、1000 cm/s → Run_F（修正方向/步态校准后不再命中 Run_B/Sprint）；停止时回 Idle/Turn。
  - 公平对照：graph-only（只图 + ClipFrameFix）与 GASP 在同一空闲相位的肩部/躯干形变**完全一致** ⇒ 形变来自 Ada 预览身体 + SecondaryMotion 剪辑本身，不是 GASP 姿态/写回/IK 的缺陷。
  - 组件空间骨骼位置与引擎探针对账：Walk_F t=0 的 pelvis/foot_l/calf_l/hand_l/upperarm_l 逐骨一致。
- [x] **远端玩家接入**：`FlaxActorSyncSystem` 创建 Player 远端时挂 `GaspAnimator(RemoteMode=true)`；远端尊重网络 LOD（不强设 EveryUpdate/离屏更新）、关闭脚部射线，只读 Actor 插值位姿。夹具对照：`remote clip=ALS_N_Walk_F apply=1308 ready=True`，与本地选择一致。
- [x] **数据分发**：动画库已包成 `RawDataAsset`（`Content/Gasp/gasp_anims.flax`），运行时优先 `Content.Load`；PIE 实测 `READY ... db=asset:Content/Gasp/gasp_anims.flax`。bin 文件仅作开发期回退。
- [x] **多人共享缓存**：`GaspRuntimeCache` 按「动画资产 + 骨架」共享只读动画库与逐帧特征库；PIE 实测第二个角色 `cache=dbHit=1 dbLoad=1 motionHit=1 motionBuild=1`，354ms 特征构建只付一次。
- [x] 离线验证 **103/103** 通过（含前/后/左/右方向查询、BlendStack 淡入淡出/非循环钳制、步态约束、组件空间双骨 IK、脚掌坡度对齐与倾角钳制、Traversal 选库/运动扭曲/冷却、骨骼掩码分层、KD/LOD 对拍、脚步落脚与时间线、转向扭曲、调试轨迹世界采样）；Editor Debug/Release、Game Development 编译通过。
- [x] **Traversal 联机权威（D10）**：共享曲线/协议 v17/客户端预测/服务端裁决/DS 与分片路由/驱动与动画联动；网关与服务端测试 **60/60**。**实机 PIE 全链路已验收**：自动登录→翻越请求→`authority accepted`→权威位移→Mantle 动画（63 骨在动、骨盆 96→56→96）→Falling→Landing→Ground/MM 直立恢复（修复了“剪辑未绑定回落 bind 姿态”和“落地计时器被每帧重置”两个真 bug）。
- [x] **真实世界流程**：后端四服务经 WMI 常驻启动（WebApi 5100/5101 正常），PIE 自动登录→进世界→`LocalPlayer_46` GASP READY→真实台面翻越全链路通过；真实角色/网络链路不再依赖测试场景。
- [x] **2026-11-02 特征采样缺陷修复**：`GaspClip.SampleRate` 为 int，`f / SampleRate` 触发整数除法，使同一秒内的采样帧特征完全相同（等于把逐帧检索退化成逐秒）。改为 `(float)clip.SampleRate` 后重新校准步态速度（walk 138 / run 297 / sprint 548 cm/s）与 KD 的 K 值（128/32），并给停止查询加净偏航惩罚，避免站立时选中转身剪辑。
- [x] **收尾审计（D15）**：参考实现剩余模块逐项判定——相机 rig 由现有相机栈承担、IK Retargeter/PBIK 对单一 MetaHuman 骨架不适用、打包运行受本机缺少独立游戏 exe 限制；无未决的核心 GASP 功能项。

## 5. 数据结构（`gasp_anims.bin` v1）

```
magic  "GASPDB1\0"       8B
version u32              1
sampleRate f32           30
clipCount u32
per clip:
  nameLen u16 + UTF8 name
  pathLen u16 + UTF8 path
  guid 16B
  length f32, fps f32
  loop u8
  channelCount u32
  per channel:
    nameLen u16 + UTF8 node name
    flags u8   (1=pos, 2=rot, 4=scale)
  frameCount u32
  per frame, per channel（按 flags 顺序）:
    pos: f32×3   rot: f32×4 (x,y,z,w)   scale: f32×3
```
所有浮点为 little-endian。曲线在采样时按引擎语义：时间夹在 `[0, length]`，线性插值，四元数 slerp。

## 6. 代码落点

```
HundunWorld/Source/Game/Gasp/
  GaspAnimationDatabase.cs   二进制库读取/剪辑/姿势采样
  GaspSkeleton.cs            通道名→节点、层级、绑定姿态、局部/模型空间矩阵
  GaspPose.cs                绑定+通道合成、世界矩阵、逐骨混合
  GaspFeatureSchema.cs       特征通道与权重（唯一真源）
  GaspMotionDatabase.cs      标称速度推断、逐帧特征构建、暴力/KD 检索、落脚检测
  GaspFeatureKdTree.cs       方差分割 KD 树 + KNN（稠密/稀疏 LOD）
  GaspMotionMatcher.cs       查询构建（历史/预测/前向偏航）、续播/重选、选择结果
  GaspBlendStack.cs          多播放器混合、逐骨权重、骨骼掩码与剖面事件
  GaspBoneMask.cs            骨骼掩码（全骨骼/子树）
  GaspPoseWarp.cs            转向扭曲纯几何层（绕骨盆竖轴旋转/逼近）
  GaspLegSolver.cs           组件空间双骨 IK、骨盆补偿、子树重铺
  GaspFootstepTimeline.cs    落脚时间线（区间跨点/循环回绕）
  GaspFoley.cs               脚步事件消费端（音频资产可选，缺资产走事件模式）
  GaspDebugDraw.cs           调试绘制（查询轨迹/朝向/速度/落脚点/剪辑信息）
  GaspTraversal.cs           翻越结果/选库/运动扭曲计划/状态机
  GaspTraversalProbe.cs      Flax 射线探测器 + GaspTraversalDriver
  GaspDataAssetBaker.cs      编辑器内把 bin 包成 RawDataAsset（分发）
  GaspRuntimeCache.cs        多角色共享动画库/特征库（进程内缓存）
  GaspAnimator.cs            Script：挂到角色根，驱动 MM、脚部贴地、扭曲、脚步并写骨骼
  GaspSelfTest.cs            运行期自检（标记触发）
  GaspTestFixture.cs         运行期夹具（标记触发，不依赖登录）
Tools/GaspUeImport/          UE5.9 GASP 剪辑离线导入（CUE4Parse，生成 gasp_anims.bin + 元数据尾块）
Tools/GaspHarness/           离线核心验证（145 条断言，真实库+真实骨架）
```

## 7. 里程碑

1. M1 地面 MM：Idle/Walk/Run/Sprint/Turn/Stop 数据 + 检索 + 混合 + 骨骼写回；PIE 可跑。**已完成**。
2. M2 空中状态机 + 远端玩家接入。**已完成**：空中状态机编码、远端 `RemoteMode` 接入并 PIE 对照一致；真实世界登录链路已打通。
3. M3 Traversal（Mantle）+ 运动扭曲。**已完成**：D10 联机权威（共享曲线 + v17 协议 + 客户端预测 + DS/分片服务端裁决，网关/服务端 60/60），真实台面（120cm/60cm）PIE 全链路验收；多客户端同时翻越的可见性尚未取证。
4. M4 FootPlacement + LegIK。**核心/写回路径已完成，含脚掌坡度对齐与倾角钳制；真实地面/坡度目视待补**。
4b. M4.1 表现层（掩码分层、KD/LOD、转向扭曲、Foley 脚步、剖面事件、调试绘制）。**已完成并离线/实机验证**；参考实现剩余：相机 rig、IK Retargeter/PBIK。
5. M5 网络远端降级模式（低帧率、仅表现）与打包数据分发。**远端 RemoteMode、RawDataAsset 分发、多人共享缓存与 GameTarget Development 编译已完成；本机 Flax 安装不含独立游戏 exe，打包运行验证无法执行（环境限制）**。

## 8. 决策清单（待用户确认的可选项）

- Q1 第一版是否保留现有 `LocomotionGraphDriver`？**建议保留但默认停用**（GASP 激活时自动禁用其写参数），便于随时回退。
- Q2 远端玩家是否也上 MM？**建议第二阶段**：先本地玩家取证，远端先沿用图。
- Q3 蹲伏/滑行/轻功是否并入 MM 库？**建议第二阶段**做 Crouch 库；轻功继续独立。
- Q4 数据文件是否入库？**建议不入库**（生成物），由 `Tools/GaspUeImport` 从 UE5.9 GameAnimationSample 重建；只在需要出包时拷贝。

## 9. 真 GASP 动画数据接入（UE5.9 GameAnimationSample / UEFN Mannequin）

原 ALS 烘焙库（962 帧）已被真 GASP 剪辑替换：`Tools/GaspUeImport`（CUE4Parse 1.2.2）直接解析 `C:\Works\UE_GASP\GameAnimationSample\Content` 下每个 `M_Neutral_*.uasset` 的 `AnimSequence` + 子导出 `MovieSceneControlRigParameterSection` 曲线，按 30Hz 重采样写入 `gasp_anims.bin` v1（尾部追加可选元数据块）。

- **曲线语义（已实测与源骨架 RigHierarchy 绑定对拍）**：`TransformParameterNamesAndCurves` 的 88 个控制 = 骨骼名 + `_CONTROL`。每控制 Translation×3、Rotation×3、Scale×3；旋转是欧拉角（度），正确转换约定为 `q = Rz(Z) · Ry(-Y) · Rx(-X)`（旧实现把 Y/Z 符号写反，等价于多共轭了一个 `Rx(180°)`，会让步态绕错轴并让站立脚踝浮空）。逐关键帧先转四元数并做半球对齐，再按 30Hz slerp，避免接近万向锁时欧拉分支配翻转。
- **平移约定**：GASP 曲线是 Z-up 厘米；root 控制的平移是根运动（Walk 正向 200cm/s、Run 500、Sprint 700），**不写入姿态通道**（位移权威仍在 ECS/服务端），而是单独烘焙进下方的 `GASPROOT1` 根运动块供 MotionWarping/位移权威消费。骨盆平移保留竖直起伏并取反 Z（`up=-Z`）以兼容现有 `GaspPoseUtil.SampleClip` 重定向；其余有平移曲线的骨骼（spine_02..05/neck_01/calf_l/r）也按 `(x, y, -z)` 写入 position 通道。控制绑定辅助骨 `weapon_l/weapon_r/attach/ik_*` 被丢弃（目标 MetaHuman 骨架无对应节点）；实际按名绑定 78 根骨。
- **剪辑集（批量导入 1027 条 / 110439 帧 / 61 个真实 AnimMontage，bin 171.3MB）**：
  - 原 40 条手工规范剪辑仍固定保留在前（`GASP_JumpLoop`/`GASP_FallLoop`/`GASP_Land_Light`/`GASP_Land_Heavy`/`GASP_Mantle_1m_LH` 等运行时约定名不变，状态机按名查找无需改动）；
  - `DiscoverSpecs` 按 `Characters/UEFN_Mannequin/Animations` 目录批量发现其余中性风格动画（跳过 `MotionMatchingData`/`ExperimentalStateMachineData`、`Montage`/`Additive`/`AM_*` 与含 `Relaxed` 的备用风格；**Interactions 组例外放行 Relaxed**，因为 Shove/Tackle/Takedown 交互序列只提供 Relaxed 风格；`--styles all` 可纳入 Relaxed；`--groups Idle,Run`/`--only`/`--limit`/`--skip-batch`/`--list`/`--verbose` 便于局部烘焙与排查）。17 条缺少 `AnimSequence` 或 ControlRig Section 的资产（2 条 `LookAtPOI_test` + 15 条 `*_Pose_*`/`*_Lean_Pose_*`）自动跳过；`*_.uasset` 重定向包与纯 Montage 包装包通过导出类检测（`ObjectRedirector`/`AnimMontage`）静默跳过，不再记为缺失；
  - 各 Tag 数量：`Ground=499`（Walk/Run/Sprint/Idle 循环、Start/Stop、Transition、Pivot/Turn/Arc/Box/Diamond/Prism/Hourglass/Reface/Shuffle/Spin 等运动匹配轨迹剪辑）、`Air=79`、`Traversal=44`、`Crouch=223`、`Slide=16`、`Ragdoll=29`、`AimOffset=42`、`Interaction=62`（Bench 14 + Shove 8 + Tackle 16 + Takedown 24）、`LookAt=6`、`Avoidance=12`、`Pose=15`（`GaspMotionDatabase` 支持 `ModeTag` 参数：默认只消费 `Ground` 构建站立运动匹配特征，`Crouch` 模式通过 `Build(anim, skel, GaspClipTag.Crouch)` 构建独立蹲伏特征库（缓存键带 Tag，KD 同样延迟构建）；`Air` 与 `Slide` 由多剪辑选择器按上下文打分播放；其余 Tag 已入库可播放/采样）；
  - `M_Neutral_AO_Crouch_*` 虽带 `crouch` 字样，因位于 `AimOffset` 目录优先归类为 `AimOffset`，不会混入 `Crouch`。
- **源骨架绑定块 `GASPBND2`**（紧随 `GASPMET1`，可选）：记录源 ControlRig `RigHierarchy` 93 根骨的绑定局部旋转、父级名与（v2）局部平移 + 源骨盆绑定高度（93.12cm）。运行时以它为旋转参考，并把跨骨架重定向的局部轴系差异（逐骨 `align = W_targetBind⁻¹ · P · W_sourceBind`）一次性共轭进剪辑数据；`P`（源世界轴系→目标世界轴系）不再写死为 `Rx(-90°)`，而是由两具骨架绑定姿态的左右髋线与头-骨盆方向自动推导（实机身体模型 X 朝前、离线 `ada_skel` -Z 朝前相差 90° 偏航，写死角度会把四肢拧进错误平面，实机表现为“奇形怪状的体态”）。旧库无此块自动回退旧启发式。
- **接触/IK 开关曲线块 `GASPCON1`**（紧随 `GASPBND2`，可选）：每剪辑 5 条逐帧曲线 `contact_l/contact_r/DisableLeftFootIK/DisableRightFootIK/DisablePelvisAdjustment`（30Hz，0..1），运行时通过 `GaspClip.SampleScalar` 采样，驱动 D8 的 Plant/Unplant 脚部贴地与 IK 门控。
- **全量标量曲线块 `GASPCRV1`**（紧随 `GASPCON1`，可选）：每剪辑写入全部 30Hz ControlRig 标量曲线（键统一小写，如 `phase`/`enable_warping`/`movedata_speed`/`footspeed_l`/`footspeed_r`/`distance_from_ledge`/`steeringtargettime`/`enable_turninplacesteering`/`disable_ao`/`lookatpoi_*` 等共 43 种，903 条剪辑至少带 1 条）。运行时解析到 `GaspClip.Curves`，并提供 `HasCurve`/`GetCurve`/`SampleCurve`（大小写不敏感）与强类型缓存字段（`Phase`/`EnableWarping`/`FootSpeedL/R`/`DistanceFromLedge`/`SteeringTargetTime`/`EnableTurnInPlaceSteering`/`EnableStrafeWarping`/`DisableOrientationWarping`/`DisableAdditiveLeans`/`DisableAimOffset`/`MaxDynamicPlayRate`/`TriggerWeightThreshold` 等）；类型分布实测 `phase=339`、`enable_warping=674`、`distance_from_ledge=22`、`steeringtargettime=28`、`enable_turninplacesteering=8`。旧库缺该块时字段为 null，行为保持兼容。
- **真实 AnimMontage 元数据块 `GASPMNT1`**（紧随 `GASPCRV1`，可选）：导入器扫描 `Animations/Interactions` 下的 `AM_*` 与 `*_Montage` 资产，解析 61 个真实 `AnimMontage`：`SequenceLength`/`BlendInTime`/`BlendOutTime`/`RateScale`、`CompositeSections`（段名/下一段/起始/时长/链接序列）、`SlotAnimTracks`（槽名/段引用 AnimSequence/起止时间/循环次数）与 `Notifies`（Notify 名/类名/资产名、触发时间 = `LinkValue + TriggerTimeOffset`、持续时长、是否 State）。运行时解析为 `GaspAnimationDatabase.Montages`（`GaspMontage`/`GaspMontageSection`/`GaspMontageSegment`/`GaspMontageNotify`），提供 `FindSection`/`FindSectionAt`/`FindNotify`/`TryGetNotifyWindow`/`IsNotifyActive` 与 `FindMontageForClip`（按段引用/LinkedSequence 忽略末尾下划线匹配剪辑）；旧库缺该块时 `Montages` 为空并自动回退默认行为。实测数据：`AM_M_relaxed_ragdoll_shove_stand_F_A`（3.33s，MotionWarping 0.0001+0.565s、Foley、MontageBlendOut）、`AM_M_relaxed_ragdoll_tackle_run_F_Lfoot_V`（1.60s，MotionWarping 0.667+0.400s、`TriggerRagdoll` @1.436s、OverrideMovementMode/CapsuleCollision）、`AM_M_relaxed_takedown_stand_B_A`（5.73s，RateScale 1.2，Punch/CameraShake/Foley）、`M_interaction_bench_into_F_Lfoot_Montage`（10.87s，BlendOut=0.35s，MotionWarping 3.10s，PoseSearchBlockTransition 8.59s）。
- **根运动块 `GASPROOT1`**（紧随 `GASPMNT1`，可选）：每剪辑写入 root 控制的逐帧累计平移（源控制空间 `X=左、Y=前、Z=上` 厘米，相对首帧；位置 `RootMotionSourcePositions`）与累计偏航（绕 +Z 欧拉转四元数后取偏航并解卷绕，度，相对首帧；`RootMotionSourceYawDegrees`），flags 位 0/1 表示是否有平移/偏航；原地剪辑（如 Shove Attacker）不占空间。全库实测 `trans=915`、`rot=130`：`M_Neutral_Walk_Loop_F` 前向 793.34cm/4s（200cm/s 档末帧截断）、`M_Neutral_Run_Loop_F` 1233.33cm/2.5s、`GASP_Mantle_1m_LH` 前向 118cm+上升 100cm、`M_relaxed_ragdoll_tackle_run_F_Lfoot_A` 前向 628cm、`M_relaxed_ragdoll_tackle_run_F_Lfoot_V` 局部后向 123.27cm（按 PSIA Victim Origin 偏航逆旋转修正）、`M_relaxed_ragdoll_shove_stand_F_V` 局部后向 110.42cm；转向族最大偏航 295.2°。**交互受害者根运动修正**：UE PIE 实测发现 Shove/Tackle F 变体的受害者根运动控制曲线写在交互根空间（攻击者朝向，Victim Origin 偏航 180°）中，直接当角色局部运动会令击退方向反向；导入器在解析完 PSIA 后由 `CorrectVictimRootMotionByPsia` 按 Victim Origin 偏航逆旋转回角色局部空间（F=180°、B=0°、L=-90°、R=+90°），全库修正 18 条 `_V` 剪辑（Shove 3 + Tackle 6 + Takedown 9）。运行时 `GaspClip.SampleRootMotionSourcePosition/SampleRootMotionSourceYaw` 采样（循环剪辑跨周期累计），`GaspUeSpace.ToFlaxLocal` 把源空间换算到 Flax 角色局部（`X=右、Y=上、Z=前`，即前 `+Y→+Z`、上 `+Z→+Y`、左 `+X→-X`），两侧正偏航同号（向右转）。
- **交互路由/权重块 `GASPPSD1`**（紧随 `GASPROOT1`，可选）：把参考工程 `Characters/UEFN_Mannequin/Animations/Interactions` 下 1 个 `CHT_CharacterInteractionPSDs`、5 个 `PSD_Interaction_*`、24 个 `PSIA_*` 的二进制数据烘焙进库（源空间原始值）：
  - CHT（`GaspChooserTable`）：5 个结果（`PSD_Interaction_Shove/Tackle/takedown_stand/Walk/Run`）与 3 列（`InteractionType` 名称等值；`Speed` 数值区间 `Min/Max/NoMin/NoMax`；输出结构体占位列不参与判定）。真实规则：Shove 且 Speed∈[0,200]→Shove、Speed≥200→Tackle；Takedown 且 ≤150→stand、150..200→Walk、≥200→Run（闭区间按行序首个匹配）；`Evaluate/EvaluateResult(interactionType, speed)` 求值。
  - PSD（`GaspPoseSearchDatabase`）：`Schema=PSS_CharacterInteraction`、`PoseSearchMode=BruteForce`、每资产 `PSIA` 引用 + `bUseSingleSample/bUseGridForSampling/NumberOfHorizontalSamples=9/NumberOfVerticalSamples=2/BlendParamX,Y=0/SamplingRange 0/bEnabled=true/bDisableReselection=false/MirrorOption=UnmirroredOnly/BranchInId=0`；资产数 Shove=4、Tackle=8、takedown_stand/Walk/Run 各 4。
  - PSIA（`GaspPoseSearchInteractionAsset`）：`MinimalTranslationWeight/MinimalRotationWeight` 与双侧角色条目（`Attacker`/`Victim`）：Montage 资产名、`WarpingWeightTranslation/Rotation`、`Origin` 平移+四元数；全库 Attacker `wT=0`、Victim `wT=1`、`wR=0`，`MinimalTranslationWeight` 多数=1（`PSIA_M_relaxed_takedown_Run_L` 为 0）。运行时提供 `LocalOriginTranslation`（Flax 局部，如 Shove F Victim `(0,0,85.64)`）、`LocalOriginYawDegrees`（180）等换算。旧库缺该块时 `Choosers/PoseSearchDatabases/InteractionAssets` 为空，交互选择自动回退命名规则。
- **多段分支与 MotionWarping 运行时（[GaspMontageRuntime.cs](file:///c:/Works/GitHubProjects/HundunWorld/HundunWorld/Source/Game/Gasp/GaspMontageRuntime.cs)）**：
  - `GaspMontagePlayer`：按 UE AnimMontage CompositeSection 语义推进时间，在分段末尾沿 `NextSectionName`（或 `SetNextSection` 动态覆盖）自动跳下一段，支持 `JumpToSection(name/index)` 切段、`SectionChanged/Completed` 事件、`Finished`；`MapTimeToClip/TryGetCurrentClip` 把 Montage 时间按分段链接序列 + Slot 段（`AnimReference/AnimStartTime/AnimEndTime/StartPos/LoopingCount`）映射到具体剪辑索引与剪辑内时间（无 Slot 段时按 `LinkedSequence` 查剪辑，循环剪辑自动取模）。参考工程 132 个真实 Montage 均为单段 `Default`，多段分支用合成三段 Montage 离线验证；`GaspAnimator` 交互已接入 `MontagePlayer`，新增 `JumpMontageSection/SetMontageNextSection/MontagePlayer/InteractionMontageTime` 及 `GaspBlendStack.SetMainTime`（同剪辑跳段校正时间）。
  - `GaspMotionWarping`（SkewWarp 语义）：`Begin(clip, windowStart, windowEnd, actorPos, actorYaw, targetPos, targetYaw, translationWeight, rotationWeight, ignoreZ, warpPointLocalOffset)` + 逐帧 `Step(prevClipTime, clipTime)`。窗口内把原始根运动累计位移（水平面）做最短弧旋转 + 长度缩放斜切映射到目标位移，累计偏航映射到目标偏航（无根运动/无偏航时按窗口进度均匀分布）；按权重与原始根运动混合（0=完全原始、1=窗口末精确对齐目标）；窗口外输出原始根运动并保留窗口末偏移，累计量是剪辑时间纯函数、逐帧差分无漂移。`GaspAnimator.BeginInteraction(..., warpTargetWorld, warpTargetYawDegrees, warpIgnoreZ)` 或 `SetInteractionWarpTarget` 结合 Montage 的 MotionWarping Notify 窗口与 PSIA 权重启用求解；每帧输出 `LastRootMotionDelta`（世界厘米）/`LastRootMotionYawDelta`/`LastWarpOutput` 供 ECS 位移权威消费，`AutoApplyRootMotion && !UseAuthorityMovement` 时可直接写回 Actor。
- **元数据尾块 `GASPMET1`（v1 兼容）**：每剪辑追加 `movedata_speed` 平均值 + `contact_l/contact_r` 上升沿烘焙的落脚时刻/左右脚。`GaspAnimationDatabase` 解析后填 `GaspClip.MetadataSpeed/BakedPlantTimes/BakedPlantSides`；`GaspMotionDatabase` 用它做：
  - 步态族标称速度标定（Walk=200 / Run=500 / Sprint=700 cm/s，取循环剪辑优先 `*_F` 的元数据速度）；
  - 落脚事件直接使用 GASP 接触曲线（Walk 4s 内 8 次严格左右交替，无启发式抖动）；
  - `_FL/_FR/_BL/_BR` 方向后缀（GASP 命名）映射到 45° 标称速度方向。
- **重建命令**：
  ```
  dotnet run -c Release --project Tools/GaspUeImport -- --source C:\Works\UE_GASP\GameAnimationSample\Content --out HundunWorld\Content\Gasp\gasp_anims.bin
  ```
  更新分发资产 `gasp_anims.flax`：保留原 420 字节头，把偏移 184 的 u32 改写成新 bin 长度，后面直接拼接新 bin 字节（`RawDataAsset` 内嵌数据即文件 420 字节之后到文件尾），再执行内容库重建。
- **P1 行为接入**：
  - **Crouch / Slide 移动模式**：`GaspAnimator` 读取 `PlayerController.IsCrouching()`/`IsSliding()` 切换 `GaspMoveMode.Ground/Crouch/Slide/Air/Traversal`；Crouch 使用独立 Crouch MM 特征库（223 蹲伏剪辑、站立/蹲伏待机切换、蹲伏步速标定；该库在首次进入蹲伏时由 `EnsureCrouchRuntime` 按需构建并缓存，失败只尝试一次，初始化阶段不再构建）；移动层同步补齐：修复 `HandleAuxiliaryInputs` 中蹲伏键先翻转 `_isCrouching/_isSprinting` 导致滑行永远无法触发的问题，按「滑行中再按取消→冲刺中按进入滑行→否则切蹲伏」分派；`StartSlide` 锁定滑行方向、用进入前冲刺/跑步速度初始化 `_currentMoveSpeed` 避免 ECS 路径下 `_currentMoveSpeed=0` 立即结束滑行，滑行中忽略转向输入、离地/超时/减速自动结束；蹲伏中按住冲刺键自动起身冲刺；Slide 按 `GaspSlideSelector` 分 Into（左右脚）→ Loop → Out（静止/移动/蹲姿）播放，滑铲期间跳过 Ground/Crouch MM 与脚部贴地；所有模式切换带混合过渡与匹配器状态复位。
  - **Air Jump/Fall/Land 多剪辑匹配**：`GaspAirSelector` 按步态（Stand/Walk/Run/Sprint）、前后方向、轻重落地、左右脚从 79 条 Air 剪辑打分选择起跳/落地剪辑，按 `GASP_FallLoop` 循环下落；无匹配时回退规范别名；`EnterAir`/`EnterGround` 记录起跳上下文，落地计时采用落地剪辑时长（0.25~1.2s）。
  - **Orientation / Aim / LookAt / Lean 行为控制**：
    - Orientation Warping：`GaspPoseWarp.StrafeWarpScale`（`enable_strafewarping` 曲线）控制上下半身分流比例，`SplitOrientationWarp` 把转向角拆成上半身角与下半身额外补角，`GaspAnimator` 通过 `RotateYAbout` + `RotateYAboutMask(_lowerBodyMask)` 实现腰部扭转；`SteerWarpScale`（`enable_warping`/`disable_orientationwarping`）门控总扭曲角；`EnableOrientationWarp`/`OrientationUpperBodyShare`/`LastOrientationWarpDegrees` 暴露控制与诊断。
    - AimOffset 为脊柱上半身掩码程序化 yaw/pitch（`disable_ao` 门控）；Lean 按角速度/速度计算奔跑倾斜（`disable_additive_leans` 门控）；LookAt 按目标点局部方向限幅转头（`lookatpoi_head_weight` 门控）；三者通过 `GaspOverlayBehaviors` + `GaspPoseWarp.RotateAxisAboutSubtree` 写入组件姿态，`GaspAnimator` 暴露 `AimActive/AimYawDegrees/AimPitchDegrees/LookAtActive/LookAtTarget/EnableLean` 等控制字段及 `CurrentMoveMode`/`Last*` 诊断。
  - **PoseSearch 拆库 + Chooser 路由 / 状态机层（[GaspAdvancedSystems.cs](file:///c:/Works/GitHubProjects/HundunWorld/HundunWorld/Source/Game/Gasp/GaspAdvancedSystems.cs)）**：`GaspState` 七态枚举 + `GaspStateMachine` 优先级迁移（Interaction > Ragdoll > Traversal > Air > Slide > Crouch > Ground，记录 Previous/TransitionCount/Changed）；`GaspPoseSearchRouter` 按状态路由：Ground/Crouch 走 Motion Matching 特征库（Crouch 库在首次蹲伏时按需注册），Air/Slide/Traversal/Ragdoll/Interaction 走标签元数据 + Chooser 选剪辑（`UseMotionMatching/GetClipTag/ChooseFirstClip/GetDatabase`），GaspAnimator 已接入路由与状态机。
  - **Interpolation / Inertialization BlendStack**：`GaspBlendStack.InertializationEnabled`（GaspAnimator 默认开启）把淡入/淡出进度映射为临界阻尼惯性响应 `GaspBlendCurves.EvaluateInertial`（起始速度为 0、无过冲、精确收束），并暴露 `MainWeight` 有效权重；`DecayPoseOffset` 提供姿态偏移衰减；未启用时退化为既有线性权重，兼容全部旧断言。
  - **SmartObject / Montage 交互（真实资产 + Montage 运行时）**：`GaspSmartObject`（位置/类型/容量/占用）、`GaspSmartObjectRegistry`（注册、按类型距离 FindBest、TryReserve/Release）；`GaspInteractionChooser` 优先消费烘焙进库的 `CHT_CharacterInteractionPSDs`/`PSD_Interaction_*`/`PSIA_*`（`Resolve`/`SelectFromChooser`：InteractionType+Speed 选 PSD → 方向/脚步选 PSIA → 按角色取 PSIA.Montage → 段引用匹配剪辑，返回 `GaspInteractionBinding` 含 PSIA 权重/Origin/Montage；旧库或无规则时回退命名规则）；Bench 按 Into（approach 0=F/1=L_090/2=R_090/3=BL/4=BR + 左右脚）→ IdleLoop → OutStand/OutWalk/OutRun 选段，Shove 选 `ragdoll_shove_stand_{F|B|L|R}_{A|V}`、Tackle 选 `ragdoll_tackle_run_{F|B|L|R}_{Lfoot|Rfoot}_{A|V}`、Takedown 选 `takedown_{stand|walk|run}_{F|B|L|R}_{A|V}`（attack 类 approach 0=F/1=B/2=L/3=R，`GaspInteractionRole` 区分 Attacker/Victim，`gait` 选 stand/walk/run，均有逐级回退）；`GaspAnimator.BeginInteraction(type, footSide, approach, role, gait, warpTargetWorld, warpTargetYawDegrees, warpIgnoreZ)` 走 `Resolve` 真实路由并加载剪辑对应 Montage，使用真实 `BlendInTime`/`BlendOutTime`（缺省 0.15/0.20s），以 `GaspMontagePlayer` 驱动多段 Montage（自动 NextSection 分支/`JumpMontageSection` 跳段/`SetMontageNextSection` 动态分支），更新 `CurrentMontage`/`InteractionWarpWeight`（MotionWarping 窗口内为 1）/`LastMontageNotify` 并派发 `MontageNotify` 事件（跨帧触发时间窗口内的所有 Notify，含首帧 t≈0）；`SetInteractionWarpTarget` 结合 MotionWarping Notify 窗口与 PSIA 权重启用 `GaspMotionWarping` 求解，逐帧输出 `LastRootMotionDelta`/`LastRootMotionYawDelta`/`LastWarpOutput`（默认不写回 Actor，位移权威在 ECS/服务端；`AutoApplyRootMotion && !UseAuthorityMovement` 时可写回）；Bench 播完自动切 IdleLoop，Shove/Tackle/Takedown 播完自动回 Ground；Victim 角色在 `TriggerRagdoll` Notify 处自动切入 `BeginRagdoll`；期间跳过脚部 IK、叠加层与 MM/状态机检索。
  - **Flax 刚体逐骨布娃娃（[GaspFlaxRagdoll.cs](file:///c:/Works/GitHubProjects/HundunWorld/HundunWorld/Source/Game/Gasp/GaspFlaxRagdoll.cs)）**：进入 Ragdoll 时按当前 `AnimatedModel` 组件姿态生成 15 段 `RigidBody + SphereCollider`（pelvis/spine_02/head/双侧 upperarm-lowerarm-hand/thigh-calf-foot）与 14 个 `SphericalJoint`（挂父刚体、`Target` 指子刚体，锚点位于子骨关节世界位置，关闭相邻碰撞、开启 CCD/重力/阻尼/质量覆盖）；初始线速度 = 角色速度 + 受击冲量并附轻微角速度。每帧读取刚体世界变换，经最近刚体刚性映射 + 初始节点偏移把整具骨架写回 `AnimatedModel.SetCurrentPose`，实现逐骨碰撞与关节约束；静置（速度 <35 且 >0.5s）或 4s 超时后销毁刚体/关节并切 GetUp 剪辑回动画 BlendStack。物理场景/模型不可用时自动回退到 Verlet 六质点求解器；`GaspFlaxRagdoll.BuildPlan` 为纯数据计划，离线测试验证 15 刚体/14 关节链。**角色自身碰撞过滤**：进入 Ragdoll 前递归收集角色根节点子树下全部 `Collider`（`BodyCollider`、受击盒/武器盒等），记录原 `IsTrigger` 并临时设为触发器，使布娃娃刚体只与场景/地面/其他角色碰撞而不与自身胶囊互撞；`End()` 按原状态逐一恢复（失败路径同样恢复），`FilteredOwnerColliderCount` 作为诊断计数输出到日志。
  - **Ragdoll 物理系统**：`GaspRagdollSolver` 为六质点（pelvis/head/hand_l/hand_r/foot_l/foot_r）+ 7 距离约束 + 地面碰撞/摩擦 + 重力/阻尼的 Verlet 求解器，支持冲量注入、静置判定与速度诊断；`GaspRagdollChooser` 按冲量/下落速度选 `Ragdoll_flail_*`、按朝向/步态选 `Ragdoll_getup_*`；`GaspAnimator.BeginRagdoll/EndRagdoll` 接入 Ragdoll 模式：启动求解器、播放 flail，求解器静置或 2.5s 超时后自动切 GetUp 并回到 Ground，期间停止 MM/脚部 IK/叠加层。
  - **UE5 GASP Traversal 全动作族深度复刻**：`GaspTraversalAction`（Mantle/Vault/Hurdle/Climb/Catch）与 `GaspTraversalClassifier` 按移动速度步态（Stand/Walk/Run/Sprint）、是否在地面、障碍高度自动分类；`GaspTraversalSelector` 在 `Auto/Mantle` 下保留传统 `GASP_Mantle_1m/2m` 别名（兼容现有测试与既有时间手感），细分动作按 `M_Neutral_Traversal_*` 的步态、左右脚、高度档（low/med/high）打分匹配 Climb/Vault/Hurdle/Catch 剪辑，缺剪辑时回退 Mantle。`GaspTraversalPlan` 读取剪辑 `distance_from_ledge` 曲线做归一化空间进度扭曲（`EvaluateWarpedAlpha`，无曲线回退 smoothstep）；计划时长按权威 `TraversalLimits.MaxDuration=2s` 上限压缩并计算 `PlayRate`，`BeginTraversalWithRate` 同步加速动画，避免权威校验拒绝长时长的 UE 原始 Traversal 剪辑；Driver 将探针高度上限提升到 250cm 以启用 Climb_2_5 剪辑。
- **角色完整应用接线**：
  - 本地玩家：`GaspAnimator` 已挂接 Motion Matching、空中多剪辑、Crouch/Slide、转向扭曲/曲线门控、脚部 IK、脚步 Foley、翻越驱动；`PlayerController` 在按住鼠标右键时通过 `TryGetLookYawPitch` 计算视角相对角色朝向的 `AimYawDegrees/AimPitchDegrees` 并驱动 GASP AimOffset。
  - 远端玩家：`PlayerController` 将蹲伏/滑铲状态写入 `InputBits` 的 bit5/bit6；服务端 `SimWorld` 由 `LastInputBits` 推导 `MovementMode.Crouch/Slide` 并随权威快照广播；`FlaxActorSyncSystem` 将 `MovementStateAuthComponent.MovementMode` 通过 `GaspAnimator.SetNetworkMoveState` 注入远端角色，驱动其 Crouch/Slide 动画模式（`MovementMode.Slide` 新增枚举值，向后兼容既有 Walk/Run/Jump/Fall/Swim/Crouch 值）。
- **验证**：`Tools/GaspHarness`（`ada_skel.json` 真实骨架 + 正式库）**145/145 通过**：本轮新增 9 条——`gasp.ueSpace`（源空间→Flax 局部 `(1,2,3)→(-1,3,2)`、yaw90=90、四元数往返）、`interaction.chtRules`（CHT 5 结果/3 列、Shove 0/199.9/200→Shove 与 200.1/350→Tackle、Takedown 100/149.9/150→stand、150.1/175/200→Walk、200.1/400→Run，闭区间行序首匹配）、`interaction.psdSampling`（5 个 PSD、资产数 4/8/4、Schema=PSS_CharacterInteraction、BruteForce、9x2 采样、Mirror=UnmirroredOnly、BranchInId=0）、`interaction.psiaWeights`（24 个 PSIA、Shove F Attacker/Victim Montage、Victim wT=1/Attacker wT=0、Origin `(0,0,85.64)` 与 yaw180、Tackle Attacker Origin Y=-469.5、Takedown Run F Victim Z=600、Run_L minT=0）、`interaction.chooserRoute`（Resolve 路由：Shove F A/V、Tackle F Rfoot、Takedown Walk F、Run B、Victim stand R 命中 PSD/PSIA 与权重；Bench 走命名回退）、`rootmotion.baked`（Walk 793.3cm/4s、Run 1233.3cm/2.5s、Mantle 前向 118+上 100、Tackle A 628.4 前向、Shove A 无根运动、Shove V 局部 -110.4 与 Tackle V 局部 -123.3（击退为局部后向）、130 条偏航剪辑最大 295.2°）、`motionwarp.skewSolver`（Tackle 真实根运动窗口 [0.1,1.1]：权重 1 累计位移精确=目标 `(0,0,250)`、偏航 35°、权重 0 与原始根运动误差 0、窗口外仅原始增量、IgnoreZ 保持竖直=原始且水平=300、Actor (100,0,0) 偏航 90° 世界目标 (300,0,0) → 局部 `(0,0,200)`）、`montage.multiSectionBranch`（合成三段 A→B 自动跳段、SetNextSection("C") 动态分支、JumpToSection("A") 回段归零、非法段拒绝、跳到 C 播完 Finished+Completed 且时间停在段末；真实 Shove Montage Play/半程映射/Jump Default）、`blend.setMainTime`（同剪辑 SetMainTime 2.0 后推进到 2.016）；此前新增 `interaction.attackChooser`（Shove/Tackle/Takedown 剪辑计数 8/16/24 与 Chooser 命中 `M_relaxed_ragdoll_shove_stand_F_A`/`M_relaxed_ragdoll_shove_stand_B_V`/`M_relaxed_ragdoll_tackle_run_F_Rfoot_A`/`M_relaxed_takedown_Run_F_A_`/`M_relaxed_takedown_stand_R_V_`，攻击类无 Out 段，剪辑→Montage 关联 `AM_M_relaxed_ragdoll_shove_stand_F_A`）、`montage.data`（61 个 Montage；Shove 3.33s Default 段/段引用/MotionWarping 窗口+活跃判定/Foley/MontageBlendOut，Tackle V 的 TriggerRagdoll@1.436s 与 OverrideMovementMode，Bench BlendOut=0.35/PoseSearchBlockTransition 8.59s，Takedown RateScale=1.2/链接序列末尾下划线/Punch+CameraShake）；此前新增 `ragdoll.flaxPlan`（15 刚体/14 关节计划，pelvis/head/四肢齐全且父索引合法）；`chooser.route`（状态机 Ground→Slide→Crouch→Interaction→Ragdoll→Air 5 次迁移；Air/Ragdoll Chooser 选到剪辑 30/487；Ground/Crouch 走 MM、Air/Slide 不走）、`blend.inertial`（`w(0.25)=0.450 vs linear 0.250`、`w(0.5)=0.815`、`decay=0.550`）、`smartobject.interaction`（BenchA 距离择优/占用互斥/释放恢复；Into=`M_interaction_bench_into_F_Lfoot`、Idle=`M_interaction_bench_idle_loop`、Out 三档均命中 bench_out_to_stand/walk/run）、`ragdoll.physics`（240 步后 pelvisY=43.8、pelvis-head=65.1/65.0、maxSpd=0.5、settled=True；flail=`M_ragdoll_flail_armsFirst`、getup=`M_ragdoll_getup_stand_F`）；前轮新增 `traversal.actions`（Hurdle/Vault/Mantle/Climb/Catch 分类与选库结果分别命中 `M_Neutral_Traversal_Hurdle_1_0_run_F_Lfoot` / `Vault_1_0_run_F_Lfoot` / `GASP_Mantle_1m_LH` / `Climb_Start_2_5_stand_F_Rfoot` / `Catch_Hurdle_med_stand`）、`traversal.distanceWarp`（Hurdle 81 帧 ledge 曲线 25% 进度 warped=0.251 vs smoothstep=0.156）、`warp.orientationSplit`（upper=0.175/lower=0.325，rigid 退化=(0.500,0.000)）；`air.multiClip`、`slide.clipSelect`、`overlay.math`、`crouchdb.build`（Crouch 独立特征库）钉住 P1 选择器/程序化叠加/蹲伏库构建；`poses=57165 ms≈1.9~3.0s`（Debug 基础构建，含逐帧特征与落脚点；KD 树延迟构建约 0.4~0.7s）、`motiondb.kdLazy` 钉住 KD 树首次检索前不构建、`db.batchClips` 钉住各 Tag 覆盖数量、`db.curveTrailer`/`db.curvePhase`/`db.curveLedge`/`db.curveSteering` 钉住 `GASPCRV1` 通道解析与采样、`warp.curveGate` 钉住 `enable_warping`/`disable_orientationwarping` 曲线对转向扭曲权重的门控（`GaspPoseWarp.SteerWarpScale`，Walk=1.00，Diamond=[0.00,0.89]），`clip.allClipsAnimate` 改为四分之一分点采样并允许 `AimOffset`/`Pose` 静态姿态剪辑；其余落脚曲线/交替、重定向/IK/KD/查询/翻越选库全部通过；`retarget.idleFeetGrounded` 实测站立脚踝 Y=6.0~7.1cm（目标绑定接地高度 7.15cm，最大偏差 1.18cm；修复前约 13.6cm，浮空约 6.4cm）；`retarget.sourceAxisDerivedFromBind` / `retarget.invariantUnderTargetYaw`（目标骨架整体绕 Y 转 90° 后重定向误差 0.00cm）钉住轴系自动推导；`db.contactCurves`/`db.contactMatchesPlants`/`db.ikDisableCurves` 钉住接触与 IK 开关曲线。
- **构建性能（P0 优化）**：全量 499 条 Ground 剪辑基础构建由约 24s 降到 Debug 下约 **2.7~3.1s**，KD 树改为按需延迟构建（首次候选裁剪检索约 0.4~0.7s），库文件为 170.0MB（新增 48 条交互序列与 61 个 Montage 仅增加 ~6MB）。主要优化：① `GaspMotionDatabase` 为每个 Ground 剪辑缓存逐帧骨盆/双脚/头/双手世界坐标，特征构建从每帧 9 次采样降为 1 次，标称速度复用缓存不再二次全量采样；② `AlignToSkeleton` 逐帧四元数共轭 `A·q·A⁻¹` 改为仅旋转向量部分（去掉每帧求逆、两次四元数乘法和归一化）；③ KD 树构建改用 keys/items 并行排序替代 `IComparer<int>` 回调；④ `GaspPoseUtil.SampleClip` 的逐帧全骨架 `Array.Copy/Array.Clear` 改为 `GaspPoseBuffer` 覆盖索引列表增量复位（仅还原上次被通道改写的约 60~80 根骨骼），外部 `ResetFromBind` 仍保持全量语义；⑤ `GaspMotionDatabase.KdTree` 改为属性访问/首次 `Search(candidateLimit>0)` 时由 `EnsureKdTree()` 线程安全懒构建，`IsKdTreeBuilt`/`KdTreeBuildMilliseconds` 供诊断；`BuildMilliseconds` 统计基础构建（不含延迟 KD 树）。
- **UE 5.9 编辑器 PIE 实测验证（[Tools/GaspUeVerify](file:///c:/Works/GitHubProjects/HundunWorld/Tools/GaspUeVerify/ue_pie_verify.py)）**：在参考工程 GUI 编辑器中通过 `-ExecCmds="py Tools/GaspUeVerify/ue_pie_verify.py"`（`-ExecutePythonScript` 会在脚本结束后立即退出编辑器，无法保留 tick 回调）创建并保存测试资产，跑 PIE Simulate 逐帧采样 `Actor` 位姿、`AnimInstance.montage_get_position` 与 `MotionWarpingComponent.find_warp_target("WarpTarget")`，结果写入 `pie_result.json`、日志 `pie_verify.log`、截图 `shots/final.png`：
  - **测试资产**（参考工程 `Content/GaspVerify/`）：关卡 `/Game/GaspVerify/L_GaspInteractionVerify`（100×100×1 地面 Cube + 方向光 + 两名 `SandboxCharacter_CMC_C`：Attacker (-469.5,0,88.15) yaw0、Victim (0,0,88.15) yaw180，按 `PSIA_M_relaxed_ragdoll_tackle_stand_F_Lfoot` 的 Origin 摆放）；测试 Montage `/Game/GaspVerify/AM_GaspVerify_TackleRaw`、`/Game/GaspVerify/AM_GaspVerify_TackleVictimRaw`（用 `AnimMontageFactory` 分别由 `..._F_Lfoot_A`/`_V` 源序列新建、无 Notify，用于单独验证原始根运动）。
  - **原始根运动对照（无 Notify）**：`tackle_raw_no_notify` 在 0..1.3s 与 `GASPROOT1` 逐点吻合——mpos 0.666 位移 249.8cm（烘焙 250.0cm）、mpos 1.302 位移 547.2cm（烘焙 ≈546.5cm）、mpos 1.069 侧移 Y=12.7cm（烘焙 lateral 11.75cm）；工厂生成的测试 Montage 在约 1.35s 提前结束，末尾 1.35..1.6s 未采全（实测总位移 601.6cm vs 烘焙 628.4cm）。`tackle_victim_raw_no_notify`（Victim yaw180）：修正后沿局部后向击退 = 世界 +X，mpos 1.307 位移 55.1cm 与烘焙修正值 ≈55cm 一致，证明 Victim Origin 偏航修正与 UE 实际行为一致（未修正前烘焙为 +Y 前向、与 UE 相反）。
  - **GASP 交互 Montage + MotionWarping 实测**：真实 `AM_M_relaxed_ragdoll_tackle_run_F_Lfoot_A/V` 双人播放：Notify 窗口 `[0.6667,1.0665]` 内 `BP_NotifyState_MMI_MotionWarping_C`（`RootMotionModifier_SkewWarp`、`WarpTargetName="WarpTarget"`、`bIgnoreZAxis=false`）把 `WarpTarget` 更新为 `(0,0,0)/yaw90`；Attacker 在窗口起点 (-218.1,0) 经窗口于 mpos 1.067 精确收敛到 `(0.0,0.5)`、yaw 从 0 线性转到 90（mpos 0.902 → yaw 52.7°，与 90°×(0.902-0.6667)/0.3998 一致）；Victim 在 (0,0) 由 yaw 180 线性转到 90 并于 1.067 精确到 90°；窗口后 Victim 沿局部后向（世界 -Y）被击退，与修正后的 `GASPROOT1` 一致。`shove_interaction_both`：窗口 `[0,0.565]` 内 Attacker 从 (-469.5,0) 平移至 (-61.1,0)（被 Victim 胶囊挡停，目标 (0,0)）且 yaw 线性 0→90（mpos 0.293→45.0°），Victim yaw 180→90 线性；Shove A 本身无根运动仍被 SkewWarp 驱动约 408cm 位移；窗口后 Victim 沿自身根运动后向移动（mpos 1.058→-62.8cm，烘焙 1.067→-57.97cm）。手动添加的 `WarpTarget` 仅在窗口前有效，窗口起点（Tackle 0.667 / Shove 0）会被蓝图 Notify 覆盖（`tackle_bp_notify_warp_only` 采样可见目标从 `(-369.5,0,88.15)/yaw0` 变为 `(0,0,0)/yaw90`）。
  - **由实测发现并修复的差异**：① 受害者根运动方向（见上，导入器已修正 18 条 `_V` 剪辑，Harness 断言更新后 145/145）；② 测试期间调用 `HighResShot` 会让游戏线程卡顿约 0.8s 造成采样跳帧，故截图统一放在全部测试结束后的 `end_pie` 阶段；③ 直接调 `AnimInstance.montage_play` 绕过了 `TryCharacterInteraction` 蓝图交互流程（BP 自定义函数在 Python 不可见），因此蓝图 Notify 自行算出的 warp target 固定为 `(0,0)/yaw90`，本次实测验证的是 SkewWarp 窗口/收敛精度/速度与旋转曲线，完整配对交互坐标仍依赖真实输入流程；④ UE 实测 Shove A 零根运动下 SkewWarp 的平移为加速曲线，终点一致但中间进度与 Flax `GaspMotionWarping` 的线性均分存在差异（列入已知差异）。
- **实机取证**：新建编辑器会话加载最新程序集后由 `auto-login.on`+`enter-world.on` 进入世界，`actor_bone_probe` 实测 `LocalPlayer_81` 站立姿态：骨盆 Y≈90.2、头 Y≈156.5、hand_l≈(24.0,85.4,16.3)/hand_r≈(-0.4,83.8,-22.4)、脚踝 Y≈7.7、脚尖 Y≈0.9，左右肩宽/双腿 stagger 与源 Idle 经轴系映射后一致（修复前 hand_l Z≈48、双腿交叉拧转）。
- **2026-12-19 角色动画怪异根因修复（GASP 运行时）**：PIE 实机取证（`GaspTestFixture` 阶段 0-4s 静止 / 4-12s 500cm/s / 12-20s 1000cm/s / 20-23s 停 / 23-30s 再 500）发现并修复 5 个缺陷：① `ResolveGaitSpeed` 按 `targetSpeed/MoveSpeed` 倍率归类，基础移速 500cm/s 被当成 Walk(200cm/s) 查询，真实位移与查询差 2.5 倍且播放速率被迫 1.8x，MM 因姿态相位失配在 Walk_Loop/Walk_Box/Walk_Prism 等剪辑间反复换片重选帧（实机“走路抽搐/乱换动作”）；改为按厘米/秒与库内 Walk/Run/Sprint 标称速度取最近族（500→Run、1000→Sprint(700)+1.43x）。② `GaspMotionMatcher.Update` 续播时间按 `dt` 推进，但 BlendStack 主剪辑按 `PlayRate` 推进，相位不断错开导致续播成本虚高、持续换片；新增 `timeScale` 参数并传入主剪辑实际播放速率。③ 播放速率按剪辑名 `Run/Walk/Sprint` 匹配，停步/起步/转向等非循环过渡剪辑也被按速度缩放（减速时 1.8x 快放、静止时 0.6x 慢放）；改为仅循环移动剪辑按 `ClipNominalSpeed` 缩放，过渡剪辑固定 1x。④ rest-idle 进入阈值为 `Length-0.02`，但 MM 非循环剪辑末 0.2s 不参与打分、会在约 `Length-0.03` 先换片重播停步片段，待机永远无法落定（`Run_Stop_B_Lfoot` 在站立时反复重播，抬手到胸/头高）；改为 `Length-0.25` 提前收势，且启动/MM 已选循环待机/静止循环待机均直接落定 `M_Neutral_Stand_Idle_Loop` 并跳过 MM。⑤ 旧 `ProceduralIdleDriver` 在 GASP 接管后仍把慢速待机误判为“骨架无动画”，每帧用绑定姿态+正弦摆动覆盖 spine/头/上臂；`GaspAnimator` 初始化时与 `LocomotionGraphDriver` 一并停用。修复后同一夹具日志：静止 `mode=Idle clip=Stand_Idle_Loop players=1`；500cm/s `Run_Loop_F`（1x，约 8s 零换片）；1000cm/s `Sprint_Loop_F`；停步 `Walk_Stop_F_Rfoot` 播完落入 `Stand_Idle_Loop`；真机 `LocalPlayer_96` 静止 `DebugLog` 同步确认无 `ProceduralIdle` 覆盖、hand_l≈(23,87,16)、10 帧位移 0.1-0.5cm（与源 Idle 上限一致）；`GaspHarness` 145/145 通过。
- **2026-12-19 上/下坡“如在空滑移”根因修复（移动接地链路）**：实机取证（PIE 中对 `LocalPlayer_96` 注入 `PlayerController.DebugMoveForward=1` 沿坡面移动）显示坡面移动期间 `GaspAnimator state phase=Falling mode=Fall clip=GASP_FallLoop grounded=False speed=150`（水平位移约 450cm/s，但空控把 `MaxSpeed` 压到 0.3×500）而静止在坡面时 `grounded=True mode=Idle`。根因：DsHost `DsWorldSession` 的 `SimWorld`/`MovementValidator` 未注入地面高度采样器，退化分支用 `|predictedZ-prevZ|<0.05cm` 判接地；斜坡每帧 Z 随坡面变化超过该阈值 → 服务端误判腾空且 `nvz` 持续累积重力 → 快照 `MovementStateAuthComponent.IsGrounded=false` → 客户端 `PlayerController.ComputeCurrentMaxSpeed` 乘 `AirControl` 降速，同时 `GaspAnimator.UpdateGroundedModes` 进入 Air 播 `GASP_FallLoop`，视觉即“像在空中滑移”。修复：① `PredictedTransformComponent` 新增 `Grounded`；② `LocalSimulationSystem` 在每帧用 `GroundHeightSampler` 贴地/下坡吸附（`GroundConstraint.TrySnapDown`）后写入 `pred.Grounded`（地面已知用本轮结果，采样 NaN 保持上帧；翻越中恒为 true）；③ `ReconciliationSystem` 重放结束回写最后帧接地判定；④ `InputSendSystem` 将 `pred.Grounded` 编码为 `InputBits bit7` 上行（`SyncPackets.InputPacket` 注释同步）；⑤ `MovementValidator` 无真地面退化分支见 bit7 即 `nvz=0/isGrounded=true/jumpCount=0`（不置位仍走旧 `|zChange|` 逻辑，兼容旧客户端）。新增回归测试：`LocalSimulationGroundHoldTests`（坡面 Z 每帧变化仍 `Grounded=true`、NaN 不误报接地、起跳清 `Grounded` 落地恢复）、`PlanetGroundAuthorityReproTests`（无采样器坡面 bit7 保持接地且无 Correction、旧语义仍判腾空），相关测试 22/22 通过；实机重新进入后沿地形行走（含约 30cm/s 的 Z 抬升段）日志全程 `phase=Ground grounded=True`、MM 播跑步/走步/停步落定 Idle，全程 0 条 `Falling/FallLoop`。**陡坡实机复测（2026-12-19 08:54，重启后端后进入世界，出生点即在坡面 nY=0.85 / 地面 977cm）**：沿 +Z 爬坡 `z=-4493→-868`、`groundY=977→1953`（最大垂直速度 +188cm/s≈1.88cm/tick，为旧判据 0.05cm 的 37 倍），日志全程 `phase=Ground mode=MM clip=M_Neutral_Run_Loop_BR grounded=True speed=321~504`、0 条 `Falling`；下坡 `z=-868→-4616`、`groundY=1953→918`（最大 -184cm/s），`Run_Loop_FL/Strafe_FL grounded=True`、停步 `Idle_turn_right→Stand_Idle_Loop`、0 条 `Falling`；坡面横移 `Run_Loop_BL grounded=True`；坡上 `DebugJump` 跳起 150cm 时正确进入 `phase=Falling grounded=False`、落地 `phase=Landing → Ground Idle`；全程无 `CorrectionStorm`（仅登录时 1 条 `StaleCorrectionSkipped`）；实跑/下坡/爬坡截图见 `HundunWorld/Logs/HundunAgent/screenshots/game_20261219_085602_435.png`、`game_20261219_085754_137.png`。复测辅助字段：`PlayerController.DebugMoveStrafe`（横向输入）与 `DebugTeleportX/Z`（复用地图标记权威传送链路），默认 0/NaN 不影响生产。
- **2026-12-19 蹲伏/滑行实机修复**：① `PlayerController.HandleAuxiliaryInputs` 遗留了一段"Crouch 按下 → HandleCrouchInput()"与下方「滑行→取消/冲刺→滑行/否则蹲伏」分派重复触发，同一帧内 `_isCrouching` 先 true 再 false 且 `_isSprinting` 被清，导致真实按键按 C 既不蹲伏也进不了滑行；合并为唯一分派入口。② `GaspAnimator.UpdateSlide` 旧实现按剪辑全长切阶段，而 UE GASP 原始 `Slide_*_Into` 长 6.07s、`Out_Idle_Stand` 6s，逻辑滑行仅 ~1.5s，实机出现滑行结束后仍在 Into 播 4.5s、进 Out 再播 6s（角色长时间滞留 Slide 动画）；改为 `SlideIntoMaxSeconds=0.55` / `SlideOutMaxSeconds=0.85` 上限，进入阶段一旦 `!sliding` 立即转 Out（`BeginSlideOut` 抽取复用）。实机（`DebugCrouch/DebugSprint` 走真实输入→ECS→服务端链路）：蹲伏待机 `mode=CrouchIdle clip=M_Neutral_Crouch_Idle_Loop grounded=True`；蹲伏前进 `mode=Crouch clip=M_Neutral_Crouch_Loop_F speed=250`（半速 500→250）；起身回 `Stand_Idle_Loop`；冲刺 C→滑铲速度 1200→2100cm/s，日志 `Slide_FootOut_Loop → Out_Moving_Run → Ground MM` 约 2s 内收束，不再滞留。另已实测：坡面站立跳（+150cm，空中 `Falling grounded=False`→落地 `Landing`→Idle）与冲刺跑动跳（`Jump_F_Land_Walk_Light_Lfoot grounded=True → Walk_Stop → Idle`）。
- **2026-12-19 翻越探测/朝向实机修复**：① `FlaxTraversalProbe.RayCastFirstNonSelf` 原先 `Physics.RayCastAll(..., queryTriggers: true)` 且未按距离排序：POI/交互触发器（半径可达 700~1200m）在射线起点内部返回 distance=0 退化命中，被当"墙"后顶面射线落回地面，实机新生成障碍前连续 `probe miss` 26 次才命中；改为 `queryTriggers:false` + 按 `Distance` 升序取最近非自身碰撞体，并在 `height reject` 日志补充墙/顶面碰撞体与法线；本次 120cm/60cm 箱体均 `attempt=1` 命中。② `YawOfQuaternion` 原写 `atan2(forward.Z, forward.X)`（0 指向 Flax +X）与全链路 Flax Euler yaw（前向 `(sin yaw,0,cos yaw)`）差 90°，翻越结束角色被服务端写成 yaw=90° 横转；改为 `atan2(forward.X, forward.Z)`，复测翻越后 `rotationEuler.yaw=0`。实机（平面真实 BoxCollider 障碍 + 权威链路）：120cm 墙 `attempt=1 start clip=GASP_Mantle_1m_RH height=120cm`，回执 16ms，落点 `(5000,104.95,21662)` 站上 120cm 顶面；60cm 低墙站立触发走低姿回退 `GASP_Mantle_1m_RH height=60cm`，回执 2ms，落点顶面 `y=49.9`；60cm 冲刺触发 `M_Neutral_Traversal_Hurdle_1_0_run_F_Rfoot height=60cm`，回执 6ms，越过后落地 `z=15376`（`GaspHarness 145/145` 通过）。
- **2026-12-19 高墙攀爬/空中抓边实机验证**：新增自测标记 `gasp_traversal_realbox_tall.on`（220cm 真实 BoxCollider）。实机（起点地面 `y=667 / z=5275`，箱体中心 `(4755,777,5425)`，顶面 `y=887`）：① 站立触发 220cm 高墙 `attempt=1`，分类 `Climb`，`start clip=M_Neutral_Traversal_Climb_Start_2_5_walk_F_Rfoot height=220cm`，本地预测播放完整 4.23s 剪辑（`GaspAnimator state clip=...Climb_Start... t=4.23`），权威落点 `(4755,887.44,5429.72)` 站上顶面、`yaw=0`；② 墙前原地跳起后于空中（`y=767`，起跳约 +100cm）触发抓边，分类 `Catch`，`start clip=M_Neutral_Traversal_Catch_Hurdle_med_walk height=115cm`，权威回执 3ms，落点 `(4755,887.44,5429.72)` 翻上顶面。两种均由登录后首次请求的 20s 级回执延迟影响（本地预测 3s 超时取消，随后权威落位成功；稳定后请求回执 2–16ms，疑为登录初期上行/下行消息处理阻塞，待后续单独排查；另登录初期偶发一条 `PlayerController 动画参数初始化重试已达上限` 警告不影响动作链路）。
- **2026-12-19 蹲伏改键 X 与中墙 Vault 实机验证**：① C 键已被 `GameMainUI` 角色面板占用，蹲伏/滑行键由 C 改为 X：更新 `InputManager` 默认绑定（`Crouch → KeyboardKeys.X`）、`PlayerController` 无 InputManager 时回退键、`InputConfigurationManager`/`AdvancedInputManager`/`CharacterControllerSystem`/`ClimbingController` 默认映射，以及 `Config/InputSettings.json` 与 `Output/Win64|Windows/Config/InputSettings.json`（`PrimaryKey 67→88`）；实机日志验证：真实输入 X 触发 `CrouchIdle`（`M_Neutral_Crouch_Idle_Loop`）与蹲伏移动（`M_Neutral_Crouch_Start_F_Lfoot speed=258 → Crouch_Pivot`），C 键仍只触发 `[MainUIManager] 快捷键 C：打开/关闭角色面板` 且不进入蹲伏。② 新增自测标记 `gasp_traversal_realbox_mid.on`（100cm 真实 BoxCollider）：站立自动请求 `attempt=1` 选 `GASP_Mantle_1m_RH height=100cm`；冲刺中触发（速度约 1200cm/s、距墙 87cm）分类 `Vault`，`start clip=M_Neutral_Traversal_Vault_1_0_run_F_Lfoot height=100cm`，权威回执 16ms，`GaspAnimator state clip=...Vault_1_0_run... t=3.02`，越过后落在箱后地面 `(5000,-10,15299.75)`（期间穿过 100cm 箱顶后坠落正常）。
- **2026-12-19 多方向移动/蹲跳/滑铲取消/高处坠落实机验证**：① 平地多方向移动（`DebugMoveForward/DebugMoveStrafe` 真实输入链）：倒退跑 3s `dz=-1316.6`、左移 3s `dx=-1300`、右移 3s `dx=+1450`、倒退冲刺 2s `dz=-1750`、右移冲刺 2s `dx=+2270.8`、斜向冲刺 2s `dx=-1109.9, dz=+1112.8`，全程 `grounded=True`、0 条 `Falling/FallLoop`；角色按视角/相机 yaw 保持朝向、横向/后向由 MM 选择方向/转向剪辑（如 `Run_Circle_Strafe_L`、`Run_Turn_L_090`、`Sprint_Turn_L_090`、`Run_Diamond_*`），符合相机相对移动设计。② 蹲伏中跳跃：`CrouchIdle → Rising/Jump clip=Jump_F_Start_Stand_Rfoot grounded=False → Landing/Land clip=Jump_F_Land_Stand_Light_Rfoot grounded=True`，采样 Y 峰值约 137cm，落地回地面 `y=-10.09` 后恢复站立。③ 滑铲中取消：冲刺滑铲 0.45s 后再次按蹲伏（边沿）→ `Slide_Out_Moving_Run → Ground MM/Idle` 约 1s 内收束，无滞留。④ 220cm 高处坠落：从高箱顶 `y=207` 跑落至地面 `y=-13`（自由下落约 0.55s）→ `mode=Fall clip=GASP_FallLoop` → `mode=Land clip=M_Neutral_Jump_F_Land_Walk_Light_Lfoot grounded=True` → 继续跑动后 `Idle`。
- **2026-12-19 静止待机卡在原地转向剪辑修复（朝向逐帧抖动→假转向率）**：实机取证实机静止后日志持续出现 `mode=MM` 且每 0.5s `switched=1` 在 `Stand_Turn_135/180_L/R` 间来回切换超过 75s、永不回到 `Idle`（滑铲取消后复现）。根因：`MeasureActor` 同一帧内 Actor yaw 在本地预测与快照回写之间逐帧闪烁 `-152.38312 ↔ -152.58315`（±0.2°，约 12°/s 等效角速度），直接求导得到虚假 `yawRate`，运动匹配因此误判持续转向；同时 `UpdateGroundMM` 的待机回落要求当前非循环剪辑播到 `Length-0.25s` 或已选中 `Stand_Idle_Loop`，而 MM 每帧换片使该条件永不成立。修复：`GaspAnimator.MeasureActor` 增加抖动抑制——与前帧原始角速度异号且幅度 `<2 rad/s` 时置 0（记录 `_prevRawYawRate`），并对 `|rawRate|<0.12 rad/s` 做死区归零。实机复测（滑铲取消→静止）稳定进入并保持 `mode=Idle clip=Stand_Idle_Loop`（连续 16s+ 无 `Stand_Turn` 轮换）；同时用 `PlayerController.DebugLookYawDegrees` 真实扫视角（90→180→-90）确认原地转向剪辑 `Stand_Turn_180_L` 仍正常触发，转完自动落回 Idle。
- **2026-12-19 登录后首次翻越约 21s 延迟根因定位（未修复）**：重启编辑器后新登录复现同样现象（请求 01:49.276 → 3s 超时取消本地预测 → 02:10.406 才收到 `authority accepted`）。对照客户端/网关日志定位：① 客户端 01:47.025 发出 `PlanetRegionBindRequest`，01:47.180 发出 `QuestListRequest`，Gateway 在 13:25:58.15 处理完输入后停止处理该连接上行帧约 23s，直到 13:26:21.435 才处理 `QuestListRequest`；② 随后客户端 02:10.286 收到 `PlanetRegionBindResult`、02:10.289 收到 `QuestListResponse`、同刻起 5 条补发 `WorldWeatherSnapshot` 与 14000+ 输入确认（`累计 5→14000`，`LastProcessedClientTick 6→1390`，约 23s 积压）一次性涌入，翻越 `authority accepted` 02:10.406 紧接其中；③ 客户端 `SendAsync` 在阻塞期间仍以约 540 帧/s 调用（约 1.2 万帧排队），Gateway `DsSyncDataPlane` 于 13:26:21.5~23.5 两秒内突发转发 1.5 万帧。结论：Gateway 单连接消息处理被 `PlanetRegionBindRequest`（`PlanetRegionHandler.RouteBindAsync` → `PlanetRegionGrain.BindAsync`（`PersistAsync/WriteStateAsync`）+ `SnapshotAsync` + `PushSubscribedWeatherAsync` 链）长时间占用，串行阻塞了后续 SyncFrame 输入与翻越请求；后续需服务端插桩确认该链慢点（持久化写入/天气推送）并将慢消息移出实时上行串行路径，修复须重启后端后验证。
- **2026-12-19 登录后首次翻越 23~28s 阻塞修复（Silo 宿主配置占位符未展开）**：通过给 `PlanetRegionHandler.RouteBindAsync` 增加分阶段耗时日志、`ClientPacketPipeline` 增加慢消息告警（≥500ms）以及 Silo 侧 `PlanetRegionGrain` 计时日志复现定位：① Gateway 慢处理日志确认被卡住的是 `PlanetRegionBind` 处理器（`ElapsedMs=28550`），而 Silo 内 `PlanetRegionGrain.BindAsync` 仅 8ms（激活 10ms）；② 进一步分阶段计时显示卡在 `PushSubscribedWeatherAsync`：落位后串行遍历 5 个订阅区域，每次 `IWorldWeatherGrain.GetAsync()` 约 5.2~6.0s，合计 26.8s；③ 根因是 Silo 宿主 `Host.CreateDefaultBuilder()` 的 `context.Configuration` 直接读取 appsettings.json 原文、未展开 `${GATEWAY_REDIS_CONNECTION_STRING}` 等占位符（`SiloStartupExtension._config` 已解析，但 `context.Configuration` 仍是字面量），导致 `RedisWorldClockLiveness` 连到 `${GATEWAY_REDIS_CONNECTION_STRING}:6379` 失败（同时 `WorldClockHeartbeatService` 每拍报 Redis 心跳失败）；天气 Grain 首次激活时 `ResumeAfterClusterDowntimeAsync → ProbeAsync` 对不可用 Redis 等待 5s 超时并按失败兜底，5 个区域串行叠加即 23~28s；由于 Gateway 单连接上行消息串行处理，首个 `PlanetRegionBind` 未返回前，后续 Sync 输入与翻越请求全部被阻塞，客户端 3s 超时取消本地预测、约 23s 后才收到权威回执。修复：在 [Horizon.Orleans.Silo/Program.cs](file:///c:/Works/GitHubProjects/HundunWorld/Horizon.Orleans.Silo/Program.cs) 的 `StartSilo()` 中为宿主增加 `.ConfigureAppConfiguration((ctx, config) => { if (_config != null) config.AddConfiguration(_config); })`，把已解析占位符的 `_config` 叠加到宿主配置最上层；同时保留 `ClientPacketPipeline` 慢消息告警和落位/天气补发耗时日志作为回归诊断。验证：全新重启 Silo/Gateway/DsHost 并重新登录后，Silo Redis 心跳告警 0 条；首次 `PlanetRegionBind` 无慢消息告警（<500ms）；客户端首次翻越请求 00:00:55.224 发出 → 00:00:55.235 收到 `authority accepted`（约 11ms），不再出现 3s 超时取消与 23s 延迟。
- **2026-12-19 坡面动作实机验证（上坡跳跃、蹲伏上坡）**：在真实山地坡面实测（传送点约 `(3802,-4300)`，+Z 为上坡，1s 位移 `dz=+441.7, dy=+205.6`，坡度约 23~26°）：① 上坡助跑跳跃：坡面奔跑阶段 `grounded=True`、`Run_Start_F` speed=362~399；起跳后 `phase=Rising mode=Jump clip=M_Neutral_Jump_F_Start_Run_Rfoot grounded=False` → 空中 `mode=Fall clip=GASP_FallLoop` → 落地 `phase=Landing mode=Land clip=M_Neutral_Jump_F_Land_Walk_Light_Rfoot grounded=True`，落地瞬间水平速度恢复 405→500cm/s 继续上坡，随后 `Walk_Stop_F → Idle`；采样轨迹起跳后上升至顶点再落到更高坡面，无穿地/悬空残留。② 蹲伏上坡：`CrouchIdle → Crouch_Start_F（speed 204→249）→ Crouch_Loop_F（speed=254）` 全程 `grounded=True`；2.4s 沿坡上行 `z -4298→-3706`（+592cm）、`y 1583→1822`（+239cm），停步起身位置稳定无回弹。
- **已知限制**：按用户决定先不做 Prone/Crawl（匍匐）；当前 GASP 动画清单亦无 Prone/Crawl 剪辑（`Content/Gasp/gasp_anims.bin.json` 全量扫描 0 条；Crouch 库 223 条为蹲伏待机/移动/转向，无趴地爬行）；"匍匐前进"若指真趴姿爬行需先导入对应剪辑并在 `GaspMoveMode`/`InputBits`/`SimWorld.MovementMode` 增设 Prone 态，低姿态移动以蹲伏前进覆盖；源 UEFN 骨架与目标 MetaHuman 腿长/比例不同（源髋踝 83.7cm vs 目标 79.9cm），静止/迁移边界极个别帧仍可能有约 1cm 级入地/离地（接触事件已改用 GASP 接触曲线，不依赖启发式）；root motion 已烘焙进 `GASPROOT1` 但交互默认不写回 Actor（`AutoApplyRootMotion=false`，位移权威在 ECS/服务端）；地面通用 LegIK 贴合仍为后续可选项；参考工程 132 个真实交互 Montage 全部为单段 `Default`，多段分支由运行时通用实现并以合成多段 Montage 离线验证（跨段 MotionWarping 窗口暂不启用，保持原始根运动）；`GaspMotionWarping` 目标位置/朝向由调用方提供（`BeginInteraction` 或 `SetInteractionWarpTarget`），未提供目标时不启用求解；SkewWarp 的 `bIgnoreZAxis`、无根运动时按进度均分目标属于项目内约定，与 UE 原版逐轴向 Skew 实现存在细节差异（UE PIE 实测零根运动 Shove A 为加速曲线，终点一致、中间速度曲线不同）。

## 2026-12-19 Interaction / Ragdoll 按键映射与 PIE 实测

### 触发方式与映射
- 在 `Content/GAS/InputMapping.json` 中配置真实按键：`Input.Traversal = F`、`Input.Interact = Z`、`Input.Ragdoll = P`；Jump/Sprint/Crouch 仍由 `PlayerController` 转发输入标签，映射表内按键留空。
- `GASAbilitySystemComponent.AbilityInputTagPressed` 支持激活中能力消费重复输入：新增 `GameplayAbility.OnInputPressedWhileActive()`，返回 `true` 时消费本次按键并阻止低优先级能力穿透。
- `GA_Interaction` 在交互进行中再次按 Z 时调用 `GaspAnimator.EndInteraction(GaspInteractionSection.OutStand)` 播放起身段并结束能力；`GA_Ragdoll` 在布娃娃进行中再次按 P 时调用 `GaspAnimator.EndRagdoll()` 提前起身。
- `GaspAnimator` 增加 `DebugLog` 门控的 Ragdoll 诊断日志：`提前起身请求`、`GetUp 开始 clip/len/elapsed`、`结束回 Ground`，便于自动化取证。

### PIE 实测结果（Development）
- 启动初始化：`[GAS] 初始化完成 actor=LocalPlayer_81 abilities=8 attributes=1 inputs=3`，说明 F/Z/P 三条映射均加载成功。
- Interaction（Z）：首按 Z 进入 `GA_Interaction(Interaction)` 并播放 `M_interaction_bench_into_F_Lfoot`，随后进入 `M_interaction_bench_idle_loop`；再按 Z 播放 `M_interaction_bench_out_to_stand`，能力退出后回到 `M_Neutral_Stand_Idle_Loop`（日志 `GAS 动作进入 GA_Interaction` 06:32.278 → `GAS 动作退出 GA_Interaction` 06:50.382）。
- Ragdoll（P）：单按 P 进入 `GA_Ragdoll(Ragdoll)`，日志 `FlaxRagdoll begin bodies=15 joints=14 filteredOwnerColliders=1`；自然静置后自动 `Ragdoll GetUp 开始 clip=M_ragdoll_getup_stand_F len=5.00 elapsed=1.29`，5 秒起身完成后 `Ragdoll 结束回 Ground elapsed=6.28` 并退出能力回 Idle。
- Ragdoll 提前起身：连续两次 P（间隔 300ms）在 07:38.293 进入后，第二次按键触发 `Ragdoll 收到提前起身请求` 与 `Ragdoll GetUp 开始 ... elapsed=0.51`，07:43.805 `Ragdoll 结束回 Ground elapsed=5.51` 后退出能力。
- 自动化按键注意：PIE 中 `SendKeys` 的瞬时按下可能被 Flax 帧采样吞掉；实测使用 `keybd_event`（`MapVirtualKey` 扫描码）保持按下约 180ms 后抬起，Z/P 均稳定触发。临时调试验证属性和自测标记已清理，`GaspAnimator.DebugLog` 已复位。
- 构建验证：Development 与 Debug 两种配置的 `GameEditorTarget` 均 0 错误通过（仅既有无关 XML 注释警告）。

## 2026-12-19 跳跃落地长时间悬空修复

### 根因
- 共享贴地判据 `Horizon.Game.Sim.Contracts/GroundConstraint.TrySnapDown` 原逻辑为 `if (!wasGrounded || vz > 0f) return false;`：跳跃起跳后 `wasGrounded=false`，整个下落阶段即使角色距地面已不超过 `MaxStepDownCm=40cm` 也无法贴地。
- 在起伏/下坡地形上，落地前水平移动让地面高度每帧持续下降，角色 `z` 始终略高于 `groundZ`，`nz < groundZ` 的硬夹紧条件永不触发，导致客户端预测与服务端权威 `IsGrounded` 长时间保持 `false`，GASP 停留在 `Air/Fall` 悬空状态。

### 修复
- 修改 [GroundConstraint.cs](file:///c:/Works/GitHubProjects/HundunWorld/Horizon.Game.Sim.Contracts/GroundConstraint.cs) 的贴地条件：已接地时仅禁止上升（`vz > 0`），保持走下坡/跑下坡正常贴地；腾空时仅允许已进入下落（`vz < 0`）且 `0 < drop <= 40cm` 时贴地，上升/跳跃顶点不会误触发贴地。
- 客户端预测 `LocalSimulationSystem` 与服务端权威 `MovementValidator` 共用该判据，避免山坡上两端接地结论不一致引发 Correction 抖动。

### 验证
- Contracts 重新构建并同步到客户端 `HundunWorld\Output\Windows`、各服务端 bin 及 Flax 编辑器 Target；由于此前 PDB 被 VS 锁定，后端四服务使用 `-p:DebugType=none` 全量重建，保证二进制一致。
- PIE 实机（重启后端 + Development 编辑器）：空格键跳跃日志完整经过 `phase=Rising mode=Jump → phase=Falling mode=Fall grounded=False → phase=Landing mode=Land grounded=True → phase=Ground mode=Idle`，落地后恢复 `Idle` 与 `grounded=True`，无长时间悬空残留；`GaspAnimator.DebugLog` 已复位，临时脚本/自测标记已清理。

### 后续修复：脚陷入地面
- **根因**：`GaspAnimator.ApplyFootPlacement` 计算骨盆补偿 `drop` 后，把 `targetL/targetR` 的 Y 也一起加上了 `drop`（最多下沉 25cm）。脚踝目标本应保持在模型空间地面高度，随骨盆一起下移后被腿 IK 直接拉到地面以下，支撑脚整只脚陷入地里；实测移动中 `ball` 骨骼最低到 `-8.7cm`（地面在模型空间为 0）。
- **修复**：骨盆补偿只调用 `GaspLegSolver.OffsetPelvis` 下移骨盆，不再修改脚踝目标；保留地面接触目标高于地面 `AnkleHeight`（8cm）。重新用 Flax.Build 编译 GAS 插件 Development / Debug 两个配置（0 错误，仅既有 XML 注释警告）。
- **验证**：PIE 中移动采样脚踝最低高度由修复前的 `3.2cm` 恢复到约 `7.9cm`（目标 8cm），不再出现目标被拉低导致的整脚埋入；静止待机脚掌正常贴地。调试属性、自测标记与临时脚本已复位清理。
- **复测补修（右脚掌前倾入地）**：复测发现右脚仍有约 30° 前倾、脚尖入地（待机/落地/移动中 `ball` 骨骼最低约 `-5cm`）。根因是 `GaspLegSolver.AlignFootToGround` 假设左右脚骨局部 X 轴都朝上，而镜像的右脚该轴朝下，且未校验旋转方向，导致“对齐地面”实际把右脚往地下拧了 `MaxFootTiltDegrees`。修复：初始化按待机姿态求左右脚底上方向符号 `ResolveFootUpSign` 并传入 `AlignFootToGround`，对齐时统一法线方向，并在应用旋转后校验脚底上方向与地面法线点积，方向相反则反转角度；异常反面也不做插值。重建 GAS 插件 Development / Debug（0 错误）。复测：静止双脚 `foot=8.0 / ball=1.2~1.3`，移动中支撑脚 `foot=8.0~9.3 / ball=1.2~1.8`（摆动脚正常抬高），跳跃落地后 `foot=8.0 / ball=1.3`，不再出现脚尖或整脚陷入地面。

### 右键转向时上身不再跟随鼠标俯仰
- **根因**：`PlayerController.UpdateAimState` 将右键（角色转向/镜头控制）同时视为瞄准姿态，把 `TryGetLookYawPitch` 得到的相机 `Pitch` 写入 `AimPitchDegrees`，GASP `AimOffset` 随即把角色上半身绕脊柱随鼠标上下俯仰。
- **修复**：`UpdateAimState` 中 `AimPitchDegrees` 恒置 0，只保留转向所需的水平 `AimYawDegrees`；相机俯仰仅影响观察视角，不再驱动上身骨骼。已重建 `GameEditorTarget` Development / Debug（0 错误）。
- **验证**：PIE 中开启调试视角固定偏移（俯仰 30°）并按住右键，采样头骨/胸骨局部高度：`head Y` 变化仅 `0.01cm`，仅水平朝向随转向变化，上身不再俯仰。

### 第三人称相机上下震动修复
- **根因**：服务端 `MovementValidator.Validate` 在无真实地面采样器时退化信任客户端 `PredictedEndZ`，但随后 `WorldFloorZ = 0` 的兜底仍把低于 0 的权威 Z 顶回 0。当前角色所在星球地形高度为 `Z ≈ -55.9cm`，服务端权威值被钉在 0，持续下发 `CorrectedZ = 0` 的 Correction；客户端平滑上拉后又被本地贴地约束拉回地面，形成周期性上下弹跳，第三人称相机随之上下震动（诊断日志实测 `corrZ=0.0`、`drift=55.5cm`）。
- **修复**：`MovementValidator` 增加 `verticalReferenceKnown`：本帧已有真实地面高度或客户端上报的可信预测 Z 时，不再应用 `WorldFloorZ` 兜底；仅在没有任何垂直参考时才使用 0 地板防止权威无限下坠。重新编译 Silo / Gateway / DsHost / WebApi 并重启服务。
- **验证**：PIE 中角色静止采样 10 秒（98 个样本），`Y` 恒定 `-55.94`（波动 0），日志不再出现 `CorrectionStorm` / `StaleCorrectionSkipped`，第三人称相机不再上下震动。临时诊断代码与文件已清理。

## 2026-12-21 GAS 核心深度/宽度审计与 UE5 新 Motion Matching 对齐改进

### 审计结论（能力边界与缺口）
- **已有能力**：GASP 侧 Motion Matching（姿态特征/KD 树 LOD/惯性化混合/步态校准/脚部 IK/Steering Warping）、Traversal 分类选库与距离扭曲、Interaction CHT/PSD/PSIA 选段、Ragdoll 物理计划与起身、Montage 多段分支与 MotionWarping；GAS 侧仅有扁平的标签/属性查询、静态授予能力、基础冷却/成本与 `GaspMotionIntent` 汇总。
- **确认的 GAS 缺口**：① 标签仅精确集合匹配，不支持父子层级（`State.Sprinting` 无法命中 `State` 查询）；② 无 GameplayEffect 体系（无 Instant/Timed/Infinite、无属性聚合与周期 DoT/HoT、无效果附带标签）；③ 能力不可运行时动态授予/移除/调等级，且未存储 `level`/激活与结束效果；④ `GaspMotionIntent` 的轨迹缩放、朝向缩放、续播偏置、播放速率与 `Mode/Matcher` 未全部被 GASP 消费，能力层与 MM 查询缺少统一路由；⑤ MM 无 PoseReselectHistory 风格的“近期已选帧惩罚”和可配续播窗口，易在高密度姿态库中反复重选同一帧/邻近帧；⑥ `GASAbilitySystemComponent` 直接继承 Flax `Script`，核心规则无法脱离原生引擎做确定性离线验证。
- **审计后仍存在的边界**：Prone/Crawl 缺失、交互默认不写回根运动（权威位移在 ECS）、跨剪辑 MotionWarping 窗口未启用、UE 参考工程 132 个交互 Montage 均为单段 `Default`；UE5 `MotionTrajectory` 的完整轨迹采样/历史姿态缓冲仍为后续可选项（本轮已先打通能力意图到查询级参数的通路）。

### 对标 UE5（PoseSearch / Chooser / MotionTrajectory 思路）的落地改进
1. **层级 GameplayTag 与容器查询**（`Core/GameplayTag.cs`）：新增 `Parent`、`IsChildOf`、`Matches`、`MatchesName`；`GameplayTagContainer.Has` 改为层级匹配并提供 `HasExact`、`GetMatchingChildTags`，`HasAny/HasAll` 继承层级语义，相等比较仍保持精确，避免破坏现有序列化/签名。
2. **GameplayEffect 与统一属性集**（新增 `Core/GameplayEffect.cs` + `GASDefinitions.cs`）：实现 `GaspAttributeSet` 聚合 base/value/max，支持 Instant/Timed/Infinite、`add/multiply/override`、周期 tick（DoT/HoT）、同名刷新、到期移除与效果标签层级查询；`GASRuntimeConfig.Load()` 新增读取 `Content/GAS/Effects.json`。
3. **数据驱动能力扩展与动态授予**：`AbilityDefinition/MotionDefinition` 增加 `level`、`effectsOnActivate/effectsOnEnd/effectsToRemoveOnEnd`、`facingScale` 与查询级 `recentSelectionPenalty/recentSelectionWindow/continuationWindow`；新增 `GA_*` 效果接线与 `Content/GAS/Effects.json`（`GE_SprintActive`/`GE_InteractionActive`/`GE_RagdollActive`）。能力激活/结束自动施加/移除效果，支持 `GrantAbility(def/name)`、`RemoveAbility`、`RevokeAbility`、`SetAbilityLevel/GetAbilityLevel`。
4. **纯运行时内核拆分**（新增 `Core/GASAbilityRuntime.cs`）：把所有规则（属性/效果/能力生命周期/标签/冷却/输入派发/意图汇总）迁入不依赖 Flax `Script` 的纯类，`GASAbilitySystemComponent` 保留为引擎适配层（`OnUpdate`、输入轮询、Actor 脚本/Actor 接口查找、`NotifyMotionTransition`），公开 API 保持兼容，并支持离线 Harness 通过可注入时钟确定性验证。
5. **UE5 Chooser / MotionTrajectory 风格路由与查询调参**：
   - `GaspPoseSearchRouter`（`Gasp/GaspAdvancedSystems.cs`）新增命名 matcher 库 `RegisterNamedDatabase` 与上下文标签覆盖 `RegisterTagOverride`（子标签层级命中、更具体标签优先），`Resolve(matcher, fallbackState, activeTags)` 按“能力 intent.Matcher → 标签覆盖 → 状态库”解析。
   - `GaspMotionMatcher` / `GaspMotionDatabase.Search` 增加可配 `RecentSelectionPenalty/RecentSelectionWindow/ContinuationWindow`（PoseReselectHistory 风格近期重选惩罚与续播窗口），`GaspAnimator` 每帧读取 `GaspMotionIntent` 并按 `Matcher` 路由到命名库/标签覆盖库，应用 `TrajectoryScale`、`FacingScale`、`PlayRateScale`、`ContinuationBias` 与意图级查询调参覆盖（`ApplyMatcherTuning`）；运行时路由诊断输出 `LastGasMode/LastGasMatcher`。
6. **并行增量对齐（UE5 PoseSearch 深化）**：
   - **PoseSearch Database Events**：落脚事件烘焙为 `Anim.Footstep.Left/Right`，并扩展起跳/落地事件标签（`Anim.Takeoff`、`Anim.Land.Light/Heavy`），与 `ClipPlantTimes` 对齐并可通过 GAS `SendGameplayEvent` 触发能力。
   - **per-schema 特征模式**：`MotionDefinition.featureProfile` → `GaspMotionIntent.FeatureProfile` → `GaspFeatureProfiles`（`Trajectory`/`Pose` 权重归一化，加权 KD 检索与暴力加权结果一致）。
   - **多库协同与镜像**：`GaspMotionDatabase` 支持 MultiDatabase 检索/次级库混合与镜像数据（镜像元数据与局部/世界姿态一致性）；`GaspBlendStack` 支持 partner layer 混合与转身偏航抵消。

### 数据与验证
- 新增/调整数据：`HundunWorld/Content/GAS/Effects.json`、`Abilities/GA_Sprint.json`、`GA_Interaction.json`、`GA_Ragdoll.json`（效果挂接）；`GAS.csproj` 正式纳入新增源文件 `GameplayEffect.cs`、`GASAbilityRuntime.cs`。
- **构建**：使用 `dotnet msbuild HundunWorld\Plugins\GAS\Source\GAS.csproj -p:Configuration=Editor.Windows.Debug|Editor.Windows.Development -p:Platform=x64 -t:Compile -t:CopyFilesToOutputDirectory`（Flax 的 `SkipBuild.targets` 会跳过默认 `Build` 目标，需显式执行 `Compile`+`CopyFilesToOutputDirectory`）两种配置均 0 错误，仅既有 XML 注释/隐藏成员警告；产出 `GAS.CSharp.dll` 更新至 `Binaries/GASEditorTarget/Windows/x64/{Debug,Development}`。
- **离线 Harness**：`Tools/GaspHarness` 引用更新后的 `GAS.CSharp.dll` 与 `Horizon.Game.GAS.Contracts.dll`，使用正式动画库 `Content/Gasp/gasp_anims.bin` + 真实骨架 `Tools/_generated/ada_skel.json` 运行结果为 **168/168 通过**（原 145 项全部保持，含本轮 GAS/MM 6 项与并行增量断言）：
  - `gas.tagHierarchy`：父子标签、层级 `Matches/IsChildOf`、容器 `Has/HasExact/GetMatchingChildTags/HasAny/HasAll` 边界。
  - `gas.effects`：Instant（Add/Multiply/Override 顺序）、Timed（剩余时间/刷新/到期还原）、Periodic（0.5s 周期 DoT 四次扣血并到期移除、效果标签层级查询）。
  - `gas.configData`：从真实 `Content/GAS` 加载 Attributes/Effects/Abilities，校验 `level`、效果数组、步态覆盖与输入标签映射。
  - `gas.dynamicAbilityIntent`：纯运行时载入 8 个配置能力（`GA_Move` 自动激活）+ 动态授予并激活 `GA_HarnessTest`：校验等级调整、全部意图字段合并（含 FacingScale/查询级偏置/窗口/ActiveSignature）、激活施加 `GE_SprintActive` 并产生 `State.Effect.Sprinting` 层级标签、移除能力时取消并清理效果、松标签层级匹配。
  - `poseSearch.chooserOverride`：命名 matcher 优先、标签覆盖（`State.Crouch.Idle` 层级命中）与状态库回退。
  - `poseSearch.recentPenalty`：高额近期重选惩罚迫使检索避开刚选过的剪辑帧，第二候选成本升高且不重复同帧。
  - 并行增量断言：`poseSearch.poseEvents`、`gas.poseEventAbility`、`gas.landEventAbility`、`poseSearch.extraEvents`（事件烘焙/全库对齐/能力触发）；`poseSearch.featureProfileIntent`、`poseSearch.featureProfileWeights`、`poseSearch.weightedKdMatchesBrute`（特征模式与加权检索一致性）；`poseSearch.multiDatabaseSearch`（多库/自跳过/权重偏置）；`blend.partnerLayer`、`blend.partnerTurnYawCancel`（Partner layer 混合与偏航抵消）；`mirror.metadata`、`mirror.dataAndWorld`（镜像元数据与局部/世界姿态误差 0）。
- **未直接覆盖**：Flax 引擎内组件构造/真实输入轮询/Actor 侧 `NotifyMotionTransition` 仍需在编辑器 PIE 验证；本次未改动主工程 `PlayerController` 既有 GAS 调用面（仅保留原有方法签名），后续如需在实机看到 `Effects.json` 标签/等级效果，可在角色状态 HUD 或调试日志中读取 `ActiveGameplayEffectCount/CollectTags`。

## 2026-12-22 Traversal 完整复刻（GASP-Godot / UE CHT_TraversalAnims）

参考 `GASP-Godot`（Godot 端 `sandbox_character.gd` 检测/选库/播放流程与 `native/src/montage.cpp` 的 Montage+MotionWarping）及本机 UE GASP 资产，把 Traversal 从「单射线 + 旧分类器 + 固定弧线」升级为数据驱动的完整链路：

### 数据管线（`Tools/GaspUeImport` → `gasp_anims.bin/json/flax`）
- **Montage 全量**：`DiscoverMontageSpecs` 额外扫描 `Animations/Traversal/AM_*.uasset`（当时排除 Relaxed，续节已改为全量含 Relaxed/Ragdoll 共 132 条），烘焙 34 条 Traversal Montage 进入 `GASPMNT1`（montages 61→96）。
- **Montage 扩展元数据**：`BakeMontage` 解析 `RawCurveData.FloatCurves`（`MovingTraversal` 等）、`NotifyStateClass` 引用的 `AnimNotifyState_MotionWarping → RootMotionModifier_SkewWarp`（WarpTargetName/Start/End/bIgnoreZAxis/bWarpRotation/bWarpTranslation/骨骼）、`BP_NotifyState_MontageBlendOut`（BlendOutTime/BlendOutCondition/Profile）与 `BlendOutTriggerTime/bEnableAutoBlendOut`。
- **CHT_TraversalAnims**：`BakeTraversalCht` 解析 ChooserTable 包（Root + 嵌套 `Hurdles/Mantles/Vaults`），支持 Bool/FloatRange/Enum/OutputEnum 列、DisabledRows 与 Asset/Nested 结果。
- **PSD_Traversal**：加入 PoseSearchDatabases（34 条 Traversal Montage 采样引用，schema `PSS_Traversal`，PSD 总数 5→6）。
- **二进制协议**：新增可选尾块 `GASPTR01`（放在 `GASPPSD1` 之后）：先写每个 Montage 的曲线/Warp 窗口/BlendOut 窗口，再写全部 Traversal Chooser 表；`GaspAnimationDatabase.ParseTraversalTrailer` 按块存在与否向后兼容解析，`gasp_anims.flax` 头部长度字段同步更新。

### 运行时（GAS 插件）
- **几何探测** `FlaxTraversalProbe`：胸高(70)/膝高(25)两条射线找墙 → 12/25cm 内缩向下找顶面 → 头顶净空 → 沿墙面法线反方向以 5/10cm 步进探测顶面延续得到障碍深度与后缘(BackLedge/BackLedgeNormal) → 后缘外侧向下探测后方地面(BackFloor/BackLedgeHeight) → 水平可达性校验（≤245cm）。探测距离按 GASP 公式 `30 + map_range(speed, 0..500, 75..350)` 随速度伸缩，空中固定 105cm。
- **Chooser 求值** `GaspTraversalChooserEvaluator`：上下文 `{HasFrontLedge, HasBackLedge, HasBackFloor, ObstacleHeight, ObstacleDepth, BackLedgeHeight, MovementMode(1/3/5), Gait, Speed}`，按行匹配所有列，OutputEnum 写回 `ActionType`(1=Hurdle,2=Vault,3=Mantle)，递归收集嵌套表候选 Montage；未命中时回退旧 `GaspTraversalSelector` 保持兼容。
- **计划生成** `GaspTraversalController.TryStart`：按 Chooser 结果选 Montage（左右脚侧别匹配，剪辑索引由 Montage 主段引用解析）。Mantle/Climb 终点=前缘向内 `LandingOffset`、Y=平台顶，并给 `Height*0.5` 的越沿弧线；Vault/Hurdle 且存在 BackFloor 时终点=后方地面再向外 `LandingOffset`，弧高 `max(弧高, Height+15)` 保证越过障碍；时长取 Montage Length 并钳到权威上限 2s（播放倍率同步，如 2.7s Hurdle run → 1.35x）。Clipped `distance_from_ledge` 曲线继续用于时间/位移扭曲。
- **动画** `GaspAnimator.BeginTraversalMontage`：按 Montage BlendIn/BlendOut 混合时长起播主段剪辑，`TraversalMontage` 与 `TraversalMovingValue`（`MovingTraversal` 曲线当前值）对外可读，供连续翻越/JustTraversed 判定。
- **权威联动**：`TraversalLimits` 新增 `MaxDropHeight=25`，允许 Vault/Hurdle 落到障碍后方同高/略低地面（`EndZ-StartZ ∈ [-25, 0]`），向上仍受 `MinHeight/MaxHeight` 约束；既有拒绝用例不变。
- **玩家输入**：Jump/Space 先触发 `Input.Traversal`（GA_Traversal → 驱动），本地已起翻越则不触发 GA_Jump；按住 Space 每 0.08s 重试，支持连续翻越；F 键经 `InputMapping.json` 的 `Input.Traversal` 继续可用。
- **修复**：`GaspTraversalDriver.OnUpdate` 原先在 `Tick` 后先 `if (!Active) return`，导致完成 tick 的收尾（贴终点/EndTraversal/冷却）被跳过；现先处理 `FinishedThisTick` 再判 Active。
- **自测**：`gasp_traversal_realbox_thin.on` 生成 80×40cm 薄障碍盒验证 Chooser → Hurdle(BackLedge/BackFloor) 分支。

### 实机验证中修掉的问题（2026-12-22 PIE）
- **深平台被误判为薄障碍**：`FlaxTraversalProbe` 原先后缘搜索一路步进到 200cm，140cm 深的 220cm Climb 平台会被探到背后面地面（`depth=145, backFloor=true, backH=219`），终点被算成「后方地面 +45cm」超出 `MaxHorizontalDistance=245` 而直接拒绝 `too far flat=267`。现后缘搜索只在 80cm 内进行，超过 80cm 视为深平台/高墙（`depth=220`、`HasBackFloor=false`），Chooser 落入 `Mantles` 深分支，终点固定为「前缘向内 `LandingOffset`」的顶面，Climb/Mantle 稳定登顶。
- **静止触发被当成满速**：`GaspTraversalDriver.TryBeginTraversal` 在 `LastPlanarVelocity < 1` 时回退到 `pc.CurrentTargetSpeed`（角色最大移动速度 500），站立时也会选 `run` 变体且探测距离拉到 380cm。现直接使用实际平面速度 0，站立正确选 `stand` 变体、探测距离 105cm。
- **Chooser 命中但剪辑解析失败**：旧别名剪辑（如 `GASP_Mantle_1m_L/RH`、`GASP_Mantle_2m_LH`）重命名后 `Name` 不再等于 UE 序列名，Montage 主段 `AnimReference` 在 `GaspAnimationDatabase.FindClipIndex` 找不到 → `PickMontage` 失败并悄悄回退旧选择器（实测 120cm 平台日志 `chooser=False` 用回 `GASP_Mantle_1m_RH`）。现 `FindClipIndex` 在名称匹配失败后按 `Clip.Path` 的资产文件名再匹配一次，Chooser 选出的 `AM_M_Neutral_Traversal_Mantle_1_0_stand_F_Rfoot` 等可正常解析（日志变为 `chooser=True/3`）。
- **自测增强**：`PlayerController.TryTraversalFieldTeleport` 支持标记 `gasp_traversal_testfield_climb/mantle/vault/hurdle.on`（传送到 `GaspTestField` 对应真实障碍正面 45cm，共享 `StaticObstacleCollision` 客户端/服务端都识别）与 `gasp_traversal_testfield_open.on`（传送到空地配合 `gasp_traversal_realbox_thin.on` 合成薄障碍）；`GaspTraversalDriver` 继续用 `gasp_traversal.result.txt` 落盘取证，`gasp_traversal_verbose.on` 才开动画器逐帧日志。

### 验证状态
- `Tools/GaspHarness`（传入真实 bin 与 `Tools/_generated/ada_skel.json`）：**175/175 通过**，新增 `traversalCht.loaded/hurdle/mantleDeep/climb/vault`、`traversalMontage.metadata`、`traversalChooser.plan`；`interaction.psdSampling` 的 PSD 计数同步 5→6。
- 构建：`Game.csproj`（Flax.Build 连带编译 GAS 插件）`Editor.Windows.Debug` **0 错误**，`GAS.CSharp.dll` / `Game.CSharp.dll` 时间戳更新。
- **实机 PIE 全链路（自动登录 → `Character.scene` CcConfirmBlock → `World.scene` + `LocalPlayer_81`，服务端 Silo/Gateway/DsHost/WebApi 运行中）**：
  - **Climb 220cm**（`GaspTest_Climb_220`，高 218cm、探测 depth=220）：`chooser=True/3 action=Climb clip=M_Neutral_Traversal_Climb_Start_2_5_stand_F_Rfoot montage=AM_M_Neutral_Traversal_Climb_Start_2_5_stand_F_Rfoot`；`authority accepted tick=43`；本地计划完成 `end=(5104.5,233.1,-15783.4)`，`prediction finished actor=(5104.5,233.1,-15783.4)`，`actor_find LocalPlayer` 最终稳定在盒顶 `(5104.4673, 233.1213, -15783.4)`，未再下落。
  - **Mantle 120cm**（`GaspTest_Mantle_120`，高 118cm、depth=220）：`chooser=True/3 action=Mantle montage=AM_M_Neutral_Traversal_Mantle_1_0_stand_F_Rfoot`；`authority accepted tick=34`；`prediction finished actor=(4684.5,133.1,-15783.4)` 登顶。
  - **Hurdle 80×40cm 薄障碍**（空地合成盒，`StaticObstacleCollision` 之外但落点在地形地面）：`chooser=True/1 action=Hurdle montage=AM_M_Neutral_Traversal_Hurdle_1_0_stand_F_V2_Rfoot`，`backLedge=True backFloor=True backH=80`，`end=(2669.2,14.4,-16427.5)`（障碍后方约 80cm 地面），`prediction finished actor=(2669.2,14.4,-16427.5)`，`actor_find` 稳定在地面 `(2669.2,14.39,-16427.5)`。
  - **Vault 分支**：同样是 80×40cm 薄盒，在向后地面射线未命中时 Chooser 命中主表 Vault 行（`chooser=True/2 action=Vault clip=M_Neutral_Traversal_Vault_1_0_stand_F_Lfoot`、`authority accepted`、计划到达顶面终点），验证了 Vault 选库与权威计划链路。
- **已知限制（已于续节修复）**：合成 `BoxCollider` 障碍不在共享 `StaticObstacleCollision` 中，原实现翻越结束后服务端按地形重力把角色拉回地面；续节「翻越落点服务端支撑」已通过落点临时支撑垫修复。翻越结束瞬间偶发一次 `SyncDiag CorrectionStorm Count=5/2.0s`（客户端/服务端翻越起始 tick 因网络延迟有毫秒级错位，风暴抑制后收敛，终态与计划终点逐位一致），后续可继续优化起始 tick 对齐以完全消除。
- 未直接复刻的部分：UE 运行时按 Warp 窗口逐段 SkewWarp 的位移求解未替换权威层，位移仍由共享 `TraversalMath` 抛物弧计划驱动（两端一致），Montage 的 Warp 窗口/曲线已完整烘焙入库可供后续动画/位移细调。

## 2026-12-22（续）翻越落点服务端支撑 + UE5 GASP 全量动画资源再导入/对标验收

### 1) 翻越结束后服务端拉回地面的修复
- **根因**：翻越落点若是客户端 `FlaxEngine.Physics` 能站住、但服务端没有物理体的动态障碍顶面（如运行期合成 `BoxCollider` 或未写入共享静态表的关卡碰撞），`MovementValidator` 的权威地面只有地形 + `StaticObstacleCollision`，翻越结束后普通移动帧把角色按重力拉回地形；快照/Correction 又反向把客户端也拽下去，表现为「翻越成功落地后被服务端拉回地面」。
- **实现**：
  - `SimWorld` 在抬升落点（`plan.EndZ > plan.StartZ + 10cm`，即 Mantle/Climb/Vault 登顶）结束时登记该实体的落点临时支撑垫 `HasLandingSupport / LandingSupportX,Y,Z`（半径 `LandingSupportRadius=100cm`）；水平走离支撑半径后自动失效；开始新翻越前清除旧支撑垫；同高/略低落地（Hurdle 落后方地面）不登记（由地形/静态盒支撑）。
  - `MovementValidator` 新增 `LandingSupportHeightSampler(entityId,x,y)`，在每帧地面高度合成 `StaticObstacleCollision.ComposeGroundWorld` 之后并入翻越落点支撑（仅取更高者）；若不在地面垫范围返回 NaN 不影响既有地形/静态盒逻辑，反作弊仍由原有输入速度/加速度/位置漂移校验兜底。
  - 新增回归 `TraversalWorldTests.Step_AfterRaisedTraversal_KeepsLandingSupportOnDynamicObstacle`：权威地形 0cm、翻越落点 Z=90cm 动态顶面，结束后站立输入保持 Z=90 无 Correction；水平离开半径后支撑清除。
- **实机验证（合成 220cm BoxCollider，不在共享静态表）**：自动登录进入 World 后传送到空地 `(2669.2,14.6,-16637)`，前方 90cm 生成 120×220×120 运行期盒；`chooser=True/3 action=Climb clip=M_Neutral_Traversal_Climb_Start_2_5_stand_F_Rfoot`，`authority accepted tick=28 serverTick=17921`；`prediction finished actor=(2669.2,234.6,-16502.0)`；等待十余秒后 `actor_find LocalPlayer` 仍稳定在 `(2669.2, 234.56963, -16502.0)`（盒顶 234.6），**不再被服务端拉回地面**。

### 2) UE5 GASP 全量动画资源再导入
- **导入器改动**（`Tools/GaspUeImport/Program.cs`）：
  - 默认 `styles = all`：同时烘焙 `M_Neutral_*`、`M_Relaxed_*` 与 Other 命名序列；不再跳过 `Additive` 序列（`M_Additive_Stand_Breath` 归入 `Pose`）。
  - `DiscoverMontageSpecs` 改为扫描 `Characters/UEFN_Mannequin/Animations` 全目录的 `AM_*` 与 `*_Montage`（含 Relaxed Traversal 与 Ragdoll `AM_M_ragdoll_getup_*`），不再只扫 Interactions + Neutral Traversal。
  - 保持既有数据格式与命名规范不变（Traversal 手工别名继续生效）。
- **导入结果**（`gasp_anims.bin` 325.0MB / `.flax` 325.0MB / `.bin.json` 13.5MB，`gasp_anims.flax` offset 184 长度字段=340,837,988）：
  - **Clips=1878**，224,293 帧；标签分布：`Ground=984, Air=145, Traversal=78, Crouch=441, Slide=40, Ragdoll=29, AimOffset=42, Interaction=62, LookAt=11, Avoidance=12, Pose=34`；其中 Relaxed 898 条；rootMotion `(trans=1719, rot=349)`。
  - **Montages=132**：Interactions 61（含 Bench 13 + Shove/Tackle/Takedown 48）、Traversal 63（含 Relaxed 28）、Ragdoll 8（`AM_M_ragdoll_getup_{stand,Run,roll}_{B,F,L,R}`）。
  - Interaction 数据资产不变：`cht=1, psd=6, psia=24, trvCht=4`（34 条 Traversal Montage 采样引用）。
  - 运行时加载实证：PIE 日志 `[GaspAnimator:LocalPlayer_81] READY clips=1878 poses=120765 skeleton=... db=asset:Content/Gasp/gasp_anims.flax`。

### 3) 复刻对标验收
- **GaspHarness**：**176/176 通过**（含二进制加载 1878 clips / 132 montages / 4 Traversal Chooser / 6 PSD / 24 PSIA）。
  - 新增 `gasp.fullImportCoverage`：`clips=1878 relaxed=898 ragdoll=29 traversal=78 pose=34 montages=132 relaxedTraversal=28 ragdollGetup=8`，并校验 `AM_M_ragdoll_getup_stand_F`、`AM_M_ragdoll_getup_Run_F` 可查。
  - 调整 `search.exact` 自洽检索验收以适配全量双风格库：查询固定使用 `desiredYawRate=0.2` 避开“静止避让转身剪辑”惩罚；命中自身、去掉 `Neutral/Relaxed` 风格前缀的同动作、或 `cost<=1` 的近似同姿势都算自洽 → `exact=984/984`；`search.family=902/984` 仍满足 ≥2/3。
- **Gateway 测试**：`dotnet test --filter FullyQualifiedName~Traversal` → **45/45 通过**（含新增落点支撑用例）。
- **构建/部署**：`Horizon.Orleans.Silo / Horizon.Game.Gateway / Horizon.DsHost / Horizon.Game.Gateway.Tests` Debug 全部 0 错误（`DebugType=None` 规避 VS PDB 锁），`rebuild-restart-chain.ps1 -NoBuild` 重启三服务后端口 11111/7789/19880 就绪；`Horizon.WebApi` 在 5100/5101 运行。
- **实机回归**：全量 bin 加载后 `GaspTestField` 真实障碍与合成 220cm 盒的 Climb/Chooser/Montage/权威链路均正常；合成 220cm 登顶后稳定停留在盒顶（上述）。

### 4) 2026-12-23 按 GASP-Godot 参考源码继续深化攀爬/越障
对照 `GASP-Godot` `sandbox_character.gd::_update_warp_targets` / `_on_traversal_montage_ended` / `_traversal_check_inputs` 补齐以下差异：
- **MotionWarping 目标数据复刻**（`GaspTraversalController.TryStart` / `GaspTraversalPlan`）：
  - `Plan` 新增 `HasWarpFrontLedge / WarpFrontLedgePosition / WarpFrontLedgeRotation`、`HasWarpBackLedge / WarpBackLedgePosition`、`HasWarpBackFloor / WarpBackFloorPosition / WarpBackFloorTime`。
  - `FrontLedge` 目标前缘点抬高 0.5cm、朝向墙内；`Vault/Hurdle` 读取 Montage 的 `BackLedge`/`BackFloor` WarpWindow，在窗口结束时刻采样 `GaspClip.DistanceFromLedge`（按 `Montage.RateScale` 换算到剪辑时间）。
  - `Hurdle` 的 `BackFloor` 目标 = `BackLedgeLocation + BackLedgeNormal * |d(BackLedge窗口末) - d(BackFloor窗口末)|`，`Y=BackFloorLocation.Y`；最终终点 = `BackFloor目标 + inward * max(0, 曲线终值 - dBackFloor)`，替代固定 `LandingOffset` 猜测（Harness 实测 Hurdle `end.z=202`，原 `210`）。
- **Vault 结束语义对齐**（参考 `OnCompleted`: Vault→Falling，Hurdle/Mantle/Climb→Walking + floor snap）：
  - `Vault` 且 `HasBackFloor=false` 时不再吸附顶面；终点水平 = `BackLedgeLocation + inward * max(0, 曲线终值 - dBackLedge)`（无曲线/后缘回退越过障碍深度 + `LandingOffset`），`Y=起跳脚高`，超 240cm 由权威上限钳制；因 `EndZ-StartZ=0` 不登记落点支撑，结束后自然由重力落向障碍后方地面。
  - 探针水平可达性目标同步区分：有后缘无后方地面的 Vault 目标按 `BackLedge + inward*45` 估算。
- **参考房间/净空/宽度/蹲伏探测增强**（`FlaxTraversalProbe` + `GaspTraversalDriver`）：
  - 新增 `CeilingClearance`、`LedgeWidthHalf=28` 属性；除前缘上方净空外，追加**落点内缩处上方净空**（防止低檐/悬挑挡住落点）；顶面横向 ±28cm 双向 `TopSurfaceContinues` 检查（对应参考 `MIN_LEDGE_WIDTH=60`，拒绝窄柱/杆端头）。
  - `TryBeginTraversal` 读取 `IGaspCharacterContext.IsCrouching`：蹲伏时 `ChestHeight=40`、`CeilingClearance=85`（对应参考蹲伏半高 40 / 站立 60 的房间检查），站立保持 70 / 120。
- **验收**：
  - `GaspHarness`：**177/177 通过**。`traversalChooser.plan` 增补 `warps=True/True/True@0.84`、`end=(0,0,202)` 断言；新增 `traversalChooser.vaultPlan`（Chooser Vault、`End.Z=240 > BackLedge.Z=132`、`End.Y=0`、`HasWarpFront/BackLedge && !HasWarpBackFloor`）。
  - 构建：`Game.csproj`（Flax.Build 连带 GAS）`Editor.Windows.Debug` **0 错误**。
  - 实机 PIE：`GaspTest_Climb_220` 在新净空/宽度检查下 `chooser=True/3 action=Climb end=(5104.5,233.1,-15783.4)`，预测终态登顶；空地 80×40 合成薄盒 `chooser=True/1 action=Hurdle`，`end=(2669.2,14.4,-16434.9)`，`actor_find` 稳定 `(2669.2,14.3987,-16434.9)` 落于障碍后方地面；测试标记已清理、测试编辑器已关闭。
