-- 046 128 种材料的怪物掉落绑定（幂等，按 (binding_id,item_id) 判重）
-- 按五行域挂到现有怪物 1–5 / 11，不新增怪物模板；走 MonsterLootCore
SET NOCOUNT ON;
BEGIN TRANSACTION;

DECLARE @b1 INT; SELECT TOP 1 @b1 = binding_id FROM dbo.Game_HunduShijie_MonsterLootBinding WHERE monster_id = 1 ORDER BY binding_id;
DECLARE @b2 INT; SELECT TOP 1 @b2 = binding_id FROM dbo.Game_HunduShijie_MonsterLootBinding WHERE monster_id = 2 ORDER BY binding_id;
DECLARE @b3 INT; SELECT TOP 1 @b3 = binding_id FROM dbo.Game_HunduShijie_MonsterLootBinding WHERE monster_id = 3 ORDER BY binding_id;
DECLARE @b4 INT; SELECT TOP 1 @b4 = binding_id FROM dbo.Game_HunduShijie_MonsterLootBinding WHERE monster_id = 4 ORDER BY binding_id;
DECLARE @b5 INT; SELECT TOP 1 @b5 = binding_id FROM dbo.Game_HunduShijie_MonsterLootBinding WHERE monster_id = 5 ORDER BY binding_id;
DECLARE @b11 INT; SELECT TOP 1 @b11 = binding_id FROM dbo.Game_HunduShijie_MonsterLootBinding WHERE monster_id = 11 ORDER BY binding_id;
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720001)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720001,300,1,1,201,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720002)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720002,300,1,1,202,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720003)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720003,300,1,1,203,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720004)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720004,300,1,1,204,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720005)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720005,300,1,1,205,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720006)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720006,300,1,1,206,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720007)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720007,300,1,1,207,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720008)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720008,300,1,1,208,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720009)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720009,300,1,1,209,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720010)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720010,300,1,1,210,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720011)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720011,300,1,1,211,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720012)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720012,300,1,1,212,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720013)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720013,300,1,1,213,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720014)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720014,300,1,1,214,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720015)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720015,300,1,1,215,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720016)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720016,300,1,1,216,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720017)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720017,300,1,1,217,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720018)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720018,300,1,1,218,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720019)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720019,300,1,1,219,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720020)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720020,300,1,1,220,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720021)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720021,300,1,1,221,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720022)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720022,300,1,1,222,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720023)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720023,300,1,1,223,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720024)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720024,300,1,1,224,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720025)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720025,150,1,1,225,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720026)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720026,150,1,1,226,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720027)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720027,150,1,1,227,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720028)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720028,150,1,1,228,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b3 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b3 AND item_id = 720029)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b3,720029,150,1,1,229,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b3 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b3 AND item_id = 720030)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b3,720030,150,1,1,230,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b3 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b3 AND item_id = 720031)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b3,720031,150,1,1,231,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b3 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b3 AND item_id = 720032)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b3,720032,150,1,1,232,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720033)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720033,150,1,1,233,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720034)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720034,150,1,1,234,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720035)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720035,150,1,1,235,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720036)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720036,150,1,1,236,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720037)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720037,150,1,1,237,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720038)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720038,150,1,1,238,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720039)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720039,150,1,1,239,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720040)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720040,150,1,1,240,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720041)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720041,150,1,1,241,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720042)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720042,150,1,1,242,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720043)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720043,150,1,1,243,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720044)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720044,150,1,1,244,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720045)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720045,150,1,1,245,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720046)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720046,150,1,1,246,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720047)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720047,150,1,1,247,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720048)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720048,150,1,1,248,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720049)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720049,300,1,1,249,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720050)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720050,300,1,1,250,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720051)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720051,300,1,1,251,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720052)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720052,300,1,1,252,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720053)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720053,300,1,1,253,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720054)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720054,300,1,1,254,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720055)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720055,300,1,1,255,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720056)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720056,300,1,1,256,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720057)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720057,300,1,1,257,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720058)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720058,300,1,1,258,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720059)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720059,300,1,1,259,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720060)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720060,300,1,1,260,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720061)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720061,300,1,1,261,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720062)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720062,300,1,1,262,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720063)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720063,300,1,1,263,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720064)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720064,300,1,1,264,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720065)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720065,60,1,1,265,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720066)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720066,60,1,1,266,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720067)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720067,60,1,1,267,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720068)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720068,60,1,1,268,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720069)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720069,60,1,1,269,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720070)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720070,60,1,1,270,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720071)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720071,60,1,1,271,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720072)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720072,60,1,1,272,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720073)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720073,60,1,1,273,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720074)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720074,60,1,1,274,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720075)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720075,60,1,1,275,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720076)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720076,60,1,1,276,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720077)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720077,60,1,1,277,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720078)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720078,60,1,1,278,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720079)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720079,60,1,1,279,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720080)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720080,60,1,1,280,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720081)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720081,60,1,1,281,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720082)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720082,60,1,1,282,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720083)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720083,60,1,1,283,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720084)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720084,60,1,1,284,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720085)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720085,60,1,1,285,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720086)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720086,60,1,1,286,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720087)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720087,60,1,1,287,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720088)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720088,60,1,1,288,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b3 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b3 AND item_id = 720089)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b3,720089,60,1,1,289,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b3 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b3 AND item_id = 720090)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b3,720090,60,1,1,290,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b3 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b3 AND item_id = 720091)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b3,720091,60,1,1,291,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b3 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b3 AND item_id = 720092)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b3,720092,60,1,1,292,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b3 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b3 AND item_id = 720093)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b3,720093,60,1,1,293,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b3 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b3 AND item_id = 720094)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b3,720094,60,1,1,294,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b3 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b3 AND item_id = 720095)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b3,720095,60,1,1,295,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b3 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b3 AND item_id = 720096)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b3,720096,60,1,1,296,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720097)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720097,60,1,1,297,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720098)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720098,60,1,1,298,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720099)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720099,60,1,1,299,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720100)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720100,60,1,1,300,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720101)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720101,60,1,1,301,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720102)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720102,60,1,1,302,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720103)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720103,60,1,1,303,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b2 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b2 AND item_id = 720104)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b2,720104,60,1,1,304,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720105)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720105,60,1,1,305,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720106)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720106,60,1,1,306,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720107)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720107,60,1,1,307,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720108)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720108,60,1,1,308,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720109)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720109,60,1,1,309,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720110)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720110,60,1,1,310,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720111)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720111,60,1,1,311,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b4 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b4 AND item_id = 720112)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b4,720112,60,1,1,312,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720113)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720113,60,1,1,313,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720114)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720114,60,1,1,314,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720115)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720115,60,1,1,315,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720116)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720116,60,1,1,316,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720117)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720117,60,1,1,317,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720118)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720118,60,1,1,318,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720119)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720119,60,1,1,319,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b5 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b5 AND item_id = 720120)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b5,720120,60,1,1,320,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720121)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720121,60,1,1,321,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720122)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720122,60,1,1,322,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720123)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720123,60,1,1,323,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720124)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720124,60,1,1,324,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720125)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720125,60,1,1,325,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720126)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720126,60,1,1,326,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720127)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720127,60,1,1,327,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');
IF @b1 IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @b1 AND item_id = 720128)
    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId) VALUES (@b1,720128,60,1,1,328,0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');

COMMIT TRANSACTION;
GO
