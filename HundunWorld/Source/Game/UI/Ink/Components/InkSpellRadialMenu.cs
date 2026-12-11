using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.Combat.Skills;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Components
{
    /// <summary>
    /// 法术轮盘（C-RADIAL-MENU@1）：长按术法键后在其周围展开该法术的 4 个秘法，
    /// 上下左右固定映射 tier 1..4。指针落在扇区上松开即选中，原地松开或方向未知按默认索引。
    /// <para>
    /// 只负责选与画，施放交给 <c>ActionBarService</c> 的既有链路；本组件不新增战斗协议。
    /// </para>
    /// </summary>
    public sealed class InkSpellRadialMenu : ContainerControl
    {
        /// <summary>固定 4 扇区：tier 1..4 → 上/右/下/左。</summary>
        private const int SectorCount = 4;

        /// <summary>控件半宽（像素），圆盘最外圈半径。</summary>
        private const float OuterRadius = 148f;

        /// <summary>扇区按钮圆心距盘心的距离。</summary>
        private const float RingRadius = 98f;

        /// <summary>扇区按钮半径。</summary>
        private const float ButtonRadius = 34f;

        /// <summary>中央圆半径。</summary>
        private const float CenterRadius = 44f;

        private const float BorderThickness = 1.5f;

        private readonly List<SkillConfig> _variants = new List<SkillConfig>();

        private int _spellSkillId;
        private int _defaultIndex;
        private int _hoverIndex = -1;
        private string _centerGlyph = "术";

        /// <summary>选中扇区后触发，参数为变体 skill_id（父法术不会经此事件施放）。</summary>
        public event Action<int> MifaChosen;

        public bool IsOpen { get; private set; }

        public InkSpellRadialMenu()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Visible = false;
            Size = new Float2(OuterRadius * 2f, OuterRadius * 2f);
        }

        /// <summary>打开轮盘。<paramref name="mifaVariants"/> 按 tier 升序落到 4 个扇区。</summary>
        public void Open(int spellSkillId, IReadOnlyList<SkillConfig> mifaVariants, int defaultIndex)
        {
            _variants.Clear();
            if (mifaVariants != null)
            {
                for (int i = 0; i < mifaVariants.Count; i++)
                {
                    if (mifaVariants[i] != null)
                        _variants.Add(mifaVariants[i]);
                }
            }
            _variants.Sort((a, b) => a.Tier.CompareTo(b.Tier));
            if (_variants.Count > SectorCount)
                _variants.RemoveRange(SectorCount, _variants.Count - SectorCount);

            _spellSkillId = spellSkillId;
            _defaultIndex = _variants.Count == 0 ? 0 : Mathf.Clamp(defaultIndex, 0, _variants.Count - 1);
            _hoverIndex = -1;

            var parent = SkillDatabase.GetSkill(spellSkillId);
            string parentName = WuxingSkillTree.DisplayNameOf(parent);
            _centerGlyph = string.IsNullOrEmpty(parentName) ? "术" : parentName.Substring(0, 1);

            Visible = true;
            IsOpen = true;
        }

        public void Close()
        {
            IsOpen = false;
            Visible = false;
            _hoverIndex = -1;
        }

        /// <summary>外部每帧喂入指针（本控件局部坐标），刷新悬停扇区。</summary>
        public void SetPointer(Float2 localPoint) => _hoverIndex = HitTest(localPoint);

        /// <summary>
        /// 松手提交：命中扇区取该扇区，否则（原地松开 / 未知方向）按默认索引。
        /// 选中后先收起再发事件，订阅方在事件里可以安全地再开一次轮盘。
        /// </summary>
        public void CommitAt(Float2 localPoint)
        {
            if (!IsOpen || _variants.Count == 0)
            {
                Close();
                return;
            }

            int index = HitTest(localPoint);
            if (index < 0) index = _defaultIndex;
            index = Mathf.Clamp(index, 0, _variants.Count - 1);
            int skillId = _variants[index].SkillId;

            Close();
            MifaChosen?.Invoke(skillId);
        }

        /// <summary>命中扇区索引（0..3），不在任何按钮上返回 -1。</summary>
        public int HitTest(Float2 localPoint)
        {
            var center = CenterOf();
            for (int i = 0; i < SectorCount; i++)
                if (Distance(SectorCenter(center, i), localPoint) <= ButtonRadius + 6f)
                    return i;
            return -1;
        }

        /// <inheritdoc />
        public override void Draw()
        {
            if (!IsOpen || Width <= 0f || Height <= 0f)
                return;

            var center = CenterOf();

            // 1. 半透明墨底：让轮盘从战场里浮出来，又不遮死背后的血条与目标
            var edge = new Color(InkWashTheme.Abyss.R, InkWashTheme.Abyss.G, InkWashTheme.Abyss.B, 0.6f);
            InkRenderHelper.FillRadialGradient(center, OuterRadius, InkWashTheme.BaseTertiary, edge, 18);
            InkRenderHelper.DrawCircle(center, OuterRadius, InkWashTheme.BorderGoldSubtle, BorderThickness);

            // 2. 中央：父法术名首字，标示这是哪一门的轮盘
            InkRenderHelper.FillCircle(center, CenterRadius, InkWashTheme.BaseDefault);
            InkRenderHelper.DrawCircle(center, CenterRadius, InkWashTheme.BorderGoldBright, BorderThickness);
            DrawCenteredText(_centerGlyph, center, new Float2(CenterRadius * 2f, CenterRadius * 2f),
                InkWashTheme.FontRole.Heading, 14f, InkWashTheme.TextGold);

            // 3. 4 扇区按钮：有数据的亮、空的暗，默认索引加一圈亮金
            for (int i = 0; i < SectorCount; i++)
                DrawSector(center, i);
        }

        private void DrawSector(Float2 center, int index)
        {
            var buttonCenter = SectorCenter(center, index);
            bool hasSkill = index < _variants.Count;
            bool hovered = hasSkill && index == _hoverIndex;
            bool isDefault = hasSkill && index == _defaultIndex;

            Color fill = !hasSkill ? InkWashTheme.BaseSecondary
                : hovered ? Color.Lerp(InkWashTheme.BaseElevated, InkWashTheme.GoldDeep, 0.45f)
                : InkWashTheme.BaseElevated;
            InkRenderHelper.FillCircle(buttonCenter, ButtonRadius, fill);

            if (hasSkill)
            {
                var tint = ElementTint(_variants[index].Element);
                InkRenderHelper.DrawCircle(buttonCenter, ButtonRadius, isDefault ? InkWashTheme.GoldBright : tint,
                    isDefault ? BorderThickness * 2f : BorderThickness);
            }
            else
            {
                InkRenderHelper.DrawCircle(buttonCenter, ButtonRadius, InkWashTheme.BorderGoldSubtle, BorderThickness);
            }

            if (!hasSkill)
            {
                DrawCenteredText("—", buttonCenter, new Float2(ButtonRadius * 2f, ButtonRadius * 2f),
                    InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextDisabled);
                return;
            }

            var cfg = _variants[index];
            DrawCenteredText(Shorten(WuxingSkillTree.DisplayNameOf(cfg), "秘法"), buttonCenter,
                new Float2(ButtonRadius * 2f, ButtonRadius * 2f),
                InkWashTheme.FontRole.Body, 12f,
                hovered ? InkWashTheme.TextDefault : InkWashTheme.TextSecondary);

            // 左上角 tier 序号：轮盘的方位就是"第几式"的可视化
            var badgeRect = new Rectangle(
                buttonCenter.X - ButtonRadius, buttonCenter.Y - ButtonRadius,
                ButtonRadius * 2f, ButtonRadius * 2f);
            DrawTextInRect((cfg.Tier > 0 ? cfg.Tier : index + 1).ToString(), badgeRect,
                InkWashTheme.FontRole.Number, 11f, InkWashTheme.TextGold,
                TextAlignment.Near, TextAlignment.Near);
        }

        private static void DrawCenteredText(string text, Float2 center, Float2 size,
            InkWashTheme.FontRole role, float sizePx, Color color)
        {
            var rect = new Rectangle(center.X - size.X * 0.5f, center.Y - size.Y * 0.5f, size.X, size.Y);
            DrawTextInRect(text, rect, role, sizePx, color, TextAlignment.Center, TextAlignment.Center);
        }

        private static void DrawTextInRect(string text, Rectangle rect, InkWashTheme.FontRole role,
            float sizePx, Color color, TextAlignment horizontal, TextAlignment vertical)
        {
            var font = InkRenderHelper.GetFontRef(role, sizePx).GetFont();
            if (font == null || string.IsNullOrEmpty(text)) return;
            Render2D.DrawText(font, text, rect, color, horizontal, vertical, TextWrapping.NoWrap);
        }

        private Float2 CenterOf() => new Float2(Width * 0.5f, Height * 0.5f);

        private static Float2 SectorCenter(Float2 center, int index)
        {
            // 起始角 -90°（正上方），每扇区顺时针 90°：tier1 上、tier2 右、tier3 下、tier4 左
            float angle = -Mathf.Pi * 0.5f + index * Mathf.Pi * 0.5f;
            return center + new Float2(Mathf.Cos(angle) * RingRadius, Mathf.Sin(angle) * RingRadius);
        }

        private static float Distance(Float2 a, Float2 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        private static string Shorten(string text, string fallback)
        {
            if (string.IsNullOrEmpty(text)) return fallback;
            return text.Length <= 2 ? text : text.Substring(0, 2);
        }

        private static Color ElementTint(string element) => element switch
        {
            "Metal" => InkWashTheme.ElementMetal,
            "Wood" => InkWashTheme.ElementWood,
            "Water" => InkWashTheme.ElementWater,
            "Fire" => InkWashTheme.ElementFire,
            "Earth" => InkWashTheme.ElementEarth,
            _ => InkWashTheme.GoldPrimary,
        };
    }
}