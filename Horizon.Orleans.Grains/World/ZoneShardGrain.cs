using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.Runtime;
using Horizon.Game.Core.Configuration;
using Horizon.Game.Core.Observability;
using Horizon.Game.Core.Persistence;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Sim;
using Horizon.Game.Core.World;
using Horizon.Game.Message.Sync;
using Horizon.Game.Message.Sync.Components;
using Horizon.Orleans.Interface.World;
using Horizon.Orleans.Interface;
using Horizon.Planet;
using Horizon.Planet.Content;

namespace Horizon.Orleans.Grains.World;

/// <summary>
/// <see cref="IZoneShardGrain"/> 的最小可用实现（P2-b + P6-b observer 连线）。<br/>
/// 内部委托给 <see cref="ZoneShardAoi"/>；本 grain 目前是瞬态的——订阅关系是"在线玩家状态"，
/// 断线时 <see cref="IPlayerSessionGrain"/> 会显式调用 <see cref="RemoveSessionAsync"/>。
/// </summary>
public class ZoneShardGrain : Grain, IZoneShardGrain
{
    private readonly ILogger<ZoneShardGrain> _logger;
    private readonly ZoneShardAoi _aoi = new();
    private readonly Dictionary<Guid, IZoneShardFanoutObserver> _fanoutObservers = new();
    // Task 12：observer 快照缓存，避免每次广播 ToArray 分配。订阅/退订时置 null 失效。
    private KeyValuePair<Guid, IZoneShardFanoutObserver>[]? _observerSnapshot;
    private int _interactionSyncObserverFailures;

    // 阶段 1.4：确定性模拟心脏 — 输入排队 / 批量回放 / 校验全部委托 SimWorld，
    // 与未来 UE5 DS 共用同一驱动（灰度切换 = 同一套模拟换宿主）。
    private readonly SimWorld _simWorld;

    /// <summary>实体位置持久化状态（Orleans Storage）。</summary>
    private readonly IPersistentState<ZoneShardState> _zoneState;

    // fanout 无观察者告警限频（每 10 秒最多一次）
    private DateTime _lastNoObserverWarnUtc = DateTime.MinValue;
    private static readonly TimeSpan NoObserverWarnInterval = TimeSpan.FromSeconds(10);

    // Tick 周期状态字段
    private double _lastTickTime;
    private readonly Dictionary<ulong, SimulatedEntity> _simulatedEntities = new();

    /// <summary>
    /// 客户端最近一次上报的权威位置（ECS Z-up，米），按实体 Id 索引。
    /// <para>
    /// 只用于"落库时优先采用"：Pawn 驱动模式下本地位置由客户端 CharacterMovement 推进，
    /// 服务端的并行模拟会与之漂开（实测退出点差 40 m），而离线位置正是从实体位置归档的。
    /// 刻意不写回模拟状态（那需要 <c>SimWorld.SetPosition</c>，会重置垂直速度、打断跳跃）。
    /// </para>
    /// </summary>
    private readonly Dictionary<ulong, (float X, float Y, float Z)> _lastClientEcs = new();

    private long _tickCount;
    private int _processedInputs;
    private int _correctionsIssued;
    // 阶段 3.4：固定步长 tick 循环抽象（生产 = Orleans 定时器；测试可注入手动驱动 fake）。
    private ITickLoop? _tickLoop;
    private bool _ownsTickLoop;
    // P-F5：实体位置落库独立定时器（不阻塞 tick）。
    private IDisposable? _entityPersistTimer;
    private TimeSpan _tickInterval = TimeSpan.FromSeconds(1.0 / 60.0);

    // Task 19：上次 TickAsync 执行耗时（毫秒），通过 Interlocked 读写
    private long _lastTickDurationMs;

    // Task 10：TickAsync 复用缓冲，避免每次 tick 分配 List/Dictionary
    private readonly List<EntityDelta> _deltaBuffer = new();
    private readonly List<CorrectionPacket> _correctionBuffer = new();

    /// <summary>per-player 修正风暴追踪器（修正计数滑动窗口 + 告警限频）。</summary>
    private readonly Dictionary<ulong, StormTracker> _correctionStormTrackers = new();
    private const int CorrectionStormThreshold = 5;

    /// <summary>
    /// 玩家实体下发给客户端的网络类型。原先写死裸 <c>0</c>（在共享枚举里是 <c>Unknown</c>），
    /// 客户端按 EntityType 分流 Actor 外观后必须给出真类型，否则 Orleans 通道的玩家会退化成"未知实体"。
    /// 与 DS 通道 <c>DsWorldSession.EntityTypePlayer</c> 同值，保证两条通道对客户端表现一致。
    /// </summary>
    private const int EntityTypePlayer = (int)Horizon.Game.Message.Network.NetworkEntityType.RemotePlayer;
    private const float CorrectionStormWindowSeconds = 2.0f;
    private const float CorrectionStormAlertCooldownSeconds = 10.0f;

    /// <summary>
    /// 位置驱动订阅的 AOI 半径（chunk 数）。必须与 SyncPacketHandler.InitialAoiRadiusChunks 保持一致。
    /// R=28 → 57³=185193 chunks，覆盖约 912m×912m×912m。
    /// </summary>
    private const int SessionAoiRadiusChunks = 28;

    // ── UpdateSessionPositionAsync 零分配缓冲区 ──
    // Orleans grain 单线程模型保证这些 buffer 不会被并发访问。
    // 消除每次位置更新时创建 185,193 条目 HashSet（~3-4MB）和两个 List 的分配。
    private readonly HashSet<ulong> _aoiViewBuffer = new();
    private readonly List<ulong> _aoiToAddBuffer = new(8192);
    private readonly List<ulong> _aoiToRemoveBuffer = new(8192);

    private struct StormTracker
    {
        public float[] Timestamps;
        public int Index;
        public int Count;
        public float LastAlertSec;
    }
    private readonly Dictionary<ulong, EntityDelta> _baselineDictBuffer = new();
    private readonly List<EntityDelta> _changedDeltasBuffer = new();
    private readonly EntityDelta[] _singleDeltaArray = new EntityDelta[1];  // Task 11 用

    // InputAck 复用缓冲：TickAsync 中收集本 tick 有输入的实体及其 LastProcessedClientTick，
    // 广播阶段通过 EventPacket→WorldChunkDiffPacket 下发给对应 session。
    // 修复"服务端从不发送 InputAckPacket"：客户端 InputAckReceiveBuffer 永远为空，
    // InputHistoryBuffer 永不清理 → 冗余重传每帧触发 + 重放窗口过大。
    private readonly List<(ulong entityId, long lastProcessedClientTick)> _inputAckBuffer = new();
    private readonly long[] _singleInputAckSessionArray = new long[1]; // 只含目标 session 的复用数组

    // Task 11：BroadcastSnapshotAsync 按 chunk 分组聚合 delta 的复用缓冲
    private readonly Dictionary<ulong, List<EntityDelta>> _deltaByChunkBuffer = new();

    // P-F1：fanout 批量推送复用缓冲。一轮广播（快照 delta + correction + InputAck）的所有
    // (diff, 受众) 条目先累积到此处，最后通过 OnChunkDiffBatchAsync 一次性推给每个 observer，
    // 将 grain→gateway 跨进程 RPC 从 O(chunk数/session数) 降为 O(1)，消除 grain turn 内
    // 串行 await observer 带来的推送延迟与重复序列化开销。
    private readonly List<FanoutBatchItem> _fanoutBatchBuffer = new();

    // 方案1（plan.md §5）：chunk delta 序列化复用缓冲。
    // 替代每次 MemoryPackSerializer.Serialize 内部 new ArrayBufferWriter 的分配，
    // 字段级复用 + Clear()，消除每 chunk 每广播 tick 的 ArrayBufferWriter 实例 + 内部扩容分配。
    // Orleans grain 单线程 turn-based，_serializeBuffer 不会被并发访问。
    private readonly ArrayBufferWriter<byte> _serializeBuffer = new();

    // P-F4：InputAck 广播安全网下发间隔（tick 数）。主确认链路为 Gateway 直连响应 ACK（即时），
    // 广播链路仅作安全网：每 3 tick（≈ 20Hz）下发一次，消除与直连 ACK 的双链路重复确认，
    // 降低 N玩家 × 60Hz 的 EventPacket 序列化/fanout/带宽/客户端重复处理开销。
    private const long InputAckBroadcastIntervalTicks = 3;

    // Task 13：fire-and-forget 广播竞态保护（0=空闲，1=进行中）
    private int _broadcastInProgress;
    private long _broadcastStartTimestamp; // Stopwatch 时间戳，用于超时保护
    private DateTime _lastBroadcastSkipWarnUtc = DateTime.MinValue;
    private static readonly TimeSpan BroadcastSkipWarnInterval = TimeSpan.FromSeconds(10);
    /// <summary>广播超时保护阈值：超过此时间 _broadcastInProgress 仍为 1 则强制重置，防止永久阻塞。</summary>
    private static readonly long BroadcastTimeoutTicks = Stopwatch.Frequency * 5; // 5 秒

    // 修复：新实体注册后强制下一次广播为全量快照，确保新加入的玩家立即收到所有实体状态。
    private bool _forceFullSnapshotNextTick;

    // P8-8.5：交互槽状态持久化，用于校验 Start/End/Stolen 状态转换的合法性。
    private readonly Dictionary<(long interactableId, int slotIdx), (long interactorId, byte stateBits)> _interactionSlots = new();

    // 交互状态位标志常量（与客户端 InteractionSyncPacket.StateBits 对齐）。
    private const byte InteractionStateStart  = 0x01;
    private const byte InteractionStateEnd    = 0x02;
    private const byte InteractionStateStolen = 0x04;

    // Task C.4：场景对象状态表（key: objectId），由 HandleSceneObjectInteract 维护。
    private readonly Dictionary<ulong, SceneObjectStateData> _sceneObjectStates = new();

    // v18：玩家当前选中目标（key: characterId）。DS 权威模式下由 DS 维护，此处仅 Orleans 回退使用。
    private readonly Dictionary<ulong, (ulong targetId, byte targetKind)> _clientTargets = new();

    // Task C.5：场景对象持久化存储（可选，为 null 时跳过持久化；测试环境可不注入）。
    private readonly ISceneObjectPersistenceStore? _sceneObjectPersistence;
    private IDisposable? _sceneObjectSaveTimer;
    private static readonly TimeSpan SceneObjectSaveInterval = TimeSpan.FromSeconds(30);

    // Task D.3：Snapshot 增量压缩 — 上一快照副本与全量快照间隔控制。
    // _lastSnapshot 始终保存“完整状态”（非增量），作为下次增量比对的 baseline；
    // 每 FullSnapshotIntervalTicks（60 tick = 1 秒 @ 60Hz）强制下发一次全量快照，防止 baseline 漂移。
    private SnapshotPacket? _lastSnapshot;
    private long _lastFullSnapshotTick;
    private const long FullSnapshotIntervalTicks = 60;

    // 方案5（plan.md §5）：_lastSnapshot 的持久字典视图，消除每增量 tick O(N) 遍历重建 + ToArray。
    // 增量 tick 时直接 upsert（只遍历 snapshot.Deltas，M << N），全量快照时 Clear + 批量填充。
    // BuildDeltaSnapshot 生产路径直接读此字典，避免内部 baselineDict 重建。
    // _lastSnapshot 仍保留用于 forceFullThisTick 判空；其 Deltas 在增量 tick 后为空数组（惰性），
    // 因为生产路径不再读 _lastSnapshot.Deltas（改读 _lastSnapshotDict）。
    private readonly Dictionary<ulong, EntityDelta> _lastSnapshotDict = new();
    // _lastSnapshotDict 对应的 ServerTick（即 _lastSnapshot.ServerTick），供 BuildDeltaSnapshotCore 使用。
    private long _lastSnapshotServerTick;

    // 增量快照广播降频间隔（tick 数）。每 N tick 才广播一次增量，保持输入/移动模拟 60Hz 不变。
    // 默认 3 → 20Hz 广播（MMORPG 工业标准），配合客户端 100ms 插值延迟保证平滑度。
    // 全量快照触发条件（_forceFullSnapshotNextTick / FullSnapshotIntervalTicks 到期 / 首次 tick）不受此限制，即时下发。
    //
    // 修复多客户端同步瓶颈（2 客户端慢、5 客户端几乎无法同步）：
    // 60Hz 全速广播时，每个有 delta 的 chunk 串行 await 跨进程 RPC（observer.OnChunkDiffAsync），
    // 客户端数 ↑ → 有 delta 的 chunk 数 ↑ → 串行 RPC 次数 ↑ → 单 tick 耗时 > 16.7ms → tick 堆积/跳过 → 同步停滞。
    // 降频到 20Hz 后 RPC 与序列化次数降 3 倍，单 tick 耗时回到 16.7ms 以内；心跳保护 6 tick = 300ms（20Hz 下 6 tick）
    // 仍远小于客户端 StaleEntityTimeout（30~60s），不会触发误清理。
    // 同时与 GatewaySyncDispatcher.NormalSnapshotHz=20 的设计意图对齐（原实现 ZoneShardGrain 从未读取该值）。
    //
    // 可配置属性（非 const）：生产环境默认 3（20Hz），单元测试可设为 1（60Hz）以验证每 tick 广播语义。
    public int SnapshotBroadcastIntervalTicks { get; set; } = 3;

    // 移动公式固定步长（秒），与 MovementFormula / MovementValidator 保持一致。

    // ===== 实体租约机制 =====
    // 方案5（plan.md §5）：缩短租约与孤儿检测间隔，加速残留/孤儿实体清理，减少 N 虚高。
    // 原值 90s/10s 允许 4 次续约失败，断线实体残留长达 90s 仍参与 _lastSnapshot 重建与 delta 生成，
    // 叠加根因 #1 的 GC 压力。网关每 20s 续约一次，30s 阈值允许 1 次续约失败（容错降低但可接受），
    // 孤儿检测 3s 一次，最长 ~30s 清理，显著缩短残留窗口。
    private static readonly TimeSpan EntityLeaseDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan OrphanCheckInterval = TimeSpan.FromSeconds(3);

    /// <summary>
    /// 会话订阅租约时长（2026-08）：边界分片"纯订阅会话"（无实体）的兜底过期。
    /// 网关每 20s 经 <c>RenewSessionLeaseAsync</c> 续约（5 分钟 ≈ 15 个续约周期，
    /// 容忍瞬时失败）；过期且本分片无实体的订阅由孤儿清理定时器驱逐。
    /// </summary>
    private static readonly TimeSpan SessionSubscriptionLease = TimeSpan.FromMinutes(5);
    // 修复 BUG：实体 Despawn 广播失败（无 fanout observer）时，孤儿清理会重试，但若 fanout
    // 订阅永久无法恢复，实体将永久残留。此常量定义最大重试次数（10 次 × 3 秒 = 30 秒，方案5 调整后），
    // 超过后强制从 _simulatedEntities 中移除实体，即使无法广播 Despawn delta。
    // 这是兜底机制，确保任何情况下实体都不会永久残留。
    private const int MaxFailedDespawnAttempts = 10;
    // 追踪实体 Despawn 广播失败的次数（entityId → 失败次数），由 UnregisterEntityAsync 和
    // CleanupOrphanEntitiesAsync 维护。超过 MaxFailedDespawnAttempts 后强制移除。
    private readonly Dictionary<ulong, int> _entityFailedDespawnAttempts = new();
    private IDisposable? _orphanCheckTimer;
    private DateTime _lastOrphanCheckUtc = DateTime.MinValue;

    // 诊断：前 5 次 BroadcastSnapshotAsync 调用无条件输出详情，定位 fanout 断点
    private int _broadcastDiagCount;

    // 诊断：前 5 次 TickAsync 调用无条件输出实体表状态，定位"实体未注册"问题
    private int _tickDiagCount;

    /// <summary>实体位置持久化间隔（tick 数）。300 tick ≈ 5 秒 @60Hz。</summary>
    private const long PersistIntervalTicks = 300;

    // P-F5：实体位置落库定时器周期（= PersistIntervalTicks @60Hz ≈ 5 秒），
    // 与 PersistIntervalTicks 语义对齐，但落库在独立定时器回调中执行，不阻塞 tick。
    private static readonly TimeSpan EntityPersistInterval = TimeSpan.FromSeconds(PersistIntervalTicks / 60.0);

    /// <summary>上次持久化时的 tick 计数。</summary>
    private long _lastPersistTick;

    // ── 兴趣区分级降频（spec 5.5.1.2）：可选注入，未注入时保持原有 chunk 聚合广播路径 ──
    private readonly ISyncInterestGradeStrategy? _interestGradeStrategy;
    // 每 (session, entity) 上次分级下发 tick，用于远档降频过滤。
    private readonly Dictionary<long, Dictionary<ulong, long>> _gradeLastSentTickBySession = new();

    public ZoneShardGrain(
        ILogger<ZoneShardGrain> logger,
        [PersistentState("zoneshard", "GameStore")] IPersistentState<ZoneShardState> zoneState,
        ISceneObjectPersistenceStore? sceneObjectPersistence = null,
        ISyncInterestGradeStrategy? interestGradeStrategy = null,
        ITickLoop? tickLoop = null,
        IPlanetGroundSource? planetGroundSource = null,
        IGrainFactory? grainFactory = null)
    {
        _logger = logger;
        _zoneState = zoneState;
        _sceneObjectPersistence = sceneObjectPersistence;
        _interestGradeStrategy = interestGradeStrategy;
        _planetGroundSource = planetGroundSource;
        // 取区域文档（GM 地形编辑覆盖层）用；测试装配不给时权威地面只按基础 DEM 采样。
        _grainFactory = grainFactory;
        // 阶段 3.4：外部注入优先；未注入时在激活时创建默认 Orleans 定时器实现（_ownsTickLoop=true）。
        _tickLoop = tickLoop;
        _ownsTickLoop = tickLoop == null;
        _simWorld = new SimWorld(new MovementValidator.Options
        {
            PositionEpsilon = MovementValidator.DefaultPositionEpsilon,
            HardSpeedCap = MovementValidator.DefaultHardSpeedCap,
            MaxSpeed = MovementFormula.DefaultMaxSpeed,
            TickDtSeconds = 1f / 60f,
            // 世界底限只作"客户端还没上报星球帧/没挂基场"时的兜底。一旦 SetPlanetLocalFrameAsync
            // 装上按实体地面采样器，权威 Z 每 tick 吸附到真实星球地面，不再依赖这个 0 地板
            // （2026-11-08 实测：地板 0 与地形 111m 的缺口跨不过信任门槛，是相机上下抖的根因）。
            WorldFloorZ = 0f,
        });
        // 按实体查它上报的 (regionId, 锚点) 重建星球地面映射；未上报的实体返回 NaN（跳过约束、走兜底）。
        _simWorld.Validator.EntityGroundHeightSampler = SampleEntityPlanetGround;
    }

    /// <summary>星球高度场来源（可空：没挂基场的部署保持原有兜底行为）。</summary>
    private readonly IPlanetGroundSource? _planetGroundSource;

    /// <summary>每实体客户端上报的星球局部帧（区域 + Flax 锚点）与它的地面来源。换区时整体替换。</summary>
    private readonly Dictionary<ulong, PlanetGroundBinding> _planetFrames = new();

    /// <summary>实体那份地面映射的组成：采样器 + 可换覆盖层的高度来源（两者生命周期一致，放一起免得多一张会漂的账）。</summary>
    private readonly struct PlanetGroundBinding
    {
        public readonly PlanetAnchorGroundSampler Sampler;
        public readonly PlanetGroundSourceHeightAdapter Adapter;

        public PlanetGroundBinding(PlanetAnchorGroundSampler sampler, PlanetGroundSourceHeightAdapter adapter)
        {
            Sampler = sampler;
            Adapter = adapter;
        }
    }

    /// <summary>每个区域当前的 GM 地形覆盖层（按区域号缓存，同一区的所有实体共用一份）。</summary>
    private readonly Dictionary<long, HeightOverlay> _regionOverlays = new();

    /// <summary>每个区域已经吃进覆盖层的文档修订：同修订不再重建（区域文档每提交一版才变一次）。</summary>
    private readonly Dictionary<long, int> _regionOverlayRevisions = new();

    /// <summary>取区域文档用的 Grain 工厂（测试装配可为空：那时跳过覆盖层，只采基础地面）。</summary>
    private readonly IGrainFactory? _grainFactory;

    /// <summary>
    /// 装实体局部帧：区域 + 锚点 + <b>含 GM 编辑覆盖层</b>的地面来源。
    /// <para>覆盖层每次都从 <see cref="IPcgRegionDocGrain"/> 取当前权威文档刷新一次——客户端按 5s
    /// 周期重发这条上报，所以 GM 提交后最迟一个周期内服务端的权威地面就会跟上新地形。
    /// 不刷新的后果很具体：编辑过的地形在服务端仍是旧高度，玩家会被 Correction 拽进新山体。</para>
    /// </summary>
    /// <inheritdoc />
    public async Task SetPlanetLocalFrameAsync(ulong entityId, long regionId, float anchorX, float anchorY, float anchorZ)
    {
        _logger.LogInformation("ZoneShard {ShardId}: SetPlanetLocalFrame 收到 entity={EntityId} region={Region} groundSource={HasSource}",
            this.GetPrimaryKeyLong(), entityId, regionId, _planetGroundSource is not null);
        if (_planetGroundSource is null)
        {
            _logger.LogDebug("ZoneShard {ShardId}: 未挂星球基场，忽略实体 {EntityId} 的局部帧上报", this.GetPrimaryKeyLong(), entityId);
            return;
        }

        // 先把覆盖层拉到最新，再装采样器：顺序反了会让这一轮仍按旧地面采样。
        await RefreshRegionOverlayAsync(regionId);

        var adapter = new PlanetGroundSourceHeightAdapter(_planetGroundSource, GetRegionOverlay(regionId));
        var frame = RegionFrame.Build(RegionKey.FromId(regionId), PlanetConstants.PlanetRadiusCm);
        var anchor = new PlanetVector3(anchorX, anchorY, anchorZ);
        _planetFrames[entityId] = new PlanetGroundBinding(new PlanetAnchorGroundSampler(frame, anchor, adapter), adapter);
        _logger.LogInformation(
            "ZoneShard {ShardId}: 实体 {EntityId} 星球局部帧已装 region={Region} anchor=({AX:F1},{AY:F1},{AZ:F1}) overlay={Overlay}",
            this.GetPrimaryKeyLong(), entityId, regionId, anchorX, anchorY, anchorZ,
            GetRegionOverlay(regionId) is { IsEmpty: false } ? "edited" : "empty");
    }

    /// <summary>该区域当前的覆盖层；没有编辑过返回 null（采样端等价于"没有增量"）。</summary>
    private HeightOverlay? GetRegionOverlay(long regionId)
        => _regionOverlays.TryGetValue(regionId, out var overlay) ? overlay : null;

    /// <summary>
    /// 把区域文档里的地形算子吃进覆盖层。
    /// <para>只做一件事、也只该做一件事：让服务端权威地面与客户端看到的近景地形同源。
    /// 文档没提交过、修订没变、解析失败都直接返回（保留上一版覆盖层而不是清空——
    /// 清空意味着"把玩家刚抬起来的地又按旧 DEM 判一次"，比旧数据更糟）。</para>
    /// </summary>
    private async Task RefreshRegionOverlayAsync(long regionId)
    {
        if (_grainFactory is null || regionId == 0)
            return;

        try
        {
            var snapshot = await _grainFactory.GetGrain<IPcgRegionDocGrain>(regionId).GetCurrentAsync();

            if (snapshot is null || !snapshot.HasDocument || snapshot.Revision <= 0)
                return;

            if (_regionOverlayRevisions.TryGetValue(regionId, out int known) && known == snapshot.Revision)
                return;

            if (!PcgRegionDocJson.TryParse(snapshot.Document, out var doc, out string parseError))
            {
                _logger.LogWarning("ZoneShard {ShardId}: 区域 {Region} 地形覆盖层解析失败，保留上一版：{Error}",
                    this.GetPrimaryKeyLong(), regionId, parseError);
                return;
            }

            if (!_regionOverlays.TryGetValue(regionId, out var overlay))
            {
                overlay = new HeightOverlay(RegionKey.FromId(regionId), PlanetConstants.PlanetRadiusCm);
                _regionOverlays[regionId] = overlay;
            }

            // HeightOverlay 内部是"建新快照 + 原子换指针"，采样侧的 PlanetTerrain 持有的是同一个实例。
            overlay.Update(doc.Terrain);
            _regionOverlayRevisions[regionId] = snapshot.Revision;

            // 本区已有采样器也换上新覆盖层（同一实例更新即可，这里只是覆盖"先有采样器、后有覆盖层"的顺序）。
            foreach (var pair in _planetFrames)
            {
                if (pair.Value.Sampler.Frame.Key.ToId() == regionId)
                    pair.Value.Adapter.Overlay = overlay;
            }

            _logger.LogInformation(
                "ZoneShard {ShardId}: 区域 {Region} 地形覆盖层已更新 rev={Revision} ops={Ops}（权威地面跟随 GM 编辑）",
                this.GetPrimaryKeyLong(), regionId, snapshot.Revision, doc.Terrain?.Ops?.Length ?? 0);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ZoneShard {ShardId}: 取区域 {Region} 地形覆盖层失败（本轮仍用上一版）",
                this.GetPrimaryKeyLong(), regionId);
        }
    }

    /// <summary>权威地面采样：按实体查帧；没上报或取不到高程返回 NaN（调用方跳过约束）。</summary>
    private float SampleEntityPlanetGround(ulong entityId, float ecsX, float ecsY)
    {
        if (!_planetFrames.TryGetValue(entityId, out var binding)) return float.NaN;
        return binding.Sampler.TryGroundEcsZ(ecsX, ecsY, out double z) ? (float)z : float.NaN;
    }

    public override async Task OnActivateAsync(CancellationToken cancellationToken)
    {
        _logger.LogWarning(
            "ZoneShard {ShardId}: OnActivateAsync 被调用，当前 SessionCount={SessionCount}, ChunkCount={ChunkCount}",
            this.GetPrimaryKeyLong(), _aoi.SessionCount, _aoi.ChunkCount);

        // 从 Orleans Storage 恢复实体位置状态（Grain 空闲回收/Silo 重启后不丢失位置）。
        try
        {
            await _zoneState.ReadStateAsync();
            var state = _zoneState.State;
            if (state?.Entities is { Count: > 0 })
            {
                foreach (var kv in state.Entities)
                {
                    var es = kv.Value;
                    // 阶段 1.4：恢复时把权威移动状态注册进 SimWorld（位置/速度/朝向/接地）。
                    _simWorld.AddOrUpdateEntity(kv.Key, es.X, es.Y, es.Z, es.MaxSpeed);
                    var restoredWorldEntity = _simWorld.GetEntity(kv.Key);
                    if (restoredWorldEntity is not null)
                    {
                        restoredWorldEntity.Vz = es.Vz;
                        restoredWorldEntity.Yaw = es.Yaw;
                        restoredWorldEntity.IsGrounded = es.IsGrounded;
                        restoredWorldEntity.JumpCount = es.JumpCount;
                        restoredWorldEntity.PrevX = es.X;
                        restoredWorldEntity.PrevY = es.Y;
                        restoredWorldEntity.PrevZ = es.Z;
                        restoredWorldEntity.PrevVz = es.Vz;
                    }

                    _simulatedEntities[kv.Key] = new SimulatedEntity
                    {
                        X = es.X,
                        Y = es.Y,
                        Z = es.Z,
                        Vz = es.Vz,
                        Yaw = es.Yaw,
                        MaxSpeed = es.MaxSpeed,
                        IsGrounded = es.IsGrounded,
                        JumpCount = es.JumpCount,
                        LastSyncTick = es.LastSyncTick,
                        Hp = es.Hp,
                        MaxHp = es.MaxHp,
                        Mana = es.Mana,
                        MaxMana = es.MaxMana,
                        Level = es.Level,
                        Exp = es.Exp,
                        Stamina = es.Stamina,
                        MaxStamina = es.MaxStamina,
                        PendingInputs = new List<InputPacket>(),
                        // 租约设为已过期，等待网关续约；若网关已下线则孤儿清理会移除。
                        LeaseExpiry = DateTime.UtcNow + EntityLeaseDuration,

                        // 修复（Grain 空闲回收后角色回到起点 — 根因修复）：
                        // 持久化状态（SimulatedEntityState）不包含 ReportedEndX/Y/Z、LastProcessedClientTick
                        // 等瞬态字段。恢复后这些字段为默认值 0，导致：
                        // 1) ReportedEndX/Y/Z=0：首输入对齐时位置对齐到 (0,0,0) → 角色回起点
                        // 2) LastProcessedClientTick=0：客户端首个输入的 ClientTick（时间戳，很大）> 0+1 → 误触发输入间隙检测
                        //
                        // 修复：用持久化的权威位置填充这些瞬态字段，确保恢复后位置自洽。
                        // 权威 Prev/LastInputValidatedTick/RTT 等由 SimWorld 持有（恢复时已回填）。
                        ReportedEndX = es.X,
                        ReportedEndY = es.Y,
                        ReportedEndZ = es.Z,
                        PrevIsGrounded = es.IsGrounded,
                        // LastUpdateBroadcastTick 设为当前 tick，避免恢复后立即触发心跳（虽触发也无害）。
                        LastUpdateBroadcastTick = state.TickCount,
                        LastAttributeHeartbeatTick = state.TickCount,
                    };
                }
                _tickCount = state.TickCount;
                _lastPersistTick = state.TickCount;
                _logger.LogInformation(
                    "ZoneShard {ShardId}: 从持久化状态恢复 {Count} 个实体，TickCount={Tick}，LastPersisted={Time}",
                    this.GetPrimaryKeyLong(), state.Entities.Count, state.TickCount, state.LastPersistedUtc);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ZoneShard {ShardId}: 恢复持久化状态失败，将以空状态启动。", this.GetPrimaryKeyLong());
        }

        // 修复（HP 双源 / 陈旧 HP 复活）：持久化的 RPG 属性（HP/Level 等）可能相对 CharacterGrain
        // 权威值已过时，空闲回收后按旧快照恢复会导致陈旧 HP 复活。激活时对每个恢复实体
        // fire-and-forget 向 CharacterGrain 重新拉取权威属性，立即纠正；失败则保留持久化兜底值（与旧行为一致），不阻塞激活。
        foreach (var entityId in _simulatedEntities.Keys.ToList())
        {
            _ = RefreshAttributesFromAuthorityAsync(entityId);
        }

        // 阶段 3.4：tick 循环经 ITickLoop 抽象驱动——生产 = Orleans 定时器（异常隔离在循环层），
        // 测试可注入手动驱动 fake 以精确控制 tick 时机。
        _tickLoop ??= new OrleansTimerTickLoop(
            (callback, state, dueTime, period) => RegisterTimer(callback, state, dueTime, period),
            _logger,
            this.GetPrimaryKeyLong().ToString());
        _tickLoop.Start(async serverTime => await TickAsync(serverTime), _tickInterval);

        // P-F5：实体位置落库从 TickAsync 内移出到独立定时器。
        // 原实现在 TickAsync 内 await PersistEntityStateAsync（Orleans Storage/Redis 写入），
        // 每 300 tick（≈5 秒）阻塞一次 60Hz 模拟 turn 数十~数百毫秒，是客户端周期性卡顿、
        // tick 堆积与预测回弹的重要根因。独立定时器回调与 tick 同为 turn-based 串行，
        // PersistEntityStateAsync 在首个 await 前已完成状态拷贝，无并发风险；
        // OnDeactivateAsync 仍保留停用前最终落盘，不丢状态。
        _entityPersistTimer = RegisterTimer(
            async _ =>
            {
                if (_simulatedEntities.Count == 0) return;
                try
                {
                    await PersistEntityStateAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "ZoneShard {ShardId}: 定期实体位置持久化失败（不影响主流程）。",
                        this.GetPrimaryKeyLong());
                }
            },
            null,
            EntityPersistInterval,
            EntityPersistInterval);

        // 实体租约检测定时器：每 10 秒扫描清理孤儿实体（网关崩溃/断线未清理的残留实体）。
        // 这是兜底机制，确保任何情况下孤儿实体都不会永久残留。
        _orphanCheckTimer = RegisterTimer(
            async _ =>
            {
                try
                {
                    await CleanupOrphanEntitiesAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "ZoneShard {ShardId}: 孤儿实体检测定时器异常。", this.GetPrimaryKeyLong());
                }
            },
            null,
            OrphanCheckInterval,
            OrphanCheckInterval);

        // Task C.5.4：激活时从持久化层加载场景对象状态。
        if (_sceneObjectPersistence is not null)
        {
            try
            {
                var shardKey = this.GetPrimaryKeyLong();
                var loaded = await _sceneObjectPersistence.LoadWorldStateAsync(shardKey);
                if (loaded is not null)
                {
                    foreach (var kv in loaded)
                    {
                        _sceneObjectStates[kv.Key] = kv.Value;
                    }
                    _logger.LogInformation(
                        "ZoneShard {ShardId}: 从持久化层加载 {Count} 个场景对象状态。",
                        shardKey, _sceneObjectStates.Count);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "ZoneShard {ShardId}: 加载场景对象状态失败，将以空状态启动。",
                    this.GetPrimaryKeyLong());
            }

            // Task C.5.5：定时落盘（30s）
            _sceneObjectSaveTimer = RegisterTimer(
                async _ =>
                {
                    try
                    {
                        await SaveSceneObjectStatesAsync();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex,
                            "ZoneShard {ShardId}: 定时落盘场景对象状态异常。",
                            this.GetPrimaryKeyLong());
                    }
                },
                null,
                SceneObjectSaveInterval,
                SceneObjectSaveInterval);
        }

        await base.OnActivateAsync(cancellationToken);
    }

    public override async Task OnDeactivateAsync(DeactivationReason reason, CancellationToken cancellationToken)
    {
        // 阶段 3.4：停止 tick 循环（幂等；注入的循环由外部管理，仅在自建时释放）。
        _tickLoop?.Stop();
        if (_ownsTickLoop)
        {
            _tickLoop = null;
        }

        // P-F5：停用独立落库定时器（下方仍有最终落盘）。
        _entityPersistTimer?.Dispose();
        _entityPersistTimer = null;

        _orphanCheckTimer?.Dispose();
        _orphanCheckTimer = null;

        // Task C.5.5：停用前落盘一次，保证状态不丢失
        _sceneObjectSaveTimer?.Dispose();
        _sceneObjectSaveTimer = null;

        if (_sceneObjectPersistence is not null && _sceneObjectStates.Count > 0)
        {
            try
            {
                await SaveSceneObjectStatesAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "ZoneShard {ShardId}: 停用前落盘场景对象状态失败。",
                    this.GetPrimaryKeyLong());
            }
        }

        // 实体位置最终持久化：确保 Grain 回收前状态不丢失。
        try
        {
            await PersistEntityStateAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "ZoneShard {ShardId}: 停用前实体位置持久化失败。",
                this.GetPrimaryKeyLong());
        }

        await base.OnDeactivateAsync(reason, cancellationToken);
    }

    /// <summary>
    /// Task C.5.5：批量落盘当前所有场景对象状态到持久化层。
    /// </summary>
    private async Task SaveSceneObjectStatesAsync()
    {
        if (_sceneObjectPersistence is null || _sceneObjectStates.Count == 0) return;

        var shardKey = this.GetPrimaryKeyLong();
        await _sceneObjectPersistence.SaveWorldStateAsync(shardKey, _sceneObjectStates.Values.ToList());
    }

    /// <summary>
    /// 将当前 _simulatedEntities 快照写入 Orleans Storage。
    /// 由 TickAsync 定期调用（每 300 tick ≈ 5 秒）和 OnDeactivateAsync 最终调用。
    /// </summary>
    private async Task PersistEntityStateAsync()
    {
        var state = _zoneState.State ??= new ZoneShardState();
        state.Entities.Clear();
        foreach (var kv in _simulatedEntities)
        {
            var e = kv.Value;
            state.Entities[kv.Key] = new SimulatedEntityState
            {
                X = e.X, Y = e.Y, Z = e.Z,
                Vz = e.Vz, Yaw = e.Yaw, MaxSpeed = e.MaxSpeed,
                IsGrounded = e.IsGrounded, JumpCount = e.JumpCount,
                LastSyncTick = e.LastSyncTick,
                Hp = e.Hp, MaxHp = e.MaxHp,
                Mana = e.Mana, MaxMana = e.MaxMana,
                Level = e.Level, Exp = e.Exp,
                Stamina = e.Stamina, MaxStamina = e.MaxStamina,
            };
        }
        state.TickCount = _tickCount;
        state.LastPersistedUtc = DateTime.UtcNow;
        _lastPersistTick = _tickCount;

        await _zoneState.WriteStateAsync();
    }

    /// <inheritdoc />
    public Task<int> SubscribeSessionAsync(long sessionId, ulong[] mortonKeys)
    {
        var added = mortonKeys is null || mortonKeys.Length == 0
            ? 0
            : _aoi.Subscribe(sessionId, mortonKeys);
        _logger.LogInformation(
            "ZoneShard {ShardId}: SubscribeSessionAsync sessionId={SessionId}, added={Added}, SessionCount={SessionCount}, ChunkCount={ChunkCount}",
            this.GetPrimaryKeyLong(), sessionId, added, _aoi.SessionCount, _aoi.ChunkCount);
        return Task.FromResult(added);
    }

    /// <inheritdoc />
    public Task<int> UnsubscribeSessionAsync(long sessionId, ulong[] mortonKeys)
    {
        var removed = mortonKeys is null || mortonKeys.Length == 0
            ? 0
            : _aoi.Unsubscribe(sessionId, mortonKeys);
        _logger.LogInformation(
            "ZoneShard {ShardId}: UnsubscribeSessionAsync sessionId={SessionId}, removed={Removed}, SessionCount={SessionCount}, ChunkCount={ChunkCount}",
            this.GetPrimaryKeyLong(), sessionId, removed, _aoi.SessionCount, _aoi.ChunkCount);
        return Task.FromResult(removed);
    }

    /// <inheritdoc />
    public Task<int> UpdateSessionPositionAsync(long sessionId, float x, float y, float z)
    {
        // 位置更新即活跃信号：刷新会话订阅租约（视口变更引发的 Subscribe/Unsubscribe 也会刷新，
        // 但静止玩家视口不变时不产生订阅增减，此处兜底）。
        _aoi.TouchSession(sessionId);

        // Flax Y-up（X=左右, Y=上下, Z=前后）→ ECS Z-up（X=左右, Y=前后, Z=上下）：Y/Z 互换。
        // 与 BroadcastSnapshotAsync 中 WorldCoord.ToChunkMortonKey(t.X, t.Z, t.Y) 的坐标系转换一致。

        // 零分配优化：复用 grain 级 buffer，消除每次调用创建 185,193 条目 HashSet（~3-4MB）的分配。
        // Orleans grain 单线程模型保证 _aoiViewBuffer 不会被并发访问。
        var ecsX = x;
        var ecsY = z; // Flax Z → ECS Y
        var ecsZ = y; // Flax Y → ECS Z

        // 记录客户端上报的权威位置（2026-11-15）。
        // 背景：本方法原本只用于刷新 AOI，服务端实体位置另由独立模拟推进。两套位置一旦漂开，
        // "离线位置"（从实体位置归档）就与玩家真正站立的位置不符 —— 实测退出点 ECS(34.8,149.0,8.2)，
        // 而服务端实体当时在 (12.8,112.8,10.2)，下次登录就落回 40 m 前。
        // 这里**不改模拟状态**（那需要 SetPosition，会重置垂直速度打断跳跃），
        // 只把上报值记下来，供落库时优先采用。
        ulong selfEntityId = unchecked((ulong)sessionId);
        if (_simulatedEntities.ContainsKey(selfEntityId))
        {
            _lastClientEcs[selfEntityId] = (ecsX, ecsY, ecsZ);
        }

        var chunkCoord = WorldCoord.ToChunk(ecsX, ecsY, ecsZ);
        WorldChunkAoi.FillChunksInView(_aoiViewBuffer, chunkCoord.X, chunkCoord.Y, chunkCoord.Z, SessionAoiRadiusChunks);

        var oldView = _aoi.GetSubscriptions(sessionId);

        // 复用 buffer 收集差异，避免每次分配新 List
        _aoiToAddBuffer.Clear();
        _aoiToRemoveBuffer.Clear();

        foreach (var key in _aoiViewBuffer)
        {
            if (!oldView.Contains(key))
                _aoiToAddBuffer.Add(key);
        }
        foreach (var key in oldView)
        {
            if (!_aoiViewBuffer.Contains(key))
                _aoiToRemoveBuffer.Add(key);
        }

        var added = _aoiToAddBuffer.Count > 0 ? _aoi.Subscribe(sessionId, _aoiToAddBuffer.ToArray()) : 0;
        var removed = _aoiToRemoveBuffer.Count > 0 ? _aoi.Unsubscribe(sessionId, _aoiToRemoveBuffer.ToArray()) : 0;

        _logger.LogInformation(
            "ZoneShard {ShardId}: UpdateSessionPositionAsync sessionId={SessionId}, pos=({X:F1},{Y:F1},{Z:F1}), added={Added}, removed={Removed}, SessionCount={SessionCount}, ChunkCount={ChunkCount}",
            this.GetPrimaryKeyLong(), sessionId, x, y, z, added, removed, _aoi.SessionCount, _aoi.ChunkCount);

        return Task.FromResult(added + removed);
    }

    /// <inheritdoc />
    public Task<int> RemoveSessionAsync(long sessionId)
    {
        // 阶段 3.4 降噪：Despawn 丢失 BUG 已修复，RemoveSession 调用前的订阅者列表改 Debug 级
        //（保留内容用于排查，不再污染 Warning 通道）。
        var subscribersBeforeRemove = _aoi.GetAllSubscribers();
        var removed = _aoi.RemoveSession(sessionId);
        // 清理该 session 的下行节流追踪记录（session 已断开，其"最近下行发送 tick"追踪不再需要）。
        _gradeLastSentTickBySession.Remove(sessionId);
        _logger.LogDebug(
            "ZoneShard {ShardId}: [RemoveSession诊断] sessionId={SessionId}, removed={Removed}, " +
            "SessionCount={SessionCount}, ChunkCount={ChunkCount}, " +
            "SubscribersBeforeRemove=[{Before}], SubscribersAfterRemove=[{After}]",
            this.GetPrimaryKeyLong(), sessionId, removed, _aoi.SessionCount, _aoi.ChunkCount,
            string.Join(",", subscribersBeforeRemove), string.Join(",", _aoi.GetAllSubscribers()));
        return Task.FromResult(removed);
    }

    /// <inheritdoc />
    public async Task<FanOutResult[]> BroadcastChunkDiffsAsync(WorldChunkDiffPacket[] diffs)
    {
        if (diffs is null || diffs.Length == 0)
            return Array.Empty<FanOutResult>();

        var targets = new (ulong, int)[diffs.Length];
        for (int i = 0; i < diffs.Length; i++)
        {
            targets[i] = (diffs[i].ChunkMortonKey, i);
        }
        var fanout = _aoi.FanOut(targets);

        // 构造 session → diff 下标的返回值（旧调用方仍可按此自行广播）。
        var result = new FanOutResult[fanout.Count];
        int idx = 0;
        foreach (var kv in fanout)
        {
            result[idx++] = new FanOutResult(kv.Key, kv.Value.ToArray());
        }

        // P6-b：把每个 diff 连同受众列表推给所有已注册 gateway 观察者。
        if (_fanoutObservers.Count > 0)
        {
            await NotifyFanoutObserversAsync(diffs).ConfigureAwait(false);
        }

        return result;
    }

    /// <inheritdoc />
    public Task<long[]> GetSubscribersAsync(ulong mortonKey)
    {
        var subs = _aoi.GetSubscribers(mortonKey);
        return Task.FromResult(subs.ToArray());
    }

    /// <inheritdoc />
    public Task<(int SessionCount, int ChunkCount)> GetStatsAsync()
        => Task.FromResult((_aoi.SessionCount, _aoi.ChunkCount));

    /// <inheritdoc />
    public Task<ZoneShardLoadMetrics> GetLoadMetricsAsync()
    {
        var metrics = new ZoneShardLoadMetrics
        {
            EntityCount = _simulatedEntities.Count,
            SessionCount = _aoi.SessionCount,
            ChunkCount = _aoi.ChunkCount,
            LastTickDurationMs = Interlocked.Read(ref _lastTickDurationMs),
            PendingInputsCount = _simWorld.PendingInputCount,
            TickCount = _tickCount,
        };
        return Task.FromResult(metrics);
    }

    /// <inheritdoc />
    public Task SubscribeFanoutAsync(Guid subscriptionId, IZoneShardFanoutObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        var isNewObserver = !_fanoutObservers.ContainsKey(subscriptionId);
        _fanoutObservers[subscriptionId] = observer;
        _observerSnapshot = null; // Task 12：失效 observer 快照缓存

        // 修复 visibility BUG（核心根因）：新 Gateway 订阅 fanout 时，必须触发全量快照广播。
        // 场景：Gateway-2 在 Player A 进入后才订阅 fanout，此时 _forceFullSnapshotNextTick 已被
        // Player A 的 RegisterEntityAsync 消耗（或即将被消耗）。若无此修复，下一次 tick 产生的
        // 增量快照不包含静止实体（Player A 未移动），Gateway-2 永远收不到 Player A 的 Spawn/Update，
        // 导致 Gateway-2 上的玩家看不到 Player A。
        // 修复：新 observer 加入时强制下一次 tick 广播全量快照，确保该 observer 收到所有已存在实体
        // 的完整状态（BaselineTick=0，客户端可直接应用）。
        if (isNewObserver && _simulatedEntities.Count > 0)
        {
            _forceFullSnapshotNextTick = true;

            // 修复（即时推送）：不等待下一次 tick，立即向新 observer 推送当前所有实体的全量 Spawn。
            // 根因：_forceFullSnapshotNextTick 仅在下一次 TickAsync 时生效（最多 1/60 秒后），
            // 但若 TickAsync 的 BroadcastSnapshotAsync 因 _broadcastInProgress 竞态被跳过，
            // 或 observer 引用在 Orleans 回调链路中失效，新 observer 可能永远收不到首帧快照。
            // 即时推送绕过 tick 周期，确保新 observer 订阅后立即收到完整状态。
            _ = PushImmediateFullSnapshotToObserver(observer, subscriptionId);
        }

        _logger.LogInformation(
            "ZoneShard {ShardId}: fanout 订阅成功。SubscriptionId={SubscriptionId}, 当前订阅者数={Count}, IsNew={IsNew}",
            this.GetPrimaryKeyLong(), subscriptionId, _fanoutObservers.Count, isNewObserver);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 立即向新订阅的 observer 推送当前所有实体的全量 Spawn delta。
    /// 绕过 TickAsync 周期，确保新 observer 订阅后立即收到完整世界状态。
    /// 失败时仅记录日志，不影响主流程（下一次 tick 的 _forceFullSnapshotNextTick 仍会重试）。
    /// </summary>
    private async Task PushImmediateFullSnapshotToObserver(IZoneShardFanoutObserver observer, Guid subscriptionId)
    {
        try
        {
            if (_simulatedEntities.Count == 0) return;

            var allSubscribers = _aoi.GetAllSubscribers();
            if (allSubscribers.Count == 0) return;

            var deltas = new List<EntityDelta>(_simulatedEntities.Count);
            foreach (var kv in _simulatedEntities)
            {
                var e = kv.Value;
                deltas.Add(new EntityDelta
                {
                    EntityId = kv.Key,
                    Kind = EntityDeltaKind.Spawn,
                    Identity = new NetworkIdentityAuthComponent
                    {
                        NetworkId = kv.Key,
                        EntityType = EntityTypePlayer,
                        OwnerId = kv.Key,
                        Nickname = e.Nickname,
                        Title = e.Title,
                    },
                    Transform = new AuthTransformComponent
                    {
                        X = e.X,
                        Y = e.Z,   // ECS Z → Flax Y
                        Z = e.Y,   // ECS Y → Flax Z
                        Pitch = 0f,
                        Yaw = e.Yaw,
                        Roll = 0f,
                    },
                    // 新 observer 的首帧就是它唯一的补全通道：不带属性会一直空血条（心跳已取消）。
                    State = BuildAttributeSnapshot(e),
                });
            }

            var diff = new WorldChunkDiffPacket
            {
                ChunkMortonKey = 0,
                DiffSeqStart = _tickCount,
                DiffSeqEnd = _tickCount,
                Payload = MemoryPack.MemoryPackSerializer.Serialize(deltas.ToArray()),
                PayloadType = WorldChunkDiffPayloadType.EntityDelta,
            };

            await observer.OnChunkDiffAsync(diff, allSubscribers).ConfigureAwait(false);

            _logger.LogInformation(
                "ZoneShard {ShardId}: 即时全量快照已推送到新 observer。SubscriptionId={SubscriptionId}, EntityCount={EntityCount}, SubscriberCount={SubscriberCount}",
                this.GetPrimaryKeyLong(), subscriptionId, deltas.Count, allSubscribers.Count);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "ZoneShard {ShardId}: 即时全量快照推送到新 observer 失败（下一次 tick 将重试）。SubscriptionId={SubscriptionId}",
                this.GetPrimaryKeyLong(), subscriptionId);
        }
    }

    /// <inheritdoc />
    public Task UnsubscribeFanoutAsync(Guid subscriptionId)
    {
        _fanoutObservers.Remove(subscriptionId);
        _observerSnapshot = null; // Task 12：失效 observer 快照缓存
        _logger.LogInformation(
            "ZoneShard {ShardId}: fanout 取消订阅。SubscriptionId={SubscriptionId}, 当前订阅者数={Count}",
            this.GetPrimaryKeyLong(), subscriptionId, _fanoutObservers.Count);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Task 12：获取 observer 快照（惰性创建并缓存，订阅/退订时失效）。
    /// 替代每次广播都 _fanoutObservers.ToArray() 的热路径分配。
    /// </summary>
    private KeyValuePair<Guid, IZoneShardFanoutObserver>[] GetObserversSnapshot()
    {
        var snapshot = _observerSnapshot;
        if (snapshot is not null) return snapshot;
        snapshot = _fanoutObservers.ToArray();
        _observerSnapshot = snapshot;
        return snapshot;
    }

    // ── P-F1：fanout 批量推送基础设施 ────────────────────────────────

    /// <summary>
    /// P-F1：把 AOI 受众集合拷贝为独立 long[]。
    /// 原因：_aoi.GetSubscribers 返回的是内部 HashSet 视图（后续可能被订阅变更修改），
    /// _singleInputAckSessionArray 是复用数组（后续会被覆写）；批量条目需持有不可变快照
    /// 才能安全跨进程序列化传输。
    /// </summary>
    private static long[] CopySessionIds(IReadOnlyCollection<long> sessionIds)
    {
        var copy = new long[sessionIds.Count];
        var i = 0;
        foreach (var s in sessionIds)
            copy[i++] = s;
        return copy;
    }

    /// <summary>
    /// P-F1：向批量缓冲追加一条 (diff, 受众) 条目；受众为空时直接丢弃。
    /// </summary>
    private void EnqueueFanoutDiff(WorldChunkDiffPacket diff, IReadOnlyCollection<long> sessionIds)
    {
        if (sessionIds.Count == 0) return;
        _fanoutBatchBuffer.Add(new FanoutBatchItem
        {
            Diff = diff,
            SessionIds = CopySessionIds(sessionIds),
        });
    }

    /// <summary>
    /// P-F1：把累积的批量条目一次性推给所有 fanout observer，然后清空缓冲。
    /// 每个 observer 仅一条跨进程消息（OnChunkDiffBatchAsync）；单个 observer 异常不影响其他 observer。
    /// 快照在首个 await 前完成（ToArray + Clear），后续 tick 交错不会污染本批数据。
    /// </summary>
    private async Task FlushFanoutBatchAsync()
    {
        if (_fanoutBatchBuffer.Count == 0) return;

        // TODO(方案1): 需异步生命周期安全评估。
        // 此处 ToArray 后异步遍历发给 observers（跨进程 RPC），items 在多个 await 间被持有。
        // 若改用 ArrayPool<FanoutBatchItem>.Shared.Rent，需确保所有 observer RPC 完成后才能 Return，
        // 但当前 foreach 逐 observer await 且单 observer 异常不影响其他 observer，Return 时机难保证。
        // 保持 ToArray（每广播 tick 1 次小数组分配，FanoutBatchItem 含 diff 引用 + long[]，开销有限）。
        var items = _fanoutBatchBuffer.ToArray();
        _fanoutBatchBuffer.Clear();

        var observers = GetObserversSnapshot();
        foreach (var (subscriptionId, observer) in observers)
        {
            try
            {
                await observer.OnChunkDiffBatchAsync(items).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(
                    ex,
                    "ZoneShard {ShardId}: 批量 fanout 推送到观察者 {SubscriptionId} 失败（已吞；不影响其他观察者）。",
                    this.GetPrimaryKeyLong(), subscriptionId);
            }
        }
    }

    /// <summary>
    /// 对本批 diff 逐条计算订阅者，累积到 fanout 批量缓冲后一次性推给所有观察者（P-F1）；
    /// 单个观察者异常不会影响其他观察者或主流程（与 <c>IMUserGrain.NotifyGatewayObserversAsync</c> 一致）。
    /// </summary>
    private async Task NotifyFanoutObserversAsync(WorldChunkDiffPacket[] diffs)
    {
        // 先按 mortonKey 查订阅者，避免在 observer 循环中重复查询。
        for (int i = 0; i < diffs.Length; i++)
        {
            var diff = diffs[i];
            var subs = _aoi.GetSubscribers(diff.ChunkMortonKey);
            if (subs.Count == 0) continue;
            EnqueueFanoutDiff(diff, subs);
        }

        await FlushFanoutBatchAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> TickAsync(double tickTime)
    {
        // Task 19：记录 tick 开始时间戳，用于测量执行耗时
        var tickStartTimestamp = Stopwatch.GetTimestamp();

        var processedEntityCount = 0;
        // Task 10.2：复用字段级缓冲，避免每次 tick 分配 List
        var deltas = _deltaBuffer; deltas.Clear();
        var corrections = _correctionBuffer; corrections.Clear();
        var inputAcks = _inputAckBuffer; inputAcks.Clear();

        // 修复：在实体循环前判定本 tick 是否为全量快照。
        // 原实现仅在循环后判定（L761），导致周期性全量快照（每 60 tick）时
        // 实体循环的 includeInSnapshot 仍只检查 _forceFullSnapshotNextTick（为 false），
        // 静止实体（heartbeat 未到期）不被纳入快照 → "全量快照"实际不完整，
        // 客户端周期性刷新时丢失静止角色。
        bool forceFullThisTick = _lastSnapshot == null
            || (_tickCount - _lastFullSnapshotTick) >= FullSnapshotIntervalTicks
            || _forceFullSnapshotNextTick;

        // 全量快照的 Spawn 语义区分（修复根因 B：周期全量 Spawn 与生命周期 Spawn 叠加导致重复下发）：
        //   - 首次全量（_lastSnapshot == null）或显式强制全量（_forceFullSnapshotNextTick，新实体注册/新 observer 订阅触发）
        //     时携带 Spawn Kind —— 新实体或新观察者的 Spawn 自愈依赖此语义；
        //   - 纯周期全量（仅"距上次全量 ≥ FullSnapshotIntervalTicks"）使用 Update Kind —— 不再携带 Spawn，
        //     避免与 RegisterEntityAsync 的 BroadcastEntityLifecycleAsync(Spawn) 叠加产生重复 Spawn。
        // 注意：forceFullThisTick 仍保留上述三个条件（周期全量依旧是"全量快照"，实体纳入范围不变），
        // 仅 Kind 的判定更细分为 isFullSpawnTrigger，周期性全量因此恢复为 Update Kind 下发。
        bool isFullSpawnTrigger = _lastSnapshot == null || _forceFullSnapshotNextTick;

        // 增量广播降频：非广播 tick 跳过 delta 收集，避免心跳计数器（LastUpdateBroadcastTick）
        // 在非广播 tick 更新导致心跳周期与广播周期错位（静止实体心跳 delta 落入非广播 tick 被丢弃，
        // 退化为仅靠每秒全量快照下发，重新引入"静止实体状态机 Active→Idle、移动恢复时加速追赶"问题）。
        // 输入处理/移动模拟仍每 tick 执行，仅 delta 收集与广播按 20Hz 节奏。
        bool broadcastDueThisTick = forceFullThisTick || (_tickCount % SnapshotBroadcastIntervalTicks) == 0;

        // 阶段 1.4：模拟心脏委托 SimWorld — 输入回放/间隙吸附/校验/修正/速度与移动模式派生
        // 全部在 _simWorld.Step 内完成（与 UE5 DS 共用同一驱动）。广播逻辑保留在本 tick 循环。
        var stepResults = _simWorld.Step(_tickCount);

        // entityId → step 结果查找表（广播循环用 StartPosition/StartYaw 做变化检测）。
        Dictionary<ulong, SimWorld.StepResult> stepResultsByEntity = new(stepResults.Count);
        foreach (var step in stepResults)
        {
            stepResultsByEntity[step.EntityId] = step;
        }

        // 同步 SimWorld 权威结果到 grain 实体镜像，并收集修正/InputAck/输入计数。
        foreach (var step in stepResults)
        {
            var entityId = step.EntityId;
            if (!_simulatedEntities.TryGetValue(entityId, out var simEntity))
            {
                continue;
            }

            var worldEntity = _simWorld.GetEntity(entityId);
            if (worldEntity is null)
            {
                continue;
            }

            simEntity.X = worldEntity.X;
            simEntity.Y = worldEntity.Y;
            simEntity.Z = worldEntity.Z;
            simEntity.Vz = worldEntity.Vz;
            simEntity.Yaw = worldEntity.Yaw;
            simEntity.IsGrounded = worldEntity.IsGrounded;
            simEntity.JumpCount = worldEntity.JumpCount;
            simEntity.MovementMode = worldEntity.MovementMode;
            simEntity.VelocityXZ_X = worldEntity.VelocityXZ_X;
            simEntity.VelocityXZ_Y = worldEntity.VelocityXZ_Y;
            simEntity.LastSyncTick = worldEntity.LastSyncTick;
            simEntity.LastProcessedClientTick = worldEntity.LastProcessedClientTick;
            simEntity.HadInputThisTick = step.HadInput;
            _simulatedEntities[entityId] = simEntity;

            if (step.Correction is not null)
            {
                corrections.Add(step.Correction);
                _correctionsIssued++;
                // 阶段 6.3：服务端 Correction 率（按 reason 维度，灰度放量「修正率优于基线」的数据源）。
                SyncMetrics.Corrections.Add(1,
                    new KeyValuePair<string, object?>("reason", step.Correction.Reason.ToString()));
                RecordCorrectionAndCheckStorm(entityId);
            }

            if (step.HadInput)
            {
                _inputAckBuffer.Add((entityId, step.LastProcessedClientTick));
                _processedInputs += Math.Max(1, worldEntity.LastStepReplayedInputCount);
                processedEntityCount++;
            }
        }

        foreach (var kv in _simulatedEntities)
        {
            var entityId = kv.Key;
            var entity = kv.Value;

            // 失效点 #2 修复：静止实体（无输入）不 continue 跳过。
            // 改为：有输入时跑权威校验+移动；无输入时仍产当前位置的 Update delta，
            // 保证其他客户端能持续看到该实体（否则其他玩家看不到静止角色）。
            // 权威位置/速度/移动模式由 SimWorld 产出并已同步到 entity（上方 sync 循环）。
            // 变化检测基准 = SimWorld 记录的本 tick 起始位置/朝向（Step 前的权威状态）。
            var step = stepResultsByEntity.TryGetValue(entityId, out var sr) ? sr : default;
            var startPos = step.EntityId == entityId ? step.StartPosition : new WorldPosition(entity.X, entity.Y, entity.Z);
            var startYaw = step.EntityId == entityId ? step.StartYaw : entity.Yaw;

            var velX = entity.VelocityXZ_X;
            var velY = entity.VelocityXZ_Y;
            var derivedMovementMode = entity.MovementMode;

            bool hasPositionChanged = MathF.Abs(entity.X - startPos.X) > 0.001f
                || MathF.Abs(entity.Y - startPos.Y) > 0.001f
                || MathF.Abs(entity.Z - startPos.Z) > 0.001f;
            bool hasYawChanged = MathF.Abs(entity.Yaw - startYaw) > 0.001f;
            bool hasMovementChanged = derivedMovementMode != entity.PrevMovementMode
                || entity.IsGrounded != entity.PrevIsGrounded
                || MathF.Abs(velX - entity.PrevVelocityXZ_X) > 0.01f
                || MathF.Abs(velY - entity.PrevVelocityXZ_Y) > 0.01f;

            bool hasInput = entity.HadInputThisTick;
            bool hasPendingAnimation = entity.PendingAnimationEvents is not null && entity.PendingAnimationEvents.Count > 0;
            // 修复（补发数据间隔过多导致远程角色移动不平滑）：
            // 原值 60 tick（1 秒）让静止实体每秒才下发一次心跳，客户端在 1 秒内收不到任何数据，
            // 状态机从 Active → Idle，移动恢复时需要追赶 1 秒累积的位置变化，表现为"加速过快"。
            // 降到 6 tick（100ms），静止实体每 100ms 下发一次心跳，客户端 TimeSinceLastSnapshot
            // 始终 < 0.5s，保持 Active 状态，移动恢复时无追赶延迟。
            // 带宽开销：100 个静止实体 × 10 次/秒 × 100 字节 = 100KB/s = 800Kbps，可接受。
            bool updateHeartbeatDue = (_tickCount - entity.LastUpdateBroadcastTick) >= 6;

            bool shouldBroadcast = hasInput || hasPositionChanged || hasYawChanged || hasMovementChanged
                || hasPendingAnimation || updateHeartbeatDue;

            // 修复：全量快照模式下（新玩家加入/定期全量）包含所有实体，
            // 而非仅 shouldBroadcast 的实体。原实现在全量快照时仍按 shouldBroadcast 过滤，
            // 导致静止实体（heartbeat 未到期）不出现在全量快照中，新玩家看不到它们。
            // 进一步修复：使用 forceFullThisTick（循环前已计算）替代 _forceFullSnapshotNextTick，
            // 确保周期性全量快照（每 60 tick）也包含所有实体。
            bool includeInSnapshot = shouldBroadcast || forceFullThisTick;

            // P2.6 加速度/瞬移检测已迁入 SimWorld.Step（权威回放的一部分），
            // 修正包经 step.Correction 汇入 corrections（上方 sync 循环）。

            if (includeInSnapshot && broadcastDueThisTick)
            {
                var delta = new EntityDelta
                {
                    EntityId = entityId,
                    // P-F6 全量快照自愈 + 修复 B（下行去重，Kind 语义细分）：
                    // 全量快照按触发源区分 Kind：
                    //   - 首次全量（_lastSnapshot == null）或显式强制全量（_forceFullSnapshotNextTick，
                    //     新实体注册 / 新 observer 订阅 / baseline 重传）：携带 Spawn Kind。
                    //     客户端 HandleSpawn 幂等（已有远程实体→仅更新插值目标；本地玩家→仅更新权威 Transform），
                    //     因此对客户端是安全的；保留"Spawn 丢失自愈"能力——客户端首次 Spawn 补发可能因快照队列
                    //     溢出保护/场景切换/握手时序被丢弃，服务端原先只在注册时补发一次 Spawn，
                    //     丢失后远端实体永久缺失（远程角色不可见/不动）。
                    //   - 纯周期全量快照（仅"距上次全量 ≥ FullSnapshotIntervalTicks"）：恢复为 Update Kind，
                    //     不再携带 Spawn，避免与 BroadcastEntityLifecycleAsync(Spawn) 的生命周期广播叠加
                    //     （新玩家注册时上一 tick 已广播 Spawn + 本 tick 全量再广播 Spawn）造成同一实体
                    //     重复 Spawn 下发。
                    // 增量快照仍用 Update Kind，不改变带宽与增量语义（EntityDeltaChanged 不比较 Kind）。
                    Kind = isFullSpawnTrigger ? EntityDeltaKind.Spawn : EntityDeltaKind.Update,
                    Identity = new NetworkIdentityAuthComponent
                    {
                        NetworkId = entityId,
                        EntityType = EntityTypePlayer,
                        OwnerId = entityId,
                        Nickname = entity.Nickname,
                        Title = entity.Title,
                    },
                    Transform = new AuthTransformComponent
                    {
                        X = entity.X,
                        Y = entity.Z,
                        Z = entity.Y,
                        Pitch = 0f,
                        Yaw = entity.Yaw,
                        Roll = 0f,
                        ServerTick = _tickCount,
                    },
                };

                delta.MovementState = new MovementStateAuthComponent
                {
                    MovementMode = derivedMovementMode,
                    VelocityXZ_X = velX,
                    VelocityXZ_Y = velY,
                    IsGrounded = entity.IsGrounded,
                    ServerTick = _tickCount,
                };

                // 变化驱动 + 1 秒自愈心跳：值变了立即发；没变时每秒补发一次，
                // 用于"漏过 Spawn / 观察者中途订阅 / 快照丢弃"的客户端把属性补回来。
                // 客户端已按值去重（PartyStatusCache / 量化脏检查），周期性重发不会重启动画。
                bool attributeChanged = entity.Mana != entity.PrevMana
                    || entity.Level != entity.PrevLevel
                    || entity.Exp != entity.PrevExp
                    || entity.Stamina != entity.PrevStamina
                    || entity.Hp != entity.PrevHp
                    || entity.EntityStateBits != entity.PrevEntityStateBits;

                bool attributeHeartbeatDue = (_tickCount - entity.LastAttributeHeartbeatTick) >= 60;

                if (attributeChanged || attributeHeartbeatDue || isFullSpawnTrigger)
                {
                    delta.State = BuildAttributeSnapshot(entity);
                    entity.LastAttributeHeartbeatTick = _tickCount;
                    entity.PrevMana = entity.Mana;
                    entity.PrevLevel = entity.Level;
                    entity.PrevExp = entity.Exp;
                    entity.PrevStamina = entity.Stamina;
                    entity.PrevHp = entity.Hp;
                    entity.PrevEntityStateBits = entity.EntityStateBits;
                }

                // v13：昵称/称号变更走独立增量通道。Identity 是 spawn-only 语义，
                // 客户端 HandleUpdate 不应用 Identity；运行中改名/换称号若只能靠重发 Spawn 生效，
                // 会让远程角色销毁重建（闪断），故此处按需挂 Profile。
                var nicknameChanged = entity.Nickname != entity.PrevNickname;
                var titleChanged = entity.Title != entity.PrevTitle;
                if (nicknameChanged || titleChanged)
                {
                    delta.Profile = new ProfileAuthComponent
                    {
                        // 未变化的字段留 null，客户端保留原值（空串才是"明确取消"）。
                        Nickname = nicknameChanged ? entity.Nickname : null,
                        Title = titleChanged ? entity.Title : null,
                        Level = 0,
                    };
                    entity.PrevNickname = entity.Nickname;
                    entity.PrevTitle = entity.Title;
                }

                if (hasPendingAnimation)
                {
                    var animEvt = entity.PendingAnimationEvents!.Dequeue();
                    animEvt.ServerTick = _tickCount;
                    delta.AnimationState = animEvt;
                }

                entity.LastUpdateBroadcastTick = _tickCount;
                deltas.Add(delta);
            }

            entity.PrevMovementMode = derivedMovementMode;
            entity.PrevIsGrounded = entity.IsGrounded;
            entity.PrevVelocityXZ_X = velX;
            entity.PrevVelocityXZ_Y = velY;
            entity.HadInputThisTick = false;

            _simulatedEntities[entityId] = entity;
        }

        var completedCasts = new List<(ulong EntityId, int SkillId, ulong TargetId, long ElapsedTicks)>();
        foreach (var kv in _simulatedEntities)
        {
            var entity = kv.Value;
            if (!entity.IsCasting)
                continue;

            var elapsed = _tickCount - entity.CastStartTime;
            if (elapsed >= 30)
            {
                completedCasts.Add((kv.Key, entity.CastSkillId, entity.CastTargetId, elapsed));
            }
        }

        // 阶段 3.4 降噪：前 5 次 TickAsync 实体表状态诊断（定位"实体未注册"问题）改 Debug 级。
        _tickDiagCount++;
        if (_tickDiagCount <= 5)
        {
            _logger.LogDebug(
                "[ZoneShardGrain 诊断#{N}] TickAsync：Tick={Tick}, Entities={EntityCount}, Deltas={DeltaCount}, Corrections={CorrectionCount}, PendingInputs={PendingInputs}, Sessions={SessionCount}, Observers={ObserverCount}",
                _tickDiagCount, _tickCount, _simulatedEntities.Count, deltas.Count, corrections.Count, _simWorld.PendingInputCount, _aoi.SessionCount, _fanoutObservers.Count);
        }

        // 复用循环前已计算的 broadcastDueThisTick（= forceFullThisTick || _tickCount % SnapshotBroadcastIntervalTicks == 0）。
        // 非广播 tick 已跳过 delta 收集（L849），deltas 为空时自然跳过广播分支。
        if (deltas.Count > 0 && broadcastDueThisTick)
        {
            // Task D.3：snapshot 始终保存完整状态（所有实体的 delta），作为增量比对的 baseline。
            // TODO(方案1): 需异步生命周期安全评估。
            // deltas.ToArray() 此处保留：snapshot.Deltas 后续传给异步 BroadcastSnapshotAsync（跨 await），
            // 且 deltas 是字段级 _deltaBuffer（下次 tick 会被 Clear 复用），必须拷贝为独立数组。
            // 若改用 ArrayPool 需在 BroadcastSnapshotAsync 内部遍历完 snapshot.Deltas 后 Return，
            // 但广播路径有多个 await 且异常处理分支，Return 时机难保证。保持 ToArray（每广播 tick 1 次）。
            var snapshot = new SnapshotPacket
            {
                ServerTick = _tickCount,
                BaselineTick = 0,
                Deltas = deltas.ToArray(),
            };

            // Task D.3.1/D.3.4：判定全量/增量模式。
            // 首次 tick 或距上次全量快照超过 FullSnapshotIntervalTicks（60 tick = 1 秒）时强制全量。
            // 修复：新实体注册后也强制全量，确保新玩家立即收到所有实体状态。
            SnapshotPacket toSend;
            bool isFullSnapshot = false;
            if (forceFullThisTick)  // 复用循环前计算的 forceFullThisTick（== isFullSnapshotTrigger 语义）
            {
                // 全量快照：BaselineTick=0，客户端直接应用
                snapshot.BaselineTick = 0;
                toSend = snapshot;
                _lastFullSnapshotTick = _tickCount;
                _forceFullSnapshotNextTick = false;
                isFullSnapshot = true;
            }
            else
            {
                // Task D.3.2：增量快照 — 仅含与 baseline 不同的 EntityDelta
                // 方案5（plan.md §5）：生产路径直接传 _lastSnapshotDict，避免 BuildDeltaSnapshot 内部 O(N) 重建字典。
                toSend = BuildDeltaSnapshotCore(_lastSnapshotDict, _lastSnapshotServerTick, deltas);
            }

            // 修复（广播竞态根因）：直接 await 广播完成，而非 fire-and-forget + ContinueWith。
            // 原实现把 _broadcastInProgress 重置放在 ContinueWith(TaskScheduler.Default) 中，
            // 该 continuation 在线程池上异步执行。在连续 tick 场景下（测试或 60Hz 定时器），
            // 线程池可能尚未执行重置，下一个 tick 看到 _broadcastInProgress==1 就跳过广播，
            // 导致增量 delta 永远不下发——"角色无法看到彼此的移动/旋转/跳跃"的直接根因。
            // Orleans grain 是单线程 turn-based 并发，await 不会引入并发，
            // 且确保广播在 TickAsync 返回前完成，下一个 tick 一定能看到已重置的标志。
            _broadcastStartTimestamp = Stopwatch.GetTimestamp();
            Interlocked.Exchange(ref _broadcastInProgress, 1);
            try
            {
                await BroadcastSnapshotAsync(toSend, corrections, isFullSnapshot).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "ZoneShard {ShardId}: BroadcastSnapshotAsync 发生未捕获异常。Tick={Tick}",
                    this.GetPrimaryKeyLong(), _tickCount);
            }
            finally
            {
                Interlocked.Exchange(ref _broadcastInProgress, 0);
            }
            // _lastSnapshot 必须保存"客户端实际收到的状态"，供下次增量比对。
            // 修复（心跳保护失效导致闪现/不动/莫名离线）：
            // 原实现合并 `deltas`（所有进入 deltas 列表的实体，包括被 BuildDeltaSnapshot 过滤的），
            // 导致被过滤实体的 Transform.ServerTick 每次都被更新为当前 tick。
            // 下次 BuildDeltaSnapshot 时 ct.ServerTick - bt.ServerTick 永远是 1，
            // 心跳保护条件 >= 6 永远不触发 → 静止实体 delta 永远被 EntityDeltaChanged 过滤 →
            // 客户端收不到静止实体数据 → "不动" → 超时清理 → "莫名离线" → 恢复移动 → "闪现"。
            //
            // 正确做法：只合并 snapshot.Deltas（实际发送到客户端的 deltas）。
            // 被过滤的实体不更新 baseline → 下次 ct.ServerTick - bt.ServerTick 正确反映距上次发送的 tick 数
            // → 心跳保护 6 tick 后强制纳入 → 客户端每 100ms 收到一次静止实体 delta → 保持 Active 状态。
            if (isFullSnapshot)
            {
                // 全量快照已包含所有实体（forceFullThisTick 确保）
                _lastSnapshot = snapshot;
                // 方案5（plan.md §5）：同步重建持久字典视图，供下次增量 tick 直接 upsert（O(M)），
                // 避免每增量 tick O(N) 遍历 _lastSnapshot.Deltas 重建字典。
                _lastSnapshotDict.Clear();
                foreach (var d in snapshot.Deltas)
                    _lastSnapshotDict[d.EntityId] = d;
                _lastSnapshotServerTick = _tickCount;
            }
            else
            {
                // 方案5（plan.md §5）：增量 tick 直接 upsert 持久字典，消除 O(N) 遍历重建 + ToArray。
                // 只遍历 snapshot.Deltas（实际发送的增量，M << N），对每个 delta 做 upsert。
                // 修复（心跳保护失效）：只合并 snapshot.Deltas（实际发送的），不合并 deltas（包含被过滤的），
                // 保证被过滤实体的 baseline.ServerTick 不被错误更新，心跳保护 6 tick 语义正确。
                foreach (var d in snapshot.Deltas)
                    _lastSnapshotDict[d.EntityId] = d; // 更新或添加
                _lastSnapshotServerTick = _tickCount;
                // _lastSnapshot 仍赋值用于 forceFullThisTick 判空；Deltas 设为空数组（惰性），
                // 生产路径 BuildDeltaSnapshotCore 直接读 _lastSnapshotDict，不读 _lastSnapshot.Deltas。
                _lastSnapshot = new SnapshotPacket
                {
                    ServerTick = _tickCount,
                    BaselineTick = 0,
                    Deltas = Array.Empty<EntityDelta>(),
                };
            }
        }

        // 下发 InputAck：为每个本 tick 有输入的实体构造 InputAckPacket，
        // 通过 EventPacket→WorldChunkDiffPacket(Event) 推送到对应 session。
        // 修复"服务端从不发送 InputAckPacket"：客户端 InputAckReceiveBuffer 永远为空，
        // InputHistoryBuffer 永不清理 → 冗余重传每帧触发 + 重放窗口过大。
        //
        // P-F4 降频：主确认路径已是 Gateway HandleInputAsync 的直连响应 ACK（每输入包即时回包，
        // 延迟最低）；本广播路径作为安全网按 InputAckBroadcastIntervalTicks 定频下发即可。
        // 原每 tick 全量广播与直连响应 ACK 构成双链路重复确认（客户端实测每个 ClientTick 收到
        // 两条相同 ACK），徒增 N玩家 × 60Hz 的 EventPacket 序列化/fanout/带宽/客户端处理开销。
        if (inputAcks.Count > 0 && (_tickCount % InputAckBroadcastIntervalTicks) == 0)
        {
            await BroadcastInputAckAsync(inputAcks).ConfigureAwait(true);
        }

        _tickCount++;
        _lastTickTime = tickTime;

        // P-F5：实体位置定期落库已移至 OnActivateAsync 注册的独立定时器（_entityPersistTimer），
        // 不再在 tick 内 await Orleans Storage/Redis 写入，避免每 5 秒阻塞一次 60Hz 模拟 turn。
        // OnDeactivateAsync 仍保留停用前最终落盘，保证 Grain 回收不丢状态。

        // 每 60 tick（≈1 秒）通过 fire-and-forget 更新 CharacterGrain 位置缓存。
        // 使用 .Ignore() 避免 Orleans 非重入死锁（ZoneShardGrain → CharacterGrain 回调风险）。
        // 此操作为非关键的辅助缓存更新，失败不应影响主 tick 流程（生产环境 GrainFactory 可用，
        // 单元测试/mock 环境下 GrainFactory 可能为 null，需优雅降级）。
        if (_tickCount % 60 == 0)
        {
            try
            {
                foreach (var kv in _simulatedEntities)
                {
                    var e = kv.Value;
                    if (e.LastSyncTick <= 0) continue; // 跳过未被同步的实体
                    var eid = kv.Key;
                    // 玩家自己的位置以客户端上报为准（Pawn 驱动模式，客户端权威）；
                    // 没有上报的实体（怪物/NPC/尚未上报的玩家）才用模拟位置。
                    float px, py, pz, pyaw;
                    if (_lastClientEcs.TryGetValue(eid, out var reported))
                    {
                        px = reported.X; py = reported.Y; pz = reported.Z; pyaw = e.Yaw;
                    }
                    else
                    {
                        px = e.X; py = e.Y; pz = e.Z; pyaw = e.Yaw;
                    }
                    GrainFactory.GetGrain<ICharacterGrain>((long)eid)
                        .UpdateLastPositionAsync(px, py, pz, pyaw)
                        .Ignore(); // fire-and-forget，不等待回调
                }
            }
            catch (Exception ex) when (ex is NullReferenceException or InvalidOperationException)
            {
                _logger.LogDebug(ex,
                    "ZoneShard {ShardId}: CharacterGrain 位置缓存更新跳过（GrainFactory 不可用，不影响主流程）。",
                    this.GetPrimaryKeyLong());
            }
        }

        // Task 19：记录本次 tick 执行耗时（毫秒）
        var elapsedTicks = Stopwatch.GetTimestamp() - tickStartTimestamp;
        Interlocked.Exchange(ref _lastTickDurationMs, elapsedTicks * 1000 / Stopwatch.Frequency);

        return processedEntityCount;
    }

    /// <inheritdoc />
    public async Task RegisterEntityAsync(ulong entityId, float initialX, float initialY, float initialZ, float maxSpeed = 6f)
    {
        // Flax 使用 Y-up（Y=上下, Z=前后），ECS/MovementFormula 使用 Z-up（Y=前后, Z=上下）。
        // 在此转换为 ECS Z-up 坐标，保证 MovementFormula 重力/水平移动运算正确。
    var ecsX = initialX;   // 左右（不变）
    var ecsY = initialZ;   // 前后（Flax Z → ECS Y）
    var ecsZ = initialY;   // 上下（Flax Y → ECS Z）

        // 阶段 1.4：SimWorld 拥有权威移动状态（位置/速度/朝向/输入队列）。
        _simWorld.AddOrUpdateEntity(entityId, ecsX, ecsY, ecsZ, maxSpeed);

        _simulatedEntities[entityId] = new SimulatedEntity
        {
            X = ecsX,
            Y = ecsY,
            Z = ecsZ,
            Vz = 0f,
            Yaw = 0f,
            MaxSpeed = maxSpeed,
            PendingInputs = new List<InputPacket>(),
            LastSyncTick = 0,
            LeaseExpiry = DateTime.UtcNow + EntityLeaseDuration,
        };

        _logger.LogInformation(
            "ZoneShard {ShardId}: 注册实体 {EntityId} 初始位置 ECS({X:F2},{Y:F2},{Z:F2}) ← Flax({FX:F2},{FY:F2},{FZ:F2})。",
            this.GetPrimaryKeyLong(), entityId, ecsX, ecsY, ecsZ, initialX, initialY, initialZ);

        // 修复：新实体注册后强制下一次 TickAsync 广播全量快照，
        // 确保新加入的玩家能立即收到所有已存在实体的完整状态（而非仅收到增量 delta）。
        _forceFullSnapshotNextTick = true;

        // 失效点 #1 修复：注册后立即广播 Spawn delta，让所有已在线玩家看到新玩家。
        // 同时给新玩家补发当前所有已存在实体的 Spawn，让其看到已在场的其他玩家。
        try
        {
            await BroadcastEntityLifecycleAsync(entityId, ecsX, ecsY, ecsZ, EntityDeltaKind.Spawn, includeNewSession: true)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "ZoneShard {ShardId}: 注册实体 {EntityId} 后广播 Spawn 失败。",
                this.GetPrimaryKeyLong(), entityId);
        }
    }

    /// <inheritdoc />
    public async Task EnterWorldAsync(
        long sessionId,
        ulong entityId,
        float initialX,
        float initialY,
        float initialZ,
        ulong[] initialInterestChunks,
        float maxSpeed = 6f)
    {
        ArgumentNullException.ThrowIfNull(initialInterestChunks);

        // 重连场景：实体已存在，跳过 Despawn+Spawn，仅更新 AOI 订阅。
        //
        // 修复 BUG（远程角色周期性地 Despawn+Spawn 循环 — 闪退）：
        // 原实现调用 UnregisterEntityAsync（广播 Despawn）→ RegisterEntityAsync（广播 Spawn），
        // 导致其他客户端看到远程角色先消失再出现（闪退）。该循环由客户端心跳超时（10秒）触发
        // 断线重连引起：客户端重连后发送 HandshakePacket → EnterWorldAsync → 原实现 Despawn+Spawn。
        //
        // 正确做法：实体已存在且租约有效，说明只是客户端重连，实体状态（位置、血量、技能等）
        // 仍然有效。仅更新 AOI 订阅即可，不需要销毁重建实体。其他客户端会通过正常的快照广播
        // 持续收到该实体的位置更新，不会感知到重连事件。
        //
        // 注意：首次进入游戏时实体不存在，走下方的正常注册流程（RegisterEntityAsync）。
        if (_simulatedEntities.ContainsKey(entityId))
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: EnterWorldAsync 实体 {EntityId} 已存在（重连场景），跳过 Despawn+Spawn，仅更新 AOI 订阅。",
                this.GetPrimaryKeyLong(), entityId);

            // 修复（重连后移动被拉回静置位置 — "闪跳回原地"）：
            // 原实现仅重建 AOI 订阅、不更新实体位置。客户端断线静置期间服务端权威位置停留在
            // 静置坐标；重连握手时客户端已从当前位置继续预测移动。若不对齐，重连后首个输入
            // 由 MovementValidator 从旧权威位置回放 → drift 超 0.5m → 下发 Correction 把客户端
            // 拉回静置位置，且远程角色看到的仍是静置坐标。
            // 修复：以客户端重连握手上报的当前位置（Flax Y-up）对齐服务端权威位置与 ReportedEnd，
            // 使重连后首个输入回放起点 = 客户端当前预测位置，零漂移。
            // Flax Y-up → ECS Z-up：ecsX=flaxX(左右), ecsY=flaxZ(前后), ecsZ=flaxY(上下)。
            // 注意：保留 LastProcessedClientTick 不重置——重连后客户端 tick 持续递增，
            // 保留旧值使 TickAsync 的 P-F12 输入间隙吸附（inputs[0].ClientTick > LastProcessed+1）
            // 在重连后首个积压输入时继续生效，作为本处对齐的双保险。
            var ecsX2 = initialX;   // 左右（不变）
            var ecsY2 = initialZ;   // 前后（Flax Z → ECS Y）
            var ecsZ2 = initialY;   // 上下（Flax Y → ECS Z）
            // 阶段 1.4：SimWorld 拥有权威位置（含 ReportedEnd/Prev 基准），重连对齐走 SetPosition。
            _simWorld.SetPosition(entityId, ecsX2, ecsY2, ecsZ2);

            var existingEntity = _simulatedEntities[entityId];
            existingEntity.X = ecsX2;
            existingEntity.Y = ecsY2;
            existingEntity.Z = ecsZ2;
            existingEntity.Vz = 0f;
            existingEntity.ReportedEndX = ecsX2;
            existingEntity.ReportedEndY = ecsY2;
            existingEntity.ReportedEndZ = ecsZ2;
            _simulatedEntities[entityId] = existingEntity;

            // 先移除旧 AOI 订阅（sessionId = characterId = entityId，新旧 session 使用相同 ID）
            _aoi.RemoveSession(sessionId);
            // 再添加新订阅（基于握手时的位置计算的新 chunk 集合）
            var added = _aoi.Subscribe(sessionId, initialInterestChunks);

            // 强制下一次广播全量快照，确保新订阅的 session 收到所有实体的完整状态
            _forceFullSnapshotNextTick = true;

            // 阶段 3.4 降噪：重连诊断改 Debug 级。
            _logger.LogDebug(
                "ZoneShard {ShardId}: [EnterWorld诊断-重连] sessionId={SessionId}, entityId={EntityId}, " +
                "initialSubscriptions={Added}, ChunkCount={ChunkCount}, AllSubscribers=[{AllSubs}], TotalSubscriberCount={SubCount}",
                this.GetPrimaryKeyLong(), sessionId, entityId, added, initialInterestChunks.Length,
                string.Join(",", _aoi.GetAllSubscribers()), _aoi.SessionCount);

            return;
        }

        var addedNew = _aoi.Subscribe(sessionId, initialInterestChunks);
        // 阶段 3.4 降噪：Despawn 丢失 BUG 已修复，进入世界订阅诊断改 Debug 级。
        _logger.LogDebug(
            "ZoneShard {ShardId}: [EnterWorld诊断] sessionId={SessionId}, entityId={EntityId}, " +
            "initialSubscriptions={Added}, ChunkCount={ChunkCount}, InitialChunks=[{Chunks}], " +
            "AllSubscribersAfterSubscribe=[{AllSubs}], TotalSubscriberCount={SubCount}",
            this.GetPrimaryKeyLong(), sessionId, entityId, addedNew, initialInterestChunks.Length,
            string.Join(",", initialInterestChunks.Take(10)),
            string.Join(",", _aoi.GetAllSubscribers()), _aoi.SessionCount);

        // RegisterEntityAsync 内部已做 Flax→ECS 坐标转换（Y/Z 互换），
        // 此处直接传入 Flax Y-up 原始坐标（X=左右, Y=上下, Z=前后）即可。
        // 注意：不要在此处额外做 Y/Z 互换，否则会与 RegisterEntityAsync 内部转换叠加，
        // 导致双重转换（坐标恢复为 Flax 顺序），重力施加在错误轴上，实体快速漂移，
        // Despawn 广播的 chunk key 与 AOI 订阅不匹配，其他客户端无法收到 Despawn delta。

        // 改造：优先从 CharacterGrain 读取角色最后已知位置（持久化缓存），
        // 避免 Grain 重激活后使用握手初始坐标导致角色被拉回原点。
        // GetLastPositionAsync 是纯读取操作，不会回调 ZoneShardGrain，无死锁风险。
        float regX = initialX, regY = initialY, regZ = initialZ;
        try
        {
            var characterGrain = GrainFactory.GetGrain<ICharacterGrain>((long)entityId);
            var lastPos = await characterGrain.GetLastPositionAsync();
            if (lastPos.HasValue)
            {
                // CharacterGrain 存储的是 ECS Z-up 坐标，需转回 Flax Y-up 传给 RegisterEntityAsync。
                // ECS(X,Y,Z) → Flax(X=ecsX, Y=ecsZ, Z=ecsY)
                regX = lastPos.Value.X;   // ECS X → Flax X
                regY = lastPos.Value.Z;   // ECS Z → Flax Y（上下）
                regZ = lastPos.Value.Y;   // ECS Y → Flax Z（前后）
                _logger.LogInformation(
                    "ZoneShard {ShardId}: 实体 {EntityId} 从 CharacterGrain 恢复位置 ECS({X:F2},{Y:F2},{Z:F2})。",
                    this.GetPrimaryKeyLong(), entityId, lastPos.Value.X, lastPos.Value.Y, lastPos.Value.Z);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "ZoneShard {ShardId}: 从 CharacterGrain 读取实体 {EntityId} 位置失败，回退到握手坐标。",
                this.GetPrimaryKeyLong(), entityId);
        }

        await RegisterEntityAsync(entityId, regX, regY, regZ, maxSpeed).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task UnregisterEntityAsync(ulong entityId)
    {
        float x = 0f, y = 0f, z = 0f;
        if (_simulatedEntities.TryGetValue(entityId, out var leaving))
        {
            x = leaving.X; y = leaving.Y; z = leaving.Z;

            // 离场即落库（2026-11-14）：位置缓存平时只在 TickAsync 里每 60 tick 写一次
            // （≈1 秒），而 UnregisterEntityAsync 之后实体会立刻从 _simulatedEntities 移除，
            // 于是"玩家停下的最后位置"常常落在归档间隔里丢掉 —— 实测退出点在 X=146.7，
            // 下次登录却恢复成 48 m 之前的 X=112.0（正是 AOI 分块迟滞 3×16 m 的窗口）。
            // 2026-11-15 修正：优先用客户端最后上报的位置（Pawn 驱动模式下客户端权威），
            // 服务端模拟位置与客户端会漂开（实测差 40 m），只有上报值才是"玩家真正站的那一点"。
            if (_lastClientEcs.TryGetValue(entityId, out var reported))
            {
                x = reported.X; y = reported.Y; z = reported.Z;
            }

            // 实体已离场，清掉上报缓存
            _lastClientEcs.Remove(entityId);

            try
            {
                await GrainFactory.GetGrain<ICharacterGrain>((long)entityId)
                    .UpdateLastPositionAsync(x, y, z, leaving.Yaw)
                    .ConfigureAwait(false);

                _logger.LogInformation(
                    "ZoneShard {ShardId}: 实体 {EntityId} 离场落库 ECS({X:F2},{Y:F2},{Z:F2},Yaw={Yaw:F3})。",
                    this.GetPrimaryKeyLong(), entityId, x, y, z, leaving.Yaw);
            }
            catch (Exception ex)
            {
                // 落库失败不能阻断下线流程，只记录
                _logger.LogWarning(ex,
                    "ZoneShard {ShardId}: 实体 {EntityId} 离场落库失败（不影响下线）。",
                    this.GetPrimaryKeyLong(), entityId);
            }

            // 修复 BUG：先广播 Despawn，再移除实体。
            // 原实现先 _simulatedEntities.Remove 再广播，当 _fanoutObservers 为空（订阅断开）时
            // BroadcastEntityLifecycleAsync 直接 return，Despawn delta 永久丢失，实体也已从字典移除，
            // 孤儿清理无法补救（实体已不在 _simulatedEntities 中），导致其他客户端看到离线角色永久残留。
            // 新实现：先广播，广播成功才移除；广播失败则保留实体并立即过期租约，让孤儿清理定时器
            // （10 秒间隔）在 fanout 订阅恢复后重试广播 Despawn。
            bool broadcastOk = false;
            try
            {
                broadcastOk = await BroadcastEntityLifecycleAsync(entityId, x, y, z, EntityDeltaKind.Despawn, includeNewSession: false)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "ZoneShard {ShardId}: 注销实体 {EntityId} 时广播 Despawn 抛异常。",
                    this.GetPrimaryKeyLong(), entityId);
            }

            // 修复 BUG（角色离线应立即从服务端下线）：
            // 原实现在广播失败时保留实体并过期租约，等待孤儿清理定时器重试广播 Despawn。
            // 这导致角色实体在 _simulatedEntities 中残留最多 100 秒（10 次 × 10 秒），
            // 与"立即从服务端下线"的需求矛盾，且会引发以下问题：
            //   1) 实体残留期间，TickAsync 仍会为该实体生成 Update delta，其他客户端持续看到该角色
            //   2) AOI session 已被 RemoveSessionAsync 清理，但实体仍在 _simulatedEntities 中，状态不一致
            //   3) CharacterGrain.GoOfflineAsync 已被调用并持久化 IsOnline=false，但实体仍在 ZoneShard 中，
            //      外部观察"服务端已下线但实体仍在"，造成混乱
            // 新方案：无论广播是否成功，都立即从 _simulatedEntities 移除实体。
            //   - 广播成功：其他客户端立即收到 Despawn delta，角色模型被销毁
            //   - 广播失败（无 fanout observer 或无其他在线玩家）：服务端立即下线，
            //     其他客户端可能暂时看不到 Despawn delta，但客户端有超时清理机制兜底
            //     （SnapshotApplySystem 会在实体长时间无更新时自动清理）
            // 同时保留失败计数器用于诊断，但不再用于决定是否移除实体。
            _simulatedEntities.Remove(entityId);
            _simWorld.RemoveEntity(entityId);

            // 清理该实体在所有 session 的下行节流追踪条目（已注销实体的残留记录不应累积）。
            // 内层字典变空的 session 一并移除，避免保留空字典。
            if (_gradeLastSentTickBySession.Count > 0)
            {
                var emptySessions = new List<long>();
                foreach (var kv in _gradeLastSentTickBySession)
                {
                    kv.Value.Remove(entityId);
                    if (kv.Value.Count == 0)
                    {
                        emptySessions.Add(kv.Key);
                    }
                }
                foreach (var s in emptySessions)
                {
                    _gradeLastSentTickBySession.Remove(s);
                }
            }

            if (broadcastOk)
            {
                _entityFailedDespawnAttempts.Remove(entityId);
                _logger.LogInformation(
                    "ZoneShard {ShardId}: 注销实体 {EntityId}（Despawn 已广播）。",
                    this.GetPrimaryKeyLong(), entityId);
            }
            else
            {
                // 广播失败：记录错误日志，但实体已移除（立即从服务端下线）
                _entityFailedDespawnAttempts.TryGetValue(entityId, out var failedAttempts);
                failedAttempts++;
                _entityFailedDespawnAttempts[entityId] = failedAttempts;

                _logger.LogError(
                    "ZoneShard {ShardId}: 实体 {EntityId} Despawn 广播失败（累计 {Attempts} 次），" +
                    "实体已立即从服务端移除（其他客户端可能暂时残留角色模型，由客户端超时清理机制兜底）。",
                    this.GetPrimaryKeyLong(), entityId, failedAttempts);
            }
        }
        else
        {
            // 修复 BUG：实体不存在时记录警告，便于诊断 Despawn 被跳过的情况。
            // 原实现静默返回，无法诊断"Despawn 被调用但实体已不存在"的场景（如重复注销、孤儿清理竞态等）。
            _logger.LogWarning(
                "ZoneShard {ShardId}: 注销实体 {EntityId} 失败 — 实体不在模拟表中（可能从未注册或已被清理）。",
                this.GetPrimaryKeyLong(), entityId);
        }
    }

    /// <summary>
    /// 兜底调用 <see cref="ICharacterGrain.GoOfflineAsync"/> 重置角色在线状态。<br/>
    /// 修复 BUG（两周未解决的核心根因）：当 <c>RegisterCharacter</c> 从未被调用
    /// （<c>GetCharacterIdsByConnection</c> 返回空，<c>DespawnImmediatelyAsync</c> 不被触发）时，
    /// <c>GoOfflineAsync</c> 可能从未被调用，导致 <c>CharacterGrain</c> 持久化状态
    /// <c>IsOnline</c> 永久卡在 true。本方法在实体从 <c>_simulatedEntities</c> 移除时兜底调用，
    /// 确保在线状态最终被重置。GoOfflineAsync 是幂等的，重复调用安全。
    /// </summary>
    private async Task TryGoOfflineAsync(ulong entityId)
    {
        try
        {
            var characterGrain = GrainFactory.GetGrain<ICharacterGrain>((long)entityId);
            await characterGrain.GoOfflineAsync().ConfigureAwait(false);
            _logger.LogInformation(
                "ZoneShard {ShardId}: 兜底调用 GoOfflineAsync 成功，实体 {EntityId} 在线状态已重置。",
                this.GetPrimaryKeyLong(), entityId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "ZoneShard {ShardId}: 兜底调用 GoOfflineAsync 失败，实体 {EntityId} 在线状态可能未重置。",
                this.GetPrimaryKeyLong(), entityId);
        }
    }

    /// <inheritdoc />
    public Task<int> RenewLeaseAsync(ulong[] entityIds)
    {
        if (entityIds is null || entityIds.Length == 0)
            return Task.FromResult(0);

        var newExpiry = DateTime.UtcNow + EntityLeaseDuration;
        var renewed = 0;
        foreach (var entityId in entityIds)
            {
                // 注意：SimulatedEntity 是 struct，必须通过索引器引用修改字段
                if (_simulatedEntities.TryGetValue(entityId, out var entity))
                {
                    entity.LeaseExpiry = newExpiry;
                    _simulatedEntities[entityId] = entity;  // struct 赋值回字典
                    // 修复 BUG：不在 RenewLeaseAsync 中重置 _entityFailedDespawnAttempts。
                    // 原实现在续约时重置失败计数，导致已离线角色的实体被续约后（因 _characterConnections
                    // 残留映射），Despawn 失败计数被清零，强制移除兜底永远无法触发，实体永久残留。
                    // 失败计数只在 UnregisterEntityAsync 中广播成功时重置（第 806 行），
                    // 因为只有广播成功才证明 Despawn 已完成，失败计数不再需要。
                    renewed++;
                    // 实体续约同时刷新其会话订阅租约（主分片路径；边界分片走 RenewSessionLeaseAsync）。
                    _aoi.TouchSession((long)entityId);
                }
            }

        if (renewed > 0)
        {
            _logger.LogDebug(
                "ZoneShard {ShardId}: 续约 {Renewed}/{Total} 个实体，新过期时间 {Expiry:O}",
                this.GetPrimaryKeyLong(), renewed, entityIds.Length, newExpiry);
        }

        return Task.FromResult(renewed);
    }

    /// <inheritdoc />
    public Task<bool> RenewSessionLeaseAsync(long sessionId)
    {
        // 边界分片纯订阅会话的租约续约（网关每 20s 按其跟踪的边界分片集合调用）。
        // 仅刷新已存在的订阅，不为未知会话创建租约条目。
        return Task.FromResult(_aoi.TryTouchSession(sessionId));
    }

    /// <inheritdoc />
    public Task<ulong[]> GetRegisteredEntityIdsAsync()
    {
        if (_simulatedEntities.Count == 0)
            return Task.FromResult(Array.Empty<ulong>());

        var ids = new ulong[_simulatedEntities.Count];
        var i = 0;
        foreach (var key in _simulatedEntities.Keys)
            ids[i++] = key;
        return Task.FromResult(ids);
    }

    public Task<bool> HasEntityAsync(ulong entityId)
    {
        return Task.FromResult(_simulatedEntities.ContainsKey(entityId));
    }

    /// <inheritdoc />
    public Task<ulong[]> GetNearbyEntityIdsAsync(ulong selfEntityId, float radius, int maxCount)
    {
        if (radius <= 0f || _simulatedEntities.Count == 0)
            return Task.FromResult(Array.Empty<ulong>());

        if (!_simulatedEntities.TryGetValue(selfEntityId, out var self))
            return Task.FromResult(Array.Empty<ulong>());

        if (maxCount <= 0) maxCount = 256;

        float r2 = radius * radius;
        var result = new List<ulong>(Math.Min(maxCount, _simulatedEntities.Count));
        foreach (var kv in _simulatedEntities)
        {
            if (kv.Key == selfEntityId) continue;

            // 水平面为 X/Y（Z 为高度）
            float dx = kv.Value.X - self.X;
            float dy = kv.Value.Y - self.Y;
            if (dx * dx + dy * dy > r2) continue;

            result.Add(kv.Key);
            if (result.Count >= maxCount) break;
        }
        return Task.FromResult(result.ToArray());
    }

    /// <summary>
    /// 孤儿实体检测：扫描所有实体的 <see cref="SimulatedEntity.LeaseExpiry"/>，
    /// 清理超过租约期未续约的实体（网关崩溃/断线未清理的残留实体）。<br/>
    /// 清理时调用 <see cref="UnregisterEntityAsync"/>（广播 Despawn delta）+ <see cref="RemoveSessionAsync"/>（清理 AOI 订阅）。<br/>
    /// 这是兜底机制，确保任何情况下孤儿实体都不会永久残留。
    /// </summary>
    private async Task CleanupOrphanEntitiesAsync()
    {
        // ── 第一段：孤儿实体清理（原有逻辑） ──
        if (_simulatedEntities.Count > 0)
        {
            await CleanupOrphanEntitiesCoreAsync().ConfigureAwait(false);
        }

        // ── 第二段：过期订阅会话驱逐（2026-08） ──
        // 边界分片上的"纯订阅会话"（无实体）没有任何实体租约清理路径覆盖：网关 Despawn
        // 被跳过（角色映射缺失）或网关重启丢失边界分片记录时，订阅永久残留，广播 tick
        // 持续向死会话扇出（Gateway dispatcher session offline 丢包风暴）。
        // 此处驱逐超过 SessionSubscriptionLease 未续约且本分片无实体的订阅。
        // （注：不能在无实体时提前 return——边界分片常态就是零实体、纯订阅。）
        await CleanupStaleSessionsAsync().ConfigureAwait(false);
    }

    /// <summary>孤儿实体清理主体（<see cref="CleanupOrphanEntitiesAsync"/> 第一段）。</summary>
    private async Task CleanupOrphanEntitiesCoreAsync()
    {
        var now = DateTime.UtcNow;
        var orphans = new List<ulong>();

        foreach (var kv in _simulatedEntities)
        {
            if (kv.Value.LeaseExpiry < now)
            {
                orphans.Add(kv.Key);
            }
        }

        if (orphans.Count == 0) return;

        _logger.LogWarning(
            "ZoneShard {ShardId}: 检测到 {Count} 个孤儿实体（租约过期未续约），开始清理。实体列表: [{EntityIds}]",
            this.GetPrimaryKeyLong(), orphans.Count, string.Join(", ", orphans));

        foreach (var orphanId in orphans)
        {
            try
            {
                // UnregisterEntityAsync 会从 _simulatedEntities 移除并广播 Despawn delta
                await UnregisterEntityAsync(orphanId).ConfigureAwait(false);
                // RemoveSessionAsync 清理该实体在 AOI 中的订阅（sessionId = entityId = characterId）
                // 注意：orphanId 是 ulong，而 sessionId 是 long，需要强制转换
                _aoi.RemoveSession((long)orphanId);
                // 同步清理孤儿 session 的下行节流追踪记录（与 _aoi.RemoveSession 保持一致）。
                _gradeLastSentTickBySession.Remove((long)orphanId);

                // 兜底（两周未解决的核心根因）：如果实体已被移除（广播成功或强制移除），
                // 调用 GoOfflineAsync 重置 CharacterGrain 持久化状态 IsOnline。
                // 这确保即使 DespawnImmediatelyAsync 从未被调用（RegisterCharacter 未建立映射，
                // GetCharacterIdsByConnection 返回空），孤儿清理也能重置 IsOnline，
                // 防止持久化状态永久卡在 true。GoOfflineAsync 是幂等的，重复调用安全。
                if (!_simulatedEntities.ContainsKey(orphanId))
                {
                    await TryGoOfflineAsync(orphanId).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "ZoneShard {ShardId}: 清理孤儿实体 {EntityId} 失败。",
                    this.GetPrimaryKeyLong(), orphanId);
            }
        }

        _logger.LogInformation(
            "ZoneShard {ShardId}: 孤儿实体清理完成，共清理 {Count} 个。",
            this.GetPrimaryKeyLong(), orphans.Count);
    }

    /// <summary>过期订阅会话驱逐（<see cref="CleanupOrphanEntitiesAsync"/> 第二段）。</summary>
    private Task CleanupStaleSessionsAsync()
    {
        // 豁免：本分片仍有实体的会话——实体有自己的租约续约/孤儿清理路径，
        // 实体在线期间其订阅必须保留（实体续约会同步刷新会话租约，正常不会命中过期分支）。
        var evicted = _aoi.RemoveStaleSessions(
            DateTime.UtcNow,
            SessionSubscriptionLease,
            sessionId => _simulatedEntities.ContainsKey((ulong)sessionId));

        foreach (var sessionId in evicted)
        {
            _gradeLastSentTickBySession.Remove(sessionId);
            _logger.LogWarning(
                "ZoneShard {ShardId}: 驱逐过期订阅会话 {SessionId}（无实体且超过 {Lease} 未续约，疑似 Despawn 丢失/网关重启残留）。",
                this.GetPrimaryKeyLong(), sessionId, SessionSubscriptionLease);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// 广播单实体的 Spawn/Despawn/Update 生命周期 delta，并可选择性给触发方 session 补发
    /// 当前所有已存在实体的 Spawn（仅 Spawn 且 includeNewSession=true 时）。
    /// 复用 <see cref="NotifyFanoutObserversAsync"/> 的 observer 推送路径。
    /// </summary>
    /// <param name="entityId">触发实体 ID。</param>
    /// <param name="x">实体位置 X。</param>
    /// <param name="y">实体位置 Y。</param>
    /// <param name="z">实体位置 Z。</param>
    /// <param name="kind">delta 种类（Spawn/Despawn）。</param>
    /// <param name="includeNewSession">是否给触发方 session 补发全场已存在实体的 Spawn（仅 Spawn 时有意义）。</param>
    /// <returns>
    /// true 表示实体应从 _simulatedEntities 移除（服务端立即下线）：
    ///   - Despawn 场景：无论是否成功广播，都返回 true，确保角色立即从服务端下线
    ///   - Spawn 场景：仅当存在 fanout observer 时返回 true
    /// false 表示实体不应被移除（仅 Spawn 场景：无 fanout observer 时不创建实体）。
    /// </returns>
    private async Task<bool> BroadcastEntityLifecycleAsync(ulong entityId, float x, float y, float z, EntityDeltaKind kind, bool includeNewSession)
    {
        if (_fanoutObservers.Count == 0)
        {
            // 修复 BUG（角色离线应立即从服务端下线）：
            // 原实现在无 fanout observer 时返回 false，导致 Despawn 时实体被保留等待重试，
            // 角色在服务端残留。这与"立即从服务端下线"的需求矛盾。
            // 新方案：
            //   - Despawn：返回 true，让实体立即从 _simulatedEntities 移除（服务端立即下线）
            //     其他客户端可能暂时残留角色模型，由客户端超时清理机制兜底
            //   - Spawn：返回 false，不创建实体（Spawn 需要确认 fanout 订阅链路正常）
            if (kind == EntityDeltaKind.Despawn)
            {
                _logger.LogError(
                    "ZoneShard {ShardId}: Despawn delta 未广播（无 fanout observer）！实体 {EntityId} 仍立即从服务端移除（其他客户端可能暂时残留角色模型）。",
                    this.GetPrimaryKeyLong(), entityId);
                return true;
            }
            else
            {
                LogNoObserverWarn("BroadcastEntityLifecycle");
                return false;
            }
        }

        // 1) 给触发方 session 之外的所有订阅者广播触发实体的 Spawn/Despawn。
        var triggerEntityYaw = _simulatedEntities.TryGetValue(entityId, out var triggerEntity) ? triggerEntity.Yaw : 0f;
        // 变化驱动后属性不再周期重发：Spawn 必须自带完整属性，否则新来的观察者只能看到空血条。
        EntityStateAuthComponent? triggerState = kind == EntityDeltaKind.Spawn ? BuildAttributeSnapshot(triggerEntity) : null;
        var triggerDelta = BuildEntityDelta(entityId, x, y, z, kind, triggerEntityYaw, triggerEntity.Nickname, triggerEntity.Title, triggerState);
        var triggerChunkKey = WorldCoord.ToChunkMortonKey(x, y, z);
        var triggerDiff = BuildChunkDiff(new[] { triggerDelta }, triggerChunkKey, _tickCount);

        // 仅非 Spawn/Despawn 的 kind 才做 AOI 过滤广播（Spawn/Despawn 走下方全广播一次，避免重复入队）。
        // 说明：AOI chunk 订阅者 ⊆ 全部订阅者，若此处与下方全广播都入队，视野内 session 会收到两条相同 diff。
        if (kind != EntityDeltaKind.Spawn && kind != EntityDeltaKind.Despawn)
        {
            var allSubs = _aoi.GetSubscribers(triggerDiff.ChunkMortonKey);
            var broadcastSessionIds = allSubs.Where(s => (ulong)s != entityId).Select(s => s).ToArray();
            if (broadcastSessionIds.Length > 0)
            {
                // P-F1：入队批量缓冲，生命周期事件结束时统一 flush。
                EnqueueFanoutDiff(triggerDiff, broadcastSessionIds);
            }
        }

        // 1.5) 跨 chunk 可见性修复：Spawn 与 Despawn 均需走全广播。
        // Spawn：trigger chunk 订阅者只覆盖了新玩家附近的观察者，其他 chunk 内的已在线玩家
        //       不会订阅 trigger chunk，因而收不到新玩家的 Spawn 通知。
        // Despawn：离线玩家被注销时，其所在 chunk 可能已无其他订阅者（玩家断线后 AOI 订阅
        //         可能已被清理，或附近本就无其他玩家订阅该 chunk），导致 AOI 过滤后 broadcastSessionIds
        //         为空，Despawn delta 永远无法送达其他客户端，离线角色模型在其他客户端永久残留。
        //         因此 Despawn 必须使用 GetAllSubscribers 全广播而非 AOI 过滤。
        // 这里绕过 AOI chunk 过滤，向当前 World 内所有活跃 session（剔除触发方自身）再推一次 delta。
        // Spawn/Despawn 仅在此全广播一次（AOI 订阅者已包含在全广播范围内），消除同一 diff 双重入队导致的重复下发。
        if (kind == EntityDeltaKind.Spawn || kind == EntityDeltaKind.Despawn)
        {
            var allSubscribersBeforeFilter = _aoi.GetAllSubscribers();
            var allOtherSessionIds = allSubscribersBeforeFilter
                .Where(s => (ulong)s != entityId)
                .ToArray();
            // 阶段 3.4 降噪：Despawn 丢失 BUG 已修复，全广播目标列表诊断改 Debug 级。
            _logger.LogDebug(
                "ZoneShard {ShardId}: [Despawn诊断] {Kind} 全广播。EntityId={EntityId}, TriggerChunk={ChunkKey}, " +
                "AllSubscribers=[{AllSubs}], FilteredTargets=[{Targets}], ObserverCount={ObserverCount}",
                this.GetPrimaryKeyLong(), kind, entityId, triggerChunkKey,
                string.Join(",", allSubscribersBeforeFilter), string.Join(",", allOtherSessionIds),
                _fanoutObservers.Count);

            // 修复 BUG（角色离线应立即从服务端下线）：
            // 原实现在无其他在线玩家时返回 false，导致实体被保留等待重试，角色在服务端残留。
            // 这与"立即从服务端下线"的需求矛盾。
            // 新方案：无其他在线玩家时返回 true（不需要广播，但实体应立即移除）。
            //   - 当前无其他在线玩家 → 不需要广播 Despawn delta
            //   - 实体应立即从 _simulatedEntities 移除（由 UnregisterEntityAsync 处理）
            //   - 后续有其他玩家上线时，他们不会看到该离线角色（因为实体已移除，不会收到 Spawn delta）
            if (kind == EntityDeltaKind.Despawn && allOtherSessionIds.Length == 0)
            {
                _logger.LogInformation(
                    "ZoneShard {ShardId}: [Despawn] 全广播目标为空（当前无其他在线玩家），" +
                    "EntityId={EntityId} 实体将立即移除（无需广播 Despawn delta）。",
                    this.GetPrimaryKeyLong(), entityId);
                // P-F1：提前返回前先把已入队的条目（如第 1 步的 AOI 广播）推出去，避免丢失。
                await FlushFanoutBatchAsync().ConfigureAwait(false);
                return true;
            }

            if (allOtherSessionIds.Length > 0)
            {
                // P-F1：入队批量缓冲，与第 1 步及后续补发合并为单条 observer 消息。
                EnqueueFanoutDiff(triggerDiff, allOtherSessionIds);
            }
            else
            {
                // 仅 Spawn 可能走到这里：当前无其他玩家，但新玩家自己的 Spawn 通过 includeNewSession 分支补发。
                _logger.LogDebug(
                    "ZoneShard {ShardId}: [Spawn诊断] Spawn 全广播目标为空。EntityId={EntityId}, " +
                    "AllSubscribersCount={AllSubsCount}。当前场景无其他玩家在线。",
                    this.GetPrimaryKeyLong(), entityId, allSubscribersBeforeFilter.Count);
            }
        }

        // 2) 仅 Spawn：给触发方 session 补发当前所有已存在实体的 Spawn（含触发方自己），
        // 让新玩家立即看到已在场的其他角色，并收到自己的 Spawn delta 以在客户端创建本地玩家实体
        // （SnapshotApplySystem.HandleSpawn 依赖 Identity.OwnerId == LocalPlayerOwnerId 标记 IsLocalPlayer）。
        // 原逻辑跳过触发方自己且要求 _simulatedEntities.Count > 1，导致新玩家永远收不到自己的 Spawn，
        // 客户端本地玩家实体无法创建，InputSendSystem 查询不到实体，上行 InputPacket 链路断裂。
        if (kind == EntityDeltaKind.Spawn && includeNewSession)
        {
            var existingDeltas = new List<EntityDelta>();
            foreach (var kv in _simulatedEntities)
            {
                var e = kv.Value;
                existingDeltas.Add(BuildEntityDelta(kv.Key, e.X, e.Y, e.Z, EntityDeltaKind.Spawn, e.Yaw, e.Nickname, e.Title, BuildAttributeSnapshot(e)));
            }

            if (existingDeltas.Count > 0)
            {
                // 补发全场 Spawn 仅发给新 session，不经过 AOI 过滤；使用触发实体所在 chunk 作为 mortonKey 占位。
                var initialDiff = BuildChunkDiff(existingDeltas.ToArray(), triggerChunkKey, _tickCount);
                var newSessionIds = new long[] { (long)entityId };
                // P-F1：入队批量缓冲，随本次生命周期事件统一 flush。
                EnqueueFanoutDiff(initialDiff, newSessionIds);
            }
        }

        // P-F1：本次生命周期事件的全部条目（AOI 广播 + 全广播 + 新 session 补发）合并为
        // 单条 observer 消息推送，每 observer 仅 1 次跨进程 RPC（原最多 3 次）。
        await FlushFanoutBatchAsync().ConfigureAwait(false);

        return true;
    }

    /// <summary>把实体镜像的权威属性折成下行 State（变化驱动与 Spawn 补发共用同一出口）。</summary>
    private static EntityStateAuthComponent BuildAttributeSnapshot(in SimulatedEntity entity)
    {
        return new EntityStateAuthComponent
        {
            Health = entity.Hp,
            MaxHealth = entity.MaxHp > 0 ? entity.MaxHp : entity.Hp,
            StateBits = entity.EntityStateBits,
            Mana = entity.Mana,
            MaxMana = entity.MaxMana,
            Level = entity.Level,
            Exp = entity.Exp,
            Stamina = entity.Stamina,
            MaxStamina = entity.MaxStamina,
        };
    }

    /// <summary>构造单实体 delta（Spawn/Despawn/Update），统一填充 Identity + Transform。</summary>
    /// <param name="state">随 delta 下发的属性快照；Spawn 必须带（新观察者没有别的补全通道），Despawn 传 null。</param>
    /// <remarks>输入 x/y/z 为 ECS Z-up 坐标（Y=前后, Z=上下），输出 Transform 转换为 Flax Y-up（Y=上下, Z=前后）。</remarks>
    private static EntityDelta BuildEntityDelta(ulong entityId, float x, float y, float z, EntityDeltaKind kind, float yaw = 0f, string? nickname = null, string? title = null, EntityStateAuthComponent? state = null)
    {
        return new EntityDelta
        {
            EntityId = entityId,
            Kind = kind,
            State = state,
            Identity = new NetworkIdentityAuthComponent
            {
                NetworkId = entityId,
                EntityType = EntityTypePlayer,
                OwnerId = entityId,
                Nickname = nickname,
                Title = title,
            },
            Transform = new AuthTransformComponent
            {
                X = x,       // 左右（不变）
                Y = z,       // 上下（ECS Z → Flax Y）
                Z = y,       // 前后（ECS Y → Flax Z）
                Pitch = 0f,
                Yaw = yaw,
                Roll = 0f,
            },
        };
    }

    /// <summary>把 EntityDelta[] 序列化为 WorldChunkDiffPacket，使用传入的 chunkMortonKey 做 AOI 过滤。</summary>
    /// <param name="deltas">要下发的实体增量数组。</param>
    /// <param name="chunkMortonKey">目标 chunk 的 Morton 键。</param>
    /// <param name="serverTick">当前服务端 tick（用于客户端 baseline 跟踪）。0 表示未知。</param>
    private static WorldChunkDiffPacket BuildChunkDiff(EntityDelta[] deltas, ulong chunkMortonKey, long serverTick = 0)
    {
        return new WorldChunkDiffPacket
        {
            ChunkMortonKey = chunkMortonKey,
            DiffSeqEnd = serverTick,
            Payload = MemoryPack.MemoryPackSerializer.Serialize(deltas),
            PayloadCompressed = false,
            PayloadType = WorldChunkDiffPayloadType.EntityDelta,
        };
    }

    /// <summary>
    /// 查找实体所在 chunk 的 Morton 键（P8-8.2）。
    /// 根据 entityId 从 <see cref="_simulatedEntities"/> 查位置并换算为 Morton 键。
    /// 若实体不在模拟表中（例如静态可交互对象），返回 null，调用方应回退到广播给全部订阅者。
    /// </summary>
    /// <param name="entityId">实体 ID（long，兼容 InteractionSyncPacket.InteractableId 等 long 字段）。</param>
    /// <returns>Morton 键；实体不存在时返回 null。</returns>
    private ulong? GetChunkMortonKeyForEntity(long entityId)
    {
        if (_simulatedEntities.TryGetValue((ulong)entityId, out var entity))
        {
            return WorldCoord.ToChunkMortonKey(entity.X, entity.Y, entity.Z);
        }
        return null;
    }

    /// <summary>
    /// 客户端请求 baseline 重传：收到 <see cref="BaselineResyncRequestPacket"/> 后强制下一 tick 下发全量快照。
    /// 服务端收到后无条件强制全量，不报错，客户端短暂等待即恢复同步。
    /// </summary>
    /// <param name="entityId">请求客户端的角色实体 ID（用于日志定位）。</param>
    /// <param name="expectedBaselineTick">客户端期望的 baseline tick。</param>
    /// <param name="clientLastAppliedTick">客户端最后已应用的 baseline tick。</param>
    public Task RequestBaselineResyncAsync(ulong entityId, long expectedBaselineTick, long clientLastAppliedTick)
    {
        _forceFullSnapshotNextTick = true;
        _logger.LogInformation(
            "ZoneShard {ShardId}: 收到实体 {EntityId} baseline 重传请求（Expected={ExpectedTick}, ClientLastApplied={ClientLastTick}），下一 tick 强制全量快照。",
            this.GetPrimaryKeyLong(), entityId, expectedBaselineTick, clientLastAppliedTick);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 记录一次修正并检测修正风暴：某玩家 2 秒内修正次数超阈值时输出结构化告警（限频 10 秒）。
    /// </summary>
    private void RecordCorrectionAndCheckStorm(ulong entityId)
    {
        var nowSec = Environment.TickCount64 / 1000f;
        if (!_correctionStormTrackers.TryGetValue(entityId, out var tracker))
        {
            tracker = new StormTracker { Timestamps = new float[CorrectionStormThreshold] };
        }
        tracker.Timestamps[tracker.Index] = nowSec;
        tracker.Index = (tracker.Index + 1) % CorrectionStormThreshold;
        if (tracker.Count < CorrectionStormThreshold) tracker.Count++;

        if (tracker.Count >= CorrectionStormThreshold)
        {
            var oldest = tracker.Timestamps[tracker.Index % CorrectionStormThreshold];
            if (nowSec - oldest < CorrectionStormWindowSeconds
                && nowSec - tracker.LastAlertSec >= CorrectionStormAlertCooldownSeconds)
            {
                tracker.LastAlertSec = nowSec;
                _logger.LogWarning(
                    "ZoneShard {ShardId}: 修正风暴告警 PlayerId={PlayerId} Count={Count} Window={Window}s",
                    this.GetPrimaryKeyLong(), entityId, CorrectionStormThreshold, CorrectionStormWindowSeconds);
            }
        }
        _correctionStormTrackers[entityId] = tracker;
    }

    /// <inheritdoc />
    public Task<bool> RequestFastTravelAsync(ulong entityId, float x, float y, float z, float yawRadians)
    {
        if (!_simulatedEntities.TryGetValue(entityId, out var entity))
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: 快速旅行失败——实体不存在 EntityId={EntityId}",
                this.GetPrimaryKeyLong(), entityId);
            return Task.FromResult(false);
        }

        // 客户端传 Flax 坐标（X 左右 / Y 上下 / Z 前后），SimWorld 用 ECS 坐标（X 左右 / Y 前后 / Z 上下）
        var ecsX = x;
        var ecsY = z;   // Flax Z → ECS Y
        var ecsZ = y;   // Flax Y → ECS Z

        // 权威位置对齐 + 重置瞬移/漂移基线 + 丢弃传送前的待处理输入
        // （否则那些输入会在新位置继续回放，把玩家又走回原处）
        _simWorld.TeleportTo(entityId, ecsX, ecsY, ecsZ, yawRadians);

        // 同步广播/持久化用的实体镜像
        entity.X = ecsX;
        entity.Y = ecsY;
        entity.Z = ecsZ;
        entity.Vz = 0f;
        entity.Yaw = yawRadians;
        entity.ReportedEndX = ecsX;
        entity.ReportedEndY = ecsY;
        entity.ReportedEndZ = ecsZ;
        entity.PendingInputs?.Clear();
        entity.LeaseExpiry = DateTime.UtcNow + EntityLeaseDuration;
        _simulatedEntities[entityId] = entity;

        // 强制下一 tick 全量快照：静止实体本身靠 6 tick 心跳兜底，传送必须立即下发
        _forceFullSnapshotNextTick = true;

        _logger.LogInformation(
            "ZoneShard {ShardId}: 快速旅行已应用 EntityId={EntityId} Flax=({X:F1},{Y:F1},{Z:F1}) Ecs=({Ex:F1},{Ey:F1},{Ez:F1}) Yaw={Yaw:F2}",
            this.GetPrimaryKeyLong(), entityId, x, y, z, ecsX, ecsY, ecsZ, yawRadians);

        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<TraversalResultPacket> SubmitTraversalRequestAsync(TraversalRequestPacket request)
    {
        var entityId = request.CharacterId;
        var plan = new TraversalPlan
        {
            StartX = request.StartX,
            StartY = request.StartY,
            StartZ = request.StartZ,
            EndX = request.EndX,
            EndY = request.EndY,
            EndZ = request.EndZ,
            Duration = request.Duration,
            ArcHeight = request.ArcHeight,
            EndYaw = request.EndYaw,
            VerticalProfile = request.VerticalProfile,
            ArcProfile = request.ArcProfile,
            LandOnSupport = request.LandOnSupport,
        };

        // 曲线版本不一致时拒绝：两端采样不同曲线会让权威位置与客户端预测持续漂移。
        var reason = request.CurveVersion != TraversalMath.Version
            ? TraversalRejectReason.InvalidNumbers
            : _simWorld.TryBeginTraversal(entityId, plan, _tickCount);

        var entity = _simWorld.GetEntity(entityId);
        var result = new TraversalResultPacket
        {
            CharacterId = request.CharacterId,
            ClientTick = request.ClientTick,
            Accepted = reason == TraversalRejectReason.None,
            Status = (byte)reason,
            EndX = entity?.X ?? request.EndX,
            EndY = entity?.Y ?? request.EndY,
            EndZ = entity?.Z ?? request.EndZ,
            ServerTick = _tickCount,
        };

        if (result.Accepted)
            TraversalRequestsAccepted++;
        else
            TraversalRequestsRejected++;

        return Task.FromResult(result);
    }

    /// <summary>受理的翻越请求数（诊断：客户端"能翻"而服务端计数不动时查这里）。</summary>
    public int TraversalRequestsAccepted { get; private set; }

    /// <summary>拒绝的翻越请求数（与 <see cref="TraversalRequestsAccepted"/> 成对，禁止只记一边）。</summary>
    public int TraversalRequestsRejected { get; private set; }

    /// <inheritdoc />
    public Task SubmitInputAsync(ulong entityId, InputPacket input, float reportedEndX, float reportedEndY, float reportedEndZ)
    {
        // P-F9 未知实体自愈重注册 + 首输入对齐 + 输入入队 + RTT 估计全部委托 SimWorld.SubmitInput
        //（SimWorld 与未来 UE5 DS 共用同一驱动；语义与原实现一致，见 SimWorld.SubmitInput 注释）。
        // RTT 估计在宿主层计算，作为显式参数传入——既保留"高延迟放宽校验阈值"功能，
        // 又使 SimWorld 核心不含墙钟（确定性）。注意：ClientTick 语义不统一（ECS 客户端为帧序号、
        // 部分旧客户端为 Unix 毫秒时间戳），此处按时间戳估算；帧序号时 nowMs-ClientTick 数值巨大，
        // 会被 SimWorld 的 <5000ms 守卫忽略（no-op），两种语义下均安全、不会误放宽阈值。
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var rttMs = input != null ? (float)(nowMs - input.ClientTick) : 0f;

        var autoRegistered = _simWorld.SubmitInput(entityId, input, reportedEndX, reportedEndY, reportedEndZ, rttMs);

        if (autoRegistered)
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: 提交输入到未知实体 {EntityId}，触发 P-F9 自愈重注册（ClientTick={ClientTick}, Pos=({X:F2},{Y:F2},{Z:F2})）。",
                this.GetPrimaryKeyLong(), entityId, input?.ClientTick ?? -1, reportedEndX, reportedEndY, reportedEndZ);

            // SimWorld 已用客户端上报终点重注册；同步到 grain 实体镜像（广播/持久化用）。
            _simulatedEntities[entityId] = new SimulatedEntity
            {
                X = reportedEndX,
                Y = reportedEndY,
                Z = reportedEndZ,
                Vz = 0f,
                Yaw = input?.LookYaw ?? 0f,
                MaxSpeed = input is { MaxSpeed: > 0 } ? input.MaxSpeed : 6f,
                PendingInputs = new List<InputPacket>(),
                LastSyncTick = 0,
                LeaseExpiry = DateTime.UtcNow + EntityLeaseDuration,
            };
            // 强制下一 tick 全量快照（含 Spawn Kind，配合 P-F6），让各客户端重建该实体视野。
            _forceFullSnapshotNextTick = true;
        }
        else if (_simulatedEntities.TryGetValue(entityId, out var existing))
        {
            // 首输入对齐（位置吸附到 reportedEnd）后，同步镜像的权威位置。
            var worldEntity = _simWorld.GetEntity(entityId);
            if (worldEntity is not null)
            {
                existing.X = worldEntity.X;
                existing.Y = worldEntity.Y;
                existing.Z = worldEntity.Z;
                existing.Vz = worldEntity.Vz;
                existing.Yaw = worldEntity.Yaw;
                existing.ReportedEndX = reportedEndX;
                existing.ReportedEndY = reportedEndY;
                existing.ReportedEndZ = reportedEndZ;
                _simulatedEntities[entityId] = existing;
            }
        }

        // 内力镜像：内力消耗/回复都在客户端，服务端只做"转发给队友 HUD"的缓存。
        // 属性变化检测（attributeChanged 含 Mana/MaxMana）会把新值随快照下发。
        if (input is { MaxEnergy: > 0f } && _simulatedEntities.TryGetValue(entityId, out var energyEntity))
        {
            var maxMana = Math.Max(0, (int)MathF.Round(input.MaxEnergy));
            energyEntity.MaxMana = maxMana;
            energyEntity.Mana = Math.Clamp((int)MathF.Round(input.CurrentEnergy), 0, maxMana);
            _simulatedEntities[entityId] = energyEntity;
        }

        return Task.CompletedTask;
    }

    public Task SubmitSkillCastAsync(ulong entityId, int skillId, ulong targetId)
    {
        if (!_simulatedEntities.TryGetValue(entityId, out var entity))
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: 提交技能施放到未知实体 {EntityId}（已忽略）。",
                this.GetPrimaryKeyLong(), entityId);
            return Task.CompletedTask;
        }

        entity.IsCasting = true;
        entity.CastSkillId = skillId;
        entity.CastStartTime = _tickCount;
        entity.CastTargetId = targetId;
        _simulatedEntities[entityId] = entity;

        return Task.CompletedTask;
    }

    public async Task CompleteSkillCastAsync(ulong entityId, float damage, ulong targetId, bool isCritical)
    {
        if (!_simulatedEntities.TryGetValue(entityId, out var entity))
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: 完成技能施放时未知实体 {EntityId}（已忽略）。",
                this.GetPrimaryKeyLong(), entityId);
            return;
        }

        var skillId = entity.CastSkillId;

        entity.IsCasting = false;
        entity.CastSkillId = 0;
        entity.CastTargetId = 0;
        entity.CastStartTime = 0;
        _simulatedEntities[entityId] = entity;

        var events = new List<SyncEvent>();

        events.Add(new SyncEvent
        {
            Kind = SyncEventKind.SkillCast,
            SourceEntityId = entityId,
            TargetEntityId = targetId,
            IntValue = skillId,
            FloatValue = 0f,
        });

        if (damage > 0)
        {
            events.Add(new SyncEvent
            {
                Kind = SyncEventKind.Damage,
                SourceEntityId = entityId,
                TargetEntityId = targetId,
                IntValue = (int)damage,
                FloatValue = isCritical ? 1f : 0f,
            });
        }

        if (_simulatedEntities.ContainsKey(targetId) && damage > 0)
        {
            var targetEntity = _simulatedEntities[targetId];
            if (targetEntity.Hp > 0 && targetEntity.Hp - (int)damage <= 0)
            {
                events.Add(new SyncEvent
                {
                    Kind = SyncEventKind.Death,
                    SourceEntityId = entityId,
                    TargetEntityId = targetId,
                    IntValue = 0,
                    FloatValue = 0f,
                });
            }
        }

        var eventPacket = new EventPacket
        {
            ServerTick = _tickCount,
            Events = events.ToArray(),
        };

        await BroadcastEventAsync(eventPacket).ConfigureAwait(false);
    }

    /// <summary>
    /// 广播快照和校正包到已注册的 fanout 观察者。
    /// </summary>
    /// <param name="snapshot">要广播的快照包。</param>
    /// <param name="corrections">校正包列表。</param>
    /// <param name="bypassAoiFilter">全量快照时绕过 per-chunk AOI 过滤，直接广播到所有订阅者。
    /// 修复根因：新玩家加入时仅订阅了出生点附近的 chunk，全量快照中其他 chunk 的实体
    /// 被 per-chunk AOI 过滤静默丢弃，导致新玩家看不到远处的已有角色，已有角色也看不到新玩家
    /// （因为已有玩家的订阅集不一定覆盖新玩家所在 chunk）。全量快照绕过 AOI 确保双向可见。</param>
    private async Task BroadcastSnapshotAsync(SnapshotPacket snapshot, List<CorrectionPacket> corrections, bool bypassAoiFilter = false)
    {
        // 诊断：测量广播执行时间，定位"广播耗时过长导致 tick 跳过"问题
        var broadcastSw = Stopwatch.GetTimestamp();

        // 诊断：前 5 次调用无条件输出详情，定位 fanout 断点（_fanoutObservers 为空？AOI 无订阅者？）
        _broadcastDiagCount++;
        if (_broadcastDiagCount <= 5)
        {
            var firstDeltaChunkKey = 0UL;
            var firstDeltaEntityId = 0UL;
            var firstDeltaTransform = "null";
            // 增强诊断：采样前3个delta的Z值（ECS.Z → Network.Y），验证下坡场景Z值是否正确
            var zSampleBuilder = new System.Text.StringBuilder();
            var zSampleCount = Math.Min(snapshot.Deltas.Length, 3);
            for (int i = 0; i < zSampleCount; i++)
            {
                if (snapshot.Deltas[i].Transform is { } tz)
                    zSampleBuilder.Append($"[E{snapshot.Deltas[i].EntityId}: ECS.Z={tz.Y:F3}]");
            }
            var zSamples = zSampleBuilder.ToString();
            if (zSamples.Length == 0) zSamples = "none";

            if (snapshot.Deltas.Length > 0)
            {
                var d0 = snapshot.Deltas[0];
                firstDeltaEntityId = d0.EntityId;
                if (d0.Transform is { } t0)
                {
                    // 与实际过滤逻辑（L1532）保持一致：Flax Y-up → ECS Z-up 需 Y/Z 互换
                    firstDeltaChunkKey = WorldCoord.ToChunkMortonKey(t0.X, t0.Z, t0.Y);
                    firstDeltaTransform = $"X={t0.X:F2},Y={t0.Y:F2},Z={t0.Z:F2}";
                }
            }
            // 阶段 3.4 降噪：fanout 断点定位诊断改 Debug 级（保留前 5 次限频语义）。
            _logger.LogDebug(
                "[ZoneShardGrain 诊断#{N}] BroadcastSnapshot 入口：Tick={Tick}, BypassAoi={BypassAoi}, Deltas={DeltaCount}, Observers={ObserverCount}, Sessions={SessionCount}, Chunks={ChunkCount}, Entities={EntityCount}, FirstDeltaEntity={EntityId}, FirstDeltaChunkKey=0x{ChunkKey:X16}, FirstDeltaTransform={Transform}, ZSamples={ZSamples}",
                _broadcastDiagCount, _tickCount, bypassAoiFilter, snapshot.Deltas.Length, _fanoutObservers.Count, _aoi.SessionCount, _aoi.ChunkCount, _simulatedEntities.Count, firstDeltaEntityId, firstDeltaChunkKey, firstDeltaTransform, zSamples);
        }

        if (_fanoutObservers.Count == 0)
        {
            LogNoObserverWarn("BroadcastSnapshot");
            return;
        }

        var observers = GetObserversSnapshot();

        // 阶段 3.4 降噪：每 60 tick 链路联通诊断改 Debug 级（可观测性由 horizon.sync.* 指标承担）。
        var isDiagnosticTick = _tickCount % 60 == 0;
        if (isDiagnosticTick)
        {
            _logger.LogDebug(
                "ZoneShard {ShardId}: BroadcastSnapshot 诊断 — Deltas={DeltaCount}, Observers={ObserverCount}, Sessions={SessionCount}, Chunks={ChunkCount}, Entities={EntityCount}",
                this.GetPrimaryKeyLong(), snapshot.Deltas.Length, observers.Length, _aoi.SessionCount, _aoi.ChunkCount, _simulatedEntities.Count);
        }

        // Task 11：按 chunkKey 分组聚合 delta，每个 chunk 一次性序列化推送（N×M RPC → K×M RPC）
        _deltaByChunkBuffer.Clear();
        foreach (var delta in snapshot.Deltas)
        {
            ulong? chunkKey = null;
            if (delta.Transform is { } t)
            {
                // delta.Transform 是 AuthTransformComponent，使用 Flax Y-up 坐标系（X=左右, Y=上下, Z=前后）。
                // AOI 订阅侧（SyncPacketHandler.HandleHandshakeAsync）使用 ECS Z-up 坐标系（X=左右, Y=前后, Z=上下），
                // WorldCoord.ToChunkMortonKey 不做坐标系转换，因此这里必须把 Flax Y-up 还原为 ECS Z-up（Y/Z 互换），
                // 否则 Morton 编码与订阅侧不一致，GetSubscribers 始终返回空，Update delta 全部被静默丢弃，
                // 导致"远程角色 Spawn 能看到但移动/旋转/跳跃不同步"。
                chunkKey = WorldCoord.ToChunkMortonKey(t.X, t.Z, t.Y);
            }
            else
            {
                // Transform 缺失时回退查模拟实体表
                chunkKey = GetChunkMortonKeyForEntity((long)delta.EntityId);
            }

            var effectiveChunkKey = chunkKey ?? 0UL;
            if (!_deltaByChunkBuffer.TryGetValue(effectiveChunkKey, out var chunkDeltaList))
            {
                chunkDeltaList = new List<EntityDelta>();
                _deltaByChunkBuffer[effectiveChunkKey] = chunkDeltaList;
            }
            chunkDeltaList.Add(delta);
        }

        // 按每个 chunk 一次性序列化，累积到 fanout 批量缓冲（P-F1）。
        // 本循环内无 await（受众已拷贝为不可变快照），_deltaByChunkBuffer 可直接遍历，
        // 无需 ToArray 防御并发修改；全部条目累积完后由 FlushFanoutBatchAsync 单次推送。
        foreach (var kv in _deltaByChunkBuffer)
        {
            var effectiveChunkKey = kv.Key;
            var chunkDeltas = kv.Value;

            // 获取该 chunk 的所有订阅者（chunkKey==0 表示无法定位 chunk，回退广播到全部订阅者）
            // 修复：全量快照时绕过 per-chunk AOI 过滤，直接广播到所有订阅者。
            // 根因：新玩家仅订阅出生点附近 chunk，全量快照中其他 chunk 的实体被静默丢弃，
            // 导致新玩家看不到远处已有角色，已有角色也看不到新玩家（双向不可见）。
            IReadOnlyCollection<long> sessionIds;
            if (bypassAoiFilter)
            {
                sessionIds = _aoi.GetAllSubscribers();
            }
            else if (effectiveChunkKey != 0UL)
            {
                sessionIds = _aoi.GetSubscribers(effectiveChunkKey);
            }
            else
            {
                if (_broadcastDiagCount <= 5)
                {
                    _logger.LogDebug(
                        "[ZoneShardGrain 诊断#{N}] BroadcastSnapshot 回退广播到全部订阅者 — ChunkKey=0x{ChunkKey:X16}",
                        _broadcastDiagCount, effectiveChunkKey);
                }
                sessionIds = _aoi.GetAllSubscribers();
            }

            if (sessionIds.Count == 0)
            {
                // 阶段 3.4 降噪：前 5 次无条件输出定位 AOI 无订阅者问题；稳态下静默跳过。
                if (_broadcastDiagCount <= 5)
                {
                    _logger.LogDebug(
                        "[ZoneShardGrain 诊断#{N}] BroadcastSnapshot 跳过 chunk — ChunkKey=0x{ChunkKey:X16}, 无 AOI 订阅者（Sessions={SessionCount}, Chunks={ChunkCount}）",
                        _broadcastDiagCount, effectiveChunkKey, _aoi.SessionCount, _aoi.ChunkCount);
                }
                continue;
            }

            // 一次性序列化该 chunk 的所有 delta
            if (_interestGradeStrategy is null)
            {
                // ── 未注入策略：保持原有 chunk 聚合广播（批量序列化，所有订阅者复用） ──
                // TODO(方案1): chunkDeltas.ToArray() 保留。MemoryPack 不支持序列化数组子段，
                // 且 EntityDelta 是 MemoryPackable struct（非 unmanaged），ReadOnlySpan<T> 重载不适用。
                // 主要分配收益在 byte[]（见下方 _serializeBuffer 复用），EntityDelta[] ToArray 为次要。
                var chunkDeltaArray = chunkDeltas.ToArray();
                // 方案1（plan.md §5）：复用字段级 ArrayBufferWriter，消除 MemoryPack 内部每次 new ArrayBufferWriter
                // + 内部扩容分配。_serializeBuffer.Clear() 重置写入位，复用已分配的内部 buffer。
                // Payload 仍需 ToArray（WorldChunkDiffPacket.Payload 为 byte[]），但 MemoryPack 内部零分配。
                _serializeBuffer.Clear();
                MemoryPack.MemoryPackSerializer.Serialize(_serializeBuffer, chunkDeltaArray);
                var diff = new WorldChunkDiffPacket
                {
                    ChunkMortonKey = effectiveChunkKey,
                    DiffSeqStart = _tickCount,
                    DiffSeqEnd = _tickCount,
                    Payload = _serializeBuffer.WrittenSpan.ToArray(),
                    PayloadType = WorldChunkDiffPayloadType.EntityDelta,
                };

                EnqueueFanoutDiff(diff, sessionIds);
            }
            else
            {
                // ── 已注入兴趣分级策略：per-session 分级裁剪 + 定频（spec 5.5.1.2） ──
                // 近档实体保持高频全量，中/远档降频并裁剪低频字段，保证近距实体平滑度不受远距实体拖累。
                // P-F1：分级结果同样累积到批量缓冲，随本轮快照一次性推送。
                BroadcastGradedChunkAsync(effectiveChunkKey, chunkDeltas, sessionIds, bypassAoiFilter);
            }
        }

        // P-F1：corrections 与 delta 同批累积后单次推送。
        // corrections 是 _correctionBuffer 的引用；本循环内无 await，不存在 tick 交错修改风险，无需 ToArray 快照。
        if (corrections.Count > 0)
        {
            _logger.LogDebug(
                "[Broadcast] 开始广播Correction：Tick={Tick}, CorrectionCount={CorrectionCount}",
                _tickCount, corrections.Count);
        }
        foreach (var correction in corrections)
        {
            // P8-8.2：根据校正目标实体查 chunk key
            var correctionChunkKey = GetChunkMortonKeyForEntity((long)correction.EntityId);
            IReadOnlyCollection<long> correctionSessionIds;
            if (correctionChunkKey.HasValue)
            {
                correctionSessionIds = _aoi.GetSubscribers(correctionChunkKey.Value);
            }
            else
            {
                _logger.LogWarning(
                    "ZoneShard {ShardId}: BroadcastSnapshot correction 无法定位实体 {EntityId} 的 chunk，回退广播到全部订阅者。",
                    this.GetPrimaryKeyLong(), correction.EntityId);
                correctionSessionIds = _aoi.GetAllSubscribers();
            }
            if (correctionSessionIds.Count == 0)
            {
                _logger.LogDebug(
                    "[Broadcast] Correction跳过（无订阅者）：Tick={Tick}, EntityId={EntityId}, Reason={Reason}, DriftMeters={DriftMeters:F3}",
                    _tickCount, correction.EntityId, correction.Reason, correction.DriftMeters);
                continue;
            }

            var correctionPayload = MemoryPack.MemoryPackSerializer.Serialize(correction);

            var eventPacket = new EventPacket
            {
                ServerTick = _tickCount,
                Events = new[]
                {
                    new SyncEvent
                    {
                        Kind = SyncEventKind.Correction,
                        SourceEntityId = correction.EntityId,
                        IntValue = (int)correction.Reason,
                        FloatValue = correction.DriftMeters,
                        Payload = correctionPayload,
                    },
                },
            };

            var eventPayload = MemoryPack.MemoryPackSerializer.Serialize(eventPacket);
            var diff = new WorldChunkDiffPacket
            {
                ChunkMortonKey = correctionChunkKey ?? 0,
                DiffSeqStart = _tickCount,
                DiffSeqEnd = _tickCount,
                Payload = eventPayload,
                PayloadType = WorldChunkDiffPayloadType.Event,
            };

            EnqueueFanoutDiff(diff, correctionSessionIds);
        }

        // P-F1：本轮快照的全部条目（delta + correction）合并为单条消息推给每个 observer。
        await FlushFanoutBatchAsync().ConfigureAwait(false);

        // 阶段 3.4 降噪：广播执行时间诊断。前 10 次输出改 Debug 级；
        // 慢广播（>16.7ms，真实性能告警）保留 Warning——单 tick 超预算会引发 tick 堆积/跳过，是运维必盯信号。
        var broadcastElapsedMs = (Stopwatch.GetTimestamp() - broadcastSw) * 1000.0 / Stopwatch.Frequency;
        if (_broadcastDiagCount <= 10)
        {
            _logger.LogDebug(
                "[ZoneShardGrain 诊断#{N}] BroadcastSnapshot 完成：耗时={ElapsedMs:F2}ms, Tick={Tick}, Deltas={DeltaCount}, Corrections={CorrectionCount}, BypassAoi={BypassAoi}",
                _broadcastDiagCount, broadcastElapsedMs, _tickCount, snapshot.Deltas.Length, corrections.Count, bypassAoiFilter);
        }
        else if (broadcastElapsedMs > 16.7)
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: BroadcastSnapshot 慢广播：耗时={ElapsedMs:F2}ms（>16.7ms），Tick={Tick}, Deltas={DeltaCount}, Corrections={CorrectionCount}",
                this.GetPrimaryKeyLong(), broadcastElapsedMs, _tickCount, snapshot.Deltas.Length, corrections.Count);
        }
    }

    /// <summary>
    /// 兴趣分级路径：对单个 chunk 按"实体与订阅玩家距离"逐 session 分级裁剪并定频后下发（spec 5.5.1.2）。
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    ///   <item>近档实体：保留全量字段，维持高频（<c>NearSnapshotHz</c>）。</item>
    ///   <item>中档实体：裁剪低频字段（Animation/State 等非位置类），按 <c>MidSnapshotHz</c> 定频。</item>
    ///   <item>远档实体：裁剪低频字段，按 <c>FarSnapshotHz</c> 最低频下发（心跳下限由既有 6 tick 心跳保护兜底）。</item>
    /// </list>
    /// 全量快照（<paramref name="bypassAoiFilter"/> 或新玩家首次下发）不裁剪、不全频过滤，保证新玩家立即收到完整状态。
    /// </remarks>
    private void BroadcastGradedChunkAsync(
        ulong effectiveChunkKey,
        List<EntityDelta> chunkDeltas,
        IReadOnlyCollection<long> sessionIds,
        bool bypassAoiFilter)
    {
        // 订阅者位置缓存：sessionId == characterId == entityId，从模拟实体表取玩家坐标。
        // 玩家实体可能不在 _simulatedEntities（如测试直连），此时按 0 距离（近档全量）处理。
        foreach (var sessionId in sessionIds)
        {
            var playerX = 0f;
            var playerY = 0f;
            var playerZ = 0f;
            if (_simulatedEntities.TryGetValue((ulong)sessionId, out var player))
            {
                playerX = player.X;
                playerY = player.Y;
                playerZ = player.Z;
            }

            if (!_gradeLastSentTickBySession.TryGetValue(sessionId, out var lastSentByEntity))
            {
                lastSentByEntity = new Dictionary<ulong, long>();
                _gradeLastSentTickBySession[sessionId] = lastSentByEntity;
            }

            var trimmed = new List<EntityDelta>(chunkDeltas.Count);
            foreach (var delta in chunkDeltas)
            {
                // Spawn/Despawn 与无位置变更的 delta 必须全量下发（不裁剪、不降频）。
                if (delta.Kind != EntityDeltaKind.Update || delta.Transform is not { } transform)
                {
                    trimmed.Add(delta);
                    continue;
                }

                // 实体与订阅玩家距离（使用实体自身 transform 位置）。
                var dx = transform.X - playerX;
                var dy = transform.Y - playerY;
                var dz = transform.Z - playerZ;
                var distance = MathF.Sqrt(dx * dx + dy * dy + dz * dz);

                var grade = _interestGradeStrategy!.Classify(distance);
                var hz = _interestGradeStrategy.GetSnapshotHz(grade);
                var isFullFields = _interestGradeStrategy.ShouldSendFullFields(grade);

                // 定频过滤：距上次下发未达 60/hz tick 间隔时跳过本 tick（全量快照除外）。
                if (!bypassAoiFilter)
                {
                    var interval = Math.Max(1, 60 / hz);
                    if (lastSentByEntity.TryGetValue(delta.EntityId, out var lastSent)
                        && (_tickCount - lastSent) < interval)
                    {
                        continue;
                    }
                    lastSentByEntity[delta.EntityId] = _tickCount;
                }

                // 字段裁剪：中/远档裁剪低频字段（Animation/State 非位置类）。
                var outDelta = delta;
                if (!isFullFields)
                {
                    outDelta.AnimationState = null;
                    outDelta.State = null;
                }
                trimmed.Add(outDelta);
            }

            if (trimmed.Count == 0) continue;

            var diff = new WorldChunkDiffPacket
            {
                ChunkMortonKey = effectiveChunkKey,
                DiffSeqStart = _tickCount,
                DiffSeqEnd = _tickCount,
                Payload = MemoryPack.MemoryPackSerializer.Serialize(trimmed.ToArray()),
                PayloadType = WorldChunkDiffPayloadType.EntityDelta,
            };

            _singleInputAckSessionArray[0] = sessionId;
            // P-F1：累积到批量缓冲（内部拷贝受众数组，复用数组后续覆写不影响已入队条目），
            // 随本轮快照由 FlushFanoutBatchAsync 一次性推送。
            EnqueueFanoutDiff(diff, _singleInputAckSessionArray);
        }
    }

    /// <summary>
    /// 广播 InputAck 到对应 session。
    /// </summary>
    /// <param name="inputAcks">本 tick 有输入的实体列表（entityId, lastProcessedClientTick）。</param>
    /// <remarks>
    /// 每个实体对应一个独立 session（characterId == entityId），InputAck 只发给该 session。
    /// 通过 EventPacket→WorldChunkDiffPacket(Event) 通道下发，客户端 EventApplySystem 收到后
    /// 反序列化 InputAckPacket 并路由到 InputAckReceiveBuffer + InputSendSystem.OnInputAck。
    /// </remarks>
    private async Task BroadcastInputAckAsync(List<(ulong entityId, long lastProcessedClientTick)> inputAcks)
    {
        if (inputAcks.Count == 0 || _fanoutObservers.Count == 0)
        {
            return;
        }

        var observers = GetObserversSnapshot();
        if (observers.Length == 0)
        {
            return;
        }

        // 修复（集成测试发现的并发 bug）：Orleans await 会释放 grain turn，
        // 计时器触发的 TickAsync 可能在此方法 await 期间执行，
        // 并修改 _inputAckBuffer（Clear + Add），导致 foreach 枚举期间集合被修改 →
        // InvalidOperationException: Collection was modified。
        // 修复方案：在迭代前创建快照，避免枚举期间被并发修改。
        // 此 ToArray 分配是必要的，每个 InputAck 条目仅 16 字节（ulong + long），开销可忽略。
        var inputAckSnapshot = inputAcks.ToArray();

        // P-F1：全部 InputAck 累积到 fanout 批量缓冲，最后合并为单条 observer 消息推送，
        // 将每 tick 的 RPC 次数从 O(有输入玩家数 × observer数) 降为 O(observer数)。
        foreach (var (entityId, lastProcessedClientTick) in inputAckSnapshot)
        {
            // InputAck 是 per-player 的，只发给该 entity 对应的 session。
            // sessionId == characterId == entityId（注册实体时建立的映射）。
            _singleInputAckSessionArray[0] = (long)entityId;

            var inputAckPacket = new InputAckPacket
            {
                LastProcessedClientTick = lastProcessedClientTick,
                ServerTick = _tickCount,
                EchoClientTick = lastProcessedClientTick,
            };

            var eventPacket = new EventPacket
            {
                ServerTick = _tickCount,
                Events = new[]
                {
                    new SyncEvent
                    {
                        Kind = SyncEventKind.InputAck,
                        SourceEntityId = entityId,
                        IntValue = (int)lastProcessedClientTick,
                        Payload = MemoryPack.MemoryPackSerializer.Serialize(inputAckPacket),
                    },
                },
            };

            var diff = new WorldChunkDiffPacket
            {
                ChunkMortonKey = GetChunkMortonKeyForEntity((long)entityId) ?? 0,
                DiffSeqStart = _tickCount,
                DiffSeqEnd = _tickCount,
                Payload = MemoryPack.MemoryPackSerializer.Serialize(eventPacket),
                PayloadType = WorldChunkDiffPayloadType.Event,
            };

            EnqueueFanoutDiff(diff, _singleInputAckSessionArray);
        }

        await FlushFanoutBatchAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 限频输出"无 fanout 观察者"警告（每 10 秒最多一次），避免刷屏。
    /// </summary>
    /// <param name="operation">触发广播的操作名（如 BroadcastSnapshot / BroadcastEntityLifecycle）。</param>
    private void LogNoObserverWarn(string operation)
    {
        var now = DateTime.UtcNow;
        if (now - _lastNoObserverWarnUtc < NoObserverWarnInterval)
            return;

        _lastNoObserverWarnUtc = now;
        _logger.LogWarning(
            "[ZoneShardGrain] {Operation} skipped: no fanout observers subscribed (shard={ShardKey}, sessions={SessionCount}, chunks={ChunkCount}, entities={EntityCount})",
            operation,
            this.GetPrimaryKeyLong(),
            _aoi.SessionCount,
            _aoi.ChunkCount,
            _simulatedEntities.Count);
    }

    private async Task BroadcastEventAsync(EventPacket eventPacket)
    {
        if (_fanoutObservers.Count == 0)
            return;

        // P8-8.2：根据首个事件的 SourceEntityId 查 chunk key，修复硬编码 0 导致 AOI 失效。
        var sourceEntityId = eventPacket.Events.Length > 0
            ? (long)eventPacket.Events[0].SourceEntityId
            : 0;
        var chunkKey = GetChunkMortonKeyForEntity(sourceEntityId);

        IReadOnlyCollection<long> sessionIds;
        if (chunkKey.HasValue)
        {
            sessionIds = _aoi.GetSubscribers(chunkKey.Value);
        }
        else
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: BroadcastEvent 无法定位源实体 {EntityId} 的 chunk，回退广播到全部订阅者。",
                this.GetPrimaryKeyLong(), sourceEntityId);
            sessionIds = _aoi.GetAllSubscribers();
        }

        if (sessionIds.Count == 0) return;

        var diff = new WorldChunkDiffPacket
        {
            ChunkMortonKey = chunkKey ?? 0,
            DiffSeqStart = _tickCount,
            DiffSeqEnd = _tickCount,
            Payload = MemoryPack.MemoryPackSerializer.Serialize(eventPacket),
            PayloadType = WorldChunkDiffPayloadType.Event,
        };

        // P-F1：统一走批量通道（单条事件时与直推等价，但复用同一套快照/异常处理）。
        EnqueueFanoutDiff(diff, sessionIds);
        await FlushFanoutBatchAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task GenerateInteractionSync(int slotIdx, long interactableId, long interactorId, byte stateBits, long serverTick)
    {
        // P8-8.5：交互槽状态转换校验，防止重复占用 / 非法释放。
        var slotKey = (interactableId, slotIdx);

        if ((stateBits & InteractionStateStart) != 0)
        {
            // Start：校验槽位是否空闲
            if (_interactionSlots.TryGetValue(slotKey, out var existing)
                && existing.interactorId != interactorId
                && (existing.stateBits & (InteractionStateEnd | InteractionStateStolen)) == 0)
            {
                // 槽位已被其他交互者占用且未结束
                _logger.LogWarning(
                    "ZoneShard {ShardId}: 拒绝交互同步 — 槽位 ({InteractableId},{SlotIdx}) 已被 {ExistingInteractorId} 占用（stateBits=0x{ExistingState:X2}），当前请求者 {InteractorId}。",
                    this.GetPrimaryKeyLong(), interactableId, slotIdx, existing.interactorId, existing.stateBits, interactorId);
                return;
            }
            // 占用/更新槽位
            _interactionSlots[slotKey] = (interactorId, stateBits);
        }
        else if ((stateBits & (InteractionStateEnd | InteractionStateStolen)) != 0)
        {
            // End 或 Stolen：清理槽位
            if (_interactionSlots.TryGetValue(slotKey, out var existing))
            {
                if (existing.interactorId != interactorId && (stateBits & InteractionStateStolen) == 0)
                {
                    // 非抢占式结束但请求者与占用者不一致
                    _logger.LogWarning(
                        "ZoneShard {ShardId}: 交互结束请求者 {InteractorId} 与槽位 ({InteractableId},{SlotIdx}) 占用者 {ExistingInteractorId} 不一致。",
                        this.GetPrimaryKeyLong(), interactorId, interactableId, slotIdx, existing.interactorId);
                }
                _interactionSlots.Remove(slotKey);
            }
        }

        var packet = new InteractionSyncPacket
        {
            SlotIdx = slotIdx,
            InteractableId = interactableId,
            InteractorId = interactorId,
            StateBits = stateBits,
            ServerTick = serverTick != 0 ? serverTick : _tickCount,
        };

        await BroadcastInteractionSyncAsync(packet).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SetClientTargetAsync(ulong characterId, ulong targetId, byte targetKind)
    {
        if (characterId == 0)
        {
            return;
        }

        if (targetId != 0 && !await HasEntityAsync(targetId))
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: 目标选中校验失败 — 目标实体 {TargetId} 不在本分片。CharacterId={CharacterId}",
                this.GetPrimaryKeyLong(), targetId, characterId);
            return;
        }

        if (targetId == 0)
        {
            _clientTargets.Remove(characterId);
        }
        else
        {
            _clientTargets[characterId] = (targetId, targetKind);
        }

        var packet = new TargetStatePacket
        {
            CharacterId = characterId,
            TargetId = targetId,
            TargetKind = targetKind,
            ServerTick = _tickCount,
        };

        await BroadcastTargetStateAsync(packet).ConfigureAwait(false);
    }

    /// <summary>
    /// v18：广播目标选中状态（AOI：按选中者所在 chunk 查订阅者，查不到回退全部订阅者）。
    /// </summary>
    private async Task BroadcastTargetStateAsync(TargetStatePacket packet)
    {
        if (_fanoutObservers.Count == 0)
        {
            LogNoObserverWarn("BroadcastTargetState");
            return;
        }

        var chunkKey = GetChunkMortonKeyForEntity((long)packet.CharacterId);
        IReadOnlyCollection<long> sessionIds = chunkKey.HasValue
            ? _aoi.GetSubscribers(chunkKey.Value)
            : _aoi.GetAllSubscribers();

        if (sessionIds.Count == 0)
        {
            return;
        }

        var diff = new WorldChunkDiffPacket
        {
            ChunkMortonKey = chunkKey ?? 0,
            DiffSeqStart = _tickCount,
            DiffSeqEnd = _tickCount,
            Payload = MemoryPack.MemoryPackSerializer.Serialize(packet),
            PayloadType = WorldChunkDiffPayloadType.TargetState,
        };

        EnqueueFanoutDiff(diff, sessionIds);
        await FlushFanoutBatchAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Task B.5.4：触发动画 Montage 事件（开始/结束），写入待下发队列，由下次 TickAsync 下发。
    /// </summary>
    /// <param name="entityId">目标实体 ID。</param>
    /// <param name="montageId">Montage 资源 ID（0 表示停止当前 Montage）。</param>
    /// <param name="animInstanceId">动画实例 ID。</param>
    /// <param name="playRate">播放速率。</param>
    /// <param name="isLooping">是否循环。</param>
    public Task TriggerMontageAsync(ulong entityId, uint montageId, uint animInstanceId, float playRate = 1f, bool isLooping = false)
    {
        if (!_simulatedEntities.TryGetValue(entityId, out var entity))
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: TriggerMontage 到未知实体 {EntityId}（已忽略）。",
                this.GetPrimaryKeyLong(), entityId);
            return Task.CompletedTask;
        }

        entity.PendingAnimationEvents ??= new Queue<AnimationStateAuthComponent>();
        entity.PendingAnimationEvents.Enqueue(new AnimationStateAuthComponent
        {
            AnimMontageId = montageId,
            AnimInstanceId = animInstanceId,
            PlayRate = playRate,
            TimePosition = 0f,
            IsLooping = isLooping,
        });

        // 更新实体当前动画状态
        entity.AnimMontageId = montageId;
        entity.AnimInstanceId = animInstanceId;
        entity.PlayRate = playRate;
        entity.IsLooping = isLooping;

        _simulatedEntities[entityId] = entity;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Task B.5.3：更新角色扩展属性（Mana/Level/Exp/Stamina 等），变化将在下次 TickAsync 通过 EntityState 下发。
    /// </summary>
    /// <param name="entityId">目标实体 ID。</param>
    /// <param name="mana">当前法力值（-1 表示不更新）。</param>
    /// <param name="maxMana">最大法力值（-1 表示不更新）。</param>
    /// <param name="level">等级（-1 表示不更新）。</param>
    /// <param name="exp">经验值（-1 表示不更新）。</param>
    /// <param name="stamina">当前体力值（-1 表示不更新）。</param>
    /// <param name="maxStamina">最大体力值（-1 表示不更新）。</param>
    /// <param name="hp">当前生命值（-1 表示不更新）。</param>
    /// <param name="maxHp">最大生命值（-1 表示不更新）。</param>
    /// <param name="stateBits">状态位掩码（uint.MaxValue 表示不更新）。</param>
    public Task UpdateCharacterAttributesAsync(
        ulong entityId,
        int mana = -1, int maxMana = -1,
        int level = -1, long exp = -1,
        int stamina = -1, int maxStamina = -1,
        int hp = -1, int maxHp = -1,
        uint stateBits = uint.MaxValue,
        string? nickname = null,
        string? title = null)
    {
        if (!_simulatedEntities.TryGetValue(entityId, out var entity))
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: UpdateCharacterAttributes 到未知实体 {EntityId}（已忽略）。",
                this.GetPrimaryKeyLong(), entityId);
            return Task.CompletedTask;
        }

        if (mana >= 0) entity.Mana = mana;
        if (maxMana >= 0) entity.MaxMana = maxMana;
        if (level >= 0) entity.Level = level;
        if (exp >= 0) entity.Exp = exp;
        if (stamina >= 0) entity.Stamina = stamina;
        if (maxStamina >= 0) entity.MaxStamina = maxStamina;
        if (hp >= 0) entity.Hp = hp;
        if (maxHp >= 0) entity.MaxHp = maxHp;
        if (stateBits != uint.MaxValue) entity.EntityStateBits = stateBits;
        // 昵称随 Identity 于 Spawn 下发；此处仅缓存到权威实体状态，供后续 spawn 广播读取。
        if (!string.IsNullOrEmpty(nickname)) entity.Nickname = nickname;
        // 称号同上：仅在有值时覆盖，避免"未佩戴"把已缓存称号冲掉。
        if (!string.IsNullOrEmpty(title)) entity.Title = title;

        _simulatedEntities[entityId] = entity;
        return Task.CompletedTask;
    }

    /// <summary>
    /// 激活恢复后，从 CharacterGrain（RPG 权威）重新拉取实体权威属性，纠正持久化快照中的陈旧 HP/Level 等。
    /// 复用 <see cref="ICharacterGrain.OnEnterZoneAsync"/>（推送权威属性 + 记录所在 shard）。
    /// </summary>
    private async Task RefreshAttributesFromAuthorityAsync(ulong entityId)
    {
        try
        {
            await GrainFactory
                .GetGrain<ICharacterGrain>((long)entityId)
                .OnEnterZoneAsync(this.GetPrimaryKeyLong())
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex,
                "ZoneShard {ShardId}: 激活时从 CharacterGrain 刷新实体 {EntityId} 属性失败（保留持久化兜底值）。",
                this.GetPrimaryKeyLong(), entityId);
        }
    }

    /// <summary>
    /// Task B.5.2：更新角色移动状态（移动模式/水平速度），由移动校验或技能击退等逻辑调用。
    /// </summary>
    /// <param name="entityId">目标实体 ID。</param>
    /// <param name="mode">移动模式。</param>
    /// <param name="velX">水平速度 X。</param>
    /// <param name="velY">水平速度 Y。</param>
    public Task UpdateMovementStateAsync(ulong entityId, MovementMode mode, float velX, float velY)
    {
        if (!_simulatedEntities.TryGetValue(entityId, out var entity))
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: UpdateMovementState 到未知实体 {EntityId}（已忽略）。",
                this.GetPrimaryKeyLong(), entityId);
            return Task.CompletedTask;
        }

        entity.MovementMode = mode;
        entity.VelocityXZ_X = velX;
        entity.VelocityXZ_Y = velY;
        _simulatedEntities[entityId] = entity;
        return Task.CompletedTask;
    }

    // ===========================================================================
    // Task C.4：场景对象状态管理
    // ===========================================================================

    /// <inheritdoc />
    public async Task<bool> HandleSceneObjectInteract(ulong interactorId, ulong objectId, uint intentBits)
    {
        // 校验：interactorId 非 0
        if (interactorId == 0)
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: 场景对象交互校验失败 — interactorId 为 0。ObjectId={ObjectId}",
                this.GetPrimaryKeyLong(), objectId);
            return false;
        }

        if (objectId == 0)
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: 场景对象交互校验失败 — objectId 为 0。InteractorId={InteractorId}",
                this.GetPrimaryKeyLong(), interactorId);
            return false;
        }

        // 查找或创建场景对象状态
        if (!_sceneObjectStates.TryGetValue(objectId, out var state))
        {
            // 未注册的对象：首次交互时创建默认状态（ObjectType=Chest, StateBits=0）
            state = new SceneObjectStateData
            {
                ObjectId = objectId,
                ShardKey = this.GetPrimaryKeyLong(),
                ObjectType = SceneObjectType.Chest,
                StateBits = 0,
                CooldownEndTick = 0,
                OwnerCharacterId = 0,
            };
            _sceneObjectStates[objectId] = state;
        }

        // Task C.4.2：校验冷却（对比 CooldownEndTick 与当前 tick）
        if (state.CooldownEndTick > _tickCount)
        {
            _logger.LogDebug(
                "ZoneShard {ShardId}: 场景对象 {ObjectId} 冷却中，剩余 {Remaining} tick。InteractorId={InteractorId}",
                this.GetPrimaryKeyLong(), objectId, state.CooldownEndTick - _tickCount, interactorId);
            return false;
        }

        // Task C.4.2：校验归属（OwnerCharacterId 为 0 或等于 interactorId）
        if (state.OwnerCharacterId != 0 && state.OwnerCharacterId != interactorId)
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: 场景对象 {ObjectId} 归属不匹配 — 当前归属 {Owner}, 请求者 {Interactor}",
                this.GetPrimaryKeyLong(), objectId, state.OwnerCharacterId, interactorId);
            return false;
        }

        // Task C.4.2：校验状态合法性（intentBits 仅允许低 4 位，且不能同时设置互斥位）
        // 简单策略：intentBits 直接作为新的 StateBits，但需过滤非法位
        uint newStateBits = intentBits & SceneObjectStateBits.StateMask;
        if (newStateBits == 0)
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: 场景对象 {ObjectId} 状态位为 0（无有效意图）。InteractorId={InteractorId}",
                this.GetPrimaryKeyLong(), objectId, interactorId);
            return false;
        }

        // 更新状态
        state.StateBits = newStateBits;
        state.OwnerCharacterId = interactorId;
        // 默认冷却 300 tick（约 5 秒 @ 60Hz）；宝箱开启/门激活等关键事件由调用方覆盖
        state.CooldownEndTick = _tickCount + 300;
        state.UpdatedAt = DateTime.UtcNow;
        _sceneObjectStates[objectId] = state;

        // 构造 SceneObjectSyncPacket 并广播
        var packet = new SceneObjectSyncPacket
        {
            ObjectId = objectId,
            StateBits = state.StateBits,
            CooldownEndTick = state.CooldownEndTick,
            OwnerCharacterId = state.OwnerCharacterId,
            HasTransform = false,
            ServerTick = _tickCount,
        };

        await BroadcastSceneObjectSyncAsync(packet, objectId).ConfigureAwait(false);

        // Task C.5.5：关键事件即时落盘（宝箱开启/任务门激活等状态位变化）
        if (_sceneObjectPersistence is not null &&
            (SceneObjectStateBits.HasOpened(newStateBits) || SceneObjectStateBits.HasActivated(newStateBits)))
        {
            _ = SaveSingleSceneObjectStateAsync(state);
        }

        _logger.LogInformation(
            "ZoneShard {ShardId}: 场景对象 {ObjectId} 交互成功。InteractorId={InteractorId}, StateBits=0x{StateBits:X2}",
            this.GetPrimaryKeyLong(), objectId, interactorId, newStateBits);

        return true;
    }

    /// <summary>
    /// Task C.5.5：单个场景对象状态即时落盘（fire-and-forget，异常不回传给调用方）。
    /// </summary>
    private async Task SaveSingleSceneObjectStateAsync(SceneObjectStateData state)
    {
        if (_sceneObjectPersistence is null) return;
        try
        {
            await _sceneObjectPersistence.SaveSingleAsync(state.ShardKey, state);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "ZoneShard {ShardId}: 场景对象 {ObjectId} 即时落盘失败。",
                state.ShardKey, state.ObjectId);
        }
    }

    // ===========================================================================
    // Task D.3：Snapshot 增量压缩
    // ===========================================================================

    /// <summary>
    /// Task D.3.2：构造增量快照（仅含与 baseline 不同的 EntityDelta）。
    /// <para>
    /// 遍历 currentDeltas，与 baseline.Deltas 按 EntityId 比对，
    /// 仅保留 Transform/State/MovementState/AnimationState 字段有变化的 EntityDelta。
    /// 设置 BaselineTick = baseline.ServerTick，客户端据此查找本地缓存的全量快照进行重建。
    /// </para>
    /// 此重载保留用于单元测试（直接传入构造的 baseline 快照）。生产路径调用
    /// <see cref="BuildDeltaSnapshotCore"/> 直接传 <see cref="_lastSnapshotDict"/>，避免 O(N) 重建字典。
    /// </summary>
    /// <param name="baseline">上一次的完整状态快照（_lastSnapshot，BaselineTick=0）。</param>
    /// <param name="currentDeltas">当前 tick 的全量 EntityDelta 列表。</param>
    /// <returns>增量快照（仅含变化实体）。</returns>
    internal SnapshotPacket BuildDeltaSnapshot(SnapshotPacket baseline, List<EntityDelta> currentDeltas)
    {
        // 以 EntityId 为键构建 baseline 查找表（测试路径，每次重建；生产路径用 _lastSnapshotDict 避免）
        var baselineDict = _baselineDictBuffer; baselineDict.Clear();
        foreach (var d in baseline.Deltas)
            baselineDict[d.EntityId] = d;
        return BuildDeltaSnapshotCore(baselineDict, baseline.ServerTick, currentDeltas);
    }

    /// <summary>
    /// 方案5（plan.md §5）：构造增量快照的核心实现，直接接收 baseline 字典，避免 O(N) 重建。
    /// 生产路径由 TickAsync 调用，传入持久维护的 <see cref="_lastSnapshotDict"/>。
    /// </summary>
    /// <param name="baselineDict">baseline 的 EntityId → EntityDelta 查找表（生产路径为 _lastSnapshotDict）。</param>
    /// <param name="baselineServerTick">baseline 的 ServerTick（用于设置返回快照的 BaselineTick）。</param>
    /// <param name="currentDeltas">当前 tick 的全量 EntityDelta 列表。</param>
    /// <returns>增量快照（仅含变化实体）。</returns>
    internal SnapshotPacket BuildDeltaSnapshotCore(
        Dictionary<ulong, EntityDelta> baselineDict,
        long baselineServerTick,
        List<EntityDelta> currentDeltas)
    {
        // Task 10.4/10.5：复用字段级缓冲，避免每次增量快照分配 List
        var changedDeltas = _changedDeltasBuffer; changedDeltas.Clear();

        foreach (var current in currentDeltas)
        {
            if (baselineDict.TryGetValue(current.EntityId, out var baseDelta))
            {
                // 修复（莫名离线/闪现/不动 — 心跳被增量比对过滤）：
                // 服务端 TickAsync 中 updateHeartbeatDue（每 6 tick=100ms）使静止实体进入 deltas，
                // 但原实现 EntityDeltaChanged 对位置未变的静止实体返回 false → 心跳 delta 被过滤，
                // 客户端收不到静止实体的任何 delta → TimeSinceLastSnapshot 累积 → 状态转为 Idle/Stale →
                // "不动"；恢复移动时位置突变 → "闪现"。
                //
                // 修复：心跳保护 — 若该实体距上次被纳入快照已超过 6 tick（100ms，与服务端心跳间隔一致），
                // 强制纳入增量，绕过 EntityDeltaChanged 比对。这确保客户端每 100ms 收到一次静止实体的 delta，
                // 重置 TimeSinceLastSnapshot，保持 Active 状态。
                // 副作用：每秒每个静止实体增加 10 个 delta（约 1KB），100 个静止实体 = 100KB/s = 800Kbps，可接受。
                const long HeartbeatProtectionTicks = 6;
                if (baseDelta.Transform is { } bt && current.Transform is { } ct
                    && ct.ServerTick - bt.ServerTick >= HeartbeatProtectionTicks)
                {
                    changedDeltas.Add(current);
                    continue;
                }

                // 仅当关键字段变化超过阈值时纳入增量
                if (EntityDeltaChanged(baseDelta, current))
                    changedDeltas.Add(current);
            }
            else
            {
                // baseline 中没有的实体（新 Spawn）必须包含
                changedDeltas.Add(current);
            }
        }

        return new SnapshotPacket
        {
            ServerTick = _tickCount,
            BaselineTick = baselineServerTick,
            Deltas = changedDeltas.ToArray(),
        };
    }

    /// <summary>
    /// Task D.3.2：比较两个 EntityDelta 的关键字段是否变化。
    /// 位置变化阈值 0.01f（避免浮点抖动频繁触发增量），
    /// 属性变化阈值 1（整数差异≥1 即认为变化），
    /// 动画状态事件驱动（任何变化都算）。
    /// </summary>
    /// <param name="baseline">基线 EntityDelta。</param>
    /// <param name="current">当前 EntityDelta。</param>
    /// <returns>true 表示有显著变化（应纳入增量）；false 表示可忽略。</returns>
    internal static bool EntityDeltaChanged(EntityDelta baseline, EntityDelta current)
    {
        // Transform 比对（位置/旋转，阈值 0.01）
        if (baseline.Transform is { } bt && current.Transform is { } ct)
        {
            if (MathF.Abs(bt.X - ct.X) > 0.01f ||
                MathF.Abs(bt.Y - ct.Y) > 0.01f ||
                MathF.Abs(bt.Z - ct.Z) > 0.01f ||
                MathF.Abs(bt.Pitch - ct.Pitch) > 0.01f ||
                MathF.Abs(bt.Yaw - ct.Yaw) > 0.01f ||
                MathF.Abs(bt.Roll - ct.Roll) > 0.01f)
                return true;
        }
        else if (baseline.Transform is null && current.Transform is not null)
        {
            return true; // Transform 从无到有
        }

        // State 比对（Health/Mana/Level 等，整数差异≥1 即变化）
        if (baseline.State is { } bs && current.State is { } cs)
        {
            if (bs.Health != cs.Health ||
                bs.MaxHealth != cs.MaxHealth ||
                bs.StateBits != cs.StateBits ||
                bs.Mana != cs.Mana ||
                bs.MaxMana != cs.MaxMana ||
                bs.Level != cs.Level ||
                bs.Exp != cs.Exp ||
                bs.Stamina != cs.Stamina ||
                bs.MaxStamina != cs.MaxStamina)
                return true;
        }
        else if (baseline.State is null && current.State is not null)
        {
            return true;
        }

        // MovementState 比对（移动模式/速度/落地标志）
        if (baseline.MovementState is { } bm && current.MovementState is { } cm)
        {
            if (bm.MovementMode != cm.MovementMode ||
                bm.VelocityXZ_X != cm.VelocityXZ_X ||
                bm.VelocityXZ_Y != cm.VelocityXZ_Y ||
                bm.IsGrounded != cm.IsGrounded)
                return true;
        }
        else if (baseline.MovementState is null && current.MovementState is not null)
        {
            return true;
        }

        // AnimationState 比对（事件驱动，任何字段变化都算）
        if (baseline.AnimationState is { } ba && current.AnimationState is { } ca)
        {
            if (ba.AnimMontageId != ca.AnimMontageId ||
                ba.AnimInstanceId != ca.AnimInstanceId ||
                ba.PlayRate != ca.PlayRate ||
                ba.IsLooping != ca.IsLooping)
                return true;
        }
        else if (baseline.AnimationState is null && current.AnimationState is not null)
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Task C.4.3：广播场景对象状态同步包到 AOI 订阅者。
    /// 查询 objectId 所在 chunk 的 MortonKey（若对象在 _sceneObjectStates 中有 Transform 信息则用之，
    /// 否则回退广播到全部订阅者），经现有 fanout 观察者推送。
    /// </summary>
    private async Task BroadcastSceneObjectSyncAsync(SceneObjectSyncPacket packet, ulong objectId)
    {
        if (_fanoutObservers.Count == 0)
        {
            LogNoObserverWarn("BroadcastSceneObjectSync");
            return;
        }

        // 查询 objectId 的位置以确定 chunk key
        // 场景对象通常不在 _simulatedEntities 中（静态世界对象），此时回退广播到全部订阅者
        ulong? chunkKey = null;
        if (_sceneObjectStates.TryGetValue(objectId, out var objState))
        {
            // 若场景对象有 Transform 数据，使用其位置计算 chunk key
            if (objState.TransformX != 0f || objState.TransformY != 0f || objState.TransformZ != 0f)
            {
                chunkKey = WorldCoord.ToChunkMortonKey(objState.TransformX, objState.TransformY, objState.TransformZ);
            }
        }

        IReadOnlyCollection<long> sessionIds;
        if (chunkKey.HasValue)
        {
            sessionIds = _aoi.GetSubscribers(chunkKey.Value);
        }
        else
        {
            _logger.LogDebug(
                "ZoneShard {ShardId}: 场景对象 {ObjectId} 无 Transform 信息，回退广播到全部订阅者。",
                this.GetPrimaryKeyLong(), objectId);
            sessionIds = _aoi.GetAllSubscribers();
        }

        if (sessionIds.Count == 0) return;

        var diff = new WorldChunkDiffPacket
        {
            ChunkMortonKey = chunkKey ?? 0,
            DiffSeqStart = _tickCount,
            DiffSeqEnd = _tickCount,
            Payload = MemoryPack.MemoryPackSerializer.Serialize(packet),
            PayloadType = WorldChunkDiffPayloadType.SceneObjectSync, // Task C.4：场景对象专用载荷类型（客户端按 PayloadType 解码）
        };

        // P-F1：统一走批量通道。
        EnqueueFanoutDiff(diff, sessionIds);
        await FlushFanoutBatchAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Task C.4：注册场景对象到本分片（初始化时由上层调用，填充 _sceneObjectStates）。
    /// </summary>
    /// <param name="objectId">场景对象 ID。</param>
    /// <param name="objectType">对象类型。</param>
    /// <param name="initialStateBits">初始状态位。</param>
    /// <param name="transformX">初始位置 X（0 表示无 Transform）。</param>
    /// <param name="transformY">初始位置 Y。</param>
    /// <param name="transformZ">初始位置 Z。</param>
    public Task RegisterSceneObjectAsync(ulong objectId, SceneObjectType objectType, uint initialStateBits,
        float transformX = 0f, float transformY = 0f, float transformZ = 0f)
    {
        var state = new SceneObjectStateData
        {
            ObjectId = objectId,
            ShardKey = this.GetPrimaryKeyLong(),
            ObjectType = objectType,
            StateBits = initialStateBits,
            CooldownEndTick = 0,
            OwnerCharacterId = 0,
            TransformX = transformX,
            TransformY = transformY,
            TransformZ = transformZ,
            UpdatedAt = DateTime.UtcNow,
        };
        _sceneObjectStates[objectId] = state;

        _logger.LogInformation(
            "ZoneShard {ShardId}: 注册场景对象 {ObjectId} 类型={Type} 状态=0x{StateBits:X2}",
            this.GetPrimaryKeyLong(), objectId, objectType, initialStateBits);

        return Task.CompletedTask;
    }

    /// <summary>
    /// 广播交互槽状态同步包到已注册的 fanout 观察者（阶段 5）。
    /// 参照 <see cref="BroadcastEventAsync"/> 模式：将 <see cref="InteractionSyncPacket"/> 序列化进
    /// <see cref="WorldChunkDiffPacket.Payload"/>，通过现有 <see cref="IZoneShardFanoutObserver.OnChunkDiffAsync"/>
    /// 推送给 AOI 兴趣集内的玩家，复用 AOI 订阅过滤机制。
    /// </summary>
    /// <param name="packet">待广播的交互槽状态同步包。</param>
    private async Task BroadcastInteractionSyncAsync(InteractionSyncPacket packet)
    {
        if (_fanoutObservers.Count == 0)
        {
            LogNoObserverWarn("BroadcastInteractionSync");
            return;
        }

        // P8-8.2：根据可交互对象的位置查 chunk key，修复硬编码 0 导致 AOI 失效。
        // 可交互对象可能不在 _simulatedEntities 中（静态世界对象），此时回退广播到全部订阅者。
        var chunkKey = GetChunkMortonKeyForEntity(packet.InteractableId);

        IReadOnlyCollection<long> sessionIds;
        if (chunkKey.HasValue)
        {
            sessionIds = _aoi.GetSubscribers(chunkKey.Value);
        }
        else
        {
            _logger.LogWarning(
                "ZoneShard {ShardId}: 交互对象 {InteractableId} 不在模拟实体表中，回退广播到全部订阅者。",
                this.GetPrimaryKeyLong(), packet.InteractableId);
            sessionIds = _aoi.GetAllSubscribers();
        }

        if (sessionIds.Count == 0) return;

        var diff = new WorldChunkDiffPacket
        {
            ChunkMortonKey = chunkKey ?? 0,
            DiffSeqStart = _tickCount,
            DiffSeqEnd = _tickCount,
            Payload = MemoryPack.MemoryPackSerializer.Serialize(packet),
            PayloadType = WorldChunkDiffPayloadType.InteractionSync,
        };

        // P-F1：统一走批量通道（推送失败由 FlushFanoutBatchAsync 统一限频记日志）。
        EnqueueFanoutDiff(diff, sessionIds);
        await FlushFanoutBatchAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// tick 模拟期间追踪实体位置/速度的内部状态结构体。
    /// Task B.5：扩展移动状态/动画状态/扩展属性字段及上一 tick 变化检测追踪。
    /// </summary>
    internal struct SimulatedEntity
    {
        /// <summary>实体最后已知权威位置 X。</summary>
        public float X;
        /// <summary>实体最后已知权威位置 Y。</summary>
        public float Y;
        /// <summary>实体最后已知权威位置 Z。</summary>
        public float Z;
        /// <summary>实体 Z 方向速度。</summary>
        public float Vz;
        /// <summary>实体水平朝向（Yaw，弧度）。</summary>
        public float Yaw;
        /// <summary>实体最大水平速度（米/秒）。</summary>
        public float MaxSpeed;
        /// <summary>待处理的输入包队列。</summary>
        public List<InputPacket> PendingInputs;
        /// <summary>Task 10.3：PendingInputs 复用缓冲（懒初始化），避免每 tick ToArray 分配。</summary>
        public InputPacket[]? PendingInputBuffer;
        /// <summary>最后一次同步的服务器 tick。</summary>
        public long LastSyncTick;
        /// <summary>最后处理的客户端 tick（用于检测输入间隙，与 LastSyncTick 服务端 tick 语义不同）。</summary>
        public long LastProcessedClientTick;
        /// <summary>
        /// 实体租约过期时间（UTC）。<br/>
        /// 网关每 20 秒调用 <see cref="ZoneShardGrain.RenewLeaseAsync"/> 续约。<br/>
        /// 超过此时间未续约的实体将被视为孤儿实体（网关崩溃/断线未清理），
        /// 由 TickAsync 自动注销并广播 Despawn。
        /// </summary>
        public DateTime LeaseExpiry;
        /// <summary>客户端报告的终点 X。</summary>
        public float ReportedEndX;
        /// <summary>客户端报告的终点 Y。</summary>
        public float ReportedEndY;
        /// <summary>客户端报告的终点 Z。</summary>
        public float ReportedEndZ;
        public bool IsGrounded;
        public int JumpCount;
        public bool IsCasting;
        public int CastSkillId;
        public long CastStartTime;
        public ulong CastTargetId;
        public int Hp;

        // ===== Task B.5：移动状态字段（MovementStateAuthComponent） =====
        /// <summary>当前移动模式（Walk/Run/Jump/Fall/Swim/Crouch）。</summary>
        public MovementMode MovementMode;
        /// <summary>水平速度 X 分量（世界坐标系）。</summary>
        public float VelocityXZ_X;
        /// <summary>水平速度 Y 分量（世界坐标系）。</summary>
        public float VelocityXZ_Y;

        // ===== Task B.5：扩展属性字段（EntityStateAuthComponent 扩展） =====
        public int MaxHp;
        public int Mana;
        public int MaxMana;
        public int Level;
        public long Exp;
        public int Stamina;
        public int MaxStamina;
        public uint EntityStateBits;

        /// <summary>角色昵称（玩家实体；NPC 为 null）。随 Identity 于 Spawn 下发给 AOI 客户端。</summary>
        public string? Nickname;

        /// <summary>角色称号名（null/空 = 未佩戴）。随 Identity 于 Spawn 下发给 AOI 客户端。</summary>
        public string? Title;

        // ===== Task B.5：动画状态字段（AnimationStateAuthComponent） =====
        public uint AnimMontageId;
        public uint AnimInstanceId;
        public float PlayRate;
        public float TimePosition;
        public bool IsLooping;

        // ===== Task B.5：上一 tick 变化检测追踪 =====
        public MovementMode PrevMovementMode;
        public bool PrevIsGrounded;
        public float PrevVelocityXZ_X;
        public float PrevVelocityXZ_Y;
        // 权威 Prev 位置/Vz 由 SimWorld 持有（加速度/瞬移检测在 SimWorld.Step 内）。
        public int PrevMana;
        public int PrevLevel;
        public long PrevExp;
        public int PrevStamina;
        public int PrevHp;
        public uint PrevEntityStateBits;

        /// <summary>上次已广播给观察者的昵称/称号（v13 变更检测基线；null = 从未广播）。</summary>
        public string? PrevNickname;
        public string? PrevTitle;

        /// <summary>上次属性心跳的服务器 tick（1Hz 自愈，用于漏发/晚订阅的客户端补全属性）。</summary>
        public long LastAttributeHeartbeatTick;
        /// <summary>上次广播 Update delta 的服务器 tick（用于静止实体心跳广播）。</summary>
        public long LastUpdateBroadcastTick;
        /// <summary>本 tick 是否收到输入（用于广播决策，必须在 PendingInputs.Clear() 前设置）。</summary>
        public bool HadInputThisTick;

        /// <summary>待下发的动画事件队列（Montage 触发/结束）。null 表示无待下发事件。</summary>
        public Queue<AnimationStateAuthComponent>? PendingAnimationEvents;
    }
}
