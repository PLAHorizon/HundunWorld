using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.StyleSystem;
using System;

namespace HundunWorld.Game.UI.Ink.Pages.CharacterCreation
{
    /// <summary>
    /// 创角 / 选角舞台上的确认框用按钮（水墨扁平两态：实底主操作 / 描边次操作）。
    /// <para>
    /// 不复用 <c>InkButton</c> 的原因：本流程处在"暗天 + 地台"自铺舞台上，配色走
    /// <see cref="CcPalette"/> 那套深底浅字；且 <c>InkButton</c> 的字体按角色取，
    /// 中文字形要靠 <see cref="CcDraw"/> 的文本感知取字体兜住（否则打包后变方块）。
    /// </para>
    /// </summary>
    internal sealed class CcDialogButton : ContainerControl
    {
        private const float FontSize = 15f;

        private bool _pressed;
        private bool _hover;

        /// <summary>按钮文本。</summary>
        public string Text = string.Empty;

        /// <summary>true = 实底主操作（危险操作传朱红）；false = 描边次操作。</summary>
        public bool Filled;

        /// <summary>实底时的底色。</summary>
        public Color Accent = CcPalette.BrushGold;

        /// <summary>点击（在按钮内按下并抬起）。</summary>
        public event Action Activated;

        public CcDialogButton()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Size = new Float2(140f, 40f);
        }

        public override void OnMouseEnter(Float2 location)
        {
            _hover = true;
            base.OnMouseEnter(location);
        }

        public override void OnMouseLeave()
        {
            _hover = false;
            _pressed = false;
            base.OnMouseLeave();
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left)
                return false;

            // 必须先走 base：Flax 靠它建立鼠标捕获，否则 up 会派发给外层，按钮永远等不到点击。
            base.OnMouseDown(location, button);
            _pressed = true;
            return true;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            base.OnMouseUp(location, button);

            if (!_pressed)
                return false;

            _pressed = false;
            bool inside = location.X >= 0f && location.Y >= 0f && location.X <= Width && location.Y <= Height;
            if (inside)
                Activated?.Invoke();
            return true;
        }

        public override void Draw()
        {
            if (Width <= 0f || Height <= 0f)
            {
                base.Draw();
                return;
            }

            var rect = new Rectangle(0f, 0f, Width, Height);
            float radius = InkWashTheme.RadiusMd;

            if (Filled)
            {
                Color fill = _pressed
                    ? Color.Lerp(Accent, Color.Black, 0.22f)
                    : (_hover ? Color.Lerp(Accent, Color.White, 0.14f) : Accent);
                InkRenderHelper.FillRoundedRectangle(rect, radius, fill);
                InkRenderHelper.DrawRoundedRectangle(rect, radius, new Color(1f, 1f, 1f, 0.22f), 1f);
                CcDraw.Text(Text, rect, InkWashTheme.FontRole.Heading, FontSize, Color.White);
            }
            else
            {
                float fillAlpha = _pressed ? 0.14f : (_hover ? 0.09f : 0.03f);
                InkRenderHelper.FillRoundedRectangle(rect, radius, new Color(1f, 1f, 1f, fillAlpha));

                float lineAlpha = _hover ? 0.55f : 0.26f;
                InkRenderHelper.DrawRoundedRectangle(rect, radius,
                    new Color(CcPalette.InkText.R, CcPalette.InkText.G, CcPalette.InkText.B, lineAlpha), 1f);

                CcDraw.Text(Text, rect, InkWashTheme.FontRole.Heading, FontSize,
                    _hover ? CcPalette.InkText : CcPalette.InkIdle);
            }

            base.Draw();
        }
    }

    /// <summary>
    /// 选角阶段的模态确认框：整页压暗 + 居中墨色面板 + 标题/正文/后果说明 + 取消 / 确认两枚按钮。
    /// <para>
    /// 取代"点一次变『再点一次删除』"的二次点击方案——那种做法对玩家是隐式的：字变了才算进入确认态，
    /// 鼠标一动、切了选中角色、或超时都会静默取消，删除这种不可逆操作必须把"要删哪个角色"摆在明面上。
    /// </para>
    /// <para>
    /// 版式与交互按 <c>game-ui-system/ui-design-guidelines.md §4.7 ds-dialog</c>：
    /// 遮罩 <c>rgba(14,16,22,0.8)</c>、圆角 12、1px 金边、宽 520、标题楷书 22px、正文 14px；
    /// 按钮组右对齐、主操作在右、间距 8。**危险操作框不响应 Esc 与遮罩点击**（必须显式点按钮），
    /// 故本类不吃 Esc：Esc 由页面 <c>TryConsumeEscape</c> 吃掉后原地不动。
    /// </para>
    /// <para>
    /// 自绘而不走 <c>InkPageShell.OverlayLayer</c>：本页是创角阶段流里的<strong>自铺舞台页</strong>，
    /// 弹框的压暗层必须盖住页面自己的雾光与立绘（外壳叠加层与本页同坐标，但页面重建会被 UnloadPage
    /// 连根销毁，弹框留不下来）；挂在页内则是页面生命周期的一部分，导航走人就一起走。
    /// </para>
    /// </summary>
    public sealed class CcConfirmDialog : ContainerControl
    {
        /// <summary>面板宽度（设计像素，规范 ds-dialog 默认 520）。</summary>
        private const float PanelW = 520f;

        /// <summary>面板高度（设计像素）。</summary>
        private const float PanelH = 264f;

        /// <summary>面板内左右内边距。</summary>
        private const float PadX = 40f;

        /// <summary>标题左侧竖条宽度。</summary>
        private const float TitleBarW = 3f;

        private const float ConfirmW = 148f;
        private const float CancelW = 112f;
        private const float ButtonH = 38f;
        private const float ButtonGap = 8f;
        private const float BottomPad = 28f;

        /// <summary>
        /// 进场时长（规范 200ms：opacity 0→1 + scale 0.96→1）。
        /// 这个 Flax 版本的 <c>Control</c> 没有 Opacity，故只保留 scale 那半段——
        /// 整页根控件不能一起缩放（压暗层四边会露缝），缩放只作用在面板与按钮上。
        /// </summary>
        private const float EnterSeconds = 0.2f;

        /// <summary>遮罩：规范 rgba(14,16,22,0.8) 墨黑。</summary>
        private static readonly Color ScrimColor = new Color(14f / 255f, 16f / 255f, 22f / 255f, 0.8f);

        private string _title = "请确认";
        private string _message = string.Empty;
        private string _detail = string.Empty;

        private readonly CcDialogButton _confirmButton;
        private readonly CcDialogButton _cancelButton;

        private Rectangle _panelRect;
        private float _enterT = 1f;

        /// <summary>点了「确认」。</summary>
        public event Action Confirmed;

        /// <summary>点了「取消」。</summary>
        public event Action Cancelled;

        /// <summary>弹框是否开着。</summary>
        public bool IsOpen => Visible;

        public CcConfirmDialog()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            Offsets = Margin.Zero;
            // 压暗层不用 BackgroundColor：ContainerControl.Draw 会把底色铺在自作画之上，
            // 面板会被半透明的压暗色再盖一层。这里自己画，顺序可控。
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Visible = false;

            _cancelButton = new CcDialogButton
            {
                Text = "取消",
                Parent = this,
            };
            _cancelButton.Activated += Cancel;

            _confirmButton = new CcDialogButton
            {
                Text = "确认",
                Filled = true,
                Accent = CcPalette.SealRed,
                Parent = this,
            };
            _confirmButton.Activated += Confirm;
        }

        /// <summary>
        /// 打开确认框。<paramref name="detail"/> 用一句后果说明（说清"不可撤销"，不要再问一遍"确定吗"）。
        /// </summary>
        public void Show(string title, string message, string detail, string confirmText)
        {
            _title = string.IsNullOrEmpty(title) ? "请确认" : title;
            _message = message ?? string.Empty;
            _detail = detail ?? string.Empty;
            _confirmButton.Text = string.IsNullOrEmpty(confirmText) ? "确认" : confirmText;

            Visible = true;

            // Flax 的 Control 没有 BringToFront：重新挂一次父控件即排到兄弟节点末尾（最上层），
            // 否则后添加的角色行会画在压暗层之上。
            if (Parent != null)
            {
                var parent = Parent;
                Parent = null;
                Parent = parent;
            }

            _enterT = 0f;
            ApplyLayout();
        }

        /// <summary>收起（不触发任何事件）。</summary>
        public void Hide()
        {
            if (!Visible)
                return;

            Visible = false;
            _enterT = 1f;
        }

        /// <summary>取消：收起并通知订阅者（只由「取消」按钮触发；遮罩点击与 Esc 不关框）。</summary>
        public void Cancel()
        {
            if (!Visible)
                return;

            Hide();
            Cancelled?.Invoke();
        }

        /// <summary>确认：收起并通知订阅者。</summary>
        public void Confirm()
        {
            if (!Visible)
                return;

            Hide();
            Confirmed?.Invoke();
        }

        public override void Update(float dt)
        {
            base.Update(dt);

            if (!Visible || _enterT >= 1f)
                return;

            _enterT = CcPalette.Clamp01(_enterT + dt / EnterSeconds);
            ApplyLayout();
        }

        /// <summary>按当前页尺寸把面板与两枚按钮摆到中间（页面 RefreshLayout 与 <see cref="Show"/> 都调）。</summary>
        public void RefreshLayout()
        {
            ApplyLayout();
        }

        private void ApplyLayout()
        {
            if (Width <= 0f || Height <= 0f)
                return;

            // 进场缩放只作用于面板与按钮（0.96 → 1）；整页根控件若一起缩放，压暗层会在四边露出缝。
            float s = 0.96f + 0.04f * _enterT;
            float w = PanelW * s;
            float h = PanelH * s;

            _panelRect = new Rectangle(
                (Width - w) * 0.5f, (Height - h) * 0.5f, w, h);

            float buttonY = _panelRect.Bottom - BottomPad * s - ButtonH * s;

            _confirmButton.Size = new Float2(ConfirmW * s, ButtonH * s);
            _confirmButton.Location = new Float2(_panelRect.Right - PadX * s - ConfirmW * s, buttonY);

            _cancelButton.Size = new Float2(CancelW * s, ButtonH * s);
            _cancelButton.Location = new Float2(
                _confirmButton.Location.X - ButtonGap * s - CancelW * s, buttonY);
        }

        public override void Draw()
        {
            if (Width > 0f && Height > 0f)
            {
                // ① 全屏压暗：盖住雾光舞台与立绘，让面板成为唯一焦点。
                Render2D.FillRectangle(new Rectangle(0f, 0f, Width, Height), ScrimColor);

                // ② 居中面板。
                if (_panelRect.Width > 0f)
                    DrawPanel(_panelRect);
            }

            // ③ 子控件（两枚按钮）最后画，压在面板之上。
            base.Draw();
        }

        private void DrawPanel(Rectangle rect)
        {
            // 规范：圆角 12、1px 金边、双重阴影。
            const float radius = 12f;

            // 投影：两层半透明黑，靠边缘外扩模拟柔和落影（同 InkPanelElevated 的手法）。
            InkRenderHelper.FillRoundedRectangle(
                new Rectangle(rect.X - 6f, rect.Y + 10f, rect.Width + 12f, rect.Height),
                radius, new Color(0f, 0f, 0f, 0.24f));
            InkRenderHelper.FillRoundedRectangle(
                new Rectangle(rect.X - 2f, rect.Y + 6f, rect.Width + 4f, rect.Height),
                radius, new Color(0f, 0f, 0f, 0.36f));

            // 面板底：墨水深底（略偏蓝），压暗层之上仍能分出层次。
            InkRenderHelper.FillRoundedRectangle(rect, radius, new Color(0.055f, 0.063f, 0.086f, 0.98f));

            // 顶沿一道极淡的高光，让面板从压暗层里浮起来。
            Render2D.DrawLine(
                new Float2(rect.X + radius, rect.Y + 1f),
                new Float2(rect.Right - radius, rect.Y + 1f),
                new Color(1f, 1f, 1f, 0.07f), 1f);

            InkRenderHelper.DrawRoundedRectangle(rect, radius,
                new Color(CcPalette.BrushGold.R, CcPalette.BrushGold.G, CcPalette.BrushGold.B, 0.5f), 1f);

            // 标题：左侧朱红竖条当"危险/提醒"的印章式标记；楷书 22px。
            float titleY = rect.Y + 26f;
            Render2D.FillRectangle(
                new Rectangle(rect.X + PadX, titleY + 4f, TitleBarW, 22f), CcPalette.SealRed);

            CcDraw.Text(_title,
                new Rectangle(rect.X + PadX + TitleBarW + 12f, titleY, rect.Width - PadX * 2f - 20f, 30f),
                InkWashTheme.FontRole.Display, 22f, CcPalette.InkText, TextAlignment.Near);

            // 正文：要删谁（15px 纸白，比后果说明重一档）。
            CcDraw.Text(_message,
                new Rectangle(rect.X + PadX, rect.Y + 74f, rect.Width - PadX * 2f, 24f),
                InkWashTheme.FontRole.Heading, 15f, CcPalette.InkText, TextAlignment.Near);

            // 后果说明：14px 次要色。
            CcDraw.Text(_detail,
                new Rectangle(rect.X + PadX, rect.Y + 106f, rect.Width - PadX * 2f, 20f),
                InkWashTheme.FontRole.Body, 14f, CcPalette.InkIdle, TextAlignment.Near);

            // 正文与按钮之间的细分隔线。
            Render2D.DrawLine(
                new Float2(rect.X + PadX, rect.Y + 156f),
                new Float2(rect.Right - PadX, rect.Y + 156f),
                new Color(CcPalette.InkText.R, CcPalette.InkText.G, CcPalette.InkText.B, 0.14f), 1f);
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            // 压暗层必须吃住鼠标（无论左右键）：否则点空白会穿透到下面的角色行（切选中）
            // 与「Space 进入游戏」块；危险操作框也不以遮罩点击关闭，所以这里只吞不判。
            base.OnMouseDown(location, button);
            return true;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            base.OnMouseUp(location, button);
            return true;
        }
    }
}
