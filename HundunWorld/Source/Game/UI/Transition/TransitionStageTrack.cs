using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Transition
{
    /// <summary>
    /// 过场动画的阶段节点轨道：山川 → 草木 → 万物 → 天象 → 入世。
    /// 已完成的节点亮起鎏金实心点，当前阶段节点带呼吸金环，未到达的节点保持暗色；
    /// 状态由 <see cref="TransitionSceneAnimator"/> 每帧写入（<see cref="CompletedMask"/> / <see cref="ActiveIndex"/>）。
    /// </summary>
    public class TransitionStageTrack : Control
    {
        /// <summary>节点名称（逗号分隔，中英文逗号均可）。</summary>
        public string NodeLabels { get; set; } = "山川,草木,万物,天象,入世";

        /// <summary>已完成阶段位掩码（bit i 对应第 i 个节点）。</summary>
        public int CompletedMask { get; set; }

        /// <summary>当前正在进行的阶段下标（0..节点数-1；全部完成时为节点数）。</summary>
        public int ActiveIndex { get; set; } = 0;

        private float _time;
        private string[] _labels;

        public TransitionStageTrack()
        {
            BackgroundColor = Color.Transparent;
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            _time += deltaTime;
        }

        public override void Draw()
        {
            base.Draw();

            float w = Width;
            float h = Height;

            if (w <= 8.0f || h <= 8.0f)
                return;

            var labels = ResolveLabels();
            int count = labels.Length;

            if (count == 0)
                return;

            float margin = 56.0f;
            float span = Mathf.Max(1.0f, w - margin * 2.0f);
            float dotY = h * 0.26f;
            float step = count > 1 ? span / (count - 1) : 0.0f;

            float lineStart = margin;
            float lineEnd = margin + step * (count - 1);

            // 1) 基础连线
            Render2D.DrawLine(new Float2(lineStart, dotY), new Float2(lineEnd, dotY),
                new Color(0.55f, 0.58f, 0.66f, 0.22f), 1.0f);

            // 2) 已点亮的连线：连到最后一个连续完成的节点
            int doneRun = 0;
            for (int i = 0; i < count; i++)
            {
                if ((CompletedMask & (1 << i)) != 0)
                    doneRun = i + 1;
                else
                    break;
            }

            if (doneRun >= 1)
            {
                float litEnd = margin + step * Mathf.Min(doneRun - 1, count - 1);
                Render2D.DrawLine(new Float2(lineStart, dotY), new Float2(litEnd, dotY),
                    new Color(0.78f, 0.66f, 0.35f, 0.34f), 2.4f);
                Render2D.DrawLine(new Float2(lineStart, dotY), new Float2(litEnd, dotY),
                    new Color(0.90f, 0.80f, 0.52f, 0.75f), 1.0f);
            }

            // 3) 逐节点绘制
            float pulse = 0.5f + 0.5f * Mathf.Sin(_time * 2.4f);

            for (int i = 0; i < count; i++)
            {
                float x = margin + step * i;
                var center = new Float2(x, dotY);
                bool done = (CompletedMask & (1 << i)) != 0;
                bool active = !done && i == ActiveIndex;

                if (done)
                {
                    InkRenderHelper.FillCircle(center, 8.0f, new Color(0.78f, 0.66f, 0.35f, 0.16f));
                    InkRenderHelper.FillCircle(center, 3.6f, InkWashTheme.GoldPrimary);
                    InkRenderHelper.FillCircle(center, 1.5f, InkWashTheme.GoldBright);
                }
                else if (active)
                {
                    float ring = 5.2f + 1.6f * pulse;
                    InkRenderHelper.FillCircle(center, 11.0f + 3.0f * pulse, new Color(0.80f, 0.68f, 0.38f, 0.10f + 0.06f * pulse));
                    InkRenderHelper.DrawCircle(center, ring, new Color(0.90f, 0.80f, 0.52f, 0.55f + 0.35f * pulse), 1.3f);
                    InkRenderHelper.FillCircle(center, 3.2f, Color.Lerp(InkWashTheme.GoldPrimary, InkWashTheme.PaperBright, 0.35f + 0.35f * pulse));
                }
                else
                {
                    InkRenderHelper.FillCircle(center, 5.0f, new Color(0.30f, 0.33f, 0.42f, 0.55f));
                    InkRenderHelper.FillCircle(center, 2.4f, new Color(0.52f, 0.55f, 0.64f, 0.70f));
                }

                // 标签
                string label = labels[i];

                if (string.IsNullOrEmpty(label))
                    continue;

                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13.0f, label).GetFont();

                if (font == null)
                    continue;

                Color color;
                if (done)
                    color = new Color(0.86f, 0.76f, 0.50f, 0.92f);
                else if (active)
                    color = Color.Lerp(InkWashTheme.GoldPrimary, InkWashTheme.PaperBright, 0.35f + 0.35f * pulse);
                else
                    color = new Color(0.52f, 0.55f, 0.64f, 0.62f);

                var textRect = new Rectangle(x - 48.0f, dotY + 12.0f, 96.0f, 20.0f);
                Render2D.DrawText(font, label, textRect, color, TextAlignment.Center, TextAlignment.Near, TextWrapping.NoWrap);
            }
        }

        private string[] ResolveLabels()
        {
            if (_labels != null)
                return _labels;

            string raw = NodeLabels ?? string.Empty;
            var parts = raw.Split(new[] { ',', '，', '|' }, System.StringSplitOptions.None);
            _labels = parts;
            return _labels;
        }
    }
}
