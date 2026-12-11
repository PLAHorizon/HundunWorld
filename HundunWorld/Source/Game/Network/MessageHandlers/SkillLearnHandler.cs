using FlaxEngine;
using Game.Character.Attributes;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Combat.Skills;
using HundunWorld.Game.Network.Handlers;
using HundunWorld.Game.UI.StyleSystem;
using System.Collections.Generic;
using System.Threading.Tasks;
using Hud = global::Game.UI.HUD;

namespace HundunWorld.Game.Network.MessageHandlers
{
    /// <summary>
    /// 习得技能的下行与发送方（<see cref="MessageType.LearnSkill"/>）。
    /// <para>
    /// 有两条上行通道：<b>门派传授</b>（<c>LearnMethod=0</c>）与<b>修为研习</b>（<c>LearnMethod=3</c>，
    /// 武学页的「研习武学」）。前者服务端只放给没登记秘籍的式，后者不吃书、按当前经验两成扣修为。
    /// 判定始终在服务端（<c>SkillGrain</c> / <c>SkillHandler</c>），客户端上报的通道顶多换来一句拒绝。
    /// </para>
    /// </summary>
    public class SkillLearnHandler : BaseMessageHandler
    {
        public override List<MessageType> MessageTypes =>
            new List<MessageType> { MessageType.LearnSkill };

        // 真实现在网关的 SkillHandler（它声明的是 ServiceType.Combat）。
        // CharacterHandler 以前也声明过同一消息但只回一句"成功"，那几支声明已经撤掉了。
        public override ServiceType ServiceType => ServiceType.Combat;

        public SkillLearnHandler() : base(MessageType.LearnSkill)
        {
        }

        /// <summary>
        /// 请求以门派传授习得这一式。返回请求是否发出（不代表习得成功）。
        /// </summary>
        /// <param name="trainerEntityId">
        /// 正在交互的训练师实体 id；0 = 不在训练师面前（走免费的老路）。
        /// <b>它只决定"要不要按训练师结算"</b>：学费、教不教、距离都由服务端裁决。
        /// </param>
        public static async Task<bool> LearnByTransmissionAsync(ulong characterId, int skillId, ulong trainerEntityId = 0)
        {
            var networkManager = HundunWorldGame.Instance?.NetworkManager;
            if (networkManager == null || !networkManager.CanSendMessage())
                return false;

            return await networkManager.SendAsync(new LearnSkillRequest
            {
                CharacterId = characterId,
                SkillId = skillId,
                LearnMethod = 0,
                ServiceType = ServiceType.Combat,
                EntityId = trainerEntityId,
            });
        }

        /// <summary>
        /// 请求以「修为」研习这一式：服务端按角色当前经验的两成折算并扣除修为，
        /// 门槛与研读秘籍同口径（只是不吃书、不掷签）。返回请求是否发出。
        /// </summary>
        /// <param name="cultivationCost">本次预计扣除的修为（与顶部读数同源）；成功后据此先落本地读数。</param>
        public static async Task<bool> LearnByCultivationAsync(ulong characterId, int skillId, long cultivationCost)
        {
            var networkManager = HundunWorldGame.Instance?.NetworkManager;
            if (networkManager == null || !networkManager.CanSendMessage())
                return false;

            _pendingCultivationSkillId = skillId;
            _pendingCultivationCost = cultivationCost > 0 ? cultivationCost : 0;

            bool sent = await networkManager.SendAsync(new LearnSkillRequest
            {
                CharacterId = characterId,
                SkillId = skillId,
                LearnMethod = CultivationRules.LearnMethod,
                ServiceType = ServiceType.Combat,
            });
            if (!sent) _pendingCultivationCost = 0;
            return sent;
        }

        /// <summary>研习请求的在飞代价；成功回包据此调整本地经验读数（服务端仍是权威）。</summary>
        private static int _pendingCultivationSkillId;
        private static long _pendingCultivationCost;

        public override Task HandleAsync(HorizonMessagePacket message)
        {
            if (message.Body is not LearnSkillResponse response)
                return Task.CompletedTask;

            int skillId = response.LearnedSkill != null ? response.LearnedSkill.SkillId : 0;
            // 修为以服务端回执为准；旧服务端/非研习通道不带这一格时退回本地估算值。
            bool pendingMatches = skillId == _pendingCultivationSkillId;
            long cultivationCost = response.ConsumedCultivation > 0
                ? response.ConsumedCultivation
                : (response.Success && pendingMatches ? _pendingCultivationCost : 0L);
            _pendingCultivationCost = 0;

            Scripting.InvokeOnUpdate(() =>
            {
                if (!response.Success)
                {
                    // 失败多半意味着"人不在训练师跟前了"（服务端按距离/身份判过）。
                    // 解绑，避免下一次点击继续带着一个过期实体去结算。
                    TrainerClientService.Instance.Clear();
                }

                if (response.Success)
                {
                    // 不在本地臆造"已学"集合，改成重拉权威目录：
                    // 就地改状态会带来"栏上亮着、服务端没这条"的分裂，重拉最坏也只是暂时没刷出来。
                    var player = HundunWorldGame.Instance;
                    if (player != null)
                        _ = SkillCatalogSyncHandler.RequestAsync(player.PlayerId);

                    // 修为研习会扣掉当前经验的两成：先按服务端口径落本地读数（权威画像同级只接受上涨，
                    // 不先减会被那条守卫挡住），再重拉一次画像对齐。
                    if (cultivationCost > 0)
                    {
                        var actor = player != null ? player.LocalPlayerActor : null;
                        actor?.GetScript<CharacterAttributesComponent>()?.ApplyExperienceSpent(cultivationCost);
                    }
                    if (player != null)
                        _ = CharacterAttributeRefreshHandler.RequestAsync(player.PlayerId);

                    var cfg = skillId > 0 ? SkillDatabase.GetSkill(skillId) : null;
                    Hud.ShowNotification($"习得《{(cfg != null ? WuxingSkillTree.DisplayNameOf(cfg) : skillId.ToString())}》",
                        2.2f, InkWashTheme.JadeBright);
                }
                else
                {
                    // 服务端给的原文（缺哪一卷、周天还差几次）直接上屏，别换成"学习失败"四个字
                    Hud.ShowNotification(string.IsNullOrEmpty(response.Message) ? "未能习得" : response.Message,
                        2.6f, InkWashTheme.GoldBright);
                }
            });
            return Task.CompletedTask;
        }
    }
}
