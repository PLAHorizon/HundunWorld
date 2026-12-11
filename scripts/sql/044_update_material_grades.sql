-- 044 按《命名简化对照表》重排现有 78 种材料品阶（幂等）
-- 品阶 -> material_grade：白1 绿2 蓝3 黄4 紫5 绯红6 京红7 橙8 金9
SET NOCOUNT ON;
BEGIN TRANSACTION;

UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 700001;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 700002;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 700003;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 700004;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 700005;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 700006;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 700007;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 700008;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 700009;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 700010;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 3, update_time = GETUTCDATE() WHERE item_id = 700011;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 3, update_time = GETUTCDATE() WHERE item_id = 700012;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 3, update_time = GETUTCDATE() WHERE item_id = 700013;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 3, update_time = GETUTCDATE() WHERE item_id = 700014;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 3, update_time = GETUTCDATE() WHERE item_id = 700015;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 4, update_time = GETUTCDATE() WHERE item_id = 700016;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 4, update_time = GETUTCDATE() WHERE item_id = 700017;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 4, update_time = GETUTCDATE() WHERE item_id = 700018;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 4, update_time = GETUTCDATE() WHERE item_id = 700019;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 4, update_time = GETUTCDATE() WHERE item_id = 700020;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 5, update_time = GETUTCDATE() WHERE item_id = 700021;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 5, update_time = GETUTCDATE() WHERE item_id = 700022;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 5, update_time = GETUTCDATE() WHERE item_id = 700023;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 8, update_time = GETUTCDATE() WHERE item_id = 700024;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 8, update_time = GETUTCDATE() WHERE item_id = 700025;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 8, update_time = GETUTCDATE() WHERE item_id = 700026;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 8, update_time = GETUTCDATE() WHERE item_id = 700027;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 8, update_time = GETUTCDATE() WHERE item_id = 700028;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 3, update_time = GETUTCDATE() WHERE item_id = 700029;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 700030;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 700031;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 3, update_time = GETUTCDATE() WHERE item_id = 700032;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 700033;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 700034;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 700035;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 700036;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 700037;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 700038;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 3, update_time = GETUTCDATE() WHERE item_id = 700039;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 3, update_time = GETUTCDATE() WHERE item_id = 700040;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 4, update_time = GETUTCDATE() WHERE item_id = 700041;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 710001;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 710002;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 710003;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 710004;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 710005;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 710006;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 710007;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 710008;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 710009;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 710010;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 710011;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 710012;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 710013;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 710014;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 710015;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 710016;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 710017;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 710018;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 710019;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 710020;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 1, update_time = GETUTCDATE() WHERE item_id = 710021;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 2, update_time = GETUTCDATE() WHERE item_id = 710022;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 6, update_time = GETUTCDATE() WHERE item_id = 710023;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 7, update_time = GETUTCDATE() WHERE item_id = 710024;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 8, update_time = GETUTCDATE() WHERE item_id = 710025;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 6, update_time = GETUTCDATE() WHERE item_id = 710026;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 7, update_time = GETUTCDATE() WHERE item_id = 710027;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 8, update_time = GETUTCDATE() WHERE item_id = 710028;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 6, update_time = GETUTCDATE() WHERE item_id = 710029;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 7, update_time = GETUTCDATE() WHERE item_id = 710030;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 8, update_time = GETUTCDATE() WHERE item_id = 710031;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 6, update_time = GETUTCDATE() WHERE item_id = 710032;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 7, update_time = GETUTCDATE() WHERE item_id = 710033;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 8, update_time = GETUTCDATE() WHERE item_id = 710034;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 6, update_time = GETUTCDATE() WHERE item_id = 710035;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 7, update_time = GETUTCDATE() WHERE item_id = 710036;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET material_grade = 8, update_time = GETUTCDATE() WHERE item_id = 710037;

-- 品阶与物品品质同色同义：base_quality = material_grade - 1（见 ItemQualityChain.GradeOf）。
-- 只改 material_grade 不改 base_quality 的后果：合成把材料升到紫/橙，行囊卡片仍是白色的「凡品」。
-- 这里按全表扫一遍兜底（幂等），045/049 的 INSERT 值也必须是 grade-1。
UPDATE dbo.Game_HunduShijie_ItemTemplate
SET base_quality = material_grade - 1, update_time = GETUTCDATE()
WHERE item_type = 4 AND material_grade BETWEEN 1 AND 9 AND base_quality <> material_grade - 1;

COMMIT TRANSACTION;
GO
