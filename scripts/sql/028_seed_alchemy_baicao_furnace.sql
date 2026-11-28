SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

IF COL_LENGTH('Game_HunduShijie_NpcCraftRecipe', 'craft_kind') IS NULL
    THROW 50000, 'Apply migration AddAlchemyRecipeKind before seeding alchemy content.', 1;
IF COL_LENGTH('Game_HunduShijie_NpcCraftRecipe', 'alchemy_metadata_json') IS NULL
    THROW 50000, 'Apply migration AddAlchemyRecipeKind before seeding alchemy content.', 1;
GO

BEGIN TRANSACTION;

SET IDENTITY_INSERT [Game_HunduShijie_ItemTemplate] ON;

MERGE [Game_HunduShijie_ItemTemplate] WITH (HOLDLOCK) AS target
USING (VALUES
    (920001, N'青梅', N'春日采下的青梅，带着清冽果香。', 4, 0, 0, 1, 1, 1, N'春', 1),
    (920002, N'荷叶', N'夏日池塘里的新荷，性平清热。', 4, 0, 0, 1, 2, 1, N'夏', 1),
    (920003, N'雪莲', N'寒冬雪线之上采得的雪莲。', 4, 0, 1, 2, 2, 2, N'冬', 1),
    (920004, N'火候', N'百草炉专用的文火燃料。', 4, 0, 0, 1, 3, 1, N'', 1),
    (920005, N'清心丹', N'清心定神，回复少量气血。', 3, 0, 1, 1, 2, 1, N'', 0),
    (920006, N'暖玉膏', N'温经活血，回复中量气血。', 3, 0, 1, 2, 3, 1, N'', 0),
    (920007, N'梅香散', N'梅香凝神，回复大量气血。', 3, 0, 2, 2, 1, 2, N'', 0),
    (920008, N'九转还魂丹', N'九转成丹，可救重伤之人。', 3, 0, 3, 4, 5, 3, N'', 0)
) AS source(item_id, item_name, description, item_type, sub_type, base_quality, rarity, element, material_grade, season, is_fuel)
ON target.item_id = source.item_id
WHEN MATCHED THEN UPDATE SET
    target.item_name = source.item_name,
    target.description = source.description,
    target.item_type = source.item_type,
    target.sub_type = source.sub_type,
    target.base_quality = source.base_quality,
    target.rarity = source.rarity,
    target.element = source.element,
    target.material_grade = source.material_grade,
    target.source_detail = CASE WHEN source.season = N'' THEN N'百草炉燃料' ELSE N'四时百草·' + source.season END,
    target.publish_state = 1,
    target.content_version = 1,
    target.update_time = GETDATE()
WHEN NOT MATCHED THEN INSERT (
    item_id, item_name, description, item_type, sub_type, base_quality, rarity, element,
    material_grade, level_require, realm_require, profession_limit, max_stack, drop_rate,
    source_type, source_detail, base_attributes, random_attributes, random_attr_count,
    gem_slot_rates, synthesis_recipe, inherit_rate, element_bonus, element_penalty,
    bind_type, sell_price, buy_price, icon_path, model_path, use_effect, can_trade,
    can_destroy, is_unique, valid_days, create_time, update_time, IsValid, GameId,
    AreaId, ServerId, GameUserId)
SELECT
    source.item_id, source.item_name, source.description, source.item_type, source.sub_type,
    source.base_quality, source.rarity, source.element, source.material_grade, 0, 0, N'',
    CASE WHEN source.item_type = 4 THEN 99 ELSE 20 END, 0.0, 1,
    CASE WHEN source.season = N'' THEN N'百草炉燃料' ELSE N'四时百草·' + source.season END,
    N'{}', N'{}', N'0', N'{}', N'{}', N'0', 1.0, 1.0, 0, 0, 0, N'', N'',
    CASE source.item_id
        WHEN 920005 THEN N'{"heal":300}'
        WHEN 920006 THEN N'{"heal":300}'
        WHEN 920007 THEN N'{"heal":650}'
        WHEN 920008 THEN N'{"revive":1}'
        ELSE N'{}'
    END,
    1, 1, 0, 0, GETDATE(), GETDATE(), 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000'
FROM (SELECT 1 AS one) AS seed;

SET IDENTITY_INSERT [Game_HunduShijie_ItemTemplate] OFF;

MERGE [Game_HunduShijie_NpcCraftRecipe] WITH (HOLDLOCK) AS target
USING (VALUES
    (920001, N'清心丹', 920005,
     N'[{"item":920001,"count":8,"name":"青梅","season":"春"},{"item":920002,"count":5,"name":"荷叶","season":"夏"},{"item":920003,"count":1,"name":"雪莲","season":"冬"},{"item":920004,"count":1,"name":"火候","isFuel":true}]',
     200, 400002, 1,
     N'{"description":"采四时百草，炼一味清心。文火慢煎，成药率随熟练度与五行协同提升。","tier":"黄阶","requiredPrimaryElement":2,"requiredSecondaryElement":1,"baseSuccessRate":0.82,"baseProficiencyGain":2.0,"minProficiency":0,"learnCostGold":0,"effectLines":["气血 +300","内息 +50","持续 30 分钟 · 可叠加 2 层"]}'),
    (920002, N'暖玉膏', 920006,
     N'[{"item":920001,"count":4,"name":"青梅","season":"春"},{"item":920002,"count":8,"name":"荷叶","season":"夏"},{"item":920004,"count":1,"name":"火候","isFuel":true}]',
     260, 400002, 1,
     N'{"description":"以青梅醒香、荷叶清热，文火收膏。","tier":"黄阶","requiredPrimaryElement":3,"requiredSecondaryElement":2,"baseSuccessRate":0.78,"baseProficiencyGain":2.5,"minProficiency":20,"learnCostGold":300,"effectLines":["温养经脉","气血 +300","持续 30 分钟 · 可叠加 2 层"]}'),
    (920003, N'梅香散', 920007,
     N'[{"item":920001,"count":6,"name":"青梅","season":"春"},{"item":920003,"count":2,"name":"雪莲","season":"冬"},{"item":920004,"count":1,"name":"火候","isFuel":true}]',
     420, 400002, 1,
     N'{"description":"梅香与雪莲相合，凝成安神散。","tier":"玄阶","requiredPrimaryElement":1,"requiredSecondaryElement":2,"baseSuccessRate":0.72,"baseProficiencyGain":3.0,"minProficiency":50,"learnCostGold":800,"effectLines":["提升内息","气血 +650","持续 30 分钟 · 可叠加 2 层"]}'),
    (920004, N'九转还魂丹', 920008,
     N'[{"item":920001,"count":12,"name":"青梅","season":"春"},{"item":920002,"count":12,"name":"荷叶","season":"夏"},{"item":920003,"count":6,"name":"雪莲","season":"冬"},{"item":920004,"count":2,"name":"火候","isFuel":true}]',
     1000, 400002, 1,
     N'{"description":"四时百草齐备，九转文火，方成还魂之丹。","tier":"地阶","requiredPrimaryElement":5,"requiredSecondaryElement":2,"baseSuccessRate":0.60,"baseProficiencyGain":5.0,"minProficiency":100,"learnCostGold":2000,"effectLines":["起死回生","重伤复苏","持续 60 分钟 · 不可叠加"]}')
) AS source(recipe_id, name, product_item_id, materials_json, cost_gold, station_npc_id, learn_source_kind, alchemy_metadata_json)
ON target.recipe_id = source.recipe_id
WHEN MATCHED THEN UPDATE SET
    target.name = source.name,
    target.product_item_id = source.product_item_id,
    target.materials_json = source.materials_json,
    target.cost_gold = source.cost_gold,
    target.station_npc_id = source.station_npc_id,
    target.skill_req = 0,
    target.quality_gap_caps_json = N'[]',
    target.quality_chance_bps_json = N'[]',
    target.learn_source_kind = source.learn_source_kind,
    target.craft_kind = 1,
    target.alchemy_metadata_json = source.alchemy_metadata_json,
    target.publish_state = 1,
    target.content_version = 1
WHEN NOT MATCHED THEN INSERT (
    recipe_id, name, product_item_id, materials_json, cost_gold, station_npc_id, skill_req,
    quality_gap_caps_json, quality_chance_bps_json, learn_source_kind, publish_state,
    content_version, craft_kind, alchemy_metadata_json, IsValid, GameId, AreaId, ServerId, GameUserId)
VALUES (
    source.recipe_id, source.name, source.product_item_id, source.materials_json, source.cost_gold,
    source.station_npc_id, 0, N'[]', N'[]', source.learn_source_kind, 1, 1, 1,
    source.alchemy_metadata_json, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

MERGE [Game_HunduShijie_NpcRecipeTaught] WITH (HOLDLOCK) AS target
USING (VALUES
    (920001, 0), (920002, 300), (920003, 800), (920004, 2000)
) AS source(recipe_id, cost_gold)
ON target.recipe_id = source.recipe_id AND target.npc_id = 400002
WHEN MATCHED THEN UPDATE SET target.cost_gold = source.cost_gold, target.enabled = 1, target.IsValid = 1
WHEN NOT MATCHED THEN INSERT (recipe_id, npc_id, cost_gold, enabled, IsValid, GameId, AreaId, ServerId, GameUserId)
VALUES (source.recipe_id, 400002, source.cost_gold, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

UPDATE [Game_HunduShijie_NpcTemplate]
SET service_flags = service_flags | 128,
    content_version = content_version + 1,
    update_time = GETDATE()
WHERE npc_id = 400002;

IF NOT EXISTS (SELECT 1 FROM [Game_HunduShijie_NpcGossipOption] WHERE option_id = 920001)
    INSERT [Game_HunduShijie_NpcGossipOption]
        (option_id, npc_id, group_id, seq, text_id, action_kind, action_arg, req_min_level, req_max_level,
         enabled, IsValid, GameId, AreaId, ServerId, GameUserId)
    VALUES
        (920001, 400002, 5, 2, 0, 6, 0, 0, 0, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');

COMMIT TRANSACTION;
GO
