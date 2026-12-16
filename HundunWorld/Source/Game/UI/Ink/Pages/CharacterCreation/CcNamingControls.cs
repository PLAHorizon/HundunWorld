using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.Naming;
using HundunWorld.Game.UI.StyleSystem;
using System;

namespace HundunWorld.Game.UI.Ink.Pages.CharacterCreation
{
    /// <summary>命名页用的轻量分段选项：气质、字数。</summary>
    internal sealed class CcNamingOptionRow : ContainerControl
    {
        private readonly string[] _options;
        private readonly float[] _widths;
        private int _selected;
        private int _pressed = -1;

        public int Selected
        {
            get => _selected;
            set
            {
                int next = Mathf.Clamp(value, 0, _options.Length - 1);
                if (_selected == next)
                    return;
                _selected = next;
                SelectedChanged?.Invoke(_selected);
            }
        }

        public event Action<int> SelectedChanged;

        public CcNamingOptionRow(string[] options, int selected = 0)
        {
            _options = options ?? Array.Empty<string>();
            _widths = new float[_options.Length];
            _selected = Mathf.Clamp(selected, 0, Math.Max(0, _options.Length - 1));
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Height = 28f;

            for (int i = 0; i < _options.Length; i++)
                _widths[i] = Math.Max(52f, CcDraw.MeasureText(_options[i], 12.5f) + 20f);
        }

        public float PreferredWidth
        {
            get
            {
                float width = 0f;
                for (int i = 0; i < _widths.Length; i++)
                    width += _widths[i] + (i > 0 ? 6f : 0f);
                return width;
            }
        }

        private int HitTest(Float2 location)
        {
            float x = 0f;
            for (int i = 0; i < _options.Length; i++)
            {
                float right = x + _widths[i];
                if (location.X >= x && location.X <= right && location.Y >= 0f && location.Y <= Height)
                    return i;
                x = right + 6f;
            }
            return -1;
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left)
                return false;
            _pressed = HitTest(location);
            return _pressed >= 0;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (_pressed < 0)
                return false;
            int index = _pressed;
            _pressed = -1;
            if (HitTest(location) == index)
                Selected = index;
            return true;
        }

        public override void OnMouseLeave()
        {
            _pressed = -1;
            base.OnMouseLeave();
        }

        public override void Draw()
        {
            float x = 0f;
            for (int i = 0; i < _options.Length; i++)
            {
                var rect = new Rectangle(x, 0f, _widths[i], Height);
                bool active = i == _selected;
                bool pressed = i == _pressed;
                var fill = active
                    ? new Color(CcPalette.BrushGold.R, CcPalette.BrushGold.G, CcPalette.BrushGold.B, pressed ? 0.28f : 0.17f)
                    : new Color(1f, 1f, 1f, pressed ? 0.10f : 0.045f);
                InkRenderHelper.FillRoundedRectangle(rect, 2f, fill);
                InkRenderHelper.DrawRoundedRectangle(rect, 2f,
                    active ? new Color(CcPalette.BrushGold.R, CcPalette.BrushGold.G, CcPalette.BrushGold.B, 0.72f)
                           : new Color(1f, 1f, 1f, 0.13f), 1f);

                CcDraw.Text(_options[i], rect, InkWashTheme.FontRole.Heading, 12.5f,
                    active ? CcPalette.TextGold : CcPalette.InkIdle);
                x += _widths[i] + 6f;
            }

            base.Draw();
        }
    }

    /// <summary>三枚天机候选签之一。</summary>
    internal sealed class CcNameCandidateCard : ContainerControl
    {
        private CcNameCandidate _candidate;
        private bool _selected;
        private bool _pressed;
        private float _hover;

        public CcNameCandidate Candidate => _candidate;

        public bool Selected
        {
            get => _selected;
            set => _selected = value;
        }

        public event Action<CcNameCandidateCard> Chosen;

        public CcNameCandidateCard()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Size = new Float2(168f, 72f);
        }

        public void Bind(CcNameCandidate candidate, bool selected)
        {
            _candidate = candidate;
            _selected = selected;
            Visible = candidate != null;
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left || _candidate == null)
                return false;
            _pressed = true;
            return true;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (!_pressed)
                return false;
            _pressed = false;
            if (_candidate != null && location.X >= 0f && location.Y >= 0f && location.X <= Width && location.Y <= Height)
                Chosen?.Invoke(this);
            return true;
        }

        public override void OnMouseMove(Float2 location)
        {
            _hover = 1f;
            base.OnMouseMove(location);
        }

        public override void OnMouseLeave()
        {
            _hover = 0f;
            _pressed = false;
            base.OnMouseLeave();
        }

        public override void Draw()
        {
            if (_candidate == null)
            {
                base.Draw();
                return;
            }

            var rect = new Rectangle(0.5f, 0.5f, Mathf.Max(1f, Width - 1f), Mathf.Max(1f, Height - 1f));
            float goldAlpha = _selected ? 0.72f : 0.20f + _hover * 0.22f;
            var fill = _selected
                ? new Color(CcPalette.BrushGold.R, CcPalette.BrushGold.G, CcPalette.BrushGold.B, 0.13f)
                : new Color(0.07f, 0.08f, 0.10f, 0.42f + _hover * 0.08f);
            InkRenderHelper.FillRoundedRectangle(rect, 3f, fill);
            InkRenderHelper.DrawRoundedRectangle(rect, 3f,
                new Color(CcPalette.BrushGold.R, CcPalette.BrushGold.G, CcPalette.BrushGold.B, goldAlpha), 1f);

            if (_selected)
            {
                Render2D.FillRectangle(new Rectangle(0f, 10f, 2f, Height - 20f), CcPalette.BrushGold);
            }

            CcDraw.Text(_candidate.FullName, new Rectangle(8f, 9f, Width - 16f, 30f),
                InkWashTheme.FontRole.Display, 21f, _selected ? CcPalette.TextGold : CcPalette.InkText);
            CcDraw.Text(_candidate.Pinyin, new Rectangle(8f, 42f, Width - 16f, 16f),
                InkWashTheme.FontRole.Body, 10.5f, CcPalette.InkIdle);

            base.Draw();
        }
    }
}
