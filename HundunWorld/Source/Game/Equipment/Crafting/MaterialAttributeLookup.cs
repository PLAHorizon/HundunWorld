using Horizon.Game.Sim.Items;
using HundunWorld.Game.Inventory;

namespace HundunWorld.Game.Equipment.Crafting
{
    /// <summary>
    /// 材料四通道属性的客户端取数口：模板 id → 攻 / 防 / 五行亲和 / 生命。
    /// <para>
    /// 数据源是物品内容表（<c>Data/Items/client_items.json</c>）里材料的 <c>stats</c>，
    /// 由 <see cref="ItemCatalogOverlay"/> 在解析时按类型号拆成 <see cref="ItemDefinition"/> 的四个字段。
    /// </para>
    /// <para>
    /// <b>这里刻意不加缓存</b>：<see cref="ItemCatalog"/> 自己按 id 缓存定义，
    /// 内容表热重载时它会整体失效；再套一层缓存会让"重新导出后合成页还是旧属性"。
    /// 取一次只是几次字典查找，不值得用一致性去换。
    /// </para>
    /// </summary>
    public static class MaterialAttributeLookup
    {
        /// <summary>取材料属性；内容表没导出该材料的属性时返回 false（调用方显示"—"，不要显示四个 0）。</summary>
        public static bool TryGet(int templateId, out MaterialAttributes attributes)
        {
            attributes = MaterialAttributes.Zero;
            if (templateId <= 0) return false;

            var definition = ItemCatalog.Resolve(templateId);
            if (definition == null || !definition.HasMaterialAttributes) return false;

            attributes = new MaterialAttributes(
                definition.MaterialAttack,
                definition.MaterialDefense,
                definition.MaterialAffinity,
                definition.MaterialHealth);
            return true;
        }

        /// <summary>单行属性：<c>攻8 防9 亲9 生95</c>。</summary>
        public static string Describe(in MaterialAttributes a) =>
            "攻" + a.Attack + " 防" + a.Defense + " 亲" + a.Affinity + " 生" + a.Health;

        /// <summary>升阶对比：<c>攻 8→9   防 9→11   亲 9→11   生 95→113</c>。</summary>
        public static string DescribeDelta(in MaterialAttributes from, in MaterialAttributes to) =>
            "攻 " + from.Attack + "→" + to.Attack
            + "   防 " + from.Defense + "→" + to.Defense
            + "   亲 " + from.Affinity + "→" + to.Affinity
            + "   生 " + from.Health + "→" + to.Health;
    }
}
