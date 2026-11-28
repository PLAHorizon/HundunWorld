using System;
using System.Linq;
using Horizon.Entities;
using Horizon.Model.GameModel;
using Microsoft.EntityFrameworkCore;

namespace Horizon.SkillCli;

/// <summary>
/// 技能模板表的数据访问：用真实连接串建立 <see cref="GameEntityContext"/>（不读 repository.json 的占位符）。
/// <para>
/// 与 <c>QuestStore</c> 同构，尤其是新建行那条坑：<c>skill_id</c> 是 IDENTITY 列，
/// 显式 id 只在「同一条连接」的这个窗口里被允许——裸调 ExecuteSqlRaw 会另开一条连接、
/// 执行完就归还给池，SET 当场失效（本仓库实测踩过）。所以必须先把上下文连接显式打开并占住。
/// </para>
/// </summary>
public sealed class SkillStore : IDisposable
{
    private readonly GameEntityContext _db;

    public SkillStore(string connectionString)
    {
        var options = new DbContextOptionsBuilder<GameEntityContext>()
            .UseSqlServer(connectionString)
            .Options;
        _db = new GameEntityContext(options);
    }

    /// <summary>
    /// 真正打一次库（Count）判可达性。连不上时直接给明确错误，绝不让 list/catalog 静默返回空数组。
    /// </summary>
    public bool Reachable(out string error)
    {
        try
        {
            _ = _db.SkillTemplates.AsNoTracking().Count();
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetBaseException().Message;
            return false;
        }
    }

    /// <summary>全部技能行（按 id 排序，只读）。</summary>
    public System.Collections.Generic.List<SkillTemplateEntity> All()
        => _db.SkillTemplates.AsNoTracking().OrderBy(row => row.Id).ToList();

    /// <summary>
    /// 资源字段候选（编辑器「图标路径 / 特效 id / 音效 id」下拉的数据源）：库里已经填过的非空取值。
    /// <para>
    /// <b>以库为权威，不扫描美术目录</b>：库里出现过的路径/编号至少被导出流程用过一次，
    /// 选它比手打更安全；空库时返回空数组，编辑器仍可手填。
    /// </para>
    /// </summary>
    public Dictionary<string, string[]> AssetCatalog()
    {
        return new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["iconPaths"] = AssetValues(_db.SkillTemplates.AsNoTracking().Select(r => r.IconPath)),
            ["seriesIds"] = AssetValues(_db.SkillTemplates.AsNoTracking().Select(r => r.SeriesId)),
            ["effectIds"] = NumericValues(_db.SkillTemplates.AsNoTracking().Where(r => r.EffectId > 0).Select(r => r.EffectId)),
            ["soundIds"] = NumericValues(_db.SkillTemplates.AsNoTracking().Where(r => r.SoundId > 0).Select(r => r.SoundId)),
        };
    }

    /// <summary>去空白、去空串、去重并按序排好。分步 ToList 是为了不把 Trim 的排序语义押在 SQL 翻译上。</summary>
    private static string[] AssetValues(IQueryable<string> source)
        => source.Where(v => v != null && v != string.Empty)
            .Distinct()
            .ToList()
            .Select(v => v.Trim())
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(v => v, StringComparer.Ordinal)
            .ToArray();

    private static string[] NumericValues(IQueryable<int> source)
        => source.Distinct().OrderBy(v => v).ToList()
            .Select(v => v.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .ToArray();

    /// <summary>取一行（跟踪态，供更新/删除用）。</summary>
    public SkillTemplateEntity? Find(int skillId)
        => _db.SkillTemplates.FirstOrDefault(row => row.Id == skillId);

    /// <summary>
    /// 按 skillId upsert 一份草稿。含 CreateTime/UpdateTime：新建时都置当前时间
    /// （<c>datetime</c> 列不接受 DateTime.MinValue），更新时只刷 UpdateTime。
    /// </summary>
    public bool Upsert(SkillDraft draft, out string error)
    {
        error = string.Empty;
        try
        {
            var existing = _db.SkillTemplates.Local.FirstOrDefault(row => row.Id == draft.SkillId)
                           ?? _db.SkillTemplates.FirstOrDefault(row => row.Id == draft.SkillId);

            if (existing != null)
            {
                Apply(draft, existing);
                existing.UpdateTime = DateTime.Now;
                _db.SaveChanges();
                return true;
            }

            var row = NewRow(draft);
            var now = DateTime.Now;
            row.CreateTime = now;
            row.UpdateTime = now;

            // 先占住连接，SaveChanges 才会复用同一条连接，IDENTITY_INSERT 才有效。
            _db.Database.OpenConnection();
            try
            {
                _db.Database.ExecuteSqlRaw("SET IDENTITY_INSERT dbo.Game_HunduShijie_SkillTemplate ON");
                _db.SkillTemplates.Add(row);
                _db.SaveChanges();
                _db.Database.ExecuteSqlRaw("SET IDENTITY_INSERT dbo.Game_HunduShijie_SkillTemplate OFF");
            }
            finally
            {
                try { _db.Database.ExecuteSqlRaw("SET IDENTITY_INSERT dbo.Game_HunduShijie_SkillTemplate OFF"); } catch { /* 连接可能已断，关掉即可 */ }
                _db.Database.CloseConnection();
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetBaseException().Message;
            return false;
        }
    }

    /// <summary>物理删除一行；不存在返回 false。</summary>
    public bool Delete(int skillId)
    {
        var row = _db.SkillTemplates.FirstOrDefault(item => item.Id == skillId);
        if (row == null) return false;
        _db.SkillTemplates.Remove(row);
        _db.SaveChanges();
        return true;
    }

    /// <summary>库行 → 完整草稿（get 路径）。CreateTime/UpdateTime 不在草稿协议里，故不映射。</summary>
    public static SkillDraft ToDraft(SkillTemplateEntity row) => new SkillDraft
    {
        SkillId = row.Id,
        Name = row.SkillName ?? string.Empty,
        Description = row.Description ?? string.Empty,
        SkillType = row.SkillType,
        SkillSchool = row.SkillSchool,
        SectId = row.SectId,
        ProfessionLimit = row.ProfessionLimit ?? string.Empty,
        MaxLevel = row.MaxLevel,
        LearnLevelRequire = row.LearnLevelRequire,
        LearnRealmRequire = row.LearnRealmRequire,
        PreSkillId = row.PreSkillId,
        PreSkillLevel = row.PreSkillLevel,
        LearnCost = row.LearnCost ?? string.Empty,
        ComprehensionRequire = row.ComprehensionRequire,
        EnergyCostFormula = row.EnergyCostFormula ?? string.Empty,
        CooldownFormula = row.CooldownFormula ?? string.Empty,
        CastTimeFormula = row.CastTimeFormula ?? string.Empty,
        AttackRange = row.AttackRange,
        TargetType = row.TargetType,
        EffectRange = row.EffectRange,
        MaxTargets = row.MaxTargets,
        SkillEffects = row.SkillEffects ?? string.Empty,
        LevelEffects = row.LevelEffects ?? string.Empty,
        ComboSkillIds = row.ComboSkillIds ?? string.Empty,
        CanCreate = row.CanCreate,
        CanAdvance = row.CanAdvance,
        AdvanceSkillId = row.AdvanceSkillId,
        IconPath = row.IconPath ?? string.Empty,
        EffectId = row.EffectId,
        SoundId = row.SoundId,
        WuxingElement = row.WuxingElement,
        SkillAttack = row.SkillAttack,
        SkillPenetration = row.SkillPenetration,
        SkillGrade = row.SkillGrade,
        GradeStage = row.GradeStage,
        SeriesId = row.SeriesId ?? string.Empty,
        DamageMultiplier = row.DamageMultiplier,
    };

    /// <summary>草稿 → 库行字段（不做校验，映射只负责如实写成列）。字符串按列宽截断，避免超长写库报错。</summary>
    private static void Apply(SkillDraft d, SkillTemplateEntity r)
    {
        r.SkillName = Trim(d.Name, 50);
        r.Description = Trim(d.Description, 500);
        r.SkillType = d.SkillType;
        r.SkillSchool = d.SkillSchool;
        r.SectId = d.SectId;
        r.ProfessionLimit = Trim(d.ProfessionLimit, 50);
        r.MaxLevel = d.MaxLevel;
        r.LearnLevelRequire = d.LearnLevelRequire;
        r.LearnRealmRequire = d.LearnRealmRequire;
        r.PreSkillId = d.PreSkillId;
        r.PreSkillLevel = d.PreSkillLevel;
        r.LearnCost = Trim(d.LearnCost, 500);
        r.ComprehensionRequire = d.ComprehensionRequire;
        r.EnergyCostFormula = Trim(d.EnergyCostFormula, 200);
        r.CooldownFormula = Trim(d.CooldownFormula, 200);
        r.CastTimeFormula = Trim(d.CastTimeFormula, 200);
        r.AttackRange = d.AttackRange;
        r.TargetType = d.TargetType;
        r.EffectRange = d.EffectRange;
        r.MaxTargets = d.MaxTargets;
        r.SkillEffects = Trim(d.SkillEffects, 2000);
        r.LevelEffects = Trim(d.LevelEffects, 2000);
        r.ComboSkillIds = Trim(d.ComboSkillIds, 100);
        r.CanCreate = d.CanCreate;
        r.CanAdvance = d.CanAdvance;
        r.AdvanceSkillId = d.AdvanceSkillId;
        r.IconPath = Trim(d.IconPath, 200);
        r.EffectId = d.EffectId;
        r.SoundId = d.SoundId;
        r.WuxingElement = d.WuxingElement;
        r.SkillAttack = d.SkillAttack;
        r.SkillPenetration = d.SkillPenetration;
        r.SkillGrade = d.SkillGrade;
        r.GradeStage = d.GradeStage;
        r.SeriesId = Trim(d.SeriesId, 50);
        r.DamageMultiplier = d.DamageMultiplier;
    }

    private static SkillTemplateEntity NewRow(SkillDraft d)
    {
        var row = new SkillTemplateEntity { Id = d.SkillId };
        Apply(d, row);
        return row;
    }

    private static string Trim(string? value, int max)
    {
        value ??= string.Empty;
        return value.Length <= max ? value : value.Substring(0, max);
    }

    public void Dispose() => _db.Dispose();
}
