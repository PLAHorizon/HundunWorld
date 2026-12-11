using System.Collections.Generic;
using Horizon.Game.Sim.Items;
using HundunWorld.Game.Services;

namespace HundunWorld.Game.Equipment.Crafting
{
    /// <summary>一行可用于铸器的行囊材料（UI 画格子用）。</summary>
    public sealed class ForgeMaterialEntry
    {
        public int TemplateId;
        public string Name = string.Empty;
        public int Count;
        public int Quality;
        /// <summary>族内档位（1..N），喂打造品质公式；<b>不是</b>九档品阶。</summary>
        public int Grade;
        /// <summary>九档品阶（白 1 … 金 9）。材料卡上显示的"品阶"必须是这个。</summary>
        public int GlobalGrade;
        public int FamilyId;
        public int Element;
        public bool Rare;
    }

    /// <summary>
    /// 把服务端权威行囊快照翻译成铸器页需要的数据。
    /// <para>
    /// 只认 <see cref="ForgeCatalog"/> 能解析的材料（710 段 + 720 段材料线）；名称优先用服务端下发的 <c>ItemInfo.Name</c>，
    /// 缺失时才用内核的占位名。禁止回退 <c>MaterialDatabase</c>（旧 700001 段）。
    /// </para>
    /// </summary>
    public static class ForgeInventorySource
    {
        public static Dictionary<int, int> BuildHeld()
        {
            var held = new Dictionary<int, int>();
            var items = PlayerInventoryService.Instance.Items;
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null) continue;
                if (!ForgeSelectionModel.IsMaterialTemplateId(item.TemplateId)) continue;

                held.TryGetValue(item.TemplateId, out var count);
                held[item.TemplateId] = count + item.Count;
            }
            return held;
        }

        /// <summary>行囊里金系材料的轻量签名：数量变化时让铸器页重建网格。</summary>
        public static long BuildSignature()
        {
            long hash = 17;
            var items = PlayerInventoryService.Instance.Items;
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null || !ForgeSelectionModel.IsMaterialTemplateId(item.TemplateId)) continue;
                hash = unchecked(hash * 31 + item.TemplateId * 1000L + item.Count);
            }
            return hash;
        }

        /// <param name="onlyWithSet">
        /// 只列「已绑定套装」的族（「铸器」页用）。720 段材料线目前没有套装，
        /// 列进去必然是 SetNotFound，所以那一页过滤掉；「材料合成」页要全量。
        /// </param>
        public static List<ForgeMaterialEntry> BuildEntries(bool onlyWithSet = false)
        {
            var entries = new List<ForgeMaterialEntry>();
            var items = PlayerInventoryService.Instance.Items;
            var seen = new Dictionary<int, int>();

            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null) continue;
                if (!ForgeSelectionModel.IsMaterialTemplateId(item.TemplateId)) continue;
                if (!ForgeCatalog.TryGetMaterial(item.TemplateId, out var material)) continue;
                if (onlyWithSet && !ForgeCatalog.HasSetForFamily(material.FamilyId)) continue;

                if (seen.TryGetValue(item.TemplateId, out var index))
                {
                    entries[index].Count += item.Count;
                    continue;
                }

                seen[item.TemplateId] = entries.Count;
                entries.Add(new ForgeMaterialEntry
                {
                    TemplateId = item.TemplateId,
                    Name = string.IsNullOrWhiteSpace(item.Name)
                        ? ForgeSelectionModel.MaterialName(item.TemplateId)
                        : item.Name,
                    Count = item.Count,
                    // 品质跟品阶走：720 段一条线一个档位，实例品质与服务端下发的 ItemInfo.Quality
                    // 在旧存档里可能还是 0（凡品），这里一律以目录里的全局品阶为准。
                    Quality = ItemQualityChain.QualityOf(material.GlobalGrade),
                    Grade = material.Grade,
                    GlobalGrade = material.GlobalGrade,
                    FamilyId = material.FamilyId,
                    Element = material.Element,
                    Rare = material.Rare,
                });
            }

            entries.Sort((a, b) =>
            {
                var byFamily = a.FamilyId.CompareTo(b.FamilyId);
                return byFamily != 0 ? byFamily : a.Grade.CompareTo(b.Grade);
            });
            return entries;
        }
    }
}
