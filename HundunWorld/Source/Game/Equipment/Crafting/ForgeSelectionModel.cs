using System;
using System.Collections.Generic;
using Horizon.Game.Sim.Items;

namespace HundunWorld.Game.Equipment.Crafting
{
    /// <summary>一次材料选择操作的结果（不抛异常，UI 直接显示 Message）。</summary>
    public readonly struct ForgeSelectionResult
    {
        public readonly bool Ok;
        public readonly string Message;

        private ForgeSelectionResult(bool ok, string message)
        {
            Ok = ok;
            Message = message ?? string.Empty;
        }

        public static ForgeSelectionResult Success(string message = "") => new(true, message);
        public static ForgeSelectionResult Fail(string message) => new(false, message);
    }

    /// <summary>预览数据：只用于 UI 展示，最终以服务端回执为准。</summary>
    public sealed class ForgePreviewData
    {
        public bool Ok;
        public int Reject;
        public string Message = string.Empty;
        public int TemplateId;
        public int SetId;
        public string SetName = string.Empty;
        public int Quality;
        public int Element;
        public int ItemLevel;
        public int AffixCount;
        public int RequireConstitution;
        public int RequireAgility;
        public int RequireStrength;
        public int RequireIntelligence;
    }

    /// <summary>
    /// 铸器页的纯选择模型：不依赖 Flax、不访问背包、不发网络。
    /// <para>
    /// 客户端与服务端共用 <see cref="ForgeCore"/> / <see cref="ForgeCatalog"/>（都在 Contracts 里），
    /// 所以预览与结算不会出现"两套公式"。真正的扣料/发奖仍由服务端裁决。
    /// </para>
    /// <para>
    /// 材料 = <see cref="ForgeCatalog"/> 里能解析出族与品阶的模板：700001–700041（旧材料，单档族）、
    /// 710001–710037（原金系铸器材料）与 720001–720388（材料线）。三段同属「材料」；
    /// 700 段没有绑定套装，选它打造会得到「该材料族尚未绑定套装」，这不是非法材料。
    /// 不得回退到 MaterialDatabase 自己猜名字。
    /// </para>
    /// </summary>
    public sealed class ForgeSelectionModel
    {
        private readonly Dictionary<int, int> _selected = new();
        private readonly List<int> _materialBuffer = new();

        public ForgeRecipeSpec? Recipe { get; private set; }
        public int Branch { get; private set; }

        public IReadOnlyList<ForgeRecipeSpec> Recipes => ForgeCatalog.GoldRecipes;
        public IReadOnlyDictionary<int, int> Selected => _selected;
        public int RequiredCount => Recipe?.MaterialCount ?? 0;
        public int SelectedCount
        {
            get
            {
                var total = 0;
                foreach (var pair in _selected) total += pair.Value;
                return total;
            }
        }

        public bool HasRecipe => Recipe != null;

        /// <summary>切换部位配方；切换时清空已选材料，避免跨部位残留。</summary>
        public ForgeSelectionResult SelectRecipe(int recipeId)
        {
            if (!ForgeCatalog.TryGetRecipe(recipeId, out var recipe))
                return ForgeSelectionResult.Fail("这个铸器配方不存在");

            Recipe = recipe;
            _selected.Clear();
            return ForgeSelectionResult.Success(recipe.Name);
        }

        /// <summary>切换属性分支；分支只影响模板与门槛，不影响材料数量。</summary>
        public ForgeSelectionResult SetBranch(int branch)
        {
            if (branch is < 0 or > 3)
                return ForgeSelectionResult.Fail("属性分支必须是 0锋/1御/2灵/3生");

            Branch = branch;
            return ForgeSelectionResult.Success();
        }

        public static bool IsMaterialTemplateId(int templateId) =>
            ForgeCatalog.TryGetMaterial(templateId, out _);

        public bool IsMaterialTemplate(int templateId) => IsMaterialTemplateId(templateId);

        /// <summary>加入 1 件材料。held 为模板 id → 持有数量（服务端行囊快照）。</summary>
        public ForgeSelectionResult Add(int templateId, IReadOnlyDictionary<int, int> held)
        {
            if (Recipe == null) return ForgeSelectionResult.Fail("请先选择要打造的部位");
            if (!IsMaterialTemplate(templateId) || !ForgeCatalog.TryGetMaterial(templateId, out var material))
                return ForgeSelectionResult.Fail("这不是可用于铸器的材料");

            if (SelectedCount >= Recipe.MaterialCount)
                return ForgeSelectionResult.Fail($"材料已满：需要 {Recipe.MaterialCount} 件");

            held.TryGetValue(templateId, out var have);
            _selected.TryGetValue(templateId, out var used);
            if (used >= have)
                return ForgeSelectionResult.Fail($"「{MaterialName(templateId)}」持有不足");

            if (material.Rare && CountRareSelected() >= 1)
                return ForgeSelectionResult.Fail("一次打造最多使用 1 个稀有材料");

            _selected[templateId] = used + 1;
            return ForgeSelectionResult.Success();
        }

        /// <summary>移除 1 件材料；返回是否真的移除了。</summary>
        public bool Remove(int templateId)
        {
            if (!_selected.TryGetValue(templateId, out var count) || count <= 0) return false;
            if (count == 1) _selected.Remove(templateId);
            else _selected[templateId] = count - 1;
            return true;
        }

        public void Clear() => _selected.Clear();

        /// <summary>一键同族：优先用当前已选材料的同族；没有则用行囊里数量最多的族。</summary>
        public ForgeSelectionResult AutoFillSameFamily(IReadOnlyDictionary<int, int> held)
        {
            if (Recipe == null) return ForgeSelectionResult.Fail("请先选择要打造的部位");

            var familyId = ResolvePreferredFamily(held);
            if (familyId <= 0) return ForgeSelectionResult.Fail("行囊里没有可用的金系材料");

            Clear();
            var message = FillFamily(familyId, held, highestFirst: false);
            return SelectedCount == Recipe.MaterialCount
                ? ForgeSelectionResult.Success(message)
                : ForgeSelectionResult.Fail($"同族材料不足：还差 {Recipe.MaterialCount - SelectedCount} 件");
        }

        /// <summary>一键最高档：选一个能填满配方的族，再从最高档往下填。</summary>
        public ForgeSelectionResult AutoFillHighestTier(IReadOnlyDictionary<int, int> held)
        {
            if (Recipe == null) return ForgeSelectionResult.Fail("请先选择要打造的部位");

            var familyId = ResolveHighestTierFamily(held);
            if (familyId <= 0) return ForgeSelectionResult.Fail("没有哪个材料族能填满这个配方");

            Clear();
            var message = FillFamily(familyId, held, highestFirst: true);
            return SelectedCount == Recipe.MaterialCount
                ? ForgeSelectionResult.Success(message)
                : ForgeSelectionResult.Fail($"材料不足：还差 {Recipe.MaterialCount - SelectedCount} 件");
        }

        /// <summary>校验并生成预览。失败时返回 Ok=false + 原因；成功时字段可直接画右栏。</summary>
        public ForgePreviewData Preview(IReadOnlyDictionary<int, int> held)
        {
            var preview = new ForgePreviewData();
            if (Recipe == null)
            {
                preview.Message = "请先选择要打造的部位";
                return preview;
            }

            var check = ValidateHeld(held);
            if (!check.Ok)
            {
                preview.Message = check.Message;
                return preview;
            }

            var materials = new List<ForgeMaterialInput>(SelectedCount);
            foreach (var pair in _selected)
            {
                if (!ForgeCatalog.TryGetMaterial(pair.Key, out var material)) continue;
                for (var i = 0; i < pair.Value; i++) materials.Add(material);
            }

            var outcome = ForgeCore.Resolve(Recipe, Branch, materials, ForgeCatalog.GoldSets);
            preview.Ok = outcome.Ok;
            preview.Reject = (int)outcome.Reject;
            preview.Message = outcome.Reject == ForgeReject.NoDominantFamily
                ? DescribeDominantFamilyShortage()
                : outcome.Message;
            preview.TemplateId = outcome.TemplateId;
            preview.SetId = outcome.SetId;
            preview.SetName = ForgeCatalog.TryGetSet(outcome.SetId, out var set) ? set.Name : string.Empty;
            preview.Quality = outcome.Quality;
            preview.Element = outcome.Element;
            preview.ItemLevel = outcome.ItemLevel;
            preview.AffixCount = outcome.AffixCount;
            preview.RequireConstitution = outcome.Requirement.Constitution;
            preview.RequireAgility = outcome.Requirement.Agility;
            preview.RequireStrength = outcome.Requirement.Strength;
            preview.RequireIntelligence = outcome.Requirement.Intelligence;
            return preview;
        }

        /// <summary>提交给服务端的逐件模板 id（重复表示多件）。</summary>
        public List<int> BuildMaterialTemplateIds()
        {
            _materialBuffer.Clear();
            foreach (var pair in _selected)
            {
                for (var i = 0; i < pair.Value; i++) _materialBuffer.Add(pair.Key);
            }
            return new List<int>(_materialBuffer);
        }

        /// <summary>
        /// UI 展示名：族名 + 档位。服务端 ItemInfo.Name 缺失时才回退到这里；
        /// 旧版只写「金系材料·N档」，玩家看不出自己选的是哪一族，无法判断能否成型。
        /// </summary>
        public static string MaterialName(int templateId)
        {
            if (!ForgeCatalog.TryGetMaterial(templateId, out var material)) return $"#{templateId}";
            var familyName = ForgeCatalog.TryGetFamily(material.FamilyId, out var family)
                ? family.Name
                : $"{ElementName(material.Element)}系";
            return $"{familyName}·{material.Grade}档";
        }

        public static string ElementName(int element) => element switch
        {
            0 => "金",
            1 => "木",
            2 => "水",
            3 => "火",
            4 => "土",
            _ => "无属",
        };

        private ForgeSelectionResult ValidateHeld(IReadOnlyDictionary<int, int> held)
        {
            if (SelectedCount != RequiredCount)
                return ForgeSelectionResult.Fail($"材料数量不符：需要 {RequiredCount} 件，已选 {SelectedCount} 件");

            var rareCount = 0;
            foreach (var pair in _selected)
            {
                if (!IsMaterialTemplate(pair.Key) || !ForgeCatalog.TryGetMaterial(pair.Key, out var material))
                    return ForgeSelectionResult.Fail($"材料 #{pair.Key} 不属于可铸器的材料");

                held.TryGetValue(pair.Key, out var have);
                if (have < pair.Value)
                    return ForgeSelectionResult.Fail($"「{MaterialName(pair.Key)}」持有不足");

                if (material.Rare) rareCount++;
            }

            return rareCount > 1
                ? ForgeSelectionResult.Fail("一次打造最多使用 1 个稀有材料")
                : ForgeSelectionResult.Success();
        }

        private int CountRareSelected()
        {
            var count = 0;
            foreach (var pair in _selected)
            {
                if (ForgeCatalog.TryGetMaterial(pair.Key, out var material) && material.Rare) count++;
            }
            return count;
        }

        /// <summary>
        /// 把"没有材料族超过半数"翻译成玩家能操作的提示：给出当前最多的族、差几件。
        /// 内核的通用文案只说规则，不说这一手材料差在哪里。
        /// </summary>
        private string DescribeDominantFamilyShortage()
        {
            var counts = new Dictionary<int, int>();
            var samples = new Dictionary<int, int>();
            foreach (var pair in _selected)
            {
                if (!ForgeCatalog.TryGetMaterial(pair.Key, out var material)) continue;
                counts.TryGetValue(material.FamilyId, out var count);
                counts[material.FamilyId] = count + pair.Value;
                if (!samples.ContainsKey(material.FamilyId)) samples[material.FamilyId] = pair.Key;
            }

            var bestFamily = 0;
            var bestCount = 0;
            foreach (var pair in counts)
            {
                if (pair.Value > bestCount) { bestCount = pair.Value; bestFamily = pair.Key; }
            }

            var familyName = bestFamily > 0 && samples.TryGetValue(bestFamily, out var sample)
                && ForgeCatalog.TryGetMaterial(sample, out var familyMaterial)
                && ForgeCatalog.TryGetFamily(familyMaterial.FamilyId, out var family)
                ? family.Name
                : "同一材料族";
            var need = SelectedCount / 2 + 1;
            return $"材料族分散：最多「{familyName}」{bestCount}/{SelectedCount} 件，需超过半数（至少 {need} 件同族）才能成型";
        }

        private int ResolvePreferredFamily(IReadOnlyDictionary<int, int> held)
        {
            // 已选材料所属族优先，但必须真的能填满配方，否则回退到"能填满且档位最高"的族。
            foreach (var pair in _selected)
            {
                if (!ForgeCatalog.TryGetMaterial(pair.Key, out var material)) continue;
                if (FamilyFillableTotal(material.FamilyId, held) >= RequiredCount) return material.FamilyId;
            }
            return ResolveHighestTierFamily(held);
        }

        /// <summary>选一个"能填满本配方"且最高档最高的材料族；没有则返回 0。</summary>
        private int ResolveHighestTierFamily(IReadOnlyDictionary<int, int> held)
        {
            var totals = new Dictionary<int, int>();
            var maxGrades = new Dictionary<int, int>();
            foreach (var pair in held)
            {
                if (pair.Value <= 0) continue;
                if (!ForgeCatalog.TryGetMaterial(pair.Key, out var material)) continue;

                // 稀材一次最多 1 件：族内 3 档稀材不能算成 3 件可用量。
                totals[material.FamilyId] = FamilyFillableTotal(material.FamilyId, held);

                maxGrades.TryGetValue(material.FamilyId, out var grade);
                if (material.Grade > grade) maxGrades[material.FamilyId] = material.Grade;
            }

            var bestFamily = 0;
            var bestGrade = -1;
            var bestTotal = -1;
            foreach (var pair in totals)
            {
                if (pair.Value < RequiredCount) continue;
                maxGrades.TryGetValue(pair.Key, out var grade);
                if (grade > bestGrade || (grade == bestGrade && pair.Value > bestTotal))
                {
                    bestGrade = grade;
                    bestTotal = pair.Value;
                    bestFamily = pair.Key;
                }
            }
            return bestFamily;
        }

        /// <summary>一族里真正能用于同一次打造的数量：稀材最多计 1 件。</summary>
        private static int FamilyFillableTotal(int familyId, IReadOnlyDictionary<int, int> held)
        {
            var total = 0;
            var rareUsed = false;
            foreach (var pair in held)
            {
                if (pair.Value <= 0) continue;
                if (!ForgeCatalog.TryGetMaterial(pair.Key, out var material)) continue;
                if (material.FamilyId != familyId) continue;

                if (material.Rare)
                {
                    if (rareUsed) continue;
                    rareUsed = true;
                    total += 1;
                    continue;
                }
                total += pair.Value;
            }
            return total;
        }

        private string FillFamily(int familyId, IReadOnlyDictionary<int, int> held, bool highestFirst)
        {
            var entries = new List<(int templateId, int grade, int count, bool rare)>();
            foreach (var pair in held)
            {
                if (pair.Value <= 0) continue;
                if (!ForgeCatalog.TryGetMaterial(pair.Key, out var material)) continue;
                if (material.FamilyId != familyId) continue;
                entries.Add((pair.Key, material.Grade, pair.Value, material.Rare));
            }

            entries.Sort((a, b) => highestFirst ? b.grade.CompareTo(a.grade) : a.grade.CompareTo(b.grade));

            var remaining = Recipe!.MaterialCount;
            var used = 0;
            var rareUsed = false;
            foreach (var entry in entries)
            {
                if (remaining <= 0) break;
                var take = Math.Min(entry.count, remaining);
                if (entry.rare)
                {
                    if (rareUsed) continue;
                    rareUsed = true;
                    take = 1;
                }
                _selected[entry.templateId] = take;
                remaining -= take;
                used += take;
            }

            return used > 0 ? $"已选 {used} 件" : "没有可用材料";
        }
    }
}
