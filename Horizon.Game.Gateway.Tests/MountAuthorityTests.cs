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
using Horizon.Orleans.Grains.Mounts;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging.Abstractions;
using MemoryPack;
using Moq;
using Orleans;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

public class MountAuthorityTests
{
    private const long Owner = 88001;
    private const long RequestId = 9127;

    [Fact]
    public void Protocol_RoundTripsSnapshotAndRequestCorrelation()
    {
        var original = new MountSyncMessage
        {
            CharacterId = (ulong)Owner,
            Operation = MountOperation.Ride,
            MountTemplateId = 1001,
            AppearanceId = "frost",
            Success = true,
            Message = "乘骑成功",
            RequestId = RequestId,
            Snapshot = new MountSnapshotData
            {
                Revision = 7,
                OwnedCount = 1,
                ActiveMountTemplateId = 1001,
                ActiveMountName = "踏雪乌骓",
                SpeedBonusBps = 4500,
                Mounts = new List<MountEntryData>
                {
                    new()
                    {
                        TemplateId = 1001, Name = "踏雪乌骓", Grade = "地阶", Category = "坐骑",
                        Level = 3, MaxLevel = 10, SpeedBonusBps = 4500, HealthBonusBps = 800,
                        EvasionBonus = 12, CanFly = false, Owned = true, Active = true,
                        Lore = "踏雪寻梅", Acquisition = "初始坐骑", SkillName = "踏雪无痕",
                        SkillDescription = "雪地不留蹄印", AppearanceId = "frost",
                        Appearances = new List<MountAppearanceData>
                        {
                            new() { Id = "frost", Name = "霜蹄", Color = "#B9D5CF" },
                        },
                    },
                },
            },
        };

        var restored = MemoryPackSerializer.Deserialize<MountSyncMessage>(
            MemoryPackSerializer.Serialize(original))!;

        Assert.Equal(MessageType.MountSync, restored.Type);
        Assert.Equal(ServiceType.Game, restored.ServiceType);
        Assert.Equal(RequestId, restored.RequestId);
        Assert.Equal(original.CharacterId, restored.CharacterId);
        Assert.Equal(MountOperation.Ride, restored.Operation);
        Assert.Equal(1001, restored.MountTemplateId);
        Assert.Equal("frost", restored.AppearanceId);
        Assert.True(restored.Success);
        Assert.Equal("乘骑成功", restored.Message);
        Assert.Equal(7, restored.Snapshot.Revision);
        Assert.Equal(1, restored.Snapshot.OwnedCount);
        Assert.Equal(1001, restored.Snapshot.ActiveMountTemplateId);
        Assert.Equal("踏雪乌骓", restored.Snapshot.ActiveMountName);
        Assert.Equal(4500, restored.Snapshot.SpeedBonusBps);
        var mount = Assert.Single(restored.Snapshot.Mounts);
        Assert.Equal(3, mount.Level);
        Assert.Equal(10, mount.MaxLevel);
        Assert.Equal(800, mount.HealthBonusBps);
        Assert.Equal(12, mount.EvasionBonus);
        Assert.True(mount.Owned);
        Assert.True(mount.Active);
        Assert.Equal("踏雪无痕", mount.SkillName);
        Assert.Equal("雪地不留蹄印", mount.SkillDescription);
        var appearance = Assert.Single(mount.Appearances);
        Assert.Equal("frost", appearance.Id);
        Assert.Equal("#B9D5CF", appearance.Color);
    }

    [Fact]
    public void Protocol_UsesUniqueStableNetworkAndUnionTags()
    {
        var registration = typeof(MessageUnion)
            .GetCustomAttributes(typeof(MemoryPackUnionAttribute), false)
            .Cast<MemoryPackUnionAttribute>()
            .Single(a => a.Type == typeof(MountSyncMessage));
        Assert.Equal(272, (int)registration.Tag);

        var network = typeof(MountSyncMessage).GetCustomAttributes(typeof(NetworkMessageAttribute), false)
            .Cast<NetworkMessageAttribute>().Single();
        Assert.Equal(272, network.Tag);
        Assert.Equal((int)MessageType.MountSync, 1674);
        Assert.Equal(1, typeof(MessageUnion).GetCustomAttributes(typeof(MemoryPackUnionAttribute), false)
            .Cast<MemoryPackUnionAttribute>().Count(a => (int)a.Tag == 272));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Owner + 1)]
    public async Task Handler_RejectsInvalidOrSpoofedIdentityBeforeGrainAccess(ulong headerCharacterId)
    {
        var cluster = new Mock<IClusterClient>(MockBehavior.Strict);
        var handler = new MountHandler(NullLogger<MessageHandlerBase>.Instance, cluster.Object, null!);
        var request = new MountSyncMessage { CharacterId = (ulong)Owner, Operation = MountOperation.Ride, MountTemplateId = 1001 };

        var result = await handler.RouteHandlerAsync(Packet(request, headerCharacterId));

        var response = Assert.IsType<MountSyncMessage>(result.MessagePacket.Body);
        Assert.False(response.Success);
        cluster.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handler_ForwardsCommandAndRequestIdToOwnerGrain()
    {
        var grain = new Mock<IMountGrain>(MockBehavior.Strict);
        grain.Setup(g => g.ExecuteAsync(MountOperation.SelectAppearance, 1001, "frost", RequestId))
            .ReturnsAsync(new MountSyncMessage { CharacterId = (ulong)Owner, Success = true, RequestId = RequestId });
        var cluster = new Mock<IClusterClient>(MockBehavior.Strict);
        cluster.Setup(c => c.GetGrain<IMountGrain>(Owner, It.IsAny<string>())).Returns(grain.Object);
        var handler = new MountHandler(NullLogger<MessageHandlerBase>.Instance, cluster.Object, null!);
        var request = new MountSyncMessage
        {
            CharacterId = (ulong)Owner, Operation = MountOperation.SelectAppearance,
            MountTemplateId = 1001, AppearanceId = "frost", RequestId = RequestId,
        };

        var result = await handler.RouteHandlerAsync(Packet(request, (ulong)Owner));

        Assert.True(result.IsSuccess);
        Assert.Equal(RequestId, Assert.IsType<MountSyncMessage>(result.MessagePacket.Body).RequestId);
        grain.VerifyAll();
    }

    [Fact]
    public async Task NewRoster_GrantsOnlyEnabledStartersAndReturnsCompleteCatalog()
    {
        var h = new Harness();

        var response = await h.Grain.ExecuteAsync(MountOperation.Snapshot, requestId: RequestId);

        Assert.True(response.Success);
        Assert.Equal(RequestId, response.RequestId);
        Assert.Equal(1, response.Snapshot.Revision);
        Assert.Equal(2, response.Snapshot.OwnedCount);
        Assert.Equal(0, response.Snapshot.ActiveMountTemplateId);
        Assert.Equal(0, response.Snapshot.SpeedBonusBps);
        Assert.Equal(new[] { 1001, 1002, 1003 }, response.Snapshot.Mounts.Select(x => x.TemplateId));
        Assert.Equal(new[] { true, true, false }, response.Snapshot.Mounts.Select(x => x.Owned));
        Assert.All(response.Snapshot.Mounts, x => Assert.False(x.Active));
        Assert.Single(h.Rosters);
        Assert.Equal("1001,1002", h.Rosters[0].OwnedTemplateIdsCsv);
    }

    [Fact]
    public async Task Ride_RejectsUnownedWithoutWritingOrChangingActiveMount()
    {
        var h = new Harness();
        await h.Grain.ExecuteAsync(MountOperation.Snapshot);
        h.RostersWriteSucceeds = true;
        h.RosterStore.Invocations.Clear();

        var response = await h.Grain.ExecuteAsync(MountOperation.Ride, 1003, requestId: RequestId);

        Assert.False(response.Success);
        Assert.Equal(RequestId, response.RequestId);
        Assert.Equal(0, response.Snapshot.ActiveMountTemplateId);
        Assert.Equal(0, response.Snapshot.SpeedBonusBps);
        h.RosterStore.Verify(r => r.UpdateAsync(It.IsAny<MountRosterEntity>(), It.IsAny<long>()), Times.Never);
    }

    [Fact]
    public async Task RideAndDismount_AreSingleActiveIdempotentAndPersisted()
    {
        var h = new Harness();
        await h.Grain.ExecuteAsync(MountOperation.Snapshot);

        var first = await h.Grain.ExecuteAsync(MountOperation.Ride, 1001);
        var repeated = await h.Grain.ExecuteAsync(MountOperation.Ride, 1001);
        var second = await h.Grain.ExecuteAsync(MountOperation.Ride, 1002);
        var dismounted = await h.Grain.ExecuteAsync(MountOperation.Dismount);
        var repeatedDismount = await h.Grain.ExecuteAsync(MountOperation.Dismount);

        Assert.True(first.Success);
        Assert.Equal(2, first.Snapshot.Revision);
        Assert.Equal(1001, first.Snapshot.ActiveMountTemplateId);
        Assert.Equal(4500, first.Snapshot.SpeedBonusBps);
        Assert.Single(first.Snapshot.Mounts.Where(x => x.Active));
        Assert.Equal(2, repeated.Snapshot.Revision);
        Assert.Equal(3, second.Snapshot.Revision);
        Assert.Equal(1002, second.Snapshot.ActiveMountTemplateId);
        Assert.Single(second.Snapshot.Mounts.Where(x => x.Active));
        Assert.Equal(4, dismounted.Snapshot.Revision);
        Assert.Equal(0, dismounted.Snapshot.ActiveMountTemplateId);
        Assert.Equal(0, dismounted.Snapshot.SpeedBonusBps);
        Assert.Equal(4, repeatedDismount.Snapshot.Revision);
        Assert.Equal(0, Assert.Single(h.Rosters).ActiveTemplateId);
        Assert.Equal(4, Assert.Single(h.Rosters).Revision);
    }

    [Fact]
    public async Task Appearance_RejectsForeignSelectionAndPersistsValidChoiceAcrossReload()
    {
        var h = new Harness();
        await h.Grain.ExecuteAsync(MountOperation.Snapshot);

        var foreign = await h.Grain.ExecuteAsync(MountOperation.SelectAppearance, 1001, "jade");
        var unowned = await h.Grain.ExecuteAsync(MountOperation.SelectAppearance, 1003, "red");
        var valid = await h.Grain.ExecuteAsync(MountOperation.SelectAppearance, 1001, "frost");
        var repeated = await h.Grain.ExecuteAsync(MountOperation.SelectAppearance, 1001, "frost");
        var reloaded = await h.ReloadGrain().ExecuteAsync(MountOperation.Snapshot);

        Assert.False(foreign.Success);
        Assert.False(unowned.Success);
        Assert.True(valid.Success);
        Assert.Equal(2, valid.Snapshot.Revision);
        Assert.Equal("frost", valid.Snapshot.Mounts.Single(x => x.TemplateId == 1001).AppearanceId);
        Assert.Equal(2, repeated.Snapshot.Revision);
        Assert.Equal("frost", reloaded.Snapshot.Mounts.Single(x => x.TemplateId == 1001).AppearanceId);
        Assert.Contains("\"1001\":\"frost\"", Assert.Single(h.Rosters).SelectedAppearancesJson);
    }

    [Fact]
    public async Task WriteFailure_ReturnsStoredStateAndNeverReportsSuccess()
    {
        var h = new Harness();
        await h.Grain.ExecuteAsync(MountOperation.Snapshot);
        h.RostersWriteSucceeds = false;

        var response = await h.Grain.ExecuteAsync(MountOperation.Ride, 1001);

        Assert.False(response.Success);
        Assert.Equal("坐骑状态写入失败", response.Message);
        Assert.Equal(1, response.Snapshot.Revision);
        Assert.Equal(0, response.Snapshot.ActiveMountTemplateId);
        Assert.Equal(0, Assert.Single(h.Rosters).ActiveTemplateId);
        Assert.Equal(1, Assert.Single(h.Rosters).Revision);
    }

    [Fact]
    public async Task StaleActiveOwnership_IsClearedAndPersisted()
    {
        var h = new Harness();
        h.Rosters.Add(new MountRosterEntity
        {
            Id = Owner, OwnerCharacterId = Owner, OwnedTemplateIdsCsv = "1001",
            ActiveTemplateId = 1003, Revision = 9, IsValid = true,
        });

        var response = await h.Grain.ExecuteAsync(MountOperation.Snapshot);

        Assert.True(response.Success);
        Assert.Equal(0, response.Snapshot.ActiveMountTemplateId);
        Assert.Equal(10, response.Snapshot.Revision);
        Assert.Equal(0, Assert.Single(h.Rosters).ActiveTemplateId);
    }

    [Fact]
    public async Task InvalidOperation_DoesNotTouchStorage()
    {
        var h = new Harness();

        var response = await h.Grain.ExecuteAsync((MountOperation)255, requestId: RequestId);

        Assert.False(response.Success);
        Assert.Equal(RequestId, response.RequestId);
        h.Templates.VerifyNoOtherCalls();
        h.RosterStore.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(-100, 0)]
    [InlineData(4500, 4500)]
    [InlineData(20000, 10000)]
    public async Task ActiveSpeedBonus_IsClampedBeforeLeavingAuthority(int configured, int expected)
    {
        var h = new Harness();
        h.TemplatesList.Single(x => x.Id == 1001).SpeedBonusBps = configured;
        await h.Grain.ExecuteAsync(MountOperation.Snapshot);

        var response = await h.Grain.ExecuteAsync(MountOperation.Ride, 1001);

        Assert.Equal(expected, response.Snapshot.SpeedBonusBps);
        Assert.Equal(expected, response.Snapshot.Mounts.Single(x => x.Active).SpeedBonusBps);
    }

    [Theory]
    [InlineData(true, 4500, 1.45f)]
    [InlineData(false, 4500, 1f)]
    [InlineData(true, -100, 1f)]
    [InlineData(true, 20000, 2f)]
    public void MovementMultiplier_RequiresAcceptedCurrentCharacterSnapshot(bool accepted, int bonus, float expected)
    {
        var snapshot = new MountSnapshotData { SpeedBonusBps = bonus };
        Assert.Equal(expected, HundunWorld.Game.Network.MountMovementRules.Multiplier(
            snapshot, (ulong)Owner, (ulong)Owner, accepted));
    }

    [Fact]
    public void MovementMultiplier_RejectsAnotherCharactersSnapshot()
    {
        var snapshot = new MountSnapshotData { SpeedBonusBps = 4500 };
        Assert.Equal(1f, HundunWorld.Game.Network.MountMovementRules.Multiplier(
            snapshot, (ulong)Owner, (ulong)Owner + 1, true));
        Assert.Equal(1f, HundunWorld.Game.Network.MountMovementRules.Multiplier(
            snapshot, (ulong)Owner, 0, true));
    }

    private static HorizonMessagePacket Packet(MessageUnion body, ulong headerCharacterId) => new()
    {
        Header = new MessageHeader
        {
            MessageType = body.Type,
            ServiceType = ServiceType.Game,
            CharacterId = headerCharacterId,
        },
        Body = body,
    };

    private static MountTemplateEntity Template(int id, bool starter, bool enabled = true, int sort = 0) => new()
    {
        Id = id, Name = $"坐骑{id}", Grade = "地阶", Category = "坐骑", Level = 1, MaxLevel = 10,
        SpeedBonusBps = id == 1001 ? 4500 : 3200, HealthBonusBps = 800, EvasionBonus = 12,
        StarterGrant = starter, SortOrder = sort, Enabled = enabled, IsValid = true,
        Lore = "描述", Acquisition = starter ? "初始坐骑" : "兑换码获取",
        SkillName = "技能", SkillDescription = "技能说明",
        AppearancesJson = id == 1001
            ? "[{\"Id\":\"night\",\"Name\":\"原色\",\"Color\":\"#163D43\"},{\"Id\":\"frost\",\"Name\":\"霜蹄\",\"Color\":\"#B9D5CF\"}]"
            : id == 1002 ? "[{\"Id\":\"jade\",\"Name\":\"青莲\",\"Color\":\"#43847C\"}]"
            : "[{\"Id\":\"red\",\"Name\":\"赤焰\",\"Color\":\"#A84F3F\"}]",
    };

    private static MountRosterEntity Clone(MountRosterEntity row) => new()
    {
        Id = row.Id, OwnerCharacterId = row.OwnerCharacterId,
        OwnedTemplateIdsCsv = row.OwnedTemplateIdsCsv, ActiveTemplateId = row.ActiveTemplateId,
        SelectedAppearancesJson = row.SelectedAppearancesJson, Revision = row.Revision,
        IsValid = row.IsValid, GameId = row.GameId, AreaId = row.AreaId, ServerId = row.ServerId,
        GameUserId = row.GameUserId,
    };

    private sealed class Harness
    {
        public List<MountTemplateEntity> TemplatesList = new()
        {
            Template(1003, false, sort: 30), Template(1001, true, sort: 10),
            Template(1004, true, enabled: false, sort: 40), Template(1002, true, sort: 20),
        };
        public List<MountRosterEntity> Rosters = new();
        public Mock<IDataContext<GameEntityContext, MountTemplateEntity, int>> Templates = new();
        public Mock<IDataContext<GameEntityContext, MountRosterEntity, long>> RosterStore = new();
        public bool RostersWriteSucceeds = true;
        public MountGrain Grain;

        public Harness()
        {
            Templates.Setup(t => t.QueryAsync(It.IsAny<Expression<Func<MountTemplateEntity, bool>>>(), It.IsAny<bool>()))
                .ReturnsAsync((Expression<Func<MountTemplateEntity, bool>> predicate, bool _) => TemplatesList.AsQueryable().Where(predicate));
            RosterStore.Setup(r => r.QueryFirstOrDefaultAsync(It.IsAny<Expression<Func<MountRosterEntity, bool>>>(), It.IsAny<bool>()))
                .ReturnsAsync((Expression<Func<MountRosterEntity, bool>> predicate, bool _) => Rosters.AsQueryable().Where(predicate).FirstOrDefault() is { } row ? Clone(row) : null);
            RosterStore.Setup(r => r.AddAsync(It.IsAny<MountRosterEntity>()))
                .ReturnsAsync((MountRosterEntity row) =>
                {
                    Rosters.Add(Clone(row));
                    return row;
                });
            RosterStore.Setup(r => r.UpdateAsync(It.IsAny<MountRosterEntity>(), It.IsAny<long>()))
                .ReturnsAsync((MountRosterEntity row, long id) =>
                {
                    if (!RostersWriteSucceeds) return false;
                    var index = Rosters.FindIndex(x => x.Id == id);
                    if (index < 0) Rosters.Add(Clone(row));
                    else Rosters[index] = Clone(row);
                    return true;
                });
            Grain = CreateGrain();
        }

        public MountGrain ReloadGrain() => CreateGrain();

        private MountGrain CreateGrain()
        {
            var grain = new MountGrain(NullLogger<MountGrain>.Instance, Templates.Object, RosterStore.Object);
            // Orleans 的 GrainId 键串按十六进制解析，必须传 hex 才能让 GetPrimaryKeyLong() 等于 Owner。
            return GrainTestHarness.AttachGrainContext(grain, "mount", Owner.ToString("x"));
        }
    }
}
