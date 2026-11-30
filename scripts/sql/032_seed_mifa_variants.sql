-- 032_seed_mifa_variants.sql
-- 仙侠期 4 个法术模板（910001..910004）与 16 个秘法变体（910x01..910x04），
-- 供法术轮盘按 variant_of 分组、按 tier 落扇区（design.md §2.6 C-MIFA-VARIANT@1 / 文档 §5.3）。
--
-- 依赖：030_add_skill_lifecycle_columns 已给模板表加上 skill_era / variant_of / tier /
--       base_action / key_slot / cost_ratio 六列（缺列先 THROW，不静默跳过）。
-- 口径：
--   · 父法术：skill_era=3（仙侠期）、skill_grade=0（不属于五行阶梯，不走 91 式门槛）、
--     skill_type=0（主动）、base_action='spell'、key_slot 4..7、sect_id=0、series_id=N''。
--   · 秘法变体：variant_of=父法术 id、tier=1..4、base_action='mifa'、key_slot 继承父法术。
--     变体是独立可施放模板，CombatGrain.CastSkill(skill_id) 直接按该行结算，不联动父法术。
--   · 五行用战斗侧编号（1金 2木 3水 4火 5土）：青元剑诀金、五行火球火、玄冰咒水、雷遁木。
--   · cost_ratio 取 §5.3 的占比（0.15 = 15%），绝对值由运行时按 MaxEnergy 换算，
--     故 energy_cost_formula 仍留 '0'（与 031 同一口径）。
--   · damage_multiplier 存 §5.3 的设计基准伤害（父法术 1500/1600/1400/800，秘法按效果调整）；
--     skill_grade=0 的行在权威结算里走 0.6 常量系数，此列只作设计基准与后续校准依据。
--   · 学习门槛：learn_level_require=166（仙侠期起点），learn_realm_require=0 —— 新增 grade=0
--     内容的门槛由 SkillGrain 的世代门（C-LEARN-GATE-ERA@1）负责，不在此叠加境界门。
-- 幂等：按 skill_id 存在则整行刷新，否则插入；重复执行不新增行、不报错。
-- 编码：脚本含中文，执行时必须 sqlcmd -f 65001；NOT NULL 列一律给 ''/N''，不得给 NULL。

SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

IF OBJECT_ID('dbo.Game_HunduShijie_SkillTemplate', 'U') IS NULL
    THROW 50010, N'表 dbo.Game_HunduShijie_SkillTemplate 不存在，先执行建表脚本。', 1;
IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'skill_era') IS NULL
    THROW 50011, N'缺少 skill_era 列，先执行 030_add_skill_lifecycle_columns。', 1;
IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'variant_of') IS NULL
    THROW 50012, N'缺少 variant_of 列，先执行 030_add_skill_lifecycle_columns。', 1;
IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'tier') IS NULL
    THROW 50013, N'缺少 tier 列，先执行 030_add_skill_lifecycle_columns。', 1;
IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'base_action') IS NULL
    THROW 50014, N'缺少 base_action 列，先执行 030_add_skill_lifecycle_columns。', 1;
IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'key_slot') IS NULL
    THROW 50015, N'缺少 key_slot 列，先执行 030_add_skill_lifecycle_columns。', 1;
IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'cost_ratio') IS NULL
    THROW 50016, N'缺少 cost_ratio 列，先执行 030_add_skill_lifecycle_columns。', 1;
GO

IF OBJECT_ID('tempdb..#MifaSeed') IS NOT NULL DROP TABLE #MifaSeed;

CREATE TABLE #MifaSeed
(
    skill_id              int           NOT NULL PRIMARY KEY,
    skill_name            nvarchar(50)  NOT NULL,
    description           nvarchar(500) NOT NULL,
    skill_type            int           NOT NULL,
    skill_school          int           NOT NULL,
    sect_id               int           NOT NULL,
    profession_limit      varchar(50)   NOT NULL,
    max_level             int           NOT NULL,
    learn_level_require   int           NOT NULL,
    learn_realm_require   int           NOT NULL,
    learn_cost            nvarchar(500) NOT NULL,
    comprehension_require int           NOT NULL,
    energy_cost_formula   varchar(200)  NOT NULL,
    cooldown_formula      varchar(200)  NOT NULL,
    cast_time_formula     varchar(200)  NOT NULL,
    attack_range          float         NOT NULL,
    target_type           int           NOT NULL,
    effect_range          float         NOT NULL,
    max_targets           int           NOT NULL,
    skill_effects         nvarchar(2000) NOT NULL,
    level_effects         nvarchar(2000) NOT NULL,
    combo_skill_ids       varchar(100)  NOT NULL,
    can_create            bit           NOT NULL,
    can_advance           bit           NOT NULL,
    icon_path             varchar(200)  NOT NULL,
    effect_id             int           NOT NULL,
    sound_id              int           NOT NULL,
    wuxing_element        int           NOT NULL,
    skill_attack          int           NOT NULL,
    skill_penetration     int           NOT NULL,
    skill_grade           int           NOT NULL,
    grade_stage           int           NOT NULL,
    series_id             nvarchar(50)  NOT NULL,
    damage_multiplier     float         NOT NULL,
    skill_era             int           NOT NULL,
    variant_of            int           NOT NULL,
    tier                  int           NOT NULL,
    base_action           nvarchar(50)  NOT NULL,
    key_slot              int           NOT NULL,
    cost_ratio            float         NOT NULL
);

-- 4 父法术（key_slot 4..7）+ 16 秘法（skill_id = 910000 + 法术序*100 + 秘法序）
INSERT INTO #MifaSeed
    (skill_id, skill_name, description, skill_type, skill_school, sect_id, profession_limit, max_level,
     learn_level_require, learn_realm_require, learn_cost, comprehension_require, energy_cost_formula,
     cooldown_formula, cast_time_formula, attack_range, target_type, effect_range, max_targets, skill_effects,
     level_effects, combo_skill_ids, can_create, can_advance, icon_path, effect_id, sound_id,
     wuxing_element, skill_attack, skill_penetration, skill_grade, grade_stage, series_id,
     damage_multiplier, skill_era, variant_of, tier, base_action, key_slot, cost_ratio)
VALUES
    -- ── 青元剑诀（金 / key_slot 4 / cost 15%）─────────────────────────────────────
    (910001, N'青元剑诀', N'仙侠期法术：剑气直斩，直线穿透单体。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '8', '0.5',
     18, 1, 0, 1, N'{"rangeType":"Line","maxTargets":1,"kind":"spell"}', N'', '', 0, 0, '', 0, 0,
     1, 0, 0, 0, 0, N'', 1500, 3, 0, 1, N'spell', 4, 0.15),
    (910101, N'青元剑诀·夺命', N'秘法·夺命：剑光赤红，轨迹变直，伤害+40%。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '8', '0.5',
     18, 1, 0, 1, N'{"dmgUp":0.4,"rangeType":"Line","maxTargets":1,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     1, 0, 0, 0, 0, N'', 2100, 3, 910001, 1, N'mifa', 4, 0.15),
    (910102, N'青元剑诀·缚神', N'秘法·缚神：剑光青蓝缠绕，减速50%持续3秒。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '8', '0.5',
     18, 1, 0, 1, N'{"slowPct":0.5,"slowSec":3,"rangeType":"Line","maxTargets":1,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     1, 0, 0, 0, 0, N'', 1500, 3, 910001, 2, N'mifa', 4, 0.12),
    (910103, N'青元剑诀·碎甲', N'秘法·碎甲：剑光金白碎裂，削韧+100%。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '8', '0.5',
     18, 1, 0, 1, N'{"poiseUp":1.0,"rangeType":"Line","maxTargets":1,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     1, 0, 0, 0, 0, N'', 1500, 3, 910001, 3, N'mifa', 4, 0.18),
    (910104, N'青元剑诀·调息', N'秘法·调息：剑光内敛，回复20%灵力，冷却15秒。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '15', '0.5',
     0, 0, 0, 1, N'{"restoreEnergyPct":0.2,"rangeType":"Self","maxTargets":1,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     1, 0, 0, 0, 0, N'', 0, 3, 910001, 4, N'mifa', 4, 0),

    -- ── 五行火球（火 / key_slot 5 / cost 18%）────────────────────────────────────
    (910002, N'五行火球', N'仙侠期法术：火球爆开，范围杀伤。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '6', '0.6',
     20, 2, 0, 5, N'{"rangeType":"Circle","aoeRadius":2.5,"maxTargets":5,"kind":"spell"}', N'', '', 0, 0, '', 0, 0,
     4, 0, 0, 0, 0, N'', 1600, 3, 0, 1, N'spell', 5, 0.18),
    (910201, N'五行火球·爆裂', N'秘法·爆裂：爆炸圈扩大，范围2.5米。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '6', '0.6',
     20, 2, 2.5, 5, N'{"rangeType":"Circle","aoeRadius":2.5,"maxTargets":5,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     4, 0, 0, 0, 0, N'', 1600, 3, 910002, 1, N'mifa', 5, 0.18),
    (910202, N'五行火球·灼烧', N'秘法·灼烧：命中后持续伤害5秒。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '6', '0.6',
     20, 1, 0, 1, N'{"dotPct":0.35,"dotSec":5,"rangeType":"Single","maxTargets":1,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     4, 0, 0, 0, 0, N'', 1000, 3, 910002, 2, N'mifa', 5, 0.14),
    (910203, N'五行火球·连发', N'秘法·连发：一次射出3枚火弹。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '6', '0.6',
     20, 2, 0, 3, N'{"shots":3,"rangeType":"Circle","maxTargets":3,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     4, 0, 0, 0, 0, N'', 1800, 3, 910002, 3, N'mifa', 5, 0.20),
    (910204, N'五行火球·引燃', N'秘法·引燃：引爆目标身上的灼烧标记。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '6', '0.6',
     20, 1, 0, 1, N'{"detonate":1,"rangeType":"Single","maxTargets":1,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     4, 0, 0, 0, 0, N'', 1300, 3, 910002, 4, N'mifa', 5, 0.16),

    -- ── 玄冰咒（水 / key_slot 6 / cost 18%）──────────────────────────────────────
    (910003, N'玄冰咒', N'仙侠期法术：寒气凝冰，单体控制。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '10', '0.5',
     18, 1, 0, 1, N'{"rangeType":"Single","maxTargets":1,"kind":"spell"}', N'', '', 0, 0, '', 0, 0,
     3, 0, 0, 0, 0, N'', 1400, 3, 0, 1, N'spell', 6, 0.18),
    (910301, N'玄冰咒·冻结', N'秘法·冻结：冰晶封身，定身2秒。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '10', '0.5',
     18, 1, 0, 1, N'{"rootSec":2,"rangeType":"Single","maxTargets":1,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     3, 0, 0, 0, 0, N'', 1400, 3, 910003, 1, N'mifa', 6, 0.18),
    (910302, N'玄冰咒·冰甲', N'秘法·冰甲：凝冰为盾，护盾15%生命。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '10', '0.5',
     0, 0, 0, 1, N'{"shieldPct":0.15,"rangeType":"Self","maxTargets":1,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     3, 0, 0, 0, 0, N'', 0, 3, 910003, 2, N'mifa', 6, 0.12),
    (910303, N'玄冰咒·冰径', N'秘法·冰径：地面减速带持续8秒。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '10', '0.5',
     18, 5, 4, 8, N'{"slowZoneSec":8,"rangeType":"Circle","aoeRadius":4,"maxTargets":8,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     3, 0, 0, 0, 0, N'', 1400, 3, 910003, 3, N'mifa', 6, 0.14),
    (910304, N'玄冰咒·碎冰', N'秘法·碎冰：对冻结目标增伤50%。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '10', '0.5',
     18, 1, 0, 1, N'{"vsFrozenUp":0.5,"rangeType":"Single","maxTargets":1,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     3, 0, 0, 0, 0, N'', 1400, 3, 910003, 4, N'mifa', 6, 0.16),

    -- ── 雷遁（木 / key_slot 7 / cost 8%）─────────────────────────────────────────
    (910004, N'雷遁', N'仙侠期法术：化雷位移，突进脱离。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '5', '0.2',
     8, 0, 0, 1, N'{"rangeType":"Self","maxTargets":1,"kind":"dash"}', N'', '', 0, 0, '', 0, 0,
     2, 0, 0, 0, 0, N'', 800, 3, 0, 1, N'spell', 7, 0.08),
    (910401, N'雷遁·瞬闪', N'秘法·瞬闪：雷光残影，冷却-30%。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '5', '0.2',
     8, 0, 0, 1, N'{"cdReducePct":0.3,"rangeType":"Self","maxTargets":1,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     2, 0, 0, 0, 0, N'', 0, 3, 910004, 1, N'mifa', 7, 0.08),
    (910402, N'雷遁·雷反', N'秘法·雷反：受击瞬间反制，电弧反击。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '5', '0.2',
     8, 1, 0, 1, N'{"counterWindow":1,"rangeType":"Single","maxTargets":1,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     2, 0, 0, 0, 0, N'', 800, 3, 910004, 2, N'mifa', 7, 0.08),
    (910403, N'雷遁·连锁', N'秘法·连锁：雷链牵连，多目标位移。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '5', '0.2',
     8, 2, 0, 3, N'{"chainTargets":3,"rangeType":"Circle","maxTargets":3,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     2, 0, 0, 0, 0, N'', 800, 3, 910004, 3, N'mifa', 7, 0.08),
    (910404, N'雷遁·蓄雷', N'秘法·蓄雷：蓄雷光球，下次攻击+30%。', 0, 0, 0, '', 1, 166, 0, N'', 0, '0', '5', '0.2',
     0, 0, 0, 1, N'{"nextAtkUp":0.3,"rangeType":"Self","maxTargets":1,"kind":"mifa"}', N'', '', 0, 0, '', 0, 0,
     2, 0, 0, 0, 0, N'', 0, 3, 910004, 4, N'mifa', 7, 0.08);

-- 已存在的行整行刷新（重复执行回到本文口径）
UPDATE t
SET skill_name            = s.skill_name,
    description           = s.description,
    skill_type            = s.skill_type,
    skill_school          = s.skill_school,
    sect_id               = s.sect_id,
    profession_limit      = s.profession_limit,
    max_level             = s.max_level,
    learn_level_require   = s.learn_level_require,
    learn_realm_require   = s.learn_realm_require,
    learn_cost            = s.learn_cost,
    comprehension_require = s.comprehension_require,
    energy_cost_formula   = s.energy_cost_formula,
    cooldown_formula      = s.cooldown_formula,
    cast_time_formula     = s.cast_time_formula,
    attack_range          = s.attack_range,
    target_type           = s.target_type,
    effect_range          = s.effect_range,
    max_targets           = s.max_targets,
    skill_effects         = s.skill_effects,
    level_effects         = s.level_effects,
    combo_skill_ids       = s.combo_skill_ids,
    can_create            = s.can_create,
    can_advance           = s.can_advance,
    icon_path             = s.icon_path,
    effect_id             = s.effect_id,
    sound_id              = s.sound_id,
    wuxing_element        = s.wuxing_element,
    skill_attack          = s.skill_attack,
    skill_penetration     = s.skill_penetration,
    skill_grade           = s.skill_grade,
    grade_stage           = s.grade_stage,
    series_id             = s.series_id,
    damage_multiplier     = s.damage_multiplier,
    skill_era             = s.skill_era,
    variant_of            = s.variant_of,
    tier                  = s.tier,
    base_action           = s.base_action,
    key_slot              = s.key_slot,
    cost_ratio            = s.cost_ratio,
    update_time           = GETUTCDATE()
FROM dbo.Game_HunduShijie_SkillTemplate AS t
JOIN #MifaSeed AS s ON s.skill_id = t.skill_id;

-- 缺失的行插入（skill_id 是 identity，需显式指定）
SET IDENTITY_INSERT dbo.Game_HunduShijie_SkillTemplate ON;

INSERT INTO dbo.Game_HunduShijie_SkillTemplate
    (skill_id, skill_name, description, skill_type, skill_school, sect_id, profession_limit, max_level,
     learn_level_require, learn_realm_require, learn_cost, comprehension_require, energy_cost_formula,
     cooldown_formula, cast_time_formula, attack_range, target_type, effect_range, max_targets, skill_effects,
     level_effects, combo_skill_ids, can_create, can_advance, icon_path, effect_id, sound_id,
     wuxing_element, skill_attack, skill_penetration, skill_grade, grade_stage, series_id,
     damage_multiplier, skill_era, variant_of, tier, base_action, key_slot, cost_ratio,
     create_time, update_time, IsValid, GameId, AreaId, ServerId, GameUserId)
SELECT s.skill_id, s.skill_name, s.description, s.skill_type, s.skill_school, s.sect_id, s.profession_limit, s.max_level,
       s.learn_level_require, s.learn_realm_require, s.learn_cost, s.comprehension_require, s.energy_cost_formula,
       s.cooldown_formula, s.cast_time_formula, s.attack_range, s.target_type, s.effect_range, s.max_targets, s.skill_effects,
       s.level_effects, s.combo_skill_ids, s.can_create, s.can_advance, s.icon_path, s.effect_id, s.sound_id,
       s.wuxing_element, s.skill_attack, s.skill_penetration, s.skill_grade, s.grade_stage, s.series_id,
       s.damage_multiplier, s.skill_era, s.variant_of, s.tier, s.base_action, s.key_slot, s.cost_ratio,
       GETUTCDATE(), GETUTCDATE(), 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000'
FROM #MifaSeed AS s
WHERE NOT EXISTS (
    SELECT 1 FROM dbo.Game_HunduShijie_SkillTemplate AS t WHERE t.skill_id = s.skill_id
);

SET IDENTITY_INSERT dbo.Game_HunduShijie_SkillTemplate OFF;
GO

-- 幂等自检：应为 4 个父法术 + 16 个变体
SELECT
    (SELECT COUNT(*) FROM Game_HunduShijie_SkillTemplate
      WHERE skill_id BETWEEN 910001 AND 910004 AND skill_era = 3 AND skill_grade = 0
        AND variant_of = 0 AND base_action = N'spell') AS SpellCount,
    (SELECT COUNT(*) FROM Game_HunduShijie_SkillTemplate
      WHERE skill_id BETWEEN 910101 AND 910404 AND skill_era = 3 AND skill_grade = 0
        AND variant_of BETWEEN 910001 AND 910004 AND tier BETWEEN 1 AND 4
        AND base_action = N'mifa') AS MifaVariantCount;
GO