using System;
using System.Collections.Generic;
using Horizon.Game.Sim.Items;

namespace HundunWorld.Game.Equipment.Crafting
{
    public enum MaterialSynthesisMode
    {
        Upgrade = 0,
        Refine = 1,
    }

    /// <summary>
    /// 材料合成页的纯选择模型：升阶选 3 个相同材料；提纯选 3 个同元素不同族材料 + 目标稀材族。
    /// <para>不依赖 Flax，客户端预览与服务端共用 <see cref="MaterialSynthesisCore"/>。</para>
    /// </summary>
    public sealed class MaterialSynthesisSelectionModel
    {
        private readonly List<int> _selected = new();

        public MaterialSynthesisMode Mode { get; private set; } = MaterialSynthesisMode.Upgrade;
        public IReadOnlyList<int> Selected => _selected;
        public int TargetFamilyId { get; private set; }

        public void SelectMode(MaterialSynthesisMode mode)
        {
            Mode = mode;
            _selected.Clear();
            if (mode == MaterialSynthesisMode.Refine && TargetFamilyId == 0)
                TargetFamilyId = FirstRareFamily(0);
        }

        public bool IsMaterial(int templateId) => ForgeSelectionModel.IsMaterialTemplateId(templateId);

        public bool Add(int templateId, IReadOnlyDictionary<int, int> held)
        {
            if (!IsMaterial(templateId) || _selected.Count >= 3) return false;
            if (!ForgeCatalog.TryGetMaterial(templateId, out _)) return false;

            held.TryGetValue(templateId, out var have);
            var used = 0;
            foreach (var id in _selected) if (id == templateId) used++;
            if (used >= have) return false;

            _selected.Add(templateId);
            return true;
        }

        public bool Remove(int templateId)
        {
            var index = _selected.LastIndexOf(templateId);
            if (index < 0) return false;
            _selected.RemoveAt(index);
            return true;
        }

        public void Clear() => _selected.Clear();

        public void SetTargetFamily(int familyId)
        {
            if (ForgeCatalog.TryGetFamily(familyId, out var family) && family.Rare)
                TargetFamilyId = familyId;
        }

        public List<int> BuildList() => new(_selected);

        /// <summary>校验并预览；升阶/提纯都调用内核，提纯预览按 roll=0（成功分支）。</summary>
        public MaterialSynthesisResult Preview()
        {
            if (_selected.Count != 3)
            {
                return new MaterialSynthesisResult
                {
                    Ok = false,
                    Reject = MaterialSynthesisReject.CountMismatch,
                    Message = Mode == MaterialSynthesisMode.Upgrade
                        ? $"升阶需要 3 个相同材料（已选 {_selected.Count}/3）"
                        : $"提纯需要 3 个同元素、不同族、同档材料（已选 {_selected.Count}/3）",
                };
            }

            if (Mode == MaterialSynthesisMode.Upgrade)
                return MaterialSynthesisCore.Upgrade(_selected);

            if (TargetFamilyId == 0)
                TargetFamilyId = FirstRareFamily(0);
            return MaterialSynthesisCore.Refine(_selected, TargetFamilyId, roll0To99: 0);
        }

        public static int FirstRareFamily(int element)
        {
            var rares = ForgeCatalog.RareFamiliesForElement(element);
            return rares.Count > 0 ? rares[0].FamilyId : 0;
        }

        public static List<ForgeMaterialFamilySpec> RareFamilies(int element) =>
            ForgeCatalog.RareFamiliesForElement(element);
    }
}
