using System;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink
{
    /// <summary>
    /// 设置类页面的共用行内控件集合。
    /// <para>
    /// 原先是 <c>SettingsPage</c> 里的私有内嵌类，音频页与路牌页也要用同一套视觉，
    /// 因此上提为公共控件，三页共用一份实现，避免三处各自画一遍开关/下拉/分类钮。
    /// </para>
    /// </summary>
    public sealed class InkCategoryButton : ContainerControl
    {
        private readonly Label _icon;
        private readonly Label _text;
        private readonly Label _count;
        private bool _active;
        private bool _hovered;

        /// <summary>点击（左键按下即触发，与设置页分类钮一致）。</summary>
        public event Action Clicked;

        /// <summary>是否选中：选中时文字转亮金并画左侧 3px 金条。</summary>
        public bool Active
        {
            get => _active;
            set
            {
                _active = value;
                _text.TextColor = value
                    ? (InkFlatTokens.Enabled ? InkFlatTokens.TextPrimary : InkWashTheme.GoldBright)
                    : InkFlatTokens.SecondaryText;
                _icon.TextColor = value
                    ? (InkFlatTokens.Enabled ? InkFlatTokens.Accent : InkWashTheme.GoldBright)
                    : InkFlatTokens.MutedText;
                if (_count != null) _count.TextColor = value
                    ? (InkFlatTokens.Enabled ? InkFlatTokens.Accent : InkWashTheme.GoldBright)
                    : InkWashTheme.TextDisabled;
            }
        }

        /// <summary>更新右侧计数（如 "5"）；传空则隐藏。</summary>
        public void SetCount(string count)
        {
            if (_count == null) return;
            _count.Text = count ?? string.Empty;
            _count.Visible = !string.IsNullOrEmpty(count);
        }

        public InkCategoryButton(string icon, string text)
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;

            _icon = new Label
            {
                Text = icon,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 14f),
                TextColor = InkWashTheme.TextTertiary,
                HorizontalAlignment = TextAlignment.Center,
                VerticalAlignment = TextAlignment.Center,
                Location = new Float2(12f, 10f),
                Size = new Float2(34f, 34f),
            };
            AddChild(_icon);

            _text = new Label
            {
                Text = text,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 15f),
                TextColor = InkWashTheme.PaperAged,
                VerticalAlignment = TextAlignment.Center,
                Location = new Float2(58f, 0f),
            };
            AddChild(_text);

            _count = new Label
            {
                Text = string.Empty,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 11f),
                TextColor = InkWashTheme.TextDisabled,
                HorizontalAlignment = TextAlignment.Far,
                VerticalAlignment = TextAlignment.Center,
                Visible = false,
            };
            AddChild(_count);
        }

        protected override void OnSizeChanged()
        {
            base.OnSizeChanged();
            if (_text != null) _text.Size = new Float2(Mathf.Max(0f, Width - 96f), Height);
            if (_count != null)
            {
                _count.Location = new Float2(Mathf.Max(0f, Width - 44f), 0f);
                _count.Size = new Float2(32f, Height);
            }
        }

        public override void OnMouseEnter(Float2 location)
        {
            base.OnMouseEnter(location);
            _hovered = true;
        }

        public override void OnMouseLeave()
        {
            base.OnMouseLeave();
            _hovered = false;
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left)
            {
                Clicked?.Invoke();
                return true;
            }
            return base.OnMouseDown(location, button);
        }

        public override void Draw()
        {
            if (_active || _hovered)
            {
                var rect = new Rectangle(0f, 0f, Width, Height);
                InkRenderHelper.FillRoundedRectangle(rect,
                    InkFlatTokens.Enabled ? 8f : InkWashTheme.RadiusMd,
                    _active
                        ? (InkFlatTokens.Enabled ? InkFlatTokens.Surface3 : InkWashTheme.GoldTrace)
                        : (InkFlatTokens.Enabled ? InkFlatTokens.WithAlpha(InkFlatTokens.Surface3, 0.55f) : InkWashTheme.BgHover));
                if (_active)
                    InkRenderHelper.FillRoundedRectangle(new Rectangle(0f, 10f, 3f, Height - 20f), 1.5f,
                        InkFlatTokens.Enabled ? InkFlatTokens.Accent : InkWashTheme.GoldPrimary);
            }
            base.Draw();
        }
    }

    /// <summary>行内下拉（点击循环切换选项，视觉与设置页一致）。</summary>
    public sealed class InkDropdown : ContainerControl
    {
        private readonly string[] _options;
        private readonly Label _valueLabel;
        private int _selectedIndex;
        private bool _hovered;

        public event Action<int> Changed;

        public int SelectedIndex
        {
            get => _selectedIndex;
            set
            {
                if (_options.Length == 0) return;
                _selectedIndex = value < 0 ? 0 : (value >= _options.Length ? _options.Length - 1 : value);
                _valueLabel.Text = _options[_selectedIndex];
            }
        }

        public InkDropdown(string[] options, int selected)
        {
            _options = options ?? Array.Empty<string>();
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            _valueLabel = new Label
            {
                Text = string.Empty,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 13f),
                TextColor = InkWashTheme.PaperBright,
                VerticalAlignment = TextAlignment.Center,
                Location = new Float2(14f, 0f),
            };
            AddChild(_valueLabel);
            SelectedIndex = selected;
        }

        protected override void OnSizeChanged()
        {
            base.OnSizeChanged();
            if (_valueLabel != null) _valueLabel.Size = new Float2(Mathf.Max(0f, Width - 40f), Height);
        }

        public override void OnMouseEnter(Float2 location)
        {
            base.OnMouseEnter(location);
            _hovered = true;
        }

        public override void OnMouseLeave()
        {
            base.OnMouseLeave();
            _hovered = false;
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left)
            {
                if (_options.Length > 0)
                {
                    SelectedIndex = (_selectedIndex + 1) % _options.Length;
                    Changed?.Invoke(_selectedIndex);
                }
                return true;
            }
            return base.OnMouseDown(location, button);
        }

        public override void Draw()
        {
            var rect = new Rectangle(0f, 0f, Width, Height);
            float radius = InkFlatTokens.Enabled ? InkFlatTokens.RadiusControl : InkWashTheme.RadiusSm;
            InkRenderHelper.FillRoundedRectangle(rect, radius,
                _hovered
                    ? (InkFlatTokens.Enabled ? InkFlatTokens.Surface4 : InkWashTheme.BaseElevated)
                    : (InkFlatTokens.Enabled ? InkFlatTokens.Surface3 : InkWashTheme.BaseTertiary));
            InkRenderHelper.DrawRoundedRectangle(rect, radius,
                _hovered
                    ? (InkFlatTokens.Enabled ? InkFlatTokens.HairlineStrong : InkWashTheme.BorderGold)
                    : InkFlatTokens.ControlBorder, 1f);
            base.Draw();
            float cx = Width - 17f;
            float cy = Height * 0.5f - 2f;
            Color color = _hovered
                ? (InkFlatTokens.Enabled ? InkFlatTokens.Accent : InkWashTheme.GoldBright)
                : InkFlatTokens.MutedText;
            Render2D.DrawLine(new Float2(cx - 5f, cy), new Float2(cx, cy + 5f), color, 1.5f);
            Render2D.DrawLine(new Float2(cx, cy + 5f), new Float2(cx + 5f, cy), color, 1.5f);
        }
    }

    /// <summary>金轨开关（点击切换，开＝金轨亮钮）。</summary>
    public sealed class InkToggle : ContainerControl
    {
        private bool _checked;

        public event Action<bool> CheckedChanged;

        public bool Checked
        {
            get => _checked;
            set
            {
                if (_checked == value) return;
                _checked = value;
            }
        }

        public InkToggle()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left)
            {
                _checked = !_checked;
                CheckedChanged?.Invoke(_checked);
                return true;
            }
            return base.OnMouseDown(location, button);
        }

        public override void Draw()
        {
            var rect = new Rectangle(0f, 0f, Width, Height);
            float radius = Height * 0.5f;
            InkRenderHelper.FillRoundedRectangle(rect, radius,
                _checked
                    ? (InkFlatTokens.Enabled ? InkFlatTokens.Accent : InkWashTheme.GoldPrimary * 0.3f)
                    : (InkFlatTokens.Enabled ? InkFlatTokens.Surface3 : InkWashTheme.BaseElevated));
            InkRenderHelper.DrawRoundedRectangle(rect, radius,
                _checked
                    ? (InkFlatTokens.Enabled ? InkFlatTokens.Accent : InkWashTheme.GoldDeep)
                    : InkFlatTokens.ControlBorder, 1f);
            float thumbRadius = (Height - 4f) * 0.5f;
            var center = new Float2(_checked ? Width - 2f - thumbRadius : 2f + thumbRadius, Height * 0.5f);
            InkRenderHelper.FillCircle(center, thumbRadius,
                _checked
                    ? (InkFlatTokens.Enabled ? InkFlatTokens.OnAccent : InkWashTheme.GoldBright)
                    : (InkFlatTokens.Enabled ? InkFlatTokens.TextTertiary : InkWashTheme.PaperDark));
        }
    }
}
