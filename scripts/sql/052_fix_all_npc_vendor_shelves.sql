-- ============================================================================
-- 052_fix_all_npc_vendor_shelves.sql
-- 目标：让所有“已声明商人服务”的已发布 NPC 都有可成交货架。
--
-- 背景：
--   1) 商店处理器曾用 GrainKeys.ForEntity(characterId) 访问背包，与全服统一的
--      GrainKeyMapper.ToInventoryKey(characterId) 不一致，导致买的货进了影子背包、
--      出售又从空背包扣物。代码侧已修复，本脚本只负责内容。
--   2) 400002 的货架/对话曾只存在于开发库；400003 由 GM 常驻刷点生成，
--      没有普通 NpcSpawnPoint，容易在导出/验收时被当成“不存在”。
--
-- 执行前提：021_npc_editor_tables.sql 与 022_seed_npc_templates.sql 已执行。
-- 幂等口径：按 npc_id + slot 对齐，不依赖 entry_id，也不删除其他商品。
--           重复执行只会把下列标准商品刷新为这里的价格/库存。
--
-- 注意：不会给 2（守门人）或 500001（山贼头目）强行加商人位；
--       他们的职责不是商店。400003 的 model_key 保持原值，外观由客户端兜底。
-- ============================================================================

SET XACT_ABORT ON;
BEGIN TRANSACTION;

-- 1) 补齐缺失的商人模板。已存在的模板只纠正“发布/有效/商人位”，
--    不覆盖名字、模型、AI、任务组等作者后续配置。
;WITH expected(npc_id, name, title, model_key, service_flags, gossip_group_id) AS
(
    SELECT * FROM (VALUES
        (1,       N'铸剑师',   N'铁匠', N'npc_smith',    127, 1),
        (3,       N'游方商队', N'行商', N'npc_merchant', 127, 3),
        (400001,  N'杂货商',   N'货郎', N'npc_peddler',    9, 4),
        (400002,  N'游方医仙', N'医者', N'youfangyixian',127, 6),
        (400003,  N'超级NPC',  N'商人', N'',             127, 0)
    ) AS v(npc_id, name, title, model_key, service_flags, gossip_group_id)
)
MERGE INTO [dbo].[Game_HunduShijie_NpcTemplate] AS t
USING expected AS s
ON t.npc_id = s.npc_id
WHEN MATCHED THEN
    UPDATE SET t.publish_state = 1,
               t.IsValid = 1,
               t.service_flags = t.service_flags | 8
WHEN NOT MATCHED THEN
    INSERT (
        npc_id, name, title, model_key, prefab_guid, scale, level, level_variance,
        reaction, faction_group, wuxing_domain, service_flags, ai_tier,
        ai_bits_force_on, ai_bits_force_off, attackable_override,
        speed_walk, speed_run, alert_radius_meters, gossip_group_id, rank,
        kill_credit_npc_id, publish_state, content_version, IsValid,
        GameId, AreaId, ServerId, GameUserId
    )
    VALUES (
        s.npc_id, s.name, s.title, s.model_key, N'', 1.0, 30, 0,
        0, 0, 0, s.service_flags, 3,
        0, 0, -1,
        1.6, 4.0, 20, s.gossip_group_id, 0,
        0, 1, 1, 1,
        0, 0, 0, '00000000-0000-0000-0000-000000000000'
    );

-- 2) 标准货架。价格均为“NPC 覆盖价”，不依赖物品模板是否填写基础价。
;WITH expected(npc_id, slot, item_id, buy_price, sell_price, stock_max, restock_seconds, category) AS
(
    SELECT * FROM (VALUES
        (1,      0, 700006,  1200,   300,   0,    0,    0),
        (1,      1, 700011,  2400,   600,   0,    0,    0),
        (1,      2, 700032,   600,   200,   2, 7200,    0),
        (1,      3, 910004,    80,    30,   0,    0,    0),

        (3,      0,  91001,   500,   100,   3, 3600,    1),
        (3,      1,  91002,   900,   180,   0,    0,    1),
        (3,      2, 910001,    40,    15,   0,    0,    0),
        (3,      3, 910006,   180,    60,   3, 3600,    0),

        (400001, 0, 700002,   150,    30,   0,    0,    0),
        (400001, 1,  50001,    20,     8,   0,    0,    0),
        (400001, 2,  50002,    24,    10,   0,    0,    0),
        (400001, 3, 700031,    60,    20,   0,    0,    0),

        (400002, 0,  50002,   100,    75,  99,   10,    0),
        (400002, 1,  50001,   120,    80,  99,   10,    0),
        (400002, 2,  60002,100000,  6000,   7,   10,    0),

        (400003, 0,  10155,   200,   100,  10,   60,    1),
        (400003, 1,  10157,  3000,   100,   5,   60,    1),
        (400003, 2,  10160, 56789,   678,   6,   60,    1),
        (400003, 3,  10158, 10000,  1000,   7,   60,    1)
    ) AS v(npc_id, slot, item_id, buy_price, sell_price, stock_max, restock_seconds, category)
)
MERGE INTO [dbo].[Game_HunduShijie_NpcVendorEntry] AS t
USING expected AS s
ON t.npc_id = s.npc_id AND t.slot = s.slot
WHEN MATCHED THEN
    UPDATE SET t.item_id = s.item_id,
               t.buy_price_override = s.buy_price,
               t.sell_price_override = s.sell_price,
               t.stock_max = s.stock_max,
               t.restock_seconds = s.restock_seconds,
               t.category = s.category,
               t.enabled = 1,
               t.IsValid = 1
WHEN NOT MATCHED THEN
    INSERT (
        npc_id, slot, item_id, buy_price_override, sell_price_override,
        stock_max, restock_seconds, category, enabled, IsValid,
        GameId, AreaId, ServerId, GameUserId
    )
    VALUES (
        s.npc_id, s.slot, s.item_id, s.buy_price, s.sell_price,
        s.stock_max, s.restock_seconds, s.category, 1, 1,
        0, 0, 0, '00000000-0000-0000-0000-000000000000'
    );

-- 3) 商店对话项。客户端也会按 Vendor 位自动补入口，这里补数据库是为了
--    编辑器预览/导出的对话清单一致；按 npc_id + action_kind 去重。
;WITH expected(npc_id, group_id, seq) AS
(
    SELECT * FROM (VALUES
        (1,       1, 1),
        (3,       3, 1),
        (400001,  4, 1),
        (400002,  6, 1)
    ) AS v(npc_id, group_id, seq)
)
MERGE INTO [dbo].[Game_HunduShijie_NpcGossipOption] AS t
USING expected AS s
ON t.npc_id = s.npc_id AND t.action_kind = 1
WHEN MATCHED THEN
    UPDATE SET t.group_id = s.group_id,
               t.enabled = 1,
               t.IsValid = 1
WHEN NOT MATCHED THEN
    INSERT (
        npc_id, group_id, seq, text_id, action_kind, action_arg,
        req_min_level, req_max_level, enabled, IsValid, text,
        GameId, AreaId, ServerId, GameUserId
    )
    VALUES (
        s.npc_id, s.group_id, s.seq, 0, 1, 0,
        0, 0, 1, 1, N'看看你这里有什么好货。',
        0, 0, 0, '00000000-0000-0000-0000-000000000000'
    );

-- 4) 模板版本递增：热更新服务按 content_version 判断是否需要重新装载。
--    只给本次涉及的商人 +1；重复执行也会触发一次无害的内容重载。
UPDATE t
SET t.content_version = t.content_version + 1
FROM [dbo].[Game_HunduShijie_NpcTemplate] t
WHERE t.npc_id IN (1, 3, 400001, 400002, 400003);

COMMIT TRANSACTION;

-- 5) 验收：下面查询应返回 5 行，vendor_rows 分别为 4/4/4/3/4，且没有缺失物品。
SELECT t.npc_id,
       t.name,
       t.service_flags,
       t.content_version,
       COUNT(v.entry_id) AS vendor_rows
FROM [dbo].[Game_HunduShijie_NpcTemplate] t
LEFT JOIN [dbo].[Game_HunduShijie_NpcVendorEntry] v
       ON v.npc_id = t.npc_id AND v.enabled = 1 AND v.IsValid = 1
WHERE t.npc_id IN (1, 3, 400001, 400002, 400003)
GROUP BY t.npc_id, t.name, t.service_flags, t.content_version
ORDER BY t.npc_id;

SELECT v.npc_id, v.slot, v.item_id
FROM [dbo].[Game_HunduShijie_NpcVendorEntry] v
LEFT JOIN [dbo].[Game_HunduShijie_ItemTemplate] i ON i.item_id = v.item_id
WHERE v.npc_id IN (1, 3, 400001, 400002, 400003)
  AND v.enabled = 1
  AND i.item_id IS NULL;
-- 第二个结果集必须为 0 行。
