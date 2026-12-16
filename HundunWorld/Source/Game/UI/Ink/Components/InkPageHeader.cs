using System;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Components
{
    /// <summary>
    /// 奇珍阁式页头：宋体大标题 + 疏排副题 + 渐隐金线 + 朱印。
    /// <para>
    /// 纯视觉组件，不处理返回/货币（各页顶栏保留自己的业务控件）。
    /// 构造后加入页面，调用 <see cref="ApplyLayout"/> 或使用固定坐标即可；
    /// 默认按 1920×1080 设计空间定位（x=56，标题 y=92）。
    /// </para>
    /// </summary>
    public class InkPageHeader : ContainerControl
    {
        private const float TitleY = 0f;
        private const float TitleH = 58f;
        private const float SubtitleY = 60f;
        private const float SubtitleH = 24f;
        private const float RuleY = 94f;

        private const float DenseTitleY = -6f;
        private const float DenseTitleH = 44f;
        private const float DenseSubtitleY = 38f;
        private const float DenseRuleY = 70f;
        private bool _dense;

        private readonly Label _title;
        private readonly Label _subtitle;
        private readonly InkPanel _seal;
        private readonly Label _sealLabel;
        private readonly ContainerControl[] _rules;

        private float _pad = 56f;
        private float _sealSize = 56f;
        private bool _showSeal = true;

        /// <summary>主标题。</summary>
        public string Title
        {
            get => _title.Text;
            set => _title.Text = value ?? string.Empty;
        }

        /// <summary>副题，建议「英文 / 一句中文」；为空时隐藏。</summary>
        public string Subtitle
        {
            get => _subtitle.Text;
            set
            {
                _subtitle.Text = value ?? string.Empty;
                _subtitle.Visible = !string.IsNullOrEmpty(value);
            }
        }

        /// <summary>朱印中的单字；为空时隐藏印章。</summary>
        public string SealText
        {
            get => _sealLabel.Text;
            set
            {
                _sealLabel.Text = value ?? string.Empty;
                _showSeal = !string.IsNullOrEmpty(value);
                _seal.Visible = _showSeal;
            }
        }

        /// <summary>标题字号（默认 46，页面空间紧张时可降到 38）。</summary>
        public float TitleFontSize
        {
            get => _title.Font.Size;
            set => _title.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, value, _title.Text);
        }

        /// <summary>左右页边距，默认与奇珍阁一致 56。</summary>
        public float Padding
        {
            get => _pad;
            set { _pad = value; ApplyLayout(); }
        }

        /// <summary>
        /// 紧凑规格：30px 标题、副题与金线收进 70px 高，适合三栏工具页。
        /// 切换后需由页面同步调整自身内容起始 Y。
        /// </summary>
        public bool Dense
        {
            get => _dense;
            set
            {
                if (_dense == value) return;
                _dense = value;
                _title.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, value ? 30f : 46f, _title.Text);
                _sealSize = value ? 42f : 56f;
                ApplyLayout();
            }
        }

        public InkPageHeader()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            AnchorPreset = AnchorPresets.TopLeft;
            Location = new Float2(0f, 92f);
            Size = new Float2(UILayout.RefWidth, 150f);

            _title = new Label
            {
                Text = string.Empty,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 46f),
                TextColor = InkFlatTokens.TitleText,
                HorizontalAlignment = TextAlignment.Near,
                VerticalAlignment = TextAlignment.Center,
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(_pad, TitleY),
                Size = new Float2(520f, TitleH),
                AutoFocus = false,
                ClipText = false,
            };
            AddChild(_title);

            _subtitle = new Label
            {
                Text = string.Empty,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 14f),
                TextColor = InkWashTheme.TextTertiary,
                HorizontalAlignment = TextAlignment.Near,
                VerticalAlignment = TextAlignment.Center,
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(_pad + 3f, SubtitleY),
                Size = new Float2(720f, SubtitleH),
                AutoFocus = false,
                ClipText = false,
            };
            AddChild(_subtitle);

            _rules = new ContainerControl[3];
            for (int i = 0; i < _rules.Length; i++)
            {
                float alpha = 0.24f - i * 0.075f;
                _rules[i] = new ContainerControl
                {
                    Height = 1f,
                    BackgroundColor = InkFlatTokens.Enabled
                        ? InkFlatTokens.Hairline
                        : new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, alpha),
                    AnchorPreset = AnchorPresets.TopLeft,
                    AutoFocus = false,
                };
                AddChild(_rules[i]);
            }

            _seal = new InkPanel
            {
                Radius = InkFlatTokens.Enabled ? InkFlatTokens.RadiusChip : InkWashTheme.RadiusMd,
                BorderThickness = InkFlatTokens.Enabled ? 1f : 2f,
                BorderColor = InkFlatTokens.Enabled
                    ? InkFlatTokens.WithAlpha(InkFlatTokens.Blood, 0.42f)
                    : new Color(InkWashTheme.VermilionPrimary.R, InkWashTheme.VermilionPrimary.G,
                        InkWashTheme.VermilionPrimary.B, 0.72f),
                BackgroundColor = InkFlatTokens.Enabled
                    ? InkFlatTokens.WithAlpha(InkFlatTokens.Blood, 0.10f)
                    : new Color(InkWashTheme.VermilionPrimary.R, InkWashTheme.VermilionPrimary.G,
                        InkWashTheme.VermilionPrimary.B, 0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                AutoFocus = false,
            };
            AddChild(_seal);

            _sealLabel = new Label
            {
                Text = "珍",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 26f, "珍"),
                TextColor = new Color(InkWashTheme.VermilionBright.R, InkWashTheme.VermilionBright.G,
                    InkWashTheme.VermilionBright.B, 0.92f),
                HorizontalAlignment = TextAlignment.Center,
                VerticalAlignment = TextAlignment.Center,
                AnchorPreset = AnchorPresets.StretchAll,
                Offsets = Margin.Zero,
                AutoFocus = false,
                ClipText = false,
            };
            _seal.AddChild(_sealLabel);

            ApplyLayout();
        }

        /// <summary>纯装饰页头：不参与命中测试，避免宽标题区盖住返回/货币按钮。</summary>
        public override bool ContainsPoint(ref Float2 location, bool precise = false)
        {
            return false;
        }

        /// <summary>按给定页面宽度排版（不改变自身 Location.Y）。</summary>
        public void ApplyLayout(float pageWidth)
        {
            Width = pageWidth;
            ApplyLayout();
        }

        private void ApplyLayout()
        {
            if (_title == null) return;

            float titleY = _dense ? DenseTitleY : TitleY;
            float titleH = _dense ? DenseTitleH : TitleH;
            float subtitleY = _dense ? DenseSubtitleY : SubtitleY;
            float ruleY = _dense ? DenseRuleY : RuleY;

            _title.Location = new Float2(_pad, titleY);
            _title.Size = new Float2(Mathf.Max(240f, Width - _pad * 2f - 120f), titleH);

            _subtitle.Location = new Float2(_pad + 3f, subtitleY);
            _subtitle.Size = new Float2(Mathf.Max(320f, Width - _pad * 2f - 120f), SubtitleH);

            _seal.Visible = _showSeal;
            if (_showSeal)
            {
                _seal.Size = new Float2(_sealSize, _sealSize);
                _seal.Location = new Float2(Mathf.Max(_pad, Width - _pad - _sealSize), _dense ? -4f : 4f);
            }

            // 标题右侧起笔，延伸到印章左侧；三段递减透明度形成飞白渐隐。
            float startX = _pad + (_dense ? 250f : 360f);
            float endX = Width - _pad - (_showSeal ? _sealSize + 24f : 0f);
            float total = Mathf.Max(0f, endX - startX);
            float segW = total / _rules.Length;
            for (int i = 0; i < _rules.Length; i++)
            {
                _rules[i].Visible = total > 40f;
                _rules[i].Location = new Float2(startX + i * segW, ruleY);
                _rules[i].Size = new Float2(segW + 0.5f, 1f);
            }
        }

        protected override void OnSizeChanged()
        {
            base.OnSizeChanged();
            ApplyLayout();
        }
    }
}
