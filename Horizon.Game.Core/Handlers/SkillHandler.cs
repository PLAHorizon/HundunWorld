using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Economy;
using Horizon.Game.Sim.Npcs;
using Horizon.Orleans.Interface;
using MemoryPack;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TouchSocket.Sockets;

namespace Horizon.Game.Core.Handlers
{
    public class SkillHandler : MessageHandlerBase
    {
        /// <summary>世界实体身份注册表（DS 上行落地点）。null = 通道未接线，训练师交互一律不采信。</summary>
        private readonly Horizon.Game.Core.Sim.Server.DsEntityRegistry? _entityRegistry;

        /// <summary>角色 → shard 路由。</summary>
        private readonly Horizon.Game.Core.World.IShardRouter? _shardRouter;

        public SkillHandler(
            ILogger<MessageHandlerBase> logger,
            IClusterClient clusterClient,
            HorizonMessageAdapter adapter,
            Horizon.Game.Core.Sim.Server.DsEntityRegistry? entityRegistry = null,
            Horizon.Game.Core.World.IShardRouter? shardRouter = null) : base(logger, clusterClient, adapter)
        {
            _entityRegistry = entityRegistry;
            _shardRouter = shardRouter;
        }

        public override List<MessageType> MessageTypes { get; } = new List<MessageType> {
            MessageType.LearnSkill,
            MessageType.SkillCooldown,
            MessageType.SkillProficiency,
            MessageType.UpgradeSkill,
            MessageType.SkillCast,
            MessageType.Attack,
            MessageType.QingGong,
            MessageType.NeiGong,
            MessageType.ComboAttack,
            MessageType.Defense,
            // 技能模板目录下行。只有本处理器读它，不与其他处理器争抢同一消息类型。
            MessageType.SkillCatalogSync,
            // 镇岳（§5.3）：护体行只存在于 SkillGrain 的状态里，判定也就必须落在那边。
            MessageType.SetGuardElement,
            // NPC 训练师货架：只有本处理器持有 NPC 内容与实体注册表，客户端问"这位师傅教什么"。
            MessageType.NpcTrainerList
        };

        public override ServiceType ServiceType => ServiceType.Combat;



        public override async Task<(bool IsSuccess, MessageUnion? Response)> HandleAsync(ITcpSessionClient client, HorizonMessagePacket message)
        {
            return await base.HandleAsync(client, message);
        }

        public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
        {

            switch (message.Header.MessageType)
            {
                default:
                case MessageType.LearnSkill:
                    return await HandleLearnSkillAsync(message);
                case MessageType.SkillCooldown:
                    return await HandleSkillCooldownAsync(message);
                case MessageType.SkillProficiency:
                    return await HandleSkillProficiencyAsync(message);
                case MessageType.UpgradeSkill:
                    return await HandleUpgradeSkillAsync(message);
                case MessageType.SkillCast:
                    return await HandleSkillCastAsync(message);
                case MessageType.SkillCatalogSync:
                    return await HandleSkillCatalogSyncAsync(message);
                case MessageType.SetGuardElement:
                    return await HandleSetGuardElementAsync(message);
                case MessageType.NpcTrainerList:
                    return await HandleNpcTrainerListAsync(message);
                case MessageType.Attack:
                    return await HandleAttackAsync(message);
                case MessageType.QingGong:
                    return await HandleQingGongAsync(message);
                case MessageType.NeiGong:
                    return await HandleNeiGongAsync(message);
                case MessageType.ComboAttack:
                    return await HandleComboAttackAsync(message);
                case MessageType.Defense:
                    return await HandleDefenseAsync(message);
            }
        }

        /// <summary>
        /// 技能目录下行：服务端技能表 + 该角色已学技能，一次回给客户端。
        /// <para>
        /// CharacterId 在这里盖章——grain 只认自己的键，不知道请求方要的是谁。
        /// 失败一律回 <c>Success=false</c> 而不抛：客户端据此保留本地兜底表，技能栏不会整屏清空。
        /// </para>
        /// </summary>
        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleSkillCatalogSyncAsync(HorizonMessagePacket message)
        {
            var request = message.Body as SkillCatalogSyncMessage;
            var characterId = request?.CharacterId ?? 0UL;

            if (request is null || characterId == 0UL)
                return (true, CreateHorizonMessage(new SkillCatalogSyncMessage { Success = false, Message = "角色ID无效" }));

            try
            {
                var skillGrain = _clusterClient.GetGrain<ISkillGrain>(GrainKeys.ForEntity(characterId));
                var response = await skillGrain.GetSkillCatalogAsync();
                response.CharacterId = characterId;
                await FillFavorSnapshotAsync(characterId, response);
                return (true, CreateHorizonMessage(response));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理技能目录同步失败。CharacterId={CharacterId}", characterId);
                return (true, CreateHorizonMessage(new SkillCatalogSyncMessage
                {
                    CharacterId = characterId,
                    Success = false,
                    Message = "获取技能目录失败",
                }));
            }
        }

        /// <summary>
        /// 顺手带一份分域好感快照，让树页能说"火域好感 24/60"而不是只说"需 60"。
        /// <para>
        /// 取不到就让它保持 null：客户端据此退回"只说要什么"。这里<b>不能</b>因为好感读失败
        /// 就把整次目录同步判失败——那会让技能树整屏空掉，而门槛判定本来就在服务端，不影响 correctness。
        /// 也不能退化成发空表：空表在客户端的口径里是"服务端确认这人零好感"。
        /// </para>
        /// <para>
        /// 键用 <see cref="GrainKeys.ForEntity"/>：与写入侧（击杀/任务发好感）同一把键。
        /// 背包那把大端 Guid 键读到的永远是零，这个错配本仓已经踩过一次。
        /// </para>
        /// </summary>
        private async Task FillFavorSnapshotAsync(ulong characterId, SkillCatalogSyncMessage response)
        {
            if (!response.Success) return;
            try
            {
                var favor = _clusterClient.GetGrain<IFavorabilityGrain>(GrainKeys.ForEntity(characterId));
                var byDomain = await favor.GetByDomainAsync();
                if (byDomain != null) response.FavorByDomain = byDomain;
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "读取分域好感快照失败，技能目录仍照常下行。CharacterId={CharacterId}", characterId);
            }
        }

        /// <summary>
        /// 镇岳设定：冷却与"这一行练没练过"都在 SkillGrain 判（那边才有状态），这里只寻址、如实回。
        /// 失败一律回 <c>Success=false</c> 加生效行，让客户端能回滚选中态而不是留着假亮。
        /// </summary>
        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleSetGuardElementAsync(HorizonMessagePacket message)
        {
            var request = message.Body as SetGuardElementMessage;
            var characterId = request?.CharacterId ?? 0UL;

            if (request is null || characterId == 0UL)
                return (true, CreateHorizonMessage(new SetGuardElementMessage { Success = false, Message = "角色ID无效" }));

            try
            {
                var skillGrain = _clusterClient.GetGrain<ISkillGrain>(GrainKeys.ForEntity(characterId));
                var result = await skillGrain.SetGuardElementAsync(request.Element);

                return (true, CreateHorizonMessage(new SetGuardElementMessage
                {
                    CharacterId = characterId,
                    Element = request.Element,
                    Success = result.Success,
                    Message = result.Message,
                    GuardElement = result.GuardElement,
                    NextChangeInSeconds = result.NextChangeInSeconds,
                }));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理镇岳设定失败。CharacterId={CharacterId}", characterId);
                return (true, CreateHorizonMessage(new SetGuardElementMessage
                {
                    CharacterId = characterId,
                    Success = false,
                    Message = "镇岳设定失败",
                }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleLearnSkillAsync(HorizonMessagePacket message)
        {
            try
            {
                LearnSkillRequest learnSkillRequest = message.Body as LearnSkillRequest;
                var skillGrainKey = GrainKeys.ForEntity(learnSkillRequest.CharacterId);
                var skillGrain = _clusterClient.GetGrain<ISkillGrain>(skillGrainKey);

                // 修为研习：武学页的「研习武学」走这条通道，不吃秘籍，代价是当前经验两成折算的修为。
                if (learnSkillRequest.LearnMethod == CultivationRules.LearnMethod)
                    return await HandleLearnByCultivationAsync(learnSkillRequest);

                // §14.5：不再按客户端上报的 LearnMethod 选通道。真研读发生在"背包里使用物品"那条路上
                // （InventoryGrain 会扣书、按成功率掷签、成功后扣材料）；这里收到的请求一律走直接学习，
                // 而登记过秘籍的行会被 SkillGrain 原样拒回"此式需研读《X》"——
                // 否则客户端只要声明一个 LearnMethod=2 就能白读一卷并不存在的书。
                //
                // 判定要用的事实同样由服务端装配（材料/好感/属性都不许客户端上报）。
                // 背包的权威键是大端 Guid（GrainKeyMapper），与 ItemHandler / QuestHandler 同源；
                // 用 GrainKeys.ForEntity 会落到另一个空背包上，材料门槛与秘籍判定都会读成 0。
                var inventory = _clusterClient.GetGrain<IInventoryGrain>(
                    Horizon.Game.Core.Sim.Server.GrainKeyMapper.ToInventoryKey(learnSkillRequest.CharacterId));
                // ── NPC 训练师分支（EntityId != 0）──
                // 学费、教不教、材料代价全由服务端从已装配的训练师行裁决；
                // 门槛仍走 SkillGrain.CheckLearnGates（这里绝不重判一遍）。
                ICurrencyGrain? wallet = null;
                long trainerCost = 0;
                int trainerItemId = 0;
                int trainerItemCount = 0;

                if (learnSkillRequest.EntityId != 0)
                {
                    var trainer = await ResolveTrainerAsync(
                        learnSkillRequest.CharacterId, learnSkillRequest.EntityId, learnSkillRequest.SkillId);

                    if (!trainer.Ok)
                        return (true, CreateHorizonMessage(new LearnSkillResponse { Success = false, Message = trainer.Reason }));

                    trainerCost = trainer.CostGold;
                    trainerItemId = trainer.CostItemId;
                    trainerItemCount = trainer.CostItemCount;

                    if (trainerCost > 0)
                    {
                        wallet = _clusterClient.GetGrain<ICurrencyGrain>((long)learnSkillRequest.CharacterId);
                        var spend = await wallet.SpendAsync(WalletCurrency.Gold, trainerCost,
                            $"npc_trainer:{trainer.NpcId}:{learnSkillRequest.SkillId}");
                        if (!spend.Ok)
                        {
                            var why = spend.Reject == (int)WalletReject.InsufficientFunds ? "金币不足，学不了这一式" : "扣费失败";
                            return (true, CreateHorizonMessage(new LearnSkillResponse { Success = false, Message = why }));
                        }
                    }

                    if (trainerItemId > 0 && trainerItemCount > 0)
                    {
                        var consumed = await inventory.ConsumeByTemplateAsync(
                            learnSkillRequest.CharacterId, trainerItemId, trainerItemCount);
                        if (!consumed)
                        {
                            await RefundLearnAsync(wallet, trainerCost, $"npc_trainer_refund:{learnSkillRequest.SkillId}");
                            return (true, CreateHorizonMessage(new LearnSkillResponse { Success = false, Message = "缺少教学材料" }));
                        }
                    }
                }

                var gate = await inventory.BuildLearnGateContextAsync(learnSkillRequest.CharacterId);

                var result = await skillGrain.LearnSkillAsync(
                    (long)learnSkillRequest.CharacterId, learnSkillRequest.SkillId, gate);

                if (!result.Success && (trainerCost > 0 || (trainerItemId > 0 && trainerItemCount > 0)))
                {
                    // 门槛失败是常规路径（等级/境界/前置没到），不是异常：钱与材料必须原路退回。
                    await RefundLearnAsync(wallet, trainerCost, $"npc_trainer_refund:{learnSkillRequest.SkillId}");
                    if (trainerItemId > 0 && trainerItemCount > 0)
                    {
                        await inventory.AddItemAsync(trainerItemId, trainerItemCount);
                    }
                }

                if (result.Success)
                {
                    // 直接学习通道通常不带材料（带材料的都登记了书），但清单是数据说了算，
                    // 所以这里照回执扣——判定与扣减分处两方，中间没有第二个人能动背包。
                    for (int i = 0; i < result.MaterialItemIds.Count && i < result.MaterialCounts.Count; i++)
                    {
                        int templateId = result.MaterialItemIds[i];
                        int need = result.MaterialCounts[i];
                        if (need <= 0) continue;
                        if (!await inventory.ConsumeByTemplateAsync(learnSkillRequest.CharacterId, templateId, need))
                            Logger.LogWarning(
                                "习得成功但材料扣减不完整: CharacterId={CharacterId} SkillId={SkillId} template={TemplateId} need={Need}",
                                learnSkillRequest.CharacterId, learnSkillRequest.SkillId, templateId, need);
                    }
                }

                if (result.Success) InvalidateCombatProfile(learnSkillRequest.CharacterId);

                result.LearnedSkill ??= new SkillInfo { SkillId = learnSkillRequest.SkillId };
                if (result.LearnedSkill.SkillId <= 0) result.LearnedSkill.SkillId = learnSkillRequest.SkillId;
                // 失败原因（缺哪一卷、差几份灵材、哪一域好感不够）就照 Grain 给的原文下行，
                // 一句"学习失败"只会让人以为技能树坏了。
                var tem = CreateHorizonMessage(result);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理学习技能消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理学习技能消息失败" }));
            }
        }

        /// <summary>
        /// 修为研习：武学页「研习武学」的直接入口。秘籍前置条件照旧（必须真持有对应秘籍），
        /// 修为由 <see cref="ISkillGrain.LearnFromBookAsync"/> 在门槛与掷签都通过后按当前经验两成扣除。
        /// <para>
        /// 这里只补"背包里有没有那本秘籍"与"习得之后的扣书/扣材料"：判定仍只有一份
        /// （SkillGrain），背包仍只有一处（InventoryGrain），网关不复述任何一条门槛。
        /// </para>
        /// </summary>
        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleLearnByCultivationAsync(
            LearnSkillRequest request)
        {
            if (request.CharacterId == 0UL)
                return (true, CreateHorizonMessage(new LearnSkillResponse { Success = false, Message = "角色ID无效" }));

            // 背包的权威键是大端 Guid（GrainKeyMapper），与 ItemHandler 使用物品时同一只 Grain；
            // 换成 GrainKeys.ForEntity 会查到一个空背包，"持有秘籍却判成没有"。
            var inventory = _clusterClient.GetGrain<IInventoryGrain>(
                Horizon.Game.Core.Sim.Server.GrainKeyMapper.ToInventoryKey(request.CharacterId));
            int bookTemplateId = CultivationRules.BookTemplateIdOf(request.SkillId);
            int owned = await inventory.CountByTemplateAsync(request.CharacterId, bookTemplateId);
            if (owned <= 0)
                return (true, CreateHorizonMessage(new LearnSkillResponse
                {
                    Success = false,
                    Message = "行囊中没有对应秘籍：研习武学须先持有该式秘籍",
                }));

            var skillGrain = _clusterClient.GetGrain<ISkillGrain>(GrainKeys.ForEntity(request.CharacterId));
            var gate = await inventory.BuildLearnGateContextAsync(request.CharacterId);

            var result = await skillGrain.LearnFromBookAsync((long)request.CharacterId, request.SkillId, gate);

            // 习得成功、或掷签失败（BookConsumed）都要吃掉一本；门槛/修为不足则原样留在包里。
            if (result.BookConsumed)
            {
                if (!await inventory.ConsumeByTemplateAsync(request.CharacterId, bookTemplateId, 1))
                    Logger.LogWarning(
                        "研习已结算但秘籍扣减失败: CharacterId={CharacterId} SkillId={SkillId} template={TemplateId}",
                        request.CharacterId, request.SkillId, bookTemplateId);
            }

            if (result.Success)
            {
                // 材料门槛与研读路径同口径：判定在 SkillGrain，扣减由持有背包的一方执行。
                for (int i = 0; i < result.MaterialItemIds.Count && i < result.MaterialCounts.Count; i++)
                {
                    int templateId = result.MaterialItemIds[i];
                    int need = result.MaterialCounts[i];
                    if (need <= 0) continue;
                    if (!await inventory.ConsumeByTemplateAsync(request.CharacterId, templateId, need))
                        Logger.LogWarning(
                            "修为研习成功但材料扣减不完整: CharacterId={CharacterId} SkillId={SkillId} template={TemplateId} need={Need}",
                            request.CharacterId, request.SkillId, templateId, need);
                }

                InvalidateCombatProfile(request.CharacterId);
            }

            result.LearnedSkill ??= new SkillInfo { SkillId = request.SkillId };
            if (result.LearnedSkill.SkillId <= 0) result.LearnedSkill.SkillId = request.SkillId;
            return (true, CreateHorizonMessage(result));
        }

        /// <summary>训练师裁决结果（失败时 <see cref="Reason"/> 直接下行给玩家）。</summary>
        private readonly record struct TrainerResolution(bool Ok, string Reason, int NpcId, long CostGold, int CostItemId, int CostItemCount);

        /// <summary>训练师 NPC 身份解析结果（不含"教哪一式"——货架查询与单式结算共用这一段）。</summary>
        private readonly record struct TrainerNpcResolution(bool Ok, string Reason, int NpcId);

        /// <summary>
        /// 解析"正在交互的训练师 NPC"：实体必须在本 shard 存在、可交互、离玩家够近，
        /// 且 NPC 位图声明训练服务。教不教某一式由调用方按训练师行自行匹配。
        /// </summary>
        private async Task<TrainerNpcResolution> ResolveTrainerNpcAsync(ulong characterId, ulong entityId)
        {
            try
            {
                var shardId = _shardRouter?.Resolve((long)characterId) ?? 0L;

                var character = _clusterClient.GetGrain<ICharacterGrain>((long)characterId);
                var cached = await character.GetLastPositionAsync();
                if (cached is not { } p) return new TrainerNpcResolution(false, "读不到你的位置，暂时无法与训练师结算", 0);

                var flaxPos = Sim.Server.QuestInteractionAuthority.ToFlax(p.X, p.Y, p.Z);
                var verdict = Sim.Server.QuestInteractionAuthority.Evaluate(_entityRegistry, shardId, entityId, flaxPos);
                if (!verdict.Ok) return new TrainerNpcResolution(false, "与训练师的距离或身份校验未通过", 0);

                if (!NpcContent.TryGetConfig(verdict.TemplateId, out var config) || config is null)
                    return new TrainerNpcResolution(false, "找不到这个训练师", 0);

                if ((config.ServiceFlags & (uint)NpcServiceBits.Trainer) == 0)
                    return new TrainerNpcResolution(false, "这位 NPC 不教技能", 0);

                return new TrainerNpcResolution(true, string.Empty, verdict.TemplateId);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "解析训练师失败 CharacterId={CharacterId} EntityId={EntityId}", characterId, entityId);
                return new TrainerNpcResolution(false, "训练师结算失败，请稍后再试", 0);
            }
        }

        /// <summary>
        /// 解析"正在教这一式的 NPC"：身份判定走 <see cref="ResolveTrainerNpcAsync"/>，
        /// 这里只补训练师行匹配（学费/材料来自行数据，不来自客户端）。
        /// </summary>
        private async Task<TrainerResolution> ResolveTrainerAsync(ulong characterId, ulong entityId, int skillId)
        {
            var npc = await ResolveTrainerNpcAsync(characterId, entityId);
            if (!npc.Ok) return new TrainerResolution(false, npc.Reason, 0, 0, 0, 0);

            var rows = NpcContent.TrainerRows(npc.NpcId);
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.SkillId != skillId || row.Service != NpcTrainerService.Skill) continue;
                return new TrainerResolution(true, string.Empty, npc.NpcId, row.CostGold, row.CostItemId, row.CostItemCount);
            }

            return new TrainerResolution(false, "这位训练师不教这一式", 0, 0, 0, 0);
        }

        /// <summary>
        /// 训练师货架查询：客户端带着正在交互的 NPC 实体 id 问"你能教我什么"。
        /// <para>
        /// 名字/已学/等级来自 <c>SkillGrain</c> 的权威技能目录；学费与材料来自训练师行。
        /// 已学的行仍然下发（客户端置灰），避免"学完一行列表跳一下"。
        /// 门槛（等级/境界/前置）不在这里判：那套判据只在 <c>SkillGrain.CheckLearnGates</c>，
        /// 此处复述一遍就会产生第二个真相。
        /// </para>
        /// </summary>
        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleNpcTrainerListAsync(HorizonMessagePacket message)
        {
            var request = message.Body as NpcTrainerListRequestMessage;
            if (request is null || request.CharacterId == 0UL || request.EntityId == 0UL)
            {
                return (true, CreateHorizonMessage(new NpcTrainerListResultMessage
                {
                    Success = false,
                    Message = "训练师参数无效",
                }));
            }

            var result = new NpcTrainerListResultMessage
            {
                CharacterId = request.CharacterId,
                EntityId = request.EntityId,
            };

            try
            {
                var trainer = await ResolveTrainerNpcAsync(request.CharacterId, request.EntityId);
                if (!trainer.Ok)
                {
                    result.Success = false;
                    result.Message = trainer.Reason;
                    return (true, CreateHorizonMessage(result));
                }

                result.NpcTemplateId = trainer.NpcId;

                var learnedById = new Dictionary<int, SkillInfo>();
                var templateById = new Dictionary<int, SkillTemplateEntryInfo>();
                try
                {
                    var skillGrain = _clusterClient.GetGrain<ISkillGrain>(GrainKeys.ForEntity(request.CharacterId));
                    var catalog = await skillGrain.GetSkillCatalogAsync();
                    if (catalog.Success)
                    {
                        if (catalog.Learned != null)
                        {
                            for (var i = 0; i < catalog.Learned.Count; i++)
                            {
                                var s = catalog.Learned[i];
                                if (s != null && s.SkillId > 0) learnedById[s.SkillId] = s;
                            }
                        }

                        if (catalog.Templates != null)
                        {
                            for (var i = 0; i < catalog.Templates.Count; i++)
                            {
                                var t = catalog.Templates[i];
                                if (t != null && t.SkillId > 0) templateById[t.SkillId] = t;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    // 目录拉不到不该让货架整个打不开：名字回退成 id，已学状态按未学展示。
                    Logger.LogWarning(ex, "训练师货架读取技能目录失败 CharacterId={CharacterId}", request.CharacterId);
                }

                var rows = NpcContent.TrainerRows(trainer.NpcId);
                foreach (var row in rows.Where(r => r.Service == NpcTrainerService.Skill && r.SkillId > 0).OrderBy(r => r.Seq))
                {
                    learnedById.TryGetValue(row.SkillId, out var learned);
                    templateById.TryGetValue(row.SkillId, out var template);

                    result.Skills.Add(new TrainerSkillEntry
                    {
                        SkillId = row.SkillId,
                        SkillName = !string.IsNullOrEmpty(learned?.SkillName)
                            ? learned!.SkillName
                            : (!string.IsNullOrEmpty(template?.SkillName)
                                ? DisplaySkillName(template!.SkillName)
                                : $"心法 {row.SkillId}"),
                        CostGold = row.CostGold,
                        CostItemId = row.CostItemId,
                        CostItemCount = row.CostItemCount,
                        Learned = learned != null,
                        Level = learned?.Level ?? 0,
                        MaxLevel = learned?.MaxLevel > 0 ? learned.MaxLevel : (template?.MaxLevel ?? 0),
                    });
                }

                result.Success = true;
                result.Message = result.Skills.Count == 0 ? "这位训练师眼下没有可教的技能" : string.Empty;
                return (true, CreateHorizonMessage(result));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理训练师货架失败 CharacterId={CharacterId} EntityId={EntityId}",
                    request.CharacterId, request.EntityId);
                result.Success = false;
                result.Message = "训练师货架读取失败，请稍后再试";
                return (true, CreateHorizonMessage(result));
            }
        }

        /// <summary>退款（补偿用）：失败只记日志，此时调用方已经在返回失败回执。</summary>
        private async Task RefundLearnAsync(ICurrencyGrain? wallet, long amount, string label)
        {
            if (wallet is null || amount <= 0) return;

            try
            {
                var refund = await wallet.AddAsync(WalletCurrency.Gold, amount, label);
                if (!refund.Ok) Logger.LogError("学技退款失败：{Amount} 金币（{Label}）", amount, label);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "学技退款异常：{Amount} 金币（{Label}）", amount, label);
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleSkillCooldownAsync(HorizonMessagePacket message)
        {
            try
            {
                SkillCooldownQueryRequest skillCooldownQueryRequest = message.Body as SkillCooldownQueryRequest;
                var skillGrainKey = GrainKeys.ForEntity(skillCooldownQueryRequest.CharacterId);
                var skillGrain = _clusterClient.GetGrain<ISkillGrain>(skillGrainKey);
                var cooldowns = new Dictionary<int, long>();
                foreach (var skillId in skillCooldownQueryRequest.SkillIds)
                {
                    var remaining = await skillGrain.GetSkillCooldownAsync(skillId);
                    cooldowns[skillId] = (long)(remaining * 1000);
                }
                var response = new SkillCooldownQueryResponse
                {
                    CharacterId = skillCooldownQueryRequest.CharacterId,
                    SkillCooldowns = cooldowns
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理技能冷却查询消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理技能冷却查询消息失败" }));
            }
        }

        /// <summary>
        /// 熟练度查询：**这条通道按 D1 已经是遗留物**，这里恒回空表是刻意的，不是没写完。
        /// <para>
        /// 设计早期把"圆满"定义成熟练度满 + <c>skill_realm</c> 破境；D1 改成"三境各为一式"之后，
        /// 圆满的定义换成了 <c>Level == MaxLevel</c>（§6.2），熟练度既没有存储（<c>GrainStateModels</c> 里那个
        /// <c>Proficiency</c> 是**炼丹**熟练度）、没有上限数据（技能表没这一列）、也没有读者（客户端零引用）。
        /// </para>
        /// <para>
        /// 所以要改的不是这个返回值，而是先回答"熟练度与等级轴谁作准"（任务 #34）：
        /// 要么撤销 D1 把熟练度重新立起来，要么把 <c>SkillProficiency*</c> 三个协议消息一起删掉。
        /// 在此之前别在这里"顺手补个数"——补出来的任何数字都是一条没人认领的第二真相源。
        /// </para>
        /// </summary>
        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleSkillProficiencyAsync(HorizonMessagePacket message)
        {
            try
            {
                SkillProficiencyQueryRequest skillProficiencyQueryRequest = message.Body as SkillProficiencyQueryRequest;
                // 处理技能熟练度查询逻辑
                var response = new SkillProficiencyQueryResponse
                {
                    CharacterId = skillProficiencyQueryRequest.CharacterId,
                    SkillProficiencies = new Dictionary<int, int>()
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理技能熟练度查询消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理技能熟练度查询消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleUpgradeSkillAsync(HorizonMessagePacket message)
        {
            try
            {
                UpgradeSkillRequest upgradeSkillRequest = message.Body as UpgradeSkillRequest;
                var skillGrainKey = GrainKeys.ForEntity(upgradeSkillRequest.CharacterId);
                var skillGrain = _clusterClient.GetGrain<ISkillGrain>(skillGrainKey);
                var success = await skillGrain.UpgradeSkillAsync(upgradeSkillRequest.SkillId);
                if (success) InvalidateCombatProfile(upgradeSkillRequest.CharacterId);
                var response = new UpgradeSkillResponse
                {
                    Success = success,
                    Message = success ? "技能升级成功" : "技能升级失败",
                    UpgradedSkill = new SkillInfo { SkillId = upgradeSkillRequest.SkillId },
                    ConsumedGold = 0,
                    ConsumedItems = new List<long>(),
                    ConsumedExperience = 0
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理升级技能消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理升级技能消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleSkillCastAsync(HorizonMessagePacket message)
        {
            try
            {
                SkillCastMessage skillCastMessage = message.Body as SkillCastMessage;
                var skillGrainKey = GrainKeys.ForEntity(skillCastMessage.CasterId);
                var skillGrain = _clusterClient.GetGrain<ISkillGrain>(skillGrainKey);
                var castResult = await skillGrain.CastSkillAsync(skillCastMessage);
                if (!castResult.Success)
                {
                    var failResponse = new SkillCastMessage
                    {
                        CasterId = skillCastMessage.CasterId,
                        SkillId = skillCastMessage.SkillId,
                        Success = false,
                        Message = castResult.Message
                    };
                    return (true, CreateHorizonMessage(failResponse));
                }
                // CombatGrain 按受击方寻址：并发打同一目标的多名攻方串行落在同一个 Grain，
                // 判死与 HP 回写只发生一次（原先的 Guid.NewGuid() 让每次施法都新激活一个 Grain，
                // CombatParticipants 缓存与战斗日志因此永远命不中）。
                var combatGrainKey = GrainKeys.ForEngagement(skillCastMessage.TargetEntityId, skillCastMessage.CasterId);
                var combatGrain = _clusterClient.GetGrain<ICombatGrain>(combatGrainKey);
                var combatResult = await combatGrain.ProcessSkillCastAsync(castResult);
                // 成功回执必须用强类型 SkillCastMessage，不能塞进 AttributeUpdateMessage 的
                // Dictionary<string, object>：MemoryPack 不认 object 值（"System.Object is not
                // registered in this provider"），成功包会整条序列化失败，客户端永远等不到裁决。
                // SkillCastMessage 本身就带成功标志、能量消耗与五行循环节，客户端按同一类型解析。
                var response = new SkillCastMessage
                {
                    CasterId = skillCastMessage.CasterId,
                    SkillId = combatResult.SkillId,
                    Success = combatResult.Success,
                    Message = combatResult.Message,
                    EnergyCost = combatResult.EnergyCost,
                    // 剩余内力照 CombatGrain 的权威池原样下行：HUD 蓝条要落的是"扣完之后池子里还有多少"，
                    // 而不是让客户端拿自己的本地池再减一次。
                    RemainingEnergy = combatResult.RemainingEnergy,
                    LoopStack = combatResult.LoopStack,
                    LoopMultiplier = combatResult.LoopMultiplier,
                    CycleCompleted = combatResult.CycleCompleted,
                    LoopCompletionCount = combatResult.LoopCompletionCount,
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理技能施放消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理技能施放消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleAttackAsync(HorizonMessagePacket message)
        {
            try
            {
                AttackMessage attackMessage = message.Body as AttackMessage;
                // 同上：按受击方寻址 CombatGrain，保证同一目标的伤害结算串行且状态连续。
                var combatGrainKey = GrainKeys.ForEngagement(attackMessage.TargetId, attackMessage.AttackerId);
                var combatGrain = _clusterClient.GetGrain<ICombatGrain>(combatGrainKey);
                var damageResult = await combatGrain.ProcessAttackAsync(attackMessage);
                var tem = CreateHorizonMessage(damageResult);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理攻击消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理攻击消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleQingGongAsync(HorizonMessagePacket message)
        {
            try
            {
                QingGongMessage qingGongMessage = message.Body as QingGongMessage;
                // 轻功消息直接回显（确定性移动由 Sim 层 MovementFormulaStepper 处理，此处仅确认技能使用）。
                var response = new QingGongMessage
                {
                    CharacterId = qingGongMessage.CharacterId,
                    QingGongSkillId = qingGongMessage.QingGongSkillId,
                    StartPosition = qingGongMessage.StartPosition,
                    TargetPosition = qingGongMessage.TargetPosition,
                    PathPoints = qingGongMessage.PathPoints
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理轻功消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理轻功消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleNeiGongAsync(HorizonMessagePacket message)
        {
            try
            {
                NeiGongMessage neiGongMessage = message.Body as NeiGongMessage;
                // 处理内功逻辑
                var response = new NeiGongMessage
                {
                    CharacterId = neiGongMessage.CharacterId,
                    NeiGongSkillId = neiGongMessage.NeiGongSkillId,
                    NeiLiChange = neiGongMessage.NeiLiChange,
                    CurrentNeiLi = neiGongMessage.CurrentNeiLi,
                    Duration = neiGongMessage.Duration
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理内功消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理内功消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleComboAttackAsync(HorizonMessagePacket message)
        {
            try
            {
                ComboAttackMessage comboAttackMessage = message.Body as ComboAttackMessage;
                // 处理招式连击逻辑
                var response = new ComboAttackMessage
                {
                    AttackerId = comboAttackMessage.AttackerId,
                    ComboSequence = comboAttackMessage.ComboSequence,
                    TargetId = comboAttackMessage.TargetId,
                    TotalDamage = comboAttackMessage.TotalDamage,
                    ComboMultiplier = comboAttackMessage.ComboMultiplier
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理招式连击消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理招式连击消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleDefenseAsync(HorizonMessagePacket message)
        {
            try
            {
                DefenseMessage defenseMessage = message.Body as DefenseMessage;
                // 处理防御逻辑
                var response = new DefenseMessage
                {
                    DefenderId = defenseMessage.DefenderId,
                    AttackerId = defenseMessage.AttackerId,
                    DefenseType = defenseMessage.DefenseType,
                    DefenseValue = defenseMessage.DefenseValue,
                    IsSuccess = defenseMessage.IsSuccess
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理防御消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理防御消息失败" }));
            }
        }

        /// <summary>
        /// 全名 → 末段招名（训练师货架/提示只展示简化名；skill_name 全名仍是身份）。
        /// 与客户端 SkillDisplayNameRules 同一口径，服务端不引用客户端代码。
        /// </summary>
        private static string DisplaySkillName(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return string.Empty;
            int split = fullName.LastIndexOf('·');
            return split < 0 || split == fullName.Length - 1
                ? fullName
                : fullName.Substring(split + 1);
        }
    }
}