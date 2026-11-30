-- 031_seed_action_skills.sql
-- 肉身期 5 条动作模板（seed 900001..900005），供 4 个固定动作槽使用（design.md C-ACTION-SLOTS@1 / §5.2）。
--
-- 依赖：030_add_skill_lifecycle_columns 已给模板表加上 skill_era / key_slot / cost_ratio 等六列。
-- 口径：skill_era=0（肉身期）、skill_grade=0（不属于五行阶梯）、key_slot 0..3（第五式回到 0，作为轻击派生）、
--       cost_ratio=0（动作本身不额外抽内力）；damage_multiplier 取 §5.2 基准动作：轻击30 / 重击45 / 格挡0 / 闪避0 / 追击40。
-- 幂等：已存在的 skill_id 按同一份来源刷新，重复执行不新增行、不报错。

SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'skill_era') IS NULL
    THROW 50000, 'Apply 030_add_skill_lifecycle_columns before seeding action skills.', 1;
IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'key_slot') IS NULL
    THROW 50001, 'Apply 030_add_skill_lifecycle_columns before seeding action skills.', 1;
IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'cost_ratio') IS NULL
    THROW 50002, 'Apply 030_add_skill_lifecycle_columns before seeding action skills.', 1;
GO

SET IDENTITY_INSERT dbo.Game_HunduShijie_SkillTemplate ON;

IF EXISTS (SELECT 1 FROM Game_HunduShijie_SkillTemplate WHERE skill_id = 900001)
    UPDATE Game_HunduShijie_SkillTemplate SET skill_name = N'轻击', description = N'肉身期基础轻攻击，出手快、耗力低。',
        skill_type = 0, max_level = 1, learn_level_require = 1, learn_realm_require = 0,
        energy_cost_formula = N'0', cooldown_formula = N'0', cast_time_formula = N'0.2', attack_range = 3,
        wuxing_element = 0, skill_grade = 0, grade_stage = 0, series_id = N'',
        damage_multiplier = 30, skill_era = 0, variant_of = 0, tier = 1, base_action = N'light_attack',
        key_slot = 0, cost_ratio = 0, update_time = GETUTCDATE() WHERE skill_id = 900001;
ELSE
    INSERT INTO Game_HunduShijie_SkillTemplate (skill_id, skill_name, description, skill_type, skill_school, sect_id, profession_limit, max_level, learn_level_require, learn_realm_require, learn_cost, comprehension_require, energy_cost_formula, cooldown_formula, cast_time_formula, attack_range, target_type, effect_range, max_targets, skill_effects, level_effects, combo_skill_ids, can_create, can_advance, icon_path, effect_id, sound_id, create_time, update_time, IsValid, GameId, AreaId, ServerId, GameUserId, wuxing_element, skill_attack, skill_penetration, skill_grade, grade_stage, series_id, damage_multiplier, skill_era, variant_of, tier, base_action, key_slot, cost_ratio)
    VALUES (900001, N'轻击', N'肉身期基础轻攻击，出手快、耗力低。', 0, 0, 0, N'', 1, 1, 0, N'', 0, N'0', N'0', N'0.2', 3, 0, 0, 1, N'', N'', N'', 0, 0, N'', 0, 0, GETUTCDATE(), GETUTCDATE(), 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000', 0, 0, 0, 0, 0, N'', 30, 0, 0, 1, N'light_attack', 0, 0);

IF EXISTS (SELECT 1 FROM Game_HunduShijie_SkillTemplate WHERE skill_id = 900002)
    UPDATE Game_HunduShijie_SkillTemplate SET skill_name = N'重击', description = N'肉身期基础重攻击，起手慢、伤害高。',
        skill_type = 0, max_level = 1, learn_level_require = 1, learn_realm_require = 0,
        energy_cost_formula = N'0', cooldown_formula = N'0', cast_time_formula = N'0.4', attack_range = 4,
        wuxing_element = 0, skill_grade = 0, grade_stage = 0, series_id = N'',
        damage_multiplier = 45, skill_era = 0, variant_of = 0, tier = 1, base_action = N'heavy_attack',
        key_slot = 1, cost_ratio = 0, update_time = GETUTCDATE() WHERE skill_id = 900002;
ELSE
    INSERT INTO Game_HunduShijie_SkillTemplate (skill_id, skill_name, description, skill_type, skill_school, sect_id, profession_limit, max_level, learn_level_require, learn_realm_require, learn_cost, comprehension_require, energy_cost_formula, cooldown_formula, cast_time_formula, attack_range, target_type, effect_range, max_targets, skill_effects, level_effects, combo_skill_ids, can_create, can_advance, icon_path, effect_id, sound_id, create_time, update_time, IsValid, GameId, AreaId, ServerId, GameUserId, wuxing_element, skill_attack, skill_penetration, skill_grade, grade_stage, series_id, damage_multiplier, skill_era, variant_of, tier, base_action, key_slot, cost_ratio)
    VALUES (900002, N'重击', N'肉身期基础重攻击，起手慢、伤害高。', 0, 0, 0, N'', 1, 1, 0, N'', 0, N'0', N'0', N'0.4', 4, 0, 0, 1, N'', N'', N'', 0, 0, N'', 0, 0, GETUTCDATE(), GETUTCDATE(), 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000', 0, 0, 0, 0, 0, N'', 45, 0, 0, 1, N'heavy_attack', 1, 0);

IF EXISTS (SELECT 1 FROM Game_HunduShijie_SkillTemplate WHERE skill_id = 900003)
    UPDATE Game_HunduShijie_SkillTemplate SET skill_name = N'格挡', description = N'架式格挡，减免正面伤害。',
        skill_type = 0, max_level = 1, learn_level_require = 1, learn_realm_require = 0,
        energy_cost_formula = N'0', cooldown_formula = N'0', cast_time_formula = N'0', attack_range = 0,
        wuxing_element = 0, skill_grade = 0, grade_stage = 0, series_id = N'',
        damage_multiplier = 0, skill_era = 0, variant_of = 0, tier = 1, base_action = N'block',
        key_slot = 2, cost_ratio = 0, update_time = GETUTCDATE() WHERE skill_id = 900003;
ELSE
    INSERT INTO Game_HunduShijie_SkillTemplate (skill_id, skill_name, description, skill_type, skill_school, sect_id, profession_limit, max_level, learn_level_require, learn_realm_require, learn_cost, comprehension_require, energy_cost_formula, cooldown_formula, cast_time_formula, attack_range, target_type, effect_range, max_targets, skill_effects, level_effects, combo_skill_ids, can_create, can_advance, icon_path, effect_id, sound_id, create_time, update_time, IsValid, GameId, AreaId, ServerId, GameUserId, wuxing_element, skill_attack, skill_penetration, skill_grade, grade_stage, series_id, damage_multiplier, skill_era, variant_of, tier, base_action, key_slot, cost_ratio)
    VALUES (900003, N'格挡', N'架式格挡，减免正面伤害。', 0, 0, 0, N'', 1, 1, 0, N'', 0, N'0', N'0', N'0', 0, 0, 0, 1, N'', N'', N'', 0, 0, N'', 0, 0, GETUTCDATE(), GETUTCDATE(), 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000', 0, 0, 0, 0, 0, N'', 0, 0, 0, 1, N'block', 2, 0);

IF EXISTS (SELECT 1 FROM Game_HunduShijie_SkillTemplate WHERE skill_id = 900004)
    UPDATE Game_HunduShijie_SkillTemplate SET skill_name = N'闪避', description = N'翻滚闪避，短暂无敌位移。',
        skill_type = 0, max_level = 1, learn_level_require = 1, learn_realm_require = 0,
        energy_cost_formula = N'0', cooldown_formula = N'0', cast_time_formula = N'0', attack_range = 0,
        wuxing_element = 0, skill_grade = 0, grade_stage = 0, series_id = N'',
        damage_multiplier = 0, skill_era = 0, variant_of = 0, tier = 1, base_action = N'dodge',
        key_slot = 3, cost_ratio = 0, update_time = GETUTCDATE() WHERE skill_id = 900004;
ELSE
    INSERT INTO Game_HunduShijie_SkillTemplate (skill_id, skill_name, description, skill_type, skill_school, sect_id, profession_limit, max_level, learn_level_require, learn_realm_require, learn_cost, comprehension_require, energy_cost_formula, cooldown_formula, cast_time_formula, attack_range, target_type, effect_range, max_targets, skill_effects, level_effects, combo_skill_ids, can_create, can_advance, icon_path, effect_id, sound_id, create_time, update_time, IsValid, GameId, AreaId, ServerId, GameUserId, wuxing_element, skill_attack, skill_penetration, skill_grade, grade_stage, series_id, damage_multiplier, skill_era, variant_of, tier, base_action, key_slot, cost_ratio)
    VALUES (900004, N'闪避', N'翻滚闪避，短暂无敌位移。', 0, 0, 0, N'', 1, 1, 0, N'', 0, N'0', N'0', N'0', 0, 0, 0, 1, N'', N'', N'', 0, 0, N'', 0, 0, GETUTCDATE(), GETUTCDATE(), 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000', 0, 0, 0, 0, 0, N'', 0, 0, 0, 1, N'dodge', 3, 0);

IF EXISTS (SELECT 1 FROM Game_HunduShijie_SkillTemplate WHERE skill_id = 900005)
    UPDATE Game_HunduShijie_SkillTemplate SET skill_name = N'连击·追击', description = N'轻击命中后的追击段，回落到动作槽 0。',
        skill_type = 0, max_level = 1, learn_level_require = 1, learn_realm_require = 0,
        energy_cost_formula = N'0', cooldown_formula = N'0', cast_time_formula = N'0.2', attack_range = 3,
        wuxing_element = 0, skill_grade = 0, grade_stage = 0, series_id = N'',
        damage_multiplier = 40, skill_era = 0, variant_of = 0, tier = 1, base_action = N'light_attack',
        key_slot = 0, cost_ratio = 0, update_time = GETUTCDATE() WHERE skill_id = 900005;
ELSE
    INSERT INTO Game_HunduShijie_SkillTemplate (skill_id, skill_name, description, skill_type, skill_school, sect_id, profession_limit, max_level, learn_level_require, learn_realm_require, learn_cost, comprehension_require, energy_cost_formula, cooldown_formula, cast_time_formula, attack_range, target_type, effect_range, max_targets, skill_effects, level_effects, combo_skill_ids, can_create, can_advance, icon_path, effect_id, sound_id, create_time, update_time, IsValid, GameId, AreaId, ServerId, GameUserId, wuxing_element, skill_attack, skill_penetration, skill_grade, grade_stage, series_id, damage_multiplier, skill_era, variant_of, tier, base_action, key_slot, cost_ratio)
    VALUES (900005, N'连击·追击', N'轻击命中后的追击段，回落到动作槽 0。', 0, 0, 0, N'', 1, 1, 0, N'', 0, N'0', N'0', N'0.2', 3, 0, 0, 1, N'', N'', N'', 0, 0, N'', 0, 0, GETUTCDATE(), GETUTCDATE(), 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000', 0, 0, 0, 0, 0, N'', 40, 0, 0, 1, N'light_attack', 0, 0);

SET IDENTITY_INSERT dbo.Game_HunduShijie_SkillTemplate OFF;
GO

SELECT COUNT(*) AS ActionSkillCount
FROM Game_HunduShijie_SkillTemplate
WHERE skill_id BETWEEN 900001 AND 900005 AND skill_era = 0 AND skill_grade = 0 AND IsValid = 1;
GO