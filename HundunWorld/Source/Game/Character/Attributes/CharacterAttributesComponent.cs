using FlaxEngine;
using System;

namespace Game.Character.Attributes
{
    /// <summary>
    /// 角色成长阶段
    /// </summary>
    public enum CharacterStage
    {
        /// <summary>武侠阶段（1-50级）</summary>
        Wuxia = 1,
        
        /// <summary>仙侠阶段（51-150级）</summary>
        Xianxia = 2,
        
        /// <summary>玄幻阶段（151-300级）</summary>
        Xuanhuan = 3
    }

    /// <summary>
    /// 角色属性组件
    /// 管理角色的基础属性、五行亲和度、能量系统等
    /// </summary>
    public class CharacterAttributesComponent : Script
    {
        #region 基础属性

        [Header("基础属性")]
        [Tooltip("角色等级")]
        public int Level = 1;

        [Tooltip("当前修为经验（服务端 EntityStateAuthComponent.Exp 同步）")]
        public long Exp = 0;

        [Tooltip("升到下一级所需修为经验（服务端权威下发；0 = 未收到，按等级兜底推导）")]
        public long ExpToNext = 0;

        [Tooltip("当前等级升级所需修为经验（优先用服务端权威值，未收到时按等级兜底推导）")]
        public long MaxExp => ExpToNext > 0 ? ExpToNext : 1000L + (long)Level * 500L;

        private bool _hasGrowthSnapshot;

        [Tooltip("角色昵称")]
        public string Nickname = "无名侠";

        [Tooltip("角色称号（服务端 CharacterEntity.CurrentTitleId → TitleEntity.TitleName 同步；空 = 未佩戴，头顶名牌回退按等级推导）")]
        public string Title = "";

        [Tooltip("当前生命值")]
        public float CurrentHealth = 1000f;

        /// <summary>
        /// 服务端宣告的"已死亡"（网络状态位 Dead 的镜像；远端怪物的尸体窗口用它判）。
        /// <para>刻意不是 <c>CurrentHealth &lt;= 0</c> 的推导：血量归零是数值，死亡是状态。
        /// 由宿主写入，本地不做结算，所以任何"看起来像 0 血"的中间态都不会误判成尸体。</para>
        /// </summary>
        public bool IsDead = false;

        /// <summary>
        /// 服务端宣告的"此刻打不到它"（网络状态位 Evading 的镜像：怪物正在回位）。
        /// <para>与 <see cref="IsDead"/> 分开写：尸体不能选也不该显示血条，而回位中的怪看得见、选得中，
        /// 只是这一手打不动。这个字段同时充当"上一次同步读到的值"，让搬运只在真的变化时去取标记组件。</para>
        /// </summary>
        public bool Unattackable = false;

        // 可变属性一律"基值 + 装备加成"合成分：setter 写基值（服务端同步/默认初始化透明落基值），
        // getter 返回含装备加成的最终值——所有每帧读取方（血条/内力条/名牌/属性面板）零改动即反映穿戴。
        // _equip* 加成字段集中声明于"装备加成"region。
        private float _maxHealthBase = 1000f;
        /// <summary>服务端权威生命上限（&gt;0 时覆盖本地派生；GM 升级/加点后健康池由服务端结算）。</summary>
        private float _authMaxHealth;
        /// <summary>生命上限 = 服务端权威值（若已下发），否则基值 + 装备 + 力量×20 + 体质×100 + 木×300。</summary>
        public float MaxHealth
        {
            get => _authMaxHealth > 0f
                ? _authMaxHealth
                : _maxHealthBase + _equipMaxHealth
                   + _alloc.Strength * StrengthHealthPerPoint
                   + _alloc.Health * HealthPerPoint
                   + _alloc.Wood * WoodHealthPerPoint;
            set => _maxHealthBase = value;
        }

        private float _physicalAttackBase = 100f;
        /// <summary>物攻 = 基值 + 装备 + 力量×10 + 金×50。</summary>
        public float PhysicalAttack
        {
            get => _physicalAttackBase + _equipPhysicalAttack
                   + _alloc.Strength * StrengthAttackPerPoint
                   + _alloc.Metal * MetalAttackPerPoint;
            set => _physicalAttackBase = value;
        }

        private float _magicAttackBase = 100f;
        public float MagicAttack
        {
            get => _magicAttackBase + _equipMagicAttack;
            set => _magicAttackBase = value;
        }

        private float _physicalDefenseBase = 50f;
        /// <summary>物防 = 基值 + 装备 + 敏捷×20 + 土×50。</summary>
        public float PhysicalDefense
        {
            get => _physicalDefenseBase + _equipPhysicalDefense
                   + _alloc.Agility * AgilityDefensePerPoint
                   + _alloc.Earth * EarthDefensePerPoint;
            set => _physicalDefenseBase = value;
        }

        private float _magicDefenseBase = 50f;
        public float MagicDefense
        {
            get => _magicDefenseBase + _equipMagicDefense;
            set => _magicDefenseBase = value;
        }

        #endregion

        #region 能量系统

        [Header("能量系统")]
        [Tooltip("当前能量值（内力/灵力/元力）")]
        public float CurrentEnergy = 1000f;

        private float _maxEnergyBase = 1000f;
        /// <summary>服务端权威内力上限（&gt;0 时覆盖本地派生）。</summary>
        private float _authMaxEnergy;
        [Tooltip("最大能量值 = 服务端权威值，未下发时 = 基值 + 装备 + 智力×100 + 水×200")]
        public float MaxEnergy
        {
            get => _authMaxEnergy > 0f
                ? _authMaxEnergy
                : _maxEnergyBase + _equipMaxEnergy
                   + _alloc.Intelligence * IntelligenceEnergyPerPoint
                   + _alloc.Water * WaterEnergyPerPoint;
            set => _maxEnergyBase = value;
        }

        [Tooltip("能量恢复速率（每秒）")]
        public float EnergyRecoveryRate = 10f;

        [Tooltip("体力值")]
        public float CurrentStamina = 100f;

        [Tooltip("最大体力值")]
        public float MaxStamina = 100f;

        [Tooltip("体力恢复速率（每秒）")]
        public float StaminaRecoveryRate = 5f;

        #endregion

        #region 五行属性

        [Header("五行亲和度")]
        private int _metalAffinityBase;
        [Tooltip("金属性亲和度（0-10000，含装备与加点）")]
        public int MetalAffinity
        {
            get => AffinityForDisplay(WuxingElement.Metal,
                ClampAffinity(_metalAffinityBase + _equipMetal + _alloc.Metal * WuxingPerPoint));
            set => _metalAffinityBase = value;
        }

        private int _woodAffinityBase;
        [Tooltip("木属性亲和度（0-10000，含装备与加点）")]
        public int WoodAffinity
        {
            get => AffinityForDisplay(WuxingElement.Wood,
                ClampAffinity(_woodAffinityBase + _equipWood + _alloc.Wood * WuxingPerPoint));
            set => _woodAffinityBase = value;
        }

        private int _waterAffinityBase;
        [Tooltip("水属性亲和度（0-10000，含装备与加点）")]
        public int WaterAffinity
        {
            get => AffinityForDisplay(WuxingElement.Water,
                ClampAffinity(_waterAffinityBase + _equipWater + _alloc.Water * WuxingPerPoint));
            set => _waterAffinityBase = value;
        }

        private int _fireAffinityBase;
        [Tooltip("火属性亲和度（0-10000，含装备与加点）")]
        public int FireAffinity
        {
            get => AffinityForDisplay(WuxingElement.Fire,
                ClampAffinity(_fireAffinityBase + _equipFire + _alloc.Fire * WuxingPerPoint));
            set => _fireAffinityBase = value;
        }

        private int _earthAffinityBase;
        [Tooltip("土属性亲和度（0-10000，含装备与加点）")]
        public int EarthAffinity
        {
            get => AffinityForDisplay(WuxingElement.Earth,
                ClampAffinity(_earthAffinityBase + _equipEarth + _alloc.Earth * WuxingPerPoint));
            set => _earthAffinityBase = value;
        }

        private static int ClampAffinity(float v)
            => v < 0f ? 0 : (v > 10000f ? 10000 : (int)System.Math.Round(v));

        private int AffinityForDisplay(WuxingElement element, int localValue)
            => _hasAuthoritativeProfile ? ClampAffinity(_authAffinity.Of(element)) : localValue;

        #endregion

        #region 成长阶段

        [Header("成长阶段")]
        [Tooltip("当前成长阶段")]
        public CharacterStage CurrentStage = CharacterStage.Wuxia;

        #endregion

        #region 装备加成

        // 装备加成独立于基值存储；基值由服务端同步/默认初始化直接写入（对应属性 setter）。
        private float _equipMaxHealth;
        private float _equipPhysicalAttack;
        private float _equipMagicAttack;
        private float _equipPhysicalDefense;
        private float _equipMagicDefense;
        private float _equipMaxEnergy;
        private int _equipMetal;
        private int _equipWood;
        private int _equipWater;
        private int _equipFire;
        private int _equipEarth;

        // 装备的五行三行（攻击/防御/破防）。亲和（_equipMetal…）只喂雷达图，不参与伤害公式；
        // 这三行才是服务端权威结算里真正进CombatProfile的那一层，两端必须同口径。
        private WuxingRows _equipElementAttack;
        private WuxingRows _equipElementDefense;
        private WuxingRows _equipElementPenetration;

        /// <summary>
        /// 按元素分行的一组整数（装备的五行三行）。
        /// 行号语义与 <c>GetElementDamage/GetElementDefense/GetPenetration</c> 的元素入参一致。
        /// </summary>
        public struct WuxingRows
        {
            public float Metal;
            public float Wood;
            public float Water;
            public float Fire;
            public float Earth;

            /// <summary>取某一行的值；无属性或越界返回 0。</summary>
            public float Of(WuxingElement element) => element switch
            {
                WuxingElement.Metal => Metal,
                WuxingElement.Wood => Wood,
                WuxingElement.Water => Water,
                WuxingElement.Fire => Fire,
                WuxingElement.Earth => Earth,
                _ => 0,
            };

            /// <summary>把 (元素, 值) 累加进对应行。</summary>
            public void Add(WuxingElement element, float value)
            {
                switch (element)
                {
                    case WuxingElement.Metal: Metal += value; break;
                    case WuxingElement.Wood: Wood += value; break;
                    case WuxingElement.Water: Water += value; break;
                    case WuxingElement.Fire: Fire += value; break;
                    case WuxingElement.Earth: Earth += value; break;
                }
            }
        }

        /// <summary>
        /// 装备聚合加成（由 <c>EquipmentAttributeBridge</c> 按服务端权威穿戴快照求和）。
        /// </summary>
        public struct EquipmentStatBonus
        {
            public float MaxHealth;
            public float PhysicalAttack;
            public float MagicAttack;
            public float PhysicalDefense;
            public float MagicDefense;
            public float MaxEnergy;
            public int MetalAffinity;
            public int WoodAffinity;
            public int WaterAffinity;
            public int FireAffinity;
            public int EarthAffinity;

            /// <summary>装备提供的五行攻击力（按行）。</summary>
            public WuxingRows ElementAttack;
            /// <summary>装备提供的五行防御力（按行）。</summary>
            public WuxingRows ElementDefense;
            /// <summary>装备提供的五行破防值（按行，存攻方本行）。</summary>
            public WuxingRows ElementPenetration;
        }

        /// <summary>属性变化事件（穿戴/卸下重算后触发；UI 可用于即时刷新）。</summary>
        public event Action AttributesChanged;

        /// <summary>
        /// 应用装备加成并触发 <see cref="AttributesChanged"/>。传默认结构 = 清空全部装备加成。
        /// 当前值（生命/内力）超出新的上限时按新上限夹取。
        /// </summary>
        public void SetEquipmentBonus(in EquipmentStatBonus bonus)
        {
            _equipMaxHealth = bonus.MaxHealth;
            _equipPhysicalAttack = bonus.PhysicalAttack;
            _equipMagicAttack = bonus.MagicAttack;
            _equipPhysicalDefense = bonus.PhysicalDefense;
            _equipMagicDefense = bonus.MagicDefense;
            _equipMaxEnergy = bonus.MaxEnergy;
            _equipMetal = bonus.MetalAffinity;
            _equipWood = bonus.WoodAffinity;
            _equipWater = bonus.WaterAffinity;
            _equipFire = bonus.FireAffinity;
            _equipEarth = bonus.EarthAffinity;
            _equipElementAttack = bonus.ElementAttack;
            _equipElementDefense = bonus.ElementDefense;
            _equipElementPenetration = bonus.ElementPenetration;

            CurrentHealth = Mathf.Min(CurrentHealth, MaxHealth);
            CurrentEnergy = Mathf.Min(CurrentEnergy, MaxEnergy);

            AttributesChanged?.Invoke();
        }

        /// <summary>E4：权威画像下发的四维总值（0 = 尚未收到；装备条件块比对用）。</summary>
        public int AuthStrengthTotal { get; private set; }
        public int AuthConstitutionTotal { get; private set; }
        public int AuthIntelligenceTotal { get; private set; }
        public int AuthAgilityTotal { get; private set; }
        public bool HasAuthoritativeTotals { get; private set; }

        /// <summary>落地权威四维总值（来自 CharacterAttributeRefreshResponse）。</summary>
        public void ApplyAuthoritativeTotals(int strength, int constitution, int intelligence, int agility)
        {
            AuthStrengthTotal = strength;
            AuthConstitutionTotal = constitution;
            AuthIntelligenceTotal = intelligence;
            AuthAgilityTotal = agility;
            HasAuthoritativeTotals = true;
        }

        #endregion

        #region 点数分配

        /// <summary>
        /// 自由点分配（第三层属性来源：基值 + 装备 + 加点）。
        /// 点池 = 等级 × <see cref="AllocationPointsPerLevel"/>，随服务端等级同步自动扩容；
        /// 分配存客户端本地（SQLite），装备加成走服务端权威快照，两者互不覆盖。
        /// 字段序=UI 行序：力量/敏捷/体质/智力 + 金木水火土。
        /// 第 4 项历史上叫"内力"（每点 +10 内力上限），2026-09-28 起改为"智力"
        /// （每点 +100 内力上限 +10 精神 +1 智慧 +3 神识 +0.2 幸运）；
        /// 线上协议字段与数据库列沿用旧名以免迁移，语义以这里为准。
        /// </summary>
        public struct AttributeAllocation
        {
            public int Strength;
            public int Agility;
            public int Health;
            public int Intelligence;
            public int Metal;
            public int Wood;
            public int Water;
            public int Fire;
            public int Earth;

            public readonly int Spent => Strength + Agility + Health + Intelligence + Metal + Wood + Water + Fire + Earth;
        }

        public enum AllocationKind { Strength, Agility, Health, Intelligence, Metal, Wood, Water, Fire, Earth }

        // ── 每点换算（UI 描述与属性公式的单一来源） ──────────────────────
        public const int AllocationPointsPerLevel = 5;

        // 以下为服务端 AttributeDerivation 的降级镜像；权威画像到达后以服务端为准。
        // 力量：+6 生命上限、+3 攻击力
        public const float StrengthHealthPerPoint = 6f;
        public const float StrengthAttackPerPoint = 3f;
        // 敏捷：+1.2 防御；当前口径没有移动速度加成
        public const float AgilityDefensePerPoint = 1.2f;
        public const float AgilityMoveSpeedPerPoint = 0f;
        // 体质：+12 生命上限
        public const float HealthPerPoint = 12f;
        // 智力：+10 内力上限、+10 精神、+1 智慧、+3 神识
        public const float IntelligenceEnergyPerPoint = 10f;
        public const int IntelligenceSpiritPerPoint = 10;
        public const int IntelligenceWisdomPerPoint = 1;
        public const int IntelligencePerceptionPerPoint = 3;
        public const float IntelligenceLuckPerPoint = 0.2f;
        // 五行共同：+10 对应亲和（雷达图口径）
        public const int WuxingPerPoint = 10;
        // 五行共同：本行攻+3、防+0.5、破防+2；金另加暴击/暴伤。
        public const float MetalAttackPerPoint = 0f;
        public const float MetalElementDamagePerPoint = 3f;
        public const float MetalElementDefensePerPoint = 0.5f;
        public const float MetalPenetrationPerPoint = 2f;
        // 组件展示用百分数：0.0008 比例 = 0.08%。
        public const float MetalCritRatePerPoint = 0.08f;
        public const float MetalCritDamagePerPoint = 2f;
        // 当前口径木行不加通用气血与每秒回血（回血改由体质派生）。
        public const float WoodHealthPerPoint = 0f;
        public const float WoodElementDamagePerPoint = 3f;
        public const float WoodElementDefensePerPoint = 0.5f;
        public const float WoodPenetrationPerPoint = 2f;
        public const float WoodRegenPerPoint = 0f;
        public const float WoodPoisonPerPoint = 0.1f;
        public const float WoodHealBonusPerPoint = 0.2f;
        // 水：当前不加通用内力；本行攻/防/破防与其余四行同值。
        public const float WaterEnergyPerPoint = 0f;
        public const float WaterElementDamagePerPoint = 3f;
        public const float WaterElementDefensePerPoint = 0.5f;
        public const float WaterPenetrationPerPoint = 2f;
        public const float WaterFreezePerPoint = 0.1f;
        public const float WaterSlowPerPoint = 0.2f;
        public const float SlowCapPercent = 70f;
        // 火：当前不加攻速/移速；本行攻/防/破防与其余四行同值。
        public const float FireAttackSpeedPerPoint = 0f;
        public const float FireElementDamagePerPoint = 3f;
        public const float FireElementDefensePerPoint = 0.5f;
        public const float FireRapidPerPoint = 0.1f;
        public const float RapidAttackSpeedMultiplier = 3f;
        public const float FirePenetrationPerPoint = 2f;
        public const float FireMoveSpeedPerPoint = 0f;
        // 土：当前不加通用防御；本行攻/防/破防与其余四行同值。
        public const float EarthDefensePerPoint = 0f;
        public const float EarthElementDamagePerPoint = 3f;
        public const float EarthElementDefensePerPoint = 0.5f;
        public const float EarthPenetrationPerPoint = 2f;
        public const float EarthReflectPerPoint = 0.1f;
        public const float ReflectDamageFactor = 0.10f;

        private AttributeAllocation _alloc;

        // ── 服务端权威画像（CharacterAttributeRefresh 下行）──────────────────
        //
        // 三行的权威出处是服务端：属性表 *_attack / *_resistance / *_penetration 三组列、
        // 物品模板表里的装备数值、以及五行属性值兜底，客户端都读不到。
        // 本地那套"加点 + 装备硬编码表"只是**镜像**，画像没到时用它兜底，
        // 一旦画像到达就以它为准——运营改了配表也不会出现面板一套、结算一套。
        private bool _hasAuthoritativeProfile;
        private WuxingRows _authElementAttack;
        private WuxingRows _authElementDefense;
        private WuxingRows _authElementPenetration;
        private float _authAttack;
        private float _authDefense;

        // 服务端派生的展示/战斗量。只有收到画像后才启用，避免旧本地公式继续覆盖权威值。
        private float _authAttackSpeed;
        private float _authHitRate;
        private float _authCritRate;
        private float _authCritDamage;
        private float _authDodgeRate;
        private float _authHealthRegen;
        private float _authLuck;
        private WuxingRows _authAffinity;

        /// <summary>是否已收到服务端权威画像（false 时三行与攻防按本地镜像算）。</summary>
        public bool HasAuthoritativeProfile => _hasAuthoritativeProfile;

        /// <summary>
        /// 宠物反哺的归因量（服务端 <c>PetAssistCore.ApplyToOwnerStats</c> 的 FromPets* 四项）。
        /// <para>按字段名赋值而不是走一长串位置参数：八个整数里换错两位不报错，
        /// 只会让"宠物给的生命"显示在攻击那一栏。</para>
        /// </summary>
        public struct PetBonusInfo
        {
            /// <summary>宠物贡献的攻击。</summary>
            public int Attack;

            /// <summary>宠物贡献的生命上限。</summary>
            public int Health;

            /// <summary>宠物贡献的防御。</summary>
            public int Defense;

            /// <summary>宠物贡献的命中。</summary>
            public int Hit;

            /// <summary>宠物替主人承受会心的概率（bps）。</summary>
            public int CritTankChanceBps;

            /// <summary>参与反哺的宠物只数。</summary>
            public int Contributors;

            /// <summary>名册总只数。</summary>
            public int RosterCount;

            /// <summary>问题描述；空 = 正常。</summary>
            public string Issues;
        }

        // 宠物栏与权威画像是**分开**的一份账：服务端的 Attack/Defense 没有含宠物（宠物还没进
        // CombatProfile 那条权威结算），所以这里绝不做 PetAttack + _authAttack 的合并显示——
        // 合并了就是"面板说宠物加了 1060 攻，打怪一点没变"。面板要把它作为独立一行念出来。
        private bool _hasPetBonus;
        private PetBonusInfo _petBonus;

        /// <summary>是否已收到宠物反哺数据（false 时宠物栏显示占位而不是 0，0 会被读成"没有出战宠"）。</summary>
        public bool HasPetBonus => _hasPetBonus;

        /// <summary>宠物反哺归因量（未到达时各项为默认值，用 <see cref="HasPetBonus"/> 区分）。</summary>
        public PetBonusInfo PetBonus => _petBonus;

        /// <summary>写入宠物反哺数据（由权威画像那条下行一起带过来）。</summary>
        public void ApplyPetBonus(in PetBonusInfo info)
        {
            _petBonus = info;
            _hasPetBonus = true;
            AttributesChanged?.Invoke();
        }

        /// <summary>
        /// 写入服务端权威画像。浮点三行按四舍五入落成整数行（面板与本地口径都是整数）。
        /// <para>
        /// 生命/内力上限与当前血也一并落地：等级每级自带成长（服务端 <c>AttributeDerivation</c> 的
        /// 每级 +45 血 / +12 内 / +3.5 攻 / +2.2 防），只在客户端按加点派生会让"升级了但没变强"。
        /// </para>
        /// </summary>
        public void ApplyAuthoritativeProfile(
            in WuxingRows elementAttack, in WuxingRows elementDefense, in WuxingRows elementPenetration,
            float attackPower, float defense,
            float maxHealth = 0f, float maxEnergy = 0f, float currentHealth = -1f,
            float whiteAttack = 0f, float whiteDefense = 0f, float whiteMaxHealth = 0f, float whiteMaxEnergy = 0f,
            float currentEnergy = -1f,
            float attackSpeed = 0f, float hitRate = 0f, float critRate = 0f, float critDamage = 0f,
            float dodgeRate = 0f, float healthRegen = 0f, float luck = 0f,
            in WuxingRows affinity = default)
        {
            _authElementAttack = elementAttack;
            _authElementDefense = elementDefense;
            _authElementPenetration = elementPenetration;
            _authAffinity = affinity;
            _authAttack = attackPower;
            _authDefense = defense;
            if (maxHealth > 0f) _authMaxHealth = maxHealth;
            if (maxEnergy > 0f) _authMaxEnergy = maxEnergy;
            if (currentHealth >= 0f)
                CurrentHealth = Mathf.Min(currentHealth, MaxHealth);
            // 当前内力只在**本组件收到的第一份画像**（进场/重建角色后的那份）落地：
            // 服务端每个刷新点都按满池下发，之后再照着覆盖会把战斗中的实时消耗抹掉；
            // 而首份画像不落地则会让蓝条停在本进程里的本地初值 + 加载期间的自动回复
            // （每 10/s 涨，加载越久越高的"固定值"，就是重新进游戏看到的那条）。
            if (currentEnergy >= 0f && !_hasAuthoritativeProfile)
                CurrentEnergy = Mathf.Min(currentEnergy, MaxEnergy);
            // 白板属性（等级成长 + 出生资质，不含加点/装备）：面板在总值后用括号标注。
            if (whiteAttack > 0f) WhiteAttack = whiteAttack;
            if (whiteDefense > 0f) WhiteDefense = whiteDefense;
            if (whiteMaxHealth > 0f) WhiteMaxHealth = whiteMaxHealth;
            if (whiteMaxEnergy > 0f) WhiteMaxEnergy = whiteMaxEnergy;

            // 这些派生量都有正数下限。旧服务端/旧协议缺字段时会反序列化成 0，
            // 不能把它当成“权威值就是 0”并清掉面板；请求失败根本不会进入本方法。
            if (attackSpeed > 0f) _authAttackSpeed = attackSpeed;
            if (hitRate > 0f) _authHitRate = hitRate;
            if (critRate > 0f) _authCritRate = critRate;
            if (critDamage > 0f) _authCritDamage = critDamage;
            if (dodgeRate > 0f) _authDodgeRate = dodgeRate;
            if (healthRegen > 0f) _authHealthRegen = healthRegen;
            if (luck > 0f) _authLuck = luck;

            _hasAuthoritativeProfile = true;

            AttributesChanged?.Invoke();
        }

        /// <summary>白板攻击力（服务端下发；0 = 未收到）。</summary>
        public float WhiteAttack { get; private set; }
        /// <summary>白板防御力（服务端下发；0 = 未收到）。</summary>
        public float WhiteDefense { get; private set; }
        /// <summary>白板气血上限（服务端下发；0 = 未收到）。</summary>
        public float WhiteMaxHealth { get; private set; }
        /// <summary>白板内力上限（服务端下发；0 = 未收到）。</summary>
        public float WhiteMaxEnergy { get; private set; }

        /// <summary>
        /// 本地结算一笔修为消耗（研习武学会按当前经验两成扣修为）：经验余量按服务端口径下调。
        /// <para>
        /// 权威画像的写入是"同级只接受上涨"（防止乱序旧包让界面回跳），所以扣减必须先在这里落地，
        /// 否则下一次画像（更小的经验值）会被那条守卫挡掉，顶部修为会一直停在扣费前的读数。
        /// </para>
        /// </summary>
        public void ApplyExperienceSpent(long amount)
        {
            if (amount <= 0) return;
            Exp = Math.Max(0L, Exp - amount);
            AttributesChanged?.Invoke();
        }

        /// <summary>
        /// 写入服务端权威成长轴（等级 / 当前等级内经验 / 升级所需经验）。
        /// <para>
        /// GM 加经验、任务或杀怪升级后，服务端只推 <c>CharacterAttributeRefresh</c>，不再重发进场包；
        /// 此前这里只落攻防，HUD 的等级徽章与底部修为条会一直停在进场值（表现为"GM 加了经验但界面没反应"）。
        /// </para>
        /// </summary>
        /// <returns>是否发生了<b>升级</b>（首次收到画像不算，避免进场时误报升级）。</returns>
        public bool ApplyAuthoritativeGrowth(int level, long experience, long expToNext)
        {
            if (level <= 0)
                level = Level;
            if (experience < 0)
                experience = Exp;

            bool levelUp = _hasGrowthSnapshot && level > Level;
            bool changed = false;

            // 等级只增不减；同级只接受"涨经验"。
            // 旧包（GM 升级后 DS 的 1Hz 快照还没跟上、或请求早于升级）带着更低的进度，
            // 无脑覆盖会让界面回跳、并让升级提示反复触发。
            if (level > Level)
            {
                Level = level;
                Exp = experience;
                changed = true;
            }
            else if (level == Level && experience > Exp)
            {
                Exp = experience;
                changed = true;
            }

            // 升级所需经验只在"不落后于当前等级"的包上采纳，旧包的当级需求属于旧等级。
            if (level >= Level && expToNext > 0 && expToNext != ExpToNext)
            {
                ExpToNext = expToNext;
                changed = true;
            }

            _hasGrowthSnapshot = true;

            if (changed)
                AttributesChanged?.Invoke();

            return levelUp;
        }

        /// <summary>
        /// 攻击力显示口径：有权威画像时用服务端那份通用攻（已含装备与加点），
        /// 否则退回本地"物攻 + 法攻"。两者不能相加——服务端的 AttackPower 已经涵盖了加点攻击。
        /// </summary>
        public float AttackForDisplay => _hasAuthoritativeProfile ? _authAttack : PhysicalAttack + MagicAttack;

        /// <summary>防御力显示口径，同 <see cref="AttackForDisplay"/>。</summary>
        public float DefenseForDisplay => _hasAuthoritativeProfile ? _authDefense : PhysicalDefense + MagicDefense;

        public AttributeAllocation Allocation => _alloc;
        public int AllocationPointsTotal => Level * AllocationPointsPerLevel;
        public int AllocationPointsAvailable => AllocationPointsTotal - _alloc.Spent;

        // ── 派生战斗属性（当前仅由加点产生；服务端接入伤害公式前的单一读取口径） ──

        /// <summary>暴击率 %（权威画像为比例制；未收到时退回旧本地镜像）。</summary>
        public float CritRatePercent => _authCritRate > 0f
            ? _authCritRate * 100f
            : _alloc.Metal * MetalCritRatePerPoint;
        /// <summary>暴击伤害倍率（1.5 = 150%）；面板自行换算成超出基础倍率的百分比。</summary>
        public float CritDamageMultiplier => _authCritDamage > 0f ? _authCritDamage : 1.5f + _alloc.Metal * MetalCritDamagePerPoint / 100f;
        /// <summary>暴击伤害加成 %（相对 150% 基础倍率）。</summary>
        public float CritDamageBonusPercent => _authCritDamage > 0f
            ? (_authCritDamage - 1.5f) * 100f
            : _alloc.Metal * MetalCritDamagePerPoint;
        /// <summary>命中率 %（权威值；未收到时不编造）。</summary>
        public float HitRatePercent => _authHitRate > 0f ? _authHitRate * 100f : 0f;
        /// <summary>闪避率 %（权威值；未收到时不编造）。</summary>
        public float DodgeRatePercent => _authDodgeRate > 0f ? _authDodgeRate * 100f : 0f;
        /// <summary>每秒回血（权威画像；未收到时退回旧本地镜像）。</summary>
        public float HpRegenPerSecond => _authHealthRegen > 0f
            ? _authHealthRegen
            : _alloc.Wood * WoodRegenPerPoint;
        /// <summary>毒素伤害几率 %（木）。</summary>
        public float PoisonChancePercent => _alloc.Wood * WoodPoisonPerPoint;
        /// <summary>恢复技能回复率加成 %（木）。</summary>
        public float HealEffectBonusPercent => _alloc.Wood * WoodHealBonusPerPoint;
        /// <summary>冰冻几率 %（水）。</summary>
        public float FreezeChancePercent => _alloc.Water * WaterFreezePerPoint;
        /// <summary>移动速度减缓 %（水，命中后生效，上限 <see cref="SlowCapPercent"/>%）。</summary>
        public float MoveSlowPercent => System.Math.Min(SlowCapPercent, _alloc.Water * WaterSlowPerPoint);
        /// <summary>攻击速度（次/秒）。权威画像到达后使用服务端总值；旧本地值仅作降级。</summary>
        public float AttackSpeed => _authAttackSpeed > 0f
            ? _authAttackSpeed
            : 1f + _alloc.Fire * FireAttackSpeedPerPoint;
        /// <summary>攻击速度加成（相对 1 次/秒，供旧面板调用）。</summary>
        public float AttackSpeedBonus => AttackSpeed - 1f;
        /// <summary>极速攻击几率 %（火；触发时攻速 ×<see cref="RapidAttackSpeedMultiplier"/>）。</summary>
        public float RapidAttackChancePercent => _alloc.Fire * FireRapidPerPoint;
        /// <summary>反伤几率 %（土；触发时反弹目标实际伤害的 <see cref="ReflectDamageFactor"/>）。</summary>
        public float ReflectChancePercent => _alloc.Earth * EarthReflectPerPoint;
        /// <summary>移动速度加成 = 敏捷×3 + 火×5。</summary>
        public float MoveSpeedBonus => _alloc.Agility * AgilityMoveSpeedPerPoint + _alloc.Fire * FireMoveSpeedPerPoint;

        /// <summary>精神（智力×10）。</summary>
        public int Spirit => _alloc.Intelligence * IntelligenceSpiritPerPoint;
        /// <summary>
        /// 智慧 / 悟性 = 出生资质 + 智力加点。
        /// <para>
        /// 必须含 <see cref="Horizon.Game.Message.Network.AttributeBaseline.Intelligence"/>：
        /// 服务端 <c>AttributeDerivation.DerivedBonuses.Wisdom</c> 吃的是 <c>TotalAllocation</c>（资质 + 加点），
        /// 客户端此前只算加点，新角色（一点未加）会显示 0，与服务端口径不一致。
        /// </para>
        /// </summary>
        public int Wisdom => Horizon.Game.Message.Network.AttributeBaseline.Intelligence
                             + _alloc.Intelligence * IntelligenceWisdomPerPoint;
        /// <summary>神识（智力×3）。</summary>
        public int Perception => _alloc.Intelligence * IntelligencePerceptionPerPoint;
        /// <summary>幸运值（权威画像优先；未收到时保留旧本地镜像）。</summary>
        public float Luck => _authLuck > 0f
            ? _authLuck
            : _alloc.Intelligence * IntelligenceLuckPerPoint;

        // 三行的合并口径与服务端 ElementalDamageResolver / CombatProfile 逐字对齐：
        // 攻击力=各来源求和；防御力与破防值="已高者计"，不是相加。
        // 写成相加会让"同时有加点土防和土防具"的角色面板显示 70、服务端只认 50，
        // 这类面板与结算不一致是最难查的缺陷，改任何一行都要同时看两端。

        // 五行属性值（亲和）→ 三行兜底。与服务端
        // Horizon.Game.Core.Combat.AttributeDerivation.DeriveAffinityFallback 是同一规则的两份实现：
        // 每 10 点亲和算 1 个等效加点（即 WuxingPerPoint），按各自每点换算折成三行后取半额，
        // 最后与"加点+装备"聚出的那一行<b>取较高者</b>。
        // 取较高而不是相加是关键：加点已经全额进过三行，再加一遍半额亲和等于凭空多付五成伤害。
        public const float AffinityPerEquivalentPoint = 10f;
        public const float AffinityFallbackRatio = 0.5f;

        /// <summary>某行的兜底值：该五行属性值 ÷10 个等效点 × 每点换算 × 50%（向下取整）。</summary>
        private float AffinityFallbackRow(WuxingElement element, float perPoint)
            => GetWuxingAffinity(element) * (AffinityFallbackRatio / AffinityPerEquivalentPoint) * perPoint;

        /// <summary>该行的每点攻击换算（与上面 GetElementDamage 用的同一组常数）。</summary>
        private static float ElementAttackPerPointOf(WuxingElement element) => element switch
        {
            WuxingElement.Metal => MetalElementDamagePerPoint,
            WuxingElement.Wood => WoodElementDamagePerPoint,
            WuxingElement.Water => WaterElementDamagePerPoint,
            WuxingElement.Fire => FireElementDamagePerPoint,
            WuxingElement.Earth => EarthElementDamagePerPoint,
            _ => 0,
        };

        /// <summary>该行的每点防御换算（火系规格未给，兜底同样不给）。</summary>
        private static float ElementDefensePerPointOf(WuxingElement element) => element switch
        {
            WuxingElement.Metal => MetalElementDefensePerPoint,
            WuxingElement.Wood => WoodElementDefensePerPoint,
            WuxingElement.Water => WaterElementDefensePerPoint,
            WuxingElement.Fire => FireElementDefensePerPoint,
            WuxingElement.Earth => EarthElementDefensePerPoint,
            _ => 0,
        };

        /// <summary>该行的每点破防换算（五行各 2）。</summary>
        private static float ElementPenetrationPerPointOf(WuxingElement element) => element switch
        {
            WuxingElement.Metal => MetalPenetrationPerPoint,
            WuxingElement.Wood => WoodPenetrationPerPoint,
            WuxingElement.Water => WaterPenetrationPerPoint,
            WuxingElement.Fire => FirePenetrationPerPoint,
            WuxingElement.Earth => EarthPenetrationPerPoint,
            _ => 0,
        };

        /// <summary>
        /// 属性伤害（加点本行 + 装备该行五行攻击，攻击侧求和；再与五行属性值兜底行取较高）。
        /// </summary>
        public float GetElementDamage(WuxingElement element)
        {
            if (_hasAuthoritativeProfile) return _authElementAttack.Of(element);

            float fromSources = element switch
            {
                WuxingElement.Metal => _alloc.Metal * MetalElementDamagePerPoint,
                WuxingElement.Wood => _alloc.Wood * WoodElementDamagePerPoint,
                WuxingElement.Water => _alloc.Water * WaterElementDamagePerPoint,
                WuxingElement.Fire => _alloc.Fire * FireElementDamagePerPoint,
                WuxingElement.Earth => _alloc.Earth * EarthElementDamagePerPoint,
                _ => 0,
            } + _equipElementAttack.Of(element);

            return System.Math.Max(fromSources, AffinityFallbackRow(element, ElementAttackPerPointOf(element)));
        }

        /// <summary>
        /// 五行防御（加点金/木/水/土各 5/点，火系规格未给；与装备该行防御、五行属性值兜底行取最高者）。
        /// </summary>
        public float GetElementDefense(WuxingElement element)
        {
            if (_hasAuthoritativeProfile) return _authElementDefense.Of(element);

            float fromAllocation = element switch
            {
                WuxingElement.Metal => _alloc.Metal * MetalElementDefensePerPoint,
                WuxingElement.Wood => _alloc.Wood * WoodElementDefensePerPoint,
                WuxingElement.Water => _alloc.Water * WaterElementDefensePerPoint,
                WuxingElement.Fire => _alloc.Fire * FireElementDefensePerPoint,
                WuxingElement.Earth => _alloc.Earth * EarthElementDefensePerPoint,
                _ => 0,
            };
            return System.Math.Max(
                System.Math.Max(fromAllocation, _equipElementDefense.Of(element)),
                AffinityFallbackRow(element, ElementDefensePerPointOf(element)));
        }

        /// <summary>
        /// 破防（按攻方五行：金破木、木破土、水破火、火破金、土破水，各 30/点；
        /// 与装备该行破防、五行属性值兜底行取最高者）。
        /// </summary>
        public float GetPenetration(WuxingElement attacker)
        {
            if (_hasAuthoritativeProfile) return _authElementPenetration.Of(attacker);

            float fromAllocation = attacker switch
            {
                WuxingElement.Metal => _alloc.Metal * MetalPenetrationPerPoint,
                WuxingElement.Wood => _alloc.Wood * WoodPenetrationPerPoint,
                WuxingElement.Water => _alloc.Water * WaterPenetrationPerPoint,
                WuxingElement.Fire => _alloc.Fire * FirePenetrationPerPoint,
                WuxingElement.Earth => _alloc.Earth * EarthPenetrationPerPoint,
                _ => 0,
            };
            return System.Math.Max(
                System.Math.Max(fromAllocation, _equipElementPenetration.Of(attacker)),
                AffinityFallbackRow(attacker, ElementPenetrationPerPointOf(attacker)));
        }

        /// <summary>
        /// 回填服务端权威分配；非法（负点/超池）按空分配处理。
        /// 这是本组件唯一的加点写入口——单点增减由服务端校验与提交，客户端不自行算点。
        /// </summary>
        /// <param name="authoritativePool">
        /// 服务端下发的点池上限（0 = 未知，退回按当前等级推导）。
        /// 升级与加点回执分属两条下行时等级可能尚未落地，只按 <see cref="AllocationPointsTotal"/> 校验
        /// 会把合法分配误判成超池并整档清零（表现为"升级后点数/分配全没了"）。
        /// </param>
        public void ApplyAllocation(in AttributeAllocation alloc, int authoritativePool = 0)
        {
            var safe = alloc;
            safe.Strength = Mathf.Max(0, safe.Strength);
            safe.Agility = Mathf.Max(0, safe.Agility);
            safe.Health = Mathf.Max(0, safe.Health);
            safe.Intelligence = Mathf.Max(0, safe.Intelligence);
            safe.Metal = Mathf.Max(0, safe.Metal);
            safe.Wood = Mathf.Max(0, safe.Wood);
            safe.Water = Mathf.Max(0, safe.Water);
            safe.Fire = Mathf.Max(0, safe.Fire);
            safe.Earth = Mathf.Max(0, safe.Earth);
            // 超池时**保留当前分配**而不是整档清零：等级与加点分属两条下行，
            // 上一条旧快照（或旧服务器的点池为 0）会把合法加点误判成非法，
            // 清零后玩家看到的可用点会"退回加点前"（本次修复的 bug）。
            if (safe.Spent > Mathf.Max(AllocationPointsTotal, authoritativePool))
            {
                Debug.LogWarning($"[CharacterAttributes] 分配超池被丢弃（保持当前）：已用 {safe.Spent} / 点池 {Mathf.Max(AllocationPointsTotal, authoritativePool)}");
                return;
            }

            _alloc = safe;
            ClampVitalsToMax();
            AttributesChanged?.Invoke();
        }

        private void ClampVitalsToMax()
        {
            CurrentHealth = Mathf.Min(CurrentHealth, MaxHealth);
            CurrentEnergy = Mathf.Min(CurrentEnergy, MaxEnergy);
        }

        #endregion

        /// <summary>
        /// 获取指定五行属性的亲和度
        /// </summary>
        public int GetWuxingAffinity(WuxingElement element)
        {
            return element switch
            {
                WuxingElement.Metal => MetalAffinity,
                WuxingElement.Wood => WoodAffinity,
                WuxingElement.Water => WaterAffinity,
                WuxingElement.Fire => FireAffinity,
                WuxingElement.Earth => EarthAffinity,
                _ => 0
            };
        }

        /// <summary>
        /// 增加五行亲和度
        /// </summary>
        public void AddWuxingAffinity(WuxingElement element, int amount)
        {
            switch (element)
            {
                case WuxingElement.Metal:
                    MetalAffinity = Mathf.Clamp(MetalAffinity + amount, 0, 10000);
                    break;
                case WuxingElement.Wood:
                    WoodAffinity = Mathf.Clamp(WoodAffinity + amount, 0, 10000);
                    break;
                case WuxingElement.Water:
                    WaterAffinity = Mathf.Clamp(WaterAffinity + amount, 0, 10000);
                    break;
                case WuxingElement.Fire:
                    FireAffinity = Mathf.Clamp(FireAffinity + amount, 0, 10000);
                    break;
                case WuxingElement.Earth:
                    EarthAffinity = Mathf.Clamp(EarthAffinity + amount, 0, 10000);
                    break;
            }
        }

        /// <summary>
        /// 消耗能量
        /// </summary>
        public bool ConsumeEnergy(float amount)
        {
            if (CurrentEnergy >= amount)
            {
                CurrentEnergy -= amount;
                return true;
            }
            return false;
        }

        /// <summary>
        /// 消耗体力
        /// </summary>
        public bool ConsumeStamina(float amount)
        {
            if (CurrentStamina >= amount)
            {
                CurrentStamina -= amount;
                return true;
            }
            return false;
        }

        /// <summary>
        /// 造成伤害
        /// </summary>
        public void TakeDamage(float damage)
        {
            CurrentHealth = Mathf.Max(0, CurrentHealth - damage);
            
            if (CurrentHealth <= 0)
            {
                OnDeath();
            }
        }

        /// <summary>
        /// 治疗
        /// </summary>
        public void Heal(float amount)
        {
            CurrentHealth = Mathf.Min(MaxHealth, CurrentHealth + amount);
        }

        private void OnDeath()
        {
            Debug.Log("角色死亡");
        }

        public override void OnUpdate()
        {
            float deltaTime = Time.DeltaTime;

            // 能量恢复
            if (CurrentEnergy < MaxEnergy)
            {
                CurrentEnergy = Mathf.Min(MaxEnergy, CurrentEnergy + EnergyRecoveryRate * deltaTime);
            }

            // 体力恢复
            if (CurrentStamina < MaxStamina)
            {
                CurrentStamina = Mathf.Min(MaxStamina, CurrentStamina + StaminaRecoveryRate * deltaTime);
            }
        }
    }
}
