using System;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Game.Core;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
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
/// **真实运行环境**组队邀请协议验收探针（环境门控，非单元测试）。
/// <para>
/// 与 <see cref="SocialHandlerTeamGuildTests"/>（Moq 桩，仅证明 Handler 调用了推送接口）不同，
/// 本探针连接<b>真实 Gateway</b>（TouchSocket 7789）与<b>真实 Orleans 集群</b>（Redis 9379），
/// 目标是验证「A 向 B 的 TeamInviteMessage 是否真正在线送达、B 接受后 TeamInfo 是否包含 A/B」。
/// </para>
/// <para><b>链路事实（阅读源码确认，非猜测）</b>：
/// 业务帧与 Sync 帧共用同一条 TCP，均由 <c>HorizonMessageAdapter</c> 的 8 字节头承载；
/// 邀请方上行用 <see cref="SyncHandshakeWire.PackPacket"/> 打包（与服务端 WrapPacket 逐字节同构），
/// 角色身份取自 <c>Header.CharacterId</c>；送达依赖 <c>ConnectionManager.RegisterCharacter</c>
/// 在 B 握手响应（Stage 6）时建立的 CharacterId→连接 映射，推送由 Gateway 内 <c>PlayerPushService</c> 写出。
/// </para>
/// <para><b>鉴权约束（部署事实）</b>：<c>UserAuthTokenProvider</c> 在 Program.cs 中<b>无条件注册</b>，
/// 而 TeamInvite 不在免鉴权名单（仅 Login/Register/TokenLogin/SyncPacket 豁免）。因此未持合法
/// ImAuthToken 的探针连接上行 TeamInvite 会被 Stage 4 以 <c>AuthenticationError(1007)</c> 拒绝。
/// 本探针<b>不伪造令牌、不绕过认证</b>：先实证网关鉴权行为，若被鉴权阻挡则退回
/// 「真实 Orleans 可验证范围」（TeamGrain.CreateInviteAsync / ConsumeInviteAsync），
/// 并把「真实网络送达未达成」明确记录为结论，而非静默通过。
/// </para>
/// <para><b>对在线 A 的安全性</b>：邀请方连接虽带 CharacterId=71，但 Stage 3 的映射覆盖仅在
/// 「握手包」或「旧连接已死」时发生；A 的 UI 连接在线且本消息非握手，因此不会顶替 A 的连接。</para>
/// <para>环境变量：<c>HORIZON_GATEWAY_TCP</c>（如 192.168.1.78:7789）、<c>HORIZON_ORLEANS_REDIS</c>（如 127.0.0.1:9379）、
/// 可选 <c>HORIZON_ORLEANS_CLUSTER_ID</c>=dev / <c>HORIZON_ORLEANS_SERVICE_ID</c>=BaseService / <c>HORIZON_TEAM_ID</c>。</para>
/// <para>清理：关闭两条探针连接，B 离队（LeaveTeam + ReleaseTeam）并 GoOffline，绝不动 A（赵忘生 71）的队伍与在线状态。</para>
/// </summary>
public class TeamInviteLiveProbeTests
{
    private readonly ITestOutputHelper _output;
    public TeamInviteLiveProbeTests(ITestOutputHelper output) => _output = output;

    private static string? GatewayEndpoint => Environment.GetEnvironmentVariable("HORIZON_GATEWAY_TCP");
    private static string? RedisConnection => Environment.GetEnvironmentVariable("HORIZON_ORLEANS_REDIS");
    private static string ClusterId => Environment.GetEnvironmentVariable("HORIZON_ORLEANS_CLUSTER_ID") ?? "dev";
    private static string ServiceId => Environment.GetEnvironmentVariable("HORIZON_ORLEANS_SERVICE_ID") ?? "BaseService";

    private static bool LiveEnabled =>
        !string.IsNullOrWhiteSpace(GatewayEndpoint) && GatewayEndpoint!.Contains(':')
        && !string.IsNullOrWhiteSpace(RedisConnection);

    /// <summary>UI 监听模式开关：HORIZON_TEAM_UI_LISTEN=1 时仅运行 UI 监听用例，原自适应用例跳过。</summary>
    private static bool UiListenMode =>
        string.Equals(Environment.GetEnvironmentVariable("HORIZON_TEAM_UI_LISTEN"), "1", StringComparison.OrdinalIgnoreCase);

    /// <summary>UI 监听模式的送达等待窗口（秒）：留给 A 的已登录 UI 操作发邀请的时间。</summary>
    private const int UiListenWaitSeconds = 600;

    /// <summary>UI 监听模式整体兜底超时（秒）：等待窗口 + 握手/进入游戏/接受/清理的余量，必须大于 <see cref="UiListenWaitSeconds"/>。</summary>
    private const int UiListenOverallTimeoutSeconds = UiListenWaitSeconds + 60;

    /// <summary>邀请方 A（赵忘生）。只读其信息、绝不在探针里改其队伍/在线状态。</summary>
    private const ulong LeaderA = 71UL;

    /// <summary>A 已创建的队伍（可由环境变量覆盖，便于复跑）。</summary>
    private static ulong TeamId =>
        ulong.TryParse(Environment.GetEnvironmentVariable("HORIZON_TEAM_ID"), out var t) && t != 0
            ? t
            : 1154507927522233835UL;

    [Fact]
    public async Task Live_TeamInvite_OnlineDelivery_And_MembershipContainsBoth()
    {
        if (UiListenMode) { _output.WriteLine("[门控] HORIZON_TEAM_UI_LISTEN=1，本用例跳过（由 UI 监听用例承担）。"); return; }
        if (!LiveEnabled)
        {
            _output.WriteLine("[门控] 未设置 HORIZON_GATEWAY_TCP / HORIZON_ORLEANS_REDIS，跳过真实环境验收。");
            return;
        }

        var teamId = TeamId;
        var parts = GatewayEndpoint!.Split(':');
        var host_ip = parts[0];
        var port = int.Parse(parts[1]);

        var (host, client) = await ConnectOrleansAsync(RedisConnection!);
        var adapter = new HorizonMessageAdapter();

        ulong bId = 0;
        TcpClient? connA = null, connB = null;
        bool bEntered = false, bJoined = false;
        bool realInviteOk = false, realDelivered = false, authBlocked = false;
        TeamInfo? finalInfo = null;
        var gatewayVerdict = "未执行";

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));

        try
        {
            // ── 0) 确认 A 存在（只读） ─────────────────────────────────────
            var aInfo = await client.GetGrain<ICharacterGrain>((long)LeaderA).GetCharacterInfoAsync(null);
            Assert.NotNull(aInfo);
            _output.WriteLine($"[A] CharacterId=71 名称={aInfo!.CharacterName} 等级={aInfo.Level}（仅读取，不改动）");

            // ── 1) 在 60..80 内找同账号另一个已有角色 B ─────────────────────
            for (ulong id = 60; id <= 80 && bId == 0; id++)
            {
                if (id == LeaderA) continue;
                var info = await client.GetGrain<ICharacterGrain>((long)id).GetCharacterInfoAsync(null);
                if (info != null && !string.IsNullOrEmpty(info.CharacterName))
                {
                    bId = id;
                    _output.WriteLine($"[B] 选中 CharacterId={id} 名称={info.CharacterName} 等级={info.Level}");
                }
            }
            Assert.True(bId != 0, "60..80 内未找到可用作 B 的已有角色（不创建新账号/角色）。");

            // ── 2) 内部测试路径：把已有 B 标记在线（CreateInviteAsync 校验 IsOnlineAsync）──
            var enter = await client.GetGrain<ICharacterGrain>((long)bId)
                .EnterGameAsync(new EnterGameRequest { CharacterId = bId }, 0);
            bEntered = true;
            var online = await client.GetGrain<ICharacterGrain>((long)bId).IsOnlineAsync();
            _output.WriteLine($"[B] EnterGameAsync Success={enter.Success} Msg={enter.Message}；IsOnlineAsync={online}");

            // ── 3) B 的真实 Gateway 连接：Sync 握手（免鉴权），Stage 6 注册 B→连接 映射 ──
            connB = new TcpClient { NoDelay = true };
            await connB.ConnectAsync(host_ip, port, cts.Token);
            var streamB = connB.GetStream();

            var handshake = new HandshakePacket
            {
                ProtocolVersion = SyncProtocolVersion.Current,
                FormulaVersion = MovementFormula.FormulaVersion,
                LocalCharacterId = bId,
                InitialClientTick = 1,
                ShardId = 0,
            };
            await streamB.WriteAsync(SyncHandshakeWire.Pack(handshake, null, null, true), cts.Token);
            await streamB.FlushAsync(cts.Token);

            var hsFrame = await ReadFrameAsync(streamB, cts.Token);
            SyncPacket? hsPkt = null;
            if (hsFrame != null) { try { hsPkt = SyncHandshakeWire.Unpack(hsFrame); } catch { /* 非握手帧 */ } }
            _output.WriteLine($"[B] 真实网关握手响应={(hsPkt == null ? "<无/无法解析>" : hsPkt.Kind.ToString())}");

            // B 连接后台读取循环：所有下行（邀请推送 / Accept 响应 / 队伍快照）统一在此解析，
            // 避免「同步读响应」与「后台读推送」对同一 NetworkStream 的读写竞争。
            var invitePushTcs = new TaskCompletionSource<TeamInviteMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var acceptRespTcs = new TaskCompletionSource<TeamInviteMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var bLoopCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            var bLoop = Task.Run(async () =>
            {
                while (!bLoopCts.IsCancellationRequested)
                {
                    var frame = await ReadFrameAsync(streamB, bLoopCts.Token);
                    if (frame == null) break;
                    HorizonMessagePacket? pkt = null;
                    try { pkt = adapter.UnpackMessage(frame); } catch { continue; }
                    if (pkt?.Body is TeamInviteMessage tim)
                    {
                        _output.WriteLine($"[B下行] TeamInvite Action={tim.Action} Success={tim.Success} Inviter={tim.InviterId} Invitee={tim.InviteeId} Req={tim.RequestId}");
                        if (tim.Action == TeamInviteAction.Invite) invitePushTcs.TrySetResult(tim);
                        if (tim.Action == TeamInviteAction.Accept) acceptRespTcs.TrySetResult(tim);
                    }
                    else if (pkt?.Body is TeamInfo ti && ti.TeamId != 0)
                    {
                        _output.WriteLine($"[B下行] TeamInfo TeamId={ti.TeamId} 成员=[{string.Join(',', ti.Members.Select(m => m.CharacterId))}]");
                    }
                }
            }, bLoopCts.Token);

            // ── 4) 邀请方连接（CharacterId=71）：真实上行 TeamInviteMessage ──
            connA = new TcpClient { NoDelay = true };
            await connA.ConnectAsync(host_ip, port, cts.Token);
            var streamA = connA.GetStream();

            var invitePacket = BuildTeamPacket(new TeamInviteMessage
            {
                Action = TeamInviteAction.Invite,
                InviterId = LeaderA,
                InviteeId = bId,
                TeamId = teamId,
            }, characterId: LeaderA);
            await streamA.WriteAsync(SyncHandshakeWire.PackPacket(invitePacket), cts.Token);
            await streamA.FlushAsync(cts.Token);

            TeamInviteMessage? inviteResp = null;
            using (var inviteReadCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
            {
                inviteReadCts.CancelAfter(TimeSpan.FromSeconds(8));
                var aRespFrame = await ReadFrameAsync(streamA, inviteReadCts.Token);
                if (aRespFrame != null)
                {
                    try
                    {
                        var aPkt = adapter.UnpackMessage(aRespFrame);
                        switch (aPkt?.Body)
                        {
                            case AuthenticationError ae:
                                authBlocked = true;
                                gatewayVerdict = $"鉴权拒绝 AuthenticationError ErrorCode={ae.ErrorCode} Msg={ae.ErrorMessage}";
                                break;
                            case TeamInviteMessage tr:
                                inviteResp = tr;
                                gatewayVerdict = $"TeamInvite 响应 Success={tr.Success} Msg={tr.ResultMessage} Req={tr.RequestId}";
                                break;
                            default:
                                gatewayVerdict = $"其它响应 Body={aPkt?.Body?.GetType().Name ?? "null"}";
                                break;
                        }
                    }
                    catch (Exception ex) { gatewayVerdict = $"响应解析异常：{ex.Message}"; }
                }
                else gatewayVerdict = "邀请方连接 8s 内无响应（超时或对端关闭）";
            }
            _output.WriteLine("[网关邀请判定] " + gatewayVerdict);

            // ── 5) 自适应：真实全链路 或 退回 Orleans 可验证范围 ──
            if (inviteResp?.Success == true)
            {
                realInviteOk = true;
                // 5a. 真实送达：B 连接应收到 SocialHandler 推送的 TeamInviteMessage(Invite)
                var pushWait = await Task.WhenAny(invitePushTcs.Task, Task.Delay(8000, cts.Token));
                realDelivered = pushWait == invitePushTcs.Task;
                _output.WriteLine($"[真实送达] B 是否在线收到 TeamInviteMessage 推送：{realDelivered}");

                // 5b. B 接受（同一网关未强制鉴权才会走到这里）
                var acceptPacket = BuildTeamPacket(new TeamInviteMessage
                {
                    Action = TeamInviteAction.Accept,
                    InviterId = LeaderA,
                    InviteeId = bId,
                    TeamId = teamId,
                    RequestId = inviteResp.RequestId,
                }, characterId: bId);
                await streamB.WriteAsync(SyncHandshakeWire.PackPacket(acceptPacket), cts.Token);
                await streamB.FlushAsync(cts.Token);

                var acceptWait = await Task.WhenAny(acceptRespTcs.Task, Task.Delay(8000, cts.Token));
                if (acceptWait == acceptRespTcs.Task)
                {
                    var ar = await acceptRespTcs.Task;
                    bJoined = ar.Success;
                    finalInfo = ar.TeamInfo;
                    _output.WriteLine($"[真实接受] Accept Success={ar.Success} Msg={ar.ResultMessage}");
                }
                else _output.WriteLine("[真实接受] B 的 Accept 8s 内未收到响应");
            }
            else
            {
                // 鉴权阻挡（或邀请失败）：退回真实 Orleans 验证组队状态机本身是否正确。
                _output.WriteLine("[回退] 真实网关上行未成功（多为鉴权约束），改用真实 Orleans TeamGrain 验证邀请/接受/成员关系。");
                var teamGrain = client.GetGrain<ITeamGrain>(ToKey(teamId));
                var createRes = await teamGrain.CreateInviteAsync(ToKey(LeaderA), ToKey(bId));
                _output.WriteLine($"[Orleans] CreateInviteAsync Success={createRes.Success} Msg={createRes.ResultMessage} Req={createRes.RequestId} Invitee={createRes.InviteeId}");
                if (createRes.Success)
                {
                    var acceptRes = await teamGrain.ConsumeInviteAsync(Guid.Parse(createRes.RequestId), ToKey(bId), accept: true);
                    bJoined = acceptRes.Success;
                    finalInfo = acceptRes.TeamInfo;
                    _output.WriteLine($"[Orleans] ConsumeInviteAsync(accept) Success={acceptRes.Success} Msg={acceptRes.ResultMessage}");
                }
            }

            // 回读权威队伍快照（两条路径统一以此为准做成员断言）。
            var authoritative = await client.GetGrain<ITeamGrain>(ToKey(teamId)).GetTeamInfoAsync();
            finalInfo ??= authoritative;
            var members = finalInfo?.Members?.Select(m => m.CharacterId).ToArray() ?? Array.Empty<ulong>();
            _output.WriteLine($"[结论] 真实网关邀请成功={realInviteOk}；鉴权阻挡={authBlocked}；真实网络送达={realDelivered}；B 入队={bJoined}");
            _output.WriteLine($"[结论] 权威 TeamInfo.TeamId={finalInfo?.TeamId} 成员=[{string.Join(',', members)}]（期望含 71 与 {bId}）");

            // ── 6) 硬断言：B 接受后 TeamInfo 必须同时包含 A(71) 与 B ──
            Assert.NotNull(finalInfo);
            Assert.Contains(members, m => m == LeaderA);
            Assert.Contains(members, m => m == bId);
        }
        finally
        {
            // ── 清理：关连接 → B 离队/释放队伍 → B 下线；绝不动 A ──
            try { connA?.Close(); } catch { /* 忽略 */ }
            try { connB?.Close(); } catch { /* 忽略 */ }
            if (bId != 0)
            {
                try
                {
                    if (bJoined)
                    {
                        var left = await client.GetGrain<ITeamGrain>(ToKey(teamId)).LeaveTeamAsync(ToKey(bId));
                        _output.WriteLine($"[清理] B LeaveTeamAsync={left}");
                    }
                }
                catch (Exception ex) { _output.WriteLine($"[清理] LeaveTeam 异常：{ex.Message}"); }
                try { await client.GetGrain<ISocialGrain>(ToKey(bId)).ReleaseTeamAsync(ToKey(teamId)); } catch { /* 忽略 */ }
                try
                {
                    if (bEntered)
                    {
                        var off = await client.GetGrain<ICharacterGrain>((long)bId).GoOfflineAsync();
                        _output.WriteLine($"[清理] B GoOfflineAsync={off}；IsOnlineAsync={await client.GetGrain<ICharacterGrain>((long)bId).IsOnlineAsync()}");
                    }
                }
                catch (Exception ex) { _output.WriteLine($"[清理] GoOffline 异常：{ex.Message}"); }
            }
            await host.StopAsync();
            host.Dispose();
        }
    }

    /// <summary>
    /// **UI 监听模式**（HORIZON_TEAM_UI_LISTEN=1）：证明「真实推送送达」。
    /// 只做：选 B → EnterGame 在线 → B 真实 Sync 握手 → 确保 A/B 双向好友 → 打印 [UI_LISTEN_READY] →
    /// 最多等 600s 监听 SocialHandler 推送的 TeamInviteMessage(Invite, InviterId=71, InviteeId=B, TeamId)。
    /// 送达判据<b>仅为实际收到推送</b>；收到后才用真实 ITeamGrain.ConsumeInviteAsync 补齐成员状态。
    /// 600s 未收到 → Assert.Fail（Orleans 回退不计入送达）。A 的邀请由已登录 UI 发出（本测试不上行 A）。
    /// </summary>
    [Fact]
    public async Task Live_TeamInvite_UiListener_WaitForRealPush()
    {
        if (!UiListenMode) { _output.WriteLine("[门控] 未设 HORIZON_TEAM_UI_LISTEN=1，跳过 UI 监听模式。"); return; }
        if (!LiveEnabled) { _output.WriteLine("[门控] 缺 HORIZON_GATEWAY_TCP/HORIZON_ORLEANS_REDIS，跳过。"); return; }

        var teamId = TeamId;
        var parts = GatewayEndpoint!.Split(':');
        var (host, client) = await ConnectOrleansAsync(RedisConnection!);
        var adapter = new HorizonMessageAdapter();

        ulong bId = 0;
        TcpClient? connB = null;
        bool bEntered = false, bJoined = false, aAdded = false, bAdded = false;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(UiListenOverallTimeoutSeconds));
        try
        {
            bId = await PickBAsync(client);
            Assert.True(bId != 0, "60..80 内未找到同账号已有角色 B。");

            var enter = await client.GetGrain<ICharacterGrain>((long)bId).EnterGameAsync(new EnterGameRequest { CharacterId = bId }, 0);
            bEntered = true;
            _output.WriteLine($"[B] EnterGameAsync Success={enter.Success}；IsOnlineAsync={await client.GetGrain<ICharacterGrain>((long)bId).IsOnlineAsync()}");

            // B 真实 Sync 握手（免鉴权），Stage 6 注册 B→连接 映射，使 SocialHandler 推送可寻址到本连接。
            connB = new TcpClient { NoDelay = true };
            await connB.ConnectAsync(parts[0], int.Parse(parts[1]), cts.Token);
            var streamB = connB.GetStream();
            var handshake = new HandshakePacket { ProtocolVersion = SyncProtocolVersion.Current, FormulaVersion = MovementFormula.FormulaVersion, LocalCharacterId = bId, InitialClientTick = 1, ShardId = 0 };
            await streamB.WriteAsync(SyncHandshakeWire.Pack(handshake, null, null, true), cts.Token);
            await streamB.FlushAsync(cts.Token);
            var hsFrame = await ReadFrameAsync(streamB, cts.Token);
            SyncPacket? hsPkt = null;
            if (hsFrame != null) { try { hsPkt = SyncHandshakeWire.Unpack(hsFrame); } catch { /* 非握手帧 */ } }
            _output.WriteLine($"[B] 真实网关握手响应={(hsPkt == null ? "<无/无法解析>" : hsPkt.Kind.ToString())}");

            // 精确匹配监听：只认 InviterId=71 / InviteeId=B / TeamId / Action=Invite 的真实推送。
            var invitePushTcs = new TaskCompletionSource<TeamInviteMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var bLoopCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            var bLoop = Task.Run(async () =>
            {
                while (!bLoopCts.IsCancellationRequested)
                {
                    var frame = await ReadFrameAsync(streamB, bLoopCts.Token);
                    if (frame == null) break;
                    HorizonMessagePacket? pkt = null;
                    try { pkt = adapter.UnpackMessage(frame); } catch { continue; }
                    if (pkt?.Body is TeamInviteMessage tim && tim.Action == TeamInviteAction.Invite)
                    {
                        _output.WriteLine($"[B下行] TeamInvite(Invite) Inviter={tim.InviterId} Invitee={tim.InviteeId} TeamId={tim.TeamId} Req={tim.RequestId}");
                        if (tim.InviterId == LeaderA && tim.InviteeId == bId && tim.TeamId == teamId)
                            invitePushTcs.TrySetResult(tim);
                    }
                }
            }, bLoopCts.Token);

            // 确保 A=71 与 B 双向好友（各自调用；AddFriendAsync 已存在返回 false → 据此记录本次是否新增）。
            var socialA = client.GetGrain<ISocialGrain>(ToKey(LeaderA));
            var socialB = client.GetGrain<ISocialGrain>(ToKey(bId));
            aAdded = await socialA.AddFriendAsync(ToKey(bId));
            bAdded = await socialB.AddFriendAsync(ToKey(LeaderA));
            _output.WriteLine($"[好友] A.AddFriend(B)={aAdded}（true=本次新增需清理）；B.AddFriend(A)={bAdded}（true=本次新增需清理）");

            _output.WriteLine($"[UI_LISTEN_READY] B={bId}");

            // 最多等 UiListenWaitSeconds；送达判据仅为实际收到推送，绝不用 Orleans 回退冒充。
            var wait = await Task.WhenAny(invitePushTcs.Task, Task.Delay(TimeSpan.FromSeconds(UiListenWaitSeconds), cts.Token));
            if (wait != invitePushTcs.Task)
                Assert.Fail($"[UI_LISTEN] {UiListenWaitSeconds}s 内未收到真实推送 TeamInviteMessage(Invite, InviterId=71, InviteeId={bId}, TeamId={teamId})。未收到=未送达，Orleans 回退不计为网络送达。");

            var push = await invitePushTcs.Task;
            _output.WriteLine($"[UI_LISTEN] 真实送达确认：收到推送 Inviter={push.InviterId} Invitee={push.InviteeId} TeamId={push.TeamId} Req={push.RequestId}");

            // 仅用真实 ConsumeInvite 补齐成员状态（送达判据已在上方确定）。
            var acceptRes = await client.GetGrain<ITeamGrain>(ToKey(teamId)).ConsumeInviteAsync(Guid.Parse(push.RequestId), ToKey(bId), accept: true);
            bJoined = acceptRes.Success;
            var finalInfo = acceptRes.TeamInfo ?? await client.GetGrain<ITeamGrain>(ToKey(teamId)).GetTeamInfoAsync();
            var members = finalInfo?.Members?.Select(m => m.CharacterId).ToArray() ?? Array.Empty<ulong>();
            _output.WriteLine($"[UI_LISTEN] ConsumeInvite(accept) Success={acceptRes.Success} Msg={acceptRes.ResultMessage}；TeamInfo 成员=[{string.Join(',', members)}]");
            Assert.Contains(members, m => m == LeaderA);
            Assert.Contains(members, m => m == bId);
        }
        finally
        {
            try { connB?.Close(); } catch { /* 忽略 */ }
            if (bId != 0)
            {
                try { if (bJoined) _output.WriteLine($"[清理] B LeaveTeam={await client.GetGrain<ITeamGrain>(ToKey(teamId)).LeaveTeamAsync(ToKey(bId))}"); } catch (Exception ex) { _output.WriteLine($"[清理] LeaveTeam 异常 {ex.Message}"); }
                try { await client.GetGrain<ISocialGrain>(ToKey(bId)).ReleaseTeamAsync(ToKey(teamId)); } catch { /* 忽略 */ }
                // 仅清理本次新增的好友（aAdded/bAdded 为 true 才解除）。
                try { if (aAdded) _output.WriteLine($"[清理] A.RemoveFriend(B)={await client.GetGrain<ISocialGrain>(ToKey(LeaderA)).RemoveFriendAsync(ToKey(bId))}"); } catch (Exception ex) { _output.WriteLine($"[清理] A.RemoveFriend 异常 {ex.Message}"); }
                try { if (bAdded) _output.WriteLine($"[清理] B.RemoveFriend(A)={await client.GetGrain<ISocialGrain>(ToKey(bId)).RemoveFriendAsync(ToKey(LeaderA))}"); } catch (Exception ex) { _output.WriteLine($"[清理] B.RemoveFriend 异常 {ex.Message}"); }
                try { if (bEntered) _output.WriteLine($"[清理] B GoOffline={await client.GetGrain<ICharacterGrain>((long)bId).GoOfflineAsync()}；IsOnline={await client.GetGrain<ICharacterGrain>((long)bId).IsOnlineAsync()}"); } catch (Exception ex) { _output.WriteLine($"[清理] GoOffline 异常 {ex.Message}"); }
            }
            await host.StopAsync();
            host.Dispose();
        }
    }

    /// <summary>选 B：优先 60，其次 60..80 内首个存在的同账号角色（不创建新角色）。</summary>
    private async Task<ulong> PickBAsync(IClusterClient client)
    {
        for (ulong id = 60; id <= 80; id++)
        {
            if (id == LeaderA) continue;
            var info = await client.GetGrain<ICharacterGrain>((long)id).GetCharacterInfoAsync(null);
            if (info != null && !string.IsNullOrEmpty(info.CharacterName))
            {
                _output.WriteLine($"[B] 选中 CharacterId={id} 名称={info.CharacterName} 等级={info.Level}");
                return id;
            }
        }
        return 0;
    }

    // ──────────────────────────── 辅助 ────────────────────────────

    /// <summary>与服务端 <c>SocialHandler.ToSocialKey</c> 一致：低 8 字节为 id 的 Guid 键。</summary>
    private static Guid ToKey(ulong id)
    {
        Span<byte> bytes = stackalloc byte[16];
        BitConverter.TryWriteBytes(bytes, id);
        return new Guid(bytes);
    }

    /// <summary>构造组队业务包。角色身份必须显式写入 <c>Header.CharacterId</c>：
    /// TeamInviteMessage 无 CharacterId 属性，若走 CreateHorizonMessage 的自动提取会得到 0 而被判「邀请参数无效」。</summary>
    private static HorizonMessagePacket BuildTeamPacket(TeamInviteMessage body, ulong characterId) => new()
    {
        Header = new MessageHeader
        {
            MessageType = MessageType.TeamInvite,
            ServiceType = ServiceType.Social,
            IsResponse = false,
            RequireResponse = true,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            GameId = 1,
            ZoneId = 1,
            ServerId = 1,
            CharacterId = characterId,
        },
        ServiceType = ServiceType.Social,
        Body = body,
    };

    private static async Task<(IHost Host, IClusterClient Client)> ConnectOrleansAsync(string redis)
    {
        var builder = Host.CreateApplicationBuilder();
        var redisOptions = ConfigurationOptions.Parse(redis);
        builder.UseOrleansClient(client =>
        {
            client.UseRedisClustering(o => o.ConfigurationOptions = redisOptions);
            client.Configure<ClusterOptions>(o => { o.ClusterId = ClusterId; o.ServiceId = ServiceId; });
        });
        var host = builder.Build();
        await host.StartAsync();
        return (host, host.Services.GetRequiredService<IClusterClient>());
    }

    /// <summary>读取一个完整线路帧（8B 头 = 4B 载荷长度 LE + 1B 类型 + 1B 压缩 + 2B 校验）。</summary>
    private static async Task<byte[]?> ReadFrameAsync(NetworkStream stream, CancellationToken ct)
    {
        var header = await ReadExactAsync(stream, SyncHandshakeWire.WireHeaderLength, ct);
        if (header == null) return null;
        var len = BitConverter.ToInt32(header, 0);
        if (len <= 0 || len > 4 * 1024 * 1024) return null;
        var payload = await ReadExactAsync(stream, len, ct);
        if (payload == null) return null;
        var frame = new byte[SyncHandshakeWire.WireHeaderLength + len];
        Buffer.BlockCopy(header, 0, frame, 0, header.Length);
        Buffer.BlockCopy(payload, 0, frame, header.Length, len);
        return frame;
    }

    private static async Task<byte[]?> ReadExactAsync(NetworkStream stream, int count, CancellationToken ct)
    {
        var buf = new byte[count];
        var read = 0;
        while (read < count)
        {
            int n;
            try { n = await stream.ReadAsync(buf.AsMemory(read, count - read), ct); }
            catch (OperationCanceledException) { return null; }
            if (n <= 0) return null;
            read += n;
        }
        return buf;
    }
}