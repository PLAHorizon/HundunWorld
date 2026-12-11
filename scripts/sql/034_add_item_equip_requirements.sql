-- 五行铸器 F0：装备属性门槛 + 铸造表结构
-- 与 Horizon.Model/GameModel/ForgeEntities.cs、ItemTemplateEntity.cs 对齐。
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

-- 1. ItemTemplate 属性门槛（全部 NOT NULL + 默认值，老数据零回填）
IF COL_LENGTH('dbo.Game_HunduShijie_ItemTemplate','require_constitution') IS NULL
    ALTER TABLE dbo.Game_HunduShijie_ItemTemplate ADD require_constitution int NOT NULL CONSTRAINT DF_ItemTemplate_require_constitution DEFAULT (0);
IF COL_LENGTH('dbo.Game_HunduShijie_ItemTemplate','require_agility') IS NULL
    ALTER TABLE dbo.Game_HunduShijie_ItemTemplate ADD require_agility int NOT NULL CONSTRAINT DF_ItemTemplate_require_agility DEFAULT (0);
IF COL_LENGTH('dbo.Game_HunduShijie_ItemTemplate','require_strength') IS NULL
    ALTER TABLE dbo.Game_HunduShijie_ItemTemplate ADD require_strength int NOT NULL CONSTRAINT DF_ItemTemplate_require_strength DEFAULT (0);
IF COL_LENGTH('dbo.Game_HunduShijie_ItemTemplate','require_intelligence') IS NULL
    ALTER TABLE dbo.Game_HunduShijie_ItemTemplate ADD require_intelligence int NOT NULL CONSTRAINT DF_ItemTemplate_require_intelligence DEFAULT (0);

-- 2. 材料族
IF OBJECT_ID(N'dbo.Game_HunduShijie_ForgeMaterialFamily', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Game_HunduShijie_ForgeMaterialFamily(
        family_id int NOT NULL CONSTRAINT PK_ForgeMaterialFamily PRIMARY KEY,
        family_name nvarchar(50) NOT NULL,
        element int NOT NULL CONSTRAINT DF_ForgeFamily_element DEFAULT (0),
        sub_type int NOT NULL CONSTRAINT DF_ForgeFamily_sub_type DEFAULT (0),
        rare bit NOT NULL CONSTRAINT DF_ForgeFamily_rare DEFAULT (0),
        base_item_id int NOT NULL,
        tier_count int NOT NULL CONSTRAINT DF_ForgeFamily_tier_count DEFAULT (1),
        min_level int NOT NULL CONSTRAINT DF_ForgeFamily_min_level DEFAULT (1),
        tier_step int NOT NULL CONSTRAINT DF_ForgeFamily_tier_step DEFAULT (20),
        publish_state tinyint NOT NULL CONSTRAINT DF_ForgeFamily_publish DEFAULT (1),
        IsValid bit NOT NULL CONSTRAINT DF_ForgeFamily_IsValid DEFAULT (1),
        GameId int NOT NULL CONSTRAINT DF_ForgeFamily_GameId DEFAULT (0),
        AreaId int NOT NULL CONSTRAINT DF_ForgeFamily_AreaId DEFAULT (0),
        ServerId int NOT NULL CONSTRAINT DF_ForgeFamily_ServerId DEFAULT (0),
        GameUserId uniqueidentifier NOT NULL CONSTRAINT DF_ForgeFamily_GameUserId DEFAULT ('00000000-0000-0000-0000-000000000000')
    );
END

-- 3. 打造配方
IF OBJECT_ID(N'dbo.Game_HunduShijie_ForgeRecipe', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Game_HunduShijie_ForgeRecipe(
        recipe_id int NOT NULL CONSTRAINT PK_ForgeRecipe PRIMARY KEY,
        recipe_name nvarchar(50) NOT NULL,
        slot int NOT NULL,
        material_sub_type int NOT NULL CONSTRAINT DF_ForgeRecipe_sub_type DEFAULT (-1),
        material_count int NOT NULL CONSTRAINT DF_ForgeRecipe_count DEFAULT (1),
        fee_gold bigint NOT NULL CONSTRAINT DF_ForgeRecipe_fee DEFAULT (0),
        min_level int NOT NULL CONSTRAINT DF_ForgeRecipe_min_level DEFAULT (1),
        max_level int NOT NULL CONSTRAINT DF_ForgeRecipe_max_level DEFAULT (300),
        publish_state tinyint NOT NULL CONSTRAINT DF_ForgeRecipe_publish DEFAULT (1),
        IsValid bit NOT NULL CONSTRAINT DF_ForgeRecipe_IsValid DEFAULT (1),
        GameId int NOT NULL CONSTRAINT DF_ForgeRecipe_GameId DEFAULT (0),
        AreaId int NOT NULL CONSTRAINT DF_ForgeRecipe_AreaId DEFAULT (0),
        ServerId int NOT NULL CONSTRAINT DF_ForgeRecipe_ServerId DEFAULT (0),
        GameUserId uniqueidentifier NOT NULL CONSTRAINT DF_ForgeRecipe_GameUserId DEFAULT ('00000000-0000-0000-0000-000000000000')
    );
END

-- 4. 打造操作流水（幂等账本）
IF OBJECT_ID(N'dbo.Game_HunduShijie_ForgeOperation', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Game_HunduShijie_ForgeOperation(
        id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ForgeOperation PRIMARY KEY,
        operation_id nvarchar(64) NOT NULL,
        character_id bigint NOT NULL,
        recipe_id int NOT NULL,
        branch int NOT NULL CONSTRAINT DF_ForgeOp_branch DEFAULT (0),
        output_template_id int NOT NULL CONSTRAINT DF_ForgeOp_template DEFAULT (0),
        quality int NOT NULL CONSTRAINT DF_ForgeOp_quality DEFAULT (0),
        state int NOT NULL CONSTRAINT DF_ForgeOp_state DEFAULT (0),
        payload_json nvarchar(max) NOT NULL CONSTRAINT DF_ForgeOp_payload DEFAULT (N''),
        created_at datetime NOT NULL CONSTRAINT DF_ForgeOp_created DEFAULT (GETUTCDATE()),
        IsValid bit NOT NULL CONSTRAINT DF_ForgeOp_IsValid DEFAULT (1),
        GameId int NOT NULL CONSTRAINT DF_ForgeOp_GameId DEFAULT (0),
        AreaId int NOT NULL CONSTRAINT DF_ForgeOp_AreaId DEFAULT (0),
        ServerId int NOT NULL CONSTRAINT DF_ForgeOp_ServerId DEFAULT (0),
        GameUserId uniqueidentifier NOT NULL CONSTRAINT DF_ForgeOp_GameUserId DEFAULT ('00000000-0000-0000-0000-000000000000')
    );
    CREATE UNIQUE INDEX UX_ForgeOperation_operation_id ON dbo.Game_HunduShijie_ForgeOperation(operation_id);
END

COMMIT;
GO
