using System;
using System.Threading.Tasks;
using Orleans;
using Horizon.Game.Message.Sync;
using Horizon.Game.Message.Sync.Components;

namespace Horizon.Orleans.Interface.World;

/// <summary>
/// Zone 分片 grain 契约（P2-b）。<br/>
/// 一个 ZoneShard 负责若干 ChunkCell 的权威状态 + AOI 订阅 + 批量扇出。
/// Grain Primary Key = shardId（由上层根据 chunk 哈希分配）。
/// </summary>
/// <remarks>
/// 本契约只暴露 P2-b 所需的订阅/扇出/tick 操作。P3+ 会扩展：
/// <list type="bullet">
///   <item>持久化 chunk op log（到 SQL Server 的 <c>chunk_state</c> 表）。</item>
///   <item>与 <see cref="IWorldDiffLogGrain"/> 对接产生 <see cref="WorldChunkDiffPacket"/>。</item>
/// </list>
/// </remarks>
[global::Orleans.CodeGeneration.Version(1)]
public interface IZoneShardGrain : IGrainWithIntegerKey
{
    /// <summary>给 sessionId 订阅一组 chunk（Morton 键数组）。返回新增订阅条数。</summary>
    Task<int> SubscribeSessionAsync(long sessionId, ulong[] mortonKeys);

    /// <summary>给 sessionId 退订一组 chunk。返回移除条数。</summary>
    Task<int> UnsubscribeSessionAsync(long sessionId, ulong[] mortonKeys);

    /// <summary>
    /// 位置驱动订阅更新：传入 session 的世界坐标（Flax Y-up），grain 侧自动计算 AOI 差异并更新订阅。
    /// 替代 SubscribeSessionAsync + UnsubscribeSessionAsync 的双 RPC 路径，
    /// 将 RPC 参数从 ~26000 个 ulong（R=28 下 ~208KB）降为 3 个 float + 1 个 long（24 字节）。
    /// 坐标系：Flax Y-up（X=左右, Y=上下, Z=前后），grain 内部转换为 ECS Z-up 计算 chunk。
    /// </summary>
    /// <param name="sessionId">角色 ID。</param>
    /// <param name="x">Flax Y-up 世界坐标 X。</param>
    /// <param name="y">Flax Y-up 世界坐标 Y（高度）。</param>
    /// <param name="z">Flax Y-up 世界坐标 Z。</param>
    /// <returns>实际新增 + 移除的订阅条数总和。</returns>
    Task<int> UpdateSessionPositionAsync(long sessionId, float x, float y, float z);

    /// <summary>会话整体离线清理。返回被移除的条数。</summary>
    Task<int> RemoveSessionAsync(long sessionId);

    /// <summary>
    /// 对一批 <see cref="WorldChunkDiffPacket"/> 做扇出，返回"每个目标 sessionId 收到哪些 diff 下标"的映射，
    /// 上层据此走 Gateway 本地扇出或 stream pub-sub。
    /// </summary>
    /// <param name="diffs">本批待广播的 diff；每个元素的 <see cref="WorldChunkDiffPacket.ChunkMortonKey"/> 决定目标。</param>
    Task<FanOutResult[]> BroadcastChunkDiffsAsync(WorldChunkDiffPacket[] diffs);

    /// <summary>返回订阅了给定 chunk 的 sessionId 数组（诊断 / 监控用）。</summary>
    Task<long[]> GetSubscribersAsync(ulong mortonKey);

    /// <summary>返回 (会话数, chunk 数) 快照。</summary>
    Task<(int SessionCount, int ChunkCount)> GetStatsAsync();

    /// <summary>
    /// 注册一个 <see cref="IZoneShardFanoutObserver"/> 到本分片（P6-b 运行时连线）。<br/>
    /// 每次 <see cref="BroadcastChunkDiffsAsync"/> 产生扇出时，grain 会遍历所有已注册观察者并调用
    /// <see cref="IZoneShardFanoutObserver.OnChunkDiffAsync"/>。一个 gateway 实例用一个固定
    /// <paramref name="subscriptionId"/> 多次注册等价于覆盖（幂等）。
    /// </summary>
    Task SubscribeFanoutAsync(Guid subscriptionId, IZoneShardFanoutObserver observer);

    /// <summary>按 <paramref name="subscriptionId"/> 退订本分片 fanout（通常在 gateway 下线/关闭时调用）。</summary>
    Task UnsubscribeFanoutAsync(Guid subscriptionId);

    /// <summary>
    /// 执行一次 tick 周期：回放所有已注册实体的输入序列，校验位置偏差并生成 correction。
    /// </summary>
    /// <param name="tickTime">本次 tick 的模拟时间戳（秒）。</param>
    /// <returns>本次 tick 处理的实体数量。</returns>
    Task<int> TickAsync(double tickTime);

    /// <summary>
    /// 注册一个模拟实体到本分片。
    /// </summary>
    /// <param name="entityId">实体 ID。</param>
    /// <param name="initialX">初始位置 X。</param>
    /// <param name="initialY">初始位置 Y。</param>
    /// <param name="initialZ">初始位置 Z。</param>
    /// <param name="maxSpeed">最大水平速度（米/秒）。</param>
    Task RegisterEntityAsync(ulong entityId, float initialX, float initialY, float initialZ, float maxSpeed = 6f);

    /// <summary>
    /// 原子进入世界：先建立角色的初始 AOI 订阅，再注册权威实体并下发 ECS 生命周期基线。
    /// </summary>
    /// <param name="sessionId">接收同步的会话 ID（当前为角色 ID）。</param>
    /// <param name="entityId">要注册的权威实体 ID。</param>
    /// <param name="initialX">初始 X 坐标。</param>
    /// <param name="initialY">初始 Y 坐标。</param>
    /// <param name="initialZ">初始 Z 坐标。</param>
    /// <param name="initialInterestChunks">初始 AOI 兴趣集。</param>
    /// <param name="maxSpeed">最大水平速度（米/秒）。</param>
    Task EnterWorldAsync(
        long sessionId,
        ulong entityId,
        float initialX,
        float initialY,
        float initialZ,
        ulong[] initialInterestChunks,
        float maxSpeed = 6f);

    /// <summary>
    /// 从本分片注销一个模拟实体。
    /// </summary>
    /// <param name="entityId">实体 ID。</param>
    Task UnregisterEntityAsync(ulong entityId);

    /// <summary>
    /// 批量续约实体租约。<br/>
    /// 网关每 20 秒调用一次，为所有在线角色的实体续约。<br/>
    /// 超过租约期（默认 90 秒）未续约的实体将被视为孤儿实体（网关崩溃/断线未清理），
    /// 由 <see cref="ZoneShardGrain.TickAsync"/> 自动注销并广播 Despawn。
    /// </summary>
    /// <param name="entityIds">需要续约的实体 ID 列表。</param>
    /// <returns>实际续约的实体数量（不存在的实体会被跳过）。</returns>
    Task<int> RenewLeaseAsync(ulong[] entityIds);

    /// <summary>
    /// 续约会话订阅租约（不动实体）。<br/>
    /// 边界分片上的会话是"纯订阅"（无实体，实体租约续约覆盖不到），
    /// 由网关每 20 秒按其跟踪的边界分片集合调用本方法刷新订阅租约。<br/>
    /// 超过订阅租约期未续约且本分片无对应实体的会话，将被孤儿清理定时器驱逐
    /// （防止网关 Despawn 被跳过/网关重启场景下 AOI 订阅永久残留、广播持续扇出死会话）。
    /// </summary>
    /// <param name="sessionId">会话 ID（= characterId）。</param>
    /// <returns>会话在本分片存在订阅并已刷新返回 true；否则 false。</returns>
    Task<bool> RenewSessionLeaseAsync(long sessionId);

    /// <summary>
    /// 向实体追加输入包（由上层调用，通常在收到客户端 input 时）。
    /// </summary>
    /// <param name="entityId">目标实体 ID。</param>
    /// <param name="input">输入包。</param>
    /// <param name="reportedEndX">客户端报告的终点 X。</param>
    /// <param name="reportedEndY">客户端报告的终点 Y。</param>
    /// <param name="reportedEndZ">客户端报告的终点 Z。</param>
    Task SubmitInputAsync(ulong entityId, InputPacket input, float reportedEndX, float reportedEndY, float reportedEndZ);

    /// <summary>
    /// 翻越（Traversal）请求：按 <c>SimWorld.TryBeginTraversal</c> 的限值/冷却/起点贴合规则裁决，
    /// 受理后由分片的权威步进按共享曲线推进位置。
    /// </summary>
    /// <param name="request">客户端提交的翻越计划（ECS 坐标，米）。</param>
    /// <returns>裁决结果（含拒绝原因与权威位置回显），由网关原样回给发起客户端。</returns>
    Task<TraversalResultPacket> SubmitTraversalRequestAsync(TraversalRequestPacket request);

    /// <summary>
    /// 客户端请求 baseline 重传（收到 <see cref="BaselineResyncRequestPacket"/> 时由 Gateway 路由调用）。
    /// 服务端收到后强制下一 tick 下发全量快照。
    /// </summary>
    /// <param name="entityId">请求客户端的角色实体 ID。</param>
    /// <param name="expectedBaselineTick">客户端期望的 baseline tick。</param>
    /// <param name="clientLastAppliedTick">客户端最后已应用的 baseline tick。</param>
    Task RequestBaselineResyncAsync(ulong entityId, long expectedBaselineTick, long clientLastAppliedTick);

    Task SubmitSkillCastAsync(ulong entityId, int skillId, ulong targetId);

    Task CompleteSkillCastAsync(ulong entityId, float damage, ulong targetId, bool isCritical);

    /// <summary>
    /// 生成并广播一条交互槽状态同步包（阶段 5）。
    /// 构造 <see cref="InteractionSyncPacket"/> 并通过现有 fanout 机制推送到 AOI 兴趣集内的玩家，
    /// 参照 <see cref="EventPacket"/> 的 fanout 模式。
    /// </summary>
    /// <param name="slotIdx">交互槽索引（同一 InteractableId 下可有多个槽位）。</param>
    /// <param name="interactableId">可交互对象的 NetworkId。</param>
    /// <param name="interactorId">交互者（玩家）的 NetworkId。</param>
    /// <param name="stateBits">交互状态位标志（占用/进行中/结束/被抢占等）。</param>
    /// <param name="serverTick">本包对应的服务器 tick；传 0 时由 grain 使用当前 tick。</param>
    Task GenerateInteractionSync(int slotIdx, long interactableId, long interactorId, byte stateBits, long serverTick);

    // ===== Task B.5：角色同步扩展 =====

    /// <summary>
    /// Task B.5.4：触发动画 Montage 事件（开始/结束），写入待下发队列，由下次 TickAsync 下发。
    /// </summary>
    /// <param name="entityId">目标实体 ID。</param>
    /// <param name="montageId">Montage 资源 ID（0 表示停止当前 Montage）。</param>
    /// <param name="animInstanceId">动画实例 ID。</param>
    /// <param name="playRate">播放速率。</param>
    /// <param name="isLooping">是否循环。</param>
    Task TriggerMontageAsync(ulong entityId, uint montageId, uint animInstanceId, float playRate = 1f, bool isLooping = false);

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
    /// <param name="nickname">角色昵称（null 表示不更新；随 Identity 于 Spawn 下发给 AOI 客户端，供头顶名牌显示）。</param>
    Task UpdateCharacterAttributesAsync(
        ulong entityId,
        int mana = -1, int maxMana = -1,
        int level = -1, long exp = -1,
        int stamina = -1, int maxStamina = -1,
        int hp = -1, int maxHp = -1,
        uint stateBits = uint.MaxValue,
        string? nickname = null,
        string? title = null);

    /// <summary>
    /// Task B.5.2：更新角色移动状态（移动模式/水平速度）。
    /// </summary>
    /// <param name="entityId">目标实体 ID。</param>
    /// <param name="mode">移动模式。</param>
    /// <param name="velX">水平速度 X。</param>
    /// <param name="velY">水平速度 Y。</param>
    Task UpdateMovementStateAsync(ulong entityId, MovementMode mode, float velX, float velY);

    // ===== Task C.4：场景对象状态管理 =====

    /// <summary>
    /// Task C.4.2：处理客户端场景对象交互意图。
    /// 校验冷却/归属/状态合法性后更新 StateBits/OwnerCharacterId/CooldownEndTick，
    /// 生成 <see cref="SceneObjectSyncPacket"/> 并通过 <see cref="BroadcastSceneObjectSyncAsync"/> 下发。
    /// </summary>
    /// <param name="interactorId">交互者（玩家）角色 ID。</param>
    /// <param name="objectId">场景对象 ID。</param>
    /// <param name="intentBits">交互意图状态位（低 4 位有效，参考 <see cref="SceneObjectStateBits"/>）。</param>
    /// <returns>true 表示交互成功并已下发；false 表示校验失败。</returns>
    Task<bool> HandleSceneObjectInteract(ulong interactorId, ulong objectId, uint intentBits);

    /// <summary>
    /// 快速旅行：把玩家权威位置直接对齐到目标坐标（服务端权威，避免被瞬移检测纠正回滚）。
    /// <para>
    /// 内部会走 <c>SimWorld.TeleportTo</c>（对齐权威位置 + 重置瞬移/漂移基线 + 丢弃传送前的待处理输入），
    /// 并镜像到广播用的实体表、强制下一 tick 下发全量快照。
    /// </para>
    /// </summary>
    /// <param name="entityId">玩家实体 Id（与 session/角色 Id 一致）</param>
    /// <param name="x">目标位置 X（Flax：左右）</param>
    /// <param name="y">目标位置 Y（Flax：上下）</param>
    /// <param name="z">目标位置 Z（Flax：前后）</param>
    /// <param name="yawRadians">目标朝向（弧度）</param>
    /// <returns>true 表示已应用；false 表示实体不存在等失败原因。</returns>
    Task<bool> RequestFastTravelAsync(ulong entityId, float x, float y, float z, float yawRadians);

    /// <summary>
    /// 客户端上报"星球局部原点在 Flax 世界的锚点 + 当前区域号"，供服务端权威地面采样重建
    /// Flax 世界 ↔ 星球 ECEF 的映射（见 <c>PlanetAnchorGroundSampler</c>）。
    /// <para>为什么需要：服务端没有 Flax 物理，权威地面只能靠星球高度场；而高度场按 ECEF 取数，
    /// SimWorld 的坐标却是客户端 Flax 世界厘米。两者只差一个平移（轴序一致），这个平移就是锚点，
    /// 只有客户端知道（它由场景里地形 Actor 的摆放决定）。落位与换区时各报一次。</para>
    /// <para>未上报前服务端保持原有 WorldFloorZ 兜底（不判地面），上报后权威地面与客户端射线同公式。</para>
    /// </summary>
    /// <param name="entityId">玩家实体 Id</param>
    /// <param name="regionId">客户端当前星球区域 Id（RegionKey.ToId）</param>
    /// <param name="anchorX">锚点 Flax X（厘米，左右）</param>
    /// <param name="anchorY">锚点 Flax Y（厘米，上下）</param>
    /// <param name="anchorZ">锚点 Flax Z（厘米，前后）</param>
    Task SetPlanetLocalFrameAsync(ulong entityId, long regionId, float anchorX, float anchorY, float anchorZ);

    /// <summary>
    /// Task C.4：注册场景对象到本分片（初始化时由上层调用，填充内部状态表）。
    /// </summary>
    /// <param name="objectId">场景对象 ID。</param>
    /// <param name="objectType">对象类型。</param>
    /// <param name="initialStateBits">初始状态位。</param>
    /// <param name="transformX">初始位置 X（0 表示无 Transform）。</param>
    /// <param name="transformY">初始位置 Y。</param>
    /// <param name="transformZ">初始位置 Z。</param>
    Task RegisterSceneObjectAsync(ulong objectId, SceneObjectType objectType, uint initialStateBits,
        float transformX = 0f, float transformY = 0f, float transformZ = 0f);

    /// <summary>
    /// Task 19：返回当前 ZoneShard 的负载指标快照（实体数/会话数/chunk 数/上次 tick 耗时等）。
    /// 用于未来 sharding 路由决策和监控。
    /// </summary>
    Task<ZoneShardLoadMetrics> GetLoadMetricsAsync();

    /// <summary>
    /// 返回当前已注册的所有实体 ID（用于网关侧实体恢复检测）。<br/>
    /// 网关续约时发现 renewed < expected，可调用此方法确认哪些实体丢失（Grain 重启/状态丢失），
    /// 然后重新调用 EnterWorldAsync 恢复实体。
    /// </summary>
    Task<ulong[]> GetRegisteredEntityIdsAsync();

    /// <summary>
    /// 返回以 <paramref name="selfEntityId"/> 为中心、水平半径 <paramref name="radius"/> 内的其它实体 ID（不含自身）。
    /// 供聊天「附近」频道解析收件人；水平面为 X/Y（Z 为高度，见 <c>SimulatedEntity.Vz</c>）。
    /// </summary>
    /// <param name="selfEntityId">发起者实体 ID（不在结果中）。</param>
    /// <param name="radius">水平半径（与分片内位置同单位）。</param>
    /// <param name="maxCount">最多返回数量（防止超大分片扇出；&lt;=0 时取默认上限）。</param>
    Task<ulong[]> GetNearbyEntityIdsAsync(ulong selfEntityId, float radius, int maxCount);

    /// <summary>
    /// 查询指定实体 ID 是否已在当前分片中注册（用于交互等场景的身份防伪校验）。
    /// </summary>
    /// <param name="entityId">实体网络 ID。</param>
    /// <returns>true 表示该实体已注册。</returns>
    Task<bool> HasEntityAsync(ulong entityId);

    /// <summary>
    /// v18：记录玩家当前选中的目标并广播 <c>TargetStatePacket</c>（AOI 内其他玩家可见）。
    /// <para>targetId=0 表示取消选中；非 0 时校验目标实体存在，不存在则忽略（不改写旧值）。</para>
    /// </summary>
    /// <param name="characterId">选中者角色 ID。</param>
    /// <param name="targetId">目标实体 ID（0 = 取消）。</param>
    /// <param name="targetKind">目标种类（<c>NetworkEntityType</c> 数值，仅诊断）。</param>
    Task SetClientTargetAsync(ulong characterId, ulong targetId, byte targetKind);
}

/// <summary>扇出结果：一个 session 收到哪些 diff（按原 <c>diffs</c> 数组下标表示）。</summary>
[GenerateSerializer]
public readonly record struct FanOutResult(
    [property: Id(0)] long SessionId,
    [property: Id(1)] int[] DiffIndices);
