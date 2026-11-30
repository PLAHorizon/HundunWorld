using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Orleans;
using Orleans.Configuration;
using Orleans.Hosting;
using StackExchange.Redis;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 真实 Orleans 队伍生命周期验收：只连接 Redis 集群，不建立 Gateway 握手。
/// 使用 60..80 中两个真实、空闲且非 71 的角色，以及全新的 Guid 队伍，结束后清理所有临时状态。
/// </summary>
public class TeamManagementLiveTests
{
    private const ulong ExcludedCharacterId = 71UL;
    private static string? RedisConnection => Environment.GetEnvironmentVariable("HORIZON_ORLEANS_REDIS");
    private static string ClusterId => Environment.GetEnvironmentVariable("HORIZON_ORLEANS_CLUSTER_ID") ?? "dev";
    private static string ServiceId => Environment.GetEnvironmentVariable("HORIZON_ORLEANS_SERVICE_ID") ?? "BaseService";

    private readonly ITestOutputHelper _output;

    public TeamManagementLiveTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Live_TeamLifecycle_TransferKickLeaveAndCleanup()
    {
        if (string.IsNullOrWhiteSpace(RedisConnection))
        {
            _output.WriteLine("[门控] 未设置 HORIZON_ORLEANS_REDIS，跳过真实 Orleans 验收。");
            return;
        }

        var (host, client) = await ConnectOrleansAsync(RedisConnection!);
        var enteredCharacters = new List<ulong>();
        var teamKey = Guid.NewGuid();
        ITeamGrain? team = null;
        ulong bId = 0;
        ulong cId = 0;

        try
        {
            var candidates = await FindAvailableCharactersAsync(client);
            Assert.True(candidates.Count >= 2,
                $"60..80 中只找到 {candidates.Count} 个 CharacterInfo 非空、离线且无队伍的可用角色，至少需要两个。");

            bId = candidates[0].Id;
            cId = candidates[1].Id;
            Assert.NotEqual(ExcludedCharacterId, bId);
            Assert.NotEqual(ExcludedCharacterId, cId);
            Assert.NotEqual(bId, cId);
            _output.WriteLine($"[选角] B={bId}({candidates[0].Name}) C={cId}({candidates[1].Name})；均未使用 71。");

            team = client.GetGrain<ITeamGrain>(teamKey);
            var expectedTeamId = ToUInt64(teamKey);
            _output.WriteLine($"[队伍] 新 Guid={teamKey}，投影 TeamId={expectedTeamId}；未读取或复用 71 的 TeamId。");

            var initial = await SnapshotAsync(team, "00_新队伍初始状态");
            AssertDisbanded(initial);

            await EnterGameAndAssertAsync(client, enteredCharacters, bId, "B");
            await EnterGameAndAssertAsync(client, enteredCharacters, cId, "C");

            Assert.True(await team.CreateTeamAsync(ToKey(bId), $"Live_{teamKey:N}"[..21], "真实 Orleans 队伍生命周期验证"),
                "B 创建全新临时队伍失败。");
            var created = await SnapshotAsync(team, "01_B创建队伍");
            AssertMembership(created, expectedTeamId, bId, bId);

            Assert.True(await team.JoinTeamAsync(ToKey(cId)), "C 首次加入队伍失败。");
            var joined = await SnapshotAsync(team, "02_C加入后两名成员");
            AssertMembership(joined, expectedTeamId, bId, bId, cId);

            Assert.True(await team.TransferLeaderAsync(ToKey(bId), ToKey(cId)), "B 向 C 转让队长失败。");
            var transferredToC = await SnapshotAsync(team, "03_队长B转C");
            AssertMembership(transferredToC, expectedTeamId, cId, bId, cId);

            Assert.True(await team.TransferLeaderAsync(ToKey(cId), ToKey(bId)), "C 向 B 恢复队长失败。");
            var restoredToB = await SnapshotAsync(team, "04_队长C转回B");
            AssertMembership(restoredToB, expectedTeamId, bId, bId, cId);

            Assert.True(await team.KickMemberAsync(ToKey(bId), ToKey(cId)), "B 踢出 C 失败。");
            var kicked = await SnapshotAsync(team, "05_B踢出C");
            AssertMembership(kicked, expectedTeamId, bId, bId);
            Assert.DoesNotContain(kicked.Members, member => member.CharacterId == cId);
            Assert.Null(await client.GetGrain<ISocialGrain>(ToKey(cId)).GetCurrentTeamIdAsync());

            Assert.True(await team.JoinTeamAsync(ToKey(cId)), "C 被踢后重新加入失败。");
            var rejoinedAfterKick = await SnapshotAsync(team, "06_C被踢后重新加入");
            AssertMembership(rejoinedAfterKick, expectedTeamId, bId, bId, cId);

            Assert.True(await team.LeaveTeamAsync(ToKey(cId)), "C 主动离开失败。");
            var cLeft = await SnapshotAsync(team, "07_C主动离开");
            AssertMembership(cLeft, expectedTeamId, bId, bId);
            Assert.Null(await client.GetGrain<ISocialGrain>(ToKey(cId)).GetCurrentTeamIdAsync());

            Assert.True(await team.JoinTeamAsync(ToKey(cId)), "C 为队长离开场景重新加入失败。");
            var rejoinedForLeaderLeave = await SnapshotAsync(team, "08_C再次加入");
            AssertMembership(rejoinedForLeaderLeave, expectedTeamId, bId, bId, cId);

            Assert.True(await team.LeaveTeamAsync(ToKey(bId)), "队长 B 离开失败。");
            var leaderLeft = await SnapshotAsync(team, "09_队长B离开自动转让C");
            AssertMembership(leaderLeft, expectedTeamId, cId, cId);
            Assert.Null(await client.GetGrain<ISocialGrain>(ToKey(bId)).GetCurrentTeamIdAsync());

            Assert.True(await team.LeaveTeamAsync(ToKey(cId)), "最后成员兼队长 C 离开并解散队伍失败。");
            var disbanded = await SnapshotAsync(team, "10_C离开并解散");
            AssertDisbanded(disbanded);
            Assert.False(await team.JoinTeamAsync(ToKey(cId)), "解散后仍可加入，说明队伍仍处于 IsCreated 状态。");
            Assert.Null(await client.GetGrain<ISocialGrain>(ToKey(cId)).GetCurrentTeamIdAsync());

            await GoOfflineAndAssertAsync(client, enteredCharacters, bId, "B");
            await GoOfflineAndAssertAsync(client, enteredCharacters, cId, "C");

            var finalInfo = await SnapshotAsync(team, "11_双角色下线后的最终状态");
            AssertDisbanded(finalInfo);
            Assert.Null(await client.GetGrain<ISocialGrain>(ToKey(bId)).GetCurrentTeamIdAsync());
            Assert.Null(await client.GetGrain<ISocialGrain>(ToKey(cId)).GetCurrentTeamIdAsync());
            _output.WriteLine($"[通过] B={bId} C={cId} TeamGuid={teamKey}；完整队伍生命周期与清理断言全部通过。");
        }
        finally
        {
            if (team != null && bId != 0 && cId != 0)
                await CleanupTeamAsync(client, team, teamKey, bId, cId);

            foreach (var characterId in enteredCharacters.Distinct())
            {
                try
                {
                    var character = client.GetGrain<ICharacterGrain>((long)characterId);
                    var offline = await character.GoOfflineAsync();
                    _output.WriteLine($"[清理] CharacterId={characterId} GoOffline={offline} IsOnline={await character.IsOnlineAsync()}");
                }
                catch (Exception ex)
                {
                    _output.WriteLine($"[清理] CharacterId={characterId} 下线异常：{ex.Message}");
                }
            }

            try { await host.StopAsync(); }
            finally { host.Dispose(); }
        }
    }

    private async Task<List<(ulong Id, string Name)>> FindAvailableCharactersAsync(IClusterClient client)
    {
        var result = new List<(ulong Id, string Name)>();
        for (ulong id = 60; id <= 80; id++)
        {
            if (id == ExcludedCharacterId) continue;

            var character = client.GetGrain<ICharacterGrain>((long)id);
            var profile = await character.GetCharacterInfoAsync(null);
            if (profile is null) continue;

            var currentTeam = await client.GetGrain<ISocialGrain>(ToKey(id)).GetCurrentTeamIdAsync();
            var online = await character.IsOnlineAsync();
            var name = profile.CharacterName ?? "<未命名>";
            _output.WriteLine($"[扫描] CharacterId={id} Name={name} Online={online} CurrentTeam={currentTeam?.ToString() ?? "<无>"}");

            if (online || currentTeam.HasValue) continue;
            result.Add((id, name));
            if (result.Count == 2) break;
        }
        return result;
    }

    private async Task EnterGameAndAssertAsync(IClusterClient client, List<ulong> enteredCharacters, ulong characterId, string role)
    {
        var character = client.GetGrain<ICharacterGrain>((long)characterId);
        var response = await character.EnterGameAsync(new EnterGameRequest { CharacterId = characterId }, 0);
        enteredCharacters.Add(characterId);
        var online = await character.IsOnlineAsync();
        _output.WriteLine($"[上线] {role}={characterId} Success={response.Success} Message={response.Message} IsOnline={online}");
        Assert.True(response.Success, $"{role}={characterId} EnterGameAsync 失败：{response.Message}");
        Assert.True(online, $"{role}={characterId} EnterGameAsync 后仍不在线。");
    }

    private async Task GoOfflineAndAssertAsync(IClusterClient client, List<ulong> enteredCharacters, ulong characterId, string role)
    {
        var character = client.GetGrain<ICharacterGrain>((long)characterId);
        Assert.True(await character.GoOfflineAsync(), $"{role}={characterId} GoOfflineAsync 失败。");
        Assert.False(await character.IsOnlineAsync(), $"{role}={characterId} GoOfflineAsync 后仍在线。");
        enteredCharacters.Remove(characterId);
        _output.WriteLine($"[下线] {role}={characterId} IsOnline=False");
    }

    private async Task<TeamInfo> SnapshotAsync(ITeamGrain team, string stage)
    {
        var info = await team.GetTeamInfoAsync();
        var members = info.Members ?? new List<TeamMemberInfo>();
        var detail = string.Join(" | ", members.Select(member =>
            $"{member.CharacterId}:{member.CharacterName}:Leader={member.IsLeader}:Online={member.IsOnline}"));
        _output.WriteLine($"[TeamInfo] {stage} TeamId={info.TeamId} LeaderId={info.LeaderId} Count={members.Count} Members=[{detail}]");
        return info;
    }

    private static void AssertMembership(TeamInfo info, ulong expectedTeamId, ulong expectedLeaderId, params ulong[] expectedMembers)
    {
        Assert.Equal(expectedTeamId, info.TeamId);
        Assert.Equal(expectedLeaderId, info.LeaderId);
        Assert.NotNull(info.Members);
        var actualMembers = info.Members.Select(member => member.CharacterId).OrderBy(id => id).ToArray();
        var expected = expectedMembers.OrderBy(id => id).ToArray();
        Assert.Equal(expected, actualMembers);
        Assert.Equal(expected.Length, actualMembers.Distinct().Count());
        foreach (var member in info.Members)
        {
            Assert.Equal(member.CharacterId == expectedLeaderId, member.IsLeader);
            Assert.True(member.IsOnline, $"成员 {member.CharacterId} 在队伍操作期间应在线。");
        }
    }

    private static void AssertDisbanded(TeamInfo info)
    {
        Assert.Equal(0UL, info.TeamId);
        Assert.Equal(0UL, info.LeaderId);
        Assert.True(info.Members == null || info.Members.Count == 0,
            $"解散后仍有 {info.Members?.Count ?? 0} 名成员。");
    }

    private async Task CleanupTeamAsync(IClusterClient client, ITeamGrain team, Guid teamKey, ulong bId, ulong cId)
    {
        try
        {
            var info = await team.GetTeamInfoAsync();
            var members = info.Members?
                .Where(member => member.CharacterId == bId || member.CharacterId == cId)
                .OrderBy(member => member.CharacterId == info.LeaderId ? 1 : 0)
                .Select(member => member.CharacterId)
                .ToArray() ?? Array.Empty<ulong>();

            foreach (var memberId in members)
            {
                try
                {
                    var left = await team.LeaveTeamAsync(ToKey(memberId));
                    _output.WriteLine($"[清理] TeamGuid={teamKey} Member={memberId} LeaveTeam={left}");
                }
                catch (Exception ex)
                {
                    _output.WriteLine($"[清理] Member={memberId} 离队异常：{ex.Message}");
                }
            }

            foreach (var characterId in new[] { bId, cId })
                await client.GetGrain<ISocialGrain>(ToKey(characterId)).ReleaseTeamAsync(teamKey);

            await SnapshotAsync(team, "12_Finally清理回读");
        }
        catch (Exception ex)
        {
            _output.WriteLine($"[清理] TeamGuid={teamKey} 队伍清理异常：{ex.Message}");
        }
    }

    private static async Task<(IHost Host, IClusterClient Client)> ConnectOrleansAsync(string redis)
    {
        var builder = Host.CreateApplicationBuilder();
        var redisOptions = ConfigurationOptions.Parse(redis);
        builder.UseOrleansClient(client =>
        {
            client.UseRedisClustering(options => options.ConfigurationOptions = redisOptions);
            client.Configure<ClusterOptions>(options =>
            {
                options.ClusterId = ClusterId;
                options.ServiceId = ServiceId;
            });
        });
        var host = builder.Build();
        await host.StartAsync();
        return (host, host.Services.GetRequiredService<IClusterClient>());
    }

    private static Guid ToKey(ulong id)
    {
        Span<byte> bytes = stackalloc byte[16];
        BitConverter.TryWriteBytes(bytes, id);
        return new Guid(bytes);
    }

    private static ulong ToUInt64(Guid id) => BitConverter.ToUInt64(id.ToByteArray(), 0);
}