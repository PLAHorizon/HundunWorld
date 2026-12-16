using FlaxEngine;
using FlaxEngine.GUI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using HundunWorld.Game.UI.Components;
using HundunWorld.Game.UI.StyleSystem;
using Horizon.Game.Message.Enums;

namespace HundunWorld.Game.UI
{
    /// <summary>
    /// UI辅助工具类
    /// 提供常用的UI创建和样式设置功能
    /// </summary>
    public static class UIHelper
    {
        // 默认样式配置 - 统一引用设计 Token（出处：game-ui-system/colors_and_type.css 水墨古风暗色覆盖）
        public static readonly Color PrimaryColor = UIStyleTokens.GoldPrimary; // 鎏金主色（--ink-gold-primary）
        public static readonly Color SecondaryColor = UIStyleTokens.JadePrimary; // 水墨青主色（--ink-jade-primary）
        public static readonly Color DangerColor = UIStyleTokens.BloodPrimary; // 血色，危险操作（--ink-blood-primary）
        public static readonly Color InfoColor = UIStyleTokens.StatusInfo; // 信息状态色（--status-primary-default）
        public static readonly Color BackgroundColor = UIStyleTokens.BgPanel; // 半透明面板背景（--ink-bg-panel）
        public static readonly Color PanelColor = UIStyleTokens.BgInk; // 墨水深背景面板（--ink-bg-ink）
        public static readonly Color InputColor = UIStyleTokens.BgPaper; // 输入框背景（--ink-bg-paper）

        // 字体配置
        public static FontReference TitleFont => SetFont("Content/Fonts/Source_Han_Serif_SC_Light_Light.flax", 20);
        public static FontReference DefaultFont => SetFont("Content/Fonts/Source_Han_Serif_SC_Light_Light.flax", 12);

        // 缓存已加载的字体资产，避免每次创建控件都重复加载
        private static FontAsset _cachedChineseFontAsset;

        /// <summary>
        /// 当前中文字体资产。优先使用缓存；若缓存为空则尝试加载并等待完成。
        /// </summary>
        public static FontAsset ChineseFontAsset
        {
            get
            {
                if (_cachedChineseFontAsset != null && _cachedChineseFontAsset.IsLoaded)
                    return _cachedChineseFontAsset;

                _cachedChineseFontAsset = LoadChineseFontAsset();
                return _cachedChineseFontAsset;
            }
        }

        /// <summary>
        /// 加载中文字体资产。打包构建中路径可能失效，因此同时尝试带扩展名和不带扩展名的路径，
        /// 并在加载失败时输出明确日志。
        /// </summary>
        private static FontAsset LoadChineseFontAsset()
        {
            const string fontPath = "Content/Fonts/Source_Han_Serif_SC_Light_Light.flax";
            try
            {
                var font = HundunWorld.Game.HundunWorldGame.LoadContentWithFallback<FontAsset>(fontPath);
                if (font != null && !font.IsLoaded)
                {
                    font.WaitForLoaded(10000.0);
                }

                if (font != null && font.IsLoaded)
                {
                    FlaxEngine.Debug.Log($"[UIHelper] 中文字体加载成功: {font.Path}");
                    return font;
                }

                FlaxEngine.Debug.LogWarning($"[UIHelper] 中文字体加载失败或未完成: {fontPath}，改用主题正文字体兜底");
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[UIHelper] 加载中文字体异常: {ex.Message}");
            }

            // 兜底：主题正文字体（NotoSansSC）。旧 UI 一旦拿不到字体，
            // 所有 Label 都会静默不画字 —— 这里必须给出一个能画中文的字体，不能返回 null。
            var fallback = InkWashTheme.GetFont(InkWashTheme.FontRole.Body);
            if (fallback != null && fallback.IsLoaded)
            {
                FlaxEngine.Debug.Log("[UIHelper] 中文字体已回退到主题正文字体");
                return fallback;
            }

            return null;
        }

        /// <summary>
        /// 设置字体
        /// </summary>
        /// <param name="fontPath">字体全名称相对路径</param>
        /// <param name="size">字体大小</param>
        /// <returns></returns>
        public static FontReference SetFont(string fontPath = "Content/Fonts/Source_Han_Serif_SC_Light_Light.flax", float size = 12)
        {
            var font = HundunWorld.Game.HundunWorldGame.LoadContentWithFallback<FontAsset>(fontPath);
            if (font != null && !font.IsLoaded)
            {
                font.WaitForLoaded(10000.0);
            }

            if (font == null || !font.IsLoaded)
            {
                FlaxEngine.Debug.LogWarning($"[UIHelper] SetFont 无法加载字体: {fontPath}，回退到中文字体缓存");
                font = ChineseFontAsset;
            }

            return new FontReference(font, size);
        }

        /// <summary>
        /// 为控件设置中文字体。对 Label、Button、TextBox 等文本控件生效。
        /// 保留控件原有字体大小，仅替换字体资产为支持中文的字体。
        /// </summary>
        public static void ApplyChineseFont(Control control, float size = 12)
        {
            if (control == null) return;

            var font = ChineseFontAsset;
            if (font == null)
            {
                // 字体加载失败时保留原字体，避免 null 引用
                FlaxEngine.Debug.LogWarning("[UIHelper] ApplyChineseFont: 中文字体不可用");
                return;
            }

            switch (control)
            {
                // Button 继承自 Label，必须先匹配更具体的类型
                case Button button:
                {
                    float targetSize = button.Font != null ? button.Font.Size : size;
                    button.Font = new FontReference(font, targetSize);
                    break;
                }
                case TextBox textBox:
                {
                    float targetSize = textBox.Font != null ? textBox.Font.Size : size;
                    textBox.Font = new FontReference(font, targetSize);
                    break;
                }
                case Label label:
                {
                    float targetSize = label.Font != null ? label.Font.Size : size;
                    label.Font = new FontReference(font, targetSize);
                    break;
                }
            }
        }

        /// <summary>
        /// 为面板中的所有子文本控件递归设置中文字体。
        /// </summary>
        public static void ApplyChineseFontRecursive(ContainerControl container, float size = 12)
        {
            if (container == null) return;

            foreach (var child in container.Children)
            {
                ApplyChineseFont(child, size);
                if (child is ContainerControl childContainer)
                {
                    ApplyChineseFontRecursive(childContainer, size);
                }
            }
        }

        /// <summary>
        /// 创建标准按钮 - 应用中国古典风格
        /// </summary>
        public static Button CreateButton(string text, Color? backgroundColor = null, Color? textColor = null)
        {
            var button = new Button
            {
                Text = text,
                BackgroundColor = backgroundColor ?? PrimaryColor,
                TextColor = textColor ?? ChineseClassicalTheme.TextColor,
                Size = ChineseClassicalTheme.GoldenRatioLayout.CalculateButtonSize(ButtonType.Primary),
                Font = DefaultFont
            };

            // 应用中式样式
            ChineseClassicalTheme.ApplyVisualHierarchy(button, VisualHierarchy.Primary);
            return button;
        }

        /// <summary>
        /// 创建标准按钮 - 支持自定义尺寸
        /// </summary>
        public static Button CreateButton(string text, Color? backgroundColor, Color? textColor, Float2 size)
        {
            var button = new Button
            {
                Text = text,
                BackgroundColor = backgroundColor ?? PrimaryColor,
                TextColor = textColor ?? ChineseClassicalTheme.TextColor,
                Size = size,
                Font = DefaultFont
            };

            // 应用中式样式
            ChineseClassicalTheme.ApplyVisualHierarchy(button, VisualHierarchy.Primary);
            return button;
        }

        /// <summary>
        /// 创建主要按钮 - 使用古典金色
        /// </summary>
        public static Button CreatePrimaryButton(string text)
        {
            var button = CreateButton(text,
                InkFlatTokens.Enabled ? InkFlatTokens.Accent : UIStyleTokens.GoldPrimary,
                InkFlatTokens.Enabled ? InkFlatTokens.OnAccent : UIStyleTokens.TextInverse);
            ChineseClassicalTheme.ApplyVisualHierarchy(button, VisualHierarchy.Primary);
            if (InkFlatTokens.Enabled)
            {
                button.BackgroundColor = InkFlatTokens.Accent;
                button.BorderColor = InkFlatTokens.Accent;
                button.BackgroundColorHighlighted = InkFlatTokens.AccentBright;
                button.BorderColorHighlighted = InkFlatTokens.AccentBright;
                button.BackgroundColorSelected = InkFlatTokens.Accent;
                button.BorderColorSelected = InkFlatTokens.Accent;
                button.TextColor = InkFlatTokens.OnAccent;
            }
            return button;
        }

        /// <summary>
        /// 创建次要按钮 - 使用墨青色
        /// </summary>
        public static Button CreateSecondaryButton(string text)
        {
            var button = CreateButton(text,
                InkFlatTokens.Enabled ? InkFlatTokens.Surface3 : UIStyleTokens.BgMist,
                InkFlatTokens.Enabled ? InkFlatTokens.TextPrimary : UIStyleTokens.TextPrimary);
            ChineseClassicalTheme.ApplyVisualHierarchy(button, VisualHierarchy.Secondary);
            if (InkFlatTokens.Enabled)
            {
                button.BackgroundColor = InkFlatTokens.Surface3;
                button.BorderColor = InkFlatTokens.Hairline;
                button.BackgroundColorHighlighted = InkFlatTokens.Surface4;
                button.BorderColorHighlighted = InkFlatTokens.HairlineStrong;
                button.BackgroundColorSelected = InkFlatTokens.Surface4;
                button.BorderColorSelected = InkFlatTokens.AccentLine;
                button.TextColor = InkFlatTokens.TextPrimary;
            }
            return button;
        }

        /// <summary>
        /// 创建危险按钮 - 使用朱砂红
        /// </summary>
        public static Button CreateDangerButton(string text)
        {
            var button = CreateButton(text, UIStyleTokens.BloodPrimary, UIStyleTokens.TextPrimary);
            ChineseClassicalTheme.ApplyVisualHierarchy(button, VisualHierarchy.Primary);
            return button;
        }

        /// <summary>
        /// 创建标准进度条 - 支持圆角样式
        /// </summary>
        public static RoundedProgressBar CreateProgressBar(float value = 0, float cornerRadius = 10f)
        {
            var progressBar = new RoundedProgressBar
            {
                Value = value,
                CornerRadius = cornerRadius,
                BackgroundColor = BackgroundColor,
                BarColor = PrimaryColor,
                Size = new Float2(200, 20)
            };
            return progressBar;
        }

        /// <summary>
        /// 创建圆角面板
        /// </summary>
        public static RoundedPanel CreateRoundedPanel(Float2 size, float cornerRadius = 10f, Color? backgroundColor = null)
        {
            var panel = new RoundedPanel
            {
                Size = size,
                CornerRadius = cornerRadius,
                BackgroundColor = backgroundColor ?? ChineseClassicalTheme.PanelColor
            };

            // 应用中式边框装饰
            ChineseClassicalTheme.ApplyChineseBorder(panel, ChineseBorderStyle.Elegant);
            return panel;
        }

        /// <summary>
        /// 创建标准面板 - 应用中式装饰
        /// </summary>
        public static Panel CreatePanel(Float2 size, Color? backgroundColor = null)
        {
            var panel = new Panel
            {
                Size = size,
                BackgroundColor = backgroundColor ?? ChineseClassicalTheme.PanelColor
            };

            // 应用中式边框装饰
            ChineseClassicalTheme.ApplyChineseBorder(panel, ChineseBorderStyle.Elegant);
            return panel;
        }

        /// <summary>
        /// 创建标准输入框 - 应用中式样式
        /// </summary>
        public static TextBox CreateTextBox(string watermark = "", bool isPassword = false)
        {
            var textBox = new TextBox
            {
                WatermarkText = watermark,
                ObfuscateText = isPassword,
                BackgroundColor = ChineseClassicalTheme.InputColor,
                TextColor = ChineseClassicalTheme.TextColor,
                Size = new Float2(200, 30),
                Font = DefaultFont
            };

            ChineseClassicalTheme.ApplyVisualHierarchy(textBox, VisualHierarchy.Tertiary);
            return textBox;
        }

        /// <summary>
        /// 创建标题标签 - 使用中式样式
        /// </summary>
        public static Label CreateTitleLabel(string text, float fontSize = 16)
        {
            var label = new Label
            {
                Text = text,
                Font = SetFont(size: fontSize),
                TextColor = ChineseClassicalTheme.SecondaryColor, // 使用古典金色
                HorizontalAlignment = TextAlignment.Center
            };

            ChineseClassicalTheme.ApplyVisualHierarchy(label, VisualHierarchy.Primary);
            return label;
        }

        /// <summary>
        /// 创建图标 - 使用Texture加载纹理
        /// </summary>
        public static Image CreateIcon(string path, float size = 0, float rotation = 0)
        {
            // 验证路径是否有效
            if (string.IsNullOrEmpty(path))
            {
                FlaxEngine.Debug.LogError("图标路径不能为空");
                return null;
            }

            var image = new Image
            {
                KeepAspectRatio = true,
                Color = Color.White,
                Rotation = rotation,
                Visible = true
            };

            try
            {
                // 尝试加载纹理（带扩展名/无扩展名回退）
                var texture = HundunWorld.Game.HundunWorldGame.LoadContentWithFallback<Texture>(path);
                if (texture != null)
                {
                    // 等待异步加载完成（LoadContentWithFallback 内部已等待，但防御性检查）
                    if (!texture.IsLoaded)
                    {
                        texture.WaitForLoaded(10000.0);
                    }

                    if (texture.IsLoaded)
                    {
                        image.Brush = new TextureBrush(texture);
                        image.Size = size == 0 ? new Float2(texture.Width, texture.Height) : new Float2(size);
                    }
                    else
                    {
                        FlaxEngine.Debug.LogWarning($"[UIHelper] 纹理加载未完成: {path}");
                        image.Size = size > 0 ? new Float2(size) : new Float2(64, 64);
                    }
                }
                else
                {
                    FlaxEngine.Debug.LogWarning($"[UIHelper] 无法加载纹理（资源为null）: {path}");
                    image.Size = size > 0 ? new Float2(size) : new Float2(64, 64);
                }
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"加载纹理时出错: {ex.Message}");
                image.Size = size > 0 ? new Float2(size) : new Float2(64, 64);
            }

            return image;
        }

        /// <summary>
        /// 创建标准标签 - 使用中式样式
        /// </summary>
        public static Label CreateLabel(string text, Color? textColor = null)
        {
            var label = new Label
            {
                Text = text,
                TextColor = textColor ?? ChineseClassicalTheme.TextColor,
                HorizontalAlignment = TextAlignment.Near,
                Font = DefaultFont
            };

            ChineseClassicalTheme.ApplyVisualHierarchy(label, VisualHierarchy.Auxiliary);
            return label;
        }

        /// <summary>
        /// 创建加载指示器
        /// </summary>
        public static LoadingIndicator CreateLoadingIndicator()
        {
            return new LoadingIndicator();
        }

        /// <summary>
        /// 创建确认对话框
        /// </summary>
        public static ConfirmDialog CreateConfirmDialog(string title, string message, Action onConfirm = null, bool isButton = true)
        {
            var dialog = new ConfirmDialog();
            dialog.ShowAdvanced(title, message, isButton: isButton, action: onConfirm);
            if (onConfirm != null)
                dialog.Confirmed += onConfirm;
            return dialog;
        }

        /// <summary>
        /// 创建渐变边框Panel
        /// </summary>
        /// <param name="size">边框尺寸</param>
        /// <param name="isTopBorder">是否为上边框</param>
        /// <returns>带渐变效果的边框Panel</returns>
        public static Panel CreateGradientBorder(Float2 size, bool isTopBorder)
        {
            var borderPanel = new Panel
            {
                Size = size,
                BackgroundColor = isTopBorder
                    ? ChineseClassicalTheme.PrimaryColor  // 上边框：黛青色
                    : ChineseClassicalTheme.SecondaryColor // 下边框：古典金
            };

            // 应用渐变效果（这里使用半透明模拟渐变）
            var gradientColor = isTopBorder
                ? new Color(ChineseClassicalTheme.PrimaryColor.R, ChineseClassicalTheme.PrimaryColor.G, ChineseClassicalTheme.PrimaryColor.B, 0.8f)
                : new Color(ChineseClassicalTheme.SecondaryColor.R, ChineseClassicalTheme.SecondaryColor.G, ChineseClassicalTheme.SecondaryColor.B, 0.8f);

            borderPanel.BackgroundColor = gradientColor;
            return borderPanel;
        }

        /// <summary>
        /// 应用对话框专用样式
        /// </summary>
        /// <param name="panel">对话框面板</param>
        public static void ApplyDialogStyle(ContainerControl panel)
        {
            panel.BackgroundColor = UIStyleTokens.BgInk; // ds-dialog §4.7：--ink-bg-ink
            ChineseClassicalTheme.ApplyChineseBorder(panel, ChineseBorderStyle.Elegant);
        }

        /// <summary>
        /// 计算对话框适合尺寸
        /// </summary>
        /// <param name="contentHeight">内容高度</param>
        /// <param name="hasIcon">是否有图标</param>
        /// <param name="itemCount">条目数量</param>
        /// <returns>计算后的对话框尺寸</returns>
        public static Float2 CalculateDialogSize(float contentHeight, bool hasIcon = false, int itemCount = 0)
        {
            float baseHeight = 180; // 基础高度（标题+按钮+边距）
            float totalHeight = baseHeight + contentHeight;

            if (hasIcon)
                totalHeight += 60; // 图标区域高度

            if (itemCount > 0)
                totalHeight += itemCount * 40 + 15; // 条目列表高度

            var width = Math.Min(400, Screen.Size.X * 0.9f); // 最大宽度400px，不超过屏幕90%
            var height = Math.Max(240, totalHeight); // 最小高度240px

            return new Float2(width, height);
        }

        /// <summary>
        /// 创建条目面板
        /// </summary>
        /// <param name="text">条目文本</param>
        /// <param name="icon">条目图标</param>
        /// <param name="width">面板宽度</param>
        /// <returns>条目面板</returns>
        public static Panel CreateItemPanel(string text, SpriteHandle? icon, float width)
        {
            var itemPanel = new Panel
            {
                Size = new Float2(width, 40),
                BackgroundColor = Color.Transparent
            };

            // 图标区域（包含占位符）
            if (icon.HasValue && icon.Value.IsValid)
            {
                var iconImage = new Image
                {
                    Location = new Float2(0, 5),
                    Size = new Float2(30, 30),
                    Brush = new SpriteBrush { Sprite = icon.Value }
                };
                itemPanel.AddChild(iconImage);
            }
            else
            {
                // 创建图标占位符
                var placeholder = new Panel
                {
                    Location = new Float2(0, 5),
                    Size = new Float2(30, 30),
                    BackgroundColor = new Color(ChineseClassicalTheme.SecondaryColor.R, ChineseClassicalTheme.SecondaryColor.G, ChineseClassicalTheme.SecondaryColor.B, 0.3f)
                };
                itemPanel.AddChild(placeholder);
            }

            // 文字标签
            var itemLabel = CreateLabel(text, ChineseClassicalTheme.TextColor);
            itemLabel.Location = new Float2(40, 5);
            itemLabel.Size = new Float2(width - 50, 30);
            itemLabel.HorizontalAlignment = TextAlignment.Near;
            itemPanel.AddChild(itemLabel);

            return itemPanel;
        }

        /// <summary>
        /// Toast管理器（模拟实现）
        /// </summary>
        public static ToastManager ToastManager = new ToastManager();

        /// <summary>
        /// 显示成功消息
        /// </summary>
        public static void ShowSuccess(string message)
        {
            FlaxEngine.Debug.Log($"[成功] {message}");
            // 在实际项目中，这里应该显示UI提示
            ToastManager.ShowSuccess(message);
        }

        /// <summary>
        /// 显示错误消息
        /// </summary>
        public static void ShowError(string message)
        {
            FlaxEngine.Debug.LogError($"[错误] {message}");
            // 在实际项目中，这里应该显示UI提示
            ToastManager.ShowError(message);
        }

        /// <summary>
        /// 显示信息消息
        /// </summary>
        public static void ShowInfo(string message)
        {
            FlaxEngine.Debug.Log($"[信息] {message}");
            // 在实际项目中，这里应该显示UI提示
            ToastManager.ShowInfo(message);
        }

        /// <summary>
        /// 显示Toast消息
        /// </summary>
        public static void ShowToast(string message, ToastType toastType = ToastType.Info)
        {
            ToastManager.ShowToast(message, toastType);
        }


        /// <summary>
        /// 设置控件的标准样式
        /// </summary>
        public static void ApplyStandardStyle(Control control)
        {
            if (control is Button button)
            {
                button.BackgroundColor = PrimaryColor;
                button.TextColor = UIStyleTokens.TextPrimary;
            }
            else if (control is TextBox textBox)
            {
                textBox.BackgroundColor = InputColor;
                textBox.TextColor = UIStyleTokens.TextPrimary;
            }
            else if (control is Panel panel)
            {
                panel.BackgroundColor = PanelColor;
            }
            else if (control is Label label)
            {
                label.TextColor = UIStyleTokens.TextPrimary;
            }
        }

        /// <summary>
        /// 批量应用标准样式
        /// </summary>
        public static void ApplyStandardStyles(params Control[] controls)
        {
            foreach (var control in controls)
            {
                ApplyStandardStyle(control);
            }
        }
        /// <summary>
        /// 为Panel应用边框样式（通过表演实现）
        /// </summary>
        public static void ApplyPanelBorder(Panel panel, Color borderColor)
        {
            // 由于Flax引擎的Panel不支持BorderColor，这里用BackgroundColor来模拟
            // 在实际项目中可以使用其他方式实现边框效果
            var currentBg = panel.BackgroundColor;
            panel.BackgroundColor = new Color(
                Mathf.Lerp(currentBg.R, borderColor.R, 0.1f),
                Mathf.Lerp(currentBg.G, borderColor.G, 0.1f),
                Mathf.Lerp(currentBg.B, borderColor.B, 0.1f),
                currentBg.A
            );
        }

        /// <summary>
        /// 为Label应用边框样式（通过表演实现）
        /// </summary>
        public static void ApplyLabelBorder(Label label, Color borderColor)
        {
            // 由于Flax引擎的Label不支持BorderColor，这里用BackgroundColor来模拟
            var currentBg = label.BackgroundColor;
            label.BackgroundColor = new Color(
                Mathf.Lerp(currentBg.R, borderColor.R, 0.1f),
                Mathf.Lerp(currentBg.G, borderColor.G, 0.1f),
                Mathf.Lerp(currentBg.B, borderColor.B, 0.1f),
                currentBg.A
            );
        }
        public static UICanvas CreateUICanvas(string name)
        {
            Actor Actor = new EmptyActor();
            Actor.Name = name;
            // UI 浮层 Canvas：优先玩法场景（随切场景自然清理），无玩法场景（登录等）退回全局 RootScene。
            var target = HundunWorldGame.FindGameWorldScene() ?? FlaxEngine.Level.GetScene(0);
            Level.SpawnActor(Actor, target);
            // 方法1：从当前Actor查找
            var canvas = Actor.AddChild<UICanvas>();

            return canvas;

        }


    }

    /// <summary>
    /// Toast管理器（薄封装）：统一转发到 Components.ToastManager 共享画布
    /// （右上角自动消失浮条）。此前实现弹 ConfirmDialog 模态框，会打断操作，已弃用。
    /// </summary>
    public class ToastManager
    {
        private static Components.ToastManager Shared => ToastMessageManager;

        private static readonly Components.ToastManager ToastMessageManager = CreateShared();

        private static Components.ToastManager CreateShared()
        {
            var canvas = new UICanvas { Name = "ToastCanvas" };
            // 有意常驻 RootScene（0 号场景）：toast 是全局共享 UI，跨场景可用。
            // 显式传场景而非依赖"无父级默认落 Scenes[0]"的隐式行为。
            FlaxEngine.Level.SpawnActor(canvas, FlaxEngine.Level.GetScene(0));
            // 层级压过水墨 Canvas（MainUIManager 里 InkWashUICanvas 用 1300）：
            // 否则选角/创角这类自铺满屏的页面会把 toast 盖住，"正在连接服务器…"这类反馈就看不见了。
            // 本 Canvas 不开 ReceivesEvents，只画不抢输入。
            canvas.Order = 2000;
            var manager = new Components.ToastManager();
            if (canvas.GUI != null)
                canvas.GUI.AddChild(manager);
            else
                FlaxEngine.Debug.LogError("[ToastManager] ToastCanvas.GUI 为 null，toast 将无法显示");
            return manager;
        }

        public void ShowSuccess(string message)
        {
            FlaxEngine.Debug.Log($"[Toast成功] {message}");
            FlaxEngine.Scripting.InvokeOnUpdate(() => Shared.ShowSuccess(message));
        }

        public void ShowError(string message)
        {
            FlaxEngine.Debug.LogError($"[Toast错误] {message}");
            FlaxEngine.Scripting.InvokeOnUpdate(() => Shared.ShowError(message));
        }

        public void ShowInfo(string message)
        {
            FlaxEngine.Debug.Log($"[Toast信息] {message}");
            FlaxEngine.Scripting.InvokeOnUpdate(() => Shared.ShowInfo(message));
        }

        public void ShowToast(string message, ToastType toastType = ToastType.Info)
        {
            switch (toastType)
            {
                case ToastType.Success:
                    ShowSuccess(message);
                    break;
                case ToastType.Error:
                    ShowError(message);
                    break;
                default:
                    ShowInfo(message);
                    break;
            }
        }

        // 支持 3 个参数的重载
        public void ShowToast(string message, ToastType toastType, float additionalData)
        {
            ShowToast(message, toastType);
        }
    }
}
