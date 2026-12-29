using System;
using System.Collections.Generic;
using Arch.Core;
using Horizon.Game.Sim;
using Horizon.Game.ECS.Arch.Components;
using Horizon.Game.ECS.Arch.Core;
using Horizon.Game.ECS.Arch.Diagnostics;
using Horizon.Game.ECS.Arch.Network;
using Horizon.Game.Message.Sync;
using Microsoft.Extensions.Logging;
// MovementFormula 统一使用 Horizon.Game.Sim 版本（原 Core.Sim 副本已收敛删除）。
using MovementFormula = Horizon.Game.Sim.MovementFormula;

namespace Horizon.Game.ECS.Arch.Systems;

/// <summary>
/// 客户端回滚修正系统：处理服务器 InputAck 和 Correction，确保客户端预测位置与权威一致。
/// </summary>
/// <remarks>
/// 在 FixedUpdate 阶段执行（order: 20），位于 <see cref="LocalSimulationSystem"/>（order: 10）之后。
/// <list type="number">
///   <item>从 <see cref="InputAckReceiveBuffer"/> 读取最新 ACK，清理已确认输入（不重放）。</item>
///   <item>从 <see cref="CorrectionReceiveBuffer"/> 读取修正包，当偏差超过阈值时强制修正位置，
///   并依据 <see cref="CorrectionPacket.LastProcessedClientTick"/> 清理已确认输入、重放未确认输入。</item>
/// </list>
/// <para>
/// 修复"吸附+重放导致角色无法移动"：原实现服务端从不发送 InputAckPacket，
/// InputHistoryBuffer 永不清理；CorrectionPacket 也不携带 LastProcessedClientTick，
/// 导致 ProcessCorrection 重放 GetFromTick(0) 返回所有历史输入（含已确认），
/// 角色从权威位置飞出极远 → drift 巨大 → 再次 Correction → 死循环。
/// 现将 LastProcessedClientTick 字段加入 CorrectionPacket，ProcessCorrection 据此清理与重放。
/// </para>
/// </remarks>
[ArchSystem(SystemGroup.FixedUpdate, order: 20)]
public sealed class ReconciliationSystem : ArchSystemBase
{
    /// <summary>位置修正阈值（米），超过此值将触发强制吸附。</summary>
    public float CorrectionThreshold { get; set; } = 0.5f;

    /// <summary>
    /// [已废弃] 硬性吸附阈值（米）。当前实现统一使用平滑修正，此字段保留仅供向后兼容配置。
    /// </summary>
    [System.Obsolete("统一使用平滑修正，不再区分硬性吸附阈值。保留此属性以避免破坏外部配置。")]
    public float HardSnapThreshold { get; set; } = 3.0f;

    /// <summary>
    /// 平滑修正插值速度（每秒）。Correction 后 pred 向"从权威位置重放未确认输入的结果"插值，
    /// 而非瞬移，避免视觉突变。
    /// 默认 15/s（约 4 帧 @60fps 追平）。
    /// </summary>
    public float SmoothCorrectionSpeed { get; set; } = 15f;

    /// <summary>
    /// 单帧移动推进（阶段 1.3）：三段跳冲量/跳跃计数/公式调用唯一实现，与
    /// <see cref="LocalSimulationSystem"/>（本地预测）共用同一 stepper，消除重放 vs 预测分叉。
    /// </summary>
    public IMovementStepper Stepper { get; set; } = new MovementFormulaStepper();

    /// <summary>
    /// 重放时间步长（秒）。与 LocalSimulationSystem.FixedDtSeconds 语义一致（默认 1/60）；
    /// 阶段 1.3 起由 stepper 统一消费，替代重放循环内硬编码的 1f/60f。
    /// </summary>
    public float ReplayDtSeconds { get; set; } = 1f / 60f;

    /// <summary>
    /// 修正重放的最大输入帧数。Correction 触发时从权威位置重放未确认输入，
    /// 最多重放此帧数（默认 12 帧 = 200ms，覆盖正常 RTT/批处理窗口）。
    /// <para>
    /// 修复（远程角色"前冲/回拉"——重放批量飞跳）：
    /// 实测日志显示本地玩家 pred.X 每帧跳 8.33m ≈ 重放 50+ 个未确认输入
    /// （InputHistoryBuffer 容量 256 = 4.3 秒积压，Ack 滞后时 GetFromTick 全量返回）。
    /// 服务端每 tick 都在重放这些积压输入 → 修正风暴（CorrectionStorm 告警）→
    /// 权威位置跳变 → 其他客户端看到"前冲/回拉来回摇动"。
    /// 截断到最近 MaxReplayInputs 帧：Ack 滞后导致的历史积压不再一次性推飞 pred，
    /// 让预测在正常窗口内收敛；Ack 恢复后 InputHistoryBuffer 自然清理。
    /// </para>
    /// </summary>
    public int MaxReplayInputs { get; set; } = 256;

    /// <summary>
    /// 可选告警日志出口（由宿主 Game 层接到 Debug.LogWarning，确保写进 Flax 日志文件）。
    /// ECS.Arch 纯逻辑层不依赖 FlaxEngine；默认 Log 属性多数装配路径未赋值，关键修正诊断走这里。
    /// </summary>
    public Action<string>? WarningLogger { get; set; }

    /// <summary>
    /// 诊断事件汇（可选）。由游戏层 DI 注入，null 时不输出诊断日志，保证零开销。
    /// </summary>
    public ISyncDiagnosticsSink? Diagnostics { get; set; }

    /// <summary>累计修正次数（诊断用）。</summary>
    public int TotalCorrectionsApplied { get; private set; }

    /// <summary>
    /// 服务端最近一次 Ack 确认到的客户端 tick。
    /// 修复（角色移动后仍被吸附回原地）：用于检测过期 Correction。
    /// 当 Correction.LastProcessedClientTick &lt; _lastAckedClientTick 时，
    /// 说明该 Correction 对应的输入批次已被更新的 Ack 覆盖，
    /// 其重放所需的输入已被清理，必须跳过否则角色会被拉回旧位置。
    /// </summary>
    private long _lastAckedClientTick;

    /// <summary>[Phase C2] 最近一次预测误差（米），供游戏层转发到 ClientSyncMetrics。</summary>
    public float LastPredictionError { get; private set; }

    /// <summary>[Phase C2] 是否有新的预测误差样本待消费。</summary>
    public bool HasNewPredictionError { get; set; }

    /// <summary>累计重放截断次数（诊断用，Ack 滞后导致的积压重放被限制时递增）。</summary>
    public long TruncatedReplayCount => _truncatedReplayCount;
    private long _truncatedReplayCount;

    /// <summary>
    /// 快速旅行（主动传送）形成的修正屏障：<c>LastProcessedClientTick</c> 不大于此值的修正包一律跳过。
    /// <para>
    /// 传送是一次性的位置替换，客户端与权威侧同时跳。但网络上仍有"传送之前"发出的修正包在途，
    /// 它们携带的是传送前的权威位置；照旧应用就会把刚落地的人平滑拽回原处
    /// （现场表现："跳一段距离又回到原地"）。这类修正的判据是
    /// <c>CorrectionPacket.LastProcessedClientTick &lt;= 传送时刻的客户端 tick</c>——
    /// 权威侧在处理到传送之后的输入之前，不可能产出与传送后位置一致的修正。
    /// </para>
    /// </summary>
    private long _teleportBarrierClientTick;

    /// <summary>
    /// 通知一次主动传送：丢弃此刻在途的旧修正包，并把输入历史清到传送 tick。
    /// <para>
    /// 调用方（HundunWorldGame 的快速旅行处理）已经把 pred 写成了目标位置，
    /// 这里只负责"别让传送之前的回执把它拉回去"。
    /// </para>
    /// </summary>
    /// <param name="clientTick">传送发生时的客户端 tick（来自 PredictedTransformComponent.ClientTick）。</param>
    public void NotifyTeleport(long clientTick)
    {
        if (clientTick > _teleportBarrierClientTick)
            _teleportBarrierClientTick = clientTick;

        // 传送前的修正包一律作废：它们的位置基准已被传送整体替换。
        CorrectionReceiveBuffer.Instance.Clear();
    }

    // ─── 修正风暴抑制 ───

    /// <summary>
    /// 修正风暴检测窗口内允许的最大修正次数。
    /// 超过此次数进入冷却期，跳过后续修正避免角色反复抽搐。
    /// </summary>
    /// <remarks>
    /// 修复（BUG）：原为自动属性，环形缓冲 <c>_recentCorrectionTimes</c> 硬编码 <c>new float[5]</c>，
    /// 而索引用 <c>% StormThreshold</c>——一旦配置阈值 &gt;5 即越界（IndexOutOfRangeException）。
    /// 改为 setter 内重建缓冲，使缓冲大小始终与阈值一致。
    /// </remarks>
    private int _stormThreshold = 5;
    public int StormThreshold
    {
        get => _stormThreshold;
        set
        {
            var clamped = value > 0 ? value : 5;
            if (clamped == _stormThreshold) return;
            _stormThreshold = clamped;
            _recentCorrectionTimes = new float[clamped];
            _recentCorrectionIndex = 0;
            _recentCorrectionCount = 0;
        }
    }

    /// <summary>修正风暴检测窗口（秒）。</summary>
    public float StormWindowSeconds { get; set; } = 2.0f;

    /// <summary>修正风暴冷却时间（秒）。进入风暴模式后跳过修正的时长。</summary>
    public float StormCooldownSeconds { get; set; } = 1.0f;

    /// <summary>最近修正时间戳环形缓冲（用于风暴检测）。大小随 <see cref="StormThreshold"/> 重建。</summary>
    private float[] _recentCorrectionTimes = new float[5];
    private int _recentCorrectionIndex;
    private int _recentCorrectionCount;
    private float _stormCooldownUntil; // 基于 Environment.TickCount64 的秒数
    private long _lastTickTimestamp = Environment.TickCount64;

    /// <summary>累计因风暴抑制而跳过的修正次数（诊断用）。</summary>
    public int StormSuppressedCount { get; private set; }

    /// <summary>复用缓冲区：避免 GetFromTick 热路径上的 List 分配。</summary>
    private readonly List<InputPacket> _replayBuffer = new(64);

    /// <summary>
    /// 重置内部状态（断线/重连场景使用）。
    /// 清空修正风暴检测历史、冷却计时器和统计计数，
    /// 避免重连后旧会话的风暴历史影响新会话的修正逻辑。
    /// </summary>
    public void ResetState()
    {
        _recentCorrectionIndex = 0;
        _recentCorrectionCount = 0;
        _stormCooldownUntil = 0f;
        _lastTickTimestamp = Environment.TickCount64;
        _lastAckedClientTick = 0;
        _teleportBarrierClientTick = 0;
        StormSuppressedCount = 0;
        TotalCorrectionsApplied = 0;
        LastPredictionError = 0f;
        HasNewPredictionError = false;
        _replayBuffer.Clear();
    }

    /// <summary>
    /// 地面高度采样委托：与 <see cref="LocalSimulationSystem.GroundHeightSampler"/> 语义一致。
    /// <para>
    /// 回滚重播时同样需要应用地面约束：否则从服务端权威位置重放未确认输入时，
    /// <see cref="MovementFormula.Step"/> 计算出的 Z 会穿透 Terrain，导致下一次 correction
    /// 触发循环。委托为 null 时跳过约束（保持原行为，仅在未注入时使用）。
    /// </para>
    /// </summary>
    public Func<float, float, float>? GroundHeightSampler { get; set; }

    /// <inheritdoc />
    public override void Update(World world, TimeSpan deltaTime)
    {
        ProcessInputAck(world);
        ProcessCorrection(world, (float)deltaTime.TotalSeconds);
    }

    /// <summary>
    /// 处理服务器输入确认：仅清理已确认输入，不重放未确认输入。
    /// </summary>
    /// <remarks>
    /// 未确认输入已由 <see cref="LocalSimulationSystem"/>（order: 10）在本 tick 的 FixedUpdate 中应用过，
    /// 此处若从当前预测位置再次重放会导致移动被双重应用（位置累加两次）。
    /// 重放职责转移到 <see cref="ProcessCorrection"/>：仅在服务端位置修正后才需要从权威位置重放未确认输入。
    /// </remarks>
    private void ProcessInputAck(World world)
    {
        long maxProcessedTick = -1;
        int drained = 0;
        while (drained < 32 && InputAckReceiveBuffer.Instance.TryTake(out var ack) && ack != null)
        {
            drained++;
            if (ack.LastProcessedClientTick > maxProcessedTick)
                maxProcessedTick = ack.LastProcessedClientTick;
        }
        if (maxProcessedTick < 0)
        {
            return;
        }

        if (maxProcessedTick > _lastAckedClientTick)
        {
            _lastAckedClientTick = maxProcessedTick;
        }

        // 仅清理已确认的输入历史。world 参数保留以维持调用签名一致性。
        InputHistoryBuffer.Instance.ClearUpTo(maxProcessedTick);
    }

    /// <summary>
    /// 处理服务器位置修正：当偏差超过阈值时修正位置，并从权威位置重放未确认输入。
    /// 包含修正风暴抑制和平滑修正机制。
    /// </summary>
    // P-F10：校正诊断日志计数器（限频输出：前 10 次 + 每 60 次一条）。
    private long _correctionDiagCount;

    private void ProcessCorrection(World world, float dt)
    {
        // Drain 所有待处理的修正包，仅保留最新的一个：
        // 修复 #13：修正包可能比 FixedUpdate 周期密集，CorrectionReceiveBuffer 是覆盖式存储，
        // 过早到达的修正包会被新包覆盖。Drain 到最新一包可避免丢失所有修正。
        // 全限定名；CorrectionPacket 统一使用 Horizon.Game.Sim 版本。
        Horizon.Game.Sim.CorrectionPacket? correction = null;
        while (CorrectionReceiveBuffer.Instance.TryTake(out var peek) && peek != null)
        {
            correction = peek;
        }
        if (correction == null)
        {
            return;
        }

        // 快速旅行屏障：传送前在途的修正包带的是旧权威位置，应用它等于把刚落地的人拽回去。
        // 与下面"过期 Correction"判定同一性质（位置基准已失效），只是判据换成了传送 tick。
        if (_teleportBarrierClientTick > 0 && correction.LastProcessedClientTick <= _teleportBarrierClientTick)
        {
            Diagnostics?.OnStaleCorrectionSkipped(correction.EntityId, correction.LastProcessedClientTick, _teleportBarrierClientTick);
            return;
        }

        // ─── 修正风暴抑制 ───
        // 检测短时间内修正次数是否超过阈值，超过则进入冷却期跳过修正。
        // 避免高 RTT 玩家因连续 Correction 导致角色反复抽搐。
        var nowMs = Environment.TickCount64;
        var nowSec = nowMs / 1000f;
        if (nowSec < _stormCooldownUntil)
        {
            // 冷却期内：跳过修正，仅记录预测误差供诊断
            StormSuppressedCount++;
            LastPredictionError = MovementFormula.Distance3D(
                0, 0, 0, // 占位，实际在下方 query 中计算
                correction.CorrectedX, correction.CorrectedY, correction.CorrectedZ);
            return;
        }

        var query = new QueryDescription()
            .WithAll<PredictedTransformComponent, NetworkIdentityComponent>();

        world.Query(in query, (Entity entity, ref PredictedTransformComponent pred, ref NetworkIdentityComponent netId) =>
        {
            if (netId.EntityId != correction.EntityId)
            {
                return;
            }

            // 过期/未来修正前置过滤：必须在风暴计数与位置修改之前判定，避免无效包触发风暴冷却或脏重放。
            var ct = correction.LastProcessedClientTick;
            if (ct < _lastAckedClientTick)
            {
                Diagnostics?.OnStaleCorrectionSkipped(netId.EntityId, ct, _lastAckedClientTick);
                return;
            }
            if (ct > pred.ClientTick + 2)
            {
                return;
            }

            var drift = MovementFormula.Distance3D(
                pred.X, pred.Y, pred.Z,
                correction.CorrectedX, correction.CorrectedY, correction.CorrectedZ);

            if (drift > CorrectionThreshold)
            {
                // ─── 修正风暴检测 ───
                _recentCorrectionTimes[_recentCorrectionIndex] = nowSec;
                _recentCorrectionIndex = (_recentCorrectionIndex + 1) % StormThreshold;
                if (_recentCorrectionCount < StormThreshold)
                    _recentCorrectionCount++;

                if (_recentCorrectionCount >= StormThreshold)
                {
                    // 检测窗口内最早与最新的修正时间差
                    var oldest = _recentCorrectionTimes[_recentCorrectionIndex % StormThreshold];
                    if (nowSec - oldest < StormWindowSeconds)
                    {
                        // 风暴检测触发：进入冷却期
                        _stormCooldownUntil = nowSec + StormCooldownSeconds;
                        _recentCorrectionCount = 0;
                        StormSuppressedCount++;
                        Diagnostics?.OnCorrectionStormTriggered(netId.EntityId, StormThreshold, StormWindowSeconds);
                        return; // 跳过本次修正
                    }
                }

                // ─── 平滑修正（重放从权威位置，视觉平滑到重放结果）───
                // 修复"吸附+重放导致角色无法移动"：
                // 原实现区分"平滑修正"（drift < HardSnapThreshold 时插值）与"硬性吸附"（瞬移），
                // 但平滑修正把 pred 插值到中间位置后从中间位置重放 → 重放结果错误 → 持续 Correction。
                // 正确做法：重放必须从权威位置开始（保证预测一致性），视觉上平滑过渡到重放结果。
                // 实现：用临时变量从 correction 位置重放，得到正确的预测位置 targetX/Y/Z，
                // 然后 pred 平滑插值到 target（而非瞬移），兼顾预测正确性与视觉平滑。
                pred.NeedsReconciliation = true;

                TotalCorrectionsApplied++;

                // P-F10 回弹诊断：单位是厘米（PositionEpsilon=50cm，DriftMeters 字段名历史遗留但值是 cm）。
                float predBeforeX = pred.X, predBeforeY = pred.Y, predBeforeZ = pred.Z;

                // [Phase C2] 记录预测误差供游戏层采集
                LastPredictionError = drift;
                HasNewPredictionError = true;

                // 修复（角色移动后仍被吸附回原地 — 残留根因）：
                // 场景：服务端 Tick N 发送 Correction(lastProcessedTick=50)，
                // Tick N+1 发送 Ack(lastProcessedTick=100)。
                // 因网络乱序，Ack(100) 先到达客户端，ClearUpTo(100) 清除了输入 1-100。
                // 随后 Correction(50) 到达，GetFromTick(50) 只能获取 101+ 的输入，
                // 缺失了 51-100 的输入，重放结果远远落后于实际位置，角色被拉回。
                // 修复策略：
                // 1. 若 Correction.LastProcessedClientTick < _lastAckedClientTick，
                //    说明该 Correction 已被更新的 Ack 覆盖（服务端已处理到更新的 tick），
                //    其重放所需的输入已被 Ack 清理，必须跳过。
                // 2. 不再在 ProcessCorrection 中调用 ClearUpTo（仅由 Ack 负责清理），
                //    避免与 Ack 的清理逻辑冲突。
                var lastProcessedTick = correction.LastProcessedClientTick;
                if (lastProcessedTick < _lastAckedClientTick)
                {
                    // 过期 Correction：服务端已 Ack 到更新的 tick，本 Correction 的重放数据已不完整，跳过。
                    Diagnostics?.OnStaleCorrectionSkipped(netId.EntityId, lastProcessedTick, _lastAckedClientTick);
                    return;
                }

                // 从权威位置重放所有未确认输入（ClientTick > lastProcessedTick），得到正确的预测位置。
                // 重放使用临时变量 replayX/Y/Z，不直接修改 pred，以便最后平滑插值。
                // [MoveSpeed 链路修复] 重放时必须用 historyInput.MaxSpeed（与服务端权威回放一致），
                // 否则重放会用 DefaultMaxSpeed=6 m/s 推进，与客户端原始预测速度不一致，
                // 导致 reconciliation 后位置再次漂移触发 correction。
                // [跳跃逻辑对齐] 重放必须复刻 LocalSimulationSystem 的跳跃逻辑：
                //   - InputBits bit0=1 等价 JumpPressedThisFrame=true（PlayerController 已做边沿触发）
                //   - 轻功（InputBits bit3=1）支持三段跳：jumpCount 1→5.5f / 2→4.5f / 3→3.5f
                //   - 非轻功固定 5.5f，且 jumpCount=1
                //   - 落地时（地面约束触发或 groundedEpsilon 判定）重置 jumpCount
                // 否则重放结果与原始预测不一致，导致下一次 FixedUpdate 后再次触发 correction 循环。
                var replayX = correction.CorrectedX;
                var replayY = correction.CorrectedY;
                var replayZ = correction.CorrectedZ;
                var replayVz = correction.CorrectedVz;

                var unconfirmedInputs = InputHistoryBuffer.Instance.GetFromTick(lastProcessedTick, _replayBuffer) > 0
                    ? _replayBuffer
                    : null;

                // 修复（远程角色"前冲/回拉"——重放批量飞跳）：
                // 限制重放输入帧数。Ack 滞后时 InputHistoryBuffer 可积压 256 帧（4.3s），
                // 全量重放会把 pred 一次性推飞（日志实测 8.33m/帧 ≈ 50 输入），
                // 服务端持续 Correction → 修正风暴 → 其他客户端看到权威位置跳变。
                // 只重放最近的 MaxReplayInputs 帧（GetFromTick 返回按 tick 升序，取尾部），
                // 历史积压不再一次性推飞 pred；Ack 恢复后缓冲自然清理。
                if (unconfirmedInputs != null && unconfirmedInputs.Count > 0)
                {
                    // 防御性按 ClientTick 升序排序：重放顺序必须与服务端回放顺序一致。
                    for (int i = 1; i < unconfirmedInputs.Count; i++)
                    {
                        var keyItem = unconfirmedInputs[i];
                        int j = i - 1;
                        while (j >= 0 && unconfirmedInputs[j].ClientTick > keyItem.ClientTick)
                        {
                            unconfirmedInputs[j + 1] = unconfirmedInputs[j];
                            j--;
                        }
                        unconfirmedInputs[j + 1] = keyItem;
                    }
                }

                // 完整性兜底：若本地已预测到 pred.ClientTick，但历史缓冲里最新输入仍未覆盖到该 tick，
                // 此时直接吸附到 replayTarget 等于丢掉末尾若干步已预测位移 → 角色向后回弹。
                // 宁可跳过本包（后续新修正或 Ack 很快会到），也不做“缺步重放”的倒退吸附。
                if (pred.ClientTick > lastProcessedTick
                    && (unconfirmedInputs == null || unconfirmedInputs.Count == 0
                        || unconfirmedInputs[unconfirmedInputs.Count - 1].ClientTick < pred.ClientTick))
                {
                    Diagnostics?.OnStaleCorrectionSkipped(netId.EntityId, lastProcessedTick, _lastAckedClientTick);
                    return;
                }

                if (unconfirmedInputs != null && unconfirmedInputs.Count > MaxReplayInputs)
                {
                    // 从 lastProcessedTick 状态重放，只能取紧接其后的【头部】连续输入；
                    // 旧实现取尾部 GetRange(skip, N) 等于从 tick=900 的位置去走 tick=1050 之后的方向，数学上必然错位。
                    var replaySpan = unconfirmedInputs.GetRange(0, MaxReplayInputs);
                    _truncatedReplayCount++;
                    WarningLogger?.Invoke(
                        $"[ReconciliationSystem] 重放截断(头部): 未确认={unconfirmedInputs.Count} > 上限={MaxReplayInputs}，" +
                        $"仅重放前 {MaxReplayInputs} 帧（累计截断 {_truncatedReplayCount} 次）");
                    unconfirmedInputs = replaySpan;
                }

                if (unconfirmedInputs != null)
                {
                    var sampler = GroundHeightSampler;
                    int jumpCount = 0;
                    bool isGrounded = true;
                    const float groundedEpsilon = 0.001f;
                    // 减速倍率：与 LocalSimulationSystem 步进、服务端 SubmitInput 同一口径。
                    // 重放未确认输入时同样按倍率缩放移动输入，并屏蔽跳跃/轻功位（服务端减速期间会清掉这两位），
                    // 否则重放结果与权威回放分叉，修正后继续漂移 → 再次 Correction 循环。
                    var slowScale = 1f;
                    if (world.Has<PlayerInputComponent>(entity))
                    {
                        var moveScale = world.Get<PlayerInputComponent>(entity).MoveSpeedScale;
                        if (moveScale > 0f && moveScale < 1f) slowScale = moveScale;
                    }
                    var slowed = slowScale < 1f;
                    foreach (var historyInput in unconfirmedInputs)
                    {
                        var isQinggongJump = !slowed && (historyInput.InputBits & MovementInputBits.Qinggong) != 0;
                        var isJumpPressed = !slowed && (historyInput.InputBits & MovementInputBits.Jump) != 0;
                        // 连按高跃边沿（bit9）与滞空浮空前行按住位（bit8）：与预测/服务端同口径重放。
                        var isHighLeapPressed = !slowed && (historyInput.InputBits & MovementInputBits.HighLeap) != 0;
                        var isHover = !slowed && (historyInput.InputBits & MovementInputBits.Hover) != 0;

                        // 连按高跃触发帧：按与 LocalSimulationSystem 完全相同的采样点/顺序取脚下地面高度，
                        // 作为 17 米顶点基准（仅触发帧采样一次）。
                        var leapGroundZ = float.NaN;
                        if (isJumpPressed && isHighLeapPressed && HighLeapRules.CanHighLeap(jumpCount) && sampler != null)
                        {
                            leapGroundZ = sampler(replayX, replayY);
                            leapGroundZ = StaticObstacleCollision.ComposeGroundWorld(replayX, replayY, leapGroundZ);
                        }

                        // 阶段 1.3：跳跃状态机 + 公式调用收敛到 IMovementStepper（与 LocalSimulationSystem
                        // 共用同一实现，消除重放 vs 预测分叉；dt 由 ReplayDtSeconds 统一配置，替代硬编码 1/60）。
                        var step = Stepper.Step(new MovementStepInput
                        {
                            X = replayX,
                            Y = replayY,
                            Z = replayZ,
                            Vz = replayVz,
                            MoveX = historyInput.MoveX * slowScale,
                            MoveY = historyInput.MoveY * slowScale,
                            JumpPressed = isJumpPressed,
                            IsQinggongJump = isQinggongJump,
                            HighLeapPressed = isHighLeapPressed,
                            Hover = isHover,
                            GroundZ = leapGroundZ,
                            JumpCount = jumpCount,
                            MaxSpeed = historyInput.MaxSpeed,
                        }, ReplayDtSeconds);

                        jumpCount = step.JumpCount;

                        var prevZ = replayZ;
                        var nx = step.X;
                        var ny = step.Y;
                        var nz = step.Z;
                        var nvz = step.Vz;

                        // 静态障碍盒水平碰撞：与 LocalSimulationSystem 预测、服务端 MovementValidator 同一份求解。
                        StaticObstacleCollision.ResolveHorizontalWorld(replayX, replayY, replayZ, ref nx, ref ny);

                        // 地面碰撞检测：与 LocalSimulationSystem 一致，重放时也应用地面约束。
                        // 防止从服务端权威位置重放的预测位置穿透 Terrain。
                        if (sampler != null)
                        {
                            var groundZ = sampler(nx, ny);
                            groundZ = StaticObstacleCollision.ComposeGroundWorld(nx, ny, groundZ);
                            if (!float.IsNaN(groundZ))
                            {
                                if (nz < groundZ)
                                {
                                    nz = groundZ;
                                    nvz = 0f;
                                    isGrounded = true;
                                    jumpCount = 0;
                                }
                                else if (GroundConstraint.TrySnapDown(nz, nvz, groundZ, isGrounded, out var snappedZ))
                                {
                                    // 下坡贴地：与 LocalSimulationSystem / MovementValidator 同一判据，
                                    // 否则重放轨迹会沿水平直线“飘”下坡，与服务端纠偏对冲。
                                    nz = snappedZ;
                                    nvz = 0f;
                                    isGrounded = true;
                                    jumpCount = 0;
                                }
                                else
                                {
                                    var dz = MathF.Abs(nz - prevZ);
                                    isGrounded = dz < groundedEpsilon && nvz <= 0f;
                                    if (isGrounded)
                                        jumpCount = 0;
                                }
                            }
                            else
                            {
                                var dz = MathF.Abs(nz - prevZ);
                                isGrounded = dz < groundedEpsilon && nvz <= 0f;
                                if (isGrounded)
                                    jumpCount = 0;
                            }
                        }
                        else
                        {
                            var dz = MathF.Abs(nz - prevZ);
                            isGrounded = dz < groundedEpsilon && nvz <= 0f;
                            if (isGrounded)
                                jumpCount = 0;
                        }

                        replayX = nx;
                        replayY = ny;
                        replayZ = nz;
                        replayVz = nvz;
                    }
                    // 重放最后一帧的接地判定回写预测组件，供下一条上行输入带 bit7，
                    // 避免修正后本地接地状态滞后导致坡面再次被判成腾空。
                    if (unconfirmedInputs.Count > 0)
                        pred.Grounded = isGrounded;
                }

                // 直接将 pred 对齐到完整重放结果（服务端权威位置 + 全部未确认输入重放）。
                // 旧实现只在"新修正包到达的那一拍"调 SmoothDamp3 且传入渲染帧 dt（FixedUpdate 旧按渲染帧驱动时可达 0.12s），
                // 单帧跳 87% 误差，且 ReconcileVel 只在两拍之间冻结、0.001cm 收敛条件永远达不到，残速持续把 pred 往旧目标拽。
                pred.X = replayX;
                pred.Y = replayY;
                pred.Z = replayZ;
                pred.Vz = replayVz;
                pred.ReconcileVelX = 0f;
                pred.ReconcileVelY = 0f;
                pred.ReconcileVelZ = 0f;

                var snapDist = MovementFormula.Distance3D(predBeforeX, predBeforeY, predBeforeZ, replayX, replayY, replayZ);
                var diagCount = System.Threading.Interlocked.Increment(ref _correctionDiagCount);
                if (drift >= 50f || snapDist > 60f || diagCount <= 5 || diagCount % 50 == 0)
                {
                    int n = unconfirmedInputs?.Count ?? 0;
                    long firstTick = n > 0 ? unconfirmedInputs![0].ClientTick : -1;
                    long lastTick = n > 0 ? unconfirmedInputs![n - 1].ClientTick : -1;
                    WarningLogger?.Invoke(
                        $"[ReconciliationSystem] 应用修正#{diagCount}: Reason={correction.Reason}, ServerTick={correction.ServerTick}, " +
                        $"driftCm={drift:F1}, 修正前pred=({predBeforeX:F1},{predBeforeY:F1},{predBeforeZ:F1}), " +
                        $"服务端权威=({correction.CorrectedX:F1},{correction.CorrectedY:F1},{correction.CorrectedZ:F1}), " +
                        $"重放目标=({replayX:F1},{replayY:F1},{replayZ:F1}), predTick={pred.ClientTick}, " +
                        $"LastProcessed={lastProcessedTick}, LastAcked={_lastAckedClientTick}, " +
                        $"未确认={n}[{firstTick}..{lastTick}]");
                }
            }
        });
    }

    /// <summary>
    /// 临界阻尼弹簧三维平滑（位置 + 速度双状态）。用于修正后预测位置平滑追平重放结果，避免瞬移抽搐。
    /// </summary>
    /// <param name="x">当前位置 X（引用，更新为平滑后位置）。</param>
    /// <param name="y">当前位置 Y（引用）。</param>
    /// <param name="z">当前位置 Z（引用）。</param>
    /// <param name="vx">速度状态 X（引用，更新为平滑后速度）。</param>
    /// <param name="vy">速度状态 Y（引用）。</param>
    /// <param name="vz">速度状态 Z（引用）。</param>
    /// <param name="targetX">目标位置 X。</param>
    /// <param name="targetY">目标位置 Y。</param>
    /// <param name="targetZ">目标位置 Z。</param>
    /// <param name="smoothTime">平滑时间（秒），越大越平滑越慢。</param>
    /// <param name="dt">本帧时间步长（秒）。</param>
    private static void SmoothDamp3(
        ref float x, ref float y, ref float z,
        ref float vx, ref float vy, ref float vz,
        float targetX, float targetY, float targetZ,
        float smoothTime, float dt)
    {
        // 临界阻尼弹簧：ω = 2/smoothTime
        var omega = 2f / smoothTime;
        var expTerm = MathF.Exp(-omega * dt);
        var xDiff = x - targetX;
        var yDiff = y - targetY;
        var zDiff = z - targetZ;
        var tempX = (vx + omega * xDiff) * dt;
        var tempY = (vy + omega * yDiff) * dt;
        var tempZ = (vz + omega * zDiff) * dt;
        vx = (vx - omega * tempX) * expTerm;
        vy = (vy - omega * tempY) * expTerm;
        vz = (vz - omega * tempZ) * expTerm;
        x = targetX + (xDiff + tempX) * expTerm;
        y = targetY + (yDiff + tempY) * expTerm;
        z = targetZ + (zDiff + tempZ) * expTerm;
    }
}
