using Orleans;
using System;
using System.Threading.Tasks;
using Horizon.Game.Message;
using System.Collections.Generic;
using Horizon.Share.Dtos.Games;
using Horizon.Game.Message.Network;
using Horizon.Game.Message.Combat;
using Horizon.Orleans.Interface.World;

namespace Horizon.Orleans.Interface
{
    /// <summary>
    /// 角色Grain接口 - 负责角色数据管理和游戏逻辑
    /// </summary>
    [global::Orleans.CodeGeneration.Version(1)]
    public interface ICharacterGrain : IGrainWithIntegerKey
    {
        /// <summary>
        /// 创建新角色
        /// </summary>
        /// <param name="request">创建角色请求</param>
        /// <returns>创建角色响应</returns>
        Task<CreateCharacterResponse> CreateCharacterAsync(CreateCharacterRequest request);

        /// <summary>
        /// 获取角色信息
        /// </summary>
        /// <param name="characterId">角色Id</param>
        /// <returns>角色信息</returns>
        Task<CharacterInfo> GetCharacterInfoAsync(GameQueryDto gameQueryDto);

        /// <summary>
        /// 加经验并按曲线升等——<b>服务端唯一的等级写入口</b>。
        /// <para>
        /// 角色表的 <c>experience</c> 列自创建置 0 后全仓再无任何写入方，也没有升等逻辑；
        /// 而技能习得门槛读 <c>learn_level_require</c>。等级不可变等于黄/玄/地/天阶在游戏里永远走不到，
        /// §14 的动态条件只剩白阶可达。曲线与上限收敛在 ProgressionCurve 一处，调用方不要自己算。
        /// </para>
        /// </summary>
        /// <param name="amount">经验增量，必须为正；一次可跨多级。</param>
        Task<AddExpResult> AddExpAsync(long amount);

        Task<AddExpResult> AddExpWithOperationAsync(long amount, string operationId);

        /// <summary>
        /// 扣除当前等级内的经验余量（修为研习的结算口）。不足则原样拒绝、不改任何状态；
        /// 回执里的 <see cref="AddExpResult.Experience"/> 是扣完之后的余量。
        /// </summary>
        Task<AddExpResult> SpendExperienceAsync(long amount);
        /// <summary>
        /// 获取用户所有角色
        /// </summary>
        /// <param name="gameUserId"></param>
        /// <returns></returns>
        Task<List<CharacterInfo>> GetAllCharactersAsync(GameQueryDto gameQueryDto);
        /// <summary>
        /// 角色进入游戏
        /// </summary>
        /// <param name="request">进入游戏请求</param>
        /// <returns>进入游戏响应</returns>
        Task<EnterGameResponse> EnterGameAsync(EnterGameRequest request);

        /// <summary>
        /// 角色进入游戏（带权威归属校验）。
        /// <para>
        /// <paramref name="expectedUserId"/> 必须由网关从<b>已验签 AuthToken</b> 解析出的通行证
        /// 反查得到的游戏用户 ID；&gt;0 时角色必须属于该用户，否则拒绝。
        /// 传 0 表示旧链路不做归属校验（仅供内部/兼容调用）。
        /// </para>
        /// </summary>
        Task<EnterGameResponse> EnterGameAsync(EnterGameRequest request, long expectedUserId);

        /// <summary>
        /// 角色离线
        /// </summary>
        /// <returns>是否成功</returns>
        Task<bool> GoOfflineAsync();

        /// <summary>
        /// 检查角色是否在线
        /// </summary>
        /// <returns>是否在线</returns>
        Task<bool> IsOnlineAsync();

        /// <summary>
        /// 处理死亡
        /// </summary>
        /// <param name="request">死亡消息</param>
        /// <returns>处理结果</returns>
        Task<DeathMessage> HandleDeathAsync(DeathMessage request);

        /// <summary>
        /// 复活
        /// </summary>
        /// <param name="request">复活请求</param>
        /// <returns>复活响应</returns>
        Task<ResurrectMessage> ResurrectAsync(ResurrectMessage request);

        // ===== P1.1 统一角色状态模型：空间生命周期钩子 =====

        /// <summary>
        /// 角色进入空间（ZoneShard Spawn）时由 <see cref="IZoneShardGrain"/> 调用。<br/>
        /// CharacterGrain 据此：(1) 记录当前所在 ZoneShard；(2) 将权威 RPG 属性推送到 ZoneShard 广播缓存。
        /// </summary>
        /// <param name="zoneShardId">所在 ZoneShard 的 Grain Key。</param>
        Task OnEnterZoneAsync(long zoneShardId);

        /// <summary>
        /// 角色离开空间（ZoneShard Despawn）时由 <see cref="IZoneShardGrain"/> 调用。<br/>
        /// CharacterGrain 据此：(1) 持久化最终状态；(2) 清除所在空间标记。
        /// </summary>
        /// <param name="zoneShardId">离开的 ZoneShard 的 Grain Key。</param>
        /// <param name="finalHp">离开时的最终 HP。</param>
        /// <param name="reason">离开原因。</param>
        Task OnLeaveZoneAsync(long zoneShardId, int finalHp, ZoneLeaveReason reason);

        /// <summary>
        /// 请求 HP 变更（战斗伤害/治疗/环境伤害）。<br/>
        /// CharacterGrain 作为 RPG 权威裁决实际伤害（含防御/减伤/Buff），
        /// 并将新 HP 推送到 ZoneShard 广播缓存。
        /// </summary>
        /// <param name="hpDelta">HP 变化量（负数为伤害，正数为治疗）。</param>
        /// <param name="sourceId">伤害/治疗来源实体 ID（0 表示环境）。</param>
        /// <param name="damageType">伤害类型。</param>
        /// <returns>实际 HP 变化量及是否导致死亡。</returns>
        Task<HpChangeResult> RequestHpChangeAsync(int hpDelta, ulong sourceId, DamageType damageType);

        /// <summary>
        /// 五行权威裁决版 HP 变更。与 <see cref="RequestHpChangeAsync"/> 走同一具裁决体，
        /// 区别只是把攻方所用元素与攻方五行破防带进来。<br/>
        /// 减免口径由 <c>ElementalDamageResolver</c> 单点提供：
        /// 有效防御 = max(0, 通用防御 + 守方命中行五行防御(已高者计) - 攻方破防(已高者计))，
        /// 曲线 100 常数，克制倍率只作用于攻方取行。
        /// </summary>
        /// <param name="hpDelta">HP 变化量（负数为伤害，正数为治疗）。</param>
        /// <param name="sourceId">伤害/治疗来源实体 ID（0 表示环境）。</param>
        /// <param name="damageType">伤害类型。</param>
        /// <param name="attackElement">攻方所用五行（1~5；0 = 无属性，按守方最高防御行处理）。</param>
        /// <param name="attackerPenetration">攻方五行破防（各来源取最高后的最终向量）。</param>
        /// <param name="defenderBuffDefense">
        /// 守方当前生效 Buff 的五行防御（取高侧）。Buff 记录在战斗侧（CombatGrain 的 ActiveEffects），
        /// 而防御裁决在角色档案侧，所以由战斗侧把这份<b>临时增量</b>随请求带来，
        /// 与档案自己的常驻来源一起走同一套"已高者计"聚合——两侧各存一份防御会各自漂移。
        /// </param>
        Task<HpChangeResult> RequestElementalHpChangeAsync(int hpDelta, ulong sourceId, DamageType damageType,
            int attackElement, Horizon.Game.Message.Combat.ElementStatVector attackerPenetration,
            Horizon.Game.Message.Combat.ElementStatVector defenderBuffDefense);

        /// <summary>
        /// 失效并重算角色侧权威战斗画像（通用攻防基值 + 五行三行来源）。
        /// <para>
        /// 穿戴/卸下、镶嵌宝石、加点、技能变更后必须由对应写路径调用：CharacterGrain 按角色 ID 寻址，
        /// 是唯一能被可靠定向失效的那一层，受击减免读的就是这份画像。
        /// 不在缓存里、也未被本方法失效的攻方侧画像由 CombatGrain 的 TTL 收敛。
        /// </para>
        /// </summary>
        Task RefreshCombatProfileAsync();

        /// <summary>
        /// 取角色侧权威战斗画像的下行快照（五行三行 + 通用攻防基值 + 五行属性值）。
        /// <para>
        /// 与受击裁决读的是<b>同一份</b> <c>CombatProfile</c>，所以面板显示的三行就是这一击真正生效的三行；
        /// 客户端自己的"加点 + 装备硬编码表"只在画像取不到时作为镜像兜底。
        /// </para>
        /// </summary>
        Task<Horizon.Game.Message.Network.CharacterAttributeRefreshResponse> GetCombatProfileSnapshotAsync();

        /// <summary>
        /// E4：取当前穿戴装备的权威贡献快照（汇总 + 套装档 + 逐件明细 + 装备版本号）。
        /// <para>
        /// 与受击裁决共用同一份 <c>EquipmentStatAggregator</c> 结果：网关回填
        /// <c>RoleEquipmentSyncMessage.Totals/SetTiers/Entries[i].Contribution</c>，
        /// 保证客户端面板/明细与战斗结算同源。
        /// </para>
        /// </summary>
        Task<Horizon.Game.Message.Network.EquipmentContributionInfo?> GetEquipmentContributionAsync();

        // ===== 角色位置缓存（用于 ZoneShardGrain 重激活后恢复实体位置） =====

        /// <summary>
        /// 更新角色最后已知位置（由 ZoneShardGrain 定期 fire-and-forget 调用）。
        /// 坐标为 ECS Z-up（X=左右, Y=前后, Z=上下）。
        /// </summary>
        Task UpdateLastPositionAsync(float x, float y, float z, float yaw);

        /// <summary>
        /// 更新角色位置——<b>客户端上报</b>来源（Pawn 驱动模式下客户端才是位置真相）。
        /// <para>
        /// 与 <see cref="UpdateLastPositionAsync"/> 的区别：本方法写入后会记录"客户端上报时刻"，
        /// 之后一段时间内 <see cref="UpdateLastPositionAsync"/>（DS 快照写回）<b>不再覆盖</b>本次值。
        /// </para>
        /// <para>
        /// 为什么需要区分：DS 通道下 DsPositionWritebackService 每几秒用 DS 快照位置刷缓存，
        /// 而 DS 的玩家实体是**另一套模拟**（Flax 地形 vs UE 地形），实测与客户端 Pawn 相差
        /// 数十米（退出点客户端 (-75.5,-4.3)，DS 认为在 (-5.1,-89.0)）。两者混写会让
        /// "离线位置"反复被拉回 DS 的漂移值。
        /// </para>
        /// </summary>
        /// <param name="x">ECS Z-up 左右。</param>
        /// <param name="y">ECS Z-up 前后。</param>
        /// <param name="z">ECS Z-up 上下（地面高度）。</param>
        /// <param name="yaw">朝向；传 <see cref="float.NaN"/> 表示"客户端未上报"，保留原值。</param>
        Task UpdateLastPositionFromClientAsync(float x, float y, float z, float yaw);

        /// <summary>
        /// 获取角色最后已知位置。
        /// 返回 null 表示无有效位置数据（首次创建角色或数据过期）。
        /// </summary>
        Task<(float X, float Y, float Z, float Yaw)?> GetLastPositionAsync();

        /// <summary>
        /// 获取远程玩家头顶名牌所需的**权威档案**（昵称/等级/称号）。
        /// <para>
        /// DS 灰度通道下握手由网关直接转发给 DS，不经过 <see cref="OnEnterZoneAsync"/> 的属性推送，
        /// 因此 DS 侧完全没有档案来源。网关在转发前调用本方法取权威值并写入握手包，
        /// 使远程玩家显示真实昵称与等级，而非 <c>Player_&lt;id&gt;</c> / <c>Lv.1</c> 占位。
        /// </para>
        /// </summary>
        Task<CharacterSyncProfile> GetSyncProfileAsync();

        /// <summary>
        /// 取角色进入 DS 战斗结算所需的**权威战斗属性**（等级 / 攻击力 / 防御 / 生命上限 / 暴击 / 闪避 / 累计经验）。
        /// <para>
        /// DS 权威世界的伤害内核以它为攻方数值：此前 DS 只有一份全局常量攻击力（10），
        /// 于是"角色面板攻上万、打怪每刀仍个位数"——技能与普攻都没把角色攻击力算进去。
        /// </para>
        /// <para>
        /// <see cref="CharacterCombatAttributes.AttackPower"/> =
        /// 角色表基值 <b>+ 当前穿戴装备物理攻击 + 加点/等级派生攻击增量</b>
        /// （后者取自 <c>AttributeDerivation.Derive(...).AttackBonus</c>，已含等级成长，与面板/受击画像同源）；
        /// <see cref="CharacterCombatAttributes.Defense"/> 已并入装备物理防御；
        /// 生命上限沿用已落库的血池（装备加成早已包含在其中），不重复叠加。
        /// </para>
        /// <para>
        /// 与 <c>GetCombatProfileSnapshotAsync</c> 的区别：本方法只给 DS 战斗内核所需的数值快照，
        /// 包含通用攻防、暴击/暴伤、命行、五行三行与等级防御曲线，供 <c>OrleansCharacterStatsSource</c>
        /// 直接映射为 DS 的逐玩家属性。查不到角色行返回 <c>null</c>（DS 侧回退全局默认，绝不编造）。
        /// </para>
        /// </summary>
        Task<CharacterCombatAttributes?> GetCombatAttributesAsync();

        /// <summary>
        /// 属性加点：提交**期望终态**（九项全量，全零即重置），服务端校验后写 grain 状态（Redis 缓存）
        /// 并 upsert <c>Game_HunduShijie_CharacterAttribute</c>（落库）。
        /// <para>
        /// 校验失败时不落库、不改缓存，响应里回当前权威分配，客户端据此回滚预览，因此无需额外的查询接口。
        /// </para>
        /// </summary>
        Task<AttributeAllocateResponse> AllocateAttributeAsync(ulong characterId, AttributeAllocationData desired);

        /// <summary>
        /// 存一份数字人外观。服务端不解释 blob，但三道闸一道不少：
        /// 已发布拒改、模板不一致拒收、Blob 校验和由服务端另算一遍再比（不信客户端自述）。
        /// </summary>
        Task<Horizon.Game.Message.Network.UpdateCharacterAppearanceResponse> UpdateAppearanceAsync(
            Horizon.Game.Message.Network.MetaHumanLookPayload look);

        /// <summary>读回已存的外观（没有则返回 null）。</summary>
        Task<Horizon.Game.Message.Network.MetaHumanLookPayload> GetAppearanceAsync();

        /// <summary>外观是否已发布（服务端判定，不是客户端 UI 判定；否则改包就能绕过）。</summary>
        Task<bool> IsAppearancePublishedAsync();

        /// <summary>
        /// 读回底部技能盘绑定（登录恢复）。返回的是权威快照的副本，<c>Success=true</c>；
        /// 从未保存过时 <c>Bindings</c> 为空表（同样是成功——"确知没有绑定"）。
        /// </summary>
        Task<Horizon.Game.Message.Network.HotkeyConfigMessage> GetHotkeyConfigAsync();

        /// <summary>
        /// 全量保存底部技能盘绑定。服务端做格位/类型/重复技能归一化后写 grain 状态，
        /// 回执带回归一化后的权威快照（客户端据此对齐，而不是假设自己传的都被原样收下）。
        /// </summary>
        Task<Horizon.Game.Message.Network.HotkeyConfigMessage> SaveHotkeyConfigAsync(
            System.Collections.Generic.List<Horizon.Game.Message.Network.HotkeyBinding> bindings);

        /// <summary>读取账号级游戏设置与设置页账号信息。首次读取返回服务端默认值。</summary>
        Task<Horizon.Game.Message.Network.PlayerSettingsSyncMessage> GetPlayerSettingsAsync();

        /// <summary>归一化并保存账号级游戏设置，回执携带权威终态。</summary>
        Task<Horizon.Game.Message.Network.PlayerSettingsSyncMessage> SavePlayerSettingsAsync(
            Horizon.Game.Message.Network.PlayerSettingsData settings);

        // ===== 终局：道纹位与本命神通（C-ENDGAME-STATE@1）=====

        /// <summary>为指定道纹累加层数，钳制在 0..MaxLayers(markType) 并持久化。</summary>
        Task AddDaoMarkLayerAsync(int markType, int delta);

        /// <summary>读取道纹位状态（未初始化时返回空状态）。</summary>
        Task<DaoMarkState> GetDaoMarkStateAsync();

        /// <summary>选择本命神通；仅在尚未选择（ArtId==0）时成功。</summary>
        Task<bool> ChooseNatalArtAsync(int artId);

        /// <summary>提升本命神通阶数；仅在 Tier&lt;3 时 +1 并返回 true。</summary>
        Task<bool> AdvanceNatalArtAsync();

        /// <summary>读取本命神通状态（未初始化时返回空状态）。</summary>
        Task<NatalArtState> GetNatalArtStateAsync();

        // ===== 终局：法则技施放 / 道纹组合 / 渡劫状态机（C-LAWSKILL@1 / C-DAOWEN-COMBO@1 / C-TRIBULATION@1）=====

        /// <summary>
        /// 主动施放法则技。lawId：1 时序 F-01 / 2 空间 F-02 / 3 因果 F-03 / 4 罡劲 F-04。
        /// 对应道纹层数不足阈值时返回 <c>Success=false, Message="道纹未满"</c>；
        /// 成功清层（时序/空间/罡劲清零、因果 -1）并返回效果持续秒数。
        /// </summary>
        Task<LawCastResult> TryCastLawSkillAsync(int lawId);

        /// <summary>按当前道纹层数重算已成立的道纹组合（F-06~F-11），写回并返回组合编号列表。</summary>
        Task<IReadOnlyList<int>> EvaluateCombosAsync();

        /// <summary>开启一场渡劫（重置阶段/窗口/完成标志），bossId 为目标天劫核心。</summary>
        Task StartTribulationAsync(int bossId);

        /// <summary>推进渡劫阶段：Phase&lt;5 时 +1 并设阶段截止；Phase 5 时开启 10s 渡劫窗口。</summary>
        Task<bool> AdvanceTribulationPhaseAsync();

        /// <summary>在渡劫窗口内触发终结爆发（道则爆发 F-14），窗口内成功则置 Completed。</summary>
        Task<bool> TriggerFinalBurstAsync();

        /// <summary>读取当前渡劫状态（未初始化时返回空状态）。</summary>
        Task<TribulationState> GetTribulationAsync();

        // ===== 终局：过渡事件状态机（T-01~T-05，C-TRANSITION-EVENT@1）=====

        /// <summary>
        /// 尝试触发过渡事件。eventId 1..5 对应 T-01~T-05，等级门槛 10/31/91/166/256，
        /// 且前一事件已完成；满足时置 CurrentEventId=eventId、Phase=1 并返回 true。
        /// </summary>
        Task<bool> TryTriggerTransitionAsync(int eventId);

        /// <summary>
        /// 结算过渡事件：成功则记入 Completed 并清 CurrentEventId；
        /// 失败只清 CurrentEventId，不扣境界/资源、不回退已完成（失败保护）。
        /// </summary>
        Task<bool> CompleteTransitionAsync(int eventId, bool success);

        /// <summary>读取过渡事件状态（未初始化时返回空状态）。</summary>
        Task<TransitionEventState> GetTransitionAsync();
    }

    /// <summary>
    /// 角色战斗属性（DS 权威伤害内核的攻方数值来源）。
    /// <para>
    /// 字段与 <c>CharacterEntity</c>（角色表）逐字对应：<c>AttackPower</c>/<c>Defense</c> 就是
    /// <c>CombatGrain</c> 算伤害时读的那两格（见 CharacterGrain 的 baseAttack 派生），
    /// 因此 DS 用它算出来的刀伤与 Orleans 侧同源。
    /// </para>
    /// </summary>
    [GenerateSerializer]
    public sealed class CharacterCombatAttributes
    {
        /// <summary>角色 ID（= 实体 ID）。</summary>
        [Id(0)] public ulong CharacterId { get; set; }

        /// <summary>等级（快照下发给远端名牌）。</summary>
        [Id(1)] public int Level { get; set; }

        /// <summary>通用攻击力（角色表基值；伤害 = 攻击力 × 系数）。</summary>
        [Id(2)] public float AttackPower { get; set; }

        /// <summary>通用防御力。</summary>
        [Id(3)] public float Defense { get; set; }

        /// <summary>生命上限。</summary>
        [Id(4)] public float MaxHealth { get; set; }

        /// <summary>当前生命。</summary>
        [Id(5)] public float CurrentHealth { get; set; }

        /// <summary>暴击率 [0,1]（角色表暂无独立列，取业务默认）。</summary>
        [Id(6)] public float CritRate { get; set; }

        /// <summary>闪避率 [0,1]（角色表暂无独立列，取业务默认）。</summary>
        [Id(7)] public float DodgeRate { get; set; }

        /// <summary>累计经验（-1 = 未读到；0 是合法值）。</summary>
        [Id(8)] public long Experience { get; set; }

        /// <summary>暴击伤害倍率（1.5 = 150%），与角色面板及 Orleans 战斗画像同源。</summary>
        [Id(9)] public float CritDamageMultiplier { get; set; } = 1.5f;

        /// <summary>自身命行（0 = 无属性，1..5 = 金木水火土）。</summary>
        [Id(10)] public int Element { get; set; }

        /// <summary>五行攻击（加点、装备、属性表与亲和兜底聚合后的最终值）。</summary>
        [Id(11)] public ElementStatVector ElementAttack { get; set; }

        /// <summary>五行防御（各来源按“已高者计”聚合，不含通用防御）。</summary>
        [Id(12)] public ElementStatVector ElementDefense { get; set; }

        /// <summary>五行破防（各来源按“已高者计”聚合）。</summary>
        [Id(13)] public ElementStatVector ElementPenetration { get; set; }

        /// <summary>防御减伤曲线常数（随等级增长，与 CharacterGrain 受击裁决一致）。</summary>
        [Id(14)] public float DefenseCurveConstant { get; set; } = 100f;
    }

    /// <summary>
    /// 远程玩家基础档案（昵称/等级/称号）。称号为空表示未佩戴。
    /// </summary>
    [GenerateSerializer]
    public sealed class CharacterSyncProfile
    {
        /// <summary>角色昵称。</summary>
        [Id(0)] public string Nickname { get; set; } = "";

        /// <summary>角色等级。</summary>
        [Id(1)] public int Level { get; set; }

        /// <summary>当前称号名（空 = 未佩戴称号）。</summary>
        [Id(2)] public string Title { get; set; } = "";

        /// <summary>阵营（0 未入 / 1 正派 / 2 邪派）。PvP 敌对判定的唯一权威输入。</summary>
        [Id(3)] public int Faction { get; set; }

        /// <summary>
        /// 幸运值（10~100，见 <c>AttributeDerivation.LuckFromSum</c>；0 = 未算出来）。
        /// <para>
        /// 与昵称/等级同一条通道下发：DS 侧掷掉落时要按它加成爆率，
        /// 而 DS 没有加点数据，只能由 Grain 算完随握手带过去。
        /// </para>
        /// </summary>
        [Id(4)] public float Luck { get; set; }
    }


}