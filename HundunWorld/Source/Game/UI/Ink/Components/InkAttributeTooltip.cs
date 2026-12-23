using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI;
using HundunWorld.Game.UI.StyleSystem;
using System;
using System.Collections.Generic;

namespace HundunWorld.Game.UI.Ink.Components
{
    /// <summary>
    /// 三段式属性 ToolBar 悬停提示控件。
    /// 对应角色属性面板/装备栏悬停时弹出的属性详情浮窗，采用"头部 + 中部 + 下部"三段式布局：
    /// <list type="bullet">
    ///   <item>头部（48px）：左侧 32x32 图标（<see cref="Texture"/>，为 null 时绘制元素色圆点占位），
    ///     右侧属性名（<see cref="InkWashTheme.FontRole.Heading"/> 15px，<see cref="InkWashTheme.TextBrand"/>），
    ///     底部 1px 金色分隔线（<see cref="InkWashTheme.GoldPrimary"/>）。</item>
    ///   <item>中部（自适应）：核心信息多行文本（<see cref="InkWashTheme.FontRole.Body"/> 12px，<see cref="InkWashTheme.PaperBright"/>），
    ///     如"当前：3200\n基础：2800\n加成：+400"。</item>
    ///   <item>下部（自适应）：附加信息（<see cref="InkWashTheme.FontRole.Body"/> 11px，<see cref="InkWashTheme.TextTertiary"/>）
    ///     与可追加项列表（每行前缀 "·"），底部留 8px 内边距。</item>
    /// </list>
    /// 视觉采用 <see cref="InkWashTheme.BaseSecondary"/> 深色背景 + <see cref="InkWashTheme.BorderGold"/> 2px 金边
    /// + <see cref="InkWashTheme.GoldBright"/> 内描边高亮，外围绘制 4px 偏移半透明黑色阴影。
    /// 固定宽度 240px，高度按内容自适应（最小 180px）。作为顶层浮窗使用，由父控件 <c>AddChild</c> 并置顶。
    /// </summary>
    public class InkAttributeTooltip : ContainerControl
    {
        // ===================================================================
        // 布局常量
        // =======================================================================

        /// <summary>控件宽度下限（像素，内容更窄时保持此宽）</summary>
        private const float TooltipWidth = 240f;

        /// <summary>内容自适应宽度的上限（像素）。放宽到 560 让五行/战斗属性的长描述尽量单行完整显示，避免折行后高度算漏。</summary>
        private const float MaxTooltipWidth = 560f;

        /// <summary>控件最小高度（像素）</summary>
        private const float MinHeight = 120f;

        /// <summary>左右内边距（像素）</summary>
        private const float Padding = 12f;

        /// <summary>头部高度（像素）</summary>
        private const float HeaderHeight = 48f;

        /// <summary>头部图标尺寸（像素）</summary>
        private const float IconSize = 32f;

        /// <summary>段落间距（像素）</summary>
        private const float SectionGap = 8f;

        /// <summary>中部核心信息行高兜底值（字体度量取不到时使用；12px CJK 实测约 25px）</summary>
        private const float CoreLineHeight = 25f;

        /// <summary>中部核心信息字号</summary>
        private const float CoreFontSize = 12f;

        /// <summary>下部附加信息行高兜底值（11px CJK 实测约 23px）</summary>
        private const float AdditionalLineHeight = 23f;

        /// <summary>下部附加信息字号</summary>
        private const float AdditionalFontSize = 11f;

        /// <summary>追加项行高兜底值（像素）</summary>
        private const float AppendLineHeight = 23f;

        /// <summary>附加信息与追加项之间的间距（像素）</summary>
        private const float AppendGap = 4f;

        /// <summary>底部内边距（像素，含底部装饰带空间）</summary>
        private const float BottomPadding = 22f;

        /// <summary>显示位置默认偏移（鼠标右下方 10 像素，左上角基准）</summary>
        private const float ShowOffset = 10f;

        /// <summary>外边框厚度（像素）</summary>
        private const float BorderThickness = 2f;

        /// <summary>内描边高亮厚度（像素）</summary>
        private const float InnerBorderThickness = 1f;

        /// <summary>内描边距外边框的内缩量（像素，距 2px 外边框内侧 1px）</summary>
        private const float InnerBorderInset = 3f;

        /// <summary>阴影偏移量（像素）</summary>
        private const float ShadowOffset = 4f;

        /// <summary>阴影色（半透明黑色）</summary>
        private static readonly Color ShadowColor = new Color(0f, 0f, 0f, 0.12f);

        /// <summary>四角金色装饰的尺寸（像素，对应 popup-verification.html 的 corner-ornament 18px）</summary>
        private const float CornerSize = 18f;

        /// <summary>四角金色装饰的线宽（像素）</summary>
        private const float CornerLineThickness = 1f;

        /// <summary>顶部装饰带线条最大宽度（像素）</summary>
        private const float TopBandLineMaxWidth = 120f;

        /// <summary>底部装饰带线条最大宽度（像素）</summary>
        private const float BottomBandLineMaxWidth = 120f;

        /// <summary>品质强调边框厚度（像素，装备类 Tooltip 使用）</summary>
        private const float QualityBorderThickness = 2f;

        /// <summary>纸色质感叠加层的透明度（模拟 noise 纹理）</summary>
        private const float PaperTextureOpacity = 0.04f;

        // ===================================================================
        // 水墨动画（深墨主题专属）：小墨竹 + 淡墨晕染，借鉴 InkLivingBackdrop
        // ===================================================================

        /// <summary>墨竹色（淡冷墨，压得比文字弱，只作背景层次）</summary>
        private static readonly Color BambooInk = new Color(150f / 255f, 168f / 255f, 188f / 255f, 1f);

        /// <summary>晕染墨色（比竹更冷更淡的一层雾）</summary>
        private static readonly Color WashInk = new Color(172f / 255f, 193f / 255f, 218f / 255f, 1f);

        /// <summary>竹林随风摆动的角速度（弧度/秒）</summary>
        private const float BambooSwaySpeed = 0.42f;

        /// <summary>墨雾漂移周期（秒）</summary>
        private const float WashDriftPeriod = 24f;

        /// <summary>单片竹叶的细分段数</summary>
        private const int LeafSegments = 10;

        /// <summary>竹叶三角缓冲（每段 2 三角形 = 6 顶点），复用避免每帧分配</summary>
        private static readonly Float2[] LeafTris = new Float2[LeafSegments * 6];

        /// <summary>墨点数量（固定种子，避免每帧随机闪烁）</summary>
        private const int MoteCount = 5;

        private struct MoteSeed
        {
            public float X, Y, Radius, Alpha, Phase;
        }
        private static readonly MoteSeed[] Motes = BuildMotes();

        private static MoteSeed[] BuildMotes()
        {
            var rng = new Random(20261209);
            var arr = new MoteSeed[MoteCount];
            for (int i = 0; i < arr.Length; i++)
            {
                arr[i] = new MoteSeed
                {
                    X = 0.12f + (float)rng.NextDouble() * 0.76f,
                    Y = (float)rng.NextDouble(),
                    Radius = 0.9f + (float)rng.NextDouble() * 1.4f,
                    Alpha = 0.10f + (float)rng.NextDouble() * 0.14f,
                    Phase = (float)rng.NextDouble() * Mathf.TwoPi,
                };
            }
            return arr;
        }

        /// <summary>当前 Tooltip 的品质强调色（null 表示使用默认金色边框）</summary>
        private Color? _qualityBorderColor;

        /// <summary>当前实际宽度（初值 = TooltipWidth，ApplyLayout 按内容测量后自适应）</summary>
        private float _width = TooltipWidth;

        /// <summary>
        /// 深墨配色开关：true 时面板用 BaseSecondary 深底 + 浅色文字（配暗色 Ink 页面），
        /// false（默认）保持纸色面板（popup-verification 规范）。赋值即重刷已建 Label 配色。
        /// </summary>
        public bool DarkTheme
        {
            get => _darkTheme;
            set
            {
                if (_darkTheme == value) return;
                _darkTheme = value;
                ApplyThemeColors();
            }
        }
        private bool _darkTheme;

        private Color NameTextColor => _darkTheme
            ? (InkFlatTokens.Enabled ? InkFlatTokens.TextPrimary : InkWashTheme.GoldBright)
            : InkWashTheme.TextOnPaper;
        private Color CoreTextColor => _darkTheme
            ? (InkFlatTokens.Enabled ? InkFlatTokens.TextPrimary : InkWashTheme.PaperBright)
            : InkWashTheme.TextOnPaper;
        private Color AdditionalTextColor => _darkTheme
            ? (InkFlatTokens.Enabled ? InkFlatTokens.TextSecondary : InkWashTheme.TextSecondary)
            : InkWashTheme.PaperDark;

        /// <summary>把当前主题的配色应用到全部已建 Label（构造后切换 DarkTheme 时由 setter 调用）。</summary>
        private void ApplyThemeColors()
        {
            if (_nameLabel != null) _nameLabel.TextColor = NameTextColor;
            if (_coreLabel != null) _coreLabel.TextColor = CoreTextColor;
            if (_additionalLabel != null) _additionalLabel.TextColor = AdditionalTextColor;
            for (int i = 0; i < _appendLabels.Count; i++)
                if (_appendLabels[i] != null) _appendLabels[i].TextColor = AdditionalTextColor;
        }

        // ===================================================================
        // 子控件引用
        // =======================================================================

        /// <summary>头部属性名 Label</summary>
        private Label _nameLabel;

        /// <summary>中部核心信息 Label（多行）</summary>
        private Label _coreLabel;

        /// <summary>下部附加信息 Label</summary>
        private Label _additionalLabel;

        /// <summary>下部追加项 Label 列表（每行前缀 "·"）</summary>
        private List<Label> _appendLabels = new List<Label>();

        // ===================================================================
        // 数据字段
        // =======================================================================

        /// <summary>头部图标（为 null 时绘制元素色圆点占位）</summary>
        private Texture _icon;

        /// <summary>属性名文本</summary>
        private string _name = string.Empty;

        /// <summary>中部核心信息文本（支持 \n 多行）</summary>
        private string _coreInfo = string.Empty;

        /// <summary>下部附加信息文本</summary>
        private string _additionalInfo = string.Empty;

        /// <summary>下部可追加项列表（如装备来源）</summary>
        private List<string> _appendableItems = new List<string>();

        // ===================================================================
        // 构造函数
        // =======================================================================

        /// <summary>
        /// 构造函数：初始化三段式子 Label，初始 <see cref="Visible"/> 为 false。
        /// 默认尺寸 240x180（最小高度），<see cref="SetData"/> 时按内容重新计算高度。
        /// </summary>
        public InkAttributeTooltip()
        {
            AnchorPreset = AnchorPresets.TopLeft;
            ClipChildren = false;
            AutoFocus = false;
            BackgroundColor = Color.Transparent;
            Size = new Float2(TooltipWidth, MinHeight);
            Visible = false;

            try
            {
                BuildLabels();
                ApplyLayout();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[InkAttributeTooltip] 初始化失败: {ex.Message}");
            }
        }

        // ===================================================================
        // 子控件构建
        // =======================================================================

        /// <summary>
        /// 构建头部/中部/下部三个固定 Label。
        /// 追加项 Label 由 <see cref="RebuildAppendLabels"/> 动态管理。
        /// </summary>
        private void BuildLabels()
        {
            // 头部属性名 Label（深墨主题用金色强调；纸色主题用纸上文字色）
            _nameLabel = new Label
            {
                Text = string.Empty,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 15f),
                TextColor = NameTextColor,
                HorizontalAlignment = TextAlignment.Near,
                VerticalAlignment = TextAlignment.Center,
                Wrapping = TextWrapping.WrapWords,
                ClipText = false,
                AnchorPreset = AnchorPresets.TopLeft,
            };
            AddChild(_nameLabel);

            // 中部核心信息 Label
            _coreLabel = new Label
            {
                Text = string.Empty,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, CoreFontSize),
                TextColor = CoreTextColor,
                HorizontalAlignment = TextAlignment.Near,
                VerticalAlignment = TextAlignment.Near,
                Wrapping = TextWrapping.WrapWords,
                ClipText = false,
                AnchorPreset = AnchorPresets.TopLeft,
            };
            AddChild(_coreLabel);

            // 下部附加信息 Label（弱化层级）
            _additionalLabel = new Label
            {
                Text = string.Empty,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, AdditionalFontSize),
                TextColor = AdditionalTextColor,
                HorizontalAlignment = TextAlignment.Near,
                VerticalAlignment = TextAlignment.Near,
                Wrapping = TextWrapping.WrapWords,
                ClipText = false,
                AnchorPreset = AnchorPresets.TopLeft,
            };
            AddChild(_additionalLabel);
        }

        /// <summary>
        /// 根据 <see cref="_appendableItems"/> 重建下部追加项 Label 列表。
        /// 每行文本前缀 "· "，字号 11，<see cref="InkWashTheme.TextTertiary"/> 色。
        /// 旧 Label 先从父控件移除再清空列表。
        /// </summary>
        private void RebuildAppendLabels()
        {
            // 移除旧 Label
            for (int i = 0; i < _appendLabels.Count; i++)
            {
                var label = _appendLabels[i];
                if (label != null)
                {
                    RemoveChild(label);
                }
            }
            _appendLabels.Clear();

            if (_appendableItems == null)
                return;

            for (int i = 0; i < _appendableItems.Count; i++)
            {
                string item = _appendableItems[i] ?? string.Empty;
                var label = new Label
                {
                    Text = "· " + item,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, AdditionalFontSize),
                    TextColor = AdditionalTextColor,
                    HorizontalAlignment = TextAlignment.Near,
                    VerticalAlignment = TextAlignment.Near,
                    Wrapping = TextWrapping.WrapWords,
                    ClipText = false,
                    AnchorPreset = AnchorPresets.TopLeft,
                };
                AddChild(label);
                _appendLabels.Add(label);
            }
        }

        // ===================================================================
        // 公共 API
        // =======================================================================

        /// <summary>
        /// 设置提示控件数据，更新各 Label 文本与图标引用，并重新计算高度与布局。
        /// </summary>
        /// <param name="icon">头部图标，为 null 时绘制元素色圆点占位</param>
        /// <param name="name">属性名</param>
        /// <param name="coreInfo">中部核心信息（支持 \n 多行，如"当前：3200\n基础：2800\n加成：+400"）</param>
        /// <param name="additionalInfo">下部附加信息</param>
        /// <param name="appendableItems">下部可追加项列表（如装备来源），每行前缀 "·"</param>
        public void SetData(
            Texture icon,
            string name,
            string coreInfo,
            string additionalInfo,
            List<string> appendableItems)
        {
            try
            {
                _icon = icon;
                _name = name ?? string.Empty;
                _coreInfo = coreInfo ?? string.Empty;
                _additionalInfo = additionalInfo ?? string.Empty;
                _appendableItems = appendableItems ?? new List<string>();

                if (_nameLabel != null)
                    _nameLabel.Text = _name;
                if (_coreLabel != null)
                    _coreLabel.Text = _coreInfo;
                if (_additionalLabel != null)
                    _additionalLabel.Text = _additionalInfo;

                RebuildAppendLabels();
                ApplyLayout();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[InkAttributeTooltip] SetData 失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 设置品质强调边框色（装备类 Tooltip 使用）。
        /// 传入 null 恢复默认金色边框；传入品质色（如 <see cref="InkWashTheme.QualityLegendary"/>）
        /// 则外边框采用该色，强化装备品质识别度。
        /// </summary>
        /// <param name="qualityColor">品质色，null 恢复默认</param>
        public void SetQualityBorderColor(Color? qualityColor)
        {
            _qualityBorderColor = qualityColor;
        }

        /// <summary>
        /// 显示并定位提示控件。
        /// 接收屏幕物理坐标（通常由触发控件的 <see cref="Control.PointToScreen"/> 转换得到），
        /// 通过 <see cref="Control.PointFromScreen"/> 转换为父控件本地逻辑坐标后，
        /// 将控件左上角定位到鼠标右下方 <see cref="ShowOffset"/> 像素处；
        /// 若超出父控件边界则自动向左/向上偏移，确保完整可见。
        /// </summary>
        /// <param name="screenPosition">鼠标在屏幕物理坐标系中的坐标</param>
        public void Show(Float2 screenPosition)
        {
            try
            {
                ApplyLayout(); // 确保高度为最新内容高度

                // 触发控件传入的是屏幕物理坐标（PointToScreen 结果）。
                // 需要转换为父控件本地逻辑坐标，才能正确设置 Location。
                // PointFromScreen 会处理 DpiScale、窗口位置及所有父级变换。
                Float2 localPos = Parent != null
                    ? Parent.PointFromScreen(screenPosition)
                    : screenPosition;

                // Tooltip 本地坐标 = 鼠标在父控件中的本地坐标 + 右下偏移
                float x = localPos.X + ShowOffset;
                float y = localPos.Y + ShowOffset;

                // 边界溢出检测：使用父控件尺寸（逻辑坐标）作为边界，
                // 避免父控件尺寸小于屏幕时 Tooltip 被误判溢出而偏移到不可见区域。
                float boundsW = Parent?.Width ?? Screen.Size.X;
                float boundsH = Parent?.Height ?? Screen.Size.Y;

                // 右边界溢出 → 向左偏移到鼠标左侧
                if (x + Width > boundsW)
                    x = localPos.X - Width - ShowOffset;

                // 下边界溢出 → 向上偏移到鼠标上方
                if (y + Height > boundsH)
                    y = localPos.Y - Height - ShowOffset;

                // 防止负坐标（相对于父控件本地坐标系）
                if (x < 0f)
                    x = 0f;
                if (y < 0f)
                    y = 0f;

                FlaxEngine.Debug.Log($"[InkAttributeTooltip] Show screenPos={screenPosition} localPos={localPos} parentLoc={Parent?.Location ?? Float2.Zero} parentSize={Parent?.Size ?? Float2.Zero} local=({x},{y}) size={Width}x{Height}");
                Location = new Float2(x, y);
                Visible = true;
                // Flax的Control类没有BringToFront API，通过重新添加到父控件末尾实现置顶
                // 确保Tooltip不被后添加的装饰层/面板遮挡
                if (Parent != null)
                {
                    var parent = Parent;
                    Parent = null;
                    Parent = parent;
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[InkAttributeTooltip] Show 失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 隐藏提示控件。
        /// </summary>
        public void Hide()
        {
            Visible = false;
        }

        // ===================================================================
        // 布局计算
        // =======================================================================

        /// <summary>
        /// 根据当前文本内容重新计算宽度（按最长行测量，240~420 自适应）与各 Label 位置、总高度。
        /// </summary>
        private void ApplyLayout()
        {
            // 0. 宽度自适应：取"头部图标+名 / 核心信息 / 附加信息 / 追加项"最长行 + 边距
            float nameX = Padding + IconSize + SectionGap;
            float required = TooltipWidth;
            required = Mathf.Max(required, nameX + Padding + MeasureMaxLine(_name, _nameLabel?.Font));
            required = Mathf.Max(required, Padding * 2f + MeasureMaxLine(_coreInfo, _coreLabel?.Font));
            required = Mathf.Max(required, Padding * 2f + MeasureMaxLine(_additionalInfo, _additionalLabel?.Font));
            for (int i = 0; i < _appendLabels.Count; i++)
                required = Mathf.Max(required, Padding * 2f + MeasureMaxLine(_appendLabels[i]?.Text, _appendLabels[i]?.Font));
            _width = Mathf.Min(required, MaxTooltipWidth);

            float contentWidth = _width - Padding * 2f;

            // 1. 头部：属性名 Label（图标在 Draw 中绘制）
            if (_nameLabel != null)
            {
                _nameLabel.Location = new Float2(nameX, 0f);
                _nameLabel.Size = new Float2(_width - nameX - Padding, HeaderHeight);
            }

            // 2. 中部：核心信息 Label（按实际折行行数算高度，避免长行折行后末行被裁）
            float coreY = HeaderHeight + SectionGap;
            int coreLines = MeasureWrappedLineCount(_coreInfo, _coreLabel?.Font, contentWidth);
            float coreLineH = GetFontLineHeight(_coreLabel?.Font, CoreFontSize, CoreLineHeight);
            float coreHeight = coreLines * coreLineH;
            if (_coreLabel != null)
            {
                _coreLabel.Location = new Float2(Padding, coreY);
                _coreLabel.Size = new Float2(contentWidth, coreHeight);
            }

            // 3. 下部：附加信息 Label
            float additionalY = coreY + coreHeight + SectionGap;
            bool hasAdditional = !string.IsNullOrEmpty(_additionalInfo);
            int additionalLines = hasAdditional
                ? MeasureWrappedLineCount(_additionalInfo, _additionalLabel?.Font, contentWidth)
                : 0;
            float additionalLineH = GetFontLineHeight(_additionalLabel?.Font, AdditionalFontSize, AdditionalLineHeight);
            float additionalHeight = additionalLines * additionalLineH;
            if (_additionalLabel != null)
            {
                _additionalLabel.Location = new Float2(Padding, additionalY);
                _additionalLabel.Size = new Float2(contentWidth, additionalHeight);
                _additionalLabel.Visible = hasAdditional;
            }

            // 4. 下部：追加项 Label 列表（每项按自身折行数分配高度，逐项累加）
            float appendY = additionalY + additionalHeight + (hasAdditional ? AppendGap : 0f);
            for (int i = 0; i < _appendLabels.Count; i++)
            {
                var label = _appendLabels[i];
                if (label == null)
                    continue;
                int lines = MeasureWrappedLineCount(label.Text, label.Font, contentWidth);
                float h = lines * GetFontLineHeight(label.Font, AdditionalFontSize, AppendLineHeight);
                label.Location = new Float2(Padding, appendY);
                label.Size = new Float2(contentWidth, h);
                appendY += h;
            }

            // 5. 总高度（含底部内边距），不小于 MinHeight
            float bottomY = appendY + BottomPadding;
            float totalHeight = Mathf.Max(bottomY, MinHeight);
            Size = new Float2(_width, totalHeight);
        }

        /// <summary>
        /// 取字体实际行高（<see cref="Font.Height"/> + <see cref="Font.LineGap"/>）。
        /// <para>
        /// Flax 的 Label 会把超出自身 <c>Size.Height</c> 的文本裁掉。此前按字号 +2px 估算行高
        /// （12px → 20px），而本项目中文字体实测行距约 25px，导致最后一行只露出上半截。
        /// 这里优先用引擎真实度量，取不到时退回按字号 2.1 倍估算的兜底值。
        /// </para>
        /// </summary>
        internal static float GetFontLineHeight(FontReference fontRef, float fontSize, float fallback)
        {
            try
            {
                Font font = fontRef != null ? fontRef.GetFont() : null;
                if (font != null)
                {
                    float h = font.Height + font.LineGap;
                    if (h >= fontSize * 0.8f && h <= fontSize * 4f)
                        return Mathf.Max(h, fontSize * 2.1f) + 2f;
                }
            }
            catch { /* 字体尚未加载完成，走兜底 */ }
            return Mathf.Max(fallback, fontSize * 2.1f) + 2f;
        }

        /// <summary>按 '\n' 拆行测量最长行的像素宽；字体不可用时按字符数粗估（CJK 约 1em/字）。</summary>
        private static float MeasureMaxLine(string text, FontReference fontRef)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            float max = 0f;
            int longestLen = 0;
            Font font = null;
            try { font = fontRef.GetFont(); } catch { font = null; }
            foreach (var line in text.Split('\n'))
            {
                if (line.Length > longestLen) longestLen = line.Length;
                if (font == null) continue;
                float w = font.MeasureText(line).X;
                if (w > max) max = w;
            }
            if (font == null) max = longestLen * CoreFontSize;
            return max;
        }

        /// <summary>
        /// 统计文本行数（按 '\n' 分割）。空字符串视为 1 行。
        /// </summary>
        /// <param name="text">待统计文本</param>
        /// <returns>行数（至少 1）</returns>
        private static int CountLines(string text)
        {
            if (string.IsNullOrEmpty(text))
                return 1;

            int count = 1;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                    count++;
            }
            return count;
        }

        /// <summary>
        /// 统计文本在给定可用宽度下「实际折行后」的总行数（含显式 \n）。
        /// <para>
        /// 原实现只按 \n 计数，遇到超过 <see cref="MaxTooltipWidth"/> 的长行时，
        /// Label 自动折行会多出行，而控件高度没跟上，末行被裁 → 内容显示不完整。
        /// 这里按字体逐字符累加测量，给出真实行数。
        /// </para>
        /// </summary>
        internal static int MeasureWrappedLineCount(string text, FontReference fontRef, float availableWidth)
        {
            if (string.IsNullOrEmpty(text))
                return 1;
            if (availableWidth <= 0f)
                return CountLines(text);

            Font font = null;
            try { font = fontRef.GetFont(); } catch { font = null; }

            int total = 0;
            string[] paragraphs = text.Split('\n');
            for (int p = 0; p < paragraphs.Length; p++)
            {
                string line = paragraphs[p];
                if (line.Length == 0)
                {
                    total += 1;
                    continue;
                }

                if (font == null)
                {
                    // 字体不可用时的粗估：CJK 约 1em，ASCII 约 0.55em
                    float w = 0f;
                    int lines = 1;
                    for (int i = 0; i < line.Length; i++)
                    {
                        float cw = line[i] > 127 ? CoreFontSize : CoreFontSize * 0.55f;
                        if (w + cw > availableWidth && w > 0f)
                        {
                            lines++;
                            w = 0f;
                        }
                        w += cw;
                    }
                    total += lines;
                    continue;
                }

                int lineCount = 1;
                float cur = 0f;
                for (int i = 0; i < line.Length; i++)
                {
                    float cw = font.MeasureText(line.Substring(i, 1)).X;
                    if (cur + cw > availableWidth && cur > 0f)
                    {
                        lineCount++;
                        cur = 0f;
                    }
                    cur += cw;
                }
                total += lineCount;
            }
            return Mathf.Max(1, total);
        }

        // ===================================================================
        // 渲染
        // =======================================================================

        /// <inheritdoc />
        public override void Draw()
        {
            if (!Visible || Width <= 0f || Height <= 0f)
                return;

            var bounds = new Rectangle(0, 0, Width, Height);

            float radius = InkFlatTokens.Enabled ? InkFlatTokens.RadiusCard : 0f;

            // 1. 外阴影：Flat 不画——右下偏移的实心投影会被看成"第二层边框"；
            //    Legacy 保留原投影，让纸色/深墨浮窗从页面里"浮"出来。
            if (!InkFlatTokens.Enabled)
            {
                Render2D.FillRectangle(
                    new Rectangle(ShadowOffset, ShadowOffset, Width, Height),
                    _darkTheme ? new Color(0f, 0f, 0f, 0.45f) : ShadowColor);
            }

            // 2. 面板背景：Flat = 纯色表面；Legacy = 纵向微渐变 / 纸色面板
            if (_darkTheme && InkFlatTokens.Enabled)
            {
                InkRenderHelper.FillRoundedRectangle(bounds, radius,
                    InkFlatTokens.WithAlpha(InkFlatTokens.Surface2, 0.98f));
            }
            else if (_darkTheme)
            {
                var top = InkWashTheme.BaseTertiary;
                var bot = InkWashTheme.BaseSecondary;
                int bands = 6;
                float bh = Height / bands;
                for (int i = 0; i < bands; i++)
                {
                    float t = bands == 1 ? 0f : i / (bands - 1f);
                    var c = new Color(
                        top.R + (bot.R - top.R) * t,
                        top.G + (bot.G - top.G) * t,
                        top.B + (bot.B - top.B) * t,
                        0.97f);
                    Render2D.FillRectangle(new Rectangle(0, i * bh, Width, bh + 1f), c);
                }
            }
            else
            {
                Render2D.FillRectangle(bounds, InkWashTheme.PaperPanelBg);
            }

            // 3. 质感层：纸色主题叠纸纹；深墨主题保留动效水墨背景。
            if (!_darkTheme)
            {
                DrawPaperTexture();
            }
            else
            {
                // 顶部高光与左侧金饰带属于"装裱"，Flat 下不画；水墨动效保留。
                if (!InkFlatTokens.Enabled)
                {
                    Render2D.FillRectangle(new Rectangle(0, 0, Width, 2f),
                        new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.18f));
                    Render2D.FillRectangle(new Rectangle(0, HeaderHeight, 2f, Height - HeaderHeight),
                        new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.28f));
                }

                // 3b. 水墨动画层（深墨主题专属）：淡墨晕染 + 小墨竹 + 飘墨点。
                //     画在背景之上、文字/边框之下，全程裁剪在浮窗内，不干扰信息可读性。
                DrawInkWashAnimation();
            }

            // 4/5. Flat 只留一层品质细线；Legacy 保留内高亮与外金边。
            Color borderColor = _qualityBorderColor
                ?? (InkFlatTokens.Enabled ? InkFlatTokens.Hairline : InkWashTheme.BorderGold);
            if (InkFlatTokens.Enabled && _darkTheme)
            {
                InkRenderHelper.DrawRoundedRectangle(bounds, radius,
                    _qualityBorderColor.HasValue
                        ? InkFlatTokens.WithAlpha(borderColor, 0.45f)
                        : borderColor, 1f);
            }
            else
            {
                Render2D.DrawRectangle(
                    new Rectangle(InnerBorderInset, InnerBorderInset,
                        Width - InnerBorderInset * 2f, Height - InnerBorderInset * 2f),
                    _darkTheme ? InkWashTheme.BorderGoldSubtle : InkWashTheme.GoldBright,
                    InnerBorderThickness);
                Render2D.DrawRectangle(bounds, borderColor, BorderThickness);
            }

            // 6. 四角金色 L 型装饰：Flat 下线。
            if (!InkFlatTokens.Enabled)
                DrawCornerOrnaments();

            // 7. 顶部装饰带（仅纸色主题；深墨主题该位置让给头部金线，避免横穿属性名）
            if (!_darkTheme)
                DrawTopBand();

            // 8. 头部图标：有图标贴图标；否则画一尾游动的小红鱼（透明度 0.8）。
            float iconY = (HeaderHeight - IconSize) * 0.5f;
            var iconRect = new Rectangle(Padding, iconY, IconSize, IconSize);
            if (_icon != null)
            {
                Render2D.DrawTexture(_icon, iconRect, Color.White);
            }
            else
            {
                DrawSwimmingFish(iconRect, Time.GameTime);
            }

            // 9. 头部底部分隔线（金色渐变 1px，参考 ink-divider-short）
            DrawHeaderDivider();

            // 10. 子控件（各 Label）
            base.Draw();

            // 11. 底部装饰带：Flat 下线，保留底部安全留白。
            if (!InkFlatTokens.Enabled)
                DrawBottomBand();
        }

        /// <summary>
        /// 水墨动画层：一团缓慢漂移的淡墨晕染 + 右下角斜出的小墨竹 + 几粒飘墨点。
        /// <para>
        /// 与奇珍阁 InkLivingBackdrop 同一视觉语言，但缩到浮窗尺度、alpha 压得更低：
        /// 时间源用 <see cref="Time.GameTime"/>（Tooltip 默认 Visible=false，不依赖 Update），
        /// 所有绘制 PushClip 在浮窗内，且只画在背景之后、文字之前，保证信息始终清晰。
        /// </para>
        /// </summary>
        private void DrawInkWashAnimation()
        {
            float w = Width;
            float h = Height;
            if (w <= 0f || h <= 0f)
                return;

            float t = Time.GameTime;

            // Flat 面板是圆角，水墨动效的裁剪框向内收几像素，避免墨竹从圆角处探出。
            float inset = InkFlatTokens.Enabled ? 4f : 0f;
            Render2D.PushClip(new Rectangle(inset, inset,
                Mathf.Max(0f, w - inset * 2f), Mathf.Max(0f, h - inset * 2f)));

            // 1. 淡墨晕染：一团冷雾，随 24s 周期极慢横漂，呼吸式明暗。
            float drift = Mathf.Sin(t * Mathf.TwoPi / WashDriftPeriod) * 0.5f + 0.5f;
            float breath = Mathf.Sin(t * 0.55f) * 0.5f + 0.5f;
            var washCenter = new Float2(w * (0.72f - 0.10f * drift), h * 0.30f);
            InkGradientPainter.FillEllipseSoft(
                washCenter, w * 0.42f, h * 0.55f,
                new Color(WashInk.R, WashInk.G, WashInk.B, 0.030f + 0.014f * breath),
                new Color(WashInk.R, WashInk.G, WashInk.B, 0f),
                4, 48);

            // 2. 小墨竹：从右下角斜出一竿，随风轻摆（越靠梢头摆幅越大）。
            DrawMiniBamboo(w, h, t);

            // 3. 飘墨点：极淡，缓慢下沉 + 轻微横摆，落到底回到顶部。
            for (int i = 0; i < Motes.Length; i++)
            {
                var m = Motes[i];
                float y = (m.Y + t * 0.012f) % 1f;
                float x = m.X + Mathf.Sin(t * 0.4f + m.Phase) * 0.012f;
                float fade = Mathf.Clamp(Mathf.Min(y * 6f, (1f - y) * 5f), 0f, 1f);
                float a = m.Alpha * fade;
                if (a <= 0.01f)
                    continue;
                InkRenderHelper.FillCircle(new Float2(x * w, y * h), m.Radius,
                    new Color(WashInk.R, WashInk.G, WashInk.B, a));
            }

            Render2D.PopClip();
        }

        // ------------------------------------------------------------------
        // 头部图标：游动的小红鱼
        // ------------------------------------------------------------------

        /// <summary>小鱼身体椭圆的分段数（每段一个三角形，构成扇形填充）。</summary>
        private const int FishBodySegments = 18;

        /// <summary>小鱼身体扇形的顶点缓冲（每段 3 顶点，复用以避免每帧分配）。</summary>
        private static readonly Float2[] FishBodyTris = new Float2[FishBodySegments * 3];

        /// <summary>尾鳍 / 背鳍的三角形缓冲（三角形列表必须正好 3 个顶点）。</summary>
        private static readonly Float2[] FishFinTri = new Float2[3];

        /// <summary>小鱼巡游速度（弧度/秒）：越小游得越慢。</summary>
        private const float FishSwimSpeed = 0.85f;

        /// <summary>小鱼摆尾速度（弧度/秒）。</summary>
        private const float FishTailWagSpeed = 5.2f;

        /// <summary>
        /// 头部没有真实图标时画一尾游动的红色小鱼（整体透明度 0.8）。
        /// <para>
        /// 纯几何绘制（椭圆身 + 摆尾 + 背鳍 + 眼点），不依赖贴图；在图标框内缓慢来回巡游，
        /// 折返时掉头，尾巴按节奏左右摆动。时间源与水墨背景一致，都用 <see cref="Time.GameTime"/>。
        /// </para>
        /// </summary>
        private static void DrawSwimmingFish(Rectangle iconRect, float t)
        {
            float w = iconRect.Width;
            float h = iconRect.Height;
            if (w <= 0f || h <= 0f)
                return;

            const float alpha = 0.8f;

            // 巡游：水平来回 + 上下轻浮；折返时用横向压缩平滑转身，而不是瞬间翻转。
            float phase = t * FishSwimSpeed;
            float cx = iconRect.X + w * (0.5f + 0.12f * Mathf.Sin(phase));
            float cy = iconRect.Y + h * 0.5f + h * 0.07f * Mathf.Sin(t * 1.6f + 0.7f);
            float facing = Mathf.Cos(phase);
            float dir = facing >= 0f
                ? Mathf.Clamp(facing * 3.2f, 0.18f, 1f)
                : Mathf.Clamp(facing * 3.2f, -1f, -0.18f);

            float halfLen = w * 0.29f;      // 身体半长
            float halfH = h * 0.16f;        // 身体半高
            float wag = Mathf.Sin(t * FishTailWagSpeed) * 0.5f;

            var bodyColor = new Color(InkFlatTokens.Blood.R, InkFlatTokens.Blood.G,
                InkFlatTokens.Blood.B, alpha);
            var finColor = new Color(InkFlatTokens.Blood.R, InkFlatTokens.Blood.G,
                InkFlatTokens.Blood.B, alpha * 0.72f);

            // 1. 尾鳍：尾根贴在身体后端，上下两片随 wag 张合。
            float tailX = cx - dir * halfLen * 0.86f;
            float tailLen = w * 0.17f;
            float tailSpread = h * 0.21f;
            FishFinTri[0] = new Float2(tailX, cy);
            FishFinTri[1] = new Float2(tailX - dir * tailLen, cy - tailSpread * (0.7f + wag * 0.5f));
            FishFinTri[2] = new Float2(tailX - dir * tailLen, cy + tailSpread * (0.7f - wag * 0.5f));
            Render2D.FillTriangles(FishFinTri, finColor);

            // 2. 背鳍：身体上方一个细长三角，随摆尾轻微倾斜。
            FishFinTri[0] = new Float2(cx - dir * halfLen * 0.18f, cy - halfH * 0.72f);
            FishFinTri[1] = new Float2(cx + dir * halfLen * 0.22f, cy - halfH * 0.62f);
            FishFinTri[2] = new Float2(cx - dir * halfLen * 0.02f, cy - halfH * (1.85f + wag * 0.25f));
            Render2D.FillTriangles(FishFinTri, finColor);

            // 3. 身体：椭圆分段扇形填充；头部略鼓、尾端收窄，像一尾侧身的小鱼。
            for (int i = 0; i < FishBodySegments; i++)
            {
                float a0 = Mathf.TwoPi * i / FishBodySegments;
                float a1 = Mathf.TwoPi * (i + 1) / FishBodySegments;
                FishBodyTris[i * 3] = new Float2(cx, cy);
                FishBodyTris[i * 3 + 1] = FishOutlinePoint(cx, cy, halfLen, halfH, dir, a0);
                FishBodyTris[i * 3 + 2] = FishOutlinePoint(cx, cy, halfLen, halfH, dir, a1);
            }
            Render2D.FillTriangles(FishBodyTris, bodyColor);

            // 4. 眼点：靠近头部，用更深的墨色压出焦点。
            var eyeCenter = new Float2(cx + dir * halfLen * 0.52f, cy - halfH * 0.28f);
            InkRenderHelper.FillCircle(eyeCenter, Mathf.Max(0.9f, h * 0.035f),
                new Color(0.05f, 0.05f, 0.07f, alpha));
        }

        /// <summary>小鱼身体椭圆上的一点：头部稍鼓（cos 正向放大），尾端收窄。</summary>
        private static Float2 FishOutlinePoint(float cx, float cy, float halfLen, float halfH, float dir, float angle)
        {
            float bulge = 1f + 0.12f * Mathf.Cos(angle);
            return new Float2(
                cx + Mathf.Cos(angle) * halfLen * dir * bulge,
                cy + Mathf.Sin(angle) * halfH);
        }

        /// <summary>
        /// 浮窗尺度的小墨竹：一主竿自右下斜出 + 两副竿，逐段收细、带竹节，
        /// 每竿抽几簇细长竹叶；alpha 很低，只在深墨浮窗里留一层若隐若现的竹影。
        /// </summary>
        private void DrawMiniBamboo(float w, float h, float t)
        {
            // 主竿 + 副竿：base/top 的位置按浮窗尺寸归一化，保证不同宽度都不错位。
            DrawMiniStalk(w, h, t,
                baseXFrac: 1.02f, topXFrac: 0.86f, baseYFrac: 1.06f, topYFrac: 0.10f,
                thickness: 5.5f, alpha: 0.20f, phase: 0f, leafCount: 3, leafSide: -1f);
            DrawMiniStalk(w, h, t,
                baseXFrac: 0.94f, topXFrac: 0.80f, baseYFrac: 1.04f, topYFrac: 0.38f,
                thickness: 3.2f, alpha: 0.13f, phase: 1.7f, leafCount: 2, leafSide: 1f);
        }

        /// <summary>单根小竹竿 + 竹节 + 竹叶（二次曲线采点，梢头摆幅最大）。</summary>
        private void DrawMiniStalk(float w, float h, float t,
            float baseXFrac, float topXFrac, float baseYFrac, float topYFrac,
            float thickness, float alpha, float phase, int leafCount, float leafSide)
        {
            const int segs = 12;
            var color = new Color(BambooInk.R, BambooInk.G, BambooInk.B, alpha);
            var leafColor = new Color(BambooInk.R, BambooInk.G, BambooInk.B, alpha * 0.9f);

            var pts = new Float2[segs + 1];
            for (int i = 0; i <= segs; i++)
            {
                float k = i / (float)segs;
                float sway = Mathf.Sin(t * BambooSwaySpeed + phase) * 3.2f * k * k;
                float x = Mathf.Lerp(baseXFrac * w, topXFrac * w, k * k) + sway;
                float y = Mathf.Lerp(baseYFrac * h, topYFrac * h, k);
                pts[i] = new Float2(x, y);
            }

            // 竿身：逐段收细
            for (int i = 0; i < segs; i++)
            {
                float th = Mathf.Lerp(thickness, thickness * 0.18f, i / (float)segs);
                Render2D.DrawLine(pts[i], pts[i + 1], color, th);
            }

            // 竹节：每 4 段一道短横
            for (int i = 3; i < segs; i += 4)
            {
                Float2 dir = pts[i + 1] - pts[i];
                if (dir.LengthSquared < 0.0001f)
                    continue;
                dir.Normalize();
                var nrm = new Float2(-dir.Y, dir.X);
                float th = Mathf.Lerp(thickness, thickness * 0.18f, i / (float)segs) * 0.5f;
                Render2D.DrawLine(pts[i] - nrm * th, pts[i] + nrm * th,
                    new Color(BambooInk.R, BambooInk.G, BambooInk.B, alpha * 0.8f), 1f);
            }

            // 竹叶：沿竿抽几簇，每簇 3 片细长披针形
            for (int k = 0; k < leafCount; k++)
            {
                float kt = 0.50f + 0.14f * k;
                if (kt > 0.96f) kt = 0.96f;
                int idx = (int)(kt * segs);
                Float2 at = pts[idx];
                float side = (k % 2 == 0) ? leafSide : -leafSide;

                Float2 stalkDir = pts[Mathf.Min(idx + 1, segs)] - pts[idx];
                if (stalkDir.LengthSquared > 0.0001f) stalkDir.Normalize();
                else stalkDir = new Float2(0f, -1f);

                var twig = new Float2(stalkDir.X * 0.35f + side * 0.92f, stalkDir.Y * 0.35f - 0.30f);
                twig.Normalize();
                float twigAngle = Mathf.Atan2(twig.Y, twig.X);
                float len = Mathf.Lerp(38f, 28f, k / (float)Mathf.Max(1, leafCount));
                float sway = Mathf.Sin(t * 0.5f + phase + k) * 0.05f;

                float[] lenFactor = { 0.88f, 1.00f, 0.76f };
                float[] bendFactor = { -0.16f, -0.28f, -0.40f };
                float[] spread = { -0.30f, 0f, 0.34f };
                for (int j = 0; j < 3; j++)
                {
                    Float2 leafBase = at + twig * (len * 0.20f * j);
                    float leafAngle = twigAngle + spread[j] * side + sway;
                    DrawMiniLeaf(leafBase, leafAngle, len * lenFactor[j], bendFactor[j] * side, leafColor);
                }
            }
        }

        /// <summary>单片细长竹叶（二次弧垂 + 两端收尖的宽度轮廓，一次三角带绘制）。</summary>
        private static void DrawMiniLeaf(Float2 origin, float angle, float length, float bend, Color color)
        {
            var dir = new Float2(Mathf.Cos(angle), Mathf.Sin(angle));
            var nrm = new Float2(-dir.Y, dir.X);
            float halfMax = length * 0.058f;

            int n = 0;
            Float2 prevLeft = default;
            Float2 prevRight = default;
            for (int i = 0; i <= LeafSegments; i++)
            {
                float t = i / (float)LeafSegments;
                Float2 spine = origin + dir * (length * t) + nrm * (bend * length * t * t);
                float profile = Mathf.Sin(Mathf.Pi * Mathf.Pow(t, 0.80f));
                float halfW = halfMax * Mathf.Pow(Mathf.Max(profile, 0f), 0.70f);
                Float2 left = spine + nrm * halfW;
                Float2 right = spine - nrm * halfW;
                if (i > 0)
                {
                    LeafTris[n++] = prevLeft; LeafTris[n++] = prevRight; LeafTris[n++] = right;
                    LeafTris[n++] = prevLeft; LeafTris[n++] = right; LeafTris[n++] = left;
                }
                prevLeft = left;
                prevRight = right;
            }
            Render2D.FillTriangles(LeafTris, color);
        }

        /// <summary>
        /// 绘制纸色质感叠加层（模拟 popup-verification.html 中 ink-paper-panel::after 的 noise 纹理）。
        /// 用淡灰色细密点阵增加纸质感，multiply 混合效果。
        /// </summary>
        private void DrawPaperTexture()
        {
            // 用半透明灰色叠加模拟纸色纹理质感
            var textureColor = new Color(
                InkWashTheme.PaperAged.R,
                InkWashTheme.PaperAged.G,
                InkWashTheme.PaperAged.B,
                PaperTextureOpacity);

            // 顶部和底部边缘略深的渐变，模拟纸张老化效果
            float edgeHeight = Mathf.Min(20f, Height * 0.15f);
            var topGrad = new Color(
                InkWashTheme.PaperAged.R,
                InkWashTheme.PaperAged.G,
                InkWashTheme.PaperAged.B,
                PaperTextureOpacity * 1.5f);
            Render2D.FillRectangle(
                new Rectangle(0, 0, Width, edgeHeight), topGrad);
            Render2D.FillRectangle(
                new Rectangle(0, Height - edgeHeight, Width, edgeHeight), topGrad);
        }

        /// <summary>
        /// 绘制四角金色 L 型装饰（对应 popup-verification.html 的 corner-ornament）。
        /// 每个 L 角由两条 1px 金线组成，尺寸 <see cref="CornerSize"/>。
        /// </summary>
        private void DrawCornerOrnaments()
        {
            Color cornerColor = InkWashTheme.GoldPrimary;
            float alpha = 0.6f;
            cornerColor = new Color(cornerColor.R, cornerColor.G, cornerColor.B, alpha);

            // 左上角：水平线（顶部）+ 垂直线（左侧）
            Render2D.FillRectangle(
                new Rectangle(0, 0, CornerSize, CornerLineThickness), cornerColor);
            Render2D.FillRectangle(
                new Rectangle(0, 0, CornerLineThickness, CornerSize), cornerColor);

            // 右上角：水平线（顶部）+ 垂直线（右侧）
            Render2D.FillRectangle(
                new Rectangle(Width - CornerSize, 0, CornerSize, CornerLineThickness), cornerColor);
            Render2D.FillRectangle(
                new Rectangle(Width - CornerLineThickness, 0, CornerLineThickness, CornerSize), cornerColor);

            // 左下角：水平线（底部）+ 垂直线（左侧）
            Render2D.FillRectangle(
                new Rectangle(0, Height - CornerLineThickness, CornerSize, CornerLineThickness), cornerColor);
            Render2D.FillRectangle(
                new Rectangle(0, Height - CornerSize, CornerLineThickness, CornerSize), cornerColor);

            // 右下角：水平线（底部）+ 垂直线（右侧）
            Render2D.FillRectangle(
                new Rectangle(Width - CornerSize, Height - CornerLineThickness, CornerSize, CornerLineThickness), cornerColor);
            Render2D.FillRectangle(
                new Rectangle(Width - CornerLineThickness, Height - CornerSize, CornerLineThickness, CornerSize), cornerColor);
        }

        /// <summary>
        /// 绘制顶部装饰带（对应 popup-verification.html 的 modal-top-band）。
        /// 中间一条短金色渐变线，强化古风卷轴感。
        /// </summary>
        private void DrawTopBand()
        {
            float centerY = HeaderHeight * 0.5f;
            float lineHalfWidth = Mathf.Min(TopBandLineMaxWidth * 0.5f, (Width - Padding * 2f) * 0.4f);
            float centerX = Width * 0.5f;

            // 中心金色圆点
            var dotRect = new Rectangle(centerX - 2f, centerY - 2f, 4f, 4f);
            Render2D.FillRectangle(dotRect, InkWashTheme.GoldDeep);

            // 左侧渐变线（从透明到金色）
            var leftLineRect = new Rectangle(
                centerX - lineHalfWidth, centerY - 0.5f, lineHalfWidth - 4f, 1f);
            Render2D.FillRectangle(leftLineRect, InkWashTheme.GoldDeep);

            // 右侧渐变线（从金色到透明）
            var rightLineRect = new Rectangle(
                centerX + 4f, centerY - 0.5f, lineHalfWidth - 4f, 1f);
            Render2D.FillRectangle(rightLineRect, InkWashTheme.GoldDeep);
        }

        /// <summary>
        /// 绘制头部底部分隔线（金色渐变 1px，参考 ink-divider-short）。
        /// 采用左右渐变（中间实，两端淡）模拟水墨分隔线。
        /// </summary>
        private void DrawHeaderDivider()
        {
            if (InkFlatTokens.Enabled && _darkTheme)
            {
                float flatY = HeaderHeight - 1f;
                Render2D.FillRectangle(
                    new Rectangle(Padding, flatY, Mathf.Max(0f, Width - Padding * 2f), 1f),
                    InkFlatTokens.Hairline);
                return;
            }

            float y = HeaderHeight - 1f;
            float x = Padding;
            float w = Width - Padding * 2f;

            if (_darkTheme)
            {
                // 深墨主题：中段提亮为 2px 金线（兼作顶部饰带），两端淡出
                float segW = w / 3f;
                var faint = new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.10f);
                var bright = new Color(InkWashTheme.GoldBright.R, InkWashTheme.GoldBright.G, InkWashTheme.GoldBright.B, 0.85f);
                Render2D.FillRectangle(new Rectangle(x, y, segW, 1f), faint);
                Render2D.FillRectangle(new Rectangle(x + segW, y - 0.5f, segW, 2f), bright);
                Render2D.FillRectangle(new Rectangle(x + segW * 2f, y, segW, 1f), faint);
                return;
            }

            // 左半段（淡到实）
            Color leftColor = new Color(
                InkWashTheme.GoldPrimary.R,
                InkWashTheme.GoldPrimary.G,
                InkWashTheme.GoldPrimary.B, 0.15f);
            Color midColor = InkWashTheme.GoldPrimary;
            Color rightColor = leftColor;

            // 简化：左中右三段渐变模拟
            float seg = w / 3f;
            Render2D.FillRectangle(new Rectangle(x, y, seg, 1f), leftColor);
            Render2D.FillRectangle(new Rectangle(x + seg, y, seg, 1f), midColor);
            Render2D.FillRectangle(new Rectangle(x + seg * 2f, y, seg, 1f), rightColor);
        }

        /// <summary>
        /// 绘制底部装饰带（对应 popup-verification.html 的 modal-bottom-band）。
        /// 中间金色圆点 + 两侧金色渐变线，与顶部装饰带呼应，强化古风卷轴感。
        /// </summary>
        private void DrawBottomBand()
        {
            float y = Height - BottomPadding * 0.5f;
            float lineHalfWidth = Mathf.Min(BottomBandLineMaxWidth * 0.5f, (Width - Padding * 2f) * 0.35f);
            float centerX = Width * 0.5f;
            var lineColor = _darkTheme
                ? new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.45f)
                : InkWashTheme.GoldDeep;

            // 中心金色圆点
            var dotRect = new Rectangle(centerX - 2f, y - 2f, 4f, 4f);
            Render2D.FillRectangle(dotRect, lineColor);

            // 左侧金色线
            var leftLineRect = new Rectangle(
                centerX - lineHalfWidth, y - 0.5f, lineHalfWidth - 6f, 1f);
            Render2D.FillRectangle(leftLineRect, lineColor);

            // 右侧金色线
            var rightLineRect = new Rectangle(
                centerX + 6f, y - 0.5f, lineHalfWidth - 6f, 1f);
            Render2D.FillRectangle(rightLineRect, lineColor);
        }
    }
}
