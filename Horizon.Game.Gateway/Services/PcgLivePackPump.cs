using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Game.Core.Handlers;
using Horizon.Game.Core.World;
using Horizon.Game.Message.Network;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Horizon.Game.Gateway.Services;

/// <summary>
/// 内容包推送泵：盯着一个目录，世界/修订变化时把最新的内容包写给本网关的在线角色。
/// </summary>
/// <remarks>
/// <para>
/// 服务端不生成 PCG 内容，只负责分发：内容侧把签名好的 <see cref="PcgLivePackMessage"/> 规范 JSON
/// 放进目录，这一层挑出"每个世界最新的一版"推给客户端。目录路径由
/// <c>PcgLive:PackDirectory</c> 配置；未配置时取网关输出目录下的
/// <c>Content/PCG/Live</c>（不存在就静默空转，不算错误）。
/// </para>
/// <para>
/// <b>为什么是轮询而不是文件监听。</b>内容包是低频（分钟级）文件，5 秒轮询的成本可以忽略；
/// 而 <c>FileSystemWatcher</c> 在容器、网络盘、编辑器同时写文件的场景下漏事件是常态，
/// 漏一次的后果是"新内容永远发不出去"，且没有任何报错。
/// </para>
/// <para>
/// <b>推送目标与场景文档同一条口径</b>：有人上报过区域订阅就只写订阅了该世界的连接，
/// 一个订阅都没有时退回全服（否则"全部客户端还没上报订阅"会被误当成"没人关心这个世界"）。
/// </para>
/// <para>
/// <b>没有在线目标时不记账</b>：等玩家进来时再推一次。代价是同一版可能被推给"已经应用过更新版本"的
/// 玩家，那种包会被客户端按"修订不前进"拒掉——这是预期行为，不是漏发。
/// </para>
/// </remarks>
public sealed class PcgLivePackPump : IHostedService
{
    /// <summary>轮询周期：内容包是低频文件，5 秒足够且不打扰磁盘。</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    private readonly IPlayerPushService _pushService;
    private readonly IPcgRegionSubscriptionStore? _regionSubscriptions;
    private readonly ILogger<PcgLivePackPump> _logger;
    private readonly string _directory;

    /// <summary>每个世界最后一次真正发出去的 (修订, 校验和)。</summary>
    private readonly Dictionary<long, (int Revision, string Checksum)> _lastPushed = new();

    /// <summary>已经打过日志的拒绝原因；同一份坏文件不每 5 秒刷一遍。</summary>
    private readonly HashSet<string> _loggedRejects = new(StringComparer.Ordinal);

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private bool _missingDirectoryLogged;

    public PcgLivePackPump(
        IPlayerPushService pushService,
        ILogger<PcgLivePackPump> logger,
        IConfiguration? configuration = null,
        IPcgRegionSubscriptionStore? regionSubscriptions = null)
    {
        _pushService = pushService ?? throw new ArgumentNullException(nameof(pushService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _regionSubscriptions = regionSubscriptions;

        string configured = configuration?["PcgLive:PackDirectory"];

        _directory = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(AppContext.BaseDirectory, "Content", "PCG", "Live")
            : Path.GetFullPath(configured);
    }

    /// <summary>实际监听的目录（诊断与日志用）。</summary>
    public string Directory => _directory;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loop = Task.Run(() => PumpLoopAsync(_cts.Token));

        _logger.LogInformation("[PcgLivePump] 内容包推送泵已启动。目录={Directory}", _directory);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            _cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已停过。
        }

        if (_loop != null)
        {
            try
            {
                await _loop.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
            }
            catch (Exception)
            {
                // 停机路径上的等待失败不影响退出。
            }
        }

        _cts?.Dispose();
        _cts = null;
    }

    private async Task PumpLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await PollAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[PcgLivePump] 轮询失败（下一轮重试）。目录={Directory}", _directory);
            }

            try
            {
                await Task.Delay(PollInterval, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>扫一遍目录并推送变化的世界；返回真正推送出去的世界数（诊断与测试用）。</summary>
    internal async Task<int> PollAsync(CancellationToken cancellationToken)
    {
        if (!System.IO.Directory.Exists(_directory))
        {
            if (!_missingDirectoryLogged)
            {
                _logger.LogInformation("[PcgLivePump] 内容包目录不存在，空转等待：{Directory}", _directory);
                _missingDirectoryLogged = true;
            }

            return 0;
        }

        _missingDirectoryLogged = false;

        var entries = PcgLivePackCatalog.Load(_directory, out var rejects);
        LogRejects(rejects);

        int pushed = 0;

        for (int i = 0; i < entries.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var entry = entries[i];

            _lastPushed.TryGetValue(entry.WorldId, out var last);

            if (!PcgLivePackCatalog.IsNewer(entry, last.Revision, last.Checksum))
                continue;

            if (await PushAsync(entry, cancellationToken))
            {
                _lastPushed[entry.WorldId] = (entry.Revision, entry.Checksum);
                pushed++;
            }
        }

        return pushed;
    }

    /// <summary>把一版内容包写给目标角色；没有任何在线目标时返回 false（不记账，等人进来再发）。</summary>
    private async Task<bool> PushAsync(PcgLivePackCatalog.Entry entry, CancellationToken cancellationToken)
    {
        IReadOnlyCollection<ulong> online;

        try
        {
            online = await _pushService.GetOnlineCharacterIdsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[PcgLivePump] 取在线集合失败，本轮跳过。世界={World}", entry.WorldId);
            return false;
        }

        if (online == null || online.Count == 0)
        {
            _logger.LogDebug("[PcgLivePump] 本网关没有在线角色，世界 {World} 修订 {Revision} 等有人再发。",
                entry.WorldId, entry.Revision);
            return false;
        }

        IReadOnlyCollection<ulong> targets = online;

        if (_regionSubscriptions != null && _regionSubscriptions.Count > 0)
        {
            var filtered = new List<ulong>(online.Count);

            foreach (ulong characterId in online)
            {
                long id = (long)characterId;

                // 没登记的连接按"关心"处理：刚登录/订阅包还在路上时把它过滤掉，
                // 这一版就永远不会再发给它（泵按世界记账，修订不前进不会重推）。
                bool registered = _regionSubscriptions.GetOwnerRegion(id) > 0 ||
                                  _regionSubscriptions.Get(id).Count > 0;

                if (!registered || _regionSubscriptions.IsSubscribed(id, entry.WorldId))
                    filtered.Add(characterId);
            }

            if (filtered.Count == 0)
            {
                _logger.LogDebug("[PcgLivePump] 世界 {World} 没有在线订阅者，修订 {Revision} 等下一个订阅。",
                    entry.WorldId, entry.Revision);
                return false;
            }

            targets = filtered;
        }

        var wire = PcgLivePackWireMessage.FromPack(entry.Pack);

        try
        {
            await _pushService.PushAsync(wire, targets);
        }
        catch (Exception ex)
        {
            // 不记账：下一轮重试。单次写失败不能让这一版永远消失。
            _logger.LogWarning(ex, "[PcgLivePump] 推送世界 {World} 修订 {Revision} 失败。", entry.WorldId, entry.Revision);
            return false;
        }

        _logger.LogInformation(
            "[PcgLivePump] 已推送世界 {World} 修订 {Revision}（{Snapshot}，签名={Signed}，{Chunks} 块）给 {Count} 个角色。",
            entry.WorldId, entry.Revision, entry.Pack.Snapshot ? "整包快照" : "增量",
            string.IsNullOrEmpty(entry.Pack.Signature) ? "缺失（客户端会拒收）" : entry.Pack.KeyId,
            entry.Pack.Chunks?.Length ?? 0, targets.Count);

        return true;
    }

    private void LogRejects(List<string> rejects)
    {
        if (rejects == null || rejects.Count == 0)
            return;

        for (int i = 0; i < rejects.Count; i++)
        {
            string line = rejects[i];

            if (string.IsNullOrEmpty(line) || !_loggedRejects.Add(line))
                continue;

            _logger.LogWarning("[PcgLivePump] 内容包被拒：{Reason}", line);
        }

        // 坏文件被修好后，旧的拒绝串会一直留着（只是抑制重复日志）；数量上限防止目录被恶意塞满。
        if (_loggedRejects.Count > 512)
        {
            _loggedRejects.Clear();
        }
    }
}
