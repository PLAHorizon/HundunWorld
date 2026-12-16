using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.StyleSystem;
using MetaHuman;
using System;
using System.Collections.Generic;

namespace HundunWorld.Game.UI.Ink.Pages.CharacterCreation
{
    /// <summary>
    /// 三级塑形界面共用的取色。原型（<c>character-creation-v2/index.html</c>）是雾白舞台上的宣纸白，
    /// 游戏内舞台是暗天 + 地台，所以这里只搬**层级关系**：选中项＝纸白底 + 墨字，
    /// 未选中＝半透明深墨底 + 纸白字，金线只做描边与强调。
    /// </summary>
    public static class CcSculptSkin
    {
        /// <summary>选中项的纸白底（原型 .part.sel / .tile.sel 的白）。</summary>
        public static readonly Color Paper = new Color(0.965f, 0.948f, 0.906f, 0.94f);

        /// <summary>纸白底上的墨字。</summary>
        public static readonly Color PaperInk = new Color(0.115f, 0.125f, 0.14f);

        /// <summary>未选中的深墨底。</summary>
        public static readonly Color InkPanel = new Color(0.085f, 0.095f, 0.115f, 0.62f);

        /// <summary>更淡的一层（滑杆底板 / 抽屉）。</summary>
        public static readonly Color InkPanelSoft = new Color(0.06f, 0.07f, 0.085f, 0.52f);

        /// <summary>金色描边。</summary>
        public static readonly Color GoldLine = new Color(CcPalette.BrushGold.R, CcPalette.BrushGold.G, CcPalette.BrushGold.B, 0.55f);

        /// <summary>暗底上的弱文字。</summary>
        public static readonly Color Muted = new Color(0.62f, 0.65f, 0.70f, 0.85f);

        /// <summary>暗底上更弱的一档（说明、计数）。</summary>
        public static readonly Color Faint = new Color(0.55f, 0.58f, 0.63f, 0.70f);

        /// <summary>
        /// 命中测试。自己算而不是 <c>Rectangle.Contains</c>：Flax 的那个重载在部分版本只接受 ref 参数，
        /// 这里统一走一个手写判断，控件文件才能被离屏编译门单文件编过。
        /// </summary>
        public static bool Hit(Rectangle rect, Float2 point)
        {
            return point.X >= rect.X && point.Y >= rect.Y
                   && point.X <= rect.X + rect.Width && point.Y <= rect.Y + rect.Height;
        }
    }

    /// <summary>
    /// 创角捏脸面板的滑杆。
    /// <para>
    /// 为什么要自己接管按下：Flax 的 <see cref="Slider"/> 只在命中 thumb 时进入拖动，
    /// 其余落点走 <c>Value ± 10</c> 的步进（本面板量程统一 0–100 ⇒ 一指撞 10%），
    /// 而命中 thumb 但手指不动时一个 <c>ValueChanged</c> 都不发。
    /// 这里把「轨道任意处按下 = 取该点定值」自己做掉，再把松手定步交给 <see cref="DragEnded"/>。
    /// </para>
    /// </summary>
    public class CcSculptSlider : Slider
    {
        /// <summary>基类没接管这次按下时（thumb 纵向只有 16px），由本类收尾的「松手定步」回调。</summary>
        public Action DragEnded;

        private bool _dragging;

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left)
            {
                return base.OnMouseDown(location, button);
            }

            ApplyFromX(location.X);

            // 基类的另一条分支是"轨道点击 ±10 步进"，对 0–100 量程等于一次跳 10 格，所以只在 thumb 带内交给基类。
            bool onThumbBand = Mathf.Abs(location.Y - Height * 0.5f) <= ThumbSize.Y * 0.5f;
            bool handled = onThumbBand && base.OnMouseDown(location, button);
            if (!handled)
            {
                _dragging = true;
                StartMouseCapture();
            }

            return true;
        }

        public override void OnMouseMove(Float2 location)
        {
            if (!_dragging)
            {
                base.OnMouseMove(location);
                return;
            }

            Float2 offset = Root != null ? Root.TrackingMouseOffset : Float2.Zero;
            ApplyFromX(location.X + offset.X);
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (_dragging && button == MouseButton.Left)
            {
                _dragging = false;
                EndMouseCapture();
                if (DragEnded != null)
                {
                    DragEnded();
                }

                return true;
            }

            return base.OnMouseUp(location, button);
        }

        public override void OnEndMouseCapture()
        {
            _dragging = false;
            base.OnEndMouseCapture();
        }

        /// <summary>
        /// 自绘轨道与滑块：基类画的是深色方头，压在暗台上几乎看不见。
        /// 这里按原型 .row input[type=range] 的形制——1px 细轨 + 已选段金线 + 纸白竖块，
        /// 位置仍按基类同一个式子算，所以命中与视觉一致。
        /// </summary>
        public override void Draw()
        {
            if (Width <= 0f || Height <= 0f)
            {
                return;
            }

            float cy = Height * 0.5f;
            const float thumbW = 8f;
            float span = Mathf.Max(1f, Width - thumbW);
            float perc = Mathf.Clamp((Value - Minimum) / Mathf.Max(1e-6f, Maximum - Minimum), 0f, 1f);
            float tx = perc * span;

            Color track = Enabled ? new Color(1f, 1f, 1f, 0.20f) : new Color(1f, 1f, 1f, 0.10f);
            Render2D.DrawLine(new Float2(0f, cy), new Float2(Width, cy), track, 1f);

            Color fill = Enabled
                ? new Color(CcPalette.BrushGold.R, CcPalette.BrushGold.G, CcPalette.BrushGold.B, 0.85f)
                : new Color(1f, 1f, 1f, 0.22f);
            if (tx > 0.5f)
            {
                Render2D.DrawLine(new Float2(0f, cy), new Float2(tx + thumbW * 0.5f, cy), fill, 2f);
            }

            var thumb = new Rectangle(tx, cy - 8f, thumbW, 16f);
            InkRenderHelper.FillRoundedRectangle(thumb, 1.5f,
                Enabled ? CcSculptSkin.Paper : new Color(1f, 1f, 1f, 0.32f));
            InkRenderHelper.DrawRoundedRectangle(thumb, 1.5f,
                Enabled ? CcPalette.BrushGold : new Color(1f, 1f, 1f, 0.25f), 1f);
        }

        /// <summary>
        /// 按轨道上的横向位置定值。映射与基类的 <c>UpdateThumb</c> 同一个式子
        /// （thumb 左沿 = perc × (Width − ThumbSize.X)），赋值后 thumb 正好落在指针下。
        /// </summary>
        private void ApplyFromX(float x)
        {
            float half = ThumbSize.X * 0.5f;
            float span = Mathf.Max(1f, Width - ThumbSize.X);
            float perc = Mathf.Clamp((x - half) / span, 0f, 1f);
            Value = Minimum + (Maximum - Minimum) * perc;
        }
    }

    /// <summary>数值框（原型 .val）：纸白小方块 + 墨字，滑杆的读数落在这里。</summary>
    public class CcValueBox : ContainerControl
    {
        private const float FontSize = 13f;

        private string _text = "50";

        /// <summary>灰显：该参数在本资产上没有写入目标时用（读数照常显示，但一眼能看出是死的）。</summary>
        public bool Muted;

        public CcValueBox()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Size = new Float2(44f, 22f);
        }

        /// <summary>要显示的数字文本。</summary>
        public string Text
        {
            get { return _text; }
            set { _text = value ?? string.Empty; }
        }

        public override void Draw()
        {
            if (Width <= 0f || Height <= 0f)
            {
                base.Draw();
                return;
            }

            var box = new Rectangle(0f, (Height - 22f) * 0.5f, Width, 22f);
            InkRenderHelper.FillRoundedRectangle(box, InkWashTheme.RadiusSm, Muted
                ? new Color(0.965f, 0.948f, 0.906f, 0.45f)
                : new Color(0.965f, 0.948f, 0.906f, 0.90f));
            InkRenderHelper.DrawRoundedRectangle(box, InkWashTheme.RadiusSm,
                new Color(0.13f, 0.14f, 0.16f, Muted ? 0.10f : 0.20f), 1f);

            CcDraw.Text(_text, box, InkWashTheme.FontRole.Number, FontSize,
                new Color(0.13f, 0.14f, 0.16f, Muted ? 0.45f : 1f));

            base.Draw();
        }
    }

    /// <summary>一行滑杆：标题 / 轨道 / 读数（0–100）。只装控件，排版由面板做。</summary>
    internal sealed class CcSculptRow
    {
        public MetaHumanParameter Param;

        /// <summary>参数所属侧（None / Left / Right）。左右联动选「左 / 右」时另一侧压暗。</summary>
        public MetaHumanSide Side;

        public Label Caption;
        public CcSculptSlider Slider;
        public CcValueBox Value;
    }

    /// <summary>
    /// 三级分组标题（可折叠）：<c>额头（48）▾</c>。
    /// <para>
    /// 一个二级部位底下有 3–6 个三级项、合计上百根滑杆；全摊开等于回到旧面板那张 640 行的长表。
    /// 所以每组可折叠：参数 ≤ <see cref="AutoExpandLimit"/> 的自动展开，大的先收起，点标题展开。
    /// 折叠不隐藏参数（展开就能看到每一根），只是不让整页一次铺满。
    /// </para>
    /// </summary>
    public class CcGroupHeader : ContainerControl
    {
        /// <summary>参数条数不超过这个值的组默认展开（小部位不用点两下）。</summary>
        public const int AutoExpandLimit = 24;

        public const float HeadHeight = 26f;

        /// <summary>组名。</summary>
        public string Title = string.Empty;

        /// <summary>组内参数条数（右侧灰字）。</summary>
        public int Count;

        /// <summary>是否展开。</summary>
        public bool Expanded = true;

        /// <summary>无参数/派生项：标题画灰，右侧改写「未接入」。</summary>
        public bool DimTitle;

        /// <summary>右侧尾部文字（空 ⇒ 按「n 条 / 未接入」自动取）。派生项写「派生」，无通道写「待资产」。</summary>
        public string TailOverride;

        private bool _pressed;
        private bool _hover;

        /// <summary>点标题折叠/展开。</summary>
        public event Action Toggled;

        public CcGroupHeader()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Size = new Float2(360f, HeadHeight);
        }

        public override void OnMouseMove(Float2 location)
        {
            _hover = true;
            base.OnMouseMove(location);
        }

        public override void OnMouseLeave()
        {
            _hover = false;
            base.OnMouseLeave();
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left)
            {
                return false;
            }

            _pressed = true;
            return true;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (!_pressed)
            {
                return false;
            }

            _pressed = false;
            Toggled?.Invoke();
            return true;
        }

        public override void Draw()
        {
            if (Width <= 0f || Height <= 0f)
            {
                base.Draw();
                return;
            }

            // 毛笔撇（原型 .section-title::before）
            Render2D.DrawLine(new Float2(0f, 12f), new Float2(12f, 9f),
                new Color(CcPalette.BrushGold.R, CcPalette.BrushGold.G, CcPalette.BrushGold.B, 0.85f), 2f);

            Color titleColor = DimTitle
                ? CcSculptSkin.Faint
                : (_hover ? CcPalette.TextGold : CcPalette.InkText);
            CcDraw.Text(Title, new Rectangle(20f, 0f, Mathf.Max(0f, Width - 110f), Height),
                InkWashTheme.FontRole.Heading, 15f, titleColor, TextAlignment.Near);

            string tail = !string.IsNullOrEmpty(TailOverride) ? TailOverride : (DimTitle ? "未接入" : Count + " 条");
            CcDraw.Text(tail, new Rectangle(Width - 74f, 0f, 50f, Height),
                InkWashTheme.FontRole.Body, 11f, CcSculptSkin.Faint);

            CcDraw.Text(Expanded ? "▾" : "▸", new Rectangle(Width - 22f, 0f, 16f, Height),
                InkWashTheme.FontRole.Body, 12f,
                DimTitle ? CcSculptSkin.Faint : (_hover ? CcPalette.TextGold : CcSculptSkin.Muted));

            base.Draw();
        }
    }

    /// <summary>
    /// 部位档位卡：三档一键给整组形状参数定方向（收敛 / 标准 / 突出）。
    /// <para>
    /// 原型这里是「∅ + 预设缩略图」四列网格；本工程每个部位只有一条全脸预设，
    /// 摆一排空缩略图就是假入口，所以 P0 先做**派生档位卡**（方案 §5.1-1）：
    /// 卡面是墨笔线稿 + 档位名，点了立刻写该部位全部 semantic 形状参数并记一步历史。
    /// </para>
    /// </summary>
    public class CcSculptTierCards : ContainerControl
    {
        public const float TileH = 64f;
        public const float TileGap = 8f;
        private const float FontSize = 13f;

        /// <summary>三档的名字与含义（顺序即写入的档位号 0/1/2）。</summary>
        public static readonly string[] Labels = { "收敛", "标准", "突出" };

        private int _selected = -1;
        private int _pressed = -1;
        private int _hover = -1;

        /// <summary>点了哪一档。</summary>
        public event Action<int> Chosen;

        public CcSculptTierCards()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Size = new Float2(280f, TileH);
        }

        /// <summary>已选档位（-1 = 还没点过）。</summary>
        public int Selected
        {
            get { return _selected; }
            set { _selected = value; }
        }

        public static float PreferredHeight { get { return TileH; } }

        private float TileWidth { get { return (Width - TileGap * 2f) / 3f; } }

        private Rectangle TileRect(int index)
        {
            return new Rectangle(index * (TileWidth + TileGap), 0f, TileWidth, TileH);
        }

        private int HitTest(Float2 location)
        {
            if (location.Y < 0f || location.Y > Height)
            {
                return -1;
            }

            for (int i = 0; i < 3; i++)
            {
                Rectangle r = TileRect(i);
                if (location.X >= r.X && location.X <= r.X + r.Width)
                {
                    return i;
                }
            }

            return -1;
        }

        public override void OnMouseMove(Float2 location)
        {
            _hover = HitTest(location);
            base.OnMouseMove(location);
        }

        public override void OnMouseLeave()
        {
            _hover = -1;
            base.OnMouseLeave();
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left)
            {
                return false;
            }

            _pressed = HitTest(location);
            return _pressed >= 0;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (_pressed < 0)
            {
                return false;
            }

            int idx = _pressed;
            _pressed = -1;

            if (HitTest(location) == idx)
            {
                _selected = idx;
                Chosen?.Invoke(idx);
            }

            return true;
        }

        public override void Draw()
        {
            if (Width <= 0f || Height <= 0f)
            {
                base.Draw();
                return;
            }

            for (int i = 0; i < 3; i++)
            {
                Rectangle box = TileRect(i);
                bool active = i == _selected;

                bool hover = i == _hover && !active;
                InkRenderHelper.FillRoundedRectangle(box, InkWashTheme.RadiusSm,
                    active ? CcSculptSkin.Paper : new Color(0.93f, 0.91f, 0.87f, hover ? 0.90f : 0.78f));
                InkRenderHelper.DrawRoundedRectangle(box, InkWashTheme.RadiusSm,
                    active ? CcPalette.BrushGold
                           : (hover ? CcSculptSkin.GoldLine : new Color(0.15f, 0.16f, 0.19f, 0.35f)),
                    active ? 2f : 1f);

                DrawGlyph(i, box, active ? CcSculptSkin.PaperInk : new Color(0.20f, 0.21f, 0.24f, 0.72f));

                CcDraw.Text(Labels[i], new Rectangle(box.X, box.Y + TileH - 22f, box.Width, 16f),
                    InkWashTheme.FontRole.Heading, FontSize, active ? CcSculptSkin.PaperInk : new Color(0.24f, 0.25f, 0.28f, 0.78f));

                if (active)
                {
                    // 金色对勾（原型 .tile.sel::after）
                    var badge = new Rectangle(box.X + box.Width - 18f, box.Y + 3f, 15f, 15f);
                    InkRenderHelper.FillRoundedRectangle(badge, 2f, CcPalette.BrushGold);
                    CcDraw.Text("✓", badge, InkWashTheme.FontRole.Body, 11f, CcSculptSkin.PaperInk);
                }
            }

            base.Draw();
        }

        /// <summary>墨笔线稿：收敛向内、标准平直、突出外张——不画假缩略图，只给方向感。</summary>
        private static void DrawGlyph(int tier, Rectangle box, Color ink)
        {
            float cx = box.X + box.Width * 0.5f;
            float top = box.Y + 10f;
            float left = cx - 26f;
            float right = cx + 26f;

            if (tier == 1)
            {
                Render2D.DrawLine(new Float2(left, top + 16f), new Float2(right, top + 16f), ink, 2f);
                Render2D.DrawLine(new Float2(left, top + 26f), new Float2(right, top + 26f), ink, 2f);
                return;
            }

            bool inward = tier == 0;
            float outer = inward ? 10f : 30f;
            float mid = inward ? 22f : 18f;

            Render2D.DrawLine(new Float2(left, top + outer), new Float2(cx, top + mid), ink, 2f);
            Render2D.DrawLine(new Float2(cx, top + mid), new Float2(right, top + outer), ink, 2f);
            Render2D.DrawLine(new Float2(left, top + mid + 10f), new Float2(right, top + mid + 10f),
                new Color(ink.R, ink.G, ink.B, ink.A * 0.55f), 1.2f);
        }
    }

    /// <summary>
    /// 一级轨道（原型 .rail）：图标方块 40×40 + 12px 标签，竖排 4 项。
    /// 图标用单字代替矢量线稿——与工程既有 CcIconEntry 的做法一致，换矢量只改 <see cref="SetItems"/>。
    /// </summary>
    public class CcPrimaryRail : ContainerControl
    {
        public const float IconSize = 40f;
        public const float ItemStep = 88f;

        private string[] _names = new string[0];
        private string[] _glyphs = new string[0];
        private int _selected;
        private int _pressed = -1;
        private int _hover = -1;

        /// <summary>选中项变化。</summary>
        public event Action<int> SelectedChanged;

        public CcPrimaryRail()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Size = new Float2(60f, ItemStep * 4f);
        }

        public int Count { get { return _names.Length; } }

        public int Selected
        {
            get { return _selected; }
            set
            {
                int v = Mathf.Clamp(value, 0, Mathf.Max(0, _names.Length - 1));
                if (_selected == v)
                {
                    return;
                }

                _selected = v;
                SelectedChanged?.Invoke(v);
            }
        }

        public void SetItems(string[] names, string[] glyphs)
        {
            _names = names ?? new string[0];
            _glyphs = glyphs ?? new string[0];
            _selected = Mathf.Clamp(_selected, 0, Mathf.Max(0, _names.Length - 1));
            Height = Mathf.Max(ItemStep, _names.Length * ItemStep - (ItemStep - IconSize - 30f));
        }

        public void SelectSilently(int index)
        {
            _selected = Mathf.Clamp(index, 0, Mathf.Max(0, _names.Length - 1));
        }

        private int HitTest(Float2 location)
        {
            int index = (int)(location.Y / ItemStep);
            return index >= 0 && index < _names.Length ? index : -1;
        }

        public override void OnMouseMove(Float2 location)
        {
            _hover = HitTest(location);
            base.OnMouseMove(location);
        }

        public override void OnMouseLeave()
        {
            _hover = -1;
            base.OnMouseLeave();
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left)
            {
                return false;
            }

            _pressed = HitTest(location);
            return _pressed >= 0;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (_pressed < 0)
            {
                return false;
            }

            int idx = _pressed;
            _pressed = -1;
            if (HitTest(location) == idx)
            {
                Selected = idx;
            }

            return true;
        }

        public override void Draw()
        {
            if (Width <= 0f || Height <= 0f)
            {
                base.Draw();
                return;
            }

            for (int i = 0; i < _names.Length; i++)
            {
                float y = i * ItemStep;
                bool active = i == _selected;
                var box = new Rectangle((Width - IconSize) * 0.5f, y, IconSize, IconSize);

                if (active)
                {
                    InkRenderHelper.FillRoundedRectangle(box, InkWashTheme.RadiusSm, CcSculptSkin.Paper);
                    InkRenderHelper.DrawRoundedRectangle(box, InkWashTheme.RadiusSm, CcSculptSkin.GoldLine, 1.2f);
                }
                else
                {
                    bool hover = i == _hover;
                    InkRenderHelper.FillRoundedRectangle(box, InkWashTheme.RadiusSm,
                        hover ? new Color(1f, 1f, 1f, 0.13f) : new Color(1f, 1f, 1f, 0.07f));
                }

                string glyph = i < _glyphs.Length ? _glyphs[i] : string.Empty;
                CcDraw.Text(glyph, box, InkWashTheme.FontRole.Display, 19f,
                    active ? CcSculptSkin.PaperInk : (i == _hover ? CcPalette.InkText : CcPalette.InkIdle));

                CcDraw.Text(_names[i], new Rectangle(-8f, y + IconSize + 7f, Width + 16f, 14f),
                    InkWashTheme.FontRole.Body, 12f,
                    active ? CcPalette.TextGold : (i == _hover ? CcSculptSkin.Muted : CcSculptSkin.Faint));

                if (active)
                {
                    // 选中条：金笔触竖条（原型 .nav-item:hover::before 的笔触感）
                    Render2D.DrawLine(new Float2(Width + 6f, y + 8f), new Float2(Width + 6f, y + IconSize - 8f),
                        new Color(CcPalette.BrushGold.R, CcPalette.BrushGold.G, CcPalette.BrushGold.B, 0.85f), 2f);
                }
            }

            base.Draw();
        }
    }

    /// <summary>面包屑（原型 .crumbbar）：「妆容 › 眉毛」，父级可点回退。</summary>
    public class CcBreadcrumb : ContainerControl
    {
        private const float FontSize = 15f;

        private string _parent = string.Empty;
        private string _current = string.Empty;
        private float _parentW;
        private bool _pressed;
        private bool _hover;

        /// <summary>点父级。</summary>
        public event Action ParentClicked;

        public CcBreadcrumb()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Size = new Float2(240f, 22f);
        }

        public void SetPath(string parent, string current)
        {
            _parent = parent ?? string.Empty;
            _current = current ?? string.Empty;
            _parentW = CcDraw.MeasureText(_parent, FontSize);
        }

        public override void OnMouseMove(Float2 location)
        {
            _hover = location.X <= _parentW;
            base.OnMouseMove(location);
        }

        public override void OnMouseLeave()
        {
            _hover = false;
            base.OnMouseLeave();
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left || location.X > _parentW)
            {
                return false;
            }

            _pressed = true;
            return true;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (!_pressed)
            {
                return false;
            }

            _pressed = false;
            ParentClicked?.Invoke();
            return true;
        }

        public override void Draw()
        {
            if (Width <= 0f)
            {
                base.Draw();
                return;
            }

            CcDraw.Text(_parent, new Rectangle(0f, 0f, _parentW + 4f, Height),
                InkWashTheme.FontRole.Heading, FontSize,
                _hover ? CcPalette.TextGold : CcSculptSkin.Muted, TextAlignment.Near);

            // 标题下的细横线（原型 .crumb / .cat .rule）：只在父级这一段下面画，说明它可点。
            Render2D.DrawLine(new Float2(0f, Height - 2f), new Float2(Mathf.Max(_parentW, 24f), Height - 2f),
                new Color(0.75f, 0.76f, 0.78f, _hover ? 0.55f : 0.22f), 1f);

            float sepX = _parentW + 10f;
            CcDraw.Text("›", new Rectangle(sepX, 0f, 14f, Height),
                InkWashTheme.FontRole.Body, FontSize, CcSculptSkin.Faint);

            float curX = sepX + 18f;
            CcDraw.Text(_current, new Rectangle(curX, 0f, Mathf.Max(0f, Width - curX), Height),
                InkWashTheme.FontRole.Heading, 17f, CcPalette.InkText, TextAlignment.Near);

            base.Draw();
        }
    }

    /// <summary>
    /// 二级部位列（原型 .parts/.part）：行高 44、间距 8、右侧 <c>›</c>；
    /// 选中行＝纸白底 + 朱红左边线 + 墨字，未选中＝半透明深墨底 + 纸白字。
    /// 无参数项（待通道 / 待资产）画灰、右侧标「待资产」，点它只解释原因，不切页。
    /// </summary>
    public class CcPartList : ContainerControl
    {
        public const float RowHeight = 44f;
        public const float RowGap = 8f;
        private const float FontSize = 17f;

        private string[] _names = new string[0];
        private bool[] _dim = new bool[0];
        private string[] _tails = new string[0];
        private int _selected;
        private int _pressed = -1;
        private int _hover = -1;

        /// <summary>切到某部位。</summary>
        public event Action<int> SelectedChanged;

        /// <summary>点了灰项（无数据），参数是被点下标。</summary>
        public event Action<int> DimClicked;

        public CcPartList()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Size = new Float2(236f, RowHeight);
        }

        public int Count { get { return _names.Length; } }

        public int Selected
        {
            get { return _selected; }
            set { _selected = Mathf.Clamp(value, 0, Mathf.Max(0, _names.Length - 1)); }
        }

        public void SetItems(string[] names, bool[] dim, string[] tails)
        {
            _names = names ?? new string[0];
            _dim = dim ?? new bool[_names.Length];
            _tails = tails ?? new string[_names.Length];
            _selected = Mathf.Clamp(_selected, 0, Mathf.Max(0, _names.Length - 1));
            Height = Mathf.Max(RowHeight, _names.Length * (RowHeight + RowGap) - RowGap);
        }

        public void SelectSilently(int index)
        {
            _selected = Mathf.Clamp(index, 0, Mathf.Max(0, _names.Length - 1));
        }

        private Rectangle RowRect(int index)
        {
            return new Rectangle(0f, index * (RowHeight + RowGap), Width, RowHeight);
        }

        private int HitTest(Float2 location)
        {
            for (int i = 0; i < _names.Length; i++)
            {
                Rectangle r = RowRect(i);
                if (location.Y >= r.Y && location.Y <= r.Y + r.Height)
                {
                    return i;
                }
            }

            return -1;
        }

        public override void OnMouseMove(Float2 location)
        {
            _hover = HitTest(location);
            base.OnMouseMove(location);
        }

        public override void OnMouseLeave()
        {
            _hover = -1;
            base.OnMouseLeave();
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left)
            {
                return false;
            }

            _pressed = HitTest(location);
            return _pressed >= 0;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (_pressed < 0)
            {
                return false;
            }

            int idx = _pressed;
            _pressed = -1;

            if (HitTest(location) == idx)
            {
                bool dim = idx < _dim.Length && _dim[idx];
                if (dim)
                {
                    DimClicked?.Invoke(idx);
                    return true;
                }

                if (idx != _selected)
                {
                    _selected = idx;
                    SelectedChanged?.Invoke(idx);
                }
            }

            return true;
        }

        public override void Draw()
        {
            if (Width <= 0f || Height <= 0f)
            {
                base.Draw();
                return;
            }

            for (int i = 0; i < _names.Length; i++)
            {
                Rectangle row = RowRect(i);
                bool active = i == _selected;
                bool dim = i < _dim.Length && _dim[i];

                if (active)
                {
                    InkRenderHelper.FillRoundedRectangle(row, 0f, CcSculptSkin.Paper);
                    Render2D.FillRectangle(new Rectangle(row.X, row.Y, 2f, row.Height), CcPalette.SealRed);
                }
                else
                {
                    bool hover = i == _hover && !dim;
                    InkRenderHelper.FillRoundedRectangle(row, 0f,
                        hover ? new Color(1f, 1f, 1f, 0.12f) : CcSculptSkin.InkPanel);

                    if (hover)
                    {
                        Render2D.FillRectangle(new Rectangle(row.X, row.Y, 2f, row.Height),
                            new Color(CcPalette.BrushGold.R, CcPalette.BrushGold.G, CcPalette.BrushGold.B, 0.55f));
                    }
                }

                Color fg = active ? CcSculptSkin.PaperInk : CcPalette.InkText;
                if (!active && dim)
                {
                    fg = new Color(fg.R, fg.G, fg.B, 0.42f);
                }

                // 部位小图标：一个 12×12 的细方框（原型行首线描图标的等价物）
                var icon = new Rectangle(row.X + 14f, row.Y + 16f, 12f, 12f);
                InkRenderHelper.DrawRoundedRectangle(icon, 2f,
                    active ? CcPalette.SealRed : new Color(fg.R, fg.G, fg.B, 0.55f), 1.4f);

                CcDraw.Text(_names[i], new Rectangle(row.X + 36f, row.Y, row.Width - 84f, row.Height),
                    InkWashTheme.FontRole.Heading, FontSize, fg, TextAlignment.Near);

                string tail = i < _tails.Length ? _tails[i] : string.Empty;
                if (!string.IsNullOrEmpty(tail))
                {
                    float tailW = CcDraw.MeasureText(tail, 11f) + 6f;
                    CcDraw.Text(tail, new Rectangle(row.X + row.Width - tailW - 12f, row.Y, tailW, row.Height),
                        InkWashTheme.FontRole.Body, 11f, active ? new Color(0.30f, 0.31f, 0.34f, 0.62f) : CcSculptSkin.Faint);
                }
            }

            base.Draw();
        }
    }

    /// <summary>
    /// 左右联动三态（原型 .mirror）：「左侧 / 全部 / 右侧」，两端挂 Z / C 键帽。
    /// 写回口径不变：全部＝按 <c>PairId</c> 成对写；左/右＝只写被拖的那一条。
    /// </summary>
    public class CcMirrorToggle : ContainerControl
    {
        private const float FontSize = 15f;

        /// <summary>0 = 左侧，1 = 全部，2 = 右侧。</summary>
        public int Mode { get; set; } = 1;

        private int _pressed = -1;
        private int _hover = -1;
        private readonly List<Rectangle> _hits = new List<Rectangle>();

        /// <summary>切换联动方式。</summary>
        public event Action<int> ModeChanged;

        public CcMirrorToggle()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Size = new Float2(280f, 28f);
        }

        public override void OnMouseMove(Float2 location)
        {
            _hover = -1;
            for (int i = 0; i < _hits.Count; i++)
            {
                if (CcSculptSkin.Hit(_hits[i], location))
                {
                    _hover = i;
                    break;
                }
            }

            base.OnMouseMove(location);
        }

        public override void OnMouseLeave()
        {
            _hover = -1;
            base.OnMouseLeave();
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left)
            {
                return false;
            }

            _pressed = -1;
            for (int i = 0; i < _hits.Count; i++)
            {
                if (CcSculptSkin.Hit(_hits[i], location))
                {
                    _pressed = i;
                    return true;
                }
            }

            return false;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (_pressed < 0)
            {
                return false;
            }

            int idx = _pressed;
            _pressed = -1;

            if (idx < _hits.Count && CcSculptSkin.Hit(_hits[idx], location) && idx != Mode)
            {
                Mode = idx;
                ModeChanged?.Invoke(idx);
            }

            return true;
        }

        public override void Draw()
        {
            if (Width <= 0f || Height <= 0f)
            {
                base.Draw();
                return;
            }

            _hits.Clear();
            string[] labels = { "左侧", "全部", "右侧" };
            float x = 0f;

            CcDraw.Keycap("Z", x, (Height - 22f) * 0.5f);
            x += CcDraw.KeycapWidth("Z") + 8f;

            for (int i = 0; i < labels.Length; i++)
            {
                float w = CcDraw.MeasureText(labels[i], FontSize) + 12f;
                var rect = new Rectangle(x, 0f, w, Height);
                _hits.Add(rect);

                bool active = i == Mode;
                CcDraw.Text(labels[i], rect, InkWashTheme.FontRole.Heading, FontSize,
                    active ? CcPalette.TextGold : (i == _hover ? CcSculptSkin.Muted : CcSculptSkin.Faint));

                if (active)
                {
                    CcDraw.BrushStroke(rect.X + 4f, rect.X + w - 4f, Height - 3f, 1.6f,
                        new Color(CcPalette.BrushGold.R, CcPalette.BrushGold.G, CcPalette.BrushGold.B, 0.85f));
                }

                x += w + 8f;
            }

            CcDraw.Keycap("C", x, (Height - 22f) * 0.5f);

            base.Draw();
        }
    }

    /// <summary>
    /// 右轨（原型 .side）：万相集 / 分享（无后端 ⇒ 置灰）+ 撤销 / 重做 / 显隐 / 留影。
    /// </summary>
    public class CcSideRail : ContainerControl
    {
        public const float ItemStep = 70f;

        private string[] _glyphs = new string[0];
        private string[] _captions = new string[0];
        private bool[] _enabled = new bool[0];
        private int _pressed = -1;
        private int _hover = -1;

        /// <summary>点了某一项（下标）。</summary>
        public event Action<int> Activated;

        public CcSideRail()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Size = new Float2(56f, ItemStep * 6f);
        }

        public void SetItems(string[] glyphs, string[] captions, bool[] enabled)
        {
            _glyphs = glyphs ?? new string[0];
            _captions = captions ?? new string[0];
            _enabled = enabled ?? new bool[_glyphs.Length];
            Height = Mathf.Max(ItemStep, _glyphs.Length * ItemStep);
        }

        private int HitTest(Float2 location)
        {
            int index = (int)(location.Y / ItemStep);
            return index >= 0 && index < _glyphs.Length ? index : -1;
        }

        public override void OnMouseMove(Float2 location)
        {
            _hover = HitTest(location);
            base.OnMouseMove(location);
        }

        public override void OnMouseLeave()
        {
            _hover = -1;
            base.OnMouseLeave();
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left)
            {
                return false;
            }

            int hit = HitTest(location);
            if (hit < 0 || (hit < _enabled.Length && !_enabled[hit]))
            {
                return false;
            }

            _pressed = hit;
            return true;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (_pressed < 0)
            {
                return false;
            }

            int idx = _pressed;
            _pressed = -1;
            if (HitTest(location) == idx)
            {
                Activated?.Invoke(idx);
            }

            return true;
        }

        public override void Draw()
        {
            if (Width <= 0f || Height <= 0f)
            {
                base.Draw();
                return;
            }

            for (int i = 0; i < _glyphs.Length; i++)
            {
                float y = i * ItemStep;
                bool enabled = i >= _enabled.Length || _enabled[i];
                var circle = new Rectangle((Width - 34f) * 0.5f, y, 34f, 34f);

                bool hover = enabled && i == _hover;
                InkRenderHelper.FillCircle(new Float2(circle.X + 17f, circle.Y + 17f), 17f,
                    enabled
                        ? new Color(0.10f, 0.11f, 0.13f, hover ? 0.92f : 0.72f)
                        : new Color(0.10f, 0.11f, 0.13f, 0.30f));

                if (hover)
                {
                    InkRenderHelper.DrawCircle(new Float2(circle.X + 17f, circle.Y + 17f), 17f, CcSculptSkin.GoldLine, 1f);
                }

                Color fg = enabled
                    ? (hover ? CcPalette.TextGold : CcPalette.InkText)
                    : new Color(CcPalette.InkText.R, CcPalette.InkText.G, CcPalette.InkText.B, 0.35f);
                CcDraw.Text(i < _glyphs.Length ? _glyphs[i] : string.Empty, circle,
                    InkWashTheme.FontRole.Display, 15f, fg);

                if (i < _captions.Length)
                {
                    var captionBox = new Rectangle(-10f, y + 37f, Width + 20f, 15f);
                    InkRenderHelper.FillRoundedRectangle(captionBox, 3f,
                        new Color(0.04f, 0.05f, 0.06f, enabled ? 0.55f : 0.28f));
                    CcDraw.Text(_captions[i], captionBox,
                        InkWashTheme.FontRole.Body, 11f,
                        enabled ? CcSculptSkin.Muted : new Color(CcSculptSkin.Muted.R, CcSculptSkin.Muted.G, CcSculptSkin.Muted.B, 0.32f));
                }
            }

            base.Draw();
        }
    }

    /// <summary>
    /// 回溯抽屉（原型 .history）：默认收起，H 键或点底部「历史」展开；
    /// 每个步骤是一枚可点的墨片，点了就 <c>JumpTo</c> 那一步。
    /// </summary>
    public class CcHistoryDrawer : ContainerControl
    {
        public const float HeadHeight = 34f;
        private const float ChipH = 24f;
        private const float ChipGap = 6f;
        private const float Pad = 14f;

        private readonly List<string> _steps = new List<string>();
        private readonly List<Rectangle> _chips = new List<Rectangle>();
        private int _cursor;
        private int _pressed = -1;

        /// <summary>点了某一步。</summary>
        public event Action<int> StepChosen;

        public CcHistoryDrawer()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = true;
            Visible = false;
            Size = new Float2(660f, 236f);
        }

        public void SetSteps(List<string> labels, int cursor)
        {
            _steps.Clear();
            if (labels != null)
            {
                for (int i = 0; i < labels.Count; i++)
                {
                    _steps.Add(labels[i]);
                }
            }

            _cursor = cursor;
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left)
            {
                return false;
            }

            _pressed = -1;
            for (int i = 0; i < _chips.Count; i++)
            {
                if (CcSculptSkin.Hit(_chips[i], location))
                {
                    _pressed = i;
                    return true;
                }
            }

            return false;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (_pressed < 0)
            {
                return false;
            }

            int idx = _pressed;
            _pressed = -1;
            if (idx < _chips.Count && CcSculptSkin.Hit(_chips[idx], location))
            {
                StepChosen?.Invoke(idx);
            }

            return true;
        }

        public override void Draw()
        {
            if (Width <= 0f || Height <= 0f)
            {
                base.Draw();
                return;
            }

            var shell = new Rectangle(0f, 0f, Width - 1f, Height - 1f);
            InkRenderHelper.FillRoundedRectangle(shell, InkWashTheme.RadiusMd, new Color(0.055f, 0.065f, 0.08f, 0.90f));
            InkRenderHelper.DrawRoundedRectangle(shell, InkWashTheme.RadiusMd, CcSculptSkin.GoldLine, 1f);

            CcDraw.Text("回溯步骤", new Rectangle(Pad, 0f, 120f, HeadHeight),
                InkWashTheme.FontRole.Heading, 13f, CcSculptSkin.Muted, TextAlignment.Near);
            CcDraw.Keycap("Ctrl+Z / Y", Width - Pad - CcDraw.KeycapWidth("Ctrl+Z / Y"), 6f);

            Render2D.DrawLine(new Float2(Pad, HeadHeight), new Float2(Width - Pad, HeadHeight),
                new Color(1f, 1f, 1f, 0.10f), 1f);

            _chips.Clear();
            float x = Pad;
            float y = HeadHeight + 8f;

            for (int i = 0; i < _steps.Count; i++)
            {
                string label = (i + 1) + ". " + _steps[i];
                float w = CcDraw.MeasureText(label, 12f) + 16f;
                if (x + w > Width - Pad)
                {
                    x = Pad;
                    y += ChipH + ChipGap;
                }

                if (y + ChipH > Height - 4f)
                {
                    break;   // 抽屉高度固定，超出的步骤靠 Cursor 定位；不在这里造假滚动
                }

                var rect = new Rectangle(x, y, w, ChipH);
                _chips.Add(rect);

                bool current = i == _cursor;
                InkRenderHelper.FillRoundedRectangle(rect, 0f,
                    current ? new Color(0.86f, 0.70f, 0.45f, 0.92f) : new Color(1f, 1f, 1f, 0.07f));
                CcDraw.Text(label, rect, InkWashTheme.FontRole.Body, 12f,
                    current ? CcSculptSkin.PaperInk : CcSculptSkin.Muted);

                x += w + ChipGap;
            }

            base.Draw();
        }
    }

    /// <summary>
    /// 「智能塑形」页签内容（原型 .smart）：捏脸码粘贴 / 套用 / 复制。
    /// 照片、音色生成在本工程没有算法后端，入口如实写「未接入」，不做假按钮。
    /// </summary>
    public class CcSmartPanel : ContainerControl
    {
        private const string Prefix = MetaHumanFaceCode.Prefix;

        private readonly TextBox _code;

        /// <summary>套用输入框里的码。</summary>
        public event Action<string> ApplyRequested;

        /// <summary>复制当前这张脸的码。</summary>
        public event Action CopyRequested;

        public CcSmartPanel()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Size = new Float2(392f, 300f);

            _code = new TextBox
            {
                WatermarkText = Prefix + "…",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 13f),
                TextColor = CcPalette.InkText,
                BackgroundColor = new Color(1f, 1f, 1f, 0.08f),
                Parent = this,
            };
        }

        /// <summary>输入框是否正在编辑（此时键盘字母属于文本，不该被面板当快捷键吃掉）。</summary>
        public bool IsEditingCode
        {
            get { return _code != null && _code.IsFocused; }
        }

        /// <summary>宿主灌入「当前这张脸」的码文本。</summary>
        public string CodeText
        {
            get { return _code.Text; }
            set { _code.Text = value ?? string.Empty; }
        }

        public void RefreshLayout()
        {
            _code.Bounds = new Rectangle(0f, 86f, Mathf.Max(80f, Width), 36f);
        }

        private Rectangle ApplyRect { get { return new Rectangle(0f, 130f, Width, 34f); } }

        private Rectangle CopyRect { get { return new Rectangle(0f, 172f, Width, 30f); } }

        private bool _pressedApply;
        private bool _pressedCopy;

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left)
            {
                return false;
            }

            _pressedApply = CcSculptSkin.Hit(ApplyRect, location);
            _pressedCopy = CcSculptSkin.Hit(CopyRect, location);
            return _pressedApply || _pressedCopy;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (_pressedApply && CcSculptSkin.Hit(ApplyRect, location))
            {
                _pressedApply = false;
                ApplyRequested?.Invoke(_code.Text);
                return true;
            }

            if (_pressedCopy && CcSculptSkin.Hit(CopyRect, location))
            {
                _pressedCopy = false;
                CopyRequested?.Invoke();
                return true;
            }

            _pressedApply = false;
            _pressedCopy = false;
            return false;
        }

        public override void Draw()
        {
            if (Width <= 0f)
            {
                base.Draw();
                return;
            }

            CcDraw.Text("捏脸码", new Rectangle(0f, 0f, Width, 24f),
                InkWashTheme.FontRole.Display, 20f, CcPalette.InkText, TextAlignment.Near);
            CcDraw.Text("粘贴 " + Prefix + "… 复刻码，作为一步历史套用（可撤销）",
                new Rectangle(0f, 28f, Width, 18f), InkWashTheme.FontRole.Body, 12f, CcSculptSkin.Muted, TextAlignment.Near);

            Rectangle apply = ApplyRect;
            InkRenderHelper.FillRoundedRectangle(apply, InkWashTheme.RadiusSm, new Color(0.86f, 0.70f, 0.45f, 0.92f));
            CcDraw.Text("套用复刻码", apply, InkWashTheme.FontRole.Heading, 14f, CcSculptSkin.PaperInk);

            Rectangle copy = CopyRect;
            InkRenderHelper.FillRoundedRectangle(copy, InkWashTheme.RadiusSm, new Color(1f, 1f, 1f, 0.10f));
            CcDraw.Text("复制当前捏脸码到剪贴板", copy, InkWashTheme.FontRole.Body, 13f, CcPalette.InkText);

            // 未接入的两项：如实置灰，不摆假入口。
            CcDraw.Text("照片捏脸 · 未接入（本工程无算法后端）",
                new Rectangle(0f, 214f, Width, 18f), InkWashTheme.FontRole.Body, 12f,
                new Color(CcSculptSkin.Faint.R, CcSculptSkin.Faint.G, CcSculptSkin.Faint.B, 0.55f), TextAlignment.Near);
            CcDraw.Text("音色捏脸 · 未接入（同上）",
                new Rectangle(0f, 236f, Width, 18f), InkWashTheme.FontRole.Body, 12f,
                new Color(CcSculptSkin.Faint.R, CcSculptSkin.Faint.G, CcSculptSkin.Faint.B, 0.55f), TextAlignment.Near);

            base.Draw();
        }
    }
}
