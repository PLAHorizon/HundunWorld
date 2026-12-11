// 程序化待机表情层（眨眼 / 微扫视 / 呼吸）——纯逻辑，无 Flax 依赖。
//
// 为什么放 Core：离线门禁 Tools/MetaHumanVerify 只编译 Core/*.cs。待机层最容易出的错是
// "相位算错、幅度越界、不可复算"，这些必须能用断言钉死，不能只靠 PIE 截图看。
// 运行时由 MetaHumanFaceAnimator 每帧调 Advance(deltaSeconds)，把结果并进 _layered / _offsets，
// 走 Owner.PushExpression 落地——这条路径不碰 Session.History（History 只在显式 Commit 时写）。
//
// 口径（先写死，避免"先写对再测"）：
//   * 时间只由 Advance 累加，不读系统时钟：同一串 delta 必得同一串输出。
//   * 随机用内部 LCG + 可设种子，不依赖 System.Random 的运行时实现：离线可复算。
//   * 眨眼包络双阶段：闭合 40%（快）、张开 60%（慢），峰值恰为 1；
//     原 MetaHumanFaceAnimator.UpdateAutoBlink 的对称正弦闭合/张开一样快，这里替换它。
//   * 微扫视/呼吸默认关：它们的骨落点依赖具体绑定，默认开会在别人不预期的画面上动骨。
//     只有显式给了骨名才输出对应 offset，且幅度固定上限，防止越界把脸拖走。
//   * 每帧输出先 Clear 再填：调用方拿到的永远是"本帧的待机贡献"，不是累计值。

using System;
using System.Collections.Generic;

namespace MetaHuman
{
    public sealed class MetaHumanIdleExpression
    {
        /// <summary>眨眼开关。与 MetaHumanFaceAnimator.AutoBlink 对接时由它控制。</summary>
        public bool BlinkEnabled = true;
        public float BlinkIntervalMin = 2.5f;
        public float BlinkIntervalMax = 6.0f;
        public float BlinkDuration = 0.22f;

        /// <summary>微扫视：默认关；必须给 EyeLeftBone/EyeRightBone 才会产出偏移。</summary>
        public bool SaccadeEnabled = false;
        public string EyeLeftBone = null;
        public string EyeRightBone = null;
        public float SaccadeAmplitudeCm = 0.015f;
        public float SaccadeIntervalMin = 1.8f;
        public float SaccadeIntervalMax = 4.5f;
        public float SaccadeDuration = 0.16f;

        /// <summary>呼吸：默认关；必须给 NeckBone 才产出偏移。</summary>
        public bool BreathEnabled = false;
        public string NeckBone = null;
        public float BreathAmplitudeCm = 0.01f;
        /// <summary>呼吸周期（秒）。4 秒 ≈ 15 次/分钟，静息偏高但可见；别低于 2 秒。</summary>
        public float BreathPeriodSeconds = 4.0f;

        // 本帧输出（调用方只读，Advance 会原地 Clear + 重填）。
        public float BlinkLeft { get; private set; }
        public float BlinkRight { get; private set; }
        public readonly Dictionary<string, MetaHumanVec3> Offsets = new Dictionary<string, MetaHumanVec3>(StringComparer.Ordinal);

        // 相位状态。全部由 Advance 推进。
        private double _time;
        private double _blinkStart = -1e9;
        private double _nextBlink;
        private double _saccadeStart = -1e9;
        private double _nextSaccade;
        private int _saccadeDirX;
        private int _saccadeDirY;
        private uint _rng;

        public MetaHumanIdleExpression(int seed = 20261206)
        {
            Reset(seed);
        }

        /// <summary>把相位与随机序列归零。换角色/重播时用，保证同一序列复现。</summary>
        public void Reset(int seed)
        {
            _time = 0.0;
            _blinkStart = -1e9;
            _saccadeStart = -1e9;
            // 首次眨眼不要卡在 t=0：留 1 秒间隔，避免刚生成角色就闭眼。
            _nextBlink = 1.0;
            _nextSaccade = 0.8;
            _saccadeDirX = 0;
            _saccadeDirY = 0;
            // LCG 不能取 0（否则序列恒 0）。用 uint 溢出做模 2^32。
            _rng = (uint)seed == 0u ? 1u : (uint)seed;
            BlinkLeft = 0f;
            BlinkRight = 0f;
            Offsets.Clear();
        }

        /// <summary>推进一帧。deltaSeconds 必须 >= 0；负值是调用方的时间倒流，直接拒绝。</summary>
        public void Advance(float deltaSeconds)
        {
            if (deltaSeconds < 0f)
            {
                throw new ArgumentOutOfRangeException("deltaSeconds", "待机层不接受负时间步");
            }
            _time += deltaSeconds;
            BlinkLeft = 0f;
            BlinkRight = 0f;
            Offsets.Clear();

            UpdateBlink();
            UpdateSaccade();
            UpdateBreath();
        }

        /// <summary>内部 LCG：NextDouble 语义 [0,1)。自己实现是为了跨 .NET 版本输出一致。</summary>
        private double NextDouble()
        {
            _rng = unchecked(_rng * 1664525u + 1013904223u);
            return _rng / 4294967296.0;
        }

        private double NextInterval(double min, double max)
        {
            double lo = Math.Max(0.1, min);
            double hi = Math.Max(lo, max);
            return lo + NextDouble() * (hi - lo);
        }

        private void UpdateBlink()
        {
            if (!BlinkEnabled)
            {
                return;
            }
            if (_time >= _nextBlink)
            {
                _blinkStart = _time;
                _nextBlink = _time + NextInterval(BlinkIntervalMin, BlinkIntervalMax)
                             + Math.Max(0.02f, BlinkDuration);
            }
            double dur = Math.Max(0.02, BlinkDuration);
            double elapsed = _time - _blinkStart;
            if (elapsed < 0.0 || elapsed > dur)
            {
                return;
            }
            float v = BlinkEnvelope((float)(elapsed / dur));
            // 左右眼几乎同步，但差 8ms 能避免"机械感"；不做随机抖动以免不可复算。
            float rightShift = Math.Min(0.04f, (float)dur * 0.2f);
            float r = BlinkEnvelope((float)((elapsed - rightShift) / dur));
            BlinkLeft = v;
            BlinkRight = Math.Max(0f, r);
        }

        /// <summary>
        /// 归一化时间 t∈[0,1] → 闭合值∈[0,1]。闭合段 0..0.4 用平滑加速，
        /// 张开段 0.4..1 用平滑减速；两段在 t=0.4 处都为 1，导数都为 0（无折角）。
        /// </summary>
        public static float BlinkEnvelope(float t)
        {
            if (t <= 0f || t >= 1f)
            {
                return 0f;
            }
            const float split = 0.4f;
            if (t < split)
            {
                float u = t / split;                 // 0..1
                return u * u * (3f - 2f * u);        // smoothstep：闭合越来越快
            }
            float w = (t - split) / (1f - split);    // 0..1
            return 1f - w * w * (3f - 2f * w);       // 张开越来越慢
        }

        private void UpdateSaccade()
        {
            if (!SaccadeEnabled || (string.IsNullOrEmpty(EyeLeftBone) && string.IsNullOrEmpty(EyeRightBone)))
            {
                return;
            }
            if (_time >= _nextSaccade)
            {
                _saccadeStart = _time;
                _nextSaccade = _time + NextInterval(SaccadeIntervalMin, SaccadeIntervalMax)
                               + Math.Max(0.02f, SaccadeDuration);
                // 四个方向 + 回中；用整数方向保证幅度不会因随机漂移累积。
                int pick = (int)(NextDouble() * 4.0) & 3;
                _saccadeDirX = (pick & 1) == 0 ? 1 : -1;
                _saccadeDirY = (pick & 2) == 0 ? 1 : -1;
            }
            double dur = Math.Max(0.02, SaccadeDuration);
            double elapsed = _time - _saccadeStart;
            if (elapsed < 0.0 || elapsed > dur)
            {
                return;
            }
            // 去程快、回程慢；峰值在 0.35。同一个包络给 X/Y，方向由 LCG 定。
            float env = BlinkEnvelope((float)((elapsed / dur - 0.35) / 0.65));
            float amp = Math.Max(0f, SaccadeAmplitudeCm);
            var v = new MetaHumanVec3(_saccadeDirX * amp * env, _saccadeDirY * amp * env * 0.5f, 0f);
            if (!string.IsNullOrEmpty(EyeLeftBone)) Offsets[EyeLeftBone] = v;
            if (!string.IsNullOrEmpty(EyeRightBone)) Offsets[EyeRightBone] = v;
        }

        private void UpdateBreath()
        {
            if (!BreathEnabled || string.IsNullOrEmpty(NeckBone))
            {
                return;
            }
            float period = Math.Max(0.5f, BreathPeriodSeconds);
            // 呼吸故意不用随机：固定低频正弦，保证长时间运行不漂移、不会和眨眼撞出节律叠加。
            float phase = (float)(_time / period * 2.0 * Math.PI);
            float amp = Math.Max(0f, BreathAmplitudeCm);
            Offsets[NeckBone] = new MetaHumanVec3(0f, (float)Math.Sin(phase) * amp, 0f);
        }
    }
}
