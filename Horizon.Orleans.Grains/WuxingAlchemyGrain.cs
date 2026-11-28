using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.Runtime;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Horizon.Orleans.Grains
{
    public class WuxingAlchemyGrain : Grain, IWuxingAlchemyGrain
    {
        private readonly ILogger<WuxingAlchemyGrain> _logger;
        private readonly IPersistentState<AlchemyState> _alchemyState;

        public WuxingAlchemyGrain(
            ILogger<WuxingAlchemyGrain> logger,
            [PersistentState("alchemy", "GameStore")] IPersistentState<AlchemyState> alchemyState)
        {
            _logger = logger;
            _alchemyState = alchemyState;
        }

        public override async Task OnActivateAsync(CancellationToken cancellationToken)
        {
            _alchemyState.State.LearnedRecipes ??= new Dictionary<int, AlchemyRecipe>();
            _alchemyState.State.AlchemyHistory ??= new List<AlchemyHistoryEntry>();
            _alchemyState.State.Operations ??= new Dictionary<string, AlchemyResult>();
            _alchemyState.State.LearnOperations ??= new Dictionary<string, bool>();
            await base.OnActivateAsync(cancellationToken);
        }

        public async Task<bool> LearnAlchemyRecipeAsync(AlchemyRecipe definition, string operationId)
        {
            if (string.IsNullOrEmpty(operationId) || !IsUsable(definition)) return false;
            if (_alchemyState.State.LearnOperations.TryGetValue(operationId, out var learned)) return learned;
            if (_alchemyState.State.LearnedRecipes.ContainsKey(definition.RecipeId)) return false;

            _alchemyState.State.LearnedRecipes[definition.RecipeId] = Clone(definition);
            _alchemyState.State.LearnOperations[operationId] = true;
            await _alchemyState.WriteStateAsync();
            return true;
        }

        public Task<AlchemyResult> PreviewAlchemyAsync(int recipeId, int primaryElement, int secondaryElement)
        {
            var recipe = FindLearned(recipeId);
            if (recipe == null) return Task.FromResult(Reject(recipeId, 1, "尚未学会这张丹方"));
            if (_alchemyState.State.Proficiency < recipe.MinProficiency)
                return Task.FromResult(Reject(recipeId, 2, "炼丹熟练度不足"));
            if (!ElementsMatch(recipe, primaryElement, secondaryElement))
                return Task.FromResult(Reject(recipeId, 4, "五行搭配与丹方不符"));

            var harmony = CombatCalculator.GetWuxingSynergyMultiplier(primaryElement, secondaryElement);
            var rate = CalculateSuccessRate(recipe, _alchemyState.State.Proficiency, harmony);
            return Task.FromResult(new AlchemyResult
            {
                Accepted = true,
                RecipeId = recipeId,
                SuccessRate = rate,
                ElementalHarmony = harmony,
                Message = "可预览"
            });
        }

        public async Task<AlchemyResult> PrepareAlchemyAsync(
            string operationId, int recipeId, int primaryElement, int secondaryElement, Dictionary<long, int> held)
        {
            if (string.IsNullOrEmpty(operationId)) return Reject(recipeId, 4, "炼丹操作号无效");
            if (_alchemyState.State.Operations.TryGetValue(operationId, out var prior))
            {
                return prior.RecipeId == recipeId &&
                    prior.PrimaryElement == primaryElement && prior.SecondaryElement == secondaryElement
                    ? CloneResult(prior)
                    : Reject(recipeId, 4, "炼丹操作号已被其他丹方使用");
            }

            var recipe = FindLearned(recipeId);
            if (recipe == null) return Reject(recipeId, 1, "尚未学会这张丹方", operationId);
            if (_alchemyState.State.Proficiency < recipe.MinProficiency)
                return Reject(recipeId, 2, "炼丹熟练度不足", operationId);
            if (!IsUsable(recipe)) return Reject(recipeId, 4, "丹方数据不完整", operationId);
            if (!ElementsMatch(recipe, primaryElement, secondaryElement))
                return Reject(recipeId, 4, "五行搭配与丹方不符", operationId);

            var materials = new List<AlchemyMaterial>(recipe.RequiredMaterials.Count);
            held ??= new Dictionary<long, int>();
            foreach (var need in recipe.RequiredMaterials)
            {
                if (need == null || need.ItemId <= 0 || need.Count <= 0)
                    return Reject(recipeId, 4, "丹方材料数据不完整", operationId);
                held.TryGetValue(need.ItemId, out var have);
                if (have < need.Count)
                {
                    return new AlchemyResult
                    {
                        Accepted = false,
                        Reject = 3,
                        RecipeId = recipeId,
                        OperationId = operationId,
                        Message = $"缺少{DisplayName(need)} {need.Count - have} 份",
                        Materials = materials
                    };
                }
                materials.Add(CloneMaterial(need, have));
            }

            var harmony = CombatCalculator.GetWuxingSynergyMultiplier(primaryElement, secondaryElement);
            var rate = CalculateSuccessRate(recipe, _alchemyState.State.Proficiency, harmony);
            var success = Random.Shared.NextDouble() <= rate;
            var quality = success ? CalculateAlchemyQuality(harmony, ProficiencyBonus(_alchemyState.State.Proficiency)) : 0;
            var gain = recipe.BaseProficiencyGain * (success ? harmony : 0.25f);
            var result = new AlchemyResult
            {
                Accepted = true,
                Success = success,
                RecipeId = recipeId,
                OperationId = operationId,
                Message = success ? "成丹" : "炸炉",
                Quality = quality,
                ProficiencyGain = gain,
                ElementalHarmony = harmony,
                SuccessRate = rate,
                Materials = materials,
                PrimaryElement = primaryElement,
                SecondaryElement = secondaryElement
            };
            _alchemyState.State.Operations[operationId] = result;
            try
            {
                await _alchemyState.WriteStateAsync();
            }
            catch
            {
                _alchemyState.State.Operations.Remove(operationId);
                throw;
            }
            return CloneResult(result);
        }

        public async Task<AlchemyResult> CommitAlchemyAsync(
            string operationId, long outputInstanceId, int outputTemplateId)
        {
            if (string.IsNullOrEmpty(operationId) || !_alchemyState.State.Operations.TryGetValue(operationId, out var prepared))
                return Reject(0, 4, "找不到有效的开炉记录", operationId);
            if (prepared.Committed)
            {
                return prepared.OutputItemId == outputInstanceId && prepared.OutputTemplateId == outputTemplateId
                    ? CloneResult(prepared)
                    : Reject(prepared.RecipeId, 4, "开炉操作已经结算", operationId);
            }

            if (!prepared.Accepted || prepared.Committed) return CloneResult(prepared);
            var recipe = FindLearned(prepared.RecipeId);
            if (recipe == null) return Reject(prepared.RecipeId, 1, "尚未学会这张丹方", operationId);
            if (prepared.Success)
            {
                if (outputInstanceId <= 0 || outputTemplateId != recipe.OutputItemId)
                    return Reject(prepared.RecipeId, 4, "成丹发货回执无效", operationId);
            }
            else if (outputInstanceId != 0 || outputTemplateId != 0)
            {
                return Reject(prepared.RecipeId, 4, "炸炉不应产生发货回执", operationId);
            }

            prepared.OutputItemId = outputInstanceId;
            prepared.OutputTemplateId = outputTemplateId;
            prepared.InstanceItemId = outputInstanceId;
            prepared.Proficiency = _alchemyState.State.Proficiency + prepared.ProficiencyGain;
            prepared.Committed = true;
            _alchemyState.State.Proficiency = prepared.Proficiency;
            var message = prepared.Success ? $"炼丹成功（品质：{CraftingGrain.GetQualityName(prepared.Quality)}）" : "炼丹失败，药材已化为炉灰";
            prepared.Message = message;
            _alchemyState.State.AlchemyHistory.Add(new AlchemyHistoryEntry
            {
                RecipeId = prepared.RecipeId,
                RecipeName = recipe.Name,
                Success = prepared.Success,
                Timestamp = DateTime.UtcNow,
                OutputItemId = outputInstanceId,
                Quality = prepared.Success ? prepared.Quality : 0,
                PrimaryElement = prepared.PrimaryElement,
                SecondaryElement = prepared.SecondaryElement,
                Message = message
            });
            if (_alchemyState.State.AlchemyHistory.Count > 100)
                _alchemyState.State.AlchemyHistory.RemoveRange(0, _alchemyState.State.AlchemyHistory.Count - 100);

            await _alchemyState.WriteStateAsync();
            return CloneResult(prepared);
        }

        public Task<AlchemyResult?> GetAlchemyOperationAsync(string operationId)
        {
            return Task.FromResult(!string.IsNullOrEmpty(operationId) &&
                _alchemyState.State.Operations.TryGetValue(operationId, out var result)
                ? CloneResult(result) : null);
        }

        public async Task<AlchemyResult> AbortAlchemyOperationAsync(string operationId, string message)
        {
            if (string.IsNullOrEmpty(operationId) || !_alchemyState.State.Operations.TryGetValue(operationId, out var result))
                return Reject(0, 4, "找不到有效的开炉记录", operationId);
            if (result.Committed) return CloneResult(result);
            result.Accepted = false;
            result.Committed = true;
            result.Reject = 5;
            result.Message = string.IsNullOrWhiteSpace(message) ? "开炉已取消" : message;
            await _alchemyState.WriteStateAsync();
            return CloneResult(result);
        }

        public Task<List<AlchemyRecipe>> GetAlchemyRecipesAsync()
        {
            return Task.FromResult(_alchemyState.State.LearnedRecipes.Values.Select(Clone).ToList());
        }

        public Task<List<AlchemyHistoryEntry>> GetAlchemyHistoryAsync()
        {
            return Task.FromResult(new List<AlchemyHistoryEntry>(_alchemyState.State.AlchemyHistory));
        }

        public Task<float> GetAlchemyProficiencyAsync()
        {
            return Task.FromResult(_alchemyState.State.Proficiency);
        }

        private AlchemyRecipe? FindLearned(int recipeId)
        {
            return _alchemyState.State.LearnedRecipes.TryGetValue(recipeId, out var recipe) ? recipe : null;
        }

        private static AlchemyResult Reject(int recipeId, int reject, string message, string operationId = "") => new()
        {
            Accepted = false,
            Success = false,
            RecipeId = recipeId,
            Reject = reject,
            OperationId = operationId,
            Message = message
        };

        private static bool ElementsMatch(AlchemyRecipe recipe, int primaryElement, int secondaryElement) =>
            recipe.RequiredPrimaryElement == primaryElement && recipe.RequiredSecondaryElement == secondaryElement;

        private static bool IsUsable(AlchemyRecipe? recipe) =>
            recipe != null && recipe.RecipeId > 0 && recipe.OutputItemId > 0 &&
            recipe.RequiredMaterials != null && recipe.RequiredMaterials.Count > 0 &&
            recipe.RequiredMaterials.All(m => m != null && m.ItemId > 0 && m.Count > 0) &&
            recipe.BaseSuccessRate is > 0f and <= 1f;

        private static float ProficiencyBonus(float proficiency) => Math.Min(Math.Max(proficiency, 0f) * 0.01f, 0.5f);

        private static float CalculateSuccessRate(AlchemyRecipe recipe, float proficiency, float harmony)
        {
            var rate = recipe.BaseSuccessRate + ProficiencyBonus(proficiency) * 0.3f;
            return Math.Clamp(rate * harmony, 0f, 1f);
        }

        private static string DisplayName(AlchemyMaterial material) =>
            string.IsNullOrWhiteSpace(material.Name) ? $"物品 {material.ItemId}" : material.Name;

        private static AlchemyMaterial CloneMaterial(AlchemyMaterial material, int? held = null) => new()
        {
            ItemId = material.ItemId,
            Name = material.Name,
            Count = material.Count,
            Held = held ?? material.Held,
            Season = material.Season,
            IsFuel = material.IsFuel
        };

        private static AlchemyRecipe Clone(AlchemyRecipe recipe) => new()
        {
            RecipeId = recipe.RecipeId,
            Name = recipe.Name,
            RequiredPrimaryElement = recipe.RequiredPrimaryElement,
            RequiredSecondaryElement = recipe.RequiredSecondaryElement,
            OutputItemId = recipe.OutputItemId,
            BaseProficiencyGain = recipe.BaseProficiencyGain,
            MinProficiency = recipe.MinProficiency,
            Description = recipe.Description,
            Tier = recipe.Tier,
            CostGold = recipe.CostGold,
            LearnCostGold = recipe.LearnCostGold,
            BaseSuccessRate = recipe.BaseSuccessRate,
            RequiredMaterials = recipe.RequiredMaterials.Select(m => CloneMaterial(m)).ToList(),
            EffectLines = new List<string>(recipe.EffectLines),
            PreviewSuccessRate = recipe.PreviewSuccessRate
        };

        private static AlchemyResult CloneResult(AlchemyResult result) => new()
        {
            Success = result.Success,
            RecipeId = result.RecipeId,
            Message = result.Message,
            OutputItemId = result.OutputItemId,
            Quality = result.Quality,
            ProficiencyGain = result.ProficiencyGain,
            ElementalHarmony = result.ElementalHarmony,
            OutputTemplateId = result.OutputTemplateId,
            InstanceItemId = result.InstanceItemId,
            Proficiency = result.Proficiency,
            SuccessRate = result.SuccessRate,
            Accepted = result.Accepted,
            Reject = result.Reject,
            Materials = result.Materials.Select(m => CloneMaterial(m)).ToList(),
            OperationId = result.OperationId,
            PrimaryElement = result.PrimaryElement,
            SecondaryElement = result.SecondaryElement,
            Committed = result.Committed
        };

        private static int CalculateAlchemyQuality(float synergyMultiplier, float proficiencyBonus)
        {
            var roll = Random.Shared.NextDouble();
            var synergyBonus = Math.Max(0, synergyMultiplier - 1.0f);
            if (roll < 0.01 + synergyBonus * 0.04 + proficiencyBonus * 0.02) return 4;
            if (roll < 0.05 + synergyBonus * 0.10 + proficiencyBonus * 0.05) return 3;
            if (roll < 0.15 + synergyBonus * 0.15 + proficiencyBonus * 0.08) return 2;
            if (roll < 0.35 + synergyBonus * 0.15 + proficiencyBonus * 0.10) return 1;
            return 0;
        }
    }
}
