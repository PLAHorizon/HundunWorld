using System;
using System.Threading.Tasks;
using Horizon.Game.Message.Combat;
using Horizon.Orleans.Interface;
using Orleans;

namespace Horizon.Game.Core.Sim.Server;

/// <summary>
/// 单个角色进入 DS 权威战斗结算的数值快照（由业务层 <c>CharacterGrain</c> 提供）。
/// <para>
/// 为什么需要它：<see cref="DsWorldSession"/> 此前的攻方数值只有一份**全局常量**
/// （<see cref="DsWorldSessionOptions.PlayerAttackPower"/>，默认 10），所有角色打怪都是同一个数；
/// 于是"面板攻上万、每刀个位数"，技能伤害也与角色攻击力无关。
/// </para>
/// <para>
/// 语义约定（与测试夹具一致）：
/// <list type="bullet">
///   <item><c>MaxHp &lt;= 0</c> / <c>Level &lt;= 0</c> / <c>Exp &lt; 0</c> = 未提供，保留 DS 现有值；</item>
///   <item><c>AttackRange &lt;= 0</c> / <c>FacingCosThreshold &lt;= 0</c> = 沿用会话默认（不得被清零）；</item>
///   <item><c>AttackPower &lt;= 0</c> 在结算时回退会话默认（0 攻会让玩家彻底打不动怪）。</item>
/// </list>
/// </para>
/// </summary>
public struct DsCharacterStats
{
    /// <summary>生命上限（&lt;=0 = 不覆盖）。</summary>
    public int MaxHp;

    /// <summary>当前生命（&lt;=0 = 不覆盖；0 血的角色由复活流程处理，不用这里播种）。</summary>
    public int CurrentHp;

    /// <summary>等级（&lt;=0 = 保留现有值）。</summary>
    public int Level;

    /// <summary>累计修为经验（&lt;0 = 不覆盖）。</summary>
    public long Exp;

    /// <summary>通用攻击力（伤害 = 攻击力 × 系数）。</summary>
    public float AttackPower;

    /// <summary>通用防御力。</summary>
    public float Defense;

    /// <summary>暴击率 [0,1]。</summary>
    public float CritRate;

    /// <summary>暴击伤害倍率（1.5 = 150%）；&lt;=0 时由战斗内核取默认 1.5。</summary>
    public float CritDamageMultiplier;

    /// <summary>闪避率 [0,1]。</summary>
    public float DodgeRate;

    /// <summary>自身命行（0 = 无属性，1..5 = 金木水火土）。</summary>
    public int Element;

    /// <summary>五行攻击（权威聚合值；全零时保持旧战斗公式）。</summary>
    public ElementStatVector ElementAttack;

    /// <summary>五行防御（权威聚合值，不含通用防御）。</summary>
    public ElementStatVector ElementDefense;

    /// <summary>五行破防（克制关系决定抵免哪一行防御）。</summary>
    public ElementStatVector ElementPenetration;

    /// <summary>防御减伤曲线常数；&lt;=0 时沿用战斗内核默认 100。</summary>
    public float DefenseCurveConstant;

    /// <summary>普攻距离（米；&lt;=0 = 沿用会话默认）。</summary>
    public float AttackRange;

    /// <summary>正面扇区余弦阈值（&lt;=0 = 沿用会话默认）。</summary>
    public float FacingCosThreshold;
}

/// <summary>
/// 逐玩家权威战斗属性的来源（生产装配为 <see cref="OrleansCharacterStatsSource"/>；
/// 测试可注入假来源）。取不到时返回 <c>null</c>，DS 保留会话默认，绝不编造数值。
/// </summary>
public interface IDsCharacterStatsSource
{
    /// <summary>按角色 ID 取战斗属性；<c>null</c> = 查不到/不可用。</summary>
    Task<DsCharacterStats?> TryGetStatsAsync(ulong characterId);
}

/// <summary>
/// 从 Orleans <c>CharacterGrain</c> 拉角色战斗属性，映射为 <see cref="DsCharacterStats"/>。
/// <para>
/// DS 是怪物侧的伤害权威，但它不持角色表：角色攻击力/防御/生命上限的唯一出处是
/// <c>CharacterGrain.GetCombatAttributesAsync()</c>（与 CombatGrain 算伤害读的是同一格）。
/// 拉取失败一律上抛给调用方（<see cref="DsWorldSession.RequestCharacterStatsAsync"/> 负责吞掉并计数），
/// 不在这里伪造一份默认值——那会让"没接线"和"角色真没属性"看起来一模一样。
/// </para>
/// </summary>
public sealed class OrleansCharacterStatsSource : IDsCharacterStatsSource
{
    private readonly IClusterClient _clusterClient;

    public OrleansCharacterStatsSource(IClusterClient clusterClient)
    {
        _clusterClient = clusterClient ?? throw new ArgumentNullException(nameof(clusterClient));
    }

    /// <inheritdoc />
    public async Task<DsCharacterStats?> TryGetStatsAsync(ulong characterId)
    {
        if (characterId == 0UL) return null;

        var grain = _clusterClient.GetGrain<ICharacterGrain>((long)characterId);
        var attrs = await grain.GetCombatAttributesAsync();
        if (attrs is null) return null;

        return new DsCharacterStats
        {
            Level = attrs.Level,
            Exp = attrs.Experience,
            MaxHp = (int)MathF.Round(attrs.MaxHealth),
            CurrentHp = (int)MathF.Round(attrs.CurrentHealth),
            AttackPower = attrs.AttackPower,
            Defense = attrs.Defense,
            CritRate = attrs.CritRate,
            CritDamageMultiplier = attrs.CritDamageMultiplier,
            DodgeRate = attrs.DodgeRate,
            Element = attrs.Element,
            ElementAttack = attrs.ElementAttack,
            ElementDefense = attrs.ElementDefense,
            ElementPenetration = attrs.ElementPenetration,
            DefenseCurveConstant = attrs.DefenseCurveConstant,
            // 射程/扇区不是角色表的东西：传 0 让 DS 沿用会话默认。
            AttackRange = 0f,
            FacingCosThreshold = 0f,
        };
    }
}
