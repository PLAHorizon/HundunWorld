using Horizon.Game.Message.Enums;
using MemoryPack;
using Orleans;
using System;
using System.Collections.Generic;

namespace Horizon.Game.Message.Network
{
    #region 背包与装备消息

    /// <summary>
    /// 背包更新消息
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(33, Enums.ServiceType.Game)]
    public partial class InventoryUpdateMessage : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 物品变化列表
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public List<ItemChangeInfo> ItemChanges { get; set; } = new();

        /// <summary>
        /// 更新时间
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public long UpdateTime { get; set; }

        [MemoryPackOrder(3)]
        [Id(3)]
        public MessageType Type { get; set; } = MessageType.InventoryUpdate;
        [MemoryPackOrder(4)]
        [Id(4)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 物品变化信息
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(65, Enums.ServiceType.Game)]
    public partial class ItemChangeInfo : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 物品ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public long ItemId { get; set; }

        /// <summary>
        /// 物品模板ID
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int TemplateId { get; set; }

        /// <summary>
        /// 变化数量
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int ChangeCount { get; set; }

        /// <summary>
        /// 变化类型（0=增加，1=减少，2=更新）
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public int ChangeType { get; set; }

        /// <summary>
        /// 物品详细信息
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public ItemInfo ItemDetails { get; set; } = new();

        [MemoryPackOrder(5)]
        [Id(5)]
        public MessageType Type { get; set; } = MessageType.InventoryUpdate;
        [MemoryPackOrder(6)]
        [Id(6)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 装备实例的一条随机词缀（[MemoryPackOrder] 尾部追加兼容旧快照）。
    /// <para>
    /// <see cref="StatType"/> 取值同 <c>EquipStatType</c>（1..41，与 base_attributes 键名同轴），
    /// <see cref="Value"/> 为加值（词缀不受强化缩放）。
    /// </para>
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    public partial class ItemAffixLine
    {
        /// <summary>词缀配置 ID（内容管线编号，0 = 未标注）。</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public int AffixId { get; set; }

        /// <summary>属性类型编号（同 EquipStatType）。</summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int StatType { get; set; }

        /// <summary>属性加值。</summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int Value { get; set; }
    }

    /// <summary>
    /// 穿戴裁决的一条未达标项（需求 vs 当前），随 EquipItemMessage 回执下发，
    /// 供客户端逐项高亮。字段与 Grain 侧 EquipReasonInfo 一一对应。
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    public partial class EquipRejectReason
    {
        /// <summary>种类编号（同 <c>EquipReasonKind</c>：1 等级 / 2 体 / 3 敏 / 4 力 / 5 智 / 6 双手 / 7 唯一 / 8 槽位）。</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public int Kind { get; set; }

        /// <summary>需求值（槽位类为期望槽位）。</summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int Required { get; set; }

        /// <summary>当前值（槽位类为实际槽位）。</summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int Current { get; set; }
    }

    // ── E4 贡献明细与套装档（尾部追加的协议 DTO；全部带默认值，旧端忽略未知字段） ──

    /// <summary>
    /// 一条装备属性行（<see cref="Type"/> 取值同 <c>EquipStatType</c> 1..41，<see cref="Value"/> 为加值）。
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    public partial class EquipStatEntry
    {
        /// <summary>属性类型编号（同 EquipStatType）。</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public int Type { get; set; }

        /// <summary>属性加值。</summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int Value { get; set; }
    }

    /// <summary>
    /// 装备贡献汇总（服务端 <c>EquipmentStatAggregator.Aggregate</c> 的权威结果）。
    /// <para>随 <see cref="RoleEquipmentSyncMessage.Totals"/> 与 <c>CharacterAttributeRefreshResponse.EquipTotals</c> 下发；
    /// 客户端属性桥直接读它，不再用本地硬编码装备表自算。</para>
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    public partial class EquipmentTotalsInfo
    {
        [MemoryPackOrder(0)]
        [Id(0)]
        public int PhysicalAttack { get; set; }

        [MemoryPackOrder(1)]
        [Id(1)]
        public int PhysicalDefense { get; set; }

        [MemoryPackOrder(2)]
        [Id(2)]
        public int MaxHealth { get; set; }

        [MemoryPackOrder(3)]
        [Id(3)]
        public int MaxMana { get; set; }

        /// <summary>暴击率（比例制，0.01 = 1%）。</summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public float CritRate { get; set; }

        /// <summary>五行攻击（下标 0..4 = 金木水火土）。</summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public int[] ElementAttack { get; set; } = new int[5];

        [MemoryPackOrder(6)]
        [Id(6)]
        public int[] ElementDefense { get; set; } = new int[5];

        [MemoryPackOrder(7)]
        [Id(7)]
        public int[] ElementPenetration { get; set; } = new int[5];

        /// <summary>五行亲和（下标 0..4 = 金木水火土）。</summary>
        [MemoryPackOrder(8)]
        [Id(8)]
        public int[] Affinity { get; set; } = new int[5];

        /// <summary>全部属性行汇总（同类型相加，按 Type 升序）。</summary>
        [MemoryPackOrder(9)]
        [Id(9)]
        public List<EquipStatEntry> Stats { get; set; } = new();
    }

    /// <summary>单件已穿装备的贡献明细（哪件给了什么；外观槽不参与，不会出现在明细里）。</summary>
    [MemoryPackable]
    [GenerateSerializer]
    public partial class EquipPieceContributionInfo
    {
        [MemoryPackOrder(0)]
        [Id(0)]
        public int Slot { get; set; }

        [MemoryPackOrder(1)]
        [Id(1)]
        public int TemplateId { get; set; }

        /// <summary>归属套装（0 = 散件）。</summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int SetId { get; set; }

        /// <summary>该件最终生效的属性行（模板基础×强化 + 词缀 + 兼容宝石 + 满镶奖励）。</summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public List<EquipStatEntry> Stats { get; set; } = new();

        /// <summary>镶嵌奖励是否生效（所有孔满镶且颜色兼容）。</summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public bool SocketBonusActive { get; set; }

        /// <summary>颜色兼容的已镶宝石数。</summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public int CompatibleGemCount { get; set; }

        /// <summary>颜色不兼容的已镶宝石数（不生效）。</summary>
        [MemoryPackOrder(6)]
        [Id(6)]
        public int IncompatibleGemCount { get; set; }
    }

    /// <summary>一套套装的已穿件数与已激活档位（含累计加成）。</summary>
    [MemoryPackable]
    [GenerateSerializer]
    public partial class EquipSetTierInfo
    {
        [MemoryPackOrder(0)]
        [Id(0)]
        public int SetId { get; set; }

        /// <summary>当前已穿件数（外观槽不计）。</summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int Pieces { get; set; }

        /// <summary>已激活档位件数（升序，如 3 件档激活则含 3）。</summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public List<int> ActiveTierPieces { get; set; } = new();

        /// <summary>已激活档位累计加成属性行。</summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public List<EquipStatEntry> Stats { get; set; } = new();
    }

    /// <summary>
    /// 角色穿戴装备贡献快照（<c>ICharacterGrain.GetEquipmentContributionAsync</c> 的返回体）。
    /// <para>网关据此回填 <see cref="RoleEquipmentSyncMessage"/> 与
    /// <c>CharacterAttributeRefreshResponse</c>，保证面板/明细/套装进度与结算同源。</para>
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    public partial class EquipmentContributionInfo
    {
        /// <summary>快照对应的装备版本号（<c>InventoryState.EquipVersion</c>；读取失败为 0）。</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public long EquipVersion { get; set; }

        [MemoryPackOrder(1)]
        [Id(1)]
        public EquipmentTotalsInfo Totals { get; set; } = new();

        [MemoryPackOrder(2)]
        [Id(2)]
        public List<EquipSetTierInfo> SetTiers { get; set; } = new();

        [MemoryPackOrder(3)]
        [Id(3)]
        public List<EquipPieceContributionInfo> Pieces { get; set; } = new();
    }

    /// <summary>
    /// 物品信息
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(31, Enums.ServiceType.Game)]
    public partial class ItemInfo : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 物品ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public long ItemId { get; set; }

        /// <summary>
        /// 物品模板ID
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int TemplateId { get; set; }

        /// <summary>
        /// 物品名称
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public string Name { get; set; } = "";

        /// <summary>
        /// 物品描述
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public string Description { get; set; } = "";

        /// <summary>
        /// 物品类型
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public int ItemType { get; set; }

        /// <summary>
        /// 物品数量
        /// </summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public int Count { get; set; }

        /// <summary>
        /// 物品等级
        /// </summary>
        [MemoryPackOrder(6)]
        [Id(6)]
        public int Level { get; set; }

        /// <summary>
        /// 物品品质
        /// </summary>
        [MemoryPackOrder(7)]
        [Id(7)]
        public int Quality { get; set; }

        /// <summary>
        /// 绑定状态
        /// </summary>
        [MemoryPackOrder(8)]
        [Id(8)]
        public bool IsBound { get; set; }

        /// <summary>
        /// 过期时间
        /// </summary>
        [MemoryPackOrder(9)]
        [Id(9)]
        public long ExpireTime { get; set; }

        /// <summary>
        /// 属性列表
        /// </summary>
        [MemoryPackOrder(10)]
        [Id(10)]
        public Dictionary<string, object> Attributes { get; set; } = new();

        [MemoryPackOrder(11)]
        [Id(11)]
        public MessageType Type { get; set; } = MessageType.InventoryUpdate;
        [MemoryPackOrder(12)]
        [Id(12)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;

        /// <summary>
        /// 已镶宝石（按槽位顺序存宝石模板 ID，-1 = 空槽）。
        /// <para>
        /// 长度即该装备开放的孔数：客户端按装备品质规则渲染，服务端不建物品表、
        /// 只按 <c>GemSocketRequest</c> 落库（上界 <c>InventoryGrain.MaxGemSlots</c> 兜底）。
        /// 语义上只对装备条目有意义；消耗品/材料恒为空。
        /// </para>
        /// </summary>
        [MemoryPackOrder(13)]
        [Id(13)]
        public List<int> Gems { get; set; } = new();

        // ── E3 实例字段：装备单件不堆叠，以下字段只对装备实例有意义（旧快照读入为默认值） ──

        /// <summary>随机词缀（实例级；模板 random_attributes 只是候选池，不参与结算）。</summary>
        [MemoryPackOrder(14)]
        [Id(14)]
        public List<ItemAffixLine> Affixes { get; set; } = new();

        /// <summary>强化等级（0 起，每级基础属性 +3%；养成轨道写入，本期只读）。</summary>
        [MemoryPackOrder(15)]
        [Id(15)]
        public int EnhanceLevel { get; set; }

        /// <summary>当前耐久（仅存值，本期不扣减）。</summary>
        [MemoryPackOrder(16)]
        [Id(16)]
        public int Durability { get; set; }

        /// <summary>该实例的物品等级（0 = 用模板 item_level）。</summary>
        [MemoryPackOrder(17)]
        [Id(17)]
        public int ItemLevel { get; set; }

        /// <summary>该实例归属套装（0 = 用模板 set_id / 散件）。</summary>
        [MemoryPackOrder(18)]
        [Id(18)]
        public int SetId { get; set; }
    }

    /// <summary>
    /// 装备物品消息
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(66, Enums.ServiceType.Game)]
    public partial class EquipItemMessage : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 物品ID
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public long ItemId { get; set; }

        /// <summary>
        /// 装备槽位。语义由服务端按物品模板解析后裁决：
        /// <c>-1</c> = 由服务端读模板 <c>inventory_type</c> 自动选槽（客户端不知道部位时的默认值）；
        /// <c>0..15</c> = 指定槽位（须与模板部位一致，否则拒绝）。
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int Slot { get; set; }

        /// <summary>
        /// 是否成功
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public bool Success { get; set; }

        /// <summary>
        /// 消息
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public string Message { get; set; } = "";

        /// <summary>
        /// true = 从 <see cref="Slot"/> 卸下装备（此时 <see cref="ItemId"/> 忽略）；
        /// false/缺省 = 把 <see cref="ItemId"/> 装到 <see cref="Slot"/>。
        /// <para>
        /// 之所以复用同一条消息而不是新增一条：客户端卸下装备本就走同一个交互入口，
        /// 且缺省值 false 让旧客户端的既包语义保持不变（向后兼容）。
        /// </para>
        /// </summary>
        [MemoryPackOrder(7)]
        [Id(7)]
        public bool Unequip { get; set; }

        /// <summary>
        /// 装备**定义/模板** ID（客户端编号空间，如 10001..30001）。
        /// <para>
        /// <see cref="ItemId"/> 是服务端背包 grain 的自增实例 ID，客户端并不掌握该编号空间。
        /// 因此客户端发起的穿戴一律填本字段、<see cref="ItemId"/> 留 0；服务端优先按本字段解析。
        /// </para>
        /// </summary>
        [MemoryPackOrder(8)]
        [Id(8)]
        public int TemplateId { get; set; }

        // ── E3 协议增量（尾部追加；旧端忽略未知字段） ──

        /// <summary>
        /// 客户端生成的幂等操作号（同一次请求重试必须复用同一值）。
        /// 服务端按它记录结果：重复提交返回同一裁决，不重复搬运/换装。
        /// </summary>
        [MemoryPackOrder(9)]
        [Id(9)]
        public string OperationId { get; set; } = "";

        /// <summary>裁决原因码（0 = 成功；取值同 <c>EquipReject</c>），失败时有效。</summary>
        [MemoryPackOrder(10)]
        [Id(10)]
        public int RejectCode { get; set; }

        /// <summary>全部未达标项（按固定顺序；失败时有效，供客户端逐项高亮）。</summary>
        [MemoryPackOrder(11)]
        [Id(11)]
        public List<EquipRejectReason> Reasons { get; set; } = new();

        /// <summary>本次操作后的装备版本号（服务端 EquipVersion；快照与回执共用同一计数）。</summary>
        [MemoryPackOrder(12)]
        [Id(12)]
        public long EquipVersion { get; set; }

        [MemoryPackOrder(5)]
        [Id(5)]
        public MessageType Type { get; set; } = MessageType.EquipItem;
        [MemoryPackOrder(6)]
        [Id(6)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 单个已装备条目（服务端权威 → 客户端渲染）。
    /// <para>
    /// <b>必须带 TemplateId</b>：服务端 <c>ItemInfo.ItemId</c> 是背包 grain 的自增**实例** ID
    /// （从 1 起），而客户端 <c>EquipmentDatabase.GetEquipment(int)</c> 的入参是定义表 ID
    /// （10001..30001，即 TemplateId 语义）。只回 ItemId 会让客户端全部解析成 null（角色光身子）。
    /// </para>
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    public partial class EquippedSlotEntry
    {
        /// <summary>装备槽位，取值与客户端 <c>EquipmentSlot</c> 枚举一致（0..14，14=Face）。</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public int Slot { get; set; }

        /// <summary>背包内物品实例 ID（用于回发卸下/换装）。</summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public long ItemId { get; set; }

        /// <summary>物品模板 ID = 客户端装备定义表 ID，3D 换装按它解析。</summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int TemplateId { get; set; }

        /// <summary>数量（装备通常 1，但保真起见一并下发）。</summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public int Count { get; set; }

        /// <summary>品质。</summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public int Quality { get; set; }

        /// <summary>
        /// 已镶宝石（槽位序，-1=空槽）。客户端把"镶嵌宝石的五行加成"计入角色属性，
        /// 必须随装备条目一起下发——只给模板 ID 列表的话，五行/属性加成会随换装丢失。
        /// </summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public List<int> Gems { get; set; } = new();

        /// <summary>
        /// 装备名（服务端背包条目里的模板名）。客户端行囊页的 16 个插槽直接用它显示，
        /// 否则只能拿 TemplateId 伪造名字；旧存档缺名时为空串，界面按"已装备"占位。
        /// </summary>
        [MemoryPackOrder(6)]
        [Id(6)]
        public string Name { get; set; } = "";

        // ── E3 实例字段（尾部追加） ──

        /// <summary>实例的物品等级（0 = 用模板 item_level）。</summary>
        [MemoryPackOrder(7)]
        [Id(7)]
        public int ItemLevel { get; set; }

        /// <summary>实例归属套装（0 = 用模板 set_id / 散件）。</summary>
        [MemoryPackOrder(8)]
        [Id(8)]
        public int SetId { get; set; }

        /// <summary>强化等级。</summary>
        [MemoryPackOrder(9)]
        [Id(9)]
        public int EnhanceLevel { get; set; }

        /// <summary>当前耐久。</summary>
        [MemoryPackOrder(10)]
        [Id(10)]
        public int Durability { get; set; }

        /// <summary>随机词缀（实例）。</summary>
        [MemoryPackOrder(11)]
        [Id(11)]
        public List<ItemAffixLine> Affixes { get; set; } = new();

        /// <summary>
        /// E4：该件的权威贡献明细（服务端聚合器输出；null = 旧服务端未下发，客户端回落本地目录）。
        /// </summary>
        [MemoryPackOrder(12)]
        [Id(12)]
        public EquipPieceContributionInfo? Contribution { get; set; }
    }

    /// <summary>
    /// 角色已装备清单同步：客户端只填 <see cref="CharacterId"/> 请求，服务端回填
    /// <see cref="Entries"/>。<br/>
    /// 存在理由：客户端 3D 换装此前只读本地 SQLite，服务端换了装备客户端并不知道；
    /// 既有的 <c>EquipmentInfoMessage</c> 处理器只把请求字段原样回显，给不出真实装备态。
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(230, Enums.ServiceType.Game)]
    public partial class RoleEquipmentSyncMessage : MessageUnion, INetworkMessage
    {
        /// <summary>目标角色 ID。</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>已装备条目（请求时为空头）。</summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public List<EquippedSlotEntry> Entries { get; set; } = new();

        /// <summary>是否成功。</summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public bool Success { get; set; }

        /// <summary>失败原因。</summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public string Message { get; set; } = "";

        [MemoryPackOrder(4)]
        [Id(4)]
        public MessageType Type { get; set; } = MessageType.RoleEquipmentSync;

        [MemoryPackOrder(5)]
        [Id(5)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;

        /// <summary>
        /// 装备版本号（<c>InventoryState.EquipVersion</c>）。客户端据此丢弃乱序到达的旧快照；
        /// 0 = 旧服务端未下发（客户端按不比较处理）。
        /// </summary>
        [MemoryPackOrder(6)]
        [Id(6)]
        public long Version { get; set; }

        /// <summary>E4：套装激活档位（含已穿件数与累计加成）；空 = 无套装或旧服务端。</summary>
        [MemoryPackOrder(7)]
        [Id(7)]
        public List<EquipSetTierInfo> SetTiers { get; set; } = new();

        /// <summary>E4：装备贡献汇总（服务端权威，与结算同一份聚合）；null = 旧服务端未下发。</summary>
        [MemoryPackOrder(8)]
        [Id(8)]
        public EquipmentTotalsInfo? Totals { get; set; }
    }

    /// <summary>
    /// 角色背包清单同步：客户端只填 <see cref="CharacterId"/> 请求，服务端回填 <see cref="Items"/>。
    /// <para>
    /// <see cref="Success"/> 与"空清单"必须能区分开：<c>Success=true 且 Items 为空</c> 表示服务端
    /// 确认背包为空（客户端可以安全地把历史本地清单迁移进来）；<c>Success=false</c> 表示 grain
    /// 不可用/查询失败，此时客户端**绝不能**上传，否则每次断线重连都会重复播种一份物品。
    /// </para>
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(231, Enums.ServiceType.Game)]
    public partial class RoleInventorySyncMessage : MessageUnion, INetworkMessage
    {
        /// <summary>目标角色 ID。</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>背包内物品（服务端权威；请求时为空）。</summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public List<ItemInfo> Items { get; set; } = new();

        /// <summary>背包容量上限。</summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int Capacity { get; set; }

        /// <summary>是否成功（false 时客户端应保持本地渲染、且不得迁移）。</summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public bool Success { get; set; }

        [MemoryPackOrder(4)]
        [Id(4)]
        public string Message { get; set; } = "";

        [MemoryPackOrder(5)]
        [Id(5)]
        public MessageType Type { get; set; } = MessageType.RoleInventorySync;

        [MemoryPackOrder(6)]
        [Id(6)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;

        /// <summary>
        /// 钱包金币余额（服务端权威，<c>ICurrencyGrain</c>）；仅 <see cref="Success"/>=true 时有效。
        /// <para>
        /// 行囊顶栏要显示金币，而协议里没有独立的钱包查询消息 —— 金币随背包快照一起回，
        /// 打开行囊/重开页面即可看到 GM 发放、商店买卖后的最新余额。
        /// </para>
        /// </summary>
        [MemoryPackOrder(7)]
        [Id(7)]
        public long Gold { get; set; }

        /// <summary>
        /// 装备版本号（与 <see cref="RoleEquipmentSyncMessage.Version"/> 同源：<c>InventoryState.EquipVersion</c>）。
        /// 客户端据此丢弃乱序到达的旧快照；0 = 旧服务端未下发。
        /// </summary>
        [MemoryPackOrder(8)]
        [Id(8)]
        public long EquipVersion { get; set; }
    }

    /// <summary>批量发放条目：只带模板 ID 与数量（客户端编号空间）。</summary>
    [MemoryPackable]
    [GenerateSerializer]
    public partial class InventoryGrantEntry
    {
        /// <summary>物品模板 ID = 客户端定义表 ID。</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public int TemplateId { get; set; }

        /// <summary>数量（同模板多件应先在客户端聚合，服务端按 TemplateId+Quality 堆叠）。</summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int Count { get; set; }
    }

    /// <summary>
    /// 按模板批量发放物品。当前唯一用途是把玩家改动前的本地背包一次性迁到服务端权威存储。
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(232, Enums.ServiceType.Game)]
    public partial class InventoryGrantMessage : MessageUnion, INetworkMessage
    {
        /// <summary>目标角色 ID。</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>待发放条目。</summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public List<InventoryGrantEntry> Entries { get; set; } = new();

        /// <summary>实际发放成功的条目数。</summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int GrantedCount { get; set; }

        [MemoryPackOrder(3)]
        [Id(3)]
        public bool Success { get; set; }

        [MemoryPackOrder(4)]
        [Id(4)]
        public string Message { get; set; } = "";

        [MemoryPackOrder(5)]
        [Id(5)]
        public MessageType Type { get; set; } = MessageType.InventoryGrant;

        [MemoryPackOrder(6)]
        [Id(6)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 武器切换消息
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(67, Enums.ServiceType.Game)]
    public partial class WeaponSwitchMessage : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 当前武器槽位
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int CurrentWeaponSlot { get; set; }

        /// <summary>
        /// 目标武器槽位
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int TargetWeaponSlot { get; set; }

        /// <summary>
        /// 切换时间
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public long SwitchTime { get; set; }

        [MemoryPackOrder(4)]
        [Id(4)]
        public MessageType Type { get; set; } = MessageType.WeaponSwitch;
        [MemoryPackOrder(5)]
        [Id(5)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    #endregion

    #region 物品使用消息

    /// <summary>
    /// 使用物品请求
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(68, Enums.ServiceType.Game)]
    public partial class UseItemRequest : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 物品ID
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public long ItemId { get; set; }

        /// <summary>
        /// 使用数量
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int Count { get; set; }

        /// <summary>
        /// 目标ID（如果是对目标使用）
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public ulong TargetId { get; set; }

        [MemoryPackOrder(4)]
        [Id(4)]
        public MessageType Type { get; set; } = MessageType.UseItem;
        [MemoryPackOrder(5)]
        [Id(5)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 使用物品响应
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(69, Enums.ServiceType.Game)]
    public partial class UseItemResponse : MessageUnion, INetworkMessage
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
        /// 效果列表
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public List<ItemEffect> Effects { get; set; } = new();

        /// <summary>
        /// 剩余物品数量
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public int RemainingCount { get; set; }

        [MemoryPackOrder(4)]
        [Id(4)]
        public MessageType Type { get; set; } = MessageType.UseItem;
        [MemoryPackOrder(5)]
        [Id(5)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;

        /// <summary>
        /// 本次使用若成功习得了技能，这里是技能 id（否则 0）。
        /// <para>
        /// 秘籍研读走的是"使用背包物品"这条上行，客户端原本只看 <c>Success</c>，
        /// 既不会刷新技能目录也不会提示"学会了"——玩家点完书界面毫无变化，只能重登才发现。
        /// </para>
        /// </summary>
        [MemoryPackOrder(6)]
        [Id(6)]
        public int LearnedSkillId { get; set; }

        /// <summary>习得的技能名（服务端模板名；未知时为空串）。</summary>
        [MemoryPackOrder(7)]
        [Id(7)]
        public string LearnedSkillName { get; set; } = "";

        /// <summary>研读这本秘籍实际扣掉的修为（0 = 没扣）；客户端据此更新顶部修为读数。</summary>
        [MemoryPackOrder(8)]
        [Id(8)]
        public long ConsumedCultivation { get; set; }
    }

    /// <summary>
    /// 物品效果
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(70, Enums.ServiceType.Game)]
    public partial class ItemEffect : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 效果类型
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public string EffectType { get; set; } = "";

        /// <summary>
        /// 效果值
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public string EffectValue { get; set; } = "";

        /// <summary>
        /// 持续时间（毫秒）
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public long Duration { get; set; }

        [MemoryPackOrder(3)]
        [Id(3)]
        public MessageType Type { get; set; } = MessageType.UseItem;
        [MemoryPackOrder(4)]
        [Id(4)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    #endregion

    #region 装备强化与精炼消息

    /// <summary>
    /// 装备信息消息
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(32, Enums.ServiceType.Game)]
    public partial class EquipmentInfoMessage : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 装备ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public long EquipmentId { get; set; }

        /// <summary>
        /// 装备模板ID
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int TemplateId { get; set; }

        /// <summary>
        /// 装备名称
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public string Name { get; set; } = "";

        /// <summary>
        /// 强化等级
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public int EnhanceLevel { get; set; }

        /// <summary>
        /// 精炼等级
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public int RefineLevel { get; set; }

        /// <summary>
        /// 基础属性
        /// </summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public Dictionary<string, object> BaseAttributes { get; set; } = new();

        /// <summary>
        /// 强化属性加成
        /// </summary>
        [MemoryPackOrder(6)]
        [Id(6)]
        public Dictionary<string, object> EnhanceAttributes { get; set; } = new();

        /// <summary>
        /// 精炼属性加成
        /// </summary>
        [MemoryPackOrder(7)]
        [Id(7)]
        public Dictionary<string, object> RefineAttributes { get; set; } = new();

        [MemoryPackOrder(8)]
        [Id(8)]
        public MessageType Type { get; set; } = MessageType.EquipmentInfo;
        [MemoryPackOrder(9)]
        [Id(9)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 装备强化请求
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(71, Enums.ServiceType.Game)]
    public partial class EquipmentEnhanceRequest : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 装备ID
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public long EquipmentId { get; set; }

        /// <summary>
        /// 强化材料列表
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public List<long> MaterialIds { get; set; } = new();

        [MemoryPackOrder(3)]
        [Id(3)]
        public MessageType Type { get; set; } = MessageType.EquipmentEnhance;
        [MemoryPackOrder(4)]
        [Id(4)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 装备强化响应
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(72, Enums.ServiceType.Game)]
    public partial class EquipmentEnhanceResponse : MessageUnion, INetworkMessage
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
        /// 新的强化等级
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int NewEnhanceLevel { get; set; }

        /// <summary>
        /// 消耗的材料
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public List<long> ConsumedMaterials { get; set; } = new();

        /// <summary>
        /// 消耗的金币
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public long ConsumedGold { get; set; }

        [MemoryPackOrder(5)]
        [Id(5)]
        public MessageType Type { get; set; } = MessageType.EquipmentEnhance;
        [MemoryPackOrder(6)]
        [Id(6)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 装备精炼请求
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(73, Enums.ServiceType.Game)]
    public partial class EquipmentRefineRequest : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 装备ID
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public long EquipmentId { get; set; }

        /// <summary>
        /// 精炼材料列表
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public List<long> MaterialIds { get; set; } = new();

        /// <summary>
        /// 精炼石ID
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public long RefineStoneId { get; set; }

        [MemoryPackOrder(4)]
        [Id(4)]
        public MessageType Type { get; set; } = MessageType.EquipmentRefine;
        [MemoryPackOrder(5)]
        [Id(5)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 装备精炼响应
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(74, Enums.ServiceType.Game)]
    public partial class EquipmentRefineResponse : MessageUnion, INetworkMessage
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
        /// 新的精炼等级
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int NewRefineLevel { get; set; }

        /// <summary>
        /// 消耗的材料
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public List<long> ConsumedMaterials { get; set; } = new();

        /// <summary>
        /// 消耗的精炼石
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public long ConsumedRefineStone { get; set; }

        /// <summary>
        /// 消耗的金币
        /// </summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public long ConsumedGold { get; set; }

        [MemoryPackOrder(6)]
        [Id(6)]
        public MessageType Type { get; set; } = MessageType.EquipmentRefine;
        [MemoryPackOrder(7)]
        [Id(7)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    #endregion

    #region 背包信息消息

    /// <summary>
    /// 背包信息消息
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(118, Enums.ServiceType.Game)]
    public partial class InventoryInfo : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 背包物品列表
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public List<ItemInfo> Items { get; set; } = new();

        /// <summary>
        /// 背包容量
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int Capacity { get; set; }

        /// <summary>
        /// 当前物品数量
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public int CurrentCount { get; set; }

        /// <summary>
        /// 背包类型
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public string InventoryType { get; set; } = "";

        /// <summary>
        /// 更新时间
        /// </summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public long UpdateTime { get; set; }

        [MemoryPackOrder(6)]
        [Id(6)]
        public MessageType Type { get; set; } = MessageType.InventoryInfo;
        [MemoryPackOrder(7)]
        [Id(7)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;

        /// <summary>装备版本号（与背包/装备快照相同时刻快照，用于版本对齐；0 = 未取）。</summary>
        [MemoryPackOrder(8)]
        [Id(8)]
        public long EquipVersion { get; set; }
    }

    #endregion

    #region 合成与继承消息

    /// <summary>
    /// 合成请求
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(75, Enums.ServiceType.Game)]
    public partial class CraftingRequest : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 合成配方ID
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int RecipeId { get; set; }

        /// <summary>
        /// 材料列表
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public List<long> MaterialIds { get; set; } = new();

        /// <summary>
        /// 合成数量
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public int Count { get; set; }

        [MemoryPackOrder(4)]
        [Id(4)]
        public MessageType Type { get; set; } = MessageType.Crafting;
        [MemoryPackOrder(5)]
        [Id(5)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;

        /// <summary>
        /// 正在交互的 NPC 运行时实体 id；0 = 没有 NPC 语境（旧调用方）。
        /// <para>服务端据此解析"训练师教不教/设施在不在"并核对邻近；价格与材料一律由服务端裁决。</para>
        /// </summary>
        [MemoryPackOrder(6)]
        [Id(6)]
        public ulong EntityId { get; set; }

        /// <summary>动作：0 制作 / 1 学配方 / 2 拉清单 / 3 打造 / 4 材料升阶 / 5 材料提纯。3/4/5 同属「材料合成」入口。</summary>
        [MemoryPackOrder(7)]
        [Id(7)]
        public int Action { get; set; }

        /// <summary>五行铸器操作号（Action=3 必填；同一 id 重放返回同一结果）。</summary>
        [MemoryPackOrder(8)]
        [Id(8)]
        public string OperationId { get; set; } = string.Empty;

        /// <summary>五行铸器投入的材料模板 id 列表（每件一条，重复表示多件）。</summary>
        [MemoryPackOrder(9)]
        [Id(9)]
        public List<int> ForgeMaterialTemplateIds { get; set; } = new();

        /// <summary>五行铸器属性分支：0 锋 / 1 御 / 2 灵 / 3 生。</summary>
        [MemoryPackOrder(10)]
        [Id(10)]
        public int ForgeBranch { get; set; }

        /// <summary>材料提纯的目标稀材族 id（Action=5 必填）。</summary>
        [MemoryPackOrder(11)]
        [Id(11)]
        public int ForgeTargetFamilyId { get; set; }
    }

    /// <summary>
    /// 合成响应
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(76, Enums.ServiceType.Game)]
    public partial class CraftingResponse : MessageUnion, INetworkMessage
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
        /// 获得的物品列表
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public List<ItemInfo> CraftedItems { get; set; } = new();

        /// <summary>
        /// 消耗的材料
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public List<long> ConsumedMaterials { get; set; } = new();

        /// <summary>
        /// 消耗的金币
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public long ConsumedGold { get; set; }

        [MemoryPackOrder(5)]
        [Id(5)]
        public MessageType Type { get; set; } = MessageType.CraftingResult;
        [MemoryPackOrder(6)]
        [Id(6)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;

        /// <summary>
        /// 配方清单（<c>CraftingRequest.Action = 2</c> 时回填）：这位 NPC 教的、或这个设施能做的。
        /// <para>客户端据此画卡片，<b>不在本地维护一份写死的配方表</b>。</para>
        /// </summary>
        [MemoryPackOrder(7)]
        [Id(7)]
        public List<CraftingRecipe> Recipes { get; set; } = new();

        // ── 材料合成回执（Action=4 升阶 / Action=5 提纯）──
        // 其余路径（打造、学配方）不回填，保持 0/false，客户端按 HasAttributes 判断是否显示。

        /// <summary>输入材料的全局品阶（1..9，白..金）。0 = 未解析。</summary>
        [MemoryPackOrder(8)]
        [Id(8)]
        public int InputGrade { get; set; }

        /// <summary>产物的全局品阶（1..9）。成功时等于 <see cref="InputGrade"/> + 1。</summary>
        [MemoryPackOrder(9)]
        [Id(9)]
        public int OutputGrade { get; set; }

        /// <summary>
        /// 产物是否带属性。false 表示库里没种材料属性，四个 <c>Attr*</c> 都是 0——
        /// 客户端此时应显示「见物品模板」而不是「属性为零」。
        /// </summary>
        [MemoryPackOrder(10)]
        [Id(10)]
        public bool HasAttributes { get; set; }

        [MemoryPackOrder(11)]
        [Id(11)]
        public int AttrAttack { get; set; }

        [MemoryPackOrder(12)]
        [Id(12)]
        public int AttrDefense { get; set; }

        [MemoryPackOrder(13)]
        [Id(13)]
        public int AttrAffinity { get; set; }

        [MemoryPackOrder(14)]
        [Id(14)]
        public int AttrHealth { get; set; }
    }

    /// <summary>
    /// 属性继承请求
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(77, Enums.ServiceType.Game)]
    public partial class AttributeInheritanceRequest : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 源装备ID
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public long SourceEquipmentId { get; set; }

        /// <summary>
        /// 目标装备ID
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public long TargetEquipmentId { get; set; }

        /// <summary>
        /// 继承属性类型列表
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public List<string> AttributeTypes { get; set; } = new();

        [MemoryPackOrder(4)]
        [Id(4)]
        public MessageType Type { get; set; } = MessageType.AttributeInheritance;
        [MemoryPackOrder(5)]
        [Id(5)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
        [MemoryPackOrder(6)]
        [Id(6)] public List<long> MaterialIds { get; set; }

        
    }

    /// <summary>
    /// 属性继承响应
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(78, Enums.ServiceType.Game)]
    public partial class AttributeInheritanceResponse : MessageUnion, INetworkMessage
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
        /// 继承的属性
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public Dictionary<string, object> InheritedAttributes { get; set; } = new();

        /// <summary>
        /// 消耗的金币
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public long ConsumedGold { get; set; }

        /// <summary>
        /// 消耗的材料
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public List<long> ConsumedMaterials { get; set; } = new();

        [MemoryPackOrder(5)]
        [Id(5)]
        public MessageType Type { get; set; } = MessageType.AttributeInheritance;
        [MemoryPackOrder(6)]
        [Id(6)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 五行合成请求
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(79, Enums.ServiceType.Game)]
    public partial class WuXingCraftingRequest : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 五行材料列表
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public Dictionary<string, List<long>> WuXingMaterials { get; set; } = new();

        /// <summary>
        /// 合成目标类型
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public string TargetType { get; set; } = "";

        [MemoryPackOrder(3)]
        [Id(3)]
        public MessageType Type { get; set; } = MessageType.WuXingCrafting;
        [MemoryPackOrder(4)]
        [Id(4)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 五行合成响应
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(80, Enums.ServiceType.Game)]
    public partial class WuXingCraftingResponse : MessageUnion, INetworkMessage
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
        /// 获得的物品
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public ItemInfo CraftedItem { get; set; } = new();

        /// <summary>
        /// 消耗的材料
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public Dictionary<string, List<long>> ConsumedMaterials { get; set; } = new();

        /// <summary>
        /// 消耗的金币
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public long ConsumedGold { get; set; }

        [MemoryPackOrder(5)]
        [Id(5)]
        public MessageType Type { get; set; } = MessageType.WuXingCrafting;
        [MemoryPackOrder(6)]
        [Id(6)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    #endregion

 

    #region 合成配方消息

    /// <summary>
    /// 合成配方消息
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(119, Enums.ServiceType.Game)]
    public partial class CraftingRecipe : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 配方ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public int RecipeId { get; set; }

        /// <summary>
        /// 配方名称
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public string Name { get; set; } = "";

        /// <summary>
        /// 描述
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public string Description { get; set; } = "";

        /// <summary>
        /// 所需材料列表
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public Dictionary<long, int> RequiredMaterials { get; set; } = new();

        /// <summary>
        /// 所需金币
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public long RequiredGold { get; set; }

        /// <summary>
        /// 所需等级
        /// </summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public int RequiredLevel { get; set; }

        /// <summary>
        /// 所需技能等级
        /// </summary>
        [MemoryPackOrder(6)]
        [Id(6)]
        public Dictionary<string, int> RequiredSkills { get; set; } = new();

        /// <summary>
        /// 产出物品列表
        /// </summary>
        [MemoryPackOrder(7)]
        [Id(7)]
        public Dictionary<long, int> OutputItems { get; set; } = new();

        /// <summary>
        /// 合成时间（毫秒）
        /// </summary>
        [MemoryPackOrder(8)]
        [Id(8)]
        public long CraftingTime { get; set; }

        /// <summary>
        /// 成功率
        /// </summary>
        [MemoryPackOrder(9)]
        [Id(9)]
        public float SuccessRate { get; set; } = 1.0f;

        /// <summary>
        /// 是否可重复合成
        /// </summary>
        [MemoryPackOrder(10)]
        [Id(10)]
        public bool IsRepeatable { get; set; } = true;

        /// <summary>
        /// 配方类型
        /// </summary>
        [MemoryPackOrder(11)]
        [Id(11)]
        public string RecipeType { get; set; } = "";

        /// <summary>
        /// 限制条件
        /// </summary>
        [MemoryPackOrder(12)]
        [Id(12)]
        public Dictionary<string, object> Restrictions { get; set; } = new();

        /// <summary>
        /// 该配方要求的制作设施 NPC 编号；0 = 不需要设施（训练师处学会后即可制作）。
        /// <para>清单回执按内容装配的数据填；客户端据此决定按钮文案与「需设施」提示。</para>
        /// </summary>
        [MemoryPackOrder(15)]
        [Id(15)]
        public int StationNpcId { get; set; }

        /// <summary>当前角色是否已学会这张配方（只在清单回执里按角色填，其它路径恒 false）。</summary>
        [MemoryPackOrder(16)]
        [Id(16)]
        public bool Learned { get; set; }

        /// <summary>当前交互的这位 NPC 是否教这张配方（学徒窗口里可直接「学」）。</summary>
        [MemoryPackOrder(17)]
        [Id(17)]
        public bool Taught { get; set; }

        [MemoryPackOrder(13)]
        [Id(13)]
        public MessageType Type { get; set; } = MessageType.CraftingRecipe;
        [MemoryPackOrder(14)]
        [Id(14)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    #endregion

    #region 背包管理消息（Phase 7）

    /// <summary>
    /// 背包排序请求
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(204, Enums.ServiceType.Game)]
    public partial class InventorySortRequest : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 排序方式（0=按类型，1=按品质，2=按名称，3=按数量）
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int SortMode { get; set; }

        /// <summary>
        /// 排序方向（0=升序，1=降序）
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int SortDirection { get; set; }

        [MemoryPackOrder(3)]
        [Id(3)]
        public MessageType Type { get; set; } = MessageType.InventorySort;
        [MemoryPackOrder(4)]
        [Id(4)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 物品拆分请求
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(205, Enums.ServiceType.Game)]
    public partial class ItemSplitRequest : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 原始槽位索引
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int SourceSlot { get; set; }

        /// <summary>
        /// 拆分数量
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int SplitCount { get; set; }

        /// <summary>
        /// 目标槽位索引（-1表示自动分配）
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public int TargetSlot { get; set; } = -1;

        [MemoryPackOrder(4)]
        [Id(4)]
        public MessageType Type { get; set; } = MessageType.ItemSplit;
        [MemoryPackOrder(5)]
        [Id(5)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 物品拆分响应
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(206, Enums.ServiceType.Game)]
    public partial class ItemSplitResponse : MessageUnion, INetworkMessage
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
        /// 原始槽位剩余数量
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int SourceRemainingCount { get; set; }

        /// <summary>
        /// 新槽位物品数量
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public int NewSlotCount { get; set; }

        /// <summary>
        /// 新槽位索引
        /// </summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public int NewSlotIndex { get; set; }

        [MemoryPackOrder(5)]
        [Id(5)]
        public MessageType Type { get; set; } = MessageType.ItemSplit;
        [MemoryPackOrder(6)]
        [Id(6)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 物品丢弃请求
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(207, Enums.ServiceType.Game)]
    public partial class ItemDiscardRequest : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 槽位索引
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int SlotIndex { get; set; }

        /// <summary>
        /// 丢弃数量（-1表示全部丢弃）
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int DiscardCount { get; set; } = -1;

        [MemoryPackOrder(3)]
        [Id(3)]
        public MessageType Type { get; set; } = MessageType.ItemDiscard;
        [MemoryPackOrder(4)]
        [Id(4)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 物品丢弃响应
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(208, Enums.ServiceType.Game)]
    public partial class ItemDiscardResponse : MessageUnion, INetworkMessage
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
        /// 丢弃的物品信息
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public ItemInfo DiscardedItem { get; set; } = new();

        [MemoryPackOrder(3)]
        [Id(3)]
        public MessageType Type { get; set; } = MessageType.ItemDiscard;
        [MemoryPackOrder(4)]
        [Id(4)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 物品锁定请求
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(209, Enums.ServiceType.Game)]
    public partial class ItemLockRequest : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 槽位索引
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int SlotIndex { get; set; }

        /// <summary>
        /// 锁定状态（true=锁定，false=解锁）
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public bool IsLocked { get; set; }

        [MemoryPackOrder(3)]
        [Id(3)]
        public MessageType Type { get; set; } = MessageType.ItemLock;
        [MemoryPackOrder(4)]
        [Id(4)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 背包扩容请求
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(210, Enums.ServiceType.Game)]
    public partial class InventoryExpandRequest : MessageUnion, INetworkMessage
    {
        /// <summary>
        /// 角色ID
        /// </summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>
        /// 扩容数量
        /// </summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int ExpandCount { get; set; }

        /// <summary>
        /// 扩容方式（0=金币，1=道具，2=充值）
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int ExpandMethod { get; set; }

        [MemoryPackOrder(3)]
        [Id(3)]
        public MessageType Type { get; set; } = MessageType.InventoryExpand;
        [MemoryPackOrder(4)]
        [Id(4)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 背包扩容响应
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(211, Enums.ServiceType.Game)]
    public partial class InventoryExpandResponse : MessageUnion, INetworkMessage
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
        /// 新的背包容量
        /// </summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int NewCapacity { get; set; }

        /// <summary>
        /// 消耗的金币
        /// </summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public long ConsumedGold { get; set; }

        [MemoryPackOrder(4)]
        [Id(4)]
        public MessageType Type { get; set; } = MessageType.InventoryExpand;
        [MemoryPackOrder(5)]
        [Id(5)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    #endregion

    #region 宝石镶嵌消息

    /// <summary>
    /// 宝石镶嵌/卸下请求。
    /// <para>
    /// <see cref="EquipmentItemId"/> 是服务端背包的装备**实例** ID——客户端物品详情本就持有
    /// 权威 <c>ItemInfo.ItemId</c>，镶嵌是针对单件装备实例的操作，不能用模板 ID 寻址。
    /// <see cref="GemTemplateId"/> 用模板 ID（=客户端定义表 ID）：服务端按它扣/还堆叠，
    /// 与穿戴接口的"客户端只说模板 ID"约定一致。0 = 卸下 <see cref="GemSlot"/> 的宝石放回背包。
    /// </para>
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(233, Enums.ServiceType.Game)]
    public partial class GemSocketRequest : MessageUnion, INetworkMessage
    {
        /// <summary>角色ID</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        /// <summary>目标装备的背包实例 ID</summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public long EquipmentItemId { get; set; }

        /// <summary>宝石槽位下标（0 起，上界见服务端 MaxGemSlots）</summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public int GemSlot { get; set; }

        /// <summary>要镶入的宝石模板 ID；0 = 卸下该槽</summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public int GemTemplateId { get; set; }

        [MemoryPackOrder(4)]
        [Id(4)]
        public MessageType Type { get; set; } = MessageType.GemSocket;
        [MemoryPackOrder(5)]
        [Id(5)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    /// <summary>
    /// 宝石镶嵌/卸下响应。携带操作后的完整 <see cref="Gems"/>，客户端可直接更新该条目，
    /// 无需等服务端再回推一次背包全量。
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(234, Enums.ServiceType.Game)]
    public partial class GemSocketResponse : MessageUnion, INetworkMessage
    {
        /// <summary>是否成功</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public bool Success { get; set; }

        /// <summary>结果说明</summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public string Message { get; set; } = "";

        /// <summary>回显：目标装备实例 ID</summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public long EquipmentItemId { get; set; }

        /// <summary>回显：槽位</summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public int GemSlot { get; set; }

        /// <summary>操作后该装备的宝石数组（-1=空槽）；失败时为操作前原状。</summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public List<int> Gems { get; set; } = new();

        [MemoryPackOrder(5)]
        [Id(5)]
        public MessageType Type { get; set; } = MessageType.GemSocket;
        [MemoryPackOrder(6)]
        [Id(6)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;
    }

    #endregion
}