using Game.Character.Attributes;
using HundunWorld.Game.Services;
using ClientSlot = HundunWorld.Game.Equipment.EquipmentSlot;

namespace HundunWorld.Game.Character
{
    /// <summary>
    /// 装备 → 角色属性的聚合桥。
    /// <para>
    /// 唯一数据源是服务端下发的权威汇总（<see cref="PlayerInventoryService.EquipmentTotals"/>，
    /// 与战斗结算共用同一份 <c>EquipmentStatAggregator</c> 结果），经
    /// <see cref="FromAuthoritative"/> 换算后整体写入 <see cref="CharacterAttributesComponent"/>。
    /// E5 起客户端硬编码装备表已去数值化，桥接不再本地自算属性，避免"面板一套、结算另一套"。
    /// </para>
    /// <para>
    /// 每次穿戴/卸下快照变化后重算，组件按"基值+加成"合成分层，不会被每帧服务端基值同步冲掉。
    /// </para>
    /// </summary>
    public static class EquipmentAttributeBridge
    {
        private static readonly ClientSlot[] AllSlots =
            (ClientSlot[])System.Enum.GetValues(typeof(ClientSlot));

        /// <summary>按当前权威穿戴快照重算加成并写入本地玩家属性组件。</summary>
        public static void RefreshFromEquipped()
        {
            var game = HundunWorldGame.Instance;
            var actor = game?.LocalPlayerActor;
            var component = actor != null ? actor.GetScript<CharacterAttributesComponent>() : null;
            if (component == null)
            {
                // 快照比 Actor 早到（进场景瞬间）时就是这条路：不写日志的话整条链路一步都不留痕。
                FlaxEngine.Debug.Log("[EquipmentBridge] 本地玩家属性组件未就绪，本次装备加成留待下次快照重算。");
                return;
            }

            var bonus = Summarize(PlayerInventoryService.Instance);
            component.SetEquipmentBonus(bonus);

            // 逐项计数而不是只写"成功"：三行全 0 时能一眼看出断点在"快照没内容"还是"装备表没这行"。
            FlaxEngine.Debug.Log(
                $"[EquipmentBridge] 来源={(PlayerInventoryService.Instance.HasAuthoritativeTotals ? "服务端权威" : "等待服务端权威汇总")} " +
                $"槽位={CountEquipped(PlayerInventoryService.Instance)} " +
                $"攻={Rows(bonus.ElementAttack)} 防={Rows(bonus.ElementDefense)} 破防={Rows(bonus.ElementPenetration)}");
        }

        private static int CountEquipped(PlayerInventoryService inventory)
        {
            int n = 0;
            foreach (var slot in AllSlots)
                if (inventory != null && inventory.TryGetEquipped(slot, out var entry) && entry.TemplateId > 0) n++;
            return n;
        }

        private static string Rows(in CharacterAttributesComponent.WuxingRows rows)
            => $"{rows.Metal}/{rows.Wood}/{rows.Water}/{rows.Fire}/{rows.Earth}";

        /// <summary>
        /// 把权威穿戴快照转换为属性加成。
        /// <para>
        /// 只认服务端下发的权威汇总（<see cref="PlayerInventoryService.EquipmentTotals"/>，
        /// 与战斗结算同一份 <c>EquipmentStatAggregator</c> 结果）；未下发（快照未到）时返回零加成，
        /// 不再回落本地硬编码表估算（E5 起 <see cref="EquipmentDatabase"/> 已去数值化）。
        /// </para>
        /// </summary>
        public static CharacterAttributesComponent.EquipmentStatBonus Summarize(PlayerInventoryService inventory)
        {
            if (inventory == null) return new CharacterAttributesComponent.EquipmentStatBonus();
            if (inventory.HasAuthoritativeTotals)
                return FromAuthoritative(inventory.EquipmentTotals);
            return new CharacterAttributesComponent.EquipmentStatBonus();
        }

        /// <summary>
        /// 服务端装备贡献汇总 → 客户端属性组件加成（纯函数，便于单测）。
        /// <para>
        /// 生命/内力上限不在客户端叠加：服务端血池（CharacterInfo.MaxHealth）已含装备生命并下行，
        /// 再加一次就是双倍；这里只落攻防、五行三行与亲和。
        /// </para>
        /// </summary>
        public static CharacterAttributesComponent.EquipmentStatBonus FromAuthoritative(
            Horizon.Game.Message.Network.EquipmentTotalsInfo totals)
        {
            var bonus = new CharacterAttributesComponent.EquipmentStatBonus();
            if (totals == null) return bonus;

            bonus.PhysicalAttack = totals.PhysicalAttack;
            bonus.PhysicalDefense = totals.PhysicalDefense;

            var attack = totals.ElementAttack ?? new int[5];
            bonus.ElementAttack = new CharacterAttributesComponent.WuxingRows
            {
                Metal = Row(attack, 0), Wood = Row(attack, 1), Water = Row(attack, 2),
                Fire = Row(attack, 3), Earth = Row(attack, 4),
            };
            var defense = totals.ElementDefense ?? new int[5];
            bonus.ElementDefense = new CharacterAttributesComponent.WuxingRows
            {
                Metal = Row(defense, 0), Wood = Row(defense, 1), Water = Row(defense, 2),
                Fire = Row(defense, 3), Earth = Row(defense, 4),
            };
            var penetration = totals.ElementPenetration ?? new int[5];
            bonus.ElementPenetration = new CharacterAttributesComponent.WuxingRows
            {
                Metal = Row(penetration, 0), Wood = Row(penetration, 1), Water = Row(penetration, 2),
                Fire = Row(penetration, 3), Earth = Row(penetration, 4),
            };
            var affinity = totals.Affinity ?? new int[5];
            bonus.MetalAffinity = Row(affinity, 0);
            bonus.WoodAffinity = Row(affinity, 1);
            bonus.WaterAffinity = Row(affinity, 2);
            bonus.FireAffinity = Row(affinity, 3);
            bonus.EarthAffinity = Row(affinity, 4);
            return bonus;
        }

        private static int Row(int[] row, int index)
            => row != null && index >= 0 && index < row.Length ? row[index] : 0;

    }
}
