using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Game.Message.Network;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Components
{
    /// <summary>
    /// 过渡事件提示横幅（C-TRANSITION-UI@1）。由下行 <see cref="TransitionSyncMessage"/> 驱动：
    /// <c>CurrentEventId</c> 大于 0 时常驻显示事件名与阶段进度，转入完成态后短暂停留并淡出。
    /// 只做提示，不拦截输入。
    /// </summary>
    public class InkTransitionBanner : ContainerControl
    {
        private const float BannerWidth = 360f;
        private const float BannerHeight = 72f;
        private const float FadeOutSeconds = 2.4f;

        /// <summary>过渡事件总阶段数（T-01~T-05 战斗脚本均为四阶段）。</summary>
        private const int TotalPhases = 4;

        private const float BarSegmentWidth = 34f;
        private const float BarSegmentHeight = 3f;
        private const float BarGap = 6f;

        private static readonly Color BannerFill =
            new Color(InkWashTheme.BaseSecondary.R, InkWashTheme.BaseSecondary.G, InkWashTheme.BaseSecondary.B, 0.92f);

        private TransitionSyncMessage _state = new TransitionSyncMessage();

        /// <summary>上一条消息中的进行中事件编号（用于识别「刚完成」的迁移）。</summary>
        private int _lastCurrentEventId;

        private bool _showingCompleted;
        private int _completedEventId;
        private float _fadeElapsed;
        private float _alpha;

        public InkTransitionBanner()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Visible = false;
            Size = new Float2(BannerWidth, BannerHeight);
        }

        /// <summary>由下行过渡事件状态消息驱动刷新。</summary>
        public void SetState(TransitionSyncMessage message)
        {
            if (message == null) return;

            int nextEventId = message.CurrentEventId;
            bool wasInProgress = _lastCurrentEventId > 0;

            if (nextEventId > 0)
            {
                // 触发/进行中：常驻显示，淡出计时归零
                _showingCompleted = false;
                _completedEventId = 0;
                _fadeElapsed = 0f;
                _alpha = 1f;
                Visible = true;
            }
            else if (wasInProgress && ContainsCompleted(message.Completed, _lastCurrentEventId))
            {
                // 由进行中转入已完成：显示完成提示并淡出
                _showingCompleted = true;
                _completedEventId = _lastCurrentEventId;
                _fadeElapsed = 0f;
                _alpha = 1f;
                Visible = true;
            }
            else if (wasInProgress)
            {
                // 未完成即结束（失败保护）：不显示完成提示，直接收起
                HideInstantly();
            }
            else if (!_showingCompleted)
            {
                Visible = false;
            }

            _state = message;
            _lastCurrentEventId = nextEventId;
        }

        /// <inheritdoc />
        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            if (!Visible || !_showingCompleted) return;

            _fadeElapsed += deltaTime;
            float t = Mathf.Saturate(_fadeElapsed / FadeOutSeconds);
            _alpha = 1f - t;
            if (t >= 1f)
            {
                HideInstantly();
            }
        }

        /// <inheritdoc />
        public override void Draw()
        {
            if (!Visible || Width <= 0f || Height <= 0f) return;

            float alpha = Mathf.Saturate(_alpha);
            var rect = new Rectangle(0f, 0f, Width, Height);
            InkRenderHelper.FillRoundedRectangle(rect, InkWashTheme.RadiusMd, Fade(BannerFill, alpha));
            InkRenderHelper.DrawRoundedRectangle(rect, InkWashTheme.RadiusMd,
                Fade(InkWashTheme.BorderGoldBright, alpha), 1f);

            int eventId = _showingCompleted ? _completedEventId : _state.CurrentEventId;
            int phase = _state.Phase < 0 ? 0 : (_state.Phase > TotalPhases ? TotalPhases : _state.Phase);

            var tagFont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 11f).GetFont();
            var titleFont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 16f).GetFont();
            var captionFont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f).GetFont();

            // 事件编号
            if (tagFont != null)
            {
                Render2D.DrawText(tagFont, $"T-0{eventId}",
                    new Rectangle(16f, 10f, 40f, 20f),
                    Fade(InkWashTheme.TextGold, alpha),
                    TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
            }

            // 事件名；完成态追加「已渡」
            if (titleFont != null)
            {
                string name = EventName(eventId);
                string title = _showingCompleted ? $"{name} · 已渡" : name;
                Render2D.DrawText(titleFont, title,
                    new Rectangle(60f, 8f, Width - 76f, 24f),
                    Fade(_showingCompleted ? InkWashTheme.TextJade : InkWashTheme.TextDefault, alpha),
                    TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
            }

            // 阶段进度：四段短条，已达段点亮
            for (int i = 0; i < TotalPhases; i++)
            {
                bool lit = _showingCompleted || i < phase;
                var segment = new Rectangle(
                    16f + i * (BarSegmentWidth + BarGap), 46f, BarSegmentWidth, BarSegmentHeight);
                Render2D.FillRectangle(segment, Fade(lit ? InkWashTheme.TextGold : InkWashTheme.BorderGoldSubtle, alpha));
            }

            if (captionFont != null)
            {
                string phaseText = _showingCompleted ? "过渡已成" : $"阶段 {phase} / {TotalPhases}";
                Render2D.DrawText(captionFont, phaseText,
                    new Rectangle(182f, 38f, Width - 198f, 22f),
                    Fade(_showingCompleted ? InkWashTheme.TextJade : InkWashTheme.TextSecondary, alpha),
                    TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
            }
        }

        private void HideInstantly()
        {
            Visible = false;
            _showingCompleted = false;
            _fadeElapsed = 0f;
            _alpha = 0f;
        }

        private static bool ContainsCompleted(int[] completed, int eventId)
        {
            if (completed == null) return false;
            for (int i = 0; i < completed.Length; i++)
            {
                if (completed[i] == eventId) return true;
            }
            return false;
        }

        private static string EventName(int eventId) => eventId switch
        {
            1 => "内息觉醒",
            2 => "武学瓶颈",
            3 => "天地感应",
            4 => "化神雷劫",
            5 => "大乘天劫",
            _ => "过渡事件",
        };

        private static Color Fade(Color color, float alpha) =>
            new Color(color.R, color.G, color.B, color.A * alpha);
    }
}