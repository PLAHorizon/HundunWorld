using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Horizon.Game.Core.Sim.Server;

namespace Horizon.DsHost;

/// <summary>无头 DS 宿主配置。</summary>
public sealed class DsHostOptions
{
    /// <summary>本 DS 承载的 shard 集合。</summary>
    public long[] ShardIds { get; set; } = new long[] { 0 };

    /// <summary>本 DS 唯一标识。</summary>
    public string DsId { get; set; } = "ds-local-0";

    /// <summary>模拟频率（Hz）。</summary>
    public int TicksPerSecond { get; set; } = 60;

    /// <summary>数据面监听端口（承接网关转发的客户端上行帧）。</summary>
    public int ListenPort { get; set; } = 19870;

    /// <summary>数据面监听地址。</summary>
    public string ListenAddress { get; set; } = "0.0.0.0";

    /// <summary>对网关可达的主机名（写入注册表）。</summary>
    public string AdvertiseHost { get; set; } = "127.0.0.1";

    /// <summary>区域标识。</summary>
    public string Region { get; set; } = string.Empty;

    /// <summary>刷怪点配置（空 = 世界内无怪，仅同步玩家）。</summary>
    public System.Collections.Generic.List<Horizon.Game.Sim.SpawnPointConfig> SpawnPoints { get; set; } = new();

    /// <summary>
    /// GM 常驻刷怪点覆盖层（从 IWorldOverlayGrain 拉取，跨 DS 重启保留）。
    /// <para>由宿主要在 Orleans 连接成功后填充；与静态刷怪点按 spawnPointId 合并注入。</para>
    /// </summary>
    public System.Collections.Generic.List<Horizon.Game.Sim.SpawnPointConfig> OverlaySpawnPoints { get; set; } = new();

    /// <summary>
    /// 服务端导航网格（怪物寻路用）。默认无效 = 全部走直线，与装入前的行为逐字相同。
    /// </summary>
    public Horizon.Game.Sim.Monsters.MonsterNavGrid NavGrid { get; set; }

    /// <summary>
    /// 星球地面高度来源（DEM，与客户端近景地形同一份数据）。
    /// <para>null = 本 DS 无地形：<c>MovementValidator</c> 只能退回客户端垂直参考与
    /// <c>WorldFloorZ</c> 兜底（地形不在 0 平面时逐 tick 纠偏/抖动）。由宿主按
    /// <see cref="Horizon.Game.Core.Sim.Server.DsPlanetGroundLoader"/> 定位并注入。</para>
    /// </summary>
    public Horizon.Planet.IPlanetGroundSource? PlanetGroundSource { get; set; }

    /// <summary>单 tick 上行处理上限（防止积压洪峰超帧预算）。</summary>
    public int MaxInboundPerTick { get; set; } = 512;

    /// <summary>
    /// 掉落提供者（MMORPG 开发计划 M4.3 收尾）。
    /// <para>
    /// null = 使用 <c>DeterministicLootProvider</c>（内置极简掉落表，无需 Orleans）；
    /// 生产注入 <c>OrleansLootProvider</c>（配置来自 <c>LootTableGrain</c>，本地确定性掷骰）。
    /// </para>
    /// </summary>
    public IDsLootProvider? LootProvider { get; set; }

    /// <summary>
    /// 是否启用 AOI 分桶快照裁剪（Sprint 3）。默认 false = 走原有全量快照路径（向后兼容）。
    /// <para>true 时按玩家可见 chunk 分组裁剪快照，把下行实体量从 O(N²) 降到 O(N×K)。</para>
    /// </summary>
    public bool EnableAoiFilter { get; set; } = false;

    /// <summary>AOI chunk 边长（米）。默认 16，与 Orleans <c>ZoneShardGrain</c> 一致。</summary>
    public int AoiChunkSize { get; set; } = 16;

    /// <summary>AOI 视野半径（chunk 数）。默认 28（≈448m），与 Orleans 握手路径一致。</summary>
    public int AoiRadiusChunks { get; set; } = 28;

    /// <summary>
    /// 是否接受网关下发的脚本生成指令（怪物/NPC/特殊事件）。默认 false = 灰度关闭。
    /// </summary>
    public bool EnableScriptedSpawn { get; set; }

    /// <summary>把掉落扣在尸体上、由权威侧裁决拾取（默认关：客户端拾取入口就绪前开它会让掉落拳在没人能取的地方）。</summary>
    public bool DeferCorpseLootToAuthority { get; set; }

    /// <summary>
    /// 脚本令牌 HMAC 密钥（Base64，与网关/Grain 共享）。
    /// <para>为空则 DS 拒绝一切脚本指令——<b>绝不因缺密钥而跳过验签</b>。</para>
    /// </summary>
    public string ScriptedSigningKeyBase64 { get; set; } = string.Empty;

    /// <summary>
    /// 本 shard 同时存活的触发区域硬顶。
    /// <para>由 <c>Program.cs</c> 从 <c>ScriptedSpawnOptions.MaxTriggerZonesPerShard</c> 注入，
    /// 使启动自检日志报出的限额就是 DS 真正执行的限额（而非两套默认值各说各话）。</para>
    /// </summary>
    public int MaxScriptedTriggerZones { get; set; } = 32;

    /// <summary>触发区域未显式给 TTL 时的强制上限秒数，来源同上（<c>MaxTriggerTtlSeconds</c>）。</summary>
    public int MaxScriptedTriggerZoneTtlSeconds { get; set; } = 600;

    /// <summary>
    /// 单 DS 软容量上限（会话数）。超过时 <see cref="DsWorldSession.AddPlayer"/> 拒绝新玩家，
    /// 返回 reason="shard_full"，客户端/网关可据此重路由到其他 DS。默认 5000。
    /// </summary>
    public int MaxSessionsPerDs { get; set; } = 5000;

    /// <summary>
    /// 内容实时通道的连接串（Redis）。空 = 实时通道不启用，内容只在启动时按参数装载。
    /// <para>生产形态由宿主把 Orleans 聚类连接串填进来：DS 已经依赖那台 Redis，
    /// 内容总线复用它，编辑器与 DS 不同机也照样通。</para>
    /// </summary>
    public string ContentBusConnectionString { get; set; } = string.Empty;
}

/// <summary>
/// 无头 DS 宿主编排（MMORPG 开发计划 P3）—— 把"世界模拟 + 数据面 + 控制面"串成一个 tick 循环。
/// <para>
/// 与 <c>Program.cs</c> 分离，使整条 tick 链路（收包 → 模拟 → 编码 → 下行）可以在单元测试里
/// 用假 sender 端到端驱动，无需真实 socket 与真实网关。
/// </para>
/// <para>
/// <b>时钟</b>：使用"固定步长 + 追赶"的调度——每 tick 目标间隔 <c>1/TicksPerSecond</c>，
/// 落后则立即补 tick（但单轮补 tick 数设上限，避免长时间停顿后"死亡螺旋"）。
/// 权威模拟必须由本进程独占驱动，不依赖 UE 渲染帧（既有文档列为风险 N3：双时钟漂移）。
/// </para>
/// </summary>
public sealed class DsHostRunner : IAsyncDisposable
{
    /// <summary>单轮最多补的 tick 数（防止停顿后死亡螺旋）。</summary>
    private const int MaxCatchUpTicksPerLoop = 8;

    private readonly DsHostOptions _options;
    private readonly IDsDownlinkSender? _sender;
    private readonly IDsGameplayEventSender? _gameplaySender;
    private readonly Action<string>? _log;

    private readonly DsWorldSession _world;
    private readonly DsDataPlaneHost _dataPlane;
    /// <summary>Orleans 客户端（可为 null：启动时集群未就绪/未配置）。运行期可经 <see cref="AttachClusterClient"/> 补齐。</summary>
    private global::Orleans.IClusterClient? _clusterClient;

    /// <summary>
    /// 内容实时装载器（null = 未启用）。与 GM 覆盖点同一条纪律：
    /// 运行中的世界能被编辑器改变，才算"编辑与运行时打通"。
    /// </summary>
    private readonly ContentHotReloader? _hotReloader;

    /// <summary>GM 常驻覆盖点运行期刷新间隔（秒）：无需重启 DS 即可看到新增的常驻刷怪点。</summary>
    private const float OverlayRefreshSeconds = 5f;
    private float _overlayRefreshAccum;

    private CancellationTokenSource? _cts;
    private Task? _loop;

    // ── Sprint 4：Tick 编码/发送流水线化 ──
    // Stage 1-3（drain + simulate + encode）仍在 tick 线程同步执行（保持确定性），
    // Stage 4（send）异步化：编码后的批次写入有界 Channel，后台发送泵消费。
    // 这样 tick 线程不会被网络 IO 阻塞，快照节拍更稳定。
    private readonly Channel<DsSnapshotBatch> _sendChannel = Channel.CreateBounded<DsSnapshotBatch>(
        new BoundedChannelOptions(3) { FullMode = BoundedChannelFullMode.DropOldest });
    private Task? _sendPumpTask;

    /// <summary>
    /// 发送泵是否正在运行（即批次是否真的会被异步消费）。
    /// <para>
    /// <b>为什么需要这个标志</b>：<see cref="RunSingleTickAsync"/> 有两条调用形态——
    /// 自驱宿主的 tick 循环（泵在跑，投递即可返回）与"未启动即单步"（测试、外部宿主启动前的预热）
    /// ——后者如果照旧投递进 Channel，**没有任何消费者**，批次会静默堆积到 Channel 满后被
    /// <see cref="BoundedChannelFullMode.DropOldest"/> 丢弃，表现为"模拟在跑但快照永不发出"。
    /// </para>
    /// <para>
    /// 因此只有当泵确实在运行时才走异步投递；否则必须**同步 await 发送**，
    /// 让 <see cref="RunSingleTickAsync"/> 返回时"批次已发出"这一语义成立。
    /// </para>
    /// </summary>
    private volatile bool _sendPumpRunning;

    /// <summary>创建宿主。</summary>
    /// <param name="options">配置。</param>
    /// <param name="sender">下行发送端（生产为 <see cref="DsUplinkClient"/>；测试可传假实现或 null）。</param>
    /// <param name="log">日志回调。</param>
    /// <param name="gameplaySender">跨层玩法事件发送端；null 时尝试把 <paramref name="sender"/> 当作它使用（<c>DsUplinkClient</c> 两者都实现）。</param>
    public DsHostRunner(
        DsHostOptions options,
        IDsDownlinkSender? sender,
        Action<string>? log = null,
        IDsGameplayEventSender? gameplaySender = null,
        global::Orleans.IClusterClient? clusterClient = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _sender = sender;
        _gameplaySender = gameplaySender;
        _log = log;
        _clusterClient = clusterClient;

        _world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = _options.ShardIds.Length > 0 ? _options.ShardIds[0] : 0,
            TicksPerSecond = _options.TicksPerSecond,
            EnableAoiFilter = _options.EnableAoiFilter,
            AoiChunkSize = _options.AoiChunkSize,
            AoiRadiusChunks = _options.AoiRadiusChunks,
            MaxSessions = _options.MaxSessionsPerDs,
            EnableScriptedSpawn = _options.EnableScriptedSpawn,
            DeferCorpseLootToAuthority = _options.DeferCorpseLootToAuthority,
            ScriptedSigningKey = DecodeScriptedSigningKey(_options.ScriptedSigningKeyBase64, log),
            MaxScriptedTriggerZones = _options.MaxScriptedTriggerZones,
            MaxScriptedTriggerZoneTtlSeconds = _options.MaxScriptedTriggerZoneTtlSeconds,
            // 令牌绑定的是"操作者被路由到的 shard"，而本进程向注册表声明的是整个 ShardIds 集合；
            // 只把 ShardIds[0] 当边界会让多片 DS 拒掉除首片外的一切指令。
            HostedShardIds = _options.ShardIds,
        }, _options.LootProvider);

        // 静态刷怪点 + GM 常驻覆盖点合并注入（覆盖层由宿主从 Orleans 拉取，跨重启保留）。
        // GM 覆盖点用 -(1000000+dbId) 独立负号段，与静态正 ID、一次性脚本点 -serial 都不冲突。
        var allSpawnPoints = new System.Collections.Generic.List<Horizon.Game.Sim.SpawnPointConfig>(
            _options.SpawnPoints.Count + _options.OverlaySpawnPoints.Count);
        allSpawnPoints.AddRange(_options.SpawnPoints);
        allSpawnPoints.AddRange(_options.OverlaySpawnPoints);
        if (allSpawnPoints.Count > 0)
        {
            _world.ConfigureSpawnPoints(allSpawnPoints);
        }

        // NPC 内容刷点：没装 NPC 内容时是 0/0/0/0 的空操作，行为与之前逐字相同。
        // 敌对型 NPC 会被如实计数并跳过（属性/掉落/经验三件套还没接，见 DsWorldSession 的注释）。
        var npcSpawn = _world.ApplyNpcContentSpawns();
        if (npcSpawn.Spawned + npcSpawn.SkippedHostile + npcSpawn.SkippedShard + npcSpawn.SkippedUnknown > 0)
        {
            log?.Invoke($"NPC 刷点：已生成 {npcSpawn.Spawned}"
                        + $"（其中敌对型 {npcSpawn.SkippedHostile}；分片不符 {npcSpawn.SkippedShard}；模板缺失 {npcSpawn.SkippedUnknown}）");
        }

        // 导航网格：无效网格也照样调用一次，让"没装图"这件事在会话里是一个明确状态而不是缺省。
        _world.ConfigureNavigation(_options.NavGrid);

        // 星球地面：与客户端近景地形同一份 DEM。没接入时 DS 无地形（权威 Z 只能靠客户端参考兜底），
        // 因此启动日志必须明确写出"接入/未接入"，而不是让它表现成随机抖动。
        if (_options.PlanetGroundSource is not null)
        {
            _world.ConfigurePlanetGround(_options.PlanetGroundSource);
            log?.Invoke("星球地面采样已接入：" + _options.PlanetGroundSource.Describe());
        }
        else
        {
            log?.Invoke("星球地面未接入：DS 无地形（权威 Z 走客户端垂直参考/WorldFloorZ 兜底）。");
        }

        // 内容实时通道：DS 只要有 Redis（Orleans 聚类那台）就能被编辑器实时改内容。
        // 连不上返回 null，行为退回到"只在启动时装内容"，与接入前逐字相同。
        _hotReloader = ContentHotReloader.TryCreate(
            _options.ContentBusConnectionString,
            _options.DsId,
            _options.ShardIds.Length > 0 ? _options.ShardIds[0] : 0,
            _world,
            log);

        _dataPlane = new DsDataPlaneHost(_world, _options.ListenPort, _options.ListenAddress, log);

        // 逐玩家权威战斗属性来源：DS 侧的伤害内核靠它拿"角色攻击力/防御/生命上限"，
        // 否则全员按全局默认攻击力 10 结算（技能与角色攻击力完全脱钩）。
        // 集群未就绪时 AttachClusterClient 会补接一次。
        TryAttachStatsSource(clusterClient);
    }

    /// <summary>接入/断开逐玩家战斗属性来源（null = 断开，回到全局默认）。</summary>
    private void TryAttachStatsSource(global::Orleans.IClusterClient? client)
    {
        if (client is null || _statsSourceAttached) return;

        _world.AttachStatsSource(new Horizon.Game.Core.Sim.Server.OrleansCharacterStatsSource(client));
        _statsSourceAttached = true;
        _log?.Invoke("逐玩家战斗属性来源已接入（CharacterGrain.GetCombatAttributesAsync）。");

        // 已经进世界的玩家也要补拉一次：DS 常比 Silo 早启动，握手往往发生在接入之前。
        _ = _world.RequestStatsForAllPlayersAsync();
    }

    /// <summary>战斗属性来源是否已接入（诊断）。</summary>
    private bool _statsSourceAttached;

    /// <summary>
    /// 运行期接入 Orleans 客户端（启动时集群尚未就绪的补偿路径）。
    /// <para>
    /// 背景：启动期只尝试一次连接（带硬超时），Silo 比 DS 晚几秒起来/正在激活时必然失败；
    /// 而 GM 常驻刷怪点的 5 秒覆盖层刷新只在 <see cref="RunSingleTickAsync"/> 里、
    /// 且以 <c>_clusterClient != null</c> 为前提——于是 `/gm spawn ...` 在服务端一路成功
    /// （审计 Result=1、SpawnPoint 落库），世界里却一只怪都不刷，且没有任何错误可看。
    /// </para>
    /// <para>
    /// 接入后把刷新计时器推到阈值，下一拍就拉取一次覆盖点，无需再等满 5 秒。
    /// </para>
    /// </summary>
    public void AttachClusterClient(global::Orleans.IClusterClient client)
    {
        _clusterClient = client;
        _overlayRefreshAccum = OverlayRefreshSeconds;
        // 晚接入同样要把战斗属性来源接上（并补拉已在场玩家的属性）。
        TryAttachStatsSource(client);
    }

    /// <summary>权威世界（测试/诊断可见）。</summary>
    public DsWorldSession World => _world;

    /// <summary>数据面（测试/诊断可见）。</summary>
    public DsDataPlaneHost DataPlane => _dataPlane;

    /// <summary>累计执行的 tick 数。</summary>
    public long TicksExecuted { get; private set; }

    /// <summary>累计发送的下行批次数。</summary>
    public long BatchesSent { get; private set; }

    /// <summary>累计失败的下行批次数。</summary>
    public long BatchesFailed { get; private set; }

    /// <summary>累计处理的上行帧数。</summary>
    public long InboundProcessed { get; private set; }

    /// <summary>累计产生的跨层玩法事件数（击杀/掉落/玩家死亡）。</summary>
    public long GameplayEventsProduced { get; private set; }

    /// <summary>累计成功上送业务层的玩法事件数。</summary>
    public long GameplayEventsSent { get; private set; }

    /// <summary>累计上送失败（或无发送端）的玩法事件数——业务层对账的告警源。</summary>
    public long GameplayEventsFailed { get; private set; }

    /// <summary>累计产出的实体身份描述符条目数。</summary>
    public long EntityDescriptorsProduced { get; private set; }

    /// <summary>累计成功上送的实体身份描述符条目数。</summary>
    public long EntityDescriptorsSent { get; private set; }

    /// <summary>累计上送失败的实体身份描述符条目数（网关会认不出这些实体）。</summary>
    public long EntityDescriptorsFailed { get; private set; }

    /// <summary>上一个快照 tick 的 AOI 分组数（诊断；AOI 关闭或无快照时为 0）。</summary>
    public int LastAoiGroupCount { get; private set; }

    /// <summary>上一个快照 tick 的平均每组实体数（诊断）。</summary>
    public double LastAvgEntitiesPerGroup { get; private set; }

    /// <summary>数据面是否已启动（<see cref="StartAsync"/> 或 <see cref="StartDataPlaneAsync"/> 后为 true）。</summary>
    public bool DataPlaneStarted { get; private set; }

    /// <summary>是否由本类自驱 tick 循环（<see cref="StartAsync"/> 后为 true；外部驱动模式下为 false）。</summary>
    public bool IsSelfDriven { get; private set; }

    /// <summary>
    /// 启动数据面监听与**自驱 tick 循环**（console 宿主 / 集成测试用）。
    /// <para>
    /// ⚠️ <b>外部宿主（UE / Flax / Unity）不要调本方法。</b> 它会起一条内部
    /// <see cref="TickLoopAsync"/>，与外部宿主的循环同时推进同一个非线程安全的
    /// <see cref="DsWorldSession"/>，表现为随机的模拟跳帧与状态损坏。
    /// 外部宿主应调 <see cref="StartDataPlaneAsync"/> 然后再自己按节奏调
    /// <see cref="RunSingleTickAsync"/>（见 <c>HundunWorld/Source/ServerGame/DedicatedServerHost.cs</c>）。
    /// </para>
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await StartDataPlaneAsync(cancellationToken).ConfigureAwait(false);

        IsSelfDriven = true;
        _loop = Task.Run(() => TickLoopAsync(_cts!.Token), CancellationToken.None);

        _log?.Invoke($"DsHostRunner：已启动（自驱）。ShardIds={string.Join(',', _options.ShardIds)} TicksPerSecond={_options.TicksPerSecond} SpawnPoints={_options.SpawnPoints.Count} MaxSessions={_options.MaxSessionsPerDs}");
    }

    /// <summary>
    /// 只启动数据面监听与后台发送泵，**不自驱 tick 循环**——供外部宿主接管节拍。
    /// <para>
    /// 拆出本方法前，外部宿主只能手动摸 <c>DataPlane.StartAsync</c>，既绕过了
    /// <see cref="_cts"/> 与发送泵的初始化，也让"数据面已启动"这件事有两条不一致的路径。
    /// </para>
    /// <para>
    /// 调用后由宿主反复调 <see cref="RunSingleTickAsync"/> 推进世界，
    /// 停止时调 <see cref="DisposeAsync"/> 释放数据面与发送泵。
    /// </para>
    /// </summary>
    public async Task StartDataPlaneAsync(CancellationToken cancellationToken = default)
    {
        if (DataPlaneStarted) return;

        await _dataPlane.StartAsync(cancellationToken).ConfigureAwait(false);

        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // Sprint 4：后台发送泵（与 tick 解耦，网络 IO 不阻塞模拟节拍）。
        // 外部驱动模式下没有内部 tick 循环，但发送泵仍必须起——
        // 否则 RunSingleTickAsync 写入的批次会静默堆在 Channel 里永不发出。
        _sendPumpTask = Task.Run(() => SendPumpAsync(_cts.Token), CancellationToken.None);
        // 置位必须在起泵之后、tick 开始之前：RunSingleTickAsync 据此选择
        // "异步投递 Channel" 还是 "同步 await 发送"——只有泵真的在跑才走异步。
        _sendPumpRunning = true;

        DataPlaneStarted = true;
        _log?.Invoke($"DsHostRunner：数据面与发送泵已启动（外部驱动，待宿主调 RunSingleTickAsync）。ShardIds={string.Join(',', _options.ShardIds)} TicksPerSecond={_options.TicksPerSecond} SpawnPoints={_options.SpawnPoints.Count} MaxSessions={_options.MaxSessionsPerDs}");
    }

    /// <summary>
    /// 网关通知的「已结束会话」（客户端断线）。**可能在读循环线程上被调用**，
    /// 因此只入队，由 tick 线程消费——世界是非线程安全的。
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<long> _pendingSessionEnds = new();

    /// <summary>待应用的玩家权威进度（网关下发；读循环线程入队，tick 线程消费）。</summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<DsPlayerProgressNotice> _pendingPlayerProgress = new();

    /// <summary>累计应用成功/找不到会话的玩家进度通知数（后者说明网关推早了或会话已回收）。</summary>
    public long PlayerProgressApplied { get; private set; }
    public long PlayerProgressMissed { get; private set; }

    /// <summary>待处理的装备变更即时属性刷新通知（网关下发 kind=20；读循环线程入队，tick 线程消费）。</summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<DsCharacterStatsRefreshNotice> _pendingCharacterStatsRefreshes = new();

    /// <summary>每角色已处理过的最高装备版本号（kind=20 乱序去重；DS 不重算数值）。</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, long> _lastEquipVersionByCharacter = new();

    /// <summary>累计触发的装备即时属性重拉次数。</summary>
    public long CharacterStatsRefreshApplied { get; private set; }

    /// <summary>因版本更旧被丢弃的装备刷新通知数（乱序保护）。</summary>
    public long CharacterStatsRefreshStale { get; private set; }

    /// <summary>属性来源未接入时无法重拉的装备刷新通知数（集群未就绪）。</summary>
    public long CharacterStatsRefreshMissed { get; private set; }

    /// <summary>待应用的队伍名册帧（网关下发；读循环线程入队，tick 线程消费）。</summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<DsTeamRosterNotice> _pendingTeamRosters = new();

    /// <summary>累计应用成功 / 找不到会话的队伍名册帧（后者常见：队友在别的 DS 上）。</summary>
    public long TeamRosterApplied { get; private set; }
    public long TeamRosterMissed { get; private set; }

    /// <summary>待应用的星球局部帧（网关下发；读循环线程入队，tick 线程应用）。</summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<DsPlanetLocalFrameNotice> _pendingPlanetFrames = new();

    /// <summary>区域地形覆盖层后台拉取结果（后台线程写入，tick 线程消费）。</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, PlanetOverlaySnapshot> _pendingPlanetOverlays = new();

    /// <summary>正在后台拉取覆盖层的区域（防同一区域并发重复 RPC）。</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, bool> _planetOverlayFetching = new();

    /// <summary>各区域上次发起覆盖层拉取的 tick（tick 线程独占；用于限流）。</summary>
    private readonly Dictionary<long, long> _planetOverlayLastRequestTick = new();

    private readonly struct PlanetOverlaySnapshot
    {
        public readonly int Revision;
        public readonly Horizon.Planet.Content.TerrainOverlay? Terrain;

        public PlanetOverlaySnapshot(int revision, Horizon.Planet.Content.TerrainOverlay? terrain)
        {
            Revision = revision;
            Terrain = terrain;
        }
    }

    /// <summary>累计成功装上/更新星球局部帧的次数（诊断；0 而客户端已上报 = 这条通道没接上）。</summary>
    public long PlanetFramesApplied { get; private set; }

    /// <summary>累计被拒的星球局部帧数（常见：局部帧早于握手到达，下一周期重发自愈）。</summary>
    public long PlanetFramesRejected { get; private set; }

    /// <summary>累计应用到世界的区域地形覆盖层修订数（诊断）。</summary>
    public long PlanetOverlaysApplied { get; private set; }

    /// <summary>星球局部帧投递入口（由 <c>DsUplinkClient.PlanetLocalFrameReceived</c> 订阅；只入队）。</summary>
    public void NotifyPlanetLocalFrame(DsPlanetLocalFrameNotice frame)
    {
        if (frame is not null && frame.EntityId != 0UL) _pendingPlanetFrames.Enqueue(frame);
    }

    /// <summary>每区域两次覆盖层拉取的最小间隔（tick）：避免多玩家同区反复上报把 Grain 打爆。</summary>
    private long PlanetOverlayRefreshIntervalTicks => Math.Max(1L, 3L * Math.Max(1, _options.TicksPerSecond));

    /// <summary>
    /// 后台拉取区域当前文档的地形覆盖层（非阻塞 tick 线程）。成功后写入
    /// <see cref="_pendingPlanetOverlays"/>，由下一拍 tick 在 tick 线程装进世界。
    /// </summary>
    private void RequestPlanetOverlayRefresh(long regionId)
    {
        var client = _clusterClient;
        if (client is null || regionId == 0) return;

        var nowTick = TicksExecuted;
        if (_planetOverlayLastRequestTick.TryGetValue(regionId, out var last)
            && nowTick - last < PlanetOverlayRefreshIntervalTicks)
        {
            return;
        }
        _planetOverlayLastRequestTick[regionId] = nowTick;

        if (!_planetOverlayFetching.TryAdd(regionId, true)) return;

        _ = Task.Run(async () =>
        {
            try
            {
                var snapshot = await client
                    .GetGrain<Horizon.Orleans.Interface.World.IPcgRegionDocGrain>(regionId)
                    .GetCurrentAsync().ConfigureAwait(false);

                if (snapshot is null || !snapshot.HasDocument || snapshot.Revision <= 0)
                    return;

                if (!Horizon.Planet.Content.PcgRegionDocJson.TryParse(snapshot.Document, out var doc, out var parseError))
                {
                    _log?.Invoke($"DsHostRunner：区域 {regionId} 地形覆盖层解析失败（本轮仍用上一版）: {parseError}");
                    return;
                }

                _pendingPlanetOverlays[regionId] = new PlanetOverlaySnapshot(snapshot.Revision, doc.Terrain);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"DsHostRunner：取区域 {regionId} 地形覆盖层失败（本轮仍用上一版）: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                _planetOverlayFetching.TryRemove(regionId, out _);
            }
        });
    }

    /// <summary>
    /// 网关下发的脚本生成指令（怪物/NPC/特殊事件）。**可能在读循环线程上被投递**，
    /// 因此只入队，由 tick 线程交给 <c>DsWorldSession.EnqueueScriptedCommand</c> 验签并消费。
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<Horizon.Game.Message.Network.ScriptGrantToken> _pendingScriptCommands = new();

    /// <summary>累计消费的脚本指令数（含被 DS 侧验签拒绝的）。</summary>
    public long ScriptedCommandsDrained { get; private set; }

    /// <summary>脚本指令投递入口（由 <c>DsUplinkClient.ScriptedSpawnReceived</c> 订阅）。</summary>
    public void NotifyScriptedSpawn(Horizon.Game.Message.Network.ScriptGrantToken token)
    {
        if (token is not null) _pendingScriptCommands.Enqueue(token);
    }

    /// <summary>
    /// 待应用的区域生态刷怪计划（网关下发；读循环线程入队，tick 线程应用）。
    /// <para>
    /// 同一区域连续来两版时**只保留最后一版**：计划是整段对账，中间版本没有任何可观测价值，
    /// 留着只会让 tick 白白重建两次刷怪点。
    /// </para>
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, DsEcologySpawnPlan> _pendingEcologyPlans = new();

    /// <summary>待应用的区域 POI 计划（网关下发；读循环线程入队，tick 线程应用）。同一区域只保留最后一版。</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, DsPoiPlan> _pendingPoiPlans = new();

    /// <summary>累计应用的 POI 计划数。</summary>
    public long PoiPlansApplied { get; private set; }

    /// <summary>累计因区域子段分配失败而丢弃的 POI 计划数。</summary>
    public long PoiPlansRejected { get; private set; }

    /// <summary>当前权威 POI 数（诊断）。</summary>
    public int PoiAuthorityCount => _world.PoiAuthorityCount;

    /// <summary>累计应用的生态计划数（含空计划——"清空该区生态点"也是一次应用）。</summary>
    public long EcologyPlansApplied { get; private set; }

    /// <summary>累计因区域子段分配失败而丢弃的生态计划数（区域数超过上限）。</summary>
    public long EcologyPlansRejected { get; private set; }

    /// <summary>当前生态段内的刷怪点数（诊断；0 而提交过区域 = 这条通道没接上）。</summary>
    public int EcologySpawnPointCount => _world.EcologySpawnPointCount;

    /// <summary>生态计划投递入口（由 <c>DsUplinkClient.EcologySpawnReceived</c> 订阅；只入队）。</summary>
    public void NotifyEcologySpawn(DsEcologySpawnPlan plan)
    {
        if (plan is null) return;
        _pendingEcologyPlans[plan.RegionId] = plan;
    }

    /// <summary>POI 计划投递入口（由 <c>DsUplinkClient.PoiPlanReceived</c> 订阅；只入队）。</summary>
    public void NotifyPoi(DsPoiPlan plan)
    {
        if (plan is null) return;
        _pendingPoiPlans[plan.RegionId] = plan;
    }

    /// <summary>
    /// 解析脚本令牌密钥。非法 Base64 只记日志并返回 null（等价于"拒绝一切脚本指令"），
    /// 不让 DS 因配置笔误起不来。
    /// </summary>
    private static byte[]? DecodeScriptedSigningKey(string base64, Action<string>? log)
    {
        if (string.IsNullOrWhiteSpace(base64)) return null;

        try
        {
            return System.Convert.FromBase64String(base64);
        }
        catch (System.FormatException)
        {
            log?.Invoke("DsHostRunner：ScriptedSigningKeyBase64 非法 Base64，脚本化生成将被全部拒绝。");
            return null;
        }
    }

    /// <summary>会话输入租约：超过该时长未收到任何输入的会话被兜底回收（见 RunSingleTickAsync 扫描）。</summary>
    private static readonly TimeSpan SessionInputLease = TimeSpan.FromSeconds(120);

    /// <summary>累计因会话来结束而移除的玩家数。</summary>
    public long SessionsRemoved { get; private set; }

    /// <summary>
    /// 会话结束通知入口（由 <c>DsUplinkClient.SessionEndReceived</c> 订阅）。
    /// <para>
    /// 在此之前 DS **永远不知道客户端已断开**：网关清理了自己的连接与映射，
    /// DS 却继续保留该玩家并 20Hz 广播给死会话（实测表现为网关日志持续
    /// <c>Packet dropped: session offline</c>）。本方法让 DS 能真正回收会话。
    /// </para>
    /// </summary>
    public void NotifySessionEnded(long[] sessionIds)
    {
        if (sessionIds is null) return;
        for (var i = 0; i < sessionIds.Length; i++)
        {
            if (sessionIds[i] != 0) _pendingSessionEnds.Enqueue(sessionIds[i]);
        }
    }

    /// <summary>玩家权威进度入口（由 <c>DsUplinkClient.PlayerProgressReceived</c> 订阅；只入队）。</summary>
    public void NotifyPlayerProgress(DsPlayerProgressNotice progress)
    {
        if (progress is not null) _pendingPlayerProgress.Enqueue(progress);
    }

    /// <summary>
    /// 装备变更即时属性刷新入口（由 <c>DsUplinkClient.CharacterStatsRefreshReceived</c> 订阅；只入队）。
    /// <para>下一拍用既有"按角色取属性"通道立即重拉该角色；数值仍唯一来自 CharacterGrain。</para>
    /// </summary>
    public void NotifyCharacterStatsRefresh(DsCharacterStatsRefreshNotice notice)
    {
        if (notice is not null && notice.CharacterId > 0) _pendingCharacterStatsRefreshes.Enqueue(notice);
    }

    /// <summary>
    /// 队伍名册入口（由 <c>DsUplinkClient.TeamRosterReceived</c> 订阅；只入队）。
    /// <para>不接这条：DS 里所有玩家的 TeamId 恒为 0，击杀经验只会发给"摸过怪的人"、
    /// 队友的包裹谁点都得到 <c>NotYours</c>——即"组队不共享经验/掉落"。</para>
    /// </summary>
    public void NotifyTeamRoster(DsTeamRosterNotice roster)
    {
        if (roster is not null) _pendingTeamRosters.Enqueue(roster);
    }

    /// <summary>
    /// 与网关的上行链路断开（由 <c>DsUplinkClient.LinkLost</c> 订阅，可能在读循环线程上调用）。
    /// <para>
    /// 网关被强杀/崩溃时不可能再发来任何"会话结束"通知，DS 若继续保留玩家，
    /// 就会对早已消失的会话持续 20Hz 广播，并被后续进入世界的其他客户端
    /// 收到 Spawn 而表现为"服务端残留的离线幽灵角色"。
    /// 链路断开时所有客户端连接必然也已随网关失效（重连后走重新握手），
    /// 因此全量回收是安全且必要的。只入队，由 tick 线程消费（世界非线程安全）。
    /// </para>
    /// </summary>
    public void NotifyLinkLost()
    {
        var ids = _world.GetSessionIds();
        if (ids.Count == 0) return;
        for (var i = 0; i < ids.Count; i++) _pendingSessionEnds.Enqueue(ids[i]);
        _log?.Invoke($"DsHostRunner：与网关链路断开，回收全部 {ids.Count} 个玩家会话（等待 tick 线程移除）。");
    }

    /// <summary>执行恰好一个 tick（测试与"单步驱动"入口）。</summary>
    public async Task<DsTickResult> RunSingleTickAsync()
    {
        // 内容实时通道：与 GM 覆盖点同一拍（tick 线程），发现发布版本变化就把新内容装进世界。
        // 放在模拟之前：本拍生成/刷新的怪就用上新数值，而不是等下一拍。
        _hotReloader?.Tick(1f / Math.Max(1, _options.TicksPerSecond));

        // GM 常驻覆盖点低频刷新：无需重启 DS 即可看到新增刷怪点。
        // 只在有 Orleans 客户端时尝试；异常吞掉（fail-soft），不影响模拟节拍。
        if (_clusterClient != null)
        {
            _overlayRefreshAccum += 1f / Math.Max(1, _options.TicksPerSecond);
            if (_overlayRefreshAccum >= OverlayRefreshSeconds)
            {
                _overlayRefreshAccum = 0f;
                try
                {
                    foreach (long shardId in _options.ShardIds)
                    {
                        var overlay = _clusterClient.GetGrain<Horizon.Orleans.Interface.World.IWorldOverlayGrain>(shardId);
                        var points = await overlay.GetEnabledPointsAsync().ConfigureAwait(false);
                        if (points.Length == 0) continue;
                        var configs = new List<Horizon.Game.Sim.SpawnPointConfig>(points.Length);
                        foreach (var pt in points)
                        {
                            bool isNpc = pt.Kind == 2;
                            configs.Add(new Horizon.Game.Sim.SpawnPointConfig
                            {
                                SpawnPointId = pt.SpawnPointId,
                                ShardId = shardId,
                                MonsterTemplateId = pt.TemplateId,
                                // 1=怪物 2=NPC，与 ScriptedKind 取值一致；漏传会让 NPC 按怪物生成。
                                ScriptedKind = pt.Kind,
                                LevelOverride = pt.Level,
                                MaxAlive = isNpc ? 1 : Math.Clamp(pt.MaxAlive, 1, 64),
                                X = pt.X, Y = pt.Y, Z = pt.Z,
                                WanderRadius = isNpc ? 0f : Math.Clamp(pt.WanderRadiusMeters, 0f, 200f),
                                // GM 命令总是带了半径（默认 6 / NPC 显式 0）：内容投影时保留它。
                                HasExplicitWanderRadius = true,
                                AggroRadius = isNpc ? 0f : Horizon.Game.Sim.SpawnPointConfig.Default.AggroRadius,
                                LeashRadius = isNpc ? 0f : Horizon.Game.Sim.SpawnPointConfig.Default.LeashRadius,
                                RespawnDelaySeconds = Horizon.Game.Sim.SpawnPointConfig.Default.RespawnDelaySeconds,
                                SlotSpacing = Horizon.Game.Sim.SpawnPointConfig.Default.SlotSpacing,
                                MaxHp = Horizon.Game.Sim.SpawnPointConfig.Default.MaxHp,
                                AttackPower = isNpc ? 0 : Horizon.Game.Sim.SpawnPointConfig.Default.AttackPower,
                                MoveSpeed = isNpc ? 0f : Horizon.Game.Sim.SpawnPointConfig.Default.MoveSpeed,
                            });
                        }
                        int added = _world.UpsertSpawnPoints(configs);
                        if (added > 0)
                            _log?.Invoke($"GM 常驻刷怪点增量生效：shard={shardId}，新增 {added} 个。");
                    }
                }
                catch (Exception ex)
                {
                    _log?.Invoke($"GM 常驻刷怪点刷新失败（不影响模拟）: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        // 区域生态刷怪计划：tick 线程整段对账（世界非线程安全）。
        // 放在模拟之前：本拍生成/刷新的怪就用上新锚点，而不是等下一拍。
        if (!_pendingEcologyPlans.IsEmpty)
        {
            foreach (var pair in _pendingEcologyPlans)
            {
                if (!_pendingEcologyPlans.TryRemove(pair.Key, out var plan) || plan is null)
                    continue;

                int applied = _world.ReconcileEcologySpawnPoints(plan);

                if (applied < 0)
                {
                    EcologyPlansRejected++;
                    _log?.Invoke($"DsHostRunner：区域 {plan.RegionId} 生态子段分配失败（区域数超过 " +
                                 $"{DsWorldSession.EcologyMaxRegions}），该区生态点未更新。");
                    continue;
                }

                EcologyPlansApplied++;
                _log?.Invoke($"DsHostRunner：区域 {plan.RegionId} 生态点已对账 → {applied} 个" +
                             $"（修订 #{plan.Revision}；生态段合计 {_world.EcologySpawnPointCount} 个 / {_world.EcologyRegionCount} 个区域）。");
            }
        }

        // 区域 POI 权威锚点计划：tick 线程对账。放在模拟之前，且紧跟生态之后——
        // 权威传送目录在玩家下一次 FastTravel 请求到来前必须就绪。
        if (!_pendingPoiPlans.IsEmpty)
        {
            foreach (var pair in _pendingPoiPlans)
            {
                if (!_pendingPoiPlans.TryRemove(pair.Key, out var plan) || plan is null)
                    continue;

                int applied = _world.ReconcilePoiAnchors(plan);
                if (applied < 0)
                {
                    PoiPlansRejected++;
                    _log?.Invoke($"DsHostRunner：区域 {plan.RegionId} POI 子段分配失败（区域数超过 " +
                                 $"{DsWorldSession.PoiMaxRegions}），该区 POI 未更新。");
                    continue;
                }

                PoiPlansApplied++;
                _log?.Invoke($"DsHostRunner：区域 {plan.RegionId} POI 已对账 → {applied} 个 NPC，" +
                             $"权威目录合计 {_world.PoiAuthorityCount} 个（修订 #{plan.Revision}）。");
            }
        }

        // 星球局部帧（客户端上报的区域号 + Flax 锚点）：tick 线程装进世界，重建该玩家的权威地面。
        // 放在模拟之前：本拍 MovementValidator 就用上真实地面，不再吸附到 WorldFloorZ=0。
        while (_pendingPlanetFrames.TryDequeue(out var planetFrame))
        {
            if (planetFrame is null) continue;
            var outcome = _world.ApplyPlanetLocalFrame(
                planetFrame.EntityId, planetFrame.RegionId,
                planetFrame.AnchorX, planetFrame.AnchorY, planetFrame.AnchorZ);

            if (outcome == PlanetLocalFrameResult.Rejected)
            {
                PlanetFramesRejected++;
                continue;
            }

            if (outcome == PlanetLocalFrameResult.Applied)
            {
                PlanetFramesApplied++;
                _log?.Invoke(
                    $"DsHostRunner：实体 {planetFrame.EntityId} 星球局部帧已装 region={planetFrame.RegionId} " +
                    $"anchor=({planetFrame.AnchorX:F1},{planetFrame.AnchorY:F1},{planetFrame.AnchorZ:F1})" +
                    $"（DS 权威地面已生效）。");
            }

            // 无论新装还是周期重发，都按限流刷新覆盖层：GM 提交新地形后下一份区域文档即可生效。
            RequestPlanetOverlayRefresh(planetFrame.RegionId);
        }

        // 区域地形覆盖层（后台拉取结果）：tick 线程落地，覆盖层内部原子换指针。
        foreach (var pair in _pendingPlanetOverlays)
        {
            if (!_pendingPlanetOverlays.TryRemove(pair.Key, out var overlay)) continue;
            if (_world.ApplyRegionTerrainOverlay(pair.Key, overlay.Revision, overlay.Terrain))
            {
                PlanetOverlaysApplied++;
                _log?.Invoke($"DsHostRunner：区域 {pair.Key} 地形覆盖层已更新 rev={overlay.Revision}（DS 权威地面跟随 GM 编辑）。");
            }
        }

        // 先处理会话结束（在模拟之前），避免为已断线玩家多跑一帧
        while (_pendingSessionEnds.TryDequeue(out var endedSessionId))
        {
            if (_world.RemovePlayer(endedSessionId))
            {
                SessionsRemoved++;
                _log?.Invoke($"会话结束：已从世界移除玩家 sessionId={endedSessionId}（剩余 {_world.PlayerCount} 人）。");
            }
        }

        // 玩家权威进度（击杀经验落库后由网关回合）：tick 线程写入，快照下一拍就带上 Exp。
        while (_pendingPlayerProgress.TryDequeue(out var progress))
        {
            if (progress is null) continue;
            if (_world.ApplyPlayerProgress(progress.CharacterId, progress.Level, progress.Exp, progress.Luck))
                PlayerProgressApplied++;
            else
                PlayerProgressMissed++;

            // 加点/换装后的完整属性重拉：等级/经验/幸运通知不携带攻防与五行三行，
            // 必须走 CharacterGrain → IDsCharacterStatsSource 的同一权威快照。
            if (progress.RefreshCombatStats)
                _ = _world.RequestCharacterStatsAsync(progress.CharacterId, (ulong)progress.CharacterId);
        }

        // E4：装备变更即时生效（kind=20）。DS 不重算、不缓存权威规则——只做"收到通知 → 立即重拉"：
        // 复用既有按角色取属性通道，结果在下一拍开头 DrainPendingStats 落地；周期 2 秒重拉保留兜底。
        while (_pendingCharacterStatsRefreshes.TryDequeue(out var refresh))
        {
            if (refresh is null || refresh.CharacterId <= 0) continue;

            if (refresh.EquipVersion > 0)
            {
                if (_lastEquipVersionByCharacter.TryGetValue(refresh.CharacterId, out var seen)
                    && refresh.EquipVersion <= seen)
                {
                    CharacterStatsRefreshStale++;
                    continue;
                }
                _lastEquipVersionByCharacter[refresh.CharacterId] = refresh.EquipVersion;
            }

            if (!_statsSourceAttached)
            {
                CharacterStatsRefreshMissed++;
                continue;
            }

            _ = _world.RequestCharacterStatsAsync(refresh.CharacterId, (ulong)refresh.CharacterId);
            CharacterStatsRefreshApplied++;
        }

        // 队伍名册（入队/离队/踢人/解散）：tick 线程写入，同一拍之后的击杀就按新队伍分经验。
        while (_pendingTeamRosters.TryDequeue(out var roster))
        {
            if (roster is null) continue;
            if (_world.ApplyTeamRoster(roster.CharacterId, roster.TeamId, roster.MemberCharacterIds, roster.Version))
                TeamRosterApplied++;
            else
                TeamRosterMissed++;
        }

        // 脚本生成指令：验签/过期/重放/shard 归属都在 tick 线程由 DsWorldSession 自证，
        // 被拒的指令只计数与记日志——授权结论出自 Grain，DS 不解释、也不放行。
        while (_pendingScriptCommands.TryDequeue(out var scriptToken))
        {
            ScriptedCommandsDrained++;
            var reject = _world.EnqueueScriptedCommand(scriptToken);
            if (reject is not null)
                _log?.Invoke($"DsHostRunner：脚本指令被拒。Reason={reject} Operator={scriptToken?.OperatorCharacterId ?? 0} Kind={scriptToken?.Kind}");
        }

        // 输入租约兜底扫描（每秒一次）：网关"会话结束"通知丢失（崩溃窗口之外的罕见路径，
        // 如通知帧本身丢失）时，长时间收不到输入的会话也会被回收，杜绝永久幽灵。
        // 阈值 120s 远大于 presence TTL(90s) 与网关 15s 重连宽限期，不会误伤挂机玩家
        //（客户端 InputPacket 为定频上行，在线即有输入）。
        if ((TicksExecuted + 1) % Math.Max(1, _options.TicksPerSecond) == 0)
        {
            var starved = _world.CollectInputStarvedSessions(DateTime.UtcNow, SessionInputLease);
            for (var i = 0; i < starved.Count; i++)
            {
                _pendingSessionEnds.Enqueue(starved[i]);
                _log?.Invoke($"DsHostRunner：会话 {starved[i]} 超过 {SessionInputLease.TotalSeconds:F0}s 无任何输入，投递回收。");
            }
        }

        InboundProcessed += _dataPlane.DrainIntoWorld(_options.MaxInboundPerTick);

        var result = _world.Tick();
        TicksExecuted++;

        // AOI 分桶指标（仅快照 tick 且 AOI 开启时更新；供周期性状态摘要观测裁剪效果）。
        if (result.SnapshotGroups is { Count: > 0 })
        {
            LastAoiGroupCount = result.SnapshotGroups.Count;
            long totalEntities = 0;
            foreach (var g in result.SnapshotGroups) totalEntities += g.Snapshot.Deltas?.Length ?? 0;
            LastAvgEntitiesPerGroup = (double)totalEntities / result.SnapshotGroups.Count;
        }
        else if (result.SnapshotDue)
        {
            LastAoiGroupCount = 0;
            LastAvgEntitiesPerGroup = 0;
        }

        var batch = DsDownlinkEncoder.Encode(result);
        if (batch.Items.Length > 0 && _sender is not null)
        {
            if (_sendPumpRunning)
            {
                // 自驱模式（StartAsync）：非阻塞写入 Channel，后台发送泵异步消费。
                // DropOldest 模式下 TryWrite 恒返回 true（旧批次被挤掉），此处仅做防御性检查。
                if (!_sendChannel.Writer.TryWrite(batch))
                {
                    BatchesFailed++;
                }
            }
            else
            {
                // 单步模式（测试 / 外部宿主启动前）：**同步发送**。
                // 必须同步的原因见 _sendPumpRunning 的注释——没有消费者时投进 Channel
                // 等于把批次丢进黑洞。同步发送让"RunSingleTickAsync 返回 ⇒ 批次已发出"
                // 成为可依赖的契约，这正是 DsHostRunnerTests 的断言前提。
                // 异常吞掉并计数：单批发送失败不该让整条 tick 链路崩掉（与发送泵策略一致）。
                try
                {
                    var ok = await _sender.SendSnapshotBatchAsync(batch, CancellationToken.None).ConfigureAwait(false);
                    if (ok) BatchesSent++;
                    else BatchesFailed++;
                }
                catch (Exception ex)
                {
                    BatchesFailed++;
                    _log?.Invoke($"[DsHost] 同步发送失败: {ex.Message}");
                }
            }
        }

        // 跨层玩法事件（击杀/掉落/玩家死亡）→ 网关 → Orleans 业务层。
        // 与快照分开统计：业务事件丢失与"客户端没看到伤害数字"是两类完全不同的故障，
        // 混在一个计数器里会让排障时无法区分。
        if (result.GameplayEvents.Count > 0)
        {
            var dtoBatch = new DsGameplayEventBatch
            {
                Events = new DsGameplayEventDto[result.GameplayEvents.Count],
            };
            for (var i = 0; i < result.GameplayEvents.Count; i++)
            {
                // 必须先取到局部变量：索引器返回值不是变量，无法以 in 方式按引用传递。
                var evt = result.GameplayEvents[i];
                dtoBatch.Events[i] = DsGameplayEventDto.FromCoreEvent(in evt);
            }

            GameplayEventsProduced += result.GameplayEvents.Count;

            var sender = _gameplaySender ?? (_sender as IDsGameplayEventSender);
            if (sender is not null)
            {
                var ok = await sender.SendGameplayEventsAsync(dtoBatch, CancellationToken.None).ConfigureAwait(false);
                if (ok) GameplayEventsSent += dtoBatch.Events.Length;
                else GameplayEventsFailed += dtoBatch.Events.Length;
            }
            else
            {
                GameplayEventsFailed += dtoBatch.Events.Length;
            }
        }

        // 实体身份描述符 → 网关注册表（任务/交互侧判定"玩家面前这个实体是谁"的依据）。
        // 与玩法事件分开通计：事件丢了是"少发一次奖"，描述符丢了是"网关认不出这个实体"，
        // 两类故障的排障路径完全不同。
        if (result.EntityDescriptors.Count > 0)
        {
            var descriptorBatch = new DsEntityDescriptorBatch
            {
                ShardId = _world.ShardId, // 取世界的 shard，与 tick 内实体/注册口径同源
                Descriptors = new DsEntityDescriptorDto[result.EntityDescriptors.Count],
            };
            for (var i = 0; i < result.EntityDescriptors.Count; i++)
            {
                var d = result.EntityDescriptors[i];
                descriptorBatch.Descriptors[i] = DsEntityDescriptorDto.FromCore(in d);
            }

            EntityDescriptorsProduced += result.EntityDescriptors.Count;

            if (_sender is IDsEntityDescriptorSender descriptorSender)
            {
                var ok = await descriptorSender.SendEntityDescriptorsAsync(descriptorBatch, CancellationToken.None).ConfigureAwait(false);
                if (ok) EntityDescriptorsSent += descriptorBatch.Descriptors.Length;
                else EntityDescriptorsFailed += descriptorBatch.Descriptors.Length;
            }
            else
            {
                EntityDescriptorsFailed += descriptorBatch.Descriptors.Length;
            }
        }

        await FlushCorpseLootAsync(result).ConfigureAwait(false);
        return result;
    }

    private readonly System.Collections.Concurrent.ConcurrentQueue<DsCorpseLootRequest> _pendingCorpseLootRequests = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<DsCorpseLootResult> _pendingCorpseLootResults = new();

    /// <summary>拾取请求投递入口（由 <c>DsUplinkClient.CorpseLootRequestReceived</c> 订阅；读循环线程调用，只入队）。</summary>
    public void NotifyCorpseLootRequest(DsCorpseLootRequest request)
    {
        if (request is not null) _pendingCorpseLootRequests.Enqueue(request);
    }

    /// <summary>权威回执投递入口（同上）。</summary>
    public void NotifyCorpseLootResult(DsCorpseLootResult result)
    {
        if (result is not null) _pendingCorpseLootResults.Enqueue(result);
    }

    /// <summary>本 tick 上送的登记帧数。</summary>
    public long CorpseLootRegistrationsSent { get; private set; }

    /// <summary>本 tick 上送的作废帧数。</summary>
    public long CorpseLootGoneSent { get; private set; }

    /// <summary>转发给权威侧的取走请求数。</summary>
    public long CorpseLootForwardsSent { get; private set; }

    /// <summary>本地当场拒掉的取走请求数（窗口/距离/会话三项之一不过）。</summary>
    public long CorpseLootRequestsRejected { get; private set; }

    /// <summary>回执把东西真的发进了包（DS 侧计数）。</summary>
    public long CorpseLootResultsApplied { get; private set; }

    /// <summary>
    /// tick 尾部的尸体拾取四段：先消费入站（请求 → 本地门 → 转发或当场拒；回执 → 结账），
    /// 再上送本 tick 产生的登记/作废帧。顺序有意如此——回执先结账，登记帧在**下一拍**才发出去时也不会漏。
    /// </summary>
    private async Task FlushCorpseLootAsync(DsTickResult result)
    {
        if (_sender is not IDsCorpseLootSender sender) return;

        while (_pendingCorpseLootRequests.TryDequeue(out var request))
        {
            if (_world.HandleCorpseLootRequest(request, out var forward, out var denial))
            {
                if (forward is not null && await sender.SendCorpseLootForwardAsync(forward).ConfigureAwait(false))
                    CorpseLootForwardsSent++;
            }
            else
            {
                CorpseLootRequestsRejected++;
                // 当场拒也要回一条同状态的回执：不绕权威侧那一圈，但客户端必须拿到理由。
                if (denial is not null) await sender.SendCorpseLootResultAsync(denial).ConfigureAwait(false);
            }
        }

        while (_pendingCorpseLootResults.TryDequeue(out var reply))
        {
            if (_world.HandleCorpseLootResult(reply)) CorpseLootResultsApplied++;
        }

        // 客户端请求目录下的转发与当场拒（它们由数据面线程排进会话）。
        var forwards = _world.DrainCorpseLootForwards();
        for (var i = 0; i < forwards.Count; i++)
            if (await sender.SendCorpseLootForwardAsync(forwards[i]).ConfigureAwait(false))
                CorpseLootForwardsSent++;

        var registrations = _world.DrainCorpseLootRegistrations();
        for (var i = 0; i < registrations.Count; i++)
            if (await sender.SendCorpseLootRegisterAsync(registrations[i]).ConfigureAwait(false))
                CorpseLootRegistrationsSent++;

        var gone = _world.DrainCorpseLootGone();
        for (var i = 0; i < gone.Count; i++)
            if (await sender.SendCorpseLootGoneAsync(gone[i]).ConfigureAwait(false))
                CorpseLootGoneSent++;
    }

    private async Task TickLoopAsync(CancellationToken ct)
    {
        var ticksPerSecond = _options.TicksPerSecond > 0 ? _options.TicksPerSecond : 60;
        var targetIntervalTicks = Stopwatch.Frequency / ticksPerSecond;
        var nextDeadline = Stopwatch.GetTimestamp();
        var sw = new Stopwatch();

        while (!ct.IsCancellationRequested)
        {
            nextDeadline += targetIntervalTicks;
            var now = Stopwatch.GetTimestamp();
            var waitTicks = nextDeadline - now;

            if (waitTicks > 0)
            {
                var waitMs = (int)Math.Max(1, waitTicks * 1000 / Stopwatch.Frequency);
                try
                {
                    await Task.Delay(waitMs, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            else
            {
                // 落后了：补 tick，但有上限——否则一次长停顿会让补 tick 越补越落后。
                var behind = -waitTicks / targetIntervalTicks;
                if (behind > MaxCatchUpTicksPerLoop)
                {
                    _log?.Invoke($"DsHostRunner：tick 落后 {behind} 帧，丢弃超出上限的积压（防止死亡螺旋）。");
                    nextDeadline = Stopwatch.GetTimestamp();
                }
            }

            sw.Restart();
            try
            {
                await RunSingleTickAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 单 tick 异常不能杀死整个 DS：记录后继续（否则一个坏输入就能下线整张地图）。
                _log?.Invoke($"DsHostRunner：tick 异常（已跳过）：{ex.Message}");
            }
            sw.Stop();

            var budgetMs = 1000.0 / ticksPerSecond;
            if (sw.Elapsed.TotalMilliseconds > budgetMs * 2 && TicksExecuted % 60 == 0)
            {
                _log?.Invoke($"[perf] tick 耗时 {sw.Elapsed.TotalMilliseconds:F2}ms 超过预算 {budgetMs:F2}ms（ServerTick={_world.ServerTick} 玩家={_world.PlayerCount} 怪={_world.MonsterCount}）");
            }

            // 周期性状态摘要（每 600 tick ≈ 10s@60Hz）
            // 为什么要带实体数：刷怪点"配置成功"与"世界里真的站着 N 只怪"是两件事。
            // 从库里导出内容 → 装配 → 首刷这条链第一次跑通时，日志只有"已配置 6 个刷怪点"，
            // 没有任何一行能证明怪真的生成了；NPC 那一侧本来就有"已生成 N"的回执，这边补齐。
            // 计数器 _monstersById 同时含脚本生成的 NPC，所以标签写"在位实体(含NPC)"而不是"怪物数"——
            // 一个会说谎的标签比没有标签更糟。
            // 2026-10-27 再补两格：巡逻到点与施法起手。它们回答的是"内容里那两格（巡逻线、技能挂载）
            // 到底有没有在改变世界"——之前这两格零回执，"库里画了 13 个点"与"装配后没人走那条线"
            // 在日志里长得一模一样。**读法**：巡逻到点应当随时间往上涨（不需要有人在场景里）；
            // 施法起手在**没有玩家参战**时恒为 0 是预期而不是故障（施法要先有威胁目标）。
            // 标签写"含NPC线"：路线解析那条式子本来就先查怪物内容、查不到才退 NPC 内容
            // （`ResolveRouteObject` 的 NpcContent.Path 那一半，实测生产包 路线=0 时这里仍涨到 5，
            // 涨的就是 NPC 作息那条线）——一个会说谎的标签比没有标签更糟。
            // 2026-10-28 再补第三格 `求援叫起`（切片 56 给 5 只普通怪配了求援位 + AC 的 9.144 米半径）：
            // **读法**它与施法起手同一类——没有玩家进战时恒为 0 是预期，不是故障；
            // 有人开打之后仍然一路是 0，才说明"库里的求援位"没走到世界（合取里缺哪一格见 audit 那几句）。
            if (TicksExecuted > 0 && TicksExecuted % 600 == 0)
            {
                _log?.Invoke($"[DsHost] 状态摘要 Ticks={TicksExecuted} 玩家={_world.PlayerCount} 在位实体(含NPC)={_world.MonsterCount} 尸体={_world.MonsterCorpseCount} 巡逻到点(含NPC线)={_world.MonsterPatrolPointsReached} 施法起手={_world.MonsterCastStartEvents} 求援叫起={_world.MonsterAssistSeeds} 并组={_world.MonsterLeashGroupsLinked} 共享刷新={_world.MonsterLeashSharedRefreshes} 宽限刷新={_world.MonsterLeashExtensions} 尸体登记={_world.MonsterCorpseLootRegistered} 尸体取走={_world.MonsterCorpseLootTaken} 尸体登记失败={_world.MonsterCorpseLootRegisterFailures} 尸体上送={CorpseLootRegistrationsSent} 尸体作废={CorpseLootGoneSent} 拾取转发={CorpseLootForwardsSent} 拾取当场拒={CorpseLootRequestsRejected} 拾取入包={CorpseLootResultsApplied} 拾取请求={_dataPlane.CorpseLootRequestsSeen} 拾取数据面拒={_dataPlane.CorpseLootRejected} 拾取结果包={_world.CorpseLootResultPacketsQueued} 拾取越权={_world.CorpseLootRejectedNotYours} 拾取欠任务={_world.CorpseLootRejectedCondition} 拾取权威拒={_world.CorpseLootResultsRejected} 拾取到期提示={_world.CorpseLootExpiredNotices} 导航缺图={_world.MonstersWantingNavWithoutGrid} 受控玩家={_world.PlayerStatusActiveCount} 状态施加={_world.PlayerStatusAppliedCount} 状态到期={_world.PlayerStatusExpiredCount} 状态被拒={_world.PlayerStatusRejectedCount} 输入被控={_world.InputBlockedByStatus} 输入被减速={_world.InputSlowedByStatus} 动作被控拒={_world.CombatActionRejectedByStatus} 怪受控={_world.MonsterStatusAppliedCount} 怪态被拒={_world.MonsterStatusRejectedCount} 怪态无运行态={_world.MonsterStatusUnsupportedCount} 喊话={_world.MonsterSayEvents} 喊话指针落空={_world.MonsterSayPointerMisses} 临终台词={_world.MonsterDeathSayEvents} 应援台词={_world.MonsterAssistSayEvents} 无路脱战={_world.MonsterNoPathEvades} 收帧={_dataPlane.ReceivedFrameCount} 丢帧={_dataPlane.DroppedFrameCount} 战斗动作={_dataPlane.CombatActionCount} 战斗命中={_dataPlane.CombatActionHitCount} 战斗超射程={_dataPlane.CombatActionOutOfRangeCount} 战斗无效={_dataPlane.CombatActionInvalidCount} 战斗回位免伤={_dataPlane.CombatActionEvadingCount} 战斗其它档={_dataPlane.CombatActionOtherOutcomeCount} 战斗限频={_dataPlane.CombatActionRateLimitedCount} 战斗无会话={_dataPlane.CombatActionRejectedNoSessionCount} 属性拉取={_world.StatsFetchedCount} 属性失败={_world.StatsFetchFailedCount} 属性待落地={_world.PendingStatsCount} 战斗几何=({_world.LastCombatAttackerX:F1},{_world.LastCombatAttackerY:F1})->({_world.LastCombatTargetX:F1},{_world.LastCombatTargetY:F1}) 射程={_world.LastCombatRange:F1} 无会话输入={_dataPlane.InputWithoutSessionCount} 解码失败={_dataPlane.DecodeFailureCount} 重复输入={_world.DuplicateInputDroppedCount} 批次发送={BatchesSent} 批次失败={BatchesFailed} 事件产出={GameplayEventsProduced} 事件发送={GameplayEventsSent} 会话移除={SessionsRemoved} 队伍名册应用={_world.TeamRosterApplied} 队伍名册错过={_world.TeamRosterMissed} 队友并入经验={_world.KillXpTeammatesAdded} 队友超奖励距离={_world.KillXpTeammatesOutOfRange} AoiGroups={LastAoiGroupCount} AvgEntitiesPerGroup={LastAvgEntitiesPerGroup:F1}");
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try { _cts?.Cancel(); } catch { /* 忽略 */ }

        // 先摘标志再排干 Channel：之后任何 RunSingleTickAsync 都会走同步发送路径，
        // 而不是把批次投进一个即将被关闭的 Channel（那会变成静默丢弃）。
        _sendPumpRunning = false;

        // Sprint 4：先标记 Channel 完成，等待发送泵排干剩余批次。
        _sendChannel.Writer.TryComplete();
        if (_sendPumpTask is not null)
        {
            try { await _sendPumpTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { /* 忽略 */ }
        }

        if (_loop is not null)
        {
            try { await _loop.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { /* 忽略 */ }
        }

        await _dataPlane.DisposeAsync().ConfigureAwait(false);

        _hotReloader?.Dispose();

        _cts?.Dispose();
        _cts = null;
        _loop = null;
        _sendPumpTask = null;
        DataPlaneStarted = false;
        IsSelfDriven = false;
        _sendPumpRunning = false;
    }

    /// <summary>
    /// Sprint 4：后台发送泵——从 Channel 消费已编码的快照批次并异步发送。
    /// <para>
    /// 与 tick 线程解耦：模拟节拍不受网络 IO 延迟影响，快照产出更稳定。
    /// 异常不终止泵（单批失败只计数，下批继续）；取消时自然退出。
    /// </para>
    /// </summary>
    private async Task SendPumpAsync(CancellationToken ct)
    {
        await foreach (var batch in _sendChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            try
            {
                var ok = await _sender!.SendSnapshotBatchAsync(batch, ct).ConfigureAwait(false);
                if (ok) BatchesSent++;
                else BatchesFailed++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                BatchesFailed++;
                _log?.Invoke($"[DsHost] 发送泵异常: {ex.Message}");
            }
        }
    }
}
