using System;
using System.Collections.Generic;
using Arch.Core;
using Horizon.Game.ECS.Arch.Components;
using Horizon.Game.ECS.Arch.Core;
using Horizon.Game.ECS.Arch.Network;
using Horizon.Game.ECS.Arch.SyncGuard.Contracts;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Microsoft.Extensions.Logging;

namespace Horizon.Game.ECS.Arch.Systems;

/// <summary>
/// 输入发送系统：在 NetworkSend 阶段将本地玩家的输入打包成 <see cref="InputPacket"/> 并放入发送队列。
/// </summary>
/// <remarks>
/// 仅查询拥有 <see cref="PlayerInputComponent"/> + <see cref="NetworkIdentityComponent"/>（IsLocalPlayer=true）
/// + <see cref="PredictedTransformComponent"/> 的实体。
/// 打包后的 InputPacket 通过 <see cref="InputSendQueue"/> 缓存，网络层通过 <see cref="GetPendingInputs"/> 批量取出。
/// <para>
/// Task D.2：冗余重传。维护容量 64 的未确认 input 环形缓冲（<see cref="_pendingAcks"/>），
/// 当 <c>pred.ClientTick - _lastAckedClientTick &gt; 5</c> 时（即服务端已确认的 tick 落后当前超过 5），
/// 将环形缓冲中所有未确认 input 重新 enqueue 到 <see cref="InputSendQueue"/>，用于冗余重传以对抗丢包。
/// 网络层收到 <see cref="InputAckPacket"/> 时调用 <see cref="OnInputAck"/> 清理已确认的 input。
/// </para>
/// </remarks>
[ArchSystem(SystemGroup.NetworkSend, order: 0)]
public sealed class InputSendSystem : ArchSystemBase
{
    /// <summary>未确认 input 环形缓冲容量。</summary>
    private const int PendingAcksCapacity = 64;

    /// <summary>触发冗余重传的落后 tick 阈值：当 ClientTick - LastAckedClientTick &gt; 此值时重传。</summary>
    private const int RetransmitThreshold = 5;

    /// <summary>
    /// 单次重传的最大输入帧数。
    /// <para>
    /// 修复（远程角色"前冲/回拉"——重传全部积压输入导致服务端大步进）：
    /// 原实现 Ack 滞后 &gt;5 帧时重传环形缓冲中**全部**未确认输入（最多
    /// <see cref="PendingAcksCapacity"/> = 64 个）。服务端一次积压 50+ 个输入后，
    /// 单 tick 回放全部 → 权威位置大步进（50 × 0.167 ≈ 8.33m/帧，实测日志 P-F10 8.33m），
    /// 广播给其他客户端 → 飞跳；Correction 又把本地玩家拉回 → 无限"前冲/回拉"循环。
    /// 重传目的仅是"确保最新输入送达"（服务端已处理旧 tick，旧输入被去重忽略、纯积压）。
    /// 只重传最近 RetransmitMaxCount 个（覆盖 RTT + 网络抖动窗口），杜绝批量积压。
    /// </para>
    /// </summary>
    private const int RetransmitMaxCount = 10;

    /// <summary>[Phase C2] 累计冗余重传包数（供游戏层转发到 ClientSyncMetrics）。</summary>
    public long TotalRetransmits { get; private set; }

    /// <summary>
    /// 当前已注册的 InputSendSystem 实例（兼容静态调用入口）。
    /// 在 <see cref="Update"/> 第一次执行时设置，供未持有 ArchWorldHost 引用的调用方
    /// （如 ECSUpdateDriver、网络层）以 <c>InputSendSystem.Instance?.XXX()</c> 形式访问。
    /// </summary>
    public static InputSendSystem? Instance { get; private set; }

    /// <summary>
    /// 服务端最近一次确认到的客户端 tick（含）。
    /// 由网络层收到 <see cref="InputAckPacket"/> 后通过 <see cref="OnInputAck"/> 推进。
    /// </summary>
    private long _lastAckedClientTick;

    /// <summary>
    /// 集中式发送资格判定组件（由 HundunWorldGame 装配注入）。
    /// 为空时回退到既有 `!netId.IsLocalPlayer` 跳过逻辑（向后兼容）。
    /// </summary>
    private IOutboundSyncAuthorizer? _authorizer;

    /// <summary>注入集中式资格判定组件。</summary>
    public void SetAuthorizer(IOutboundSyncAuthorizer authorizer)
    {
        _authorizer = authorizer ?? throw new ArgumentNullException(nameof(authorizer));
    }

    /// <summary>
    /// 本地内力提供者（客户端注入）。ECS 层不认识 Flax 侧的 <c>CharacterAttributesComponent</c>，
    /// 但队友 HUD 的蓝条需要"当前内力/上限"随输入上行镜像到服务端，再由快照下发给队友。
    /// 未注入（服务端/测试环境）时保持 0 = 不携带内力。
    /// </summary>
    public static Func<(float Current, float Max)>? LocalEnergyProvider;

    /// <summary>
    /// 未确认 input 环形缓冲（容量 <see cref="PendingAcksCapacity"/>）。
    /// 存储已发送但尚未被服务端确认的 <see cref="InputPacket"/> 副本，用于冗余重传。
    /// </summary>
    private readonly InputPacket[] _pendingAcks = new InputPacket[PendingAcksCapacity];

    /// <summary>环形缓冲中最旧元素的下标（出队位置）。</summary>
    private int _pendingTail;

    /// <summary>环形缓冲中下一个写入位置。</summary>
    private int _pendingHead;

    /// <summary>环形缓冲中当前元素数量。</summary>
    private int _pendingAcksCount;

    /// <summary>
    /// 保护 <see cref="_pendingAcks"/>/_pendingTail/_pendingHead/_pendingAcksCount/_lastAckedClientTick 的锁。
    /// ECS 线程（Update）与网络 IO 线程（OnInputAck）并发访问，需保证线程安全。
    /// </summary>
    private readonly object _pendingLock = new();

    /// <summary>
    /// 获取所有待发送的输入包列表（网络层应调用此方法消费并清空队列）。
    /// </summary>
    public List<InputPacket> GetPendingInputs()
    {
        var list = new List<InputPacket>();
        while (InputSendQueue.Instance.TryDequeue(out var packet))
        {
            list.Add(packet);
        }
        return list;
    }

    /// <summary>
    /// 网络层收到 <see cref="InputAckPacket"/> 时调用，推进已确认 tick 并清理环形缓冲中已确认的 input。
    /// </summary>
    /// <param name="lastProcessedClientTick">服务端最近一次处理到的客户端 tick（含）。</param>
    /// <remarks>
    /// 线程安全：可由网络 IO 线程并发调用。
    /// 仅当 lastProcessedClientTick &gt; _lastAckedClientTick 时推进，避免乱序 ACK 导致回退。
    /// </remarks>
    public void OnInputAck(long lastProcessedClientTick)
    {
        lock (_pendingLock)
        {
            if (lastProcessedClientTick <= _lastAckedClientTick)
            {
                return;
            }

            _lastAckedClientTick = lastProcessedClientTick;

            // 从环形缓冲头部连续移除已确认的 input（按 ClientTick 递增顺序写入，可从头部连续移除）。
            while (_pendingAcksCount > 0)
            {
                ref var oldest = ref _pendingAcks[_pendingTail];
                if (oldest.ClientTick > lastProcessedClientTick)
                {
                    break;
                }

                _pendingAcks[_pendingTail] = default;
                _pendingTail = (_pendingTail + 1) % PendingAcksCapacity;
                _pendingAcksCount--;
            }
        }
    }

    /// <summary>
    /// 将 InputPacket 副本写入未确认环形缓冲。
    /// 必须在 <see cref="_pendingLock"/> 内调用。
    /// </summary>
    private void WriteToPendingAcks(InputPacket packet)
    {
        if (_pendingAcksCount >= PendingAcksCapacity)
        {
            // 缓冲已满：覆盖最旧元素（_pendingTail 推进），保留最近的 64 个未确认 input。
            _pendingAcks[_pendingHead] = packet;
            _pendingHead = (_pendingHead + 1) % PendingAcksCapacity;
            _pendingTail = (_pendingTail + 1) % PendingAcksCapacity;
        }
        else
        {
            _pendingAcks[_pendingHead] = packet;
            _pendingHead = (_pendingHead + 1) % PendingAcksCapacity;
            _pendingAcksCount++;
        }
    }

    /// <summary>
    /// 检查冗余重传条件，若落后阈值超 <see cref="RetransmitThreshold"/> 则将所有未确认 input 重新入队。
    /// 必须在 <see cref="_pendingLock"/> 内调用。
    /// </summary>
    /// <param name="currentClientTick">当前帧的客户端 tick。</param>
    private void TryRetransmitUnconfirmed(long currentClientTick)
    {
        if (_pendingAcksCount == 0)
        {
            return;
        }

        if (currentClientTick - _lastAckedClientTick <= RetransmitThreshold)
        {
            return;
        }

        // 冗余重传：仅重传**最近** RetransmitMaxCount 个未确认 input（而非全部积压）。
        // 修复（远程角色"前冲/回拉"）：原实现重传环形缓冲全部（最多 64 个）未确认输入，
        // 服务端一次积压 50+ 输入后单 tick 回放大步进（8.33m/帧）→ 权威位置飞跳 + Correction 循环。
        // 重传目的仅是确保最新输入送达，服务端已处理旧 tick（旧输入被 ClientTick 去重忽略），
        // 因此只重传最近的 RetransmitMaxCount 个即可；从最新元素（head-1）往前取。
        var retransmitCount = Math.Min(_pendingAcksCount, RetransmitMaxCount);
        for (int i = 0; i < retransmitCount; i++)
        {
            // 最新元素在 (head - 1 - i + cap) % cap；从最新往旧遍历。
            var idx = (_pendingHead - 1 - i + PendingAcksCapacity) % PendingAcksCapacity;
            InputSendQueue.Instance.Enqueue(_pendingAcks[idx]);
            TotalRetransmits++; // [Phase C2] 记录重传计数
        }
    }

    /// <inheritdoc />
    public override void Update(World world, TimeSpan deltaTime)
    {
        // 首次 Update 时登记全局实例，供未持有 ArchWorldHost 引用的调用方
        // （如 ECSUpdateDriver.FlushInputSendQueue、网络层 OnInputAck 桥接）通过 Instance 访问。
        Instance ??= this;

        var query = new QueryDescription()
            .WithAll<PlayerInputComponent, NetworkIdentityComponent, PredictedTransformComponent>();

        // 诊断：统计本帧匹配到的本地玩家实体数与生成的 InputPacket 数
        var diagMatchedEntities = 0;
        var diagGeneratedPackets = 0;

        world.Query(in query, (Entity entity, ref PlayerInputComponent input, ref NetworkIdentityComponent netId, ref PredictedTransformComponent pred) =>
        {
            diagMatchedEntities++;

            // 发送资格判定收敛到集中式授权器（spec 4.4.4 规则集中性）：
            // 非本地角色实体（远程角色/NPC/怪物）一律跳过打包，不进入发送链路。
            // 授权器未注入时回退到既有 IsLocalPlayer 判断（向后兼容）。
            if (_authorizer != null)
            {
                if (_authorizer.ClassifyEntity(netId.EntityId) != EntitySendCategory.LocalPlayer)
                {
                    return;
                }
            }
            else if (!netId.IsLocalPlayer)
            {
                return;
            }

            // 一个预测 tick 只打一次包：重复打包会被服务端按 LastQueuedClientTick 去重丢弃，
            // 在服务端输入流里制造假 tick 间隙（触发 P-F12 间隙吸附）。
            if (pred.ClientTick <= _lastPackedClientTick)
            {
                return;
            }
            _lastPackedClientTick = pred.ClientTick;

            var packet = new InputPacket
            {
                ClientTick = pred.ClientTick,
                // bit7：本地模拟接地状态（坡面移动亦为接地）。服务端无高度场时用它区分坡面与滞空，
                // 否则上/下坡的每帧 Z 变化会被判成腾空 → 客户端进空中控制（减速）并播坠落动画。
                InputBits = input.InputBits | (pred.Grounded ? (1u << 7) : 0u),
                LookYaw = input.LookYaw,
                LookPitch = input.LookPitch,
                MoveX = input.MoveX,
                MoveY = input.MoveY,
                CharacterId = netId.EntityId,
                PredictedEndX = pred.X,
                PredictedEndY = pred.Y,
                PredictedEndZ = pred.Z,
                MaxSpeed = input.MaxSpeed,
            };

            // 跳跃边沿位（bit0）与连按高跃边沿位（bit9）只属于这一个 input tick：固定步长累加器同一渲染帧
            // 可能推进多步，不清位会让后续步的 input 也带边沿位 → 服务端把一帧内 N 个 tick 都当成按跳/高跃。
            input.InputBits &= ~(MovementInputBits.Jump | MovementInputBits.HighLeap);

            // 内力随输入上行：这是队友蓝条的唯一数据源（服务端没有内力池，只做镜像转发）。
            var energyProvider = LocalEnergyProvider;
            if (energyProvider != null)
            {
                var energy = energyProvider();
                packet.CurrentEnergy = energy.Current;
                packet.MaxEnergy = energy.Max;
            }

            InputSendQueue.Instance.Enqueue(packet);
            diagGeneratedPackets++;

            // 修复「角色移动后回弹到原地」：将本帧输入写入 InputHistoryBuffer，
            // 供 ReconciliationSystem.ProcessCorrection 在收到服务端修正时重放未确认输入。
            // 此前 InputHistoryBuffer 从未被写入，导致修正后重放始终为空，
            // 角色被吸附到服务端位置后无法恢复客户端已预测的移动。
            InputHistoryBuffer.Instance.Add(packet);

            // 写入未确认环形缓冲，并检查冗余重传条件。
            // 加锁保证与 OnInputAck（网络线程）的并发安全。
            lock (_pendingLock)
            {
                WriteToPendingAcks(packet);
                TryRetransmitUnconfirmed(pred.ClientTick);
            }
        });

        // 诊断：每 120 帧（≈2 秒）输出匹配/生成状态，定位"本地玩家实体未设置导致输入不生成"问题
        _diagFrameCount++;
        if (_diagFrameCount <= 3 || _diagFrameCount % 120 == 1)
        {
            Log?.LogDebug(
                $"[InputSendSystem] Update#{_diagFrameCount}: MatchedEntities={diagMatchedEntities}, GeneratedPackets={diagGeneratedPackets}, LastAckedTick={_lastAckedClientTick}");
        }
    }

    /// <summary>诊断帧计数器，用于限频日志输出。</summary>
    private long _diagFrameCount;

    /// <summary>最近一次已打包的 pred.ClientTick（防止同一预测 tick 重复发包/重复入重放历史）。</summary>
    private long _lastPackedClientTick = long.MinValue;
}
