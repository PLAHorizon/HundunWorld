using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Core.Abstract;
using Horizon.Entities;
using Horizon.Game.Sim.Items;
using Horizon.Model.GameModel;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.Runtime;

namespace Horizon.Orleans.Grains
{
    /// <summary>
    /// 五行铸器 · 装备打造 Grain。
    /// <para>
    /// 只做三件事：用 <see cref="ForgeCore"/> 裁决、按 operationId 记账、给重放返回同一结果。
    /// 材料与金币由网关处理器扣减/退回；本 Grain 不碰背包。
    /// </para>
    /// <para>
    /// 材料属性从 <c>ItemTemplate.base_attributes</c> 读一次、按激活缓存：内容表几乎不变，
    /// 不该每次合成打一次库。读不到就退回「只判档位与身份」，不编造数值。
    /// </para>
    /// </summary>
    public sealed class ForgeGrain : Grain, IForgeGrain
    {
        /// <summary><c>ItemTemplate.item_type</c> = 4（材料）。</summary>
        private const int MaterialItemType = (int)ItemClass.Material;

        private readonly ILogger<ForgeGrain> _logger;
        private readonly IPersistentState<ForgeState> _state;
        private readonly IDataContext<GameEntityContext, ItemTemplateEntity, int>? _itemTemplates;

        /// <summary>材料属性表缓存（按 Grain 激活）。null = 还没装过。</summary>
        private MaterialAttributeTable? _materialAttributes;

        public ForgeGrain(
            ILogger<ForgeGrain> logger,
            [PersistentState("forge", "GameStore")] IPersistentState<ForgeState> state,
            IDataContext<GameEntityContext, ItemTemplateEntity, int>? itemTemplates = null)
        {
            _logger = logger;
            _state = state;
            _itemTemplates = itemTemplates;
        }

        public override async Task OnActivateAsync(CancellationToken cancellationToken)
        {
            _state.State.Operations ??= new Dictionary<string, ForgeResult>();
            _state.State.MaterialOperations ??= new Dictionary<string, MaterialSynthesisResultDto>();
            await base.OnActivateAsync(cancellationToken);
        }

        public Task<ForgeResult> PreviewAsync(int recipeId, int branch, List<int> materialTemplateIds)
        {
            var result = Compute(recipeId, branch, materialTemplateIds);
            result.State = 0;
            return Task.FromResult(result);
        }

        public async Task<ForgeResult> ForgeAsync(string operationId, int recipeId, int branch, List<int> materialTemplateIds)
        {
            if (string.IsNullOrWhiteSpace(operationId) || operationId.Length > 64)
                return Reject("操作号无效（1..64 字符）");

            if (_state.State.Operations.TryGetValue(operationId, out var existing))
                return existing.Clone();

            var result = Compute(recipeId, branch, materialTemplateIds);
            result.OperationId = operationId;
            result.State = result.Ok ? 1 : 3;

            _state.State.Operations[operationId] = result;
            try
            {
                await _state.WriteStateAsync();
            }
            catch
            {
                _state.State.Operations.Remove(operationId);
                throw;
            }

            if (result.Ok)
                _logger.LogInformation("铸器预占：{OperationId} recipe={RecipeId} template={TemplateId} quality={Quality}",
                    operationId, recipeId, result.TemplateId, result.Quality);
            else
                _logger.LogInformation("铸器拒绝：{OperationId} recipe={RecipeId} reject={Reject} {Message}",
                    operationId, recipeId, result.Reject, result.Message);

            return result.Clone();
        }

        public async Task<ForgeResult> CommitForgeAsync(string operationId)
        {
            if (!_state.State.Operations.TryGetValue(operationId, out var result))
                return Reject("找不到打造操作");

            if (result.State == 2) return result.Clone();
            if (result.State == 3)
            {
                var aborted = result.Clone();
                aborted.Ok = false;
                aborted.Message = "该打造操作已中止";
                return aborted;
            }

            result.State = 2;
            await _state.WriteStateAsync();
            return result.Clone();
        }

        public async Task<ForgeResult> AbortForgeAsync(string operationId, string message)
        {
            if (!_state.State.Operations.TryGetValue(operationId, out var result))
                return Reject("找不到打造操作");

            if (result.State != 2)
            {
                result.State = 3;
                if (!string.IsNullOrWhiteSpace(message)) result.Message = message;
                await _state.WriteStateAsync();
            }

            var copy = result.Clone();
            copy.Ok = false;
            return copy;
        }

        public Task<ForgeResult?> GetOperationAsync(string operationId)
        {
            return Task.FromResult(_state.State.Operations.TryGetValue(operationId, out var result)
                ? result.Clone()
                : null);
        }

        public async Task<MaterialSynthesisResultDto> SynthesizeMaterialAsync(string operationId, List<int> materialTemplateIds)
        {
            if (string.IsNullOrWhiteSpace(operationId) || operationId.Length > 64)
                return RejectMaterial("操作号无效（1..64 字符）");

            if (_state.State.MaterialOperations.TryGetValue(operationId, out var existing))
                return existing.Clone();

            var attributes = await ResolveInputAttributesAsync(materialTemplateIds);
            var core = MaterialSynthesisCore.Upgrade(materialTemplateIds, attributes);
            var result = Map(core, operationId);
            result.State = core.Ok || core.RefundTemplateId > 0 ? 1 : 3;

            _state.State.MaterialOperations[operationId] = result;
            await _state.WriteStateAsync();
            return result.Clone();
        }

        public async Task<MaterialSynthesisResultDto> RefineMaterialAsync(
            string operationId, List<int> materialTemplateIds, int targetRareFamilyId)
        {
            if (string.IsNullOrWhiteSpace(operationId) || operationId.Length > 64)
                return RejectMaterial("操作号无效（1..64 字符）");

            if (_state.State.MaterialOperations.TryGetValue(operationId, out var existing))
                return existing.Clone();

            var core = MaterialSynthesisCore.Refine(materialTemplateIds, targetRareFamilyId, Random.Shared.Next(0, 100));

            // 提纯产物的属性不参与公式推导——直接读库，读不到就留空（HasAttributes=false）。
            if (core.Ok)
            {
                var table = await GetMaterialAttributesAsync();
                if (table.TryGet(core.OutputTemplateId, out var outputAttributes))
                    core.OutputAttributes = outputAttributes;
            }

            var result = Map(core, operationId);
            result.State = core.Ok || core.RefundTemplateId > 0 ? 1 : 3;

            _state.State.MaterialOperations[operationId] = result;
            await _state.WriteStateAsync();
            return result.Clone();
        }

        public async Task<MaterialSynthesisResultDto> CommitMaterialOperationAsync(string operationId)
        {
            if (!_state.State.MaterialOperations.TryGetValue(operationId, out var result))
                return RejectMaterial("找不到材料合成操作");

            if (result.State == 2) return result.Clone();
            if (result.State == 3)
            {
                var aborted = result.Clone();
                aborted.Message = "该材料合成操作已中止";
                return aborted;
            }

            result.State = 2;
            await _state.WriteStateAsync();
            return result.Clone();
        }

        public async Task<MaterialSynthesisResultDto> AbortMaterialOperationAsync(string operationId, string message)
        {
            if (!_state.State.MaterialOperations.TryGetValue(operationId, out var result))
                return RejectMaterial("找不到材料合成操作");

            if (result.State != 2)
            {
                result.State = 3;
                if (!string.IsNullOrWhiteSpace(message)) result.Message = message;
                await _state.WriteStateAsync();
            }

            var copy = result.Clone();
            copy.Ok = false;
            return copy;
        }

        private static MaterialSynthesisResultDto Map(MaterialSynthesisResult core, string operationId) => new()
        {
            Ok = core.Ok,
            Reject = (int)core.Reject,
            Message = core.Message,
            OperationId = operationId,
            OutputTemplateId = core.OutputTemplateId,
            OutputCount = core.OutputCount,
            RefundTemplateId = core.RefundTemplateId,
            RefundCount = core.RefundCount,
            SuccessRateBps = core.SuccessRateBps,
            InputGrade = core.InputGrade,
            OutputGrade = core.OutputGrade,
            HasAttributes = core.OutputAttributes.HasValue,
            AttrAttack = core.OutputAttributes?.Attack ?? 0,
            AttrDefense = core.OutputAttributes?.Defense ?? 0,
            AttrAffinity = core.OutputAttributes?.Affinity ?? 0,
            AttrHealth = core.OutputAttributes?.Health ?? 0,
        };

        /// <summary>
        /// 取这组输入材料的属性；任一缺属性就返回 null（让内核只判档位与身份）。
        /// 不拿默认值凑数：半套属性算出来的产物比"没算"更难解释。
        /// </summary>
        private async Task<List<MaterialAttributes>?> ResolveInputAttributesAsync(List<int> templateIds)
        {
            var table = await GetMaterialAttributesAsync();
            return table.TryResolve(templateIds, out var attributes) ? attributes : null;
        }

        /// <summary>
        /// 装材料属性表（按激活缓存）。未注入数据上下文（单测/降级）时返回空表。
        /// </summary>
        private async Task<MaterialAttributeTable> GetMaterialAttributesAsync()
        {
            if (_materialAttributes != null) return _materialAttributes;
            if (_itemTemplates == null) return _materialAttributes = MaterialAttributeTable.Empty;

            try
            {
                var rows = await _itemTemplates.QueryAsync(
                    t => t.ItemType == MaterialItemType,
                    t => new { t.Id, t.BaseAttributes });

                var seeds = new List<(int, string?)>(rows.Count);
                foreach (var row in rows) seeds.Add((row.Id, row.BaseAttributes));

                _materialAttributes = ForgeMaterialAttributeLoader.Build(seeds);
            }
            catch (Exception ex)
            {
                // 模板表可能尚未迁移/未种属性：退回"只判档位"，并把空表缓存住避免反复打库。
                _logger.LogWarning(ex, "读取材料属性失败，本次材料合成只判档位与身份");
                _materialAttributes = MaterialAttributeTable.Empty;
            }

            return _materialAttributes;
        }

        private static MaterialSynthesisResultDto RejectMaterial(string message) => new()
        {
            Ok = false,
            Message = message,
            State = 3,
        };

        private static ForgeResult Compute(int recipeId, int branch, List<int> materialTemplateIds)
        {
            if (!ForgeCatalog.TryGetRecipe(recipeId, out var recipe))
                return Reject("配方不存在", recipeId);

            if (!ForgeCatalog.TryResolveMaterials(materialTemplateIds, out var materials, out var error))
                return Reject(error, recipeId, ForgeReject.TemplateNotFound);

            var outcome = ForgeCore.Resolve(recipe, branch, materials, ForgeCatalog.GoldSets);
            return new ForgeResult
            {
                Ok = outcome.Ok,
                Reject = (int)outcome.Reject,
                Message = outcome.Message,
                RecipeId = outcome.RecipeId,
                TemplateId = outcome.TemplateId,
                SetId = outcome.SetId,
                Element = outcome.Element,
                Quality = outcome.Quality,
                ItemLevel = outcome.ItemLevel,
                AffixCount = outcome.AffixCount,
                RequireConstitution = outcome.Requirement.Constitution,
                RequireAgility = outcome.Requirement.Agility,
                RequireStrength = outcome.Requirement.Strength,
                RequireIntelligence = outcome.Requirement.Intelligence,
            };
        }

        private static ForgeResult Reject(string message, int recipeId = 0, ForgeReject reject = ForgeReject.RecipeUnknown) => new()
        {
            Ok = false,
            Reject = (int)reject,
            Message = message,
            RecipeId = recipeId,
        };
    }
}
