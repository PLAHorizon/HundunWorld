using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Network;
using Horizon.Game.Message.Sync;
using Horizon.Game.Message.Sync.Components;
using Horizon.Game.Sim.Npcs;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 端到端（服务器侧）：**随包发布的那份导出文件** `HundunWorld/Data/Npcs/db_content.json`
/// 装进 DS 之后，世界里的 6 个常驻刷点（5 友好 + 1 敌对）与 GM 刷点补出的模板都能正确登记。
/// <para>
/// 这是"库 → 导出 → 世界"这条链上唯一一份**真实产物**的验收：前面所有用例都是用内存快照搭的，
/// 它们证明不了"导出的文件本身能用"，也证明不了"运营改完库、重新导出之后世界会变"。
/// </para>
/// </summary>
[Collection("monster-content")]
public class NpcShippedContentTests
{
    private readonly ITestOutputHelper _log;

    public NpcShippedContentTests(ITestOutputHelper log) => _log = log;

    private static DsWorldSessionOptions Options() => new()
    {
        ShardId = 0,
        TicksPerSecond = 60,
        SnapshotIntervalTicks = 1,
        EnableAoiFilter = false,
        MaxSessions = 10,
        MaxEntities = 200,
    };

    private static string ShippedContentPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir != null; i++)
        {
            var candidate = Path.Combine(dir.FullName, "HundunWorld", "Data", "Npcs", "db_content.json");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("找不到随包导出的 NPC 内容：HundunWorld/Data/Npcs/db_content.json");
    }

    [Fact]
    public void ShippedExport_SpawnsAllPublishedNpcsWithRealIdentity()
    {
        var path = ShippedContentPath();
        var receipt = NpcContentLoader.LoadFile(path, out var error);
        Assert.NotNull(receipt);
        _log.WriteLine("文件=" + path);
        _log.WriteLine(receipt!.Describe());

        Assert.Equal(0, receipt.ProblemCount);
        // 400003 由 GM 常驻刷点生成，不在普通 NpcSpawnPoint 表中，但模板也必须随包发布。
        Assert.Equal(7, receipt.Templates);
        Assert.Equal(6, receipt.SpawnPoints);
        Assert.Equal(1, receipt.Routes);
        Assert.Equal(1, receipt.LootBindings);

        try
        {
            var world = new DsWorldSession(Options());
            Assert.True(world.AddPlayer(1001, 1001, -20f, 0f, 0f, out var reason), reason);

            var spawned = world.ApplyNpcContentSpawns();
            _log.WriteLine($"spawned={spawned.Spawned} hostile={spawned.SkippedHostile} shard={spawned.SkippedShard} unknown={spawned.SkippedUnknown}");
            Assert.Equal(6, spawned.Spawned);
            Assert.Equal(1, spawned.SkippedHostile);
            Assert.Equal(0, spawned.SkippedShard);
            Assert.Equal(0, spawned.SkippedUnknown);

            var byTemplate = new Dictionary<ulong, NetworkIdentityAuthComponent>();
            var stateOf = new Dictionary<ulong, EntityStateAuthComponent>();

            for (var tick = 0; tick < 10; tick++)
            {
                var result = world.Tick();
                var deltas = result.WorldSnapshot?.Deltas;
                if (deltas == null) continue;
                foreach (var delta in deltas)
                {
                    if (delta.Identity is { } identity) byTemplate[delta.EntityId] = identity;
                    if (delta.State is { } state) stateOf[delta.EntityId] = state;
                }
            }

            // 普通刷点覆盖 1/2/3/400001/400002 友好（Npc）与 500001 敌对（Monster）。
            var seen = new HashSet<int>();
            foreach (var pair in byTemplate)
            {
                var id = pair.Value;
                if (id.TemplateId is not (1 or 2 or 3 or 400001 or 400002 or 500001)) continue;
                seen.Add(id.TemplateId);

                if (id.TemplateId == 500001)
                {
                    Assert.Equal((int)NetworkEntityType.Monster, id.EntityType);
                    Assert.Equal("山贼头目", id.Nickname);
                    Assert.Equal("山贼", id.Title);
                    // 种子写的 32 级（模板），没配刷点覆盖。
                    Assert.True(stateOf.TryGetValue(pair.Key, out var state));
                    Assert.Equal(32, state.Level);
                }
                else
                {
                    Assert.Equal((int)NetworkEntityType.Npc, id.EntityType);
                    // 服务位是“声明位 ∩ 实际内容”：行商/医者没有教学或配方行，训练位会被摘掉（127→79）。
                    var expectedServices = id.TemplateId switch
                    {
                        1 => 127,
                        2 => 7,
                        3 => 79,
                        400001 => 9,
                        400002 => 79,
                        _ => -1,
                    };
                    Assert.True(stateOf.TryGetValue(pair.Key, out var state));
                    Assert.Equal(expectedServices, state.NpcServiceFlags);
                    _log.WriteLine($"npc {id.TemplateId} name={id.Nickname} title={id.Title} svc={state.NpcServiceFlags} posture={state.NpcStandState}");
                }
            }

            Assert.Equal(6, seen.Count);
            Assert.True(NpcContent.TryGetConfig(400003, out _), "GM 刷点使用的 400003 模板必须随包发布");
        }
        finally
        {
            NpcContent.ResetToHardcoded();
        }
    }

    [Fact]
    public void ShippedExport_RoutedMerchantRefreshesInteractionPosition()
    {
        var receipt = NpcContentLoader.LoadFile(ShippedContentPath(), out var error);
        Assert.NotNull(receipt);
        Assert.Equal(0, receipt!.ProblemCount);

        try
        {
            var world = new DsWorldSession(Options());
            Assert.True(world.AddPlayer(1001, 1001, 15008f, 15000f, 1327f, out var reason), reason);
            Assert.Equal(6, world.ApplyNpcContentSpawns().Spawned);

            var registry = new DsEntityRegistry();
            ulong merchantId = 0;
            float spawnX = 0f, spawnY = 0f, spawnZ = 0f;
            var sawLiveMovement = false;
            var sawMovingReport = false;

            for (var tick = 0; tick < 240; tick++)
            {
                var result = world.Tick();
                if (result.EntityDescriptors.Count > 0)
                {
                    var descriptors = new DsEntityDescriptorDto[result.EntityDescriptors.Count];
                    for (var i = 0; i < descriptors.Length; i++)
                        descriptors[i] = DsEntityDescriptorDto.FromCore(result.EntityDescriptors[i]);
                    registry.Apply(new DsEntityDescriptorBatch
                    {
                        ShardId = 0,
                        Descriptors = descriptors,
                    });
                }

                if (merchantId != 0 && world.TryGetMonster(merchantId, out var merchant))
                {
                    var live = merchant.Ai;
                    if (live.X != spawnX || live.Y != spawnY || live.Z != spawnZ)
                        sawLiveMovement = true;

                    foreach (var descriptor in result.EntityDescriptors)
                    {
                        if (descriptor.EntityId != merchantId
                            || descriptor.ScriptedKind != (byte)ScriptedKind.Npc
                            || descriptor.TemplateId != 3) continue;

                        Assert.Equal(live.X, descriptor.X, 3);
                        Assert.Equal(live.Z, descriptor.Y, 3);
                        Assert.Equal(live.Y, descriptor.Z, 3);

                        var verdict = QuestInteractionAuthority.Evaluate(
                            registry, 0, merchantId,
                            QuestInteractionAuthority.ToFlax(live.X, live.Y, live.Z));
                        Assert.True(verdict.Ok, verdict.Reason);
                        if (live.X != spawnX || live.Y != spawnY || live.Z != spawnZ)
                            sawMovingReport = true;
                    }
                }

                foreach (var descriptor in result.EntityDescriptors)
                {
                    if (merchantId != 0
                        || descriptor.ScriptedKind != (byte)ScriptedKind.Npc
                        || descriptor.TemplateId != 3) continue;
                    merchantId = descriptor.EntityId;
                    Assert.True(world.TryGetMonster(merchantId, out var spawnedMerchant));
                    spawnX = spawnedMerchant.Ai.X;
                    spawnY = spawnedMerchant.Ai.Y;
                    spawnZ = spawnedMerchant.Ai.Z;
                }
            }

            Assert.NotEqual(0UL, merchantId);
            Assert.True(sawLiveMovement, "随包商贩配置了路线，DS 权威位置应发生移动");
            Assert.True(sawMovingReport, "DS 必须上送巡游商人移动后的交互坐标");
        }
        finally
        {
            NpcContent.ResetToHardcoded();
        }
    }

    /// <summary>
    /// 随包货架的"商品清单"本身：四家商人共 19 格，买价/收购价/库存都与入库数据一致。
    /// 只断言总条数不够——价格或槽位漂了，玩家看到的仍是另一家店。
    /// </summary>
    [Fact]
    public void ShippedExport_VendorShelvesCarryTheNewGoods()
    {
        var receipt = NpcContentLoader.LoadFile(ShippedContentPath(), out var error);
        Assert.NotNull(receipt);
        Assert.Equal(0, receipt!.ProblemCount);
        Assert.Equal(19, receipt.VendorRows);

        try
        {
            var expected = new Dictionary<int, (int Slot, int Item, long Buy, long Sell, int Stock, int Restock)[]>
            {
                [1] = new[]
                {
                    (0, 700006, 1200L, 300L, 0, 0),
                    (1, 700011, 2400L, 600L, 0, 0),
                    (2, 700032, 600L, 200L, 2, 7200),
                    (3, 910004, 80L, 30L, 0, 0),
                },
                [3] = new[]
                {
                    (0, 91001, 500L, 100L, 3, 3600),
                    (1, 91002, 900L, 180L, 0, 0),
                    (2, 910001, 40L, 15L, 0, 0),
                    (3, 910006, 180L, 60L, 3, 3600),
                },
                [400001] = new[]
                {
                    (0, 700002, 150L, 30L, 0, 0),
                    (1, 50001, 20L, 8L, 0, 0),
                    (2, 50002, 24L, 10L, 0, 0),
                    (3, 700031, 60L, 20L, 0, 0),
                },
                [400002] = new[]
                {
                    (0, 50002, 100L, 75L, 99, 10),
                    (1, 50001, 120L, 80L, 99, 10),
                    (2, 60002, 100000L, 6000L, 7, 10),
                },
                [400003] = new[]
                {
                    (0, 10155, 200L, 100L, 10, 60),
                    (1, 10157, 3000L, 100L, 5, 60),
                    (2, 10160, 56789L, 678L, 6, 60),
                    (3, 10158, 10000L, 1000L, 7, 60),
                },
            };

            foreach (var (npcId, rows) in expected)
            {
                var actual = NpcContent.VendorRows(npcId);
                Assert.Equal(rows.Length, actual.Count);
                for (var i = 0; i < rows.Length; i++)
                {
                    Assert.Equal(rows[i].Slot, actual[i].Slot);
                    Assert.Equal(rows[i].Item, actual[i].ItemId);
                    Assert.Equal(rows[i].Buy, actual[i].BuyPriceOverride);
                    Assert.Equal(rows[i].Sell, actual[i].SellPriceOverride);
                    Assert.Equal(rows[i].Stock, actual[i].StockMax);
                    Assert.Equal(rows[i].Restock, actual[i].RestockSeconds);
                }
            }

            // 服务端能卖不等于客户端能画：商品必须在客户端物品表里。
            // canTrade 是玩家间交易限制，不是 NPC 商店买卖闸门；拾取绑定装备同样可以卖给商人。
            var clientPath = Path.GetFullPath(Path.Combine(
                Path.GetDirectoryName(ShippedContentPath())!, "..", "Items", "client_items.json"));
            Assert.True(File.Exists(clientPath), "客户端物品表缺失：" + clientPath);
            using var clientDoc = JsonDocument.Parse(File.ReadAllText(clientPath));
            var catalog = new HashSet<int>();
            foreach (var item in clientDoc.RootElement.GetProperty("items").EnumerateArray())
                catalog.Add(item.GetProperty("templateId").GetInt32());

            foreach (var (npcId, _) in expected)
            {
                foreach (var row in NpcContent.VendorRows(npcId))
                    Assert.Contains(row.ItemId, catalog);
            }
        }
        finally
        {
            NpcContent.ResetToHardcoded();
        }
    }
}
