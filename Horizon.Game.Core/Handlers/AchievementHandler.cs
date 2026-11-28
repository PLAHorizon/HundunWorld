using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TouchSocket.Sockets;

namespace Horizon.Game.Core.Handlers;

public class AchievementHandler : MessageHandlerBase
{
    public AchievementHandler(ILogger<MessageHandlerBase> logger, IClusterClient clusterClient,
        HorizonMessageAdapter adapter) : base(logger, clusterClient, adapter)
    {
    }

    public override List<MessageType> MessageTypes { get; } = new()
    {
        MessageType.AchievementListRequest,
        MessageType.AchievementClaimRequest,
    };

    public override ServiceType ServiceType => ServiceType.Game;

    public override Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
        => message.Body switch
        {
            AchievementListRequestMessage => HandleListAsync(message),
            AchievementClaimRequestMessage => HandleClaimAsync(message),
            _ => Task.FromResult((true, CreateHorizonMessage(new ErrorMessage { ErrorCode = 400, Message = "未知成就请求" }))),
        };

    private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleListAsync(HorizonMessagePacket message)
    {
        var response = new AchievementListResponseMessage();
        var request = message.Body as AchievementListRequestMessage;
        response.RequestId = request?.RequestId ?? 0;
        if (!TryGetCharacterId(message, request?.CharacterId ?? 0UL, out var characterId))
        {
            response.Success = false;
            response.Message = "身份校验失败";
            response.CharacterId = message.Header.CharacterId;
            return (true, CreateHorizonMessage(response));
        }
        response.CharacterId = characterId;

        try
        {
            var grain = _clusterClient.GetGrain<IAchievementGrain>(
                Horizon.Game.Core.Sim.Server.GrainKeyMapper.ToInventoryKey(characterId));
            var rows = await grain.GetAllAchievementsAsync();
            response.Achievements = new List<AchievementSummary>(rows.Count);
            foreach (var row in rows)
            {
                if (row == null) continue;
                response.Achievements.Add(new AchievementSummary
                {
                    AchievementId = row.AchievementId,
                    Name = row.IsHidden && !row.IsUnlocked ? "隐藏成就" : row.Name,
                    Category = row.Category,
                    Points = row.Points,
                    CurrentProgress = row.CurrentProgress,
                    TargetProgress = row.TargetProgress,
                    IsUnlocked = row.IsUnlocked,
                    Description = row.IsHidden && !row.IsUnlocked ? "" : row.Description,
                    UnlockTimestamp = row.UnlockTime.HasValue
                        ? new DateTimeOffset(row.UnlockTime.Value).ToUnixTimeSeconds() : 0,
                    RewardClaimed = row.RewardClaimed,
                    Rewards = row.Rewards ?? new Dictionary<string, int>(),
                    DisplayGroup = row.DisplayGroup,
                    DisplaySubGroup = row.DisplaySubGroup,
                    Quality = row.Quality,
                    IsHidden = row.IsHidden,
                    ConditionText = row.IsHidden && !row.IsUnlocked ? "隐藏成就 · 条件未知" : row.ConditionText,
                });
            }
            response.TotalPoints = await grain.GetTotalPointsAsync();
            response.UnlockedCount = await grain.GetUnlockedCountAsync();
            response.Success = true;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "读取成就列表失败。CharacterId={CharacterId}", characterId);
            response.Success = false;
            response.Message = "成就服务暂不可用";
        }
        return (true, CreateHorizonMessage(response));
    }

    private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleClaimAsync(HorizonMessagePacket message)
    {
        var response = new AchievementClaimResponseMessage();
        var request = message.Body as AchievementClaimRequestMessage;
        if (!TryGetCharacterId(message, request?.CharacterId ?? 0UL, out var characterId))
        {
            response.Message = "身份校验失败";
            return (true, CreateHorizonMessage(response));
        }
        response.AchievementId = request.AchievementId;

        try
        {
            var grain = _clusterClient.GetGrain<IAchievementGrain>(
                Horizon.Game.Core.Sim.Server.GrainKeyMapper.ToInventoryKey(characterId));
            var claim = await grain.BeginRewardClaimAsync(request.AchievementId);
            if (claim == null)
            {
                response.Message = "成就尚未解锁";
                return (true, CreateHorizonMessage(response));
            }
            if (claim.Message == "complete")
            {
                response.Success = true;
                response.Message = "奖励已领取";
                return (true, CreateHorizonMessage(response));
            }
            if (claim.Message == "busy")
            {
                response.Message = "奖励发放中，请稍后重试";
                return (true, CreateHorizonMessage(response));
            }

            var stage = claim.RewardClaimStage;
            if (stage == 1)
            {
                if (claim.Rewards.TryGetValue("exp", out var exp) && exp > 0)
                {
                    var result = await _clusterClient.GetGrain<ICharacterGrain>((long)characterId)
                        .AddExpWithOperationAsync(exp, $"achievement:{characterId}:{request.AchievementId}:exp");
                    if (result == null || !result.Success)
                    {
                        response.Message = "经验发放失败，请重试";
                        return (true, CreateHorizonMessage(response));
                    }
                }
                if (!await grain.CompleteRewardClaimStepAsync(request.AchievementId, 1, claim.RewardClaimLeaseId))
                {
                    response.Message = "奖励状态已变化，请刷新后重试";
                    return (true, CreateHorizonMessage(response));
                }
                stage = 2;
            }

            if (stage == 2)
            {
                if (claim.Rewards.TryGetValue("gold", out var gold) && gold > 0)
                {
                    var wallet = await _clusterClient.GetGrain<ICurrencyOperationGrain>((long)characterId)
                        .AddWithOperationAsync(Horizon.Game.Sim.Economy.WalletCurrency.Gold, gold,
                            $"achievement:{request.AchievementId}",
                            $"achievement:{characterId}:{request.AchievementId}:gold");
                    if (wallet == null || !wallet.Ok
                        || (!wallet.Duplicate && wallet.BalanceAfter - wallet.BalanceBefore != gold))
                    {
                        response.Message = "金币发放失败，请重试";
                        return (true, CreateHorizonMessage(response));
                    }
                }
                if (!await grain.CompleteRewardClaimStepAsync(request.AchievementId, 2, claim.RewardClaimLeaseId))
                {
                    response.Message = "奖励状态已变化，请刷新后重试";
                    return (true, CreateHorizonMessage(response));
                }
            }

            response.Success = true;
            response.Message = "奖励已领取";
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "领取成就奖励失败。CharacterId={CharacterId} AchievementId={AchievementId}",
                characterId, request.AchievementId);
            response.Message = "奖励发放中断，请重试";
        }
        return (true, CreateHorizonMessage(response));
    }

    private static bool TryGetCharacterId(HorizonMessagePacket message, ulong requested, out ulong characterId)
    {
        characterId = message.Header.CharacterId;
        return characterId != 0UL && (requested == 0UL || requested == characterId);
    }
}
