using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Combat.Skills;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.Ink.ActionBar;
using HundunWorld.Game.UI.StyleSystem;
using Hud = global::Game.UI.HUD;

namespace HundunWorld.Game.UI.Ink.Components
{
    /// <summary>
    /// 技能栏槽网格。按世代渲染组成：
    /// 4 个固定动作槽（轻/重/格挡/闪避）+ <c>SlotCaps(era).Active</c> 个武学槽
    /// + 心法 / 绝学 / 轻功槽；仙侠期以上再追加 4 个术法槽（key_slot 4..7，长按展开秘法轮盘）。
    /// 动作槽恒 4，不随世代增减；武学槽随阶段增长。
    /// 槽位使用稳定的索引区间，<see cref="SetCooldown"/> / <see cref="SetSkillIcon"/> 的索引不随阶段变化。
    /// </summary>
    public class InkSkillSlotGrid : ContainerControl
    {
        /// <summary>常规槽位尺寸（像素）</summary>
        private const float SlotSize = 56f;

        /// <summary>常规槽位间距（像素）</summary>
        private const float SlotGap = 8f;

        /// <summary>槽位边框厚度</summary>
        private const float BorderThickness = 1f;

        /// <summary>冷却扇形分段数</summary>
        private const int SectorSegments = 32;

        /// <summary>圆形边框分段数</summary>
        private const int CircleSegments = 48;

        // 稳定槽位索引分区。动作槽 4 个恒在；武学/心法/绝学/轻功按世代启用前 N 个。
        private const int ActionBase = 0;
        private const int ActionCount = 4;
        private const int MartialBase = 4;
        private const int MaxMartial = 10;
        private const int HeartBase = 14;
        private const int MaxHeart = 2;
        private const int UltimateBase = 16;
        private const int MaxUltimate = 2;
        private const int LightnessBase = 18;
        private const int MaxLightness = 1;
        private const int SpellBase = 19;
        private const int MaxSpell = 4;
        private const int MaxSlots = SpellBase + MaxSpell;

        /// <summary>术法槽长按阈值（秒）：达到即展开秘法轮盘，未达到按短按施放默认秘法。</summary>
        private const float LongPressSeconds = 0.15f;

        /// <summary>仙侠期（含）以上才渲染术法槽。客户端不引用 Orleans，世代统一用 int 比较。</summary>
        private const int XianxiaEra = 3;

        private const int SpellKeySlotMin = 4;
        private const int SpellKeySlotMax = 7;

        /// <summary>凡人修仙期（含）以上才渲染道纹环（C-DAOWEN-RING-UI@1）。</summary>
        private const int ImmortalEra = 4;

        /// <summary>各槽位的冷却进度（0=无冷却，1=冷却中），按稳定索引寻址。</summary>
        private readonly float[] _cooldowns = new float[MaxSlots];

        /// <summary>各槽位的技能图标资产（可为 null），按稳定索引寻址。</summary>
        private readonly Texture[] _icons = new Texture[MaxSlots];

        private SkillEra _era = SkillEra.Flesh;

        private readonly List<SlotSpec> _layout = new List<SlotSpec>();

        private InkSpellRadialMenu _radial;

        /// <summary>道纹环（凡人修仙期 HUD 集成），作为子控件常驻、默认隐藏。</summary>
        private InkDaoMarkRing _daoRing;

        /// <summary>过渡事件提示横幅（HUD 集成），作为子控件常驻、由 SetTransitionState 驱动显隐。</summary>
        private readonly InkTransitionBanner _transitionBanner;

        /// <summary>正在按住的术法槽在 <see cref="_layout"/> 中的序号（-1 = 无）。</summary>
        private int _pressedLayout = -1;
        private float _pressStartedAt;
        private bool _longPressFired;
        private float _tabHeldSeconds;
        private bool _tabFired;

        /// <summary>渲染用槽位描述：稳定索引 + 标签 + 是否为心法/绝学/轻功特殊槽 + 术法槽的父法术 id。</summary>
        private readonly struct SlotSpec
        {
            public readonly int Index;
            public readonly string Label;
            public readonly bool Special;

            /// <summary>术法槽绑定的父法术 skill_id（0 = 非术法槽）。</summary>
            public readonly int SpellSkillId;

            public SlotSpec(int index, string label, bool special, int spellSkillId = 0)
            {
                Index = index;
                Label = label;
                Special = special;
                SpellSkillId = spellSkillId;
            }
        }

        /// <summary>构造函数：按当前世代计算布局并设置控件尺寸；秘法轮盘作为子控件常驻、默认隐藏。</summary>
        public InkSkillSlotGrid()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            _radial = new InkSpellRadialMenu { AnchorPreset = AnchorPresets.TopLeft };
            _radial.MifaChosen += OnMifaChosen;
            AddChild(_radial);

            _daoRing = new InkDaoMarkRing { AnchorPreset = AnchorPresets.TopLeft };
            _daoRing.LawKeyPressed += OnLawKeyPressed;
            AddChild(_daoRing);

            _transitionBanner = new InkTransitionBanner { AnchorPreset = AnchorPresets.TopLeft };
            AddChild(_transitionBanner);

            RebuildLayout();
        }

        /// <summary>设置当前世代，重新计算技能栏组成与控件尺寸。</summary>
        public void SetEra(SkillEra era)
        {
            if (_era == era) return;
            _era = era;
            RebuildLayout();
            UpdateDaoRingVisibility();
        }

        /// <summary>设置槽位冷却进度（按稳定索引寻址）。</summary>
        public void SetCooldown(int slotIndex, float progress)
        {
            if (slotIndex < 0 || slotIndex >= _cooldowns.Length)
                return;
            _cooldowns[slotIndex] = Mathf.Clamp(progress, 0f, 1f);
        }

        /// <summary>设置槽位技能图标（按稳定索引寻址，传 null 清除图标）。</summary>
        public void SetSkillIcon(int slotIndex, Texture icon)
        {
            if (slotIndex < 0 || slotIndex >= _icons.Length)
                return;
            _icons[slotIndex] = icon;
        }

        /// <inheritdoc />
        public override void Draw()
        {
            if (!Visible || Width <= 0f || Height <= 0f)
                return;

            float y = (Height - SlotSize) * 0.5f;
            for (int i = 0; i < _layout.Count; i++)
            {
                var slot = _layout[i];
                float x = i * (SlotSize + SlotGap);
                var center = new Float2(x + SlotSize * 0.5f, y + SlotSize * 0.5f);
                DrawSlot(center, SlotSize * 0.5f, _cooldowns[slot.Index], _icons[slot.Index],
                    slot.Label, slot.Special, slot.SpellSkillId);
            }
        }

        /// <summary>绘制单个技能槽。术法槽另画玉色描边与左上角预设序号。</summary>
        private void DrawSlot(Float2 center, float radius, float cooldown, Texture icon,
            string hotkey, bool special, int spellSkillId)
        {
            if (radius <= 0f)
                return;

            // 1. 圆形墨色背景（BaseTertiary）；术法槽用偏青的底色把它和武学槽分开
            InkRenderHelper.FillCircle(center, radius,
                spellSkillId > 0 ? InkWashTheme.InkCyanSecondary : InkWashTheme.BaseTertiary);

            // 2. 图标（居中，占槽位约 70%）
            if (icon != null && icon.IsLoaded)
            {
                var texture = icon as Texture;
                if (texture != null)
                {
                    float iconSize = radius * 1.4f;
                    var iconRect = new Rectangle(
                        center.X - iconSize * 0.5f,
                        center.Y - iconSize * 0.5f,
                        iconSize, iconSize);
                    Render2D.DrawTexture(texture, iconRect, Color.White);
                }
            }

            // 3. 冷却扇形遮罩（覆盖在图标之上）
            if (cooldown > 0f)
            {
                Color cooldownColor = new Color(
                    InkWashTheme.VermilionDeep.R,
                    InkWashTheme.VermilionDeep.G,
                    InkWashTheme.VermilionDeep.B,
                    0.6f);
                DrawCooldownSector(center, radius, cooldown, cooldownColor);
            }

            // 4. 特殊槽（心法/绝学/轻功/术法）：Legacy 用柔光，Flat 仅保留细环。
            if (special && !InkFlatTokens.Enabled)
            {
                Color glow = new Color(
                    spellSkillId > 0 ? InkWashTheme.JadeBright.R : InkWashTheme.GoldBright.R,
                    spellSkillId > 0 ? InkWashTheme.JadeBright.G : InkWashTheme.GoldBright.G,
                    spellSkillId > 0 ? InkWashTheme.JadeBright.B : InkWashTheme.GoldBright.B,
                    0.25f);
                InkRenderHelper.FillCircle(center, radius + 4f, glow);
            }

            // 5. 描边：武学槽金线，术法槽玉线
            DrawCircleOutline(center, radius,
                spellSkillId > 0 ? InkWashTheme.JadeDim : InkWashTheme.BorderGold, BorderThickness);

            // 6. 快捷键标签（右下角对齐）。动作/武学槽用数字字体，特殊槽用正文字体显示中文。
            //    走按文本挑字体的重载：数字字体 Inter-Bold 只有拉丁字形，画中文会变方块。
            var fontRef = InkRenderHelper.GetFontRef(
                special ? InkWashTheme.FontRole.Body : InkWashTheme.FontRole.Number, 12f, hotkey);
            var font = fontRef.GetFont();
            if (font != null)
            {
                var labelRect = new Rectangle(
                    center.X - radius, center.Y - radius,
                    radius * 2f, radius * 2f);
                Render2D.DrawText(
                    font, hotkey, labelRect,
                    InkWashTheme.TextDefault,
                    TextAlignment.Far, TextAlignment.Far,
                    TextWrapping.NoWrap);
            }

            // 7. 术法槽左上角标出当前预设（1..4），与轮盘的 tier 方位一致
            if (spellSkillId > 0)
                DrawPresetBadge(center, radius, ActionBarService.Instance.GetMifaPreset(spellSkillId));
        }

        private static void DrawPresetBadge(Float2 center, float radius, int presetIndex)
        {
            var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 11f).GetFont();
            if (font == null)
                return;
            var rect = new Rectangle(center.X - radius, center.Y - radius, radius * 2f, radius * 2f);
            Render2D.DrawText(font, (presetIndex + 1).ToString(), rect,
                InkFlatTokens.Enabled ? InkFlatTokens.Accent : InkWashTheme.TextGold,
                TextAlignment.Near, TextAlignment.Near, TextWrapping.NoWrap);
        }

        /// <summary>按当前世代重建槽位布局与控件尺寸。</summary>
        private void RebuildLayout()
        {
            _layout.Clear();

            for (int i = 0; i < ActionCount; i++)
                _layout.Add(new SlotSpec(ActionBase + i, (i + 1).ToString(), false));

            int active = ActiveMartialSlots(_era);
            for (int i = 0; i < active; i++)
                _layout.Add(new SlotSpec(MartialBase + i, (ActionCount + 1 + i).ToString(), false));

            int heart = HeartSlots(_era);
            for (int i = 0; i < heart; i++)
                _layout.Add(new SlotSpec(HeartBase + i, "心", true));

            int ultimate = UltimateSlots(_era);
            for (int i = 0; i < ultimate; i++)
                _layout.Add(new SlotSpec(UltimateBase + i, "绝", true));

            int lightness = LightnessSlots(_era);
            for (int i = 0; i < lightness; i++)
                _layout.Add(new SlotSpec(LightnessBase + i, "轻", true));

            // 术法槽：仙侠期以上才有，按 key_slot 4..7 排序固定落到 4 个槽位
            if ((int)_era >= XianxiaEra)
            {
                var spells = CollectSpellConfigs();
                for (int i = 0; i < spells.Count; i++)
                {
                    var cfg = spells[i];
                    string displayName = WuxingSkillTree.DisplayNameOf(cfg);
                    string label = string.IsNullOrEmpty(displayName) ? "术" : displayName.Substring(0, 1);
                    _layout.Add(new SlotSpec(SpellBase + i, label, true, cfg.SkillId));
                }
            }

            UpdateBounds();
        }

        /// <summary>仙侠期以上的法术模板：era≥3、非变体（variant_of=0）、key_slot 4..7，按槽位排序。</summary>
        private static List<SkillConfig> CollectSpellConfigs()
        {
            var result = new List<SkillConfig>();
            var all = SkillDatabase.GetAllSkills();
            if (all == null) return result;

            for (int i = 0; i < all.Count; i++)
            {
                var cfg = all[i];
                if (cfg == null || cfg.VariantOf != 0) continue;
                if (cfg.Era < XianxiaEra) continue;
                if (cfg.KeySlot < SpellKeySlotMin || cfg.KeySlot > SpellKeySlotMax) continue;
                result.Add(cfg);
            }

            result.Sort((a, b) => a.KeySlot.CompareTo(b.KeySlot));
            if (result.Count > MaxSpell)
                result.RemoveRange(MaxSpell, result.Count - MaxSpell);
            return result;
        }

        // ===================================================================
        // 术法槽交互（长按展开秘法轮盘 / 短按施放默认秘法 / 长按 Tab 切预设）
        // ===================================================================

        /// <inheritdoc />
        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            UpdateSpellPress();
            UpdatePresetHotkey(deltaTime);
        }

        /// <inheritdoc />
        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            // 轮盘已展开时，任意一次点击都先收起它，避免轮盘挡住技能栏其它槽位
            if (_radial != null && _radial.IsOpen)
            {
                _radial.Close();
                return true;
            }

            if (button == MouseButton.Left && _daoRing != null && _daoRing.Visible
                && _daoRing.HitTestLawKey(location - _daoRing.Location, out int lawId))
            {
                OnLawKeyPressed(lawId);
                return true;
            }

            if (button == MouseButton.Left && HitTestSpellSlot(location, out int layoutIndex))
            {
                _pressedLayout = layoutIndex;
                _pressStartedAt = Time.GameTime;
                _longPressFired = false;
                return true;
            }

            return base.OnMouseDown(location, button);
        }

        /// <summary>按下后每帧推进长按计时，并在松手那一帧按短按/轮盘选择收口。</summary>
        private void UpdateSpellPress()
        {
            if (_pressedLayout < 0) return;
            if (_pressedLayout >= _layout.Count)
            {
                _pressedLayout = -1;
                return;
            }

            var pointer = PointFromScreen(Input.MousePosition);
            if (Input.GetMouseButton(MouseButton.Left))
            {
                if (!_longPressFired && Time.GameTime - _pressStartedAt >= LongPressSeconds)
                {
                    _longPressFired = true;
                    OpenRadial(_pressedLayout);
                }

                if (_radial != null && _radial.IsOpen)
                    _radial.SetPointer(pointer - _radial.Location);
                return;
            }

            int released = _pressedLayout;
            _pressedLayout = -1;
            ReleaseSpellSlot(released, pointer);
        }

        private void ReleaseSpellSlot(int layoutIndex, Float2 pointer)
        {
            if (_radial != null && _radial.IsOpen)
            {
                // 命中扇区取该扇区，原地松开按默认索引（契约 Interaction semantics）
                _radial.CommitAt(pointer - _radial.Location);
                return;
            }

            // 长按已在展开那帧处理过（无变体时直接施放了父法术），不再补一次施放
            if (_longPressFired) return;

            int spellSkillId = _layout[layoutIndex].SpellSkillId;
            CastMifa(spellSkillId, ActionBarService.Instance.GetMifaPreset(spellSkillId));
        }

        private void OpenRadial(int layoutIndex)
        {
            int spellSkillId = _layout[layoutIndex].SpellSkillId;
            var variants = ActionBarService.Instance.CollectMifaVariants(spellSkillId);
            if (variants.Count == 0)
            {
                // 无变体数据：不弹轮盘，直接施放父法术
                CastMifa(spellSkillId, 0);
                return;
            }

            if (_radial == null) return;
            var center = SlotCenterAt(layoutIndex);
            _radial.Location = center - new Float2(_radial.Width * 0.5f, _radial.Height * 0.5f);
            _radial.Open(spellSkillId, variants, ActionBarService.Instance.GetMifaPreset(spellSkillId));
        }

        private void OnMifaChosen(int mifaSkillId)
        {
            if (!ActionBarService.Instance.TryCastMifaVariant(mifaSkillId, out string reason)
                && !string.IsNullOrEmpty(reason))
                Hud.ShowNotification(reason, 1.6f, InkWashTheme.VermilionBright);
        }

        private static void CastMifa(int spellSkillId, int presetIndex)
        {
            if (!ActionBarService.Instance.TryCastMifa(spellSkillId, presetIndex, out string reason)
                && !string.IsNullOrEmpty(reason))
                Hud.ShowNotification(reason, 1.6f, InkWashTheme.VermilionBright);
        }

        /// <summary>长按 Tab 轮切每个法术的秘法预设。只在本栏确实有术法槽时接管 Tab。</summary>
        private void UpdatePresetHotkey(float deltaTime)
        {
            if (!HasSpellSlots()) { _tabHeldSeconds = 0f; _tabFired = false; return; }
            if (!Input.GetKey(KeyboardKeys.Tab)) { _tabHeldSeconds = 0f; _tabFired = false; return; }
            if (_tabFired || ActionBarInputGate.IsTextEntryFocused()) return;

            _tabHeldSeconds += deltaTime;
            if (_tabHeldSeconds < LongPressSeconds) return;

            _tabFired = true;
            CyclePresets();
        }

        private void CyclePresets()
        {
            int firstSpellId = 0;
            int shownPreset = 0;
            for (int i = 0; i < _layout.Count; i++)
            {
                int spellSkillId = _layout[i].SpellSkillId;
                if (spellSkillId <= 0) continue;
                int preset = ActionBarService.Instance.CycleMifaPreset(spellSkillId);
                if (firstSpellId == 0) { firstSpellId = spellSkillId; shownPreset = preset; }
            }
            if (firstSpellId == 0) return;

            string spellName = WuxingSkillTree.DisplayNameOf(SkillDatabase.GetSkill(firstSpellId));
            var variants = ActionBarService.Instance.CollectMifaVariants(firstSpellId);
            string mifaName = shownPreset < variants.Count ? WuxingSkillTree.DisplayNameOf(variants[shownPreset]) : null;
            string text = string.IsNullOrEmpty(mifaName)
                ? $"秘法预设：第 {shownPreset + 1} 式"
                : $"秘法预设：{spellName} · {mifaName}";
            Hud.ShowNotification(text, 1.6f, InkWashTheme.TextJade);
        }

        private bool HasSpellSlots()
        {
            for (int i = 0; i < _layout.Count; i++)
                if (_layout[i].SpellSkillId > 0) return true;
            return false;
        }

        /// <summary>把控件局部坐标折算成 <see cref="_layout"/> 序号，命中术法槽才返回 true。</summary>
        private bool HitTestSpellSlot(Float2 local, out int layoutIndex)
        {
            layoutIndex = -1;
            float y = (Height - SlotSize) * 0.5f;
            if (local.X < 0f || local.Y < y || local.Y > y + SlotSize) return false;

            int i = (int)(local.X / (SlotSize + SlotGap));
            if (i < 0 || i >= _layout.Count) return false;
            if (local.X - i * (SlotSize + SlotGap) > SlotSize) return false;
            if (_layout[i].SpellSkillId <= 0) return false;

            layoutIndex = i;
            return true;
        }

        private Float2 SlotCenterAt(int layoutIndex) =>
            new Float2(layoutIndex * (SlotSize + SlotGap) + SlotSize * 0.5f, Height * 0.5f);

        // 槽位上限镜像 C-ERA-CATALOG@1 的 SlotCaps；客户端不引用 Orleans 服务端程序集，故在此只读转发数值。
        private static int ActiveMartialSlots(SkillEra era) => era switch
        {
            SkillEra.Flesh => 0,
            SkillEra.Inner => 4,
            SkillEra.Grandmaster => 6,
            SkillEra.Xianxia => 8,
            SkillEra.Immortal => 10,
            _ => 0,
        };

        private static int HeartSlots(SkillEra era) => era switch
        {
            SkillEra.Grandmaster => 1,
            SkillEra.Xianxia => 2,
            SkillEra.Immortal => 2,
            _ => 0,
        };

        private static int UltimateSlots(SkillEra era) => era switch
        {
            SkillEra.Grandmaster => 1,
            SkillEra.Xianxia => 1,
            SkillEra.Immortal => 2,
            _ => 0,
        };

        private static int LightnessSlots(SkillEra era) => era switch
        {
            SkillEra.Inner => 1,
            SkillEra.Grandmaster => 1,
            SkillEra.Xianxia => 1,
            SkillEra.Immortal => 1,
            _ => 0,
        };

        /// <summary>根据槽位数量计算并设置控件尺寸；无槽位时零尺寸（隐藏）。</summary>
        private void UpdateBounds()
        {
            int count = _layout.Count;
            float width = count <= 0 ? 0f : count * SlotSize + (count - 1) * SlotGap;
            Size = new Float2(width, SlotSize);
            PositionDaoRing();
            PositionTransitionBanner();
        }

        // ===================================================================
        // 道纹环（C-DAOWEN-RING-UI@1）
        // ===================================================================

        /// <summary>凡人修仙期（era≥4）才渲染道纹环。</summary>
        private void UpdateDaoRingVisibility()
        {
            if (_daoRing == null) return;
            _daoRing.Visible = (int)_era >= ImmortalEra;
            PositionTransitionBanner();
        }

        /// <summary>把道纹环居中摆到技能栏上方（控件 ClipChildren=false，可用负 Y）。</summary>
        private void PositionDaoRing()
        {
            if (_daoRing == null) return;
            _daoRing.Location = new Float2((Width - _daoRing.Width) * 0.5f, -_daoRing.Height - 6f);
        }

        /// <summary>把过渡事件提示横幅居中摆到技能栏上方；道纹环可见时叠在其上，避免重叠。</summary>
        private void PositionTransitionBanner()
        {
            if (_transitionBanner == null) return;
            float above = _daoRing != null && _daoRing.Visible ? _daoRing.Location.Y : -6f;
            _transitionBanner.Location = new Float2(
                (Width - _transitionBanner.Width) * 0.5f,
                above - _transitionBanner.Height - 8f);
        }

        /// <summary>刷新道纹环数据（由下行 DaoMarkSyncMessage 驱动）。</summary>
        public void SetDaoMarkState(DaoMarkSyncMessage message) => _daoRing?.SetState(message);

        /// <summary>刷新过渡事件提示横幅（由下行 TransitionSyncMessage 驱动）。</summary>
        public void SetTransitionState(TransitionSyncMessage message) => _transitionBanner?.SetState(message);

        /// <summary>刷新道纹环数据（快照重载）。</summary>
        public void SetDaoMarkState(DaoMarkSnapshot snapshot) => _daoRing?.SetState(snapshot);

        /// <summary>条件亮键施放：交给 ActionBarService 的法则技链路。</summary>
        private void OnLawKeyPressed(int lawId)
        {
            if (!ActionBarService.Instance.SendLawSkillCast(lawId, out string reason)
                && !string.IsNullOrEmpty(reason))
                Hud.ShowNotification(reason, 1.6f, InkWashTheme.VermilionBright);
        }

        /// <summary>
        /// 绘制冷却扇形遮罩。从正上方开始顺时针覆盖 progress 比例的扇形区域。
        /// 使用多段三角形扇近似（<see cref="Render2D.FillTriangles"/>）。
        /// </summary>
        private static void DrawCooldownSector(Float2 center, float radius, float progress, Color color)
        {
            if (progress <= 0f || radius <= 0f)
                return;

            if (progress >= 1f)
            {
                InkRenderHelper.FillCircle(center, radius, color);
                return;
            }

            int segments = Mathf.CeilToInt(progress * SectorSegments);
            if (segments < 1)
                segments = 1;

            float startAngle = -Mathf.Pi * 0.5f;
            float totalAngle = progress * Mathf.TwoPi;

            var vertices = new Float2[segments * 3];
            for (int i = 0; i < segments; i++)
            {
                float t1 = (float)i / segments;
                float t2 = (float)(i + 1) / segments;
                float a1 = startAngle + t1 * totalAngle;
                float a2 = startAngle + t2 * totalAngle;
                int idx = i * 3;
                vertices[idx] = center;
                vertices[idx + 1] = center + new Float2(Mathf.Cos(a1) * radius, Mathf.Sin(a1) * radius);
                vertices[idx + 2] = center + new Float2(Mathf.Cos(a2) * radius, Mathf.Sin(a2) * radius);
            }
            Render2D.FillTriangles(vertices, color);
        }

        /// <summary>使用多段 <see cref="Render2D.DrawLine"/> 近似绘制圆形描边。</summary>
        private static void DrawCircleOutline(Float2 center, float radius, Color color, float thickness)
        {
            if (radius <= 0f)
                return;

            float step = Mathf.TwoPi / CircleSegments;
            for (int i = 0; i < CircleSegments; i++)
            {
                float a1 = i * step;
                float a2 = (i + 1) * step;
                var p1 = center + new Float2(Mathf.Cos(a1) * radius, Mathf.Sin(a1) * radius);
                var p2 = center + new Float2(Mathf.Cos(a2) * radius, Mathf.Sin(a2) * radius);
                Render2D.DrawLine(p1, p2, color, thickness);
            }
        }
    }
}
