using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Horizon.SkillCli;

/// <summary>
/// 技能草稿：编辑器与 CLI 之间唯一的交换格式，也是
/// <c>Game_HunduShijie_SkillTemplate</c> 一行的可读视图。
/// <para>
/// 字段名是协议：C# 属性用 PascalCase，序列化时统一走 CamelCase，编辑器按
/// <c>skillId/name/skillType/.../damageMultiplier</c> 这些 camelCase 名字反序列化。
/// 缺失字段按默认值处理（容错），坏字段由 <c>validate</c> 点名，解析本身不抛异常给上层。
/// </para>
/// </summary>
public sealed class SkillDraft
{
    /// <summary>技能ID（对应 <c>skill_id</c> 主键）。</summary>
    public int SkillId { get; set; }

    /// <summary>技能名称（对应 <c>skill_name</c>）。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>技能描述。</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>技能类型 0-主动攻击 1-主动辅助 2-被动增益 3-心法 4-轻功 5-内功 6-绝学。</summary>
    public int SkillType { get; set; }

    /// <summary>技能流派 0-外功 1-内功 2-医术 3-毒术 4-音律 5-机关。</summary>
    public int SkillSchool { get; set; }

    /// <summary>所属门派ID（0表示通用）。</summary>
    public int SectId { get; set; }

    /// <summary>职业限制（逗号分隔的职业ID）。</summary>
    public string ProfessionLimit { get; set; } = string.Empty;

    /// <summary>最大等级。</summary>
    public int MaxLevel { get; set; }

    /// <summary>学习等级需求。</summary>
    public int LearnLevelRequire { get; set; }

    /// <summary>学习境界需求。</summary>
    public int LearnRealmRequire { get; set; }

    /// <summary>前置技能ID。</summary>
    public int? PreSkillId { get; set; }

    /// <summary>前置技能等级。</summary>
    public int? PreSkillLevel { get; set; }

    /// <summary>学习消耗（JSON格式，包含货币、物品等）。</summary>
    public string LearnCost { get; set; } = string.Empty;

    /// <summary>悟性需求。</summary>
    public int ComprehensionRequire { get; set; }

    /// <summary>内力消耗公式。</summary>
    public string EnergyCostFormula { get; set; } = string.Empty;

    /// <summary>冷却时间公式（毫秒）。</summary>
    public string CooldownFormula { get; set; } = string.Empty;

    /// <summary>施法时间公式（毫秒）。</summary>
    public string CastTimeFormula { get; set; } = string.Empty;

    /// <summary>攻击范围。</summary>
    public float AttackRange { get; set; }

    /// <summary>目标类型 0-自己 1-单体敌人 2-群体敌人 3-单体友方 4-群体友方 5-地面。</summary>
    public int TargetType { get; set; }

    /// <summary>效果范围（AOE技能）。</summary>
    public float EffectRange { get; set; }

    /// <summary>最大目标数。</summary>
    public int MaxTargets { get; set; }

    /// <summary>技能效果（JSON格式）。</summary>
    public string SkillEffects { get; set; } = string.Empty;

    /// <summary>升级效果（JSON格式）。</summary>
    public string LevelEffects { get; set; } = string.Empty;

    /// <summary>连招技能ID（逗号分隔）。</summary>
    public string ComboSkillIds { get; set; } = string.Empty;

    /// <summary>是否可自创。</summary>
    public bool CanCreate { get; set; }

    /// <summary>是否可进阶。</summary>
    public bool CanAdvance { get; set; }

    /// <summary>进阶技能ID。</summary>
    public int? AdvanceSkillId { get; set; }

    /// <summary>图标路径。</summary>
    public string IconPath { get; set; } = string.Empty;

    /// <summary>特效ID。</summary>
    public int EffectId { get; set; }

    /// <summary>音效ID。</summary>
    public int SoundId { get; set; }

    /// <summary>技能五行（0=无属性，1金2木3水4火5土）。</summary>
    public int WuxingElement { get; set; }

    /// <summary>技能附加五行攻击力（求和侧）。</summary>
    public int SkillAttack { get; set; }

    /// <summary>技能附加五行破防（取高侧）。</summary>
    public int SkillPenetration { get; set; }

    /// <summary>技能阶位 1白 2黄 3玄 4地 5天 6道 7混沌。</summary>
    public int SkillGrade { get; set; }

    /// <summary>阶内境界序号 1初 2中 3极。</summary>
    public int GradeStage { get; set; }

    /// <summary>技系标识：五行_阶，同阶三式同属一个技系。</summary>
    public string SeriesId { get; set; } = string.Empty;

    /// <summary>技能伤害倍率（权威结算乘算项）。</summary>
    public double DamageMultiplier { get; set; } = 1.0;

    /// <summary>
    /// 草稿序列化选项：camelCase、大小写不敏感、数字容忍字符串、中文原样、紧凑。
    /// ToJson/FromJson 共用同一份，编辑器与 CLI 两侧约定完全一致。
    /// </summary>
    public static JsonSerializerOptions JsonOptions { get; } = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        WriteIndented = false,
        // 中文原样输出：这段 JSON 只被解析，不会被拼进 HTML，转成 \uXXXX 只是让日志没法读。
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>转完整、紧凑的 camelCase JSON（编辑器落盘 / 存 Redis / get 的 draftJson 都用它）。</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>
    /// 从 JSON 解析；语法错或为空时返回 null 并给出中文错误。
    /// 缺失字段按属性默认值填充（容错），不在此处做业务校验。
    /// </summary>
    public static SkillDraft? FromJson(string? json, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(json)) { error = "空的草稿 JSON。"; return null; }
        try
        {
            return JsonSerializer.Deserialize<SkillDraft>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            error = "草稿 JSON 解析失败：" + ex.Message;
            return null;
        }
    }
}
