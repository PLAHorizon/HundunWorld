using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Economy;
using Horizon.Game.Sim.Items;
using Horizon.Game.Sim.Npcs;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;

namespace Horizon.Game.Core.Handlers
{
    /// <summary>
    /// NPC 制作（学配方 / 在设施旁制作）。
    /// <para>
    /// <b>三个权威各管一段</b>：配方定义与设施要求来自已装配内容（本处理器查），
    /// 是否已学与制作历史在 <see cref="ICraftingGrain"/>，材料与钱在 <see cref="IInventoryGrain"/> /
    /// <see cref="ICurrencyGrain"/>。<b>任何一段都不许"看起来成功"</b>——旧实现里
    /// "配方存在就算材料齐"已经删掉了（见设计文档 §11.10）。
    /// </para>
    /// <para>
    /// <b>失败补偿顺序</b>：扣料 → 收工费 → 发成品。任一步失败都按相反顺序退回，
    /// 退不掉的必须留 Error 日志（"钱没了货也没了"是唯一不可接受的状态）。
    /// </para>
    /// </summary>
    public class CraftHandler : MessageHandlerBase
    {
        private readonly Horizon.Game.Core.Sim.Server.DsEntityRegistry? _entityRegistry;
        private readonly Horizon.Game.Core.World.IShardRouter? _shardRouter;
        private readonly IPlayerPushService? _pushService;

        public CraftHandler(
            ILogger<MessageHandlerBase> logger,
            IClusterClient clusterClient,
            HorizonMessageAdapter adapter,
            Horizon.Game.Core.Sim.Server.DsEntityRegistry? entityRegistry = null,
            Horizon.Game.Core.World.IShardRouter? shardRouter = null,
            IPlayerPushService? pushService = null) : base(logger, clusterClient, adapter)
        {
            _entityRegistry = entityRegistry;
            _shardRouter = shardRouter;
            _pushService = pushService;
        }

        public override List<MessageType> MessageTypes { get; } = new List<MessageType> { MessageType.Crafting };

        public override ServiceType ServiceType => ServiceType.Game;

        public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
        {
            var request = message.Body as CraftingRequest;
            if (request == null || request.CharacterId == 0)
                return (true, CreateHorizonMessage(new CraftingResponse { Success = false, Message = "请求无效" }));

            return request.Action switch
            {
                1 => await HandleLearnAsync(request),
                2 => await HandleListAsync(request),
                3 => await HandleForgeAsync(request),
                4 => await HandleMaterialSynthesisAsync(request, refine: false),
                5 => await HandleMaterialSynthesisAsync(request, refine: true),
                _ => await HandleCraftAsync(request),
            };
        }

        // ────────────────────────────── 学配方 ──────────────────────────────

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleLearnAsync(CraftingRequest request)
        {
            var response = new CraftingResponse();

            try
            {
                var resolve = await ResolveNpcAsync(request.CharacterId, request.EntityId, (uint)NpcServiceBits.CraftTrainer);
                if (!resolve.Ok)
                {
                    response.Success = false;
                    response.Message = resolve.Reason;
                    return (true, CreateHorizonMessage(response));
                }

                var recipe = NpcContent.Recipe(request.RecipeId);
                if (recipe == null || recipe.CraftKind == NpcCraftKind.Alchemy)
                {
                    response.Success = false;
                    response.Message = "这个锻造配方不存在";
                    return (true, CreateHorizonMessage(response));
                }

                // 只能学**这位 NPC 教的**配方：清单按他的教学行出，动作不查这一步时，
                // 站到任意训练师面前就能学会全服配方——面板上的"师承"成了摆设。
                var taught = NpcCraftCore.FindTaughtRecipeRow(NpcContent.TrainerRows(resolve.NpcId), recipe.RecipeId);
                if (taught == null)
                {
                    response.Success = false;
                    response.Message = "这位前辈不教这张配方";
                    return (true, CreateHorizonMessage(response));
                }

                // 学费与材料在**教学行**上（面板也是照它显示）：不在这里收，就是"标价 800 金、实际免费"。
                // 与技能学习同一条纪律：先扣、学失败原路退回。
                var row = taught.Value;
                ICurrencyGrain? wallet = null;
                if (row.CostGold > 0)
                {
                    wallet = _clusterClient.GetGrain<ICurrencyGrain>((long)request.CharacterId);
                    var spend = await wallet.SpendAsync(WalletCurrency.Gold, row.CostGold,
                        $"npc_recipe:{resolve.NpcId}:{recipe.RecipeId}");
                    if (!spend.Ok)
                    {
                        response.Success = false;
                        response.Message = "金币不足，学不了这张图纸";
                        return (true, CreateHorizonMessage(response));
                    }
                }

                IInventoryGrain? inventory = null;
                if (row.CostItemId > 0 && row.CostItemCount > 0)
                {
                    inventory = _clusterClient.GetGrain<IInventoryGrain>(Horizon.Game.Core.Sim.Server.GrainKeyMapper.ToInventoryKey(request.CharacterId));
                    var consumed = await inventory.ConsumeByTemplateAsync(request.CharacterId, row.CostItemId, row.CostItemCount);
                    if (!consumed)
                    {
                        await RefundRecipeLearnAsync(wallet, row.CostGold, inventory, row.CostItemId, row.CostItemCount,
                            $"npc_recipe_refund:{recipe.RecipeId}");
                        response.Success = false;
                        response.Message = "缺少教学材料";
                        return (true, CreateHorizonMessage(response));
                    }
                }

                var grain = _clusterClient.GetGrain<ICraftingGrain>(GrainKeys.ForEntity(request.CharacterId));
                var learned = await grain.LearnRecipeAsync(BuildDefinition(recipe));
                if (!learned)
                {
                    // "已经学会了"也是没学成：收费与材料照退（与技能分支一致）。
                    await RefundRecipeLearnAsync(wallet, row.CostGold, inventory, row.CostItemId, row.CostItemCount,
                        $"npc_recipe_refund:{recipe.RecipeId}");
                }

                response.Success = learned;
                response.Message = learned ? $"已学会「{recipe.Name}」" : "这个配方已经学会了";
                return (true, CreateHorizonMessage(response));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "学配方失败 CharacterId={CharacterId} RecipeId={RecipeId}", request.CharacterId, request.RecipeId);
                response.Success = false;
                response.Message = "学配方失败";
                return (true, CreateHorizonMessage(response));
            }
        }

        // ────────────────────────────── 清单 ──────────────────────────────

        /// <summary>
        /// 配方清单：这位 NPC 教的（CraftTrainer）或这个设施能做的（CraftStation）。
        /// <para>客户端拿这份清单画卡片，<b>不在本地维护写死的配方表</b>。
        /// 两边都占的 NPC 会去重（同一配方只出现一次）。</para>
        /// </summary>
        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleListAsync(CraftingRequest request)
        {
            var response = new CraftingResponse();

            try
            {
                var resolve = await ResolveNpcAsync(request.CharacterId, request.EntityId, 0u);
                if (!resolve.Ok)
                {
                    response.Success = false;
                    response.Message = resolve.Reason;
                    return (true, CreateHorizonMessage(response));
                }

                if (!NpcContent.TryGetConfig(resolve.NpcId, out var config) || config is null)
                {
                    response.Success = false;
                    response.Message = "找不到这个 NPC";
                    return (true, CreateHorizonMessage(response));
                }

                var isTrainer = (config.ServiceFlags & (uint)NpcServiceBits.CraftTrainer) != 0;
                var isStation = (config.ServiceFlags & (uint)NpcServiceBits.CraftStation) != 0;
                if (!isTrainer && !isStation)
                {
                    response.Success = false;
                    response.Message = "这位 NPC 既不教配方，也不是制作设施";
                    return (true, CreateHorizonMessage(response));
                }

                var seen = new HashSet<int>();
                var recipes = new List<CraftingRecipe>();

                if (isTrainer)
                {
                    var rows = NpcContent.TrainerRows(resolve.NpcId);
                    for (var i = 0; i < rows.Count; i++)
                    {
                        if (rows[i].Service != NpcTrainerService.Recipe) continue;
                        var recipe = NpcContent.Recipe(rows[i].SkillId);
                        if (recipe == null || recipe.CraftKind == NpcCraftKind.Alchemy || !seen.Add(recipe.RecipeId)) continue;
                        recipes.Add(BuildDefinition(recipe));
                    }
                }

                if (isStation)
                {
                    var all = NpcContent.AllRecipes();
                    for (var i = 0; i < all.Count; i++)
                    {
                        var recipe = all[i];
                        if (recipe.StationNpcId != resolve.NpcId || recipe.CraftKind == NpcCraftKind.Alchemy) continue;
                        if (!seen.Add(recipe.RecipeId)) continue;
                        recipes.Add(BuildDefinition(recipe));
                    }
                }

                // 稳定顺序：客户端卡片顺序必须可复现（否则同样的清单两次打开顺序不同）。
                recipes.Sort(static (a, b) => a.RecipeId.CompareTo(b.RecipeId));

                // 按角色补「已学 / 可学」：客户端据此决定按钮是「学配方」还是「制作」，
                // 而不是两个按钮都摆上去让玩家去试错。这只是**展示用**状态，
                // 真正的权限仍由 ICraftingGrain 在制作时裁决（未学必拒）。
                var grain = _clusterClient.GetGrain<ICraftingGrain>(GrainKeys.ForEntity(request.CharacterId));
                var learnedSet = new HashSet<int>();
                var learnedList = await grain.GetRecipesAsync();
                if (learnedList != null)
                {
                    for (var i = 0; i < learnedList.Count; i++) learnedSet.Add(learnedList[i].RecipeId);
                }

                for (var i = 0; i < recipes.Count; i++)
                {
                    var def = recipes[i];
                    def.Learned = learnedSet.Contains(def.RecipeId);
                    def.Taught = isTrainer
                        && NpcCraftCore.FindTaughtRecipeRow(NpcContent.TrainerRows(resolve.NpcId), def.RecipeId) != null;
                }

                response.Success = true;
                response.Message = $"可用配方 {recipes.Count} 个";
                response.Recipes = recipes;
                return (true, CreateHorizonMessage(response));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "拉取配方清单失败 CharacterId={CharacterId} NpcEntity={EntityId}", request.CharacterId, request.EntityId);
                response.Success = false;
                response.Message = "拉取配方清单失败";
                return (true, CreateHorizonMessage(response));
            }
        }

        // ────────────────────────────── 制作 ──────────────────────────────

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleCraftAsync(CraftingRequest request)
        {
            var response = new CraftingResponse();

            try
            {
                var recipe = NpcContent.Recipe(request.RecipeId);
                if (recipe == null || recipe.CraftKind == NpcCraftKind.Alchemy)
                {
                    response.Success = false;
                    response.Message = "这个锻造配方不存在";
                    return (true, CreateHorizonMessage(response));
                }

                // 交互对象校验（不预先钉服务位，先拿到是谁，再按配方类型分别判）：
                // 要求设施 → 必须是**这台**设施；不要求设施 → 至少得是制作设施或教配方的训练师。
                // 旧写法对「不需要设施的配方」只按 0 位放行，等于站在任意可交互 NPC（含商人）面前
                // 就能做——清单里看不到的配方，只要知道 id 就能绕开设施与师承做出来。
                var resolve = await ResolveNpcAsync(request.CharacterId, request.EntityId, 0u);
                if (!resolve.Ok)
                {
                    response.Success = false;
                    response.Message = resolve.Reason;
                    return (true, CreateHorizonMessage(response));
                }

                if (!NpcContent.TryGetConfig(resolve.NpcId, out var npcConfig) || npcConfig is null)
                {
                    response.Success = false;
                    response.Message = "找不到这个 NPC";
                    return (true, CreateHorizonMessage(response));
                }

                var isStation = (npcConfig.ServiceFlags & (uint)NpcServiceBits.CraftStation) != 0;
                var isTrainer = (npcConfig.ServiceFlags & (uint)NpcServiceBits.CraftTrainer) != 0;

                if (recipe.StationNpcId > 0)
                {
                    // 设施身份对号（与清单同一条判据）：只查"有没有设施位"时，站在别的设施前
                    // 也能做不属于它的配方——清单与动作两条入口必须同数。
                    if (!isStation || !NpcCraftCore.StationIdentityOk(recipe.StationNpcId, resolve.NpcId))
                    {
                        response.Success = false;
                        response.Message = "这里不是做这件东西的设施";
                        return (true, CreateHorizonMessage(response));
                    }
                }
                else if (!isStation && !isTrainer)
                {
                    response.Success = false;
                    response.Message = "这位 NPC 既不教配方，也不是制作设施";
                    return (true, CreateHorizonMessage(response));
                }

                var inventory = _clusterClient.GetGrain<IInventoryGrain>(Horizon.Game.Core.Sim.Server.GrainKeyMapper.ToInventoryKey(request.CharacterId));
                var held = await SnapshotHeldAsync(inventory);

                var grain = _clusterClient.GetGrain<ICraftingGrain>(GrainKeys.ForEntity(request.CharacterId));
                var attempt = await grain.CraftItemAsync(request.RecipeId, held);
                if (!attempt.Success)
                {
                    response.Success = false;
                    response.Message = attempt.Message;
                    return (true, CreateHorizonMessage(response));
                }

                // ── 扣料（逐样，失败全部退回）──
                var consumed = new List<long>();
                var consumedCounts = new List<int>();
                var materialFailed = false;

                for (var i = 0; i < recipe.Materials.Length; i++)
                {
                    var need = recipe.Materials[i];
                    if (need.ItemId <= 0 || need.NeedCount <= 0) continue;

                    var ok = await inventory.ConsumeByTemplateAsync(request.CharacterId, need.ItemId, need.NeedCount);
                    if (!ok)
                    {
                        materialFailed = true;
                        break;
                    }

                    consumed.Add(need.ItemId);
                    consumedCounts.Add(need.NeedCount);
                }

                if (materialFailed)
                {
                    await RefundMaterialsAsync(inventory, request.CharacterId, consumed, consumedCounts);
                    response.Success = false;
                    response.Message = "材料不足";
                    return (true, CreateHorizonMessage(response));
                }

                // ── 收工费 ──
                ICurrencyGrain? wallet = null;
                var fee = recipe.CostGold;
                if (fee > 0)
                {
                    wallet = _clusterClient.GetGrain<ICurrencyGrain>((long)request.CharacterId);
                    var spend = await wallet.SpendAsync(WalletCurrency.Gold, fee, $"npc_craft:{request.RecipeId}");
                    if (!spend.Ok)
                    {
                        await RefundMaterialsAsync(inventory, request.CharacterId, consumed, consumedCounts);
                        response.Success = false;
                        response.Message = spend.Reject == (int)WalletReject.InsufficientFunds ? "金币不足，付不起工费" : "扣费失败";
                        return (true, CreateHorizonMessage(response));
                    }

                    response.ConsumedGold = fee;
                }

                // ── 发成品 ──
                var granted = await inventory.AddItemAsync(recipe.ProductItemId, 1);
                if (!granted)
                {
                    await RefundMaterialsAsync(inventory, request.CharacterId, consumed, consumedCounts);
                    if (wallet != null && fee > 0)
                    {
                        var refund = await wallet.AddAsync(WalletCurrency.Gold, fee, $"npc_craft_refund:{request.RecipeId}");
                        if (!refund.Ok) Logger.LogError("制作回滚：工费 {Fee} 未能退回 (CharacterId={CharacterId})", fee, request.CharacterId);
                    }

                    response.Success = false;
                    response.Message = "背包放不下成品";
                    return (true, CreateHorizonMessage(response));
                }

                response.Success = true;
                response.Message = $"做好了一件「{recipe.Name}」";
                response.CraftedItems.Add(new ItemInfo { TemplateId = recipe.ProductItemId, Count = 1, Name = recipe.Name });
                response.ConsumedMaterials.AddRange(consumed);
                return (true, CreateHorizonMessage(response));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "制作失败 CharacterId={CharacterId} RecipeId={RecipeId}", request.CharacterId, request.RecipeId);
                response.Success = false;
                response.Message = "制作失败";
                return (true, CreateHorizonMessage(response));
            }
        }

        // ────────────────────────────── 五行铸器（F0）──────────────────────────────

        /// <summary>
        /// 五行铸器：材料由客户端指定（每件一条模板 id），服务端只认配方 + 材料事实。
        /// <para>
        /// 与 NPC 制作同一条补偿顺序：扣料 → 收工费 → 发成品；任一步失败按相反顺序退回，
        /// 并调用 <see cref="IForgeGrain.AbortForgeAsync"/> 把 operationId 标成中止。
        /// </para>
        /// </summary>
        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleForgeAsync(CraftingRequest request)
        {
            var response = new CraftingResponse();

            try
            {
                if (string.IsNullOrWhiteSpace(request.OperationId))
                {
                    response.Success = false;
                    response.Message = "缺少铸器操作号";
                    return (true, CreateHorizonMessage(response));
                }

                if (!ForgeCatalog.TryGetRecipe(request.RecipeId, out var recipe))
                {
                    response.Success = false;
                    response.Message = "这个铸器配方不存在";
                    return (true, CreateHorizonMessage(response));
                }

                // 设施校验：打造必须在**打造设施**旁进行（距离与身份由 ResolveNpcAsync 判）。
                // EntityId=0 只在显式打开联调开关时放行：默认关闭，否则任何客户端都能不带设施
                // 直接打造全套，等于把设施门槛整条删掉（F0 联调口径不能当生产口径）。
                if (request.EntityId != 0)
                {
                    var resolve = await ResolveNpcAsync(request.CharacterId, request.EntityId, (uint)NpcServiceBits.CraftStation);
                    if (!resolve.Ok)
                    {
                        response.Success = false;
                        response.Message = resolve.Reason;
                        return (true, CreateHorizonMessage(response));
                    }
                }
                else if (!AllowForgeWithoutStation())
                {
                    Logger.LogWarning("[Forge] 拒绝无设施打造 CharacterId={CharacterId} RecipeId={RecipeId}",
                        request.CharacterId, request.RecipeId);
                    response.Success = false;
                    response.Message = "请先与打造设施交互";
                    return (true, CreateHorizonMessage(response));
                }
                else
                {
                    Logger.LogWarning("[Forge] 未带设施实体，按联调开关放行 CharacterId={CharacterId} RecipeId={RecipeId}",
                        request.CharacterId, request.RecipeId);
                }

                var materials = request.ForgeMaterialTemplateIds ?? new List<int>();
                if (materials.Count != recipe.MaterialCount)
                {
                    response.Success = false;
                    response.Message = $"材料数量不符：需要 {recipe.MaterialCount} 件，实际 {materials.Count} 件";
                    return (true, CreateHorizonMessage(response));
                }

                // 逐模板统计需求，先查背包；不足就一票否决，一件都不扣。
                var needByTemplate = new Dictionary<int, int>();
                for (var i = 0; i < materials.Count; i++)
                {
                    if (materials[i] <= 0)
                    {
                        response.Success = false;
                        response.Message = "材料模板 id 无效";
                        return (true, CreateHorizonMessage(response));
                    }
                    needByTemplate.TryGetValue(materials[i], out var n);
                    needByTemplate[materials[i]] = n + 1;
                }

                var inventory = _clusterClient.GetGrain<IInventoryGrain>(Horizon.Game.Core.Sim.Server.GrainKeyMapper.ToInventoryKey(request.CharacterId));
                var held = await SnapshotHeldAsync(inventory);
                foreach (var need in needByTemplate)
                {
                    held.TryGetValue(need.Key, out var have);
                    if (have < need.Value)
                    {
                        response.Success = false;
                        response.Message = $"材料不足：模板 {need.Key} 需要 {need.Value} 件，持有 {have} 件";
                        return (true, CreateHorizonMessage(response));
                    }
                }

                var forge = _clusterClient.GetGrain<IForgeGrain>(GrainKeys.ForEntity(request.CharacterId));
                var prepared = await forge.ForgeAsync(request.OperationId, request.RecipeId, request.ForgeBranch, materials);
                if (prepared == null || !prepared.Ok)
                {
                    response.Success = false;
                    response.Message = prepared?.Message ?? "铸器失败";
                    return (true, CreateHorizonMessage(response));
                }

                // 已结算过的 operationId：只回报，不再扣料/发奖。
                if (prepared.State == 2)
                {
                    response.Success = true;
                    response.Message = prepared.Message + "（已完成）";
                    return (true, CreateHorizonMessage(response));
                }

                // ── 扣料 ──
                var consumed = new List<long>();
                var consumedCounts = new List<int>();
                foreach (var need in needByTemplate)
                {
                    var ok = await inventory.ConsumeByTemplateAsync(request.CharacterId, need.Key, need.Value);
                    if (!ok)
                    {
                        await RefundMaterialsAsync(inventory, request.CharacterId, consumed, consumedCounts);
                        await forge.AbortForgeAsync(request.OperationId, "材料扣除失败");
                        response.Success = false;
                        response.Message = "材料不足";
                        return (true, CreateHorizonMessage(response));
                    }
                    consumed.Add(need.Key);
                    consumedCounts.Add(need.Value);
                }

                // ── 收工费 ──
                ICurrencyGrain? wallet = null;
                if (recipe.FeeGold > 0)
                {
                    wallet = _clusterClient.GetGrain<ICurrencyGrain>((long)request.CharacterId);
                    var spend = await wallet.SpendAsync(WalletCurrency.Gold, recipe.FeeGold, $"forge:{request.OperationId}");
                    if (!spend.Ok)
                    {
                        await RefundMaterialsAsync(inventory, request.CharacterId, consumed, consumedCounts);
                        await forge.AbortForgeAsync(request.OperationId, "工费不足");
                        response.Success = false;
                        response.Message = spend.Reject == (int)WalletReject.InsufficientFunds ? "金币不足，付不起工费" : "扣费失败";
                        return (true, CreateHorizonMessage(response));
                    }
                    response.ConsumedGold = recipe.FeeGold;
                }

                // ── 发成品 ──
                var granted = await inventory.AddItemAsync(prepared.TemplateId, 1, prepared.Quality);
                if (!granted)
                {
                    await RefundMaterialsAsync(inventory, request.CharacterId, consumed, consumedCounts);
                    if (wallet != null && recipe.FeeGold > 0)
                    {
                        var refund = await wallet.AddAsync(WalletCurrency.Gold, recipe.FeeGold, $"forge_refund:{request.OperationId}");
                        if (!refund.Ok) Logger.LogError("铸器回滚：工费 {Fee} 未能退回 (CharacterId={CharacterId})", recipe.FeeGold, request.CharacterId);
                    }
                    await forge.AbortForgeAsync(request.OperationId, "背包放不下成品");
                    response.Success = false;
                    response.Message = "背包放不下成品";
                    return (true, CreateHorizonMessage(response));
                }

                var committed = await forge.CommitForgeAsync(request.OperationId);
                if (committed == null || committed.State != 2)
                {
                    // 成品已经发出，不能再吞掉；留下 Error 让人工补偿/对账。
                    Logger.LogError("铸器结算标记失败（成品已发）OperationId={OperationId} CharacterId={CharacterId}",
                        request.OperationId, request.CharacterId);
                }

                var setName = ForgeCatalog.TryGetSet(prepared.SetId, out var set) ? set.Name : "未知套装";
                response.Success = true;
                response.Message = $"铸成「{setName}」{ForgeCore.QualityName(prepared.Quality)}（{prepared.ItemLevel} 级）";
                response.CraftedItems.Add(new ItemInfo
                {
                    TemplateId = prepared.TemplateId,
                    Count = 1,
                    Quality = prepared.Quality,
                    Name = setName,
                });
                response.ConsumedMaterials.AddRange(consumed);

                // 材料与成品都已落袋：立刻把权威行囊推给客户端，避免页面显示"成功"但行囊没变。
                await PushInventoryAsync(request.CharacterId);
                return (true, CreateHorizonMessage(response));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "铸器失败 CharacterId={CharacterId} RecipeId={RecipeId} OperationId={OperationId}",
                    request.CharacterId, request.RecipeId, request.OperationId);
                response.Success = false;
                response.Message = "铸器失败";
                return (true, CreateHorizonMessage(response));
            }
        }

        // ────────────────────────────── 材料合成/提纯（F2.2）──────────────────────────────

        /// <summary>
        /// 材料升阶（Action=4）或提纯（Action=5）。
        /// <para>
        /// 与铸器同一条补偿顺序：先让 Grain 用 operationId 预占，再扣 3 件材料、收工费、发成品/退 1 件。
        /// 重放同一 operationId 且已结算时直接返回"已完成"，不再扣料/发奖。
        /// </para>
        /// </summary>
        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleMaterialSynthesisAsync(
            CraftingRequest request, bool refine)
        {
            var response = new CraftingResponse();

            try
            {
                if (string.IsNullOrWhiteSpace(request.OperationId))
                {
                    response.Success = false;
                    response.Message = "缺少材料合成操作号";
                    return (true, CreateHorizonMessage(response));
                }

                var materials = request.ForgeMaterialTemplateIds ?? new List<int>();
                if (materials.Count != MaterialSynthesisCore.UpgradeInputCount)
                {
                    response.Success = false;
                    response.Message = "材料合成需要 3 件材料";
                    return (true, CreateHorizonMessage(response));
                }

                if (request.EntityId != 0)
                {
                    var resolve = await ResolveNpcAsync(request.CharacterId, request.EntityId, (uint)NpcServiceBits.CraftStation);
                    if (!resolve.Ok)
                    {
                        response.Success = false;
                        response.Message = resolve.Reason;
                        return (true, CreateHorizonMessage(response));
                    }
                }

                var needByTemplate = new Dictionary<int, int>();
                for (var i = 0; i < materials.Count; i++)
                {
                    needByTemplate.TryGetValue(materials[i], out var n);
                    needByTemplate[materials[i]] = n + 1;
                }

                var inventory = _clusterClient.GetGrain<IInventoryGrain>(Horizon.Game.Core.Sim.Server.GrainKeyMapper.ToInventoryKey(request.CharacterId));
                var held = await SnapshotHeldAsync(inventory);
                foreach (var need in needByTemplate)
                {
                    held.TryGetValue(need.Key, out var have);
                    if (have < need.Value)
                    {
                        response.Success = false;
                        response.Message = $"材料不足：模板 {need.Key} 需要 {need.Value} 件，持有 {have} 件";
                        return (true, CreateHorizonMessage(response));
                    }
                }

                var forge = _clusterClient.GetGrain<IForgeGrain>(GrainKeys.ForEntity(request.CharacterId));
                var result = refine
                    ? await forge.RefineMaterialAsync(request.OperationId, materials, request.ForgeTargetFamilyId)
                    : await forge.SynthesizeMaterialAsync(request.OperationId, materials);

                if (result == null)
                {
                    response.Success = false;
                    response.Message = "材料合成失败";
                    return (true, CreateHorizonMessage(response));
                }

                // 已结算过的 operationId：只回报，不重复扣料/发奖。
                if (result.State == 2)
                {
                    response.Success = result.Ok;
                    response.Message = result.Message;
                    ApplySynthesisDetail(response, result);
                    return (true, CreateHorizonMessage(response));
                }

                // 纯校验失败（不含"提纯失败退 1 件"）：一件都不扣。
                if (!result.Ok && result.RefundTemplateId <= 0)
                {
                    response.Success = false;
                    response.Message = result.Message;
                    return (true, CreateHorizonMessage(response));
                }

                // ── 扣 3 件材料 ──
                var consumed = new List<long>();
                var consumedCounts = new List<int>();
                foreach (var need in needByTemplate)
                {
                    var ok = await inventory.ConsumeByTemplateAsync(request.CharacterId, need.Key, need.Value);
                    if (!ok)
                    {
                        await RefundMaterialsAsync(inventory, request.CharacterId, consumed, consumedCounts);
                        await forge.AbortMaterialOperationAsync(request.OperationId, "材料扣除失败");
                        response.Success = false;
                        response.Message = "材料不足";
                        return (true, CreateHorizonMessage(response));
                    }
                    consumed.Add(need.Key);
                    consumedCounts.Add(need.Value);
                }

                // ── 工费 ──
                var fee = MaterialSynthesisFee(result, materials, refine);
                ICurrencyGrain? wallet = null;
                if (fee > 0)
                {
                    wallet = _clusterClient.GetGrain<ICurrencyGrain>((long)request.CharacterId);
                    var spend = await wallet.SpendAsync(WalletCurrency.Gold, fee, $"material_synthesis:{request.OperationId}");
                    if (!spend.Ok)
                    {
                        await RefundMaterialsAsync(inventory, request.CharacterId, consumed, consumedCounts);
                        await forge.AbortMaterialOperationAsync(request.OperationId, "工费不足");
                        response.Success = false;
                        response.Message = spend.Reject == (int)WalletReject.InsufficientFunds ? "金币不足，付不起工费" : "扣费失败";
                        return (true, CreateHorizonMessage(response));
                    }
                    response.ConsumedGold = fee;
                }

                // ── 发成品 / 提纯失败退 1 件 ──
                if (result.Ok)
                {
                    // 产物品质跟随品阶：产物模板本身就是「高一档的那个材料」，物品品质必须与它同色
                    // （ItemQualityChain：base_quality = material_grade - 1）。写 0 会让新物品
                    // 在行囊里显示成「凡品」白框，和卡片上的「紫/橙」对不上。
                    var outputQuality = ItemQualityChain.QualityOf(result.OutputGrade);
                    var granted = await inventory.AddItemAsync(
                        result.OutputTemplateId, Math.Max(1, result.OutputCount), outputQuality);
                    if (!granted)
                    {
                        await RefundMaterialsAsync(inventory, request.CharacterId, consumed, consumedCounts);
                        if (wallet != null && fee > 0)
                        {
                            var refund = await wallet.AddAsync(WalletCurrency.Gold, fee, $"material_synthesis_refund:{request.OperationId}");
                            if (!refund.Ok) Logger.LogError("材料合成回滚：工费 {Fee} 未能退回", fee);
                        }
                        await forge.AbortMaterialOperationAsync(request.OperationId, "背包放不下成品");
                        response.Success = false;
                        response.Message = "背包放不下成品";
                        return (true, CreateHorizonMessage(response));
                    }

                    response.CraftedItems.Add(new ItemInfo
                    {
                        TemplateId = result.OutputTemplateId,
                        Count = Math.Max(1, result.OutputCount),
                        Quality = outputQuality,
                    });
                }
                else if (result.RefundTemplateId > 0 && result.RefundCount > 0)
                {
                    // 退回的是「玩家原来那档」的材料，品质同样跟品阶走。
                    var refunded = await inventory.AddItemAsync(
                        result.RefundTemplateId, result.RefundCount, ItemQualityChain.QualityOf(result.InputGrade));
                    if (!refunded)
                        Logger.LogError("提纯失败退回 1 件材料失败 TemplateId={TemplateId}", result.RefundTemplateId);
                }

                await forge.CommitMaterialOperationAsync(request.OperationId);

                response.Success = result.Ok;
                response.Message = result.Message;
                response.ConsumedMaterials.AddRange(consumed);
                ApplySynthesisDetail(response, result);

                // 扣料/发成品（或提纯失败退 1 件）都会改变行囊：主动推一份权威快照。
                await PushInventoryAsync(request.CharacterId);
                return (true, CreateHorizonMessage(response));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "材料合成失败 CharacterId={CharacterId} OperationId={OperationId}",
                    request.CharacterId, request.OperationId);
                response.Success = false;
                response.Message = "材料合成失败";
                return (true, CreateHorizonMessage(response));
            }
        }

        /// <summary>
        /// 材料合成回执里带上品阶与产物属性。
        /// <para>
        /// 打造、学配方走的是同一个 <c>CraftingResponse</c>，但那两条路径不回填，
        /// 保持 0/false，客户端按 <c>HasAttributes</c> 判断要不要显示属性行。
        /// </para>
        /// </summary>
        private static void ApplySynthesisDetail(CraftingResponse response, MaterialSynthesisResultDto result)
        {
            response.InputGrade = result.InputGrade;
            response.OutputGrade = result.OutputGrade;
            response.HasAttributes = result.HasAttributes;
            response.AttrAttack = result.AttrAttack;
            response.AttrDefense = result.AttrDefense;
            response.AttrAffinity = result.AttrAffinity;
            response.AttrHealth = result.AttrHealth;
        }

        /// <summary>
        /// 结算后把权威背包 + 钱包快照主动推给该角色。
        /// <para>
        /// 客户端行囊是请求-响应式的（打开面板才拉一次）。合成/铸器扣料发奖后不推，
        /// 玩家在页面上只会看到"合成成功"，材料数量和成品要重开面板才刷新——
        /// 与 GM 指令同一条推送纪律（见 <c>ChatHandler.PushInventoryAndWalletAsync</c>）。
        /// </para>
        /// </summary>
        private async Task PushInventoryAsync(ulong characterId)
        {
            if (_pushService == null || characterId == 0UL) return;

            try
            {
                var inventory = _clusterClient.GetGrain<IInventoryGrain>(
                    Horizon.Game.Core.Sim.Server.GrainKeyMapper.ToInventoryKey(characterId));
                var info = await inventory.GetInventoryAsync();

                var wallet = _clusterClient.GetGrain<ICurrencyGrain>((long)characterId);
                var snapshot = new RoleInventorySyncMessage
                {
                    CharacterId = characterId,
                    Success = true,
                    Items = info.Items,
                    Capacity = info.Capacity,
                    Gold = await wallet.GetBalanceAsync(WalletCurrency.Gold),
                };

                await _pushService.PushAsync(snapshot, new[] { characterId });
            }
            catch (Exception ex)
            {
                // 推送失败不影响回执：玩家重开行囊仍会再拉一次。
                Logger.LogWarning(ex, "制作结算后推送背包快照失败 CharacterId={CharacterId}", characterId);
            }
        }

        private static long MaterialSynthesisFee(MaterialSynthesisResultDto result, IReadOnlyList<int> inputs, bool refine)
        {
            var grade = 1;
            if (result.OutputTemplateId > 0 && ForgeCatalog.TryGetMaterial(result.OutputTemplateId, out var output))
                grade = output.Grade;
            else if (inputs.Count > 0 && ForgeCatalog.TryGetMaterial(inputs[0], out var first))
                grade = first.Grade;

            return refine ? 50L * grade : 20L * grade * 3L;
        }

        // ────────────────────────────── 公共 ──────────────────────────────

        private readonly record struct NpcResolution(bool Ok, string Reason, int NpcId);

        /// <summary>
        /// 铸器是否允许「不带设施实体」——只给 F0 内部链路联调。
        /// <para>默认关闭；环境变量 <c>HORIZON_FORGE_ALLOW_NO_STATION=1</c> 才放行。
        /// 生产环境不设这个变量，就是"必须在打造设施旁"。</para>
        /// </summary>
        private static bool AllowForgeWithoutStation() =>
            string.Equals(Environment.GetEnvironmentVariable("HORIZON_FORGE_ALLOW_NO_STATION"), "1",
                StringComparison.Ordinal);

        /// <summary>解析交互对象，并按需校验服务位（0 = 不校验位）。</summary>
        private async Task<NpcResolution> ResolveNpcAsync(ulong characterId, ulong entityId, uint requiredServiceBit)
        {
            try
            {
                if (entityId == 0) return new NpcResolution(false, "请先与对应的 NPC 交互", 0);

                var shardId = _shardRouter?.Resolve((long)characterId) ?? 0L;

                var character = _clusterClient.GetGrain<ICharacterGrain>((long)characterId);
                var cached = await character.GetLastPositionAsync();
                if (cached is not { } p) return new NpcResolution(false, "读不到你的位置，无法结算", 0);

                var flaxPos = Sim.Server.QuestInteractionAuthority.ToFlax(p.X, p.Y, p.Z);
                var verdict = Sim.Server.QuestInteractionAuthority.Evaluate(_entityRegistry, shardId, entityId, flaxPos);
                if (!verdict.Ok) return new NpcResolution(false, "与目标的距离或身份校验未通过", 0);

                if (!NpcContent.TryGetConfig(verdict.TemplateId, out var config) || config is null)
                    return new NpcResolution(false, "找不到这个 NPC", 0);

                if (requiredServiceBit != 0 && (config.ServiceFlags & requiredServiceBit) == 0)
                    return new NpcResolution(false, requiredServiceBit == (uint)NpcServiceBits.CraftStation
                        ? "这里不是制作设施"
                        : "这位 NPC 不教配方", 0);

                return new NpcResolution(true, string.Empty, verdict.TemplateId);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "解析制作对象失败 CharacterId={CharacterId} EntityId={EntityId}", characterId, entityId);
                return new NpcResolution(false, "结算失败，请稍后再试", 0);
            }
        }

        /// <summary>背包快照 → (模板 id → 件数)。</summary>
        private async Task<Dictionary<long, int>> SnapshotHeldAsync(IInventoryGrain inventory)
        {
            var held = new Dictionary<long, int>();
            var info = await inventory.GetInventoryAsync();
            if (info?.Items == null) return held;

            for (var i = 0; i < info.Items.Count; i++)
            {
                var item = info.Items[i];
                if (item == null || item.TemplateId <= 0 || item.Count <= 0) continue;
                held.TryGetValue(item.TemplateId, out var sum);
                held[item.TemplateId] = sum + item.Count;
            }

            return held;
        }

        /// <summary>把内容快照里的配方翻成 Grain 认识的 DTO。</summary>
        private static CraftingRecipe BuildDefinition(NpcCraftRecipeSnapshot recipe)
        {
            var def = new CraftingRecipe
            {
                RecipeId = recipe.RecipeId,
                Name = recipe.Name,
                RequiredGold = recipe.CostGold,
                // 技能门槛（内容侧 skill_req）只做展示与门槛提示：真正能否制作由服务端在结算时裁决，
                // 客户端不能凭这个数字绕过任何校验。
                RequiredLevel = recipe.SkillReq,
                StationNpcId = recipe.StationNpcId,
                // 本工程没有"制作技能点"这一权威输入：skill_req 只作门槛（内容侧已校验），
                // 一期口径是"材料齐即可做"，所以成功率给 1.0（见设计文档 §11.10）。
                SuccessRate = 1.0f,
                IsRepeatable = true,
                RecipeType = "npc",
            };

            for (var i = 0; i < recipe.Materials.Length; i++)
            {
                var m = recipe.Materials[i];
                if (m.ItemId <= 0 || m.NeedCount <= 0) continue;
                def.RequiredMaterials[m.ItemId] = m.NeedCount;
            }

            if (recipe.ProductItemId > 0) def.OutputItems[recipe.ProductItemId] = 1;
            return def;
        }

        private async Task RefundMaterialsAsync(IInventoryGrain inventory, ulong characterId, List<long> itemIds, List<int> counts)
        {
            for (var i = 0; i < itemIds.Count && i < counts.Count; i++)
            {
                var restored = await inventory.AddItemAsync((int)itemIds[i], counts[i]);
                if (!restored)
                {
                    Logger.LogError("制作回滚失败：材料 {ItemId} x{Count} 未能退回 (CharacterId={CharacterId})",
                        itemIds[i], counts[i], characterId);
                }
            }
        }

        /// <summary>
        /// 学配方失败时把学费与教学材料原路退回（与技能分支同一条纪律：先扣、不成退回）。
        /// <para>退不掉的留下 Error —— "钱没了图纸也没学成"是唯一不可接受的状态。</para>
        /// </summary>
        private async Task RefundRecipeLearnAsync(ICurrencyGrain? wallet, long gold, IInventoryGrain? inventory,
            int itemId, int itemCount, string label)
        {
            if (wallet != null && gold > 0)
            {
                var back = await wallet.AddAsync(WalletCurrency.Gold, gold, label);
                if (!back.Ok) Logger.LogError("学配方回滚失败：学费 {Gold} 未能退回（{Label}）", gold, label);
            }

            if (inventory != null && itemId > 0 && itemCount > 0)
            {
                var restored = await inventory.AddItemAsync(itemId, itemCount);
                if (!restored) Logger.LogError("学配方回滚失败：材料 {ItemId} x{Count} 未能退回（{Label}）", itemId, itemCount, label);
            }
        }
    }
}
