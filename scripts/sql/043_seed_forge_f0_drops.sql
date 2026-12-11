-- 五行铸器 F2.3：金系材料怪物掉落绑定
-- 绑定号按 monster_id 解析（monster 4 = 低等级、monster 6 = 全档位），
-- 不再硬编码 9059/9061；9059 是历史错误绑定，其悬空条目在末尾清理。
-- 幂等：按 (binding_id,item_id) 判重。
SET NOCOUNT ON;
BEGIN TRANSACTION;

DECLARE @bind_low INT, @bind_high INT;

SELECT TOP 1 @bind_low = binding_id FROM dbo.Game_HunduShijie_MonsterLootBinding
WHERE monster_id = 4 ORDER BY binding_id;
IF @bind_low IS NULL
BEGIN
    INSERT INTO dbo.Game_HunduShijie_MonsterLootBinding
    (monster_id,loot_table_id,roll_chance_bps,min_count,max_count,condition_kind,quest_id,money_min,money_max,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (4,1,10000,1,1,0,0,0,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
    SET @bind_low = SCOPE_IDENTITY();
END

SELECT TOP 1 @bind_high = binding_id FROM dbo.Game_HunduShijie_MonsterLootBinding
WHERE monster_id = 6 ORDER BY binding_id;
IF @bind_high IS NULL
BEGIN
    INSERT INTO dbo.Game_HunduShijie_MonsterLootBinding
    (monster_id,loot_table_id,roll_chance_bps,min_count,max_count,condition_kind,quest_id,money_min,money_max,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (6,101,10000,1,1,0,0,0,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
    SET @bind_high = SCOPE_IDENTITY();
END

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710001)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710001,800,1,1,100,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710001)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710001,600,1,1,101,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710002)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710002,600,1,1,102,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710003)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710003,800,1,1,103,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710003)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710003,600,1,1,104,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710004)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710004,600,1,1,105,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710005)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710005,800,1,1,106,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710005)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710005,600,1,1,107,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710006)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710006,600,1,1,108,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710007)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710007,800,1,1,109,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710007)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710007,600,1,1,110,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710008)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710008,600,1,1,111,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710009)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710009,800,1,1,112,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710009)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710009,600,1,1,113,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710010)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710010,600,1,1,114,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710011)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710011,800,1,1,115,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710011)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710011,600,1,1,116,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710012)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710012,600,1,1,117,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710013)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710013,800,1,1,118,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710013)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710013,600,1,1,119,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710014)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710014,600,1,1,120,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710015)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710015,800,1,1,121,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710015)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710015,600,1,1,122,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710016)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710016,600,1,1,123,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710017)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710017,800,1,1,124,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710017)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710017,600,1,1,125,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710018)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710018,600,1,1,126,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710019)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710019,800,1,1,127,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710019)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710019,600,1,1,128,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710020)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710020,600,1,1,129,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710021)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710021,800,1,1,130,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710021)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710021,600,1,1,131,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710022)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710022,600,1,1,132,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710023)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710023,150,1,1,133,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710023)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710023,120,1,1,134,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710024)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710024,120,1,1,135,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710025)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710025,120,1,1,136,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710026)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710026,150,1,1,137,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710026)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710026,120,1,1,138,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710027)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710027,120,1,1,139,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710028)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710028,120,1,1,140,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710029)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710029,150,1,1,141,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710029)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710029,120,1,1,142,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710030)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710030,120,1,1,143,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710031)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710031,120,1,1,144,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710032)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710032,150,1,1,145,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710032)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710032,120,1,1,146,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710033)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710033,120,1,1,147,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710034)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710034,120,1,1,148,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = 710035)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_low,710035,150,1,1,149,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710035)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710035,120,1,1,150,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710036)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710036,120,1,1,151,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = 710037)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry
    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)
    VALUES (@bind_high,710037,120,1,1,152,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');


-- 清理历史错误绑定 9059 留下的悬空条目（该 binding 不存在时才删，避免误伤别的怪物）。
IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterLootBinding WHERE binding_id = 9059)
    DELETE FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = 9059;

COMMIT;
GO
