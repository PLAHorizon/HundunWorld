-- 028：给技能模板表加"全生命周期世代轴"六列（design.md §2.1.3 / C-SKILL-ERA-SCHEMA@1）。
--
-- **只生成、不执行**：按纪律，DDL 等用户点头后再跑（与 019..027 同一条规矩）。
--
-- 六列用途：
--   skill_era    0 肉身期 / 1 内力期 / 2 宗师期 / 3 仙侠期 / 4 凡人修仙期（阶段唯一标识）
--   variant_of   0 表示非变体；非 0 指向基础式 skill_id（I/II/III 阶共享同一键位）
--   tier         变体阶数 1/2/3，非变体恒 1
--   base_action  动作模板的动作标识（如 light_attack），非动作内容为空串
--   key_slot     -1 非键位；0 轻/1 重/2 格/3 闪；4..13 为武学主动槽
--   cost_ratio   消耗占当前 MaxEnergy 的比例（绝对值由运行时换算）
--
-- 缺省值口径：era=0 与 key_slot=-1 表达"未标注/非键位"，tier 取 1 是变体阶的合法最小值；
-- 不能把 cost_ratio 的缺省写成非 0，否则所有既有式会凭空产生消耗。
--
-- 回填：既有 91 式（skill_grade>=1）按 grade 段落到仙侠/修仙，不改其门槛与倍率；
--   grade 1..5 → era 3；grade 6..7 → era 4；grade 0 保持不变（0=肉身期，留给新增动作内容）。
--
-- 幂等：列已存在就跳过；回填只作用于 skill_era = 0 且 skill_grade > 0 的行，
--   重复执行既不报错也不会把已回填的 3/4 再改一遍。

IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'skill_era') IS NULL
BEGIN
    ALTER TABLE [dbo].[Game_HunduShijie_SkillTemplate]
        ADD [skill_era] INT NOT NULL
            CONSTRAINT [DF_SkillTemplate_skill_era] DEFAULT (0);
END
GO

IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'variant_of') IS NULL
BEGIN
    ALTER TABLE [dbo].[Game_HunduShijie_SkillTemplate]
        ADD [variant_of] INT NOT NULL
            CONSTRAINT [DF_SkillTemplate_variant_of] DEFAULT (0);
END
GO

IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'tier') IS NULL
BEGIN
    ALTER TABLE [dbo].[Game_HunduShijie_SkillTemplate]
        ADD [tier] INT NOT NULL
            CONSTRAINT [DF_SkillTemplate_tier] DEFAULT (1);
END
GO

IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'base_action') IS NULL
BEGIN
    ALTER TABLE [dbo].[Game_HunduShijie_SkillTemplate]
        ADD [base_action] NVARCHAR(50) NOT NULL
            CONSTRAINT [DF_SkillTemplate_base_action] DEFAULT (N'');
END
GO

IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'key_slot') IS NULL
BEGIN
    ALTER TABLE [dbo].[Game_HunduShijie_SkillTemplate]
        ADD [key_slot] INT NOT NULL
            CONSTRAINT [DF_SkillTemplate_key_slot] DEFAULT (-1);
END
GO

IF COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'cost_ratio') IS NULL
BEGIN
    ALTER TABLE [dbo].[Game_HunduShijie_SkillTemplate]
        ADD [cost_ratio] FLOAT NOT NULL
            CONSTRAINT [DF_SkillTemplate_cost_ratio] DEFAULT (0);
END
GO

-- 回填既有 91 式：grade 1..5 → 仙侠期(3)，6..7 → 凡人修仙期(4)；grade=0 不动。
UPDATE [dbo].[Game_HunduShijie_SkillTemplate]
SET [skill_era] = CASE
        WHEN [skill_grade] BETWEEN 1 AND 5 THEN 3
        WHEN [skill_grade] BETWEEN 6 AND 7 THEN 4
        ELSE [skill_era]
    END
WHERE [skill_era] = 0
  AND [skill_grade] > 0;
GO

-- 回执：六列都必须在；回填后不应再有 grade>=1 而 era 仍为 0 的行（非 0 即没跑成）。
SELECT
    COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'skill_era')    AS skill_era_col,
    COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'variant_of')   AS variant_of_col,
    COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'tier')         AS tier_col,
    COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'base_action')  AS base_action_col,
    COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'key_slot')     AS key_slot_col,
    COL_LENGTH('dbo.Game_HunduShijie_SkillTemplate', 'cost_ratio')   AS cost_ratio_col,
    (SELECT COUNT(*) FROM [dbo].[Game_HunduShijie_SkillTemplate] WHERE [skill_grade] BETWEEN 1 AND 5 AND [skill_era] = 3) AS rows_xianxia,
    (SELECT COUNT(*) FROM [dbo].[Game_HunduShijie_SkillTemplate] WHERE [skill_grade] BETWEEN 6 AND 7 AND [skill_era] = 4) AS rows_immortal,
    (SELECT COUNT(*) FROM [dbo].[Game_HunduShijie_SkillTemplate] WHERE [skill_grade] > 0 AND [skill_era] = 0)            AS rows_unbackfilled,
    (SELECT COUNT(*) FROM [dbo].[Game_HunduShijie_SkillTemplate])                                                       AS rows_total;
GO