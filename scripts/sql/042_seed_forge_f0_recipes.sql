-- 五行铸器 F0：16 个材料族 + 5 条部位配方
-- 由 scripts/generate-forge-f0-sql.py 生成；与 ForgeCatalog 对齐。
SET NOCOUNT ON;
BEGIN TRANSACTION;

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710001)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710001, N'庚金螳螂', 0, 0, 0, 710001, 2, 20, 40, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710003)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710003, N'铁背豪猪', 0, 1, 0, 710003, 2, 30, 40, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710005)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710005, N'崆鳂', 0, 1, 0, 710005, 2, 40, 40, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710007)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710007, N'剑齿蜥', 0, 0, 0, 710007, 2, 50, 40, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710009)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710009, N'铜皮犀', 0, 1, 0, 710009, 2, 60, 40, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710011)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710011, N'霜刃狼', 0, 0, 0, 710011, 2, 70, 40, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710013)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710013, N'金睛猿', 0, 0, 0, 710013, 2, 80, 40, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710015)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710015, N'陨铁蛛', 0, 1, 0, 710015, 2, 90, 40, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710017)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710017, N'白额虎', 0, 0, 0, 710017, 2, 100, 40, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710019)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710019, N'雷兽', 0, 0, 0, 710019, 2, 110, 40, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710021)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710021, N'金甲蟾', 0, 1, 0, 710021, 2, 120, 40, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710023)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710023, N'锐金夜叉', 0, 0, 1, 710023, 3, 60, 50, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710026)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710026, N'金翅雕', 0, 0, 1, 710026, 3, 80, 50, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710029)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710029, N'太白蛇', 0, 0, 1, 710029, 3, 100, 50, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710032)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710032, N'朱厌', 0, 0, 1, 710032, 3, 120, 50, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = 710035)
    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily
    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (710035, N'庚金之精', 0, 1, 1, 710035, 3, 150, 50, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');


IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeRecipe WHERE recipe_id = 9001)
    INSERT INTO dbo.Game_HunduShijie_ForgeRecipe
    (recipe_id, recipe_name, slot, material_sub_type, material_count, fee_gold, min_level, max_level, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (9001, N'铸兵·主手', 9, -1, 6, 1200, 1, 300, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeRecipe WHERE recipe_id = 9002)
    INSERT INTO dbo.Game_HunduShijie_ForgeRecipe
    (recipe_id, recipe_name, slot, material_sub_type, material_count, fee_gold, min_level, max_level, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (9002, N'铸甲·头', 1, -1, 4, 800, 1, 300, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeRecipe WHERE recipe_id = 9003)
    INSERT INTO dbo.Game_HunduShijie_ForgeRecipe
    (recipe_id, recipe_name, slot, material_sub_type, material_count, fee_gold, min_level, max_level, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (9003, N'铸甲·衣', 5, -1, 5, 1000, 1, 300, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeRecipe WHERE recipe_id = 9004)
    INSERT INTO dbo.Game_HunduShijie_ForgeRecipe
    (recipe_id, recipe_name, slot, material_sub_type, material_count, fee_gold, min_level, max_level, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (9004, N'铸甲·腕', 13, -1, 3, 600, 1, 300, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeRecipe WHERE recipe_id = 9005)
    INSERT INTO dbo.Game_HunduShijie_ForgeRecipe
    (recipe_id, recipe_name, slot, material_sub_type, material_count, fee_gold, min_level, max_level, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES (9005, N'铸甲·足', 8, -1, 3, 600, 1, 300, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');


COMMIT;
GO
