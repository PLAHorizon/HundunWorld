SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

IF OBJECT_ID(N'dbo.Game_HunduShijie_MountTemplate', N'U') IS NULL
    THROW 50000, 'Apply migration AddMountCatalogAndRoster before seeding mounts.', 1;
IF OBJECT_ID(N'dbo.Game_HunduShijie_MountRoster', N'U') IS NULL
    THROW 50000, 'Apply migration AddMountCatalogAndRoster before seeding mounts.', 1;

DECLARE @missing int;
SELECT @missing = COUNT(*)
FROM (VALUES
    (N'template_id'), (N'name'), (N'grade'), (N'category'), (N'level'), (N'max_level'),
    (N'speed_bonus_bps'), (N'health_bonus_bps'), (N'evasion_bonus'), (N'can_fly'),
    (N'starter_grant'), (N'sort_order'), (N'model_key'), (N'lore'), (N'acquisition'),
    (N'skill_name'), (N'skill_description'), (N'appearances_json'), (N'enabled'),
    (N'IsValid'), (N'GameId'), (N'AreaId'), (N'ServerId'), (N'GameUserId')
) AS required(column_name)
WHERE COL_LENGTH(N'dbo.Game_HunduShijie_MountTemplate', column_name) IS NULL;
IF @missing <> 0 THROW 50001, 'Mount template schema is incomplete.', 1;

SELECT @missing = COUNT(*)
FROM (VALUES
    (N'id'), (N'owner_character_id'), (N'owned_template_ids_csv'), (N'active_template_id'),
    (N'selected_appearances_json'), (N'revision'), (N'IsValid'), (N'GameId'),
    (N'AreaId'), (N'ServerId'), (N'GameUserId')
) AS required(column_name)
WHERE COL_LENGTH(N'dbo.Game_HunduShijie_MountRoster', column_name) IS NULL;
IF @missing <> 0 THROW 50002, 'Mount roster schema is incomplete.', 1;
GO

BEGIN TRANSACTION;

MERGE [Game_HunduShijie_MountTemplate] WITH (HOLDLOCK) AS target
USING (VALUES
    (1001, N'踏雪乌骓', N'地阶', N'坐骑', 1, 10, 4500, 800, 12, 0, 1, 10, N'mount_snow_horse',
     N'踏雪寻梅，驰骋四时。乌骓毛色如夜，唯有四蹄染霜。',
     N'初始坐骑', N'踏雪无痕', N'乘骑时步履无声，雪地不留下凌乱蹄印。',
     N'[{"Id":"night","Name":"踏雪乌骓","Color":"#163D43"},{"Id":"frost","Name":"霜蹄","Color":"#B9D5CF"}]', 1),
    (1002, N'青莲鹿', N'玄阶', N'坐骑', 1, 10, 3200, 600, 8, 0, 1, 20, N'mount_lotus_deer',
     N'青角衔莲，行于山林雾色之间。', N'初始坐骑', N'莲步', N'轻灵跃动，越过低矮障碍时更为从容。',
     N'[{"Id":"jade","Name":"青莲","Color":"#43847C"},{"Id":"white","Name":"月白","Color":"#D8E3D9"}]', 1),
    (1003, N'赤焰红鬃', N'玄阶', N'坐骑', 1, 10, 3000, 900, 6, 0, 1, 30, N'mount_flame_horse',
     N'红鬃如火，长嘶可破原野长风。', N'初始坐骑', N'燎原', N'冲锋时气势高涨，令追兵难以近身。',
     N'[{"Id":"red","Name":"赤焰","Color":"#A84F3F"},{"Id":"gold","Name":"鎏金","Color":"#C89B55"}]', 1),
    (1004, N'云间白鹤', N'地阶', N'飞行', 1, 10, 5000, 500, 10, 1, 1, 40, N'mount_cloud_crane',
     N'振翅凌霄，往来只借一缕云。', N'初始坐骑', N'凌霄', N'展开双翼，可跨越深谷与断崖。',
     N'[{"Id":"white","Name":"云白","Color":"#DFE8DF"},{"Id":"blue","Name":"青天","Color":"#79AAB2"}]', 1),
    (1005, N'青牛', N'地阶', N'坐骑', 1, 10, 2800, 1200, 5, 0, 0, 50, N'mount_green_ox',
     N'青牛负道，缓步而行，自有千斤定力。', N'兑换码获取', N'定山', N'稳住身形，抵御强大的冲击。',
     N'[{"Id":"green","Name":"青黛","Color":"#58736A"}]', 1)
) AS source(
    template_id, name, grade, category, level, max_level, speed_bonus_bps, health_bonus_bps,
    evasion_bonus, can_fly, starter_grant, sort_order, model_key, lore, acquisition,
    skill_name, skill_description, appearances_json, enabled
)
ON target.template_id = source.template_id
WHEN MATCHED THEN UPDATE SET
    target.name = source.name,
    target.grade = source.grade,
    target.category = source.category,
    target.level = source.level,
    target.max_level = source.max_level,
    target.speed_bonus_bps = source.speed_bonus_bps,
    target.health_bonus_bps = source.health_bonus_bps,
    target.evasion_bonus = source.evasion_bonus,
    target.can_fly = source.can_fly,
    target.starter_grant = source.starter_grant,
    target.sort_order = source.sort_order,
    target.model_key = source.model_key,
    target.lore = source.lore,
    target.acquisition = source.acquisition,
    target.skill_name = source.skill_name,
    target.skill_description = source.skill_description,
    target.appearances_json = source.appearances_json,
    target.enabled = source.enabled,
    target.IsValid = 1
WHEN NOT MATCHED THEN INSERT (
    template_id, name, grade, category, level, max_level, speed_bonus_bps, health_bonus_bps,
    evasion_bonus, can_fly, starter_grant, sort_order, model_key, lore, acquisition,
    skill_name, skill_description, appearances_json, enabled, IsValid, GameId, AreaId, ServerId, GameUserId
) VALUES (
    source.template_id, source.name, source.grade, source.category, source.level, source.max_level,
    source.speed_bonus_bps, source.health_bonus_bps, source.evasion_bonus, source.can_fly,
    source.starter_grant, source.sort_order, source.model_key, source.lore, source.acquisition,
    source.skill_name, source.skill_description, source.appearances_json, source.enabled, 1, 0, 0, 0, NEWID()
);

COMMIT TRANSACTION;
GO

SELECT COUNT(*) AS MountTemplateCount FROM [Game_HunduShijie_MountTemplate] WHERE IsValid = 1;
GO
