/* =====================================================================================
   050 — 物品品质 7 档 → 9 档，与材料九色一一对应
   -------------------------------------------------------------------------------------
   旧口径（base_quality 0..6）：普通 / 优秀 / 精良 / 史诗 / 传说 / 神器 / 神话
   新口径（base_quality 0..8）：白   / 绿   / 蓝   / 黄   / 紫   / 绯红 / 京红 / 橙   / 金
                                  ↑      ↑      ↑      ↑      ↑      ↑      ↑      ↑      ↑
   material_grade  1..9 同色同义（ItemQualityChain.GradeOf = quality + 1）

   迁移原则：**同色换号**，不改观感
       3 史诗(紫)  → 4 紫
       4 传说(暗金/橙) → 7 橙
       5 神器(金)  → 8 金
       6 神话(红)  → 6 京红   （落回红系，数值不变）
       0/1/2        → 不变

   执行顺序**必须从高到低**（5→8 再 4→7 再 3→4）：
   反过来的话，先写进去的 4 会被下一条 4→7 再搬一次，紫品会被当成橙品。

   幂等：靠 dbo.SchemaPatch 标记，重复执行不再动数据。

   ⚠ 材料（item_type = 4）不在迁移范围内：材料的品质是品阶的同义词
   （base_quality = material_grade - 1，由 044 末尾的兜底 UPDATE 同步、045/049 的 INSERT 直接写对），
   把这些行按旧 7 档重排会把「紫材料」改成「橙材料」。三条 UPDATE 都带 item_type <> 4。
   ===================================================================================== */

SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID(N'dbo.SchemaPatch', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SchemaPatch
    (
        Name      nvarchar(100) NOT NULL CONSTRAINT PK_SchemaPatch PRIMARY KEY,
        AppliedAt datetime2(3)  NOT NULL CONSTRAINT DF_SchemaPatch_AppliedAt DEFAULT SYSUTCDATETIME()
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM dbo.SchemaPatch WHERE Name = N'050_quality_nine_tiers')
BEGIN
    BEGIN TRAN;

    DECLARE @toGold     int = 0;
    DECLARE @toOrange   int = 0;
    DECLARE @toPurple   int = 0;

    -- 5(神器/金) → 8(金)
    -- 只迁移"装备/消耗品"这类品质是自由属性的行：材料（item_type = 4）的品质由品阶唯一决定
    -- （base_quality = material_grade - 1，见 044 末尾的兜底同步），不参与这套旧号重排。
    UPDATE dbo.Game_HunduShijie_ItemTemplate SET base_quality = 8 WHERE base_quality = 5 AND item_type <> 4;
    SET @toGold = @@ROWCOUNT;

    -- 4(传说/橙) → 7(橙)
    UPDATE dbo.Game_HunduShijie_ItemTemplate SET base_quality = 7 WHERE base_quality = 4 AND item_type <> 4;
    SET @toOrange = @@ROWCOUNT;

    -- 3(史诗/紫) → 4(紫)
    UPDATE dbo.Game_HunduShijie_ItemTemplate SET base_quality = 4 WHERE base_quality = 3 AND item_type <> 4;
    SET @toPurple = @@ROWCOUNT;

    -- 6(神话/红) → 6(京红)：数值不变，只在注释上归位，这里显式写一次表明意图
    UPDATE dbo.Game_HunduShijie_ItemTemplate SET base_quality = 6 WHERE base_quality = 6 AND item_type <> 4;

    INSERT INTO dbo.SchemaPatch (Name) VALUES (N'050_quality_nine_tiers');

    COMMIT;

    PRINT N'050 品质九档迁移完成：5→8 金 ' + CAST(@toGold AS nvarchar(10))
        + N' 行，4→7 橙 ' + CAST(@toOrange AS nvarchar(10))
        + N' 行，3→4 紫 ' + CAST(@toPurple AS nvarchar(10)) + N' 行';
END
ELSE
BEGIN
    PRINT N'050 已执行过（SchemaPatch 有标记），跳过数据迁移';
END
GO

-- 列注释同步成九档口径（注释是给下一个读库的人看的，漂了比没有更坏）
IF EXISTS (
    SELECT 1 FROM sys.extended_properties ep
    WHERE ep.major_id = OBJECT_ID(N'dbo.Game_HunduShijie_ItemTemplate')
      AND ep.minor_id = COLUMNPROPERTY(OBJECT_ID(N'dbo.Game_HunduShijie_ItemTemplate'), N'base_quality', 'ColumnId')
      AND ep.name = N'MS_Description')
BEGIN
    EXEC sp_updateextendedproperty N'MS_Description',
        N'物品品质九档 0-白 1-绿 2-蓝 3-黄 4-紫 5-绯红 6-京红 7-橙 8-金（与 material_grade 1-9 同色）',
        N'SCHEMA', N'dbo', N'TABLE', N'Game_HunduShijie_ItemTemplate', N'COLUMN', N'base_quality';
END
ELSE
BEGIN
    EXEC sp_addextendedproperty N'MS_Description',
        N'物品品质九档 0-白 1-绿 2-蓝 3-黄 4-紫 5-绯红 6-京红 7-橙 8-金（与 material_grade 1-9 同色）',
        N'SCHEMA', N'dbo', N'TABLE', N'Game_HunduShijie_ItemTemplate', N'COLUMN', N'base_quality';
END
GO
