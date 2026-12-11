using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.PCG;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;
using Weather.Runtime;

namespace HundunWorld.Game.UI.Ink.Pages.Weather
{
    /// <summary>
    /// 天象与 PCG 运行时诊断页：区域时钟、天气参数、资源绑定缺失清单、
    /// PCG 队列/预算/失败与最后错误。页面只读，不修改任何权威状态。
    /// </summary>
    public class WeatherDiagnosticsPage : ContainerControl, IInkPage, IInkNavigationSource, IInkPageTick
    {
        public event Action<string> NavigationRequested;

        private const int MaxLines = 28;
        private const float LineHeight = 22f;
        private const float RefreshInterval = .5f;

        private readonly Label[] _lines = new Label[MaxLines];
        private readonly List<string> _buffer = new();

        private InkPanel _topBar;
        private InkButton _backButton;
        private InkPageHeader _title;
        private InkPanel _content;
        private Float2 _screenSize;
        private float _refreshTimer = RefreshInterval;

        public WeatherDiagnosticsPage()
        {
            _screenSize = FlaxEngine.Screen.Size;
            if (_screenSize.X <= 0f || _screenSize.Y <= 0f)
                _screenSize = new Float2(1920f, 1080f);

            AnchorPreset = AnchorPresets.StretchAll;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Location = Float2.Zero;
            Size = _screenSize;

            try
            {
                Build();
                ApplyLayout();
                RefreshContent();
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[WeatherDiagnosticsPage] 初始化失败: {ex.Message}");
            }
        }

        private void Build()
        {
            _topBar = new InkPanel
            {
                Height = 84f,
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = Color.Transparent,
                Parent = this,
            };

            _backButton = new InkButton
            {
                Width = 36f,
                Height = 36f,
                Text = "<",
                Variant = InkButtonVariant.Ghost,
                Parent = _topBar,
            };
            _backButton.Clicked += () => NavigationRequested?.Invoke(InkPageDomIds.BackOneLevel);

            _title = new InkPageHeader
            {
                Title = "天象与 PCG 诊断",
                Subtitle = "WEATHER ／ 区域时钟 · 资源绑定 · 地形队列",
                SealText = "象",
                Dense = true,
                Padding = 76f,
                Location = new Float2(0f, 12f),
                Parent = _topBar,
            };

            _content = new InkPanel
            {
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = InkWashTheme.BaseDefault,
                Parent = this,
            };

            for (int i = 0; i < MaxLines; i++)
            {
                _lines[i] = new Label
                {
                    Text = string.Empty,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f),
                    TextColor = i < 2 ? InkWashTheme.GoldBright : InkWashTheme.PaperAged,
                    Parent = _content,
                };
            }
        }

        private void ApplyLayout()
        {
            float sw = Width > 0f ? Width : _screenSize.X;
            float sh = Height > 0f ? Height : _screenSize.Y;
            sw = Mathf.Max(640f, sw);
            sh = Mathf.Max(480f, sh);
            _screenSize = new Float2(sw, sh);

            _topBar.Size = new Float2(sw, 84f);
            _topBar.Location = Float2.Zero;
            _backButton.Location = new Float2(22f, 20f);
            _title.ApplyLayout(sw);

            _content.Location = new Float2(20f, 96f);
            _content.Size = new Float2(sw - 40f, sh - 116f);

            float lineWidth = Mathf.Max(200f, _content.Width - 28f);
            for (int i = 0; i < MaxLines; i++)
            {
                _lines[i].Location = new Float2(14f, 10f + i * LineHeight);
                _lines[i].Size = new Float2(lineWidth, LineHeight - 2f);
            }
        }

        public void RefreshLayout()
        {
            ApplyLayout();
        }

        public void Tick(float deltaTime)
        {
            _refreshTimer += deltaTime;
            if (_refreshTimer < RefreshInterval) return;
            _refreshTimer = 0;
            RefreshContent();
        }

        private void RefreshContent()
        {
            _buffer.Clear();

            var director = WeatherDirector.Instance;
            if (director == null) _buffer.Add("[天气] 导演未就绪");
            else director.AppendDiagnostics(_buffer);

            var bridge = RegionWeatherPcgBridge.Active;
            if (bridge == null) _buffer.Add("[PCG] 桥未就绪");
            else bridge.AppendDiagnostics(_buffer);

            _buffer.Add("[操作] F9 推进 1 小时 / F10 推进 1 天（预览或本地模式）；/weather status|sync|force|advance|daylength");

            for (int i = 0; i < MaxLines; i++)
            {
                string text = i < _buffer.Count ? _buffer[i] : string.Empty;
                if (text.Length > 160) text = text.Substring(0, 157) + "...";
                _lines[i].Text = text;
            }
        }
    }
}
