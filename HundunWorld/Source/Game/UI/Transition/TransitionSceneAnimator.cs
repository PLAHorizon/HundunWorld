using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Transition
{
    /// <summary>
    /// 过场动画场景（TransitionScene）的运行时导演脚本。
    /// <para>
    /// 它只负责「把进度与阶段状态变成画面」：驱动水墨天幕、鎏金笔触进度条、阶段节点轨道与各项文案，
    /// 自身不判断加载是否完成。真正的进度与阶段由 <see cref="GameSceneManager"/> 根据
    /// <see cref="HundunWorld.Game.Planet.WorldContentReadiness"/> 的区域内容就绪评估逐帧喂进来
    /// （<see cref="SetLoadingState"/>）。
    /// </para>
    /// <para>
    /// 单独在编辑器里 PIE 预览 TransitionScene 时（没有任何调用方驱动），会进入自动演示循环，
    /// 方便美术/策划直接看过场动效；一旦收到真实驱动立即退出演示。
    /// </para>
    /// </summary>
    public class TransitionSceneAnimator : Script
    {
        #region 配置

        /// <summary>标题文案。</summary>
        [Serialize] public string TitleText = "混沌世界";

        /// <summary>副标题文案。</summary>
        [Serialize] public string SubTitleText = "一花一世界 · 一叶一菩提";

        /// <summary>底部提示语轮换间隔（秒）。</summary>
        [Serialize] public float TipSwitchSeconds = 3.8f;

        /// <summary>进度条平滑跟随速度（越大跟得越紧）。</summary>
        [Serialize] public float ProgressFollowSpeed = 2.6f;

        /// <summary>没有任何调用方驱动时，是否自动循环演示（便于单独预览过场场景）。</summary>
        [Serialize] public bool AutoDemoWhenUndriven = true;

        /// <summary>底部轮换提示语。</summary>
        public List<string> Tips = new List<string>
        {
            "温馨提示：你的现在就是最好的昨天！",
            "山川草木，皆由心造。",
            "风起于青萍之末，云生于山川之间。",
            "一花一世界，一叶一菩提。",
            "万物并作，吾以观复。",
        };

        #endregion

        #region 场景控件缓存

        private bool _bound;
        private TransitionInkBackdrop _backdrop;
        private Label _sealLabel;
        private Label _titleLabel;
        private Label _subTitleLabel;
        private Label _stageLabel;
        private Label _percentLabel;
        private Label _tipLabel;
        private InkTransitionProgressBar _progressBar;
        private TransitionStageTrack _stageTrack;

        #endregion

        #region 运行状态

        private float _clock;
        private float _targetProgress;
        private float _displayProgress;

        private string _stageKey = string.Empty;
        private string _stageLabelText = string.Empty;
        private float _stageChangedAt = -10.0f;
        private int _completedMask = -1;

        private int _tipIndex;
        private float _tipTimer;
        private string _tipAppliedText;
        private string _percentAppliedText;

        private bool _driven;
        private float _undrivenSeconds;
        private float _demoProgress;

        // 单独预览时的演示阶段表（与正式加载阶段一致）
        private static readonly string[] DemoStageKeys = { "terrain", "vegetation", "pcg", "weather", "player", "ready" };
        private static readonly string[] DemoStageLabels = { "铺展山川地势", "唤醒林间草木", "织造万物生机", "汇聚四时天象", "接引侠客入世", "天地已成" };

        /// <summary>当前显示（平滑后）的进度 0..1。</summary>
        public float DisplayedProgress => _displayProgress;

        /// <summary>
        /// 新一轮场景切换开始时调用：把显示进度/阶段归零。
        /// 复用已加载的 TransitionScene 时，上一轮停在 100% 的显示值不会残留、回退到新进度。
        /// </summary>
        public void ResetProgress()
        {
            _driven = true;
            _undrivenSeconds = 0.0f;
            _demoProgress = 0.0f;
            _targetProgress = 0.0f;
            _displayProgress = 0.0f;
            _stageKey = string.Empty;
            _stageLabelText = string.Empty;
            _completedMask = -1;
            _percentAppliedText = null;

            if (_progressBar != null)
                _progressBar.Value = 0.0f;

            if (_percentLabel != null)
                _percentLabel.Text = "0%";

            if (_stageTrack != null)
            {
                _stageTrack.CompletedMask = 0;
                _stageTrack.ActiveIndex = 0;
            }
        }

        #endregion

        #region 生命周期

        public override void OnStart()
        {
            base.OnStart();

            if (BindScene())
                ApplyStaticStyle();
        }

        public override void OnUpdate()
        {
            base.OnUpdate();

            float dt = Time.DeltaTime;
            _clock += dt;

            if (!_bound)
            {
                if (!BindScene())
                    return;

                ApplyStaticStyle();
            }

            if (!_driven)
            {
                _undrivenSeconds += dt;

                // 真实场景切换期间禁止自动演示：GameSceneManager 尚未接管的前几帧里，\n                // 导演脚本若自行循环演示，过场刚出现就会看到进度自己往前涨，之后又被归零重跑。\n                var sceneManager = GameSceneManager.Instance;\n                bool realTransition = sceneManager != null\n                    && (sceneManager.IsTransitioning || sceneManager.CurrentSceneType != SceneType.Start);\n\n                if (AutoDemoWhenUndriven && _undrivenSeconds >= 1.2f && !realTransition)\n                    TickAutoDemo(dt);
            }

            // 进度平滑跟随（指数逼近，快而不跳）
            float follow = Mathf.Max(0.2f, ProgressFollowSpeed);
            _displayProgress = Mathf.Lerp(_displayProgress, _targetProgress, 1.0f - Mathf.Exp(-dt * follow));

            if (Mathf.Abs(_targetProgress - _displayProgress) < 0.0005f)
                _displayProgress = _targetProgress;

            _displayProgress = Mathf.Saturate(_displayProgress);

            if (_progressBar != null)
                _progressBar.Value = _displayProgress;

            if (_percentLabel != null)
            {
                int percent = Mathf.RoundToInt(_displayProgress * 100.0f);
                string text = percent.ToString() + "%";

                if (_percentAppliedText != text)
                {
                    _percentAppliedText = text;
                    _percentLabel.Text = text;
                }
            }

            // 阶段文案：切换时淡入 + 金色呼吸
            if (_stageLabel != null)
            {
                float since = _clock - _stageChangedAt;
                float fadeIn = Mathf.Saturate(since / 0.30f);
                float breathe = 0.84f + 0.16f * Mathf.Sin(_clock * 2.0f);
                var baseColor = InkWashTheme.GoldBright;
                _stageLabel.TextColor = new Color(baseColor.R, baseColor.G, baseColor.B, (0.30f + 0.70f * fadeIn) * breathe);
            }

            TickTips(dt);
        }

        #endregion

        #region 对外接口（GameSceneManager 驱动）

        /// <summary>
        /// 由 <see cref="GameSceneManager"/> 每帧调用：更新进度、当前阶段文案与阶段节点完成状态。
        /// </summary>
        /// <param name="progress01">目标进度 0..1（内部会平滑跟随）。</param>
        /// <param name="stageKey">当前阶段标识：terrain/vegetation/pcg/weather/player/ready。</param>
        /// <param name="stageLabel">当前阶段展示文案。</param>
        /// <param name="completedMask">已完成阶段位掩码（bit i 对应第 i 个节点）。</param>
        public void SetLoadingState(float progress01, string stageKey, string stageLabel, int completedMask)
        {
            _driven = true;
            _targetProgress = Mathf.Saturate(progress01);

            if (_completedMask != completedMask)
            {
                _completedMask = completedMask;

                if (_stageTrack != null)
                    _stageTrack.CompletedMask = completedMask;
            }

            int activeIndex = StageIndexFromKey(stageKey);

            if (_stageTrack != null && _stageTrack.ActiveIndex != activeIndex)
                _stageTrack.ActiveIndex = activeIndex;

            if (!string.IsNullOrEmpty(stageKey) && stageKey != _stageKey)
                _stageKey = stageKey;

            if (!string.IsNullOrEmpty(stageLabel) && stageLabel != _stageLabelText)
            {
                _stageLabelText = stageLabel;
                _stageChangedAt = _clock;

                if (_stageLabel != null && !string.Equals(_stageLabel.Text.ToString(), stageLabel))
                    _stageLabel.Text = stageLabel;
            }
        }

        #endregion

        #region 绑定场景控件

        private bool BindScene()
        {
            var scene = Actor?.Scene;

            if (scene == null)
                return false;

            _backdrop = FindControl<TransitionInkBackdrop>(scene, "InkBackdrop");
            _sealLabel = FindLabel(scene, "SealText");
            _titleLabel = FindLabel(scene, "TitleLabel");
            _subTitleLabel = FindLabel(scene, "SubTitleLabel");
            _stageLabel = FindLabel(scene, "StageLabel");
            _percentLabel = FindLabel(scene, "PercentLabel");
            _tipLabel = FindLabel(scene, "TipLabel");
            _progressBar = FindControl<InkTransitionProgressBar>(scene, "ProgressBar");
            _stageTrack = FindControl<TransitionStageTrack>(scene, "StageTrack");

            // 兼容旧场景：进度条还是普通 ProgressBar 时，把它的位置/外观转交给自定义笔触进度条。
            if (_progressBar == null)
            {
                var legacy = FindControl<ProgressBar>(scene, "ProgressBar");

                if (legacy != null)
                    _progressBar = UpgradeLegacyBar(legacy);
            }

            // 标题与进度条都能找到才算绑定成功（其余控件缺失只影响对应装饰）。
            _bound = _progressBar != null || _titleLabel != null;

            if (_bound)
            {
                Debug.Log($"[TransitionSceneAnimator] 绑定完成: backdrop={_backdrop != null} title={_titleLabel != null} " +
                          $"stage={_stageLabel != null} percent={_percentLabel != null} bar={_progressBar != null} track={_stageTrack != null}");
            }

            return _bound;
        }

        private static InkTransitionProgressBar UpgradeLegacyBar(ProgressBar legacy)
        {
            var parent = legacy.Parent;

            if (parent == null)
                return null;

            var bar = new InkTransitionProgressBar
            {
                Bounds = legacy.Bounds,
                AnchorPreset = legacy.AnchorPreset,
                Offsets = legacy.Offsets,
                BackgroundColor = legacy.BackgroundColor,
                BarColor = legacy.BarColor,
                Value = legacy.Value,
                CornerRadius = 8.0f,
                BarMargin = legacy.BarMargin,
            };

            int index = legacy.IndexInParent;
            legacy.Parent = null;
            parent.AddChild(bar);
            bar.IndexInParent = index;
            return bar;
        }

        private void ApplyStaticStyle()
        {
            if (_titleLabel != null)
            {
                _titleLabel.Text = TitleText ?? string.Empty;
                _titleLabel.Font = new FontReference(
                    InkWashTheme.GetFontForText(InkWashTheme.FontRole.Display, TitleText ?? "混沌世界"), 46.0f);
                _titleLabel.HorizontalAlignment = TextAlignment.Center;
                _titleLabel.VerticalAlignment = TextAlignment.Center;
                _titleLabel.Wrapping = TextWrapping.NoWrap;
                _titleLabel.ClipText = false;
                _titleLabel.AutoWidth = false;
                _titleLabel.AutoHeight = false;
                _titleLabel.AutoFitText = false;
                _titleLabel.TextColor = InkWashTheme.GoldBright;
                _titleLabel.TextColorHighlighted = InkWashTheme.GoldBright;
            }

            if (_sealLabel != null)
            {
                _sealLabel.Text = "混沌";
                _sealLabel.Font = new FontReference(
                    InkWashTheme.GetFontForText(InkWashTheme.FontRole.Display, "混沌"), 20.0f);
                _sealLabel.HorizontalAlignment = TextAlignment.Center;
                _sealLabel.VerticalAlignment = TextAlignment.Center;
                _sealLabel.Wrapping = TextWrapping.NoWrap;
                _sealLabel.AutoWidth = false;
                _sealLabel.AutoHeight = false;
                _sealLabel.AutoFitText = false;
                _sealLabel.TextColor = InkWashTheme.PaperBright;
                _sealLabel.TextColorHighlighted = InkWashTheme.PaperBright;
            }

            if (_subTitleLabel != null)
            {
                _subTitleLabel.Text = SubTitleText ?? string.Empty;
                _subTitleLabel.Font = new FontReference(
                    InkWashTheme.GetFontForText(InkWashTheme.FontRole.Prose, SubTitleText ?? "一花一世界"), 19.0f);
                _subTitleLabel.HorizontalAlignment = TextAlignment.Center;
                _subTitleLabel.VerticalAlignment = TextAlignment.Center;
                _subTitleLabel.Wrapping = TextWrapping.NoWrap;
                _subTitleLabel.AutoWidth = false;
                _subTitleLabel.AutoHeight = false;
                _subTitleLabel.AutoFitText = false;
                _subTitleLabel.TextColor = new Color(0.82f, 0.76f, 0.60f, 0.88f);
                _subTitleLabel.TextColorHighlighted = new Color(0.82f, 0.76f, 0.60f, 0.88f);
            }

            if (_stageLabel != null)
            {
                _stageLabel.Font = new FontReference(
                    InkWashTheme.GetFontForText(InkWashTheme.FontRole.Heading, "山海"), 25.0f);
                _stageLabel.HorizontalAlignment = TextAlignment.Center;
                _stageLabel.VerticalAlignment = TextAlignment.Center;
                _stageLabel.Wrapping = TextWrapping.NoWrap;
                _stageLabel.AutoWidth = false;
                _stageLabel.AutoHeight = false;
                _stageLabel.AutoFitText = false;
                _stageLabel.TextColor = InkWashTheme.GoldBright;

                if (string.IsNullOrEmpty(_stageLabelText))
                {
                    _stageLabelText = "铺展山川地势";
                    _stageChangedAt = _clock;
                    _stageLabel.Text = _stageLabelText;
                }
            }

            if (_percentLabel != null)
            {
                _percentLabel.Font = new FontReference(
                    InkWashTheme.GetFontForText(InkWashTheme.FontRole.Number, "88%"), 22.0f);
                _percentLabel.HorizontalAlignment = TextAlignment.Center;
                _percentLabel.VerticalAlignment = TextAlignment.Center;
                _percentLabel.Wrapping = TextWrapping.NoWrap;
                _percentLabel.AutoWidth = false;
                _percentLabel.AutoHeight = false;
                _percentLabel.AutoFitText = false;
                _percentLabel.TextColor = InkWashTheme.GoldPrimary;
                _percentLabel.TextColorHighlighted = InkWashTheme.GoldPrimary;
            }

            if (_tipLabel != null)
            {
                _tipLabel.Font = new FontReference(
                    InkWashTheme.GetFontForText(InkWashTheme.FontRole.Body, "温馨提示"), 16.0f);
                _tipLabel.HorizontalAlignment = TextAlignment.Center;
                _tipLabel.VerticalAlignment = TextAlignment.Center;
                _tipLabel.Wrapping = TextWrapping.NoWrap;
                _tipLabel.AutoWidth = false;
                _tipLabel.AutoHeight = false;
                _tipLabel.AutoFitText = false;

                string first = Tips != null && Tips.Count > 0 && !string.IsNullOrEmpty(Tips[0])
                    ? Tips[0]
                    : "温馨提示：你的现在就是最好的昨天！";
                _tipIndex = 0;
                _tipTimer = 0.0f;
                _tipAppliedText = first;
                _tipLabel.Text = first;
            }

            if (_progressBar != null && _stageTrack != null)
                _stageTrack.ActiveIndex = StageIndexFromKey(_stageKey);

            if (_backdrop != null)
                _backdrop.Visible = true;
        }

        #endregion

        #region 提示语与自动演示

        private void TickTips(float dt)
        {
            if (_tipLabel == null || Tips == null || Tips.Count == 0)
                return;

            float total = Mathf.Max(1.5f, TipSwitchSeconds);
            _tipTimer += dt;

            if (_tipTimer >= total)
            {
                _tipTimer = 0.0f;
                _tipIndex = (_tipIndex + 1) % Tips.Count;

                string next = Tips[_tipIndex] ?? string.Empty;

                if (_tipAppliedText != next)
                {
                    _tipAppliedText = next;
                    _tipLabel.Text = next;
                }
            }

            float fade = 0.42f;
            float a = Mathf.Saturate(_tipTimer / fade) * Mathf.Saturate((total - _tipTimer) / fade);
            var c = InkWashTheme.TextSecondary;
            _tipLabel.TextColor = new Color(c.R, c.G, c.B, 0.22f + 0.78f * a);
        }

        /// <summary>独立预览：无人驱动时循环演示一次完整的五阶段加载（约 9 秒一轮）。</summary>
        private void TickAutoDemo(float dt)
        {
            const float cycleSeconds = 9.0f;
            const float rampEnd = 0.80f;   // 80% 前跑完前四个阶段
            const float playerEnd = 0.94f; // 94% 前接引角色
            const float finishStart = 0.955f;

            _demoProgress += dt / cycleSeconds;

            if (_demoProgress >= 1.0f)
            {
                _demoProgress = 0.0f;
                _tipTimer = 0.0f;
            }

            float p = _demoProgress;
            float progress = p <= rampEnd
                ? Mathf.Saturate(p / rampEnd) * 0.80f
                : p <= playerEnd
                    ? 0.80f + (p - rampEnd) / (playerEnd - rampEnd) * 0.14f
                    : p < finishStart
                        ? 0.94f + (p - playerEnd) / (finishStart - playerEnd) * 0.03f
                        : Mathf.Lerp(0.97f, 1.0f, Mathf.Saturate((p - finishStart) / (1.0f - finishStart)));

            int active;
            int mask;

            if (p <= rampEnd)
            {
                // 四个主阶段等分
                float sub = p / rampEnd * 4.0f;
                active = Mathf.Clamp((int)sub, 0, 3);
                mask = 0;

                for (int i = 0; i < active; i++)
                    mask |= 1 << i;
            }
            else if (p <= playerEnd)
            {
                active = 4;
                mask = 0b1111;
            }
            else if (p < finishStart)
            {
                active = 5;
                mask = 0b11111;
            }
            else
            {
                active = 5;
                mask = 0b11111;
            }

            if (p >= finishStart)
                progress = 1.0f;

            string key = DemoStageKeys[Mathf.Clamp(active, 0, DemoStageKeys.Length - 1)];
            string label = DemoStageLabels[Mathf.Clamp(active, 0, DemoStageLabels.Length - 1)];

            SetDemoState(progress, key, label, mask);
        }

        private void SetDemoState(float progress, string key, string label, int mask)
        {
            _targetProgress = Mathf.Saturate(progress);

            if (_completedMask != mask)
            {
                _completedMask = mask;

                if (_stageTrack != null)
                    _stageTrack.CompletedMask = mask;
            }

            int activeIndex = StageIndexFromKey(key);

            if (_stageTrack != null && _stageTrack.ActiveIndex != activeIndex)
                _stageTrack.ActiveIndex = activeIndex;

            if (key != _stageKey)
                _stageKey = key;

            if (label != _stageLabelText)
            {
                _stageLabelText = label;
                _stageChangedAt = _clock;

                if (_stageLabel != null && !string.Equals(_stageLabel.Text.ToString(), label))
                    _stageLabel.Text = label;
            }
        }

        #endregion

        #region 工具

        private static int StageIndexFromKey(string stageKey)
        {
            switch (stageKey)
            {
            case "terrain": return 0;
            case "vegetation": return 1;
            case "pcg": return 2;
            case "weather": return 3;
            case "player": return 4;
            default: return 5;
            }
        }

        private static Label FindLabel(FlaxEngine.Scene scene, string actorName)
        {
            var actor = FindActorRecursive(scene, actorName);

            if (actor is UIControl control && control.Control is Label label)
                return label;

            return null;
        }

        private static T FindControl<T>(FlaxEngine.Scene scene, string actorName) where T : Control
        {
            var actor = FindActorRecursive(scene, actorName);

            if (actor is UIControl control)
                return control.Control as T;

            return null;
        }

        private static Actor FindActorRecursive(Actor root, string name)
        {
            if (root == null)
                return null;

            if (!(root is FlaxEngine.Scene) && root.Name == name)
                return root;

            var children = root.Children;

            if (children == null)
                return null;

            for (int i = 0; i < children.Length; i++)
            {
                var found = FindActorRecursive(children[i], name);

                if (found != null)
                    return found;
            }

            return null;
        }

        #endregion
    }
}
