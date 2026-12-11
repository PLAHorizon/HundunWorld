using Horizon.Core.Security;
using Horizon.Game.Core.Interfaces;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging;
using Orleans;
using TouchSocket.Sockets;

namespace Horizon.Game.Core.Handlers;

/// <summary>区域天气查询与控制。身份只取已验签 AuthToken，区域归属取网关权威订阅。</summary>
public sealed class WorldWeatherHandler : MessageHandlerBase
{
    private readonly UserAuthTokenProvider _tokenProvider;
    private readonly IPcgRegionSubscriptionStore _subscriptions;
    private readonly IWorldWeatherPublisher? _publisher;
    private readonly ISessionBindingValidator? _sessionBinding;

    public WorldWeatherHandler(
        ILogger<MessageHandlerBase> logger,
        IClusterClient clusterClient,
        HorizonMessageAdapter adapter,
        UserAuthTokenProvider tokenProvider,
        IPcgRegionSubscriptionStore subscriptions,
        IWorldWeatherPublisher? publisher = null,
        ISessionBindingValidator? sessionBinding = null) : base(logger, clusterClient, adapter)
    {
        _tokenProvider = tokenProvider;
        _subscriptions = subscriptions;
        _publisher = publisher;
        _sessionBinding = sessionBinding;
    }

    public override List<MessageType> MessageTypes { get; } = new()
    {
        MessageType.WorldWeatherQuery,
        MessageType.WorldWeatherControl,
    };

    public override ServiceType ServiceType => ServiceType.System;

    public override async Task<(bool IsSuccess, MessageUnion? Response)> HandleAsync(
        ITcpSessionClient client, HorizonMessagePacket message)
    {
        _gameClient = client;
        return await RouteAsync(message);
    }

    public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
    {
        var (success, response) = await RouteAsync(message);
        return (success, CreateHorizonMessage(response ?? new ErrorMessage { Message = "天气请求无响应。" }));
    }

    private async Task<(bool IsSuccess, MessageUnion? Response)> RouteAsync(HorizonMessagePacket packet)
    {
        long characterId = ResolveCharacterId(packet);
        if (characterId <= 0)
            return (false, Error("身份无效或角色令牌已过期。"));
        if (!SessionBindingGuard.IsBound(_sessionBinding, GameClient?.Id, characterId))
            return (false, Error("角色与当前连接未绑定，或会话绑定服务不可用。"));

        switch (packet.Body)
        {
            case WorldWeatherQueryMessage query:
                if (query.RegionId <= 0 || !_subscriptions.IsSubscribed(characterId, query.RegionId))
                    return (false, Error("目标区域不是当前 OwnerRegion 或已订阅邻区。", query.RequestId));
                try
                {
                    var snapshot = await _clusterClient.GetGrain<IWorldWeatherGrain>(query.RegionId).GetAsync();
                    var message = snapshot.ToNetworkMessage();
                    // 权限查询失败只降级为只读；天气查看本身不依赖 GM 授权。
                    message.ControlAccess = await HasWorldWeatherPermissionAsync(characterId, ResolvePassportId(packet)) ? 1 : 2;
                    return (true, message);
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "[WorldWeather] 查询失败 region={RegionId}", query.RegionId);
                    return (false, Error("天气服务暂不可用。", query.RequestId));
                }

            case WorldWeatherControlMessage control:
                if (control.RegionId <= 0)
                    return (false, ControlResult(control.RequestId, false, "RegionId 无效。"));

                bool localRegion = _subscriptions.IsSubscribed(characterId, control.RegionId);
                // 非订阅区域只可能是授权 GM 的远程管理；最终是否有权由 Grain 判定。
                if (!localRegion && !await HasWorldWeatherPermissionAsync(characterId, ResolvePassportId(packet)))
                    return (false, ControlResult(control.RequestId, false, "不能控制未订阅区域，或缺少 WorldWeather 权限。"));

                try
                {
                    var result = await _clusterClient.GetGrain<IWorldWeatherGrain>(control.RegionId).ControlAsync(
                        new WorldWeatherControlRequest
                        {
                            OperatorCharacterId = characterId,
                            PassportId = ResolvePassportId(packet) ?? string.Empty,
                            RequestId = control.RequestId,
                            Op = control.Op,
                            Year = control.Year, Month = control.Month, Day = control.Day,
                            Hour = control.Hour, Minute = control.Minute,
                            GameMinutes = control.GameMinutes,
                            DayDurationSeconds = control.DayDurationSeconds,
                            Paused = control.Paused,
                            WeatherKind = control.WeatherKind,
                            Intensity = control.Intensity,
                            DurationGameMinutes = control.DurationGameMinutes,
                        });

                    if (result.Success && result.Snapshot != null && _publisher != null)
                    {
                        await _publisher.PublishAsync(new WorldWeatherBroadcastPayload
                        {
                            Snapshot = result.Snapshot,
                            IsSnapshot = false,
                        });
                    }

                    return (result.Success, ControlResult(control.RequestId, result.Success, result.Message, result.Snapshot,
                        result.OutcomeUnknown));
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "[WorldWeather] 控制失败 region={RegionId} operator={Operator}", control.RegionId, characterId);
                    return (false, ControlResult(control.RequestId, false, "天气服务暂不可用，修改未生效。"));
                }

            default:
                return (false, Error("未知天气消息。"));
        }
    }

    private async Task<bool> HasWorldWeatherPermissionAsync(long characterId, string? passportId = null)
    {
        try
        {
            var grant = await _clusterClient.GetGrain<IGmCommandGrain>(0L)
                                            .GetEffectiveScriptPermissionsAsync(characterId, passportId ?? string.Empty);
            return grant is { IsExpired: false } &&
                   ((ScriptPermissionFlags)grant.Flags & ScriptPermissionFlags.WorldWeather) == ScriptPermissionFlags.WorldWeather;
        }
        catch
        {
            return false;
        }
    }

    private long ResolveCharacterId(HorizonMessagePacket message)
    {
        string? raw = message.Header?.AuthToken;
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        var result = _tokenProvider.ValidateToken(raw);
        return result.IsValid && result.TokenData != null ? result.TokenData.CharacterId : 0;
    }

    private string? ResolvePassportId(HorizonMessagePacket message)
    {
        string? raw = message.Header?.AuthToken;
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var result = _tokenProvider.ValidateToken(raw);
        return result.IsValid && result.TokenData != null ? result.TokenData.PassportId : null;
    }

    private static WorldWeatherControlResultMessage ControlResult(
        long requestId, bool success, string text, WorldWeatherSnapshot? snapshot = null,
        bool outcomeUnknown = false) => new()
    {
        RequestId = requestId,
        Success = success,
        Message = text,
        Snapshot = snapshot?.ToNetworkMessage(),
        OutcomeUnknown = outcomeUnknown,
    };

    private static ErrorMessage Error(string text, long requestId = 0) => new()
    {
        ErrorCode = 403,
        Message = requestId == 0 ? text : $"请求 {requestId}：{text}",
    };
}
