using FlaxEngine;
using Game.Character.Attributes;
using Game.Equipment.Material;
using HundunWorld.Game.Equipment;
using HundunWorld.Game.Combat.Skills;
using System.Collections.Generic;
using Horizon.Game.Sim.Items;

namespace HundunWorld.Game.Inventory
{
    /// <summary>
    /// 物品大类（目录解析结果，与 UI 筛选/按钮启用态一一对应）。
    /// </summary>
    public enum ItemKind
    {
        Unknown = 0,
        Equipment = 1,
        Consumable = 2,
        Material = 3,
        Quest = 4,
        Gem = 5,
        /// <summary>秘籍：与服务端 item_type=6 同序，研读后习得技能。</summary>
        Book = 6,
    }

    /// <summary>
    /// 统一的物品展示定义：由模板 ID 解析出的名称/图标字/类型/槽位/品质/效果等。
    /// 纯只读数据，由 <see cref="ItemCatalog.Resolve"/> 产出。
    /// </summary>
    public sealed class ItemDefinition
    {
        public int TemplateId;
        public string Name = "神秘物品";
        public string Glyph = "？";
        /// <summary>类型显示名：武器 / 防具 / 饰品 / 背包 / 丹药 / 材料 / 未知。</summary>
        public string TypeName = "未知";
        public ItemKind Kind = ItemKind.Unknown;
        public EquipmentSlot? EquipSlot;
        /// <summary>0..6，与 InkWashTheme.InkQuality 序数一致（5=神器、6=神话）。</summary>
        public int Quality;
        public string Description = "";
        /// <summary>装备开放宝石孔数（品质+1，夹 1..5）；非装备为 0。</summary>
        public int GemSlots;
        /// <summary>详情/Tooltip 属性行（标签+值）。</summary>
        public List<(string Label, string Value)> Stats = new List<(string, string)>();

        /// <summary>
        /// 内核 <c>ItemCore.BuildTooltip</c> 生成、随内容表导出的权威 tooltip 行（kind + 完整文本）。
        /// <para>
        /// <see cref="Stats"/> 只承载 <c>base_attributes</c>（常常仅一条攻击力）；伤害范围/护甲/格挡/
        /// 等级需求/售价都只在这份行里。详情弹窗必须优先逐行展示它，否则看起来就是"属性显示不全"。
        /// </para>
        /// </summary>
        public List<(string Kind, string Text)> TooltipLines = new List<(string Kind, string Text)>();

        /// <summary>
        /// 材料四通道（攻 / 防 / 五行亲和 / 生命），来自内容表 <c>stats</c> 的
        /// Attack(6) / Defense(7) / MaxHealth(14) / *Affinity(36–40)。
        /// <para>
        /// 单一 <see cref="Stats"/> 列表只能给 tooltip 拼字符串，合成页要拿数值算
        /// 「升阶前后」对比，所以这里单独留结构化字段。非材料或内容表未导出属性时为 0，
        /// 调用方必须用 <see cref="HasMaterialAttributes"/> 判断，不要显示"四个零"。
        /// </para>
        /// </summary>
        public int MaterialAttack;
        public int MaterialDefense;
        public int MaterialAffinity;
        public int MaterialHealth;

        /// <summary>是否读到了四通道属性（全 0 视为没读到）。</summary>
        public bool HasMaterialAttributes =>
            MaterialAttack > 0 || MaterialDefense > 0 || MaterialAffinity > 0 || MaterialHealth > 0;
        /// <summary>五行名（金/木/水/火/土），无则 null。</summary>
        public string Element;
        public Color ElementColor;
        /// <summary>宝石的结构化五行元素（仅宝石有值），供属性聚合桥计入角色五行。</summary>
        public WuxingElement? GemElement;
        /// <summary>单颗宝石的五行亲和加成值（仅宝石有值）。</summary>
        public int GemAffinityBonus;
        public float HpRestore;
        public float EnergyRestore;

        /// <summary>秘籍所教技能 id（非秘籍为 0）。技能栏/技能树用它反查 <c>SkillDatabase</c>。</summary>
        public int TeachesSkillId;

        /// <summary>套装 id（0=无）。来自编辑器导出的内容表；硬编码目录里通常为 0。</summary>
        public int SetId;

        /// <summary>套装名（SetId=0 时为空）。物品详情用它显示"套装效果"。</summary>
        public string SetName = "";

        /// <summary>E4：装备条件（来自导出表 levelRequire / require*；0 = 无门槛）。</summary>
        public int LevelRequire;
        public int RequireStrength;
        public int RequireAgility;
        public int RequireConstitution;
        public int RequireIntelligence;

        /// <summary>是否存在任一装备条件（门槛全 0 时不展示条件块）。</summary>
        public bool HasRequirements =>
            LevelRequire > 0 || RequireStrength > 0 || RequireAgility > 0
            || RequireConstitution > 0 || RequireIntelligence > 0;

        public bool IsEquippable => Kind == ItemKind.Equipment && EquipSlot.HasValue;
        public bool IsUsable => Kind == ItemKind.Consumable || Kind == ItemKind.Book;
        public bool IsGem => Kind == ItemKind.Gem;
        public bool IsBook => Kind == ItemKind.Book;
    }

    /// <summary>
    /// 客户端物品模板目录：把服务端背包里只有编号的 TemplateId 解析成可渲染、可判定的定义。
    /// <para>
    /// 解析顺序：<b>消耗品表 → 装备表 → 材料表 → 未知回退</b>。
    /// 材料表曾用 10001/20001… 与装备同号（所以"装备优先"是必须的），
    /// 现已整体迁到 <c>700001..700041</c> 段（段即语义，与秘籍 <c>800000+技能id</c> 同构），
    /// 两侧不再重叠；<c>scripts/sql/015_seed_material_item_templates.sql</c> 是这份表的入库来源，
    /// 改材料要代码与种子一起改。掉落产生的无法解析 ID 回退为"未知"占位，不允许穿戴/使用。
    /// </para>
    /// </summary>
    public static class ItemCatalog
    {
        private static readonly Dictionary<int, ItemDefinition> _cache = new Dictionary<int, ItemDefinition>();
        private static bool _consumablesRegistered;

        /// <summary>金创药模板 ID（新手种子物品）。</summary>
        public const int HealingSalveTemplateId = 50001;
        /// <summary>回气丹模板 ID。</summary>
        public const int EnergyPillTemplateId = 50002;

        /// <summary>五行宝石模板 ID（金/木/水/火/土）。</summary>
        public const int GemMetalId = 60001;
        public const int GemWoodId = 60002;
        public const int GemWaterId = 60003;
        public const int GemFireId = 60004;
        public const int GemEarthId = 60005;

        /// <summary>服务端 ItemInfo.Gems 里空槽的约定值，客户端与服务端一致。</summary>
        public const int EmptyGemSlot = -1;

        /// <summary>装备开放孔数上限（与 <c>InventoryGrain.MaxGemSlots</c> 对齐）。</summary>
        public const int MaxGemSlots = 5;

        /// <summary>秘籍物品模板 id 起始段：秘籍 id = 本值 + 它所教的技能 id（与服务端种子一致）。</summary>
        public const int BookIdBase = 800000;

        /// <summary>解析模板 ID；永不返回 null，未注册物品返回 Unknown 定义。</summary>
        public static ItemDefinition Resolve(int templateId)
        {
            // 物品编辑器导出的内容表优先（逐条覆盖）：命中即返回，未命中走下面的硬编码链。
            // 这样"编辑器改过的物品"立刻生效，而编辑器没管过的物品行为零变化。
            if (ItemCatalogOverlay.TryResolve(templateId, out var overlayDefinition))
                return overlayDefinition;

            EnsureConsumables();
            if (_cache.TryGetValue(templateId, out var cached))
                return cached;

            var def = Build(templateId);
            _cache[templateId] = def;
            return def;
        }

        /// <summary>清空解析缓存（编辑器重新导出内容表后调用）。</summary>
        public static void InvalidateCache() => _cache.Clear();

        private static void EnsureConsumables()
        {
            if (_consumablesRegistered) return;
            _consumablesRegistered = true;

            RegisterGem(GemMetalId, "金锐珠", WuxingElement.Metal);
            RegisterGem(GemWoodId, "木灵珠", WuxingElement.Wood);
            RegisterGem(GemWaterId, "水华珠", WuxingElement.Water);
            RegisterGem(GemFireId, "赤焰珠", WuxingElement.Fire);
            RegisterGem(GemEarthId, "厚土珠", WuxingElement.Earth);

            _cache[HealingSalveTemplateId] = new ItemDefinition
            {
                TemplateId = HealingSalveTemplateId,
                Name = "金创药",
                Glyph = "药",
                TypeName = "丹药",
                Kind = ItemKind.Consumable,
                Quality = 2,
                Description = "外伤圣药，服用后恢复 300 点生命。",
                HpRestore = 300f,
                Stats = { ("效果", "生命 +300") },
            };
            _cache[EnergyPillTemplateId] = new ItemDefinition
            {
                TemplateId = EnergyPillTemplateId,
                Name = "回气丹",
                Glyph = "丹",
                TypeName = "丹药",
                Kind = ItemKind.Consumable,
                Quality = 2,
                Description = "培元固本，服用后恢复 200 点内力。",
                EnergyRestore = 200f,
                Stats = { ("效果", "内力 +200") },
            };
        }

        private static void RegisterGem(int templateId, string name, WuxingElement element)
        {
            _cache[templateId] = new ItemDefinition
            {
                TemplateId = templateId,
                Name = name,
                Glyph = ElementName(element) ?? "珠",
                TypeName = "宝石",
                Kind = ItemKind.Gem,
                Quality = 3,
                Description = $"五行属{ElementName(element)}的宝石，镶嵌后提升对应五行亲和 {GemAffinityPerGem} 点。",
                Element = ElementName(element),
                ElementColor = ElementColor(element),
                GemElement = element,
                GemAffinityBonus = GemAffinityPerGem,
                Stats = { ($"{ElementName(element)}亲和", "+" + GemAffinityPerGem) },
            };
        }

        /// <summary>单颗宝石的五行亲和加成（展示与属性聚合共用同一常量）。</summary>
        public const int GemAffinityPerGem = 20;

        private static ItemDefinition Build(int templateId)
        {
            if (templateId >= BookIdBase)
                return FromBook(templateId);

            var equipment = EquipmentDatabase.GetEquipment(templateId);
            if (equipment != null)
                return FromEquipment(equipment);

            var material = MaterialDatabase.GetMaterial(templateId);
            if (material != null)
                return FromMaterial(material);

            return new ItemDefinition { TemplateId = templateId };
        }

        /// <summary>
        /// 秘籍物品：模板 id = <see cref="BookIdBase"/> + 技能 id（由技能树种子约定，见
        /// docs/SKILL_WUXING_TREE_DESIGN.md §7.2）。名字与阶境都反查技能目录，不再另立一份表，
        /// 免得技能和秘籍两处各改一半。
        /// </summary>
        private static ItemDefinition FromBook(int templateId)
        {
            int skillId = templateId - BookIdBase;
            var skill = HundunWorld.Game.Combat.Skills.SkillDatabase.GetSkill(skillId);

            int grade = skill?.Grade ?? 0;
            int stage = skill?.GradeStage ?? 0;
            string bookKind = stage >= 3 ? "传承玉简" : stage == 2 ? "残卷" : "秘籍";
            // 显示名走简化口径（末段招名），全名只留给动画/存档身份：
            // 内容表缺失时也不能把「金·青锋三式·启锋·秘籍」这种全名漏到界面上。
            string skillDisplayName = skill != null
                ? SkillDisplayNameRules.Pick(skill.DisplayName, skill.SkillName)
                : null;

            var def = new ItemDefinition
            {
                TemplateId = templateId,
                Name = skillDisplayName != null ? $"{skillDisplayName}{bookKind}" : "无名残页",
                Glyph = stage >= 3 ? "简" : stage == 2 ? "卷" : "籍",
                TypeName = "秘籍",
                Kind = ItemKind.Book,
                Quality = BookQuality(grade),
                Description = skill?.Description ?? "",
                TeachesSkillId = skillId,
            };

            if (skill != null)
            {
                def.Stats.Add(("所教技能", skillDisplayName));
                if (grade > 0)
                    def.Stats.Add(("阶位", $"{GradeName(grade)}阶·{StageName(stage)}境"));
                def.Stats.Add(("研习等级", $"{skill.RequiredLevel}"));
                if (skill.EnergyCost > 0f) def.Stats.Add(("施放耗气", skill.EnergyCost.ToString("0.#")));
            }
            else
            {
                def.Stats.Add(("状态", "目录里查无此技，需等服务端技能模板下行"));
            }
            return def;
        }

        private static string GradeName(int grade) => grade switch
        {
            1 => "白", 2 => "黄", 3 => "玄", 4 => "地", 5 => "天", 6 => "道", 7 => "混沌",
            _ => "未知",
        };

        private static string StageName(int stage) => stage switch
        {
            1 => "初", 2 => "中", 3 => "极",
            _ => "未知",
        };

        private static ItemDefinition FromEquipment(EquipmentData equipment)
        {
            var slot = equipment.Slot;
            bool weapon = equipment.Type == EquipmentType.Weapon;
            bool handSlot = slot == EquipmentSlot.RightHand || slot == EquipmentSlot.LeftHand;

            var def = new ItemDefinition
            {
                TemplateId = equipment.Id,
                Name = equipment.Name,
                Glyph = SlotGlyph(slot),
                TypeName = TypeDisplayName(equipment.Type, slot),
                Kind = ItemKind.Equipment,
                EquipSlot = slot,
                Quality = ItemQualityChain.Clamp(equipment.Quality),
                Description = equipment.Description ?? "",
                // 孔数规则：品质+1（普通1孔 … 传说5孔），上限与 ItemCatalog.MaxGemSlots 一致。
                GemSlots = equipment.Type == EquipmentType.Weapon || equipment.Type == EquipmentType.Body ||
                           equipment.Type == EquipmentType.Accessory
                    ? ClampSlots(equipment.Quality + 1)
                    : 0,
            };

            // E5 去数值化：硬编码装备表只保留表现元数据，属性/五行/门槛由导出表（client_items.json）
            // 与服务端权威汇总提供；本回退分支不再自造数值行与五行元素。
            return def;
        }

        private static ItemDefinition FromMaterial(MaterialData material)
        {
            int quality = material.Tier switch
            {
                MaterialTier.Basic => 0,
                MaterialTier.Intermediate => 1,
                MaterialTier.Advanced => 2,
                _ => 3,
            };
            var def = new ItemDefinition
            {
                TemplateId = material.MaterialId,
                Name = material.MaterialName,
                Glyph = GlyphOf(material.MaterialName, "材"),
                TypeName = "材料",
                Kind = ItemKind.Material,
                Quality = quality,
                Description = material.Description ?? "",
            };
            def.Element = ElementName(material.Element);
            def.ElementColor = MaterialElementColor(material.Element);
            return def;
        }

        // ── 显示映射 ──────────────────────────────────────────────

        private static string SlotGlyph(EquipmentSlot slot) => slot switch
        {
            EquipmentSlot.Head => "头",
            EquipmentSlot.Neck => "链",
            EquipmentSlot.Shoulder => "肩",
            EquipmentSlot.Back => "披",
            EquipmentSlot.Body => "衣",
            EquipmentSlot.Waist => "腰",
            EquipmentSlot.Legs => "腿",
            EquipmentSlot.Feet => "脚",
            EquipmentSlot.RightHand => "武",
            EquipmentSlot.LeftHand => "副",
            EquipmentSlot.RightRing => "戒",
            EquipmentSlot.LeftRing => "戒",
            EquipmentSlot.RightWrist => "腕",
            EquipmentSlot.LeftWrist => "腕",
            EquipmentSlot.Face => "面",
            EquipmentSlot.Appearance => "装",
            _ => "？",
        };

        private static string TypeDisplayName(EquipmentType type, EquipmentSlot slot) => type switch
        {
            EquipmentType.Weapon => "武器",
            EquipmentType.Bag => "背包",
            EquipmentType.Appearance => "外观",
            EquipmentType.Body => slot == EquipmentSlot.Body || slot == EquipmentSlot.Legs ||
                                  slot == EquipmentSlot.Feet || slot == EquipmentSlot.Head ||
                                  slot == EquipmentSlot.Face ? "防具" : "防具",
            _ => "饰品",
        };

        /// <summary>槽位显示名（空槽 Tooltip 占位用）。</summary>
        public static string SlotDisplayName(EquipmentSlot slot) => slot switch
        {
            EquipmentSlot.Head => "头部",
            EquipmentSlot.Neck => "颈部",
            EquipmentSlot.Shoulder => "肩部",
            EquipmentSlot.Back => "背部",
            EquipmentSlot.Body => "身体",
            EquipmentSlot.Waist => "腰部",
            EquipmentSlot.Legs => "腿部",
            EquipmentSlot.Feet => "脚部",
            EquipmentSlot.RightHand => "主手",
            EquipmentSlot.LeftHand => "副手",
            EquipmentSlot.RightRing => "右戒指",
            EquipmentSlot.LeftRing => "左戒指",
            EquipmentSlot.RightWrist => "右手腕",
            EquipmentSlot.LeftWrist => "左手腕",
            EquipmentSlot.Face => "面部",
            EquipmentSlot.Appearance => "外观",
            _ => "槽位",
        };

        private static string ElementName(WuxingElement element) => element switch
        {
            WuxingElement.Metal => "金",
            WuxingElement.Wood => "木",
            WuxingElement.Water => "水",
            WuxingElement.Fire => "火",
            WuxingElement.Earth => "土",
            _ => null,
        };

        private static Color ElementColor(WuxingElement element) => element switch
        {
            WuxingElement.Metal => new Color(1f, 0.84f, 0f),
            WuxingElement.Wood => new Color(0f, 0.7f, 0.2f),
            WuxingElement.Water => new Color(0f, 0.5f, 1f),
            WuxingElement.Fire => new Color(1f, 0.25f, 0f),
            _ => new Color(0.8f, 0.6f, 0.2f),
        };

        private static Color MaterialElementColor(WuxingElement element) => ElementColor(element);

        private static string GlyphOf(string name, string fallback)
        {
            if (string.IsNullOrEmpty(name)) return fallback;
            return name.Substring(0, 1);
        }

        private static int ClampSlots(int slots)
            => slots < 1 ? 1 : (slots > MaxGemSlots ? MaxGemSlots : slots);

        /// <summary>
        /// 秘籍品阶（0..4）→ 九档品质。旧口径里 3=史诗(紫)、4=传说(橙)，
        /// 九档后紫是 4、橙是 7——直接当档位用会让最高级秘籍从"橙"掉成"紫"。
        /// </summary>
        internal static int BookQuality(int grade) => grade switch
        {
            <= 0 => ItemQualityChain.MinQuality,
            1 => 1,
            2 => 2,
            3 => 4,
            _ => 7,
        };
    }
}
