/* =====================================================================================
   051 — 材料的物品品质跟随品阶（base_quality = material_grade - 1）
   -------------------------------------------------------------------------------------
   问题：045 / 049 在插入 720 段材料（含合成产物档位）时把 base_quality 一律写成 0，
   044 也只改了 material_grade。结果 388 个材料模板的「品阶」是绿/蓝/…/橙，而「品质」全是 0 凡品：

       合成把白鸡毛升成绿鸡毛 → 新物品进包，卡片边框还是白色，品质写着「凡品」。

   口径（Horizon.Game.Sim.Contracts/Items/ItemQualityChain.cs）：
       物品 base_quality 0..8  ↔  材料 material_grade 1..9   —— 同一套九色，偏移 +1
       白 绿 蓝 黄 紫 绯红 京红 橙 金

   所以材料实例的品质不是自由属性：它是模板品阶的同义词，必须一格不差地对上。

   幂等：靠 dbo.SchemaPatch 标记；WHERE 里再带一次不等条件，重复执行也是 0 行。
   不影响 material_grade = 0 的历史杂项（测试物品/旧装备占位），那些没有品阶可跟。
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

IF NOT EXISTS (SELECT 1 FROM dbo.SchemaPatch WHERE Name = N'051_material_quality_follows_grade')
BEGIN
    BEGIN TRAN;

    -- 先记下修前分布，方便肉眼确认这次改的是哪些档
    DECLARE @before int = (
        SELECT COUNT(*) FROM dbo.Game_HunduShijie_ItemTemplate
        WHERE item_type = 4 AND material_grade BETWEEN 1 AND 9 AND base_quality <> material_grade - 1);

    UPDATE dbo.Game_HunduShijie_ItemTemplate
    SET base_quality = material_grade - 1, update_time = GETUTCDATE()
    WHERE item_type = 4
      AND material_grade BETWEEN 1 AND 9
      AND base_quality <> material_grade - 1;

    DECLARE @fixed int = @@ROWCOUNT;

    IF EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ItemTemplate
               WHERE item_type = 4 AND material_grade BETWEEN 1 AND 9 AND base_quality <> material_grade - 1)
    BEGIN
        ROLLBACK;
        PRINT N'051 失败：仍有材料的 base_quality 与品阶不一致，已回滚';
        RETURN;
    END

    INSERT INTO dbo.SchemaPatch (Name) VALUES (N'051_material_quality_follows_grade');

    COMMIT;

    PRINT N'051 材料品质跟随品阶：修前不一致 ' + CAST(@before AS nvarchar(10))
        + N' 条，本次写入 ' + CAST(@fixed AS nvarchar(10)) + N' 条';
END
ELSE
BEGIN
    PRINT N'051 已执行过（SchemaPatch 有标记），跳过';
END
GO

-- 抽查：每个品阶的材料数量（品阶与品质必须一格对齐）
SELECT material_grade AS 品阶, base_quality AS 品质, COUNT(*) AS 条数
FROM dbo.Game_HunduShijie_ItemTemplate
WHERE item_type = 4 AND material_grade BETWEEN 1 AND 9
GROUP BY material_grade, base_quality
ORDER BY material_grade, base_quality;
GO
