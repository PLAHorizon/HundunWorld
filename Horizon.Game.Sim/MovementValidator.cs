using System;
using Horizon.Game.Message.Sync;
using Horizon.Game.Message.Sync.Components;

namespace Horizon.Game.Sim;

/// <summary>
/// 服务器权威移动校验器（P1-b，自 Horizon.Game.Core.Sim 抽取）。<br/>
/// 输入：客户端上报的 (起点, 一串 InputPacket, 终点) 元组；
/// 输出：按 <see cref="MovementFormula"/> 回放后得到的权威终点 + 是否需要发 <see cref="CorrectionPacket"/>。
/// </summary>
/// <remarks>
/// 本类**不依赖 Orleans/UE**，可在 grain / UE5 DS / 单测 / 反外挂扫描器中共享使用。
/// 调用方负责：
/// <list type="bullet">
///   <item>把 <see cref="InputPacket"/> 按 <c>ClientTick</c> 排序后传入（通常已经由 PlayerSessionState 排好）。</item>
///   <item>提供每个 tick 的 dt（秒），通常为 1/60 或 1/30 的定频值。</item>
///   <item>地面检测等环境条件在调用方实现（本层仅做自由运动 + 重力）。</item>
/// </list>
/// </remarks>
public sealed class MovementValidator
{
    /// <summary>默认位置偏差阈值（厘米）：超过此值下发 correction。取值源见 <see cref="SimulationDefaults"/>。</summary>
    public const float DefaultPositionEpsilon = SimulationDefaults.PositionEpsilon;

    /// <summary>
    /// 默认速度硬性上限（厘米/秒）：客户端 <see cref="InputPacket.MaxSpeed"/> 超此值立即判异常。
    /// v6 协议后 MaxSpeed 是合法字段（携带客户端配置的目标速度），此上限用于反作弊，
    /// 取值需容纳合理游戏速度（坐骑/轻功/技能加速等），默认 200 m/s（720 km/h）。取值源见 <see cref="SimulationDefaults"/>。
    /// </summary>
    public const float DefaultHardSpeedCap = SimulationDefaults.HardSpeedCap;

    /// <summary>配置项。</summary>
    public sealed class Options
    {
        public float PositionEpsilon { get; set; } = DefaultPositionEpsilon;
        public float HardSpeedCap { get; set; } = DefaultHardSpeedCap;

        /// <summary>
        /// 轻功三段跳冲量（jumpCount=1 → [0]、2 → [1]、3 → [2]；越界或无此档 → 0）。
        /// 规范来源 <see cref="SimulationOptions.DefaultJumpImpulses"/>；默认 550/450/350（厘米/秒，FormulaVersion=4）。
        /// </summary>
        public float[] JumpImpulses { get; set; } = (float[])SimulationOptions.DefaultJumpImpulses.Clone();
        /// <summary>
        /// 兆底最大速度：当 <see cref="InputPacket.MaxSpeed"/> &lt;= 0 时（旧客户端未填充）使用。
        /// v6 协议前等价于"全局固定速度上限"，v6 后仅作向后兼容兆底。
        /// </summary>
        public float MaxSpeed { get; set; } = MovementFormula.DefaultMaxSpeed;
        public float TickDtSeconds { get; set; } = 1f / 60f;
        public int MaxJumpCount { get; set; } = 2;
        public int MaxQinggongJumpCount { get; set; } = 3;
        
        /// <summary>
        /// P2.6：最大允许加速度（厘米/秒²）。
        /// 相邻两次校验之间速度变化超过此值则判定为瞬移外挂。
        /// 默认 5000 cm/s²（=50 m/s²，约 5G，容纳轻功/传送门/击飞等合法加速）。
        /// </summary>
        public float MaxAcceleration { get; set; } = 5000f;
        
        /// <summary>
        /// P2.6：瞬移距离阈值（厘米）。
        /// 相邻两次校验之间位置跳变超过此值则判定为瞬移。
        /// 默认 10000cm = 100m（合法传送门走独立协议，不经过移动校验）。
        /// </summary>
        public float TeleportDistanceThreshold { get; set; } = 10000f;
    
        /// <summary>
        /// 动态阈值上限（厘米）。无论 RTT/声明速度多高，epsilon 不超过此值。
        /// 防止极端网络条件下阈值过大导致反作弊失效。
        /// 默认 1200cm = 12m：覆盖最快合法速度（冲刺 1200 cm/s）× 最大容忍 RTT（1s）。
        /// 超速仍由 HardSpeedCap、瞬移由 TeleportDistanceThreshold 独立兜底。
        /// </summary>
        public float MaxDynamicEpsilon { get; set; } = 1200f;
    
        /// <summary>
        /// 世界底限 Z（与实体 Z 同单位；本工程为 cm）。null = 不启用。
        /// <para>
        /// 兜底项：DS 侧现在由 <c>DsWorldSession.ConfigurePlanetGround</c> 注入按实体的
        /// <see cref="MovementValidator.EntityGroundHeightSampler"/>（星球 DEM + 客户端局部帧，与客户端近景地形同源）。
        /// 但在没装 DEM 地面源、或客户端局部帧尚未到达时，权威 Z 仍只受重力支配：一旦客户端因
        /// "脚下没有碰撞体"漏采地面而下坠，服务端会把权威位置一路沉下去并持续广播 correction，
        /// 把已经落回地面的客户端再拽下去——表现就是"相机沉入地面后反复抖动"。
        /// 底限值本身不构成作弊面：低于世界地板的位置没有任何合法用途。
        /// </para>
        /// </summary>
        public float? WorldFloorZ { get; set; }

        /// <summary>
        /// 翻越计划限值（与 <see cref="SimulationOptions.Traversal"/> 同一类型、同一默认值）。
        /// 权威侧拒绝越界计划，客户端生成侧也用它做预检，避免"客户端能摆出的计划服务端一律拒"。
        /// </summary>
        public TraversalLimits Traversal { get; set; } = new TraversalLimits();
    }

    private readonly Options _options;

    public MovementValidator(Options? options = null)
    {
        _options = options ?? new Options();
        if (_options.TickDtSeconds <= 0f)
            throw new ArgumentOutOfRangeException(nameof(options), "TickDtSeconds 必须为正数。");
    }

    /// <summary>每帧固定步长（秒），等价于 <see cref="Options.TickDtSeconds"/>。</summary>
    public float TickDtSeconds => _options.TickDtSeconds;

    /// <summary>当前生效的配置（只读视图；宿主/SimWorld 需读取翻越限值等共享配置）。</summary>
    public Options Settings => _options;

    /// <summary>
    /// 地面高度采样委托：给定 ECS 世界坐标 (x, y)（Z-up 坐标系，x=左右, y=前后），
    /// 返回该位置的地面 ECS.Z 高度（米）；返回 <see cref="float.NaN"/> 表示采样失败（无地面）。
    /// <para>
    /// 与 <see cref="Horizon.Game.ECS.Arch.Systems.LocalSimulationSystem.GroundHeightSampler"/> 语义一致，
    /// 确保服务端权威回放与客户端预测应用相同的地面约束，避免服务端位置穿透 Terrain
    /// 后通过 <see cref="CorrectionPacket"/> 把客户端拉到地下。
    /// </para>
    /// <para>
    /// 服务端/DS 通常没有 FlaxEngine.Physics，需要由调用方提供基于世界数据（heightmap / chunk geometry）
    /// 的采样实现。若委托为 null（未注入），本类保持原行为（仅自由运动 + 重力，不做地面约束）。
    /// </para>
    /// </summary>
    public Func<float, float, float>? GroundHeightSampler { get; set; }

    /// <summary>
    /// 带实体上下文的地面采样委托：(entityId, ecsX, ecsY) → 地面 ECS.Z；返回 NaN 表示未知。
    /// <para>存在理由：星球地面在不同区域/不同客户端锚点下不是同一个数，而 <see cref="GroundHeightSampler"/>
    /// 的签名没有实体上下文，整世界只能共用一个采样器。服务端按实体查它上报的 (regionId, 锚点) 重建映射，
    /// 必须知道"这是哪个实体"。设置了本委托时优先于 <see cref="GroundHeightSampler"/>。</para>
    /// </summary>
    public Func<ulong, float, float, float>? EntityGroundHeightSampler { get; set; }

    /// <summary>
    /// 翻越落点临时支撑采样委托：(entityId, ecsX, ecsY) → 支撑顶面 ECS.Z；无支撑返回 NaN。
    /// <para>服务端没有 Flax 物理体，客户端靠物理射线站在任意动态障碍顶面时，权威回放若只认地形/
    /// <see cref="StaticObstacleCollision"/> 会把翻越结束后的角色按重力拉回地面。SimWorld 在翻越
    /// 结束后登记落点支撑垫（仅抬升落顶面，半径内有效，走离后清除），这里并入地面高度。</para>
    /// </summary>
    public Func<ulong, float, float, float>? LandingSupportHeightSampler { get; set; }

    /// <summary>
    /// 按输入序列回放：从 <paramref name="start"/> 出发，依次套用每个 <see cref="InputPacket"/>，
    /// 与 <paramref name="clientEnd"/> 比较；若差异 &gt; <see cref="Options.PositionEpsilon"/>，
    /// 返回携带服务器权威终点的 <see cref="CorrectionPacket"/>。
    /// </summary>
    /// <param name="entityId">目标实体的网络 ID；回种到 correction 包中便于客户端路由。</param>
    /// <param name="start">起点坐标（服务器权威）。</param>
    /// <param name="startVz">起点 Z 方向速度。</param>
    /// <param name="inputs">按 <see cref="InputPacket.ClientTick"/> 升序排列的输入序列。</param>
    /// <param name="clientEnd">客户端自报的终点。</param>
    /// <param name="serverTick">当前服务器 tick；写入 correction 与权威 <see cref="AuthTransformComponent"/>。</param>
    public ValidationResult Validate(
        ulong entityId,
        in WorldPosition start,
        float startVz,
        ReadOnlySpan<InputPacket> inputs,
        in WorldPosition clientEnd,
        long serverTick)
    {
        return Validate(entityId, in start, startVz, inputs, in clientEnd, serverTick, rttMs: 0f);
    }

    /// <summary>
    /// 按输入序列回放（动态阈值版本）：当 <paramref name="rttMs"/> &gt; 0 时，
    /// 位置偏差阈值按本批声明的最大速度缩放
    /// （<c>epsilon = PositionEpsilon + maxInputMaxSpeed × rttMs / 1000</c>），
    /// 避免高延迟玩家因预测误差天然偏大触发 Correction 风暴。
    /// </summary>
    /// <param name="entityId">目标实体的网络 ID。</param>
    /// <param name="start">起点坐标（服务器权威）。</param>
    /// <param name="startVz">起点 Z 方向速度。</param>
    /// <param name="inputs">按 <see cref="InputPacket.ClientTick"/> 升序排列的输入序列。</param>
    /// <param name="clientEnd">客户端自报的终点。</param>
    /// <param name="serverTick">当前服务器 tick。</param>
    /// <param name="rttMs">该玩家当前估计 RTT（毫秒）。0 或负值使用固定阈值。</param>
    /// <param name="startJumpCount">本批回放开始的跳跃计数（跨 tick 持久化——1.3.4 待办：
    /// 权威路径跨 tick 轻功连按需延续上一批的计数，否则每批从 0 起跳只给首段冲量。
    /// 默认 0 = 单批独立语义；SimWorld 传入 <c>SimWorldEntity.JumpCount</c>）。</param>
    public ValidationResult Validate(
        ulong entityId,
        in WorldPosition start,
        float startVz,
        ReadOnlySpan<InputPacket> inputs,
        in WorldPosition clientEnd,
        long serverTick,
        float rttMs,
        int startJumpCount = 0)
    {
        // 1) 权威回放
        // v6 协议：每个 InputPacket 携带当帧 MaxSpeed，服务端按客户端指定的速度回放，
        // 保证两端按同一速度推进。MaxSpeed <= 0 时兜底使用 _options.MaxSpeed（向后兼容旧客户端）。
        // 同时记录每帧 MaxSpeed 用于反作弊判定（HardSpeedCap 校验）。
        float x = start.X, y = start.Y, z = start.Z, vz = startVz;
        float maxObservedSpeed = 0f;
        float maxInputMaxSpeed = 0f;
        // 1.3.4：跳跃计数从调用方传入（跨 tick 持久化）；批内落地清零仍由下方地面约束负责。
        int jumpCount = startJumpCount;
        bool isGrounded = true;
        const float groundedEpsilon = 0.001f;
        bool jumpCountExceeded = false;
        // 本批最后一帧是否处于浮空前行（悬停时 nvz=0、位移为 0，SimWorld 不能再用"vz≈0 ⇒ 接地"把
        // 权威接地与 jumpCount 误清零，否则浮空只维持一帧就开始下坠 → 与客户端悬停分叉刷 correction）。
        bool hoverActive = false;
        for (int i = 0; i < inputs.Length; i++)
        {
            var input = inputs[i];
            if (input is null) continue;

            // 解析本帧 MaxSpeed：> 0 用客户端值，否则兜底 Options.MaxSpeed
            var frameMaxSpeed = input.MaxSpeed > 0f ? input.MaxSpeed : _options.MaxSpeed;
            if (frameMaxSpeed > maxInputMaxSpeed) maxInputMaxSpeed = frameMaxSpeed;

            var prevZ = z;
            var isQinggongJump = (input.InputBits & MovementInputBits.Qinggong) != 0;
            var isJumpPressed = (input.InputBits & MovementInputBits.Jump) != 0;
            var isHighLeapPressed = (input.InputBits & MovementInputBits.HighLeap) != 0;
            var isHover = (input.InputBits & MovementInputBits.Hover) != 0;

            // 连按高跃触发帧：取触发点脚下权威地面高度作为 17 米顶点基准（仅该帧额外采样一次）。
            // 与客户端 LocalSimulationSystem / ReconciliationSystem 同口径采样，否则两端冲量不同会垂直分叉。
            float leapGroundZ = float.NaN;
            if (isJumpPressed && isHighLeapPressed && HighLeapRules.CanHighLeap(jumpCount))
                leapGroundZ = SampleGroundAt(entityId, x, y, GroundHeightSampler, EntityGroundHeightSampler);

            // 阶段 1.2.1 + 跳跃状态机对齐：三段跳/普通单跳/连按高跃/浮空前行收敛到 JumpStepMath
            // （与客户端预测 MovementFormulaStepper 共用同一实现——非按下帧保留计数，落地清零由
            // 下方地面约束负责，跨路径语义逐位一致）。
            var step = JumpStepMath.Step(
                x, y, z, vz,
                input.MoveX, input.MoveY,
                isJumpPressed, isHighLeapPressed, isQinggongJump, isHover,
                jumpCount,
                leapGroundZ,
                _options.JumpImpulses, _options.MaxQinggongJumpCount,
                _options.TickDtSeconds, frameMaxSpeed);
            jumpCount = step.JumpCount;
            hoverActive = step.HoverActive;
            if (step.Exceeded)
                jumpCountExceeded = true;

            var nx = step.X;
            var ny = step.Y;
            var nz = step.Z;
            var nvz = step.Vz;

            // 静态障碍盒水平碰撞：与客户端 LocalSimulationSystem / ReconciliationSystem 共用
            // StaticObstacleCollision 同一份数据与同一套轴分离求解，保证权威回放与客户端预测逐位一致。
            StaticObstacleCollision.ResolveHorizontalWorld(x, y, z, ref nx, ref ny);

            // 地面碰撞检测：采样 (nx, ny) 处的地面 ECS.Z 高度，
            // 若新位置低于地面则吸附到地面并清零垂直速度，防止权威位置穿透 Terrain。
            // 与 LocalSimulationSystem / ReconciliationSystem 应用相同约束，保证 C/S 一致。
            // GroundHeightSampler 为 null（服务端未注入 heightmap / 物理采样器）时，
            // 退化为"信任客户端的地面约束"：用本帧 InputPacket.PredictedEndZ 作为参考地面 Z。
            // 客户端 LocalSimulationSystem 在每帧 Step 后用 GroundHeightSampler 约束过 Z，
            // PredictedEndZ 即约束后的 Z。如果服务端权威回放 Z 低于 PredictedEndZ（差距 > 0.05m），
            // 说明客户端落地（采样到地形高度），服务端也用相同地面 Z 做约束，避免 C/S 漂移触发 correction 风暴。
            // 反作弊保障：
            //   1) 10m 上限：客户端不能把自己拉到离地 >10m 的位置（dz > 10m 视为异常，不 clamp，drift 会兜底）。
            //   2) PositionEpsilon：客户端伪造 PredictedEndZ 后，若 drift > 0.5m 仍触发 CorrectionPacket。
            var sampler = GroundHeightSampler;
            var entitySampler = EntityGroundHeightSampler;
            // 先问真地面（按实体星球高度场 → 全局采样器）；取不到（NaN）再退化为"信任客户端上报地面"。
            // 不能因为装了 entitySampler 就把退化分支关掉：帧上报没到 / 没挂基场时它返回 NaN，
            // 若此时不做任何约束，权威 Z 只受重力支配会沉到 WorldFloorZ，与客户端贴地来回拉扯 = 相机抖动。
            float groundZ = float.NaN;
            if (entitySampler != null) groundZ = entitySampler(entityId, nx, ny);
            if (float.IsNaN(groundZ) && sampler != null) groundZ = sampler(nx, ny);
            // 静态障碍顶面也算地面：翻越/攀爬到顶面后服务端必须与客户端物理射线一样把顶面当地面，
            // 否则重力会把权威 Z 拉回星球地表、把站在盒顶的玩家硬拽下来。
            groundZ = StaticObstacleCollision.ComposeGroundWorld(nx, ny, groundZ);

            // 翻越落点临时支撑：覆盖服务端看不到的客户端物理障碍（动态 BoxCollider/关卡碰撞），
            // 翻越结束后站在顶面不会被权威重力拉回地形；走离支撑范围后自动失效。
            var supportSampler = LandingSupportHeightSampler;
            if (supportSampler != null)
            {
                var supportZ = supportSampler(entityId, nx, ny);
                if (!float.IsNaN(supportZ) && (float.IsNaN(groundZ) || supportZ > groundZ))
                    groundZ = supportZ;
            }

            // 本帧垂直位置是否已有可信参考（真实地面或客户端上报的地面 Z）。
            // 星球地形可能低于世界原点（实测出生点地面 Z=-55m），此时 WorldFloorZ=0 的兜底
            // 会把权威 Z 从 -55 顶回 0，客户端每收到一次 Correction 就向上弹一次、
            // 下一帧又被客户端贴地拉回，表现为第三人称相机周期性上下震动。
            bool verticalReferenceKnown = false;
            if (!float.IsNaN(groundZ))
            {
                verticalReferenceKnown = true;
                if (nz < groundZ)
                {
                    nz = groundZ;
                    nvz = 0f;
                    isGrounded = true;
                    jumpCount = 0;
                    jumpCountExceeded = false;
                }
                else if (GroundConstraint.TrySnapDown(nz, nvz, groundZ, isGrounded, out var snappedZ))
                {
                    // 下坡贴地：与客户端 LocalSimulationSystem / ReconciliationSystem 同一判据。
                    // 少了这一条，客户端沿坡下行、服务端按自由落体回放，Z 每帧分叉 → Correction 把
                    // 角色往坡上拽回，或者反过来把客户端拽离地面。
                    nz = snappedZ;
                    nvz = 0f;
                    isGrounded = true;
                    jumpCount = 0;
                    jumpCountExceeded = false;
                }
                else
                {
                    var dz = MathF.Abs(nz - prevZ);
                    // 浮空前行（连按高跃后按住 Shift）悬停高度时 dz=0、nvz=0，不能按"零位移=接地"启发式判接地，
                    // 否则服务端把 jumpCount 清零、下一帧浮空失效开始下坠，与客户端悬停分叉 → 持续 correction。
                    isGrounded = !step.HoverActive && dz < groundedEpsilon && nvz <= 0f;
                    if (isGrounded)
                    {
                        jumpCount = 0;
                        jumpCountExceeded = false;
                    }
                }
            }
            else
            {
                var predictedZ = input.PredictedEndZ;
                // PredictedEndZ 默认 0 的两种含义（真在 Z=0 / 未填写）用 |nz|>0.5 区分，避免把实体错误拉到 0。
                const float predictedUnsetThreshold = 0.5f;
                if (predictedZ == 0f && MathF.Abs(nz) > predictedUnsetThreshold)
                {
                    var dz = MathF.Abs(nz - prevZ);
                    isGrounded = !step.HoverActive && dz < groundedEpsilon && nvz <= 0f;
                    if (isGrounded)
                    {
                        jumpCount = 0;
                        jumpCountExceeded = false;
                    }
                }
                else
                {
                    // 无真地面时信任客户端上报的地面（文档化的退化模式）。
                    // 不再用 |dzPred| < 10f 绝对门槛：世界单位是 cm，10f 只有 10cm；地形把地面抬到
                    // 百米级时该门槛永远跨不过，权威 Z 钉死地板、逐 tick Correction = 相机上下抖
                    // （2026-11-08 实测根因，离线复现 210/210 漂移）。防作弊仍由水平速度/加速度/
                    // 跳跃次数/drift 兜底；垂直位置在此退化模式下以客户端为准。
                    verticalReferenceKnown = true;
                    nz = predictedZ;
                    // 客户端本地模拟接地位（InputBits bit7）：客户端用真实地形采样做过贴地/下坡吸附，
                    // 坡面移动在客户端就是接地的（Z 每帧随坡面变化），不能再用 |zChange| 判定成腾空。
                    // 旧判定把任何斜坡都当跳跃/下落 → 服务器 IsGrounded=false → 客户端空控减速+播坠落动画
                    // （表现为上下坡“像在空中滑移”）。无该位（旧客户端/离线回放）时仍走原 Z 变化启发式。
                    var clientGrounded = (input.InputBits & (1u << 7)) != 0;
                    if (clientGrounded && !step.HoverActive)
                    {
                        nvz = 0f;
                        isGrounded = true;
                        jumpCount = 0;
                        jumpCountExceeded = false;
                    }
                    else if (step.HoverActive)
                    {
                        // 浮空前行悬停（Z 不变）不是接地：保留 jumpCount 让浮空可延续。
                        isGrounded = false;
                    }
                    else
                    {
                        // 接地状态按 Z 变化判断，保留多段跳：变化小=地面，变化大=跳跃/下落。
                        var zChange = predictedZ - prevZ;
                        if (MathF.Abs(zChange) < 0.05f)
                        {
                            nvz = 0f;
                            isGrounded = true;
                            jumpCount = 0;
                            jumpCountExceeded = false;
                        }
                        else
                        {
                            isGrounded = false;
                        }
                    }
                }
            }

            // 世界底限兜底：服务端这条链路上没有地面采样器，权威 Z 只受重力支配。
            // 漏了这一层时，客户端下坠期间服务端跟着沉（实测停在 -590m），之后即便客户端已贴回地面，
            // 服务端仍会持续广播那个深渊值把客户端拽下去，与客户端的地面吸附来回拉扯=相机反复抖动；
            // 而 |dzPred| < 10 的信任上限（cm 世界里等于 10cm/帧）又不足以让服务端跟上客户端的回升。
            // 只有完全拿不到地面/客户端垂直参考时才用 WorldFloorZ 兜底；
            // 已有真实地面或客户端预测地面时（哪怕低于 0）不得再被 0 地板顶回去。
            var floorZ = _options.WorldFloorZ;
            if (!verticalReferenceKnown && floorZ.HasValue && nz < floorZ.Value)
            {
                nz = floorZ.Value;
                nvz = 0f;
                isGrounded = true;
                jumpCount = 0;
                jumpCountExceeded = false;
            }

            var dx = nx - x; var dy = ny - y;
            var speed = MathF.Sqrt(dx * dx + dy * dy) / _options.TickDtSeconds;
            if (speed > maxObservedSpeed) maxObservedSpeed = speed;

            x = nx; y = ny; z = nz; vz = nvz;
        }

        var authoritativeEnd = new WorldPosition(x, y, z);

        // 2) 客户端硬性速度上限（反作弊）：
        //    主判定：input.MaxSpeed 上限校验（v6 协议字段），超 HardSpeedCap 判 SpeedHackSuspected。
        //    辅助判定：客户端自报"首末位移速度"超 maxInputMaxSpeed * 1.5（容差 50%）也判异常，
        //    防止客户端伪造 PredictedEnd 绕过位置校验。
        var hardCapViolated = maxInputMaxSpeed > _options.HardSpeedCap;
        if (!hardCapViolated && maxInputMaxSpeed > 0f)
        {
            // 修复：自报速度启发式原先用 3D 距离（含垂直分量）对比水平 MaxSpeed，
            // 合法垂直运动（终端速度下落、轻功多段跳、击飞）会被误判为 SpeedHackSuspected，
            // 导致下落/跳跃全程 correction 风暴。改为仅用水平 (X,Y) 位移：
            // 1) MaxSpeed 是水平速度语义，垂直运动由重力/跳跃逻辑自行权威回放；
            // 2) 垂直作弊（飞空/瞬移上天）由 3D drift 校验（PositionEpsilon）兜底。
            var totalDt = _options.TickDtSeconds * MathF.Max(1, inputs.Length);
            var dx = clientEnd.X - start.X;
            var dy = clientEnd.Y - start.Y;
            var clientHorizontalDistance = MathF.Sqrt(dx * dx + dy * dy);
            var clientSpeed = clientHorizontalDistance / totalDt;
            hardCapViolated = clientSpeed > maxInputMaxSpeed * 1.5f;
        }

        // 3) 位置偏差（动态阈值）
        // 高 RTT 时客户端预测误差天然增大：合法转向/变速的 drift 上界 ≈ 本批声明速度 × RTT
        // （客户端按声明的 MaxSpeed 预测，服务端按同一速度权威回放，延迟窗口内方向变化
        // 造成的偏差即 speed × RTT）。动态阈值按本批实际声明的最大速度缩放：
        // effectiveEpsilon = base + maxInputMaxSpeed × rttMs / 1000，上限 MaxDynamicEpsilon。
        // 修复：原固定 RttScalingFactor（0.006 m/ms = 6 m/s 的千分之一）只覆盖 6 m/s 玩家，
        // 冲刺（12 m/s）等更快合法速度在 RTT ≥ ~100ms 即 drift > 阈值 → 误报 PredictionDrift
        // correction 风暴（与"自报速度 3D 启发式"同类的误报）。改为按声明的 MaxSpeed 自适应。
        // 上限 MaxDynamicEpsilon 兜底：声明超高速度（逼近 HardSpeedCap）时仍钳制阈值，
        // 防止阈值过大使反作弊失效。
        var effectiveEpsilon = _options.PositionEpsilon;
        if (rttMs > 0f && maxInputMaxSpeed > 0f)
        {
            effectiveEpsilon = MathF.Min(
                _options.PositionEpsilon + maxInputMaxSpeed * (rttMs / 1000f),
                _options.MaxDynamicEpsilon);
        }

        var drift = MovementFormula.Distance3D(
            authoritativeEnd.X, authoritativeEnd.Y, authoritativeEnd.Z,
            clientEnd.X, clientEnd.Y, clientEnd.Z);
        var needCorrection = drift > effectiveEpsilon;

        CorrectionPacket? correction = null;
        if (needCorrection || hardCapViolated || jumpCountExceeded)
        {
            // 优先级：位置漂移 > 速度超限 > 跳跃次数超限。
            // 当 drift > PositionEpsilon 时，核心问题是位置不一致，应发 PredictionDrift correction；
            // 仅当漂移未超阈值但客户端自报速度超限时，才归类为 SpeedHackSuspected（早期预警）。
            CorrectionReason reason;
            if (needCorrection)
                reason = CorrectionReason.PredictionDrift;
            else if (hardCapViolated)
                reason = CorrectionReason.SpeedHackSuspected;
            else
                reason = CorrectionReason.JumpCountExceeded;

            // 取本批输入序列中最大的 ClientTick 作为 LastProcessedClientTick。
            // inputs 按 ClientTick 升序排列，故最后一个即为本次服务端处理到的最新客户端 tick。
            // 客户端 ReconciliationSystem 据此清理 InputHistoryBuffer 并仅重放未确认输入，
            // 避免重放已确认输入导致角色飞出 → drift 巨大 → Correction 风暴的死循环。
            var lastProcessedClientTick = inputs.Length > 0
                ? inputs[inputs.Length - 1].ClientTick
                : 0L;

            correction = new CorrectionPacket
            {
                EntityId = entityId,
                ServerTick = serverTick,
                CorrectedX = authoritativeEnd.X,
                CorrectedY = authoritativeEnd.Y,
                CorrectedZ = authoritativeEnd.Z,
                CorrectedVz = vz,
                DriftMeters = drift,
                Reason = reason,
                LastProcessedClientTick = lastProcessedClientTick,
            };
        }

        return new ValidationResult(authoritativeEnd, vz, drift, maxObservedSpeed, correction, effectiveEpsilon, isGrounded, jumpCount, hoverActive);
    }

    /// <summary>校验结果。</summary>
    public readonly struct ValidationResult
    {
        public WorldPosition AuthoritativeEnd { get; }
        public float AuthoritativeVz { get; }
        public float DriftMeters { get; }
        public float MaxObservedHorizontalSpeed { get; }
        public CorrectionPacket? Correction { get; }
        /// <summary>本次校验实际使用的位置偏差阈值（含动态 RTT 放宽）。</summary>
        public float EffectiveEpsilon { get; }
        /// <summary>本次校验结束时实体是否在地面（供 ZoneShardGrain 判断 MovementMode）。</summary>
        public bool IsGrounded { get; }

        /// <summary>本次校验结束时的跳跃计数（1.3.4 跨 tick 持久化——SimWorld 回写 <c>SimWorldEntity.JumpCount</c>）。</summary>
        public int JumpCount { get; }

        /// <summary>本批最后一帧是否处于滞空浮空前行（连按高跃 + Shift 悬停）：悬停时 nvz=0 但并非接地。</summary>
        public bool HoverActive { get; }

        public ValidationResult(
            WorldPosition end, float vz, float drift, float maxSpeed,
            CorrectionPacket? correction, float effectiveEpsilon,
            bool isGrounded,
            int jumpCount,
            bool hoverActive = false)
        {
            AuthoritativeEnd = end;
            AuthoritativeVz = vz;
            DriftMeters = drift;
            MaxObservedHorizontalSpeed = maxSpeed;
            Correction = correction;
            EffectiveEpsilon = effectiveEpsilon;
            IsGrounded = isGrounded;
            JumpCount = jumpCount;
            HoverActive = hoverActive;
        }

        /// <summary>是否需要下发 correction（存在 <see cref="Correction"/> 即为真）。</summary>
        public bool NeedsCorrection => Correction != null;
    }

    /// <summary>
    /// 采样 (x, y) 处的权威地面高度（含静态障碍顶面）：按实体采样器优先、全局采样器兜底，
    /// 与主地面约束同一顺序；采样失败返回 NaN（ComposeGroundWorld 内部处理 NaN）。
    /// </summary>
    private static float SampleGroundAt(ulong entityId, float x, float y,
        Func<float, float, float>? sampler, Func<ulong, float, float, float>? entitySampler)
    {
        float groundZ = float.NaN;
        if (entitySampler != null) groundZ = entitySampler(entityId, x, y);
        if (float.IsNaN(groundZ) && sampler != null) groundZ = sampler(x, y);
        return StaticObstacleCollision.ComposeGroundWorld(x, y, groundZ);
    }

    // --- P2.6：加速度校验（防瞬移） ---

    /// <summary>
    /// P2.6：校验相邻两次权威位置之间的加速度是否合法。
    /// 用于检测瞬移外挂：客户端在两次校验之间 teleport 到远处。
    /// </summary>
    /// <param name="prevPosition">上次校验的权威位置。</param>
    /// <param name="currentPosition">本次校验的权威位置。</param>
    /// <param name="prevSpeed">上次校验时的水平速度（m/s）。</param>
    /// <param name="currentSpeed">本次校验时的水平速度（m/s）。</param>
    /// <param name="deltaSeconds">两次校验之间的时间差（秒）。</param>
    /// <returns>校验结果。</returns>
    public AccelerationCheckResult CheckAcceleration(
        in WorldPosition prevPosition,
        in WorldPosition currentPosition,
        float prevSpeed,
        float currentSpeed,
        float deltaSeconds)
    {
        if (deltaSeconds <= 0f)
            return new AccelerationCheckResult(true, 0f, 0f, AccelerationViolation.None);

        // 距离跳变检测（瞬移）——仅比较水平 (X,Y) 位移：
        // 1) 瞬移语义是水平坐标跳变；合法垂直运动（高空下落终端速度 50 m/s、击飞）在输入
        //    积压/高延迟下两次校验间隔（deltaSeconds）可达数秒，3D 距离会被垂直位移撑大
        //    （2s 下落 ≈ 100m）→ 误判 TeleportDetected（与"自报速度 3D 启发式"同类的误报）。
        // 2) 垂直作弊（改 Z 上天/瞬移上天）由 3D drift 校验（PositionEpsilon）兜底，不依赖本检测。
        var dx = prevPosition.X - currentPosition.X;
        var dy = prevPosition.Y - currentPosition.Y;
        var distance = MathF.Sqrt(dx * dx + dy * dy);

        if (distance > _options.TeleportDistanceThreshold)
        {
            return new AccelerationCheckResult(false, distance, 0f, AccelerationViolation.TeleportDetected);
        }

        // 加速度检测
        var speedDelta = MathF.Abs(currentSpeed - prevSpeed);
        var acceleration = speedDelta / deltaSeconds;

        if (acceleration > _options.MaxAcceleration)
        {
            return new AccelerationCheckResult(false, distance, acceleration, AccelerationViolation.AccelerationExceeded);
        }

        return new AccelerationCheckResult(true, distance, acceleration, AccelerationViolation.None);
    }

    /// <summary>P2.6：加速度校验结果。</summary>
    public readonly struct AccelerationCheckResult
    {
        public bool IsValid { get; }
        public float DistanceTraveled { get; }
        public float Acceleration { get; }
        public AccelerationViolation Violation { get; }

        public AccelerationCheckResult(bool isValid, float distance, float acceleration, AccelerationViolation violation)
        {
            IsValid = isValid;
            DistanceTraveled = distance;
            Acceleration = acceleration;
            Violation = violation;
        }
    }

    /// <summary>P2.6：加速度违规类型。</summary>
    public enum AccelerationViolation : byte
    {
        /// <summary>无违规。</summary>
        None = 0,
        /// <summary>瞬移检测（距离跳变超过阈值）。</summary>
        TeleportDetected = 1,
        /// <summary>加速度超限。</summary>
        AccelerationExceeded = 2,
    }
}

/// <summary>简单三元组，避免引 System.Numerics（保证确定性）。</summary>
public readonly struct WorldPosition
{
    public float X { get; }
    public float Y { get; }
    public float Z { get; }
    public WorldPosition(float x, float y, float z) { X = x; Y = y; Z = z; }
    public override string ToString() => $"({X:F3},{Y:F3},{Z:F3})";
}