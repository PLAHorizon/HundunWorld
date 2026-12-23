using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Horizon.Core.Abstract;
using Horizon.Entities;
using Horizon.Game.Core;
using Horizon.Game.Core.Handlers;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Model.GameModel;
using Horizon.Orleans.Grains;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Orleans;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// §E3 装备实例与协议回归：
/// ① 可穿戴装备入包绝不堆叠（同模板同品质逐件独立实例）；
/// ② 实例字段（词缀/强化/耐久/物品等级/套装）穿卸往返不丢，穿上即绑；
/// ③ EquipVersion 在穿/卸/镶嵌成功时递增，随回执与快照下发；
/// ④ OperationId 幂等重放返回同一裁决、不重复搬运；
/// ⑤ 网关回执回填 RejectCode/Reasons/EquipVersion/OperationId，成功主动推送两份快照。
/// </summary>
public class EquipmentInstanceProtocolTests
{
    // ---------------- Grain 夹具 ----------------

    private static ItemTemplateEntity Tpl(
        int id, int inventoryType, int itemType = 1, int itemLevel = 20, int setId = 920001,
        int durability = 100, int bindType = 2)
        => new()
        {
            Id = id,
            ItemName = $"模板{id}",
            ItemType = itemType,
            InventoryType = inventoryType,
            ItemLevel = itemLevel,
            SetId = setId > 0 ? setId : null,
            Durability = durability,
            BindType = bindType,
            BaseQuality = 1,
            MaxStack = 1,
        };

    private static InventoryGrain CreateGrain(InventoryState state, params ItemTemplateEntity[] templates)
    {
        var logger = new Mock<ILogger<InventoryGrain>>();
        var persistent = new Mock<IPersistentState<InventoryState>>();
        persistent.SetupGet(s => s.State).Returns(state);

        var templateContext = new Mock<IDataContext<GameEntityContext, ItemTemplateEntity, int>>(MockBehavior.Loose);
        templateContext
            .Setup(c => c.QueryAsync(It.IsAny<Expression<Func<ItemTemplateEntity, bool>>>(), It.IsAny<bool>()))
            .Returns((Expression<Func<ItemTemplateEntity, bool>> predicate, bool _) =>
                Task.FromResult(templates.AsQueryable().Where(predicate)));

        return new InventoryGrain(logger.Object, persistent.Object, templateContext.Object);
    }

    private static InventoryState StateWith(params ItemInfo[] items)
    {
        var state = new InventoryState { Capacity = 50 };
        foreach (var item in items) state.Items[item.ItemId] = item;
        return state;
    }

    private static EquipCharacterFactsInfo Who(int level = 60)
        => new() { Resolved = true, Level = level, Agility = 99, Strength = 99, Constitution = 99, Intelligence = 99 };

    private static ItemInfo InstancedItem(long id, int templateId)
        => new()
        {
            ItemId = id,
            Count = 1,
            TemplateId = templateId,
            Name = $"装备{templateId}",
            EnhanceLevel = 3,
            Durability = 77,
            ItemLevel = 25,
            SetId = 920001,
            IsBound = false,
            Affixes = new List<ItemAffixLine>
            {
                new() { AffixId = 5, StatType = 6, Value = 12 },   // Attack +12
                new() { AffixId = 8, StatType = 14, Value = 30 },  // MaxHealth +30
            },
        };

    // ---------------- ① 入包不堆叠 ----------------

    [Fact]
    public async Task AddItem_Equippable_SameTemplateCreatesSeparateInstances_WithInstanceFields()
    {
        var state = new InventoryState { Capacity = 50 };
        var grain = CreateGrain(state, Tpl(10101, inventoryType: 9, itemType: 0, itemLevel: 20, setId: 920001, durability: 120));

        Assert.True(await grain.AddItemAsync(10101, 2, 0));

        Assert.Equal(2, state.Items.Count);
        Assert.All(state.Items.Values, item =>
        {
            Assert.Equal(10101, item.TemplateId);
            Assert.Equal(1, item.Count);          // 绝不合并 Count
            Assert.Equal(20, item.ItemLevel);
            Assert.Equal(920001, item.SetId);
            Assert.Equal(120, item.Durability);
            Assert.Equal(0, item.EnhanceLevel);
        });
        Assert.Equal(2, state.Items.Values.Select(i => i.ItemId).Distinct().Count());
    }

    [Fact]
    public async Task AddItem_Equippable_WhenNotEnoughSpace_RejectsWholeGrant()
    {
        var state = new InventoryState { Capacity = 1 };
        var grain = CreateGrain(state, Tpl(10101, inventoryType: 9, itemType: 0));

        Assert.False(await grain.AddItemAsync(10101, 2, 0));
        Assert.Empty(state.Items);
    }

    // ---------------- ② 实例字段往返 + 穿上即绑 ----------------

    [Fact]
    public async Task Equip_Unequip_RoundTripsInstanceFields_AndBindsOnEquip()
    {
        var state = StateWith(InstancedItem(1, 10101));
        var grain = CreateGrain(state, Tpl(10101, inventoryType: 9, itemType: 0));

        var equipped = await grain.EquipItemWithResultAsync(1, 8, Who(), "op-equip-1");
        Assert.True(equipped.Ok);
        Assert.Equal(1, equipped.EquipVersion);

        Assert.True(state.EquippedItemDetails.TryGetValue(8, out var onBody));
        Assert.True(onBody!.IsBound);                  // 穿上即绑
        Assert.Equal(3, onBody.EnhanceLevel);
        Assert.Equal(77, onBody.Durability);
        Assert.Equal(25, onBody.ItemLevel);
        Assert.Equal(920001, onBody.SetId);
        Assert.Equal(2, onBody.Affixes.Count);
        Assert.Equal(6, onBody.Affixes[0].StatType);
        Assert.Equal(12, onBody.Affixes[0].Value);

        var unequipped = await grain.UnequipItemWithResultAsync(8, "op-unequip-1");
        Assert.True(unequipped.Ok);
        Assert.Equal(2, unequipped.EquipVersion);

        Assert.True(state.Items.TryGetValue(1, out var backInBag));
        Assert.Equal(1, backInBag!.Count);
        Assert.True(backInBag.IsBound);                // 绑定态卸下后保留
        Assert.Equal(3, backInBag.EnhanceLevel);
        Assert.Equal(77, backInBag.Durability);
        Assert.Equal(25, backInBag.ItemLevel);
        Assert.Equal(920001, backInBag.SetId);
        Assert.Equal(2, backInBag.Affixes.Count);
        Assert.Equal(30, backInBag.Affixes[1].Value);
    }

    // ---------------- ③ EquipVersion ----------------

    [Fact]
    public async Task EquipVersion_IncrementsOnEquipUnequipAndSocket_AndSnapshotsExposeIt()
    {
        var state = StateWith(
            InstancedItem(10, 10101),
            new ItemInfo { ItemId = 11, TemplateId = 60001, Count = 1, Name = "金锐珠", Gems = new List<int>() });
        state.Items[10].Gems = new List<int> { -1 };
        var grain = CreateGrain(state, Tpl(10101, inventoryType: 9, itemType: 0));

        Assert.Equal(0, await grain.GetEquipVersionAsync());

        Assert.True((await grain.EquipItemWithResultAsync(10, 8, Who(), "")).Ok);
        Assert.Equal(1, await grain.GetEquipVersionAsync());

        var snapshot = await grain.GetEquippedSnapshotAsync();
        Assert.Equal(1, snapshot.EquipVersion);
        Assert.True(snapshot.Slots.ContainsKey(8));

        var inv = await grain.GetInventoryAsync();
        Assert.Equal(1, inv.EquipVersion);

        // 镶嵌成功同样推进版本（已穿装备按实例 ID 定位）。
        var (socketOk, _, _) = await grain.SocketGemAsync(10, 0, 60001);
        Assert.True(socketOk);
        Assert.Equal(2, await grain.GetEquipVersionAsync());

        Assert.True((await grain.UnequipItemWithResultAsync(8, "")).Ok);
        Assert.Equal(3, await grain.GetEquipVersionAsync());
    }

    // ---------------- ④ OperationId 幂等 ----------------

    [Fact]
    public async Task Equip_SameOperationIdReplay_ReturnsSameVerdict_WithoutMovingAgain()
    {
        var state = StateWith(InstancedItem(1, 10101));
        var grain = CreateGrain(state, Tpl(10101, inventoryType: 9, itemType: 0));

        var first = await grain.EquipItemWithResultAsync(1, 8, Who(), "dup-op-1");
        Assert.True(first.Ok);
        Assert.Equal(1, first.EquipVersion);
        Assert.Equal(1, state.EquippedItems[8]);

        // 重放：必须回同一裁决、版本不再递增、不重复搬运（背包里已经没这件也不应报 NotOwned）。
        var replay = await grain.EquipItemWithResultAsync(1, 8, Who(), "dup-op-1");
        Assert.True(replay.Ok);
        Assert.Equal(8, replay.TargetSlot);
        Assert.Equal(first.EquipVersion, replay.EquipVersion);
        Assert.Equal(1, state.EquipVersion);
        Assert.Equal(1, state.EquippedItems[8]);
        Assert.False(state.Items.ContainsKey(1));
    }

    [Fact]
    public async Task EquipByTemplate_ReplayAfterEquipped_StillReturnsRecordedSuccess()
    {
        var state = StateWith(InstancedItem(1, 10101));
        var grain = CreateGrain(state, Tpl(10101, inventoryType: 9, itemType: 0));

        var first = await grain.EquipByTemplateWithResultAsync(10101, 8, Who(), "dup-op-tpl");
        Assert.True(first.Ok);
        Assert.Equal(1, first.EquipVersion);

        // 物品已离开背包；同 opId 重放必须在"按模板解析实例"之前命中日志。
        var replay = await grain.EquipByTemplateWithResultAsync(10101, 8, Who(), "dup-op-tpl");
        Assert.True(replay.Ok);
        Assert.Equal(first.EquipVersion, replay.EquipVersion);
        Assert.Equal(1, state.EquipVersion);
        Assert.Equal(1, state.EquippedItems[8]);
    }

    [Fact]
    public async Task Unequip_FailureReplay_ReturnsSameRejectCode_WithoutStateChange()
    {
        var grain = CreateGrain(new InventoryState { Capacity = 50 });

        var first = await grain.UnequipItemWithResultAsync(2, "dup-op-fail");
        Assert.False(first.Ok);
        Assert.Equal((int)Horizon.Game.Sim.Items.EquipReject.SlotEmpty, first.Code);
        Assert.Equal(0, first.EquipVersion);

        var replay = await grain.UnequipItemWithResultAsync(2, "dup-op-fail");
        Assert.Equal(first.Code, replay.Code);
        Assert.Equal(0, replay.EquipVersion);
    }

    // ---------------- ⑤ 网关协议与主动推送 ----------------

    [Fact]
    public async Task Handler_Success_ReturnsVersionAndOperationId_PushesBothSnapshots()
    {
        const ulong characterId = 8001UL;
        const long itemId = 501;
        const int slot = 8;

        var inventory = new Mock<IInventoryGrain>(MockBehavior.Loose);
        inventory.Setup(g => g.EquipItemWithResultAsync(itemId, slot, It.IsAny<EquipCharacterFactsInfo>(), "op-http-1"))
            .ReturnsAsync(new EquipVerdictInfo { Code = 0, TargetSlot = slot, EvictSlot = -1, EquipVersion = 5 });
        inventory.Setup(g => g.GetInventoryAsync())
            .ReturnsAsync(new InventoryInfo { Capacity = 540, EquipVersion = 5 });
        inventory.Setup(g => g.GetEquippedSnapshotAsync())
            .ReturnsAsync(new EquipSnapshotInfo
            {
                EquipVersion = 5,
                Slots = new Dictionary<int, ItemInfo>
                {
                    [slot] = new ItemInfo
                    {
                        ItemId = itemId, TemplateId = 10101, Count = 1, Quality = 1, Name = "铁剑",
                        ItemLevel = 20, SetId = 920001, EnhanceLevel = 2, Durability = 88,
                        Affixes = new List<ItemAffixLine> { new() { AffixId = 3, StatType = 6, Value = 9 } },
                    },
                },
            });

        var character = new Mock<ICharacterGrain>();
        character.Setup(c => c.GetCombatProfileSnapshotAsync())
            .ReturnsAsync(new CharacterAttributeRefreshResponse { Success = true, Level = 60 });
        character.Setup(c => c.RefreshCombatProfileAsync()).Returns(Task.CompletedTask);
        // E4：网关从 CharacterGrain 取权威贡献快照回填协议（与结算同源）。
        character.Setup(c => c.GetEquipmentContributionAsync()).ReturnsAsync(new EquipmentContributionInfo
        {
            EquipVersion = 5,
            Totals = new EquipmentTotalsInfo
            {
                PhysicalAttack = 60,
                ElementAttack = new[] { 1, 2, 3, 4, 5 },
                Stats = { new EquipStatEntry { Type = 6, Value = 60 } },
            },
            SetTiers =
            {
                new EquipSetTierInfo
                {
                    SetId = 920001,
                    Pieces = 3,
                    ActiveTierPieces = { 3 },
                    Stats = { new EquipStatEntry { Type = 6, Value = 20 } },
                },
            },
            Pieces =
            {
                new EquipPieceContributionInfo
                {
                    Slot = slot, TemplateId = 10101, SetId = 920001,
                    Stats = { new EquipStatEntry { Type = 6, Value = 60 } },
                    SocketBonusActive = true, CompatibleGemCount = 1,
                },
            },
        });

        var wallet = new Mock<ICurrencyGrain>();
        wallet.Setup(w => w.GetBalanceAsync(It.IsAny<int>())).ReturnsAsync(777L);

        var cluster = new Mock<IClusterClient>(MockBehavior.Loose);
        cluster.Setup(c => c.GetGrain<IInventoryGrain>(It.IsAny<Guid>(), It.IsAny<string>())).Returns(inventory.Object);
        cluster.Setup(c => c.GetGrain<ICharacterGrain>(It.IsAny<long>(), It.IsAny<string>())).Returns(character.Object);
        cluster.Setup(c => c.GetGrain<ICurrencyGrain>(It.IsAny<long>(), It.IsAny<string>())).Returns(wallet.Object);

        // E4：穿卸成功通知 DS 立即重拉权威属性（kind=20，带递增后的装备版本）。
        var progress = new Mock<Horizon.Game.Core.Sim.Server.IPlayerProgressNotifier>(MockBehavior.Loose);

        var invPush = new List<RoleInventorySyncMessage>();
        var eqPush = new List<RoleEquipmentSyncMessage>();
        var push = new Mock<IPlayerPushService>(MockBehavior.Loose);
        push.Setup(p => p.PushAsync(It.IsAny<RoleInventorySyncMessage>(), It.IsAny<IReadOnlyCollection<ulong>>()))
            .Callback<RoleInventorySyncMessage, IReadOnlyCollection<ulong>>((m, _) => invPush.Add(m))
            .Returns(Task.CompletedTask);
        push.Setup(p => p.PushAsync(It.IsAny<RoleEquipmentSyncMessage>(), It.IsAny<IReadOnlyCollection<ulong>>()))
            .Callback<RoleEquipmentSyncMessage, IReadOnlyCollection<ulong>>((m, _) => eqPush.Add(m))
            .Returns(Task.CompletedTask);

        var handler = new ItemHandler(NullLogger<MessageHandlerBase>.Instance, cluster.Object, null!, push.Object, progress.Object);
        var packet = new HorizonMessagePacket
        {
            Header = new MessageHeader { MessageType = MessageType.EquipItem, ServiceType = ServiceType.Game, CharacterId = (long)characterId },
            Body = new EquipItemMessage
            {
                CharacterId = characterId, ItemId = itemId, Slot = slot, OperationId = "op-http-1",
            },
        };

        var (_, responsePacket) = await handler.RouteHandlerAsync(packet);
        var response = Assert.IsType<EquipItemMessage>(responsePacket.Body);
        Assert.True(response.Success);
        Assert.Equal("op-http-1", response.OperationId);
        Assert.Equal(0, response.RejectCode);
        Assert.Equal(5, response.EquipVersion);

        // 主动推送两份快照，且带同一版本号与实例字段。
        var inv = Assert.Single(invPush);
        Assert.Equal(characterId, inv.CharacterId);
        Assert.True(inv.Success);
        Assert.Equal(5, inv.EquipVersion);
        Assert.Equal(777L, inv.Gold);

        var eq = Assert.Single(eqPush);
        Assert.Equal(characterId, eq.CharacterId);
        Assert.True(eq.Success);
        Assert.Equal(5, eq.Version);
        var entry = Assert.Single(eq.Entries);
        Assert.Equal(slot, entry.Slot);
        Assert.Equal(itemId, entry.ItemId);
        Assert.Equal(10101, entry.TemplateId);
        Assert.Equal(20, entry.ItemLevel);
        Assert.Equal(920001, entry.SetId);
        Assert.Equal(2, entry.EnhanceLevel);
        Assert.Equal(88, entry.Durability);
        Assert.Single(entry.Affixes);

        // E4：贡献明细/套装档/汇总随快照下发，且与结算同源。
        Assert.NotNull(entry.Contribution);
        Assert.Equal(slot, entry.Contribution!.Slot);
        Assert.Single(entry.Contribution.Stats);
        Assert.Equal(60, entry.Contribution.Stats[0].Value);
        Assert.True(entry.Contribution.SocketBonusActive);
        Assert.Equal(60, eq.Totals!.PhysicalAttack);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, eq.Totals.ElementAttack);
        var setTier = Assert.Single(eq.SetTiers);
        Assert.Equal(920001, setTier.SetId);
        Assert.Equal(3, setTier.Pieces);
        Assert.Contains(3, setTier.ActiveTierPieces);

        // 成功穿卸必须通知 DS 用递增后的版本号立即重拉（kind=20 通道）。
        progress.Verify(p => p.NotifyCharacterStatsRefresh((long)characterId, 5), Times.Once);
    }

    [Fact]
    public async Task Handler_Failure_DoesNotPush_AndCarriesStructuredReasons()
    {
        const ulong characterId = 8002UL;
        const long itemId = 502;
        const int slot = 8;

        var inventory = new Mock<IInventoryGrain>(MockBehavior.Loose);
        inventory.Setup(g => g.EquipItemWithResultAsync(itemId, slot, It.IsAny<EquipCharacterFactsInfo>(), "op-http-2"))
            .ReturnsAsync(new EquipVerdictInfo
            {
                Code = (int)Horizon.Game.Sim.Items.EquipReject.LevelTooLow,
                Text = "等级不足（需要 20，当前 15）",
                TargetSlot = -1,
                EvictSlot = -1,
                EquipVersion = 4,
                Reasons = { new EquipReasonInfo { Kind = 1, Required = 20, Current = 15 } },
            });

        var character = new Mock<ICharacterGrain>();
        character.Setup(c => c.GetCombatProfileSnapshotAsync())
            .ReturnsAsync(new CharacterAttributeRefreshResponse { Success = true, Level = 15 });

        var cluster = new Mock<IClusterClient>(MockBehavior.Loose);
        cluster.Setup(c => c.GetGrain<IInventoryGrain>(It.IsAny<Guid>(), It.IsAny<string>())).Returns(inventory.Object);
        cluster.Setup(c => c.GetGrain<ICharacterGrain>(It.IsAny<long>(), It.IsAny<string>())).Returns(character.Object);

        var push = new Mock<IPlayerPushService>(MockBehavior.Loose);
        var handler = new ItemHandler(NullLogger<MessageHandlerBase>.Instance, cluster.Object, null!, push.Object);
        var packet = new HorizonMessagePacket
        {
            Header = new MessageHeader { MessageType = MessageType.EquipItem, ServiceType = ServiceType.Game, CharacterId = (long)characterId },
            Body = new EquipItemMessage
            {
                CharacterId = characterId, ItemId = itemId, Slot = slot, OperationId = "op-http-2",
            },
        };

        var (_, responsePacket) = await handler.RouteHandlerAsync(packet);
        var response = Assert.IsType<EquipItemMessage>(responsePacket.Body);
        Assert.False(response.Success);
        Assert.Equal((int)Horizon.Game.Sim.Items.EquipReject.LevelTooLow, response.RejectCode);
        Assert.Equal(4, response.EquipVersion);
        Assert.Equal("op-http-2", response.OperationId);
        var reason = Assert.Single(response.Reasons);
        Assert.Equal(1, reason.Kind);
        Assert.Equal(20, reason.Required);
        Assert.Equal(15, reason.Current);

        push.Verify(p => p.PushAsync(It.IsAny<RoleEquipmentSyncMessage>(), It.IsAny<IReadOnlyCollection<ulong>>()), Times.Never);
        push.Verify(p => p.PushAsync(It.IsAny<RoleInventorySyncMessage>(), It.IsAny<IReadOnlyCollection<ulong>>()), Times.Never);
    }
}
