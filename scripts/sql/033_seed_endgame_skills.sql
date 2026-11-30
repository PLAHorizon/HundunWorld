-- 033_seed_endgame_skills.sql
-- 凡人修仙期终局数据种子（skill_id 920001..920203），供本命神通/道纹组合/渡劫技按
-- skill_era / base_action / tier 分组加载（design.md §2.7 C-ENDGAME-DATA@1 / 文档 §5.4、§6.2、§6.4）。
--
-- 依赖：030_add_skill_lifecycle_columns 已给模板表加上 skill_era / variant_of / tier /
--       base_action / key_slot / cost_ratio 六列（缺列先 THROW，不静默跳过）。
-- 口径：
--   · 全段 skill_era=4（凡人修仙期）、skill_grade=0（不属于五行阶梯，不走 91 式门槛）、
--     sect_id=0、series_id=N''、skill_type=0（主动）；learn_level_require=256（凡人修仙期起点），
--     learn_realm_require=0 —— 世代门由 SkillGrain 的 C-LEARN-GATE-ERA@1 负责，不在此叠加。
--   · base_action 三分类：
--       'natal_art'   → 本命神通，920001..920012（F-05a~d 各 3 阶：variant_of 指向一阶、tier=1..3、key_slot=6 本命键）
--       'daowen_combo'→ 道纹组合，920101..920106（F-06~F-11：tier=道纹位数 2/3，条件触发不加键、key_slot=-1）
--       'tribulation' → 渡劫专属技，920201..920203（F-12/F-13/F-14：tier=天劫阶段 1/3/4，条件触发不加键、key_slot=-1）
--   · skill_effects 为该行的设计参数（JSON），作为客户端判定与视觉的依据；本批次只落数据不改结算。
--   · damage_multiplier 存设计基准伤害（非战斗核对值）；skill_grade=0 的行在权威结算里走 0.6 常量系数。
--   · cost_ratio=0（本命/组合/渡劫不额外抽内力，消耗另由仙元/道则条管理）。
-- 幂等：按 skill_id 存在则整行刷新，否则插入；重复执行不新增行、不报错。
-- 编码：脚本含中文，执行时必须 sqlcmd -f 65001；NOT NULL 列一律给 ''/N''，不得给 NULL。

SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

IF OBJECT_ID('dbo.Game_HunduShijie_SkillTemplate', 'U') IS NULL
    THROW 50020, N'表 dbo.Game_HunduShijie_SkillTemplate 不存在，先执行建表脚本。', 1;
IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'skill_era') IS NULL
    THROW 50021, N'缺少 skill_era 列，先执行 030_add_skill_lifecycle_columns。', 1;
IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'variant_of') IS NULL
    THROW 50022, N'缺少 variant_of 列，先执行 030_add_skill_lifecycle_columns。', 1;
IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'tier') IS NULL
    THROW 50023, N'缺少 tier 列，先执行 030_add_skill_lifecycle_columns。', 1;
IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'base_action') IS NULL
    THROW 50024, N'缺少 base_action 列，先执行 030_add_skill_lifecycle_columns。', 1;
IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'key_slot') IS NULL
    THROW 50025, N'缺少 key_slot 列，先执行 030_add_skill_lifecycle_columns。', 1;
IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'cost_ratio') IS NULL
    THROW 50026, N'缺少 cost_ratio 列，先执行 030_add_skill_lifecycle_columns。', 1;
GO

IF OBJECT_ID('tempdb..#EndgameSeed') IS NOT NULL DROP TABLE #EndgameSeed;

CREATE TABLE #EndgameSeed
(
    skill_id              int            NOT NULL PRIMARY KEY,
    skill_name            nvarchar(50)   NOT NULL,
    description           nvarchar(500)  NOT NULL,
    skill_type            int            NOT NULL,
    skill_school          int            NOT NULL,
    sect_id               int            NOT NULL,
    profession_limit      varchar(50)    NOT NULL,
    max_level             int            NOT NULL,
    learn_level_require   int            NOT NULL,
    learn_realm_require   int            NOT NULL,
    learn_cost            nvarchar(500)  NOT NULL,
    comprehension_require int            NOT NULL,
    energy_cost_formula   varchar(200)   NOT NULL,
    cooldown_formula      varchar(200)   NOT NULL,
    cast_time_formula     varchar(200)   NOT NULL,
    attack_range          float          NOT NULL,
    target_type           int            NOT NULL,
    effect_range          float          NOT NULL,
    max_targets           int            NOT NULL,
    skill_effects         nvarchar(2000) NOT NULL,
    level_effects         nvarchar(2000) NOT NULL,
    combo_skill_ids       varchar(100)   NOT NULL,
    can_create            bit            NOT NULL,
    can_advance           bit            NOT NULL,
    icon_path             varchar(200)   NOT NULL,
    effect_id             int            NOT NULL,
    sound_id              int            NOT NULL,
    wuxing_element        int            NOT NULL,
    skill_attack          int            NOT NULL,
    skill_penetration     int            NOT NULL,
    skill_grade           int            NOT NULL,
    grade_stage           int            NOT NULL,
    series_id             nvarchar(50)   NOT NULL,
    damage_multiplier     float          NOT NULL,
    skill_era             int            NOT NULL,
    variant_of            int            NOT NULL,
    tier                  int            NOT NULL,
    base_action           nvarchar(50)   NOT NULL,
    key_slot              int            NOT NULL,
    cost_ratio            float          NOT NULL
);

INSERT INTO #EndgameSeed
    (skill_id, skill_name, description, skill_type, skill_school, sect_id, profession_limit, max_level,
     learn_level_require, learn_realm_require, learn_cost, comprehension_require, energy_cost_formula,
     cooldown_formula, cast_time_formula, attack_range, target_type, effect_range, max_targets, skill_effects,
     level_effects, combo_skill_ids, can_create, can_advance, icon_path, effect_id, sound_id,
     wuxing_element, skill_attack, skill_penetration, skill_grade, grade_stage, series_id,
     damage_multiplier, skill_era, variant_of, tier, base_action, key_slot, cost_ratio)
VALUES
    -- ── 本命神通 F-05a 本命剑胎（剑修 / key_slot 6 / tier 1..3）────────────────────────
    (920001, N'本命剑胎·一阶', N'本命神通一阶：剑诀伤害+30%，主动召出全屏剑雨。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '30', '0.5',
     30, 2, 0, 8, N'{"kind":"natal_art","artId":1,"tier":1,"swordUpPct":0.3,"rangeType":"All","maxTargets":8}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 2000, 4, 0, 1, N'natal_art', 6, 0),
    (920002, N'本命剑胎·二阶', N'本命神通二阶：剑雨附带碎甲，冷却-20%。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '24', '0.5',
     30, 2, 0, 8, N'{"kind":"natal_art","artId":1,"tier":2,"swordUpPct":0.3,"poiseUpPct":0.5,"cdReducePct":0.2,"rangeType":"All","maxTargets":8}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 3000, 4, 920001, 2, N'natal_art', 6, 0),
    (920003, N'本命剑胎·三阶', N'本命神通三阶：剑胎化形，剑灵协同10秒。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '24', '0.5',
     30, 2, 0, 8, N'{"kind":"natal_art","artId":1,"tier":3,"swordSpirit":1,"durationSec":10,"rangeType":"All","maxTargets":8}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 4000, 4, 920001, 3, N'natal_art', 6, 0),

    -- ── 本命神通 F-05b 不灭金身（体修 / key_slot 6 / tier 1..3）──────────────────────
    (920004, N'不灭金身·一阶', N'本命神通一阶：减伤20%，无敌3秒。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '30', '0',
     0, 0, 0, 1, N'{"kind":"natal_art","artId":2,"tier":1,"dmgReducePct":0.2,"invincibleSec":3,"rangeType":"Self","maxTargets":1}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 0, 4, 0, 1, N'natal_art', 6, 0),
    (920005, N'不灭金身·二阶', N'本命神通二阶：无敌期间反震50%，冷却-15%。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '25', '0',
     0, 0, 0, 1, N'{"kind":"natal_art","artId":2,"tier":2,"dmgReducePct":0.2,"invincibleSec":3,"reflectPct":0.5,"cdReducePct":0.15,"rangeType":"Self","maxTargets":1}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 0, 4, 920004, 2, N'natal_art', 6, 0),
    (920006, N'不灭金身·三阶', N'本命神通三阶：金身法相常驻。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '25', '0',
     0, 0, 0, 1, N'{"kind":"natal_art","artId":2,"tier":3,"goldenBodyForm":1,"permanent":1,"rangeType":"Self","maxTargets":1}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 0, 4, 920004, 3, N'natal_art', 6, 0),

    -- ── 本命神通 F-05c 元磁神光（法修 / key_slot 6 / tier 1..3）──────────────────────
    (920007, N'元磁神光·一阶', N'本命神通一阶：灵力回复+50%，附带吸附。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '30', '0',
     12, 2, 4, 5, N'{"kind":"natal_art","artId":3,"tier":1,"energyRegenPct":0.5,"pull":1,"rangeType":"Circle","aoeRadius":4,"maxTargets":5}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 0, 4, 0, 1, N'natal_art', 6, 0),
    (920008, N'元磁神光·二阶', N'本命神通二阶：吸附附带减速，范围+30%。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '30', '0',
     12, 2, 5.2, 5, N'{"kind":"natal_art","artId":3,"tier":2,"energyRegenPct":0.5,"pull":1,"pullSlowPct":0.4,"rangeUpPct":0.3,"rangeType":"Circle","aoeRadius":5.2,"maxTargets":5}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 0, 4, 920007, 2, N'natal_art', 6, 0),
    (920009, N'元磁神光·三阶', N'本命神通三阶：展开元磁领域，秘法消耗-30%。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '30', '0',
     12, 2, 5.2, 8, N'{"kind":"natal_art","artId":3,"tier":3,"domain":1,"mifaCostReducePct":0.3,"rangeType":"Circle","aoeRadius":5.2,"maxTargets":8}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 0, 4, 920007, 3, N'natal_art', 6, 0),

    -- ── 本命神通 F-05d 符阵天书（符修 / key_slot 6 / tier 1..3）──────────────────────
    (920010, N'符阵天书·一阶', N'本命神通一阶：法宝冷却-20%，布下符阵。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '30', '0.5',
     14, 2, 3, 5, N'{"kind":"natal_art","artId":4,"tier":1,"talismanCdReducePct":0.2,"formation":1,"rangeType":"Circle","aoeRadius":3,"maxTargets":5}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 1500, 4, 0, 1, N'natal_art', 6, 0),
    (920011, N'符阵天书·二阶', N'本命神通二阶：符阵附带灼烧，可叠2层。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '30', '0.5',
     14, 2, 3, 5, N'{"kind":"natal_art","artId":4,"tier":2,"formationBurn":1,"burnStacks":2,"rangeType":"Circle","aoeRadius":3,"maxTargets":5}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 2500, 4, 920010, 2, N'natal_art', 6, 0),
    (920012, N'符阵天书·三阶', N'本命神通三阶：天书展开，全屏符阵15秒。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '30', '0.5',
     30, 2, 0, 8, N'{"kind":"natal_art","artId":4,"tier":3,"bookOpenSec":15,"rangeType":"All","maxTargets":8}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 3500, 4, 920010, 3, N'natal_art', 6, 0),

    -- ── 道纹组合 F-06~F-11（条件触发，不加键：key_slot -1；tier = 占用道纹位数）─────────
    (920101, N'时停瞬移', N'道纹组合F-06（时序+空间，2位）：暂停1秒并瞬移8米。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '0', '0',
     0, 0, 0, 1, N'{"kind":"daowen_combo","comboId":"F-06","marks":[1,2],"pauseSec":1,"teleportMeters":8,"rangeType":"Self","maxTargets":1}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 0, 4, 0, 2, N'daowen_combo', -1, 0),
    (920102, N'死而复生', N'道纹组合F-07（因果+生死，2位）：复活并回复30%生命，每场限1次。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '0', '0',
     0, 0, 0, 1, N'{"kind":"daowen_combo","comboId":"F-07","marks":[3,4],"revivePct":0.3,"perBattleLimit":1,"rangeType":"Self","maxTargets":1}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 0, 4, 0, 2, N'daowen_combo', -1, 0),
    (920103, N'五行归元', N'道纹组合F-08（五行+五行，2位）：全属性伤害+20%。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '0', '0',
     0, 0, 0, 1, N'{"kind":"daowen_combo","comboId":"F-08","marks":[5,5],"elementDmgUpPct":0.2,"rangeType":"Self","maxTargets":1}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 0, 4, 0, 2, N'daowen_combo', -1, 0),
    (920104, N'因果时停', N'道纹组合F-09（时序+因果+空间，3位）：暂停敌人2秒并反弹期间伤害。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '0', '0',
     0, 0, 0, 1, N'{"kind":"daowen_combo","comboId":"F-09","marks":[1,3,2],"pauseSec":2,"reflectDuringPause":1,"rangeType":"Self","maxTargets":1}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 0, 4, 0, 3, N'daowen_combo', -1, 0),
    (920105, N'五行轮回', N'道纹组合F-10（生死+五行+五行，3位）：死亡时触发全屏五行爆发。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '0', '0',
     30, 2, 0, 8, N'{"kind":"daowen_combo","comboId":"F-10","marks":[4,5,5],"deathTriggerElementBurst":1,"rangeType":"All","maxTargets":8}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 5000, 4, 0, 3, N'daowen_combo', -1, 0),
    (920106, N'道则化身', N'道纹组合F-11（全道纹满配，3位+本命）：化为道则虚影，本命终极形态。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '0', '0',
     30, 2, 0, 8, N'{"kind":"daowen_combo","comboId":"F-11","marks":[1,2,3,4,5,6],"requiresNatal":1,"avatarForm":1,"rangeType":"All","maxTargets":8}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 8000, 4, 0, 3, N'daowen_combo', -1, 0),

    -- ── 渡劫专属技 F-12~F-14（条件触发，不加键：key_slot -1；tier = 天劫阶段）───────────
    (920201, N'渡劫护体', N'渡劫技F-12（天劫阶段一）：张开护体光罩。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '0', '0.2',
     0, 0, 0, 1, N'{"kind":"tribulation","stage":1,"shieldPct":0.3,"durationSec":8,"rangeType":"Self","maxTargets":1}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 0, 4, 0, 1, N'tribulation', -1, 0),
    (920202, N'劫雷引', N'渡劫技F-13（天劫阶段三）：引落雷光柱，范围杀伤。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '12', '0.6',
     20, 2, 3, 5, N'{"kind":"tribulation","stage":3,"rangeType":"Circle","aoeRadius":3,"maxTargets":5}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 6000, 4, 0, 3, N'tribulation', -1, 0),
    (920203, N'道则爆发', N'渡劫技F-14（天劫阶段四）：10秒渡劫窗口内主动触发，全屏道则爆发。', 0, 0, 0, '', 1, 256, 0, N'', 0, '0', '0', '0.8',
     30, 2, 0, 8, N'{"kind":"tribulation","stage":4,"windowSec":10,"rangeType":"All","maxTargets":8}', N'', '', 0, 0, '', 0, 0,
     0, 0, 0, 0, 0, N'', 12000, 4, 0, 4, N'tribulation', -1, 0);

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
JOIN #EndgameSeed AS s ON s.skill_id = t.skill_id;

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
FROM #EndgameSeed AS s
WHERE NOT EXISTS (
    SELECT 1 FROM dbo.Game_HunduShijie_SkillTemplate AS t WHERE t.skill_id = s.skill_id
);

SET IDENTITY_INSERT dbo.Game_HunduShijie_SkillTemplate OFF;
GO

-- 幂等自检：应为 12 本命（4 分支×3 阶）+ 6 道纹组合 + 3 渡劫技
SELECT
    (SELECT COUNT(*) FROM Game_HunduShijie_SkillTemplate
      WHERE skill_id BETWEEN 920001 AND 920012 AND skill_era = 4 AND skill_grade = 0
        AND base_action = N'natal_art' AND tier BETWEEN 1 AND 3) AS NatalArtCount,
    (SELECT COUNT(*) FROM Game_HunduShijie_SkillTemplate
      WHERE skill_id BETWEEN 920101 AND 920106 AND skill_era = 4 AND skill_grade = 0
        AND base_action = N'daowen_combo' AND tier IN (2, 3)) AS DaoWenComboCount,
    (SELECT COUNT(*) FROM Game_HunduShijie_SkillTemplate
      WHERE skill_id BETWEEN 920201 AND 920203 AND skill_era = 4 AND skill_grade = 0
        AND base_action = N'tribulation') AS TribulationCount,
    (SELECT COUNT(*) FROM Game_HunduShijie_SkillTemplate
      WHERE skill_id BETWEEN 920001 AND 920203 AND skill_era = 4 AND skill_grade = 0) AS EndgameSkillTotal;
GO