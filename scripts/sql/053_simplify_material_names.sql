-- 053_simplify_material_names.sql
-- 材料 / 秘籍显示名简化（幂等）。口径：docs/命名简化对照表_2026-12-03.md §1 / §7.2 / §8。
-- 只改 item_name 与 description；ID、五行、品阶、属性、配方不动。
-- 前置：040 / 011 已落库。本脚本可重复执行。
SET NOCOUNT ON;
BEGIN TRANSACTION;

-- 710 段材料：品阶由 material_grade 承载，名字只留物种词根。
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'庚金螳螂', description = N'庚金螳螂身上的幼年材料，蕴含金行精气。' WHERE item_id = 710001;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'庚金螳螂', description = N'庚金螳螂身上的成年材料，蕴含金行精气。' WHERE item_id = 710002;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'铁背豪猪', description = N'铁背豪猪身上的幼年材料，蕴含金行精气。' WHERE item_id = 710003;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'铁背豪猪', description = N'铁背豪猪身上的成年材料，蕴含金行精气。' WHERE item_id = 710004;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'崆鳂', description = N'崆鳂身上的幼年材料，蕴含金行精气。' WHERE item_id = 710005;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'崆鳂', description = N'崆鳂身上的成年材料，蕴含金行精气。' WHERE item_id = 710006;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'剑齿蜥', description = N'剑齿蜥身上的幼年材料，蕴含金行精气。' WHERE item_id = 710007;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'剑齿蜥', description = N'剑齿蜥身上的成年材料，蕴含金行精气。' WHERE item_id = 710008;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'铜皮犀', description = N'铜皮犀身上的幼年材料，蕴含金行精气。' WHERE item_id = 710009;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'铜皮犀', description = N'铜皮犀身上的成年材料，蕴含金行精气。' WHERE item_id = 710010;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'霜刃狼', description = N'霜刃狼身上的幼年材料，蕴含金行精气。' WHERE item_id = 710011;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'霜刃狼', description = N'霜刃狼身上的成年材料，蕴含金行精气。' WHERE item_id = 710012;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'金睛猿', description = N'金睛猿身上的幼年材料，蕴含金行精气。' WHERE item_id = 710013;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'金睛猿', description = N'金睛猿身上的成年材料，蕴含金行精气。' WHERE item_id = 710014;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'陨铁蛛', description = N'陨铁蛛身上的幼年材料，蕴含金行精气。' WHERE item_id = 710015;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'陨铁蛛', description = N'陨铁蛛身上的成年材料，蕴含金行精气。' WHERE item_id = 710016;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'白额虎', description = N'白额虎身上的幼年材料，蕴含金行精气。' WHERE item_id = 710017;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'白额虎', description = N'白额虎身上的成年材料，蕴含金行精气。' WHERE item_id = 710018;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'雷兽', description = N'雷兽身上的幼年材料，蕴含金行精气。' WHERE item_id = 710019;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'雷兽', description = N'雷兽身上的成年材料，蕴含金行精气。' WHERE item_id = 710020;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'金甲蟾', description = N'金甲蟾身上的幼年材料，蕴含金行精气。' WHERE item_id = 710021;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'金甲蟾', description = N'金甲蟾身上的成年材料，蕴含金行精气。' WHERE item_id = 710022;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'锐金夜叉', description = N'锐金夜叉身上的幼年材料，蕴含金行精气。' WHERE item_id = 710023;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'锐金夜叉', description = N'锐金夜叉身上的成年材料，蕴含金行精气。' WHERE item_id = 710024;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'锐金夜叉', description = N'锐金夜叉身上的王阶材料，蕴含金行精气。' WHERE item_id = 710025;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'金翅雕', description = N'金翅雕身上的幼年材料，蕴含金行精气。' WHERE item_id = 710026;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'金翅雕', description = N'金翅雕身上的成年材料，蕴含金行精气。' WHERE item_id = 710027;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'金翅雕', description = N'金翅雕身上的王阶材料，蕴含金行精气。' WHERE item_id = 710028;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'太白蛇', description = N'太白蛇身上的幼年材料，蕴含金行精气。' WHERE item_id = 710029;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'太白蛇', description = N'太白蛇身上的成年材料，蕴含金行精气。' WHERE item_id = 710030;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'太白蛇', description = N'太白蛇身上的王阶材料，蕴含金行精气。' WHERE item_id = 710031;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'朱厌', description = N'朱厌身上的幼年材料，蕴含金行精气。' WHERE item_id = 710032;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'朱厌', description = N'朱厌身上的成年材料，蕴含金行精气。' WHERE item_id = 710033;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'朱厌', description = N'朱厌身上的王阶材料，蕴含金行精气。' WHERE item_id = 710034;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'庚金之精', description = N'庚金之精身上的幼年材料，蕴含金行精气。' WHERE item_id = 710035;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'庚金之精', description = N'庚金之精身上的成年材料，蕴含金行精气。' WHERE item_id = 710036;
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'庚金之精', description = N'庚金之精身上的王阶材料，蕴含金行精气。' WHERE item_id = 710037;

-- 混沌终式秘籍：系列名与招名同为「混沌」，物品名不再叠前缀。
UPDATE dbo.Game_HunduShijie_ItemTemplate SET item_name = N'混沌一炁玉简' WHERE item_id = 890001;

COMMIT;
GO

SELECT COUNT(*) AS material_rows FROM dbo.Game_HunduShijie_ItemTemplate WHERE item_id BETWEEN 710001 AND 710037;
GO
