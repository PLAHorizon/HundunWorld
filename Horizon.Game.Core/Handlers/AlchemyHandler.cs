using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Economy;
using Horizon.Game.Sim.Npcs;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;

namespace Horizon.Game.Core.Handlers
{
    public class AlchemyHandler : MessageHandlerBase
    {
        private readonly Horizon.Game.Core.Sim.Server.DsEntityRegistry? _entityRegistry;
        private readonly Horizon.Game.Core.World.IShardRouter? _shardRouter;

        public AlchemyHandler(
            ILogger<MessageHandlerBase> logger,
            IClusterClient clusterClient,
            HorizonMessageAdapter adapter,
            Horizon.Game.Core.Sim.Server.DsEntityRegistry? entityRegistry = null,
            Horizon.Game.Core.World.IShardRouter? shardRouter = null) : base(logger, clusterClient, adapter)
        {
            _entityRegistry = entityRegistry;
            _shardRouter = shardRouter;
        }

        public override List<MessageType> MessageTypes { get; } = new() { MessageType.Alchemy };
        public override ServiceType ServiceType => ServiceType.Game;

        public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
        {
            var request = message.Body as AlchemyRequest;
            if (request == null || request.CharacterId == 0)
                return (true, CreateHorizonMessage(new AlchemyResponse { Success = false, Message = "请求无效" }));
            if (request.Action != 2 && string.IsNullOrEmpty(request.OperationId))
                return CreateResponse(request, new AlchemyResponse { Success = false, Message = "炼丹操作号无效" });

            return request.Action switch
            {
                1 => await HandleLearnAsync(request),
                2 => await HandleListAsync(request),
                _ => await HandleCraftAsync(request),
            };
        }

        private (bool IsSuccess, HorizonMessagePacket MessagePacket) CreateResponse(AlchemyRequest request, AlchemyResponse response)
        {
            response.OperationId = request.OperationId;
            response.Type = MessageType.Alchemy;
            response.ServiceType = ServiceType.Game;
            return (true, CreateHorizonMessage(response));
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleListAsync(AlchemyRequest request)
        {
            var response = new AlchemyResponse();
            try
            {
                var resolved = await ResolveStationAsync(request.CharacterId, request.EntityId);
                if (!resolved.Ok)
                {
                    response.Message = resolved.Reason;
                    return CreateResponse(request, response);
                }

                await PopulateAsync(response, request, resolved.NpcId);
                response.Success = true;
                response.Message = $"百草炉丹方 {response.Recipes.Count} 个";
                return CreateResponse(request, response);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "拉取炼丹清单失败 CharacterId={CharacterId}", request.CharacterId);
                response.Message = "拉取炼丹清单失败";
                return CreateResponse(request, response);
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleLearnAsync(AlchemyRequest request)
        {
            var response = new AlchemyResponse();
            ICurrencyOperationGrain? wallet = null;
            var fee = 0L;
            var spent = false;
            try
            {
                var resolved = await ResolveStationAsync(request.CharacterId, request.EntityId);
                if (!resolved.Ok)
                {
                    response.Message = resolved.Reason;
                    return CreateResponse(request, response);
                }

                var recipe = AlchemyRecipe(request.RecipeId);
                if (recipe == null)
                {
                    response.Message = "这张丹方不存在";
                    return CreateResponse(request, response);
                }

                var taught = NpcCraftCore.FindTaughtRecipeRow(NpcContent.TrainerRows(resolved.NpcId), recipe.RecipeId);
                if (taught == null)
                {
                    response.Message = "这位前辈不教这张丹方";
                    return CreateResponse(request, response);
                }

                fee = taught.Value.CostGold;
                if (fee > 0)
                {
                    wallet = _clusterClient.GetGrain<ICurrencyOperationGrain>((long)request.CharacterId);
                    var spend = await wallet.SpendWithOperationAsync(
                        WalletCurrency.Gold, fee, $"alchemy_learn:{recipe.RecipeId}", request.OperationId + ":learn:spend");
                    if (!spend.Ok)
                    {
                        response.Message = "纹银不足，学不了这张丹方";
                        return CreateResponse(request, response);
                    }
                    spent = true;
                }

                var grain = _clusterClient.GetGrain<IWuxingAlchemyGrain>(GrainKeys.ForEntity(request.CharacterId));
                var learned = await grain.LearnAlchemyRecipeAsync(BuildDefinition(recipe), request.OperationId + ":learn");
                if (!learned && spent)
                {
                    var refund = await wallet!.AddWithOperationAsync(
                        WalletCurrency.Gold, fee, $"alchemy_learn_refund:{recipe.RecipeId}", request.OperationId + ":learn:refund");
                    if (!refund.Ok) Logger.LogError("炼丹退学费失败 CharacterId={CharacterId} OperationId={OperationId}", request.CharacterId, request.OperationId);
                }

                try
                {
                    await PopulateAsync(response, request, resolved.NpcId);
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "学习丹方后刷新清单失败 CharacterId={CharacterId}", request.CharacterId);
                }
                response.Success = learned;
                response.Message = learned ? $"已学会「{recipe.Name}」" : "这张丹方已经学会了";
                response.ConsumedGold = learned ? fee : 0;
                return CreateResponse(request, response);
            }
            catch (Exception ex)
            {
                if (spent)
                {
                    try
                    {
                        var refund = await wallet!.AddWithOperationAsync(
                            WalletCurrency.Gold, fee, $"alchemy_learn_refund:{request.RecipeId}", request.OperationId + ":learn:refund");
                        if (!refund.Ok) Logger.LogError("炼丹异常退学费失败 CharacterId={CharacterId} OperationId={OperationId}", request.CharacterId, request.OperationId);
                    }
                    catch (Exception refundEx)
                    {
                        Logger.LogError(refundEx, "炼丹异常退学费抛出 CharacterId={CharacterId} OperationId={OperationId}", request.CharacterId, request.OperationId);
                    }
                }
                Logger.LogError(ex, "学习丹方失败 CharacterId={CharacterId} RecipeId={RecipeId} OperationId={OperationId}", request.CharacterId, request.RecipeId, request.OperationId);
                response.Message = "学习丹方失败";
                return CreateResponse(request, response);
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleCraftAsync(AlchemyRequest request)
        {
            var response = new AlchemyResponse();
            IInventoryItemGrantGrain? inventory = null;
            ICurrencyOperationGrain? wallet = null;
            var fee = 0L;
            var materialsConsumed = false;
            var goldSpent = false;
            ItemInfo? granted = null;
            try
            {
                var resolved = await ResolveStationAsync(request.CharacterId, request.EntityId);
                if (!resolved.Ok)
                {
                    response.Message = resolved.Reason;
                    return CreateResponse(request, response);
                }

                var recipe = AlchemyRecipe(request.RecipeId);
                if (recipe == null)
                {
                    response.Message = "这张丹方不存在";
                    return CreateResponse(request, response);
                }
                if (!NpcCraftCore.StationIdentityOk(recipe.StationNpcId, resolved.NpcId))
                {
                    response.Message = "这里不是这座丹方的百草炉";
                    return CreateResponse(request, response);
                }

                inventory = _clusterClient.GetGrain<IInventoryItemGrantGrain>(GrainKeys.ForEntity(request.CharacterId));
                var held = await SnapshotHeldAsync(inventory);
                var grain = _clusterClient.GetGrain<IWuxingAlchemyGrain>(GrainKeys.ForEntity(request.CharacterId));
                var attempt = await grain.PrepareAlchemyAsync(
                    request.OperationId, request.RecipeId, request.PrimaryElement, request.SecondaryElement, held);
                if (!attempt.Accepted)
                {
                    response.Message = attempt.Message;
                    response.Result = attempt;
                    await PopulateAsync(response, request, resolved.NpcId);
                    return CreateResponse(request, response);
                }

                var expected = BuildDefinition(recipe);
                if (!MaterialsMatch(expected.RequiredMaterials, attempt.Materials))
                {
                    attempt.Accepted = false;
                    attempt.Message = "丹方材料与已保存的开炉记录不一致";
                    await grain.AbortAlchemyOperationAsync(request.OperationId, attempt.Message);
                    response.Message = attempt.Message;
                    response.Result = attempt;
                    return CreateResponse(request, response);
                }

                materialsConsumed = await inventory.ConsumeAlchemyMaterialsAsync(request.OperationId, attempt.Materials);
                if (!materialsConsumed)
                {
                    attempt.Accepted = false;
                    attempt.Message = "药材或火候不足";
                    await grain.AbortAlchemyOperationAsync(request.OperationId, attempt.Message);
                    response.Message = attempt.Message;
                    response.Result = attempt;
                    await PopulateAsync(response, request, resolved.NpcId);
                    return CreateResponse(request, response);
                }

                fee = recipe.CostGold;
                if (fee > 0)
                {
                    wallet = _clusterClient.GetGrain<ICurrencyOperationGrain>((long)request.CharacterId);
                    var spend = await wallet.SpendWithOperationAsync(
                        WalletCurrency.Gold, fee, $"alchemy_craft:{recipe.RecipeId}", request.OperationId + ":craft:spend");
                    if (!spend.Ok)
                    {
                        await RollbackCraftAsync(inventory, wallet, request, fee, goldSpent: false, granted: null);
                        attempt.Accepted = false;
                        attempt.Message = spend.Reject == (int)WalletReject.InsufficientFunds ? "纹银不足" : "扣除工费失败";
                        await grain.AbortAlchemyOperationAsync(request.OperationId, attempt.Message);
                        response.Message = attempt.Message;
                        response.Result = attempt;
                        await PopulateAsync(response, request, resolved.NpcId);
                        return CreateResponse(request, response);
                    }
                    goldSpent = true;
                }

                if (attempt.Success)
                {
                    granted = await inventory.GrantAlchemyItemAsync(request.OperationId, recipe.ProductItemId, attempt.Quality);
                    if (granted == null)
                    {
                        await RollbackCraftAsync(inventory, wallet, request, fee, goldSpent, granted: null);
                        attempt.Accepted = false;
                        attempt.Message = "背包放不下成丹";
                        await grain.AbortAlchemyOperationAsync(request.OperationId, attempt.Message);
                        response.Message = attempt.Message;
                        response.Result = attempt;
                        await PopulateAsync(response, request, resolved.NpcId);
                        return CreateResponse(request, response);
                    }
                }

                var committed = await grain.CommitAlchemyAsync(
                    request.OperationId, granted?.ItemId ?? 0, attempt.Success ? recipe.ProductItemId : 0);
                if (!committed.Accepted)
                {
                    await RollbackCraftAsync(inventory, wallet, request, fee, goldSpent, granted);
                    await grain.AbortAlchemyOperationAsync(request.OperationId, committed.Message);
                    response.Message = committed.Message;
                    response.Result = committed;
                    await PopulateAsync(response, request, resolved.NpcId);
                    return CreateResponse(request, response);
                }

                response.Success = committed.Success;
                response.Message = committed.Message;
                response.Result = committed;
                response.ConsumedGold = fee;
                response.ConsumedMaterials = attempt.Materials;
                if (granted != null) response.CraftedItems.Add(granted);
                try
                {
                    await PopulateAsync(response, request, resolved.NpcId, committed);
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "炼丹已结算但刷新清单失败 CharacterId={CharacterId} OperationId={OperationId}", request.CharacterId, request.OperationId);
                }
                return CreateResponse(request, response);
            }
            catch (Exception ex)
            {
                var grain = _clusterClient.GetGrain<IWuxingAlchemyGrain>(GrainKeys.ForEntity(request.CharacterId));
                AlchemyResult? settled = null;
                try
                {
                    settled = await grain.GetAlchemyOperationAsync(request.OperationId);
                }
                catch (Exception lookupEx)
                {
                    Logger.LogError(lookupEx, "查询炼丹权威结算失败 CharacterId={CharacterId} OperationId={OperationId}", request.CharacterId, request.OperationId);
                }
                if (settled is { Accepted: true, Committed: true })
                {
                    response.Success = settled.Success;
                    response.Message = settled.Message;
                    response.Result = settled;
                    response.ConsumedGold = fee;
                    response.ConsumedMaterials = settled.Materials;
                    if (settled.Success) response.CraftedItems.Add(new ItemInfo { ItemId = settled.OutputItemId, TemplateId = settled.OutputTemplateId, Count = 1, Quality = settled.Quality });
                    return CreateResponse(request, response);
                }

                if (inventory != null)
                    await RollbackCraftAsync(inventory, wallet, request, fee, goldSpent, granted);
                try
                {
                    await grain.AbortAlchemyOperationAsync(request.OperationId, "炼丹结算异常，已停止重复结算");
                }
                catch (Exception abortEx)
                {
                    Logger.LogError(abortEx, "停止炼丹操作失败 CharacterId={CharacterId} OperationId={OperationId}", request.CharacterId, request.OperationId);
                }
                Logger.LogError(ex, "炼丹结算失败 CharacterId={CharacterId} RecipeId={RecipeId} OperationId={OperationId}", request.CharacterId, request.RecipeId, request.OperationId);
                response.Success = false;
                response.Message = "炼丹结算失败，补偿结果已记录";
                return CreateResponse(request, response);
            }
        }

        private async Task RollbackCraftAsync(
            IInventoryItemGrantGrain inventory, ICurrencyOperationGrain? wallet,
            AlchemyRequest request, long fee, bool goldSpent, ItemInfo? granted)
        {
            try
            {
                if (!await inventory.RefundAlchemyGrantAsync(request.OperationId) && granted != null)
                    Logger.LogError("炼丹撤销发货失败 CharacterId={CharacterId} OperationId={OperationId} ItemId={ItemId}", request.CharacterId, request.OperationId, granted.ItemId);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "炼丹撤销发货异常 CharacterId={CharacterId} OperationId={OperationId}", request.CharacterId, request.OperationId);
            }
            try
            {
                if (!await inventory.RefundAlchemyMaterialsAsync(request.OperationId))
                    Logger.LogError("炼丹退料失败 CharacterId={CharacterId} OperationId={OperationId}", request.CharacterId, request.OperationId);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "炼丹退料异常 CharacterId={CharacterId} OperationId={OperationId}", request.CharacterId, request.OperationId);
            }
            if (wallet == null || fee <= 0 || !goldSpent) return;
            try
            {
                var refund = await wallet.AddWithOperationAsync(
                    WalletCurrency.Gold, fee, $"alchemy_refund:{request.RecipeId}", request.OperationId + ":craft:refund");
                if (!refund.Ok) Logger.LogError("炼丹退工费失败 CharacterId={CharacterId} OperationId={OperationId}", request.CharacterId, request.OperationId);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "炼丹退工费异常 CharacterId={CharacterId} OperationId={OperationId}", request.CharacterId, request.OperationId);
            }
        }

        private static bool MaterialsMatch(List<AlchemyMaterial> expected, List<AlchemyMaterial> actual) =>
            expected.Count == actual.Count && expected.Zip(actual).All(pair =>
                pair.First.ItemId == pair.Second.ItemId && pair.First.Count == pair.Second.Count);

        private async Task PopulateAsync(AlchemyResponse response, AlchemyRequest request, int npcId, AlchemyResult? committed = null)
        {
            var inventory = _clusterClient.GetGrain<IInventoryGrain>(GrainKeys.ForEntity(request.CharacterId));
            var held = await SnapshotHeldAsync(inventory);
            var grain = _clusterClient.GetGrain<IWuxingAlchemyGrain>(GrainKeys.ForEntity(request.CharacterId));
            var learned = await grain.GetAlchemyRecipesAsync();
            var learnedIds = learned.Select(r => r.RecipeId).ToHashSet();
            var recipes = AvailableRecipes(npcId);
            foreach (var recipe in recipes)
            {
                foreach (var material in recipe.RequiredMaterials)
                {
                    held.TryGetValue(material.ItemId, out var have);
                    material.Held = have;
                }
                if (learnedIds.Contains(recipe.RecipeId))
                {
                    var preview = await grain.PreviewAlchemyAsync(
                        recipe.RecipeId, recipe.RequiredPrimaryElement, recipe.RequiredSecondaryElement);
                    recipe.PreviewSuccessRate = preview.SuccessRate;
                }
            }

            response.Recipes = recipes;
            response.LearnedRecipes = learned;
            response.Proficiency = committed?.Proficiency ?? await grain.GetAlchemyProficiencyAsync();
            response.History = await grain.GetAlchemyHistoryAsync();
            var fuelIds = recipes.SelectMany(r => r.RequiredMaterials).Where(m => m.IsFuel).Select(m => m.ItemId).ToHashSet();
            response.HerbCount = held.Where(p => !fuelIds.Contains((int)p.Key)).Sum(p => p.Value);
        }

        private static List<AlchemyRecipe> AvailableRecipes(int npcId)
        {
            var taughtIds = NpcContent.TrainerRows(npcId)
                .Where(r => r.Service == NpcTrainerService.Recipe)
                .Select(r => r.SkillId)
                .ToHashSet();
            var list = NpcContent.AllRecipes()
                .Where(r => r.CraftKind == NpcCraftKind.Alchemy &&
                    (r.StationNpcId == npcId || taughtIds.Contains(r.RecipeId)))
                .Select(BuildDefinition)
                .ToList();
            list.Sort(static (a, b) => a.RecipeId.CompareTo(b.RecipeId));
            return list;
        }

        private static NpcCraftRecipeSnapshot? AlchemyRecipe(int recipeId)
        {
            var recipe = NpcContent.Recipe(recipeId);
            return recipe != null && recipe.CraftKind == NpcCraftKind.Alchemy && recipe.Alchemy != null
                ? recipe : null;
        }

        private static AlchemyRecipe BuildDefinition(NpcCraftRecipeSnapshot recipe)
        {
            var metadata = recipe.Alchemy!;
            var definition = new AlchemyRecipe
            {
                RecipeId = recipe.RecipeId,
                Name = recipe.Name,
                RequiredPrimaryElement = metadata.RequiredPrimaryElement,
                RequiredSecondaryElement = metadata.RequiredSecondaryElement,
                OutputItemId = recipe.ProductItemId,
                BaseProficiencyGain = metadata.BaseProficiencyGain,
                MinProficiency = metadata.MinProficiency,
                Description = metadata.Description,
                Tier = metadata.Tier,
                CostGold = recipe.CostGold,
                LearnCostGold = metadata.LearnCostGold,
                BaseSuccessRate = metadata.BaseSuccessRate,
                EffectLines = new List<string>(metadata.EffectLines)
            };
            foreach (var material in recipe.Materials)
            {
                definition.RequiredMaterials.Add(new AlchemyMaterial
                {
                    ItemId = material.ItemId,
                    Name = material.Name,
                    Count = material.NeedCount,
                    Season = material.Season,
                    IsFuel = material.IsFuel
                });
            }
            return definition;
        }

        private readonly record struct StationResolution(bool Ok, string Reason, int NpcId);

        private async Task<StationResolution> ResolveStationAsync(ulong characterId, ulong entityId)
        {
            try
            {
                if (entityId == 0) return new(false, "请先与百草炉交互", 0);
                var shardId = _shardRouter?.Resolve((long)characterId) ?? 0L;
                var character = _clusterClient.GetGrain<ICharacterGrain>((long)characterId);
                var position = await character.GetLastPositionAsync();
                if (!position.HasValue) return new(false, "读不到你的位置，无法结算", 0);
                var currentPosition = position.Value;
                var flaxPosition = Sim.Server.QuestInteractionAuthority.ToFlax(currentPosition.X, currentPosition.Y, currentPosition.Z);
                var verdict = Sim.Server.QuestInteractionAuthority.Evaluate(_entityRegistry, shardId, entityId, flaxPosition);
                if (!verdict.Ok) return new(false, "与百草炉的距离或身份校验未通过", 0);
                if (!NpcContent.TryGetConfig(verdict.TemplateId, out var config) || config == null)
                    return new(false, "找不到这座百草炉", 0);
                if ((config.ServiceFlags & (uint)NpcServiceBits.AlchemyStation) == 0)
                    return new(false, "这里不是炼丹设施", 0);
                return new(true, "", verdict.TemplateId);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "解析炼丹设施失败 CharacterId={CharacterId} EntityId={EntityId}", characterId, entityId);
                return new(false, "解析炼丹设施失败", 0);
            }
        }

        private static async Task<Dictionary<long, int>> SnapshotHeldAsync(IInventoryGrain inventory)
        {
            var held = new Dictionary<long, int>();
            var info = await inventory.GetInventoryAsync();
            if (info?.Items == null) return held;
            foreach (var item in info.Items)
            {
                if (item == null || item.TemplateId <= 0 || item.Count <= 0) continue;
                held.TryGetValue(item.TemplateId, out var sum);
                held[item.TemplateId] = sum + item.Count;
            }
            return held;
        }
    }
}
