using Horizon.Game.Message.Enums;
using MemoryPack;
using Orleans;
using System;
using System.Collections.Generic;

namespace Horizon.Game.Message.Network
{
    #region Phase 8 - 角色管理与合成网络集成消息

    /// <summary>
    /// 角色状态同步请求
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(212, Enums.ServiceType.Game)]
    public partial class CharacterStateSyncRequest : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 同步类型（0=全量, 1=增量）
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int SyncType { get; set; }

        [MemoryPackOrder(2)]
        [Id(2)]
        public MessageType Type { get; set; } = MessageType.CharacterStateSync;
        [MemoryPackOrder(3)]
        [Id(3)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 角色状态同步响应
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(213, Enums.ServiceType.Game)]
    public partial class CharacterStateSyncResponse : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 是否成功
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public bool Success { get; set; }

        /// <summary>
        /// 当前等级
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int Level { get; set; }

        /// <summary>
        /// 当前经验值
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public long Experience { get; set; }

        /// <summary>
        /// 当前金币
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public long Gold { get; set; }

        /// <summary>
        /// 当前生命值
        /// </summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public float Health { get; set; }

        /// <summary>
        /// 消息
        /// </summary>
        [MemoryPackOrder(6)]
        [Id(6)]
        public string Message { get; set; } = "";

        [MemoryPackOrder(7)]
        [Id(7)]
        public MessageType Type { get; set; } = MessageType.CharacterStateSync;
        [MemoryPackOrder(8)]
        [Id(8)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 合成金币同步请求
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(214, Enums.ServiceType.Game)]
    public partial class CraftingGoldSyncRequest : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 消耗金币数量
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public long GoldCost { get; set; }

        /// <summary>
        /// 配方ID
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int RecipeId { get; set; }

        /// <summary>
        /// 合成次数
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public int CraftCount { get; set; }

        [MemoryPackOrder(4)]
        [Id(4)]
        public MessageType Type { get; set; } = MessageType.CraftingGoldSync;
        [MemoryPackOrder(5)]
        [Id(5)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 合成金币同步响应
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(215, Enums.ServiceType.Game)]
    public partial class CraftingGoldSyncResponse : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 是否成功
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public bool Success { get; set; }

        /// <summary>
        /// 消息
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public string Message { get; set; } = "";

        /// <summary>
        /// 剩余金币
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public long RemainingGold { get; set; }

        /// <summary>
        /// 合成产出物品ID
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public int OutputItemId { get; set; }

        /// <summary>
        /// 合成产出数量
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public int OutputCount { get; set; }

        [MemoryPackOrder(5)]
        [Id(5)]
        public MessageType Type { get; set; } = MessageType.CraftingGoldSync;
        [MemoryPackOrder(6)]
        [Id(6)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 技能目标验证请求
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(216, Enums.ServiceType.Game)]
    public partial class SkillTargetValidationRequest : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 施法者角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CasterId { get; set; }

        /// <summary>
        /// 目标实体网络ID
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public ulong TargetNetworkId { get; set; }

        /// <summary>
        /// 技能ID
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int SkillId { get; set; }

        /// <summary>
        /// 施法者位置X
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public float CasterPositionX { get; set; }

        /// <summary>
        /// 施法者位置Y
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public float CasterPositionY { get; set; }

        /// <summary>
        /// 施法者位置Z
        /// </summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public float CasterPositionZ { get; set; }

        [MemoryPackOrder(6)]
        [Id(6)]
        public MessageType Type { get; set; } = MessageType.SkillTargetValidation;
        [MemoryPackOrder(7)]
        [Id(7)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 技能目标验证响应
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(217, Enums.ServiceType.Game)]
    public partial class SkillTargetValidationResponse : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 是否有效
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public bool IsValid { get; set; }

        /// <summary>
        /// 验证失败原因
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public string Reason { get; set; } = "";

        /// <summary>
        /// 目标实体网络ID
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public ulong TargetNetworkId { get; set; }

        /// <summary>
        /// 技能ID
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public int SkillId { get; set; }

        /// <summary>
        /// 校正后的目标位置X
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public float CorrectedPositionX { get; set; }

        /// <summary>
        /// 校正后的目标位置Y
        /// </summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public float CorrectedPositionY { get; set; }

        /// <summary>
        /// 校正后的目标位置Z
        /// </summary>
        [MemoryPackOrder(6)]
        [Id(6)]
        public float CorrectedPositionZ { get; set; }

        [MemoryPackOrder(7)]
        [Id(7)]
        public MessageType Type { get; set; } = MessageType.SkillTargetValidation;
        [MemoryPackOrder(8)]
        [Id(8)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 截图通知消息
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(218, Enums.ServiceType.Game)]
    public partial class ScreenshotNotifyMessage : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 截图文件路径
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public string FilePath { get; set; } = "";

        /// <summary>
        /// 截图时间戳
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public long Timestamp { get; set; }

        /// <summary>
        /// 截图类型（0=普通, 1=角色预览, 2=场景截图）
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public int ScreenshotType { get; set; }

        [MemoryPackOrder(4)]
        [Id(4)]
        public MessageType Type { get; set; } = MessageType.ScreenshotNotify;
        [MemoryPackOrder(5)]
        [Id(5)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 角色属性刷新请求
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(219, Enums.ServiceType.Game)]
    public partial class CharacterAttributeRefreshRequest : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 刷新原因（0=登录, 1=升级, 2=装备变更, 3=Buff变更, 4=手动刷新）
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int RefreshReason { get; set; }

        [MemoryPackOrder(2)]
        [Id(2)]
        public MessageType Type { get; set; } = MessageType.CharacterAttributeRefresh;
        [MemoryPackOrder(3)]
        [Id(3)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 角色属性刷新响应
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(220, Enums.ServiceType.Game)]
    public partial class CharacterAttributeRefreshResponse : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 是否成功
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public bool Success { get; set; }

        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 攻击力
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public float Attack { get; set; }

        /// <summary>
        /// 防御力
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public float Defense { get; set; }

        /// <summary>
        /// 最大生命值
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public float MaxHealth { get; set; }

        /// <summary>
        /// 最大能量值
        /// </summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public float MaxEnergy { get; set; }

        /// <summary>
        /// 战力评分
        /// </summary>
        [MemoryPackOrder(6)]
        [Id(6)]
        public int CombatPower { get; set; }

        /// <summary>
        /// 消息
        /// </summary>
        [MemoryPackOrder(7)]
        [Id(7)]
        public string Message { get; set; } = "";

        [MemoryPackOrder(8)]
        [Id(8)]
        public MessageType Type { get; set; } = MessageType.CharacterAttributeRefresh;
        [MemoryPackOrder(9)]
        [Id(9)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;

        // ── 以下 10+ 为 2026-09-29 追加：权威五行三行与画像口径 ──
        //
        // 这条通道此前只有消息定义、测试和枚举值，没有任何服务端实现、也没有任何客户端订阅者，
        // 所以面板的五行三行一直是客户端自己那套"加点 + 装备硬编码表"的镜像。
        // 属性表里 *_attack / *_resistance / *_penetration 三组列只有服务端读得到，装备的权威数值
        // 也在物品模板表里——不下发就必然出现"运营改配表后面板显示一套、服务端结算另一套"。

        /// <summary>五行攻击力（各来源求和后再与五行属性值兜底逐行取较高）。</summary>
        [MemoryPackOrder(10)]
        [Id(10)]
        public Horizon.Game.Message.Combat.ElementStatVector ElementAttack { get; set; }

        /// <summary>五行防御力（已高者计）。</summary>
        [MemoryPackOrder(11)]
        [Id(11)]
        public Horizon.Game.Message.Combat.ElementStatVector ElementDefense { get; set; }

        /// <summary>五行破防值（已高者计，存攻方本行）。</summary>
        [MemoryPackOrder(12)]
        [Id(12)]
        public Horizon.Game.Message.Combat.ElementStatVector ElementPenetration { get; set; }

        /// <summary>五行属性值（亲和）：兜底地板的输入，与雷达图同一份数字。</summary>
        [MemoryPackOrder(13)]
        [Id(13)]
        public Horizon.Game.Message.Combat.ElementStatVector Affinity { get; set; }

        /// <summary>自身命行（1..5 = 金木水火土，0 = 无属性）。</summary>
        [MemoryPackOrder(14)]
        [Id(14)]
        public int WuxingElement { get; set; }

        // ── 以下 15+ 为 2026-10-29 追加：宠物反哺的归因量 ──
        //
        // 刻意**不**把宠物加成混进上面的 Attack/Defense/MaxHealth：那些是"合算后的权威值"，
        // 战斗裁决与面板都读它；混进去就再也回答不了"这 1160 攻击里有多少是宠给的"。
        // 数字出自 PetAssistCore.ApplyToOwnerStats 的 FromPets* 四项——同一个出口，不在此处重算。
        // 0 的含义是"没有出战/附体的宠"，与"宠物加成算不出来"由 PetBonusIssues 区分。

        /// <summary>宠物贡献的攻击（已含借力类特技与附体位力量/灵气折算）。</summary>
        [MemoryPackOrder(15)]
        [Id(15)]
        public int FromPetsAttack { get; set; }

        /// <summary>宠物贡献的生命上限。</summary>
        [MemoryPackOrder(16)]
        [Id(16)]
        public int FromPetsHealth { get; set; }

        /// <summary>宠物贡献的防御。</summary>
        [MemoryPackOrder(17)]
        [Id(17)]
        public int FromPetsDefense { get; set; }

        /// <summary>宠物贡献的命中。</summary>
        [MemoryPackOrder(18)]
        [Id(18)]
        public int FromPetsHit { get; set; }

        /// <summary>宠物替主人承受会心的概率（bps，多只取最大而非相加）。</summary>
        [MemoryPackOrder(19)]
        [Id(19)]
        public int PetCritTankChanceBps { get; set; }

        /// <summary>参与反哺的宠物只数（出战 1 + 附体至多 3）。</summary>
        [MemoryPackOrder(20)]
        [Id(20)]
        public int PetBonusContributors { get; set; }

        /// <summary>名册里的总只数（含不打宠的、蛋、兽栏寄存）——面板能说"6 只里 2 只在反哺"。</summary>
        [MemoryPackOrder(21)]
        [Id(21)]
        public int PetRosterCount { get; set; }

        /// <summary>装载/聚合过程中的问题描述；空串 = 一切正常。不许静默吞掉（记忆 skipped-checks-must-surface-in-results）。</summary>
        [MemoryPackOrder(22)]
        [Id(22)]
        public string PetBonusIssues { get; set; } = "";

        // ── 以下 23+ 为 2026-11-19 追加：面板/HUD 的动态属性表现 ──
        //
        // 前 22 个字段是"服务端战斗画像 + 宠物归因"，攻防血上限/五行三行已够受击裁决与
        // 面板标量使用，但 UI 还缺**当前血蓝**与**攻速/命中/暴击/破防**的表现量：
        //   - 血条上限有 MaxHealth，却没有"当前血"，只能靠进场快照 + Damage 增量拼；
        //   - 蓝条完全没有服务端来源（客户端一直是 0/100 占位）；
        //   - 暴击/命中/攻速此前只有客户端硬编码示例值，与加点/装备脱节。
        // 这些量一律走服务端 AttributeDerivation.Derive 的权威派生口径下发，
        // UI 只读不臆造，保证"加一点 → 面板/HUD 立刻变"和战斗结算用同一份数字。
        // 追加字段沿用递增 Id/MemoryPackOrder，旧端读到多出来的尾部字段会忽略，字节兼容。

        /// <summary>当前气血（HUD 血条填充值，与 MaxHealth 配套）。</summary>
        [MemoryPackOrder(23)]
        [Id(23)]
        public float CurrentHealth { get; set; }

        /// <summary>当前内力/真气（HUD 蓝条填充值）。</summary>
        [MemoryPackOrder(24)]
        [Id(24)]
        public float CurrentEnergy { get; set; }

        /// <summary>攻击速度（次/秒），服务端权威派生。</summary>
        [MemoryPackOrder(25)]
        [Id(25)]
        public float AttackSpeed { get; set; }

        /// <summary>命中率（比例制，0.968 = 96.8%），服务端权威派生。</summary>
        [MemoryPackOrder(26)]
        [Id(26)]
        public float HitRate { get; set; }

        /// <summary>暴击率（比例制，0.001 = 0.1%），服务端权威派生。</summary>
        [MemoryPackOrder(27)]
        [Id(27)]
        public float CritRate { get; set; }

        /// <summary>暴击伤害倍率（1.5 = 150%），服务端权威派生。</summary>
        [MemoryPackOrder(28)]
        [Id(28)]
        public float CritDamage { get; set; }

        /// <summary>闪避率（比例制），服务端权威派生。</summary>
        [MemoryPackOrder(29)]
        [Id(29)]
        public float DodgeRate { get; set; }

        /// <summary>通用破防（非五行层），服务端权威派生。</summary>
        [MemoryPackOrder(30)]
        [Id(30)]
        public float Penetration { get; set; }

        /// <summary>每秒气血恢复，服务端权威派生。</summary>
        [MemoryPackOrder(31)]
        [Id(31)]
        public float HealthRegen { get; set; }

        /// <summary>每秒内力恢复，服务端权威派生。</summary>
        [MemoryPackOrder(32)]
        [Id(32)]
        public float EnergyRegen { get; set; }

        /// <summary>
        /// 幸运值（10 ~ 100）。v2 口径：只吃 <b>智力 + 木 + 水</b> 三项总值，
        /// 白板由角色 Id 稳定随机落在 10~35，三项和超过 9999 后渐近 100。
        /// 同时按 <c>实际爆率 = 原始爆率 + 幸运 × 0.01%</c> 影响掉落。
        /// </summary>
        [MemoryPackOrder(33)]
        [Id(33)]
        public float Luck { get; set; }

        // ── 以下 34 为 2026-11-19 追加：这份画像所基于的加点分配 ──

        /// <summary>
        /// 本画像计算时使用的九项加点分配（服务端权威）。
        /// <para>
        /// <b>为什么画像必须自带分配</b>：加点面板的"派生属性实时预览"口径是
        /// <c>快照值 + [Derive(草稿) − Derive(快照对应的分配)]</c>。客户端如果拿本地缓存的
        /// Allocation 当基准，一旦提交成功，缓存立刻变成新值而快照还是旧的 ——
        /// 基准被提前挪走、增量归零，预览当场退回加之前，表现为"确认后气血/防御又不变了"。
        /// 随消息带回基准，客户端就没有"猜基准"这一步。
        /// </para>
        /// </summary>
        [MemoryPackOrder(34)]
        [Id(34)]
        public AttributeAllocationData? Allocation { get; set; }

        // ── 以下 35 为 2026-11-19 追加：成长率 ──

        /// <summary>
        /// 成长率（v2）：<b>1.0000 ~ 9.0000</b> 的等级幂曲线，中项（Lv150）3.512。
        /// <para>
        /// <c>1 + 8 × ((Level − 1) / 299)^1.663</c>。只跟等级走，与加点无关 ——
        /// 同级的两个角色成长率相同，不会出现"满级没加点 = 0%"这种反直觉读数。
        /// 纯展示量，<b>不参与战斗结算</b>，但必须由服务端下发，避免两端各算一套。
        /// </para>
        /// </summary>
        [MemoryPackOrder(35)]
        [Id(35)]
        public float GrowthRate { get; set; }

        // ── 以下 36+ 为 2026-11-19 追加：等级与四维/五行总值 ──
        //
        // 过去协议只下发"加点分配"，四维/五行的总值由两端各自拿资质表做加法。八轮联动 bug
        // （面板 88 智力、服务端按 10 派生；加点后预览基准错位；命中溢出）都源于这一步"各算一套"。
        // 现在服务端直接下发总值与等级，客户端只负责显示与本地预览增量。

        /// <summary>角色等级（面板显示、客户端预览的等级成长都需要它）。</summary>
        [MemoryPackOrder(36)]
        [Id(36)]
        public int Level { get; set; }

        /// <summary>力量总值（出生资质 + 权威加点）。</summary>
        [MemoryPackOrder(37)]
        [Id(37)]
        public int StrengthTotal { get; set; }

        /// <summary>根骨 / 体质总值。</summary>
        [MemoryPackOrder(38)]
        [Id(38)]
        public int ConstitutionTotal { get; set; }

        /// <summary>智力总值。</summary>
        [MemoryPackOrder(39)]
        [Id(39)]
        public int IntelligenceTotal { get; set; }

        /// <summary>敏捷总值。</summary>
        [MemoryPackOrder(40)]
        [Id(40)]
        public int AgilityTotal { get; set; }

        /// <summary>金属性总值。</summary>
        [MemoryPackOrder(41)]
        [Id(41)]
        public int MetalTotal { get; set; }

        /// <summary>木属性总值。</summary>
        [MemoryPackOrder(42)]
        [Id(42)]
        public int WoodTotal { get; set; }

        /// <summary>水属性总值。</summary>
        [MemoryPackOrder(43)]
        [Id(43)]
        public int WaterTotal { get; set; }

        /// <summary>火属性总值。</summary>
        [MemoryPackOrder(44)]
        [Id(44)]
        public int FireTotal { get; set; }

        /// <summary>土属性总值。</summary>
        [MemoryPackOrder(45)]
        [Id(45)]
        public int EarthTotal { get; set; }

        // ── 46+ 追加（2026-11-20）：经验余量随权威画像下发 ──
        // 等级已有 Level(36)；经验此前完全没有下发通道，HUD 的通栏经验条与"距升级"只能停在进场值，
        // 登录后涨经验（GM/任务/杀怪）客户端看不到。这里补经验余量与当级需求，配合 Level 一起收敛。

        /// <summary>当前等级内的经验余量（升级会扣除当级所需，不跨级累加）。</summary>
        [MemoryPackOrder(46)]
        [Id(46)]
        public long Experience { get; set; }

        /// <summary>升到下一级所需经验；满级为 0（客户端据此显示满级而不是除零）。</summary>
        [MemoryPackOrder(47)]
        [Id(47)]
        public long ExpToNext { get; set; }

        // ── 48+ 追加（2026-11-21）：加点池随等级下发 ──
        //
        // 加点池 = 等级 × 5，只随等级变化，而等级只在进场包里出现过一次（之后靠画像刷新）。
        // 不下发这两格，客户端加点面板的"可用潜力点"会一直停在进场/上次加点时的旧池 ——
        // 升级了却看不到新点数（本次修复的 bug）。由服务端按同一份 Allocation 计算，客户端只读。

        /// <summary>加点池上限（等级 × 每级点数）。</summary>
        [MemoryPackOrder(48)]
        [Id(48)]
        public int AllocationPointsTotal { get; set; }

        /// <summary>剩余可分配点数（池 − 九项已分配之和）。</summary>
        [MemoryPackOrder(49)]
        [Id(49)]
        public int AllocationAvailablePoints { get; set; }

        // ── 50+ 追加（2026-11-25）：白板属性（等级成长 + 出生资质，不含加点、不含装备） ──
        //
        // 面板要在总值后用括号标注"白板 X"，并随升级自动更新。白板只由等级与出生资质决定，
        // 客户端没有资质表也没有服务端派生常数，必须由服务端算好下发（与战斗结算同一份口径）。

        /// <summary>白板攻击力（AttackBaseline + 等级成长 + 出生资质，不含加点/装备）。</summary>
        [MemoryPackOrder(50)]
        [Id(50)]
        public float WhiteAttack { get; set; }

        /// <summary>白板防御力（DefenseBaseline + 等级成长 + 出生资质，不含加点/装备）。</summary>
        [MemoryPackOrder(51)]
        [Id(51)]
        public float WhiteDefense { get; set; }

        /// <summary>白板气血上限（HealthBaseline + 等级成长 + 出生资质，不含加点/装备）。</summary>
        [MemoryPackOrder(52)]
        [Id(52)]
        public float WhiteMaxHealth { get; set; }

        /// <summary>白板内力上限（EnergyBaseline + 等级成长 + 出生资质，不含加点/装备）。</summary>
        [MemoryPackOrder(53)]
        [Id(53)]
        public float WhiteMaxEnergy { get; set; }

        /// <summary>本次画像对应的实际经验入账量；默认 0 表示普通画像，正数表示主动下发的经验增量。</summary>
        [MemoryPackOrder(54)]
        [Id(54)]
        public long ExperienceGranted { get; set; }

        // ── 55+ 追加（E4）：装备贡献版本与汇总（与 RoleEquipmentSync 同源） ──

        /// <summary>本画像对应的装备版本号（<c>InventoryState.EquipVersion</c>；0 = 旧服务端未下发）。</summary>
        [MemoryPackOrder(55)]
        [Id(55)]
        public long EquipVersion { get; set; }

        /// <summary>装备贡献汇总（服务端权威聚合；null = 旧服务端未下发）。</summary>
        [MemoryPackOrder(56)]
        [Id(56)]
        public EquipmentTotalsInfo? EquipTotals { get; set; }
    }

    #endregion
}
