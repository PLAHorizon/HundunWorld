using System;
using System.Collections.Generic;
using FlaxEngine;

namespace HundunWorld.GAS.Gasp
{
    /// <summary>
    /// 轻量 BlendStack：最多 4 个播放器，交叉淡入淡出，逐骨混合。
    /// 与图姿态的混合在 Evaluate 里完成：玩家总权重 &lt; 1 时按剩余权重回到当前图姿态。
    /// </summary>
    public sealed class GaspBlendStack
    {
        private sealed class Player
        {
            public int Clip;
            public float Time;
            public float Weight;
            public float Target;
            public float FadeIn;
            public float FadeOut;
            public bool Loop;
            public int Slot;
            public float PlayRate = 1f;

            /// <summary>骨骼掩码（null = 全骨骼）；用于上半身/下半身分层混合。</summary>
            public bool[] Mask;
            /// <summary>剖面名（事件回调用；空串表示匿名层）。</summary>
            public string Profile = "";
            public bool ReportedCompleted;
        }

        private const int MaxPlayers = 4;
        private readonly List<Player> _players = new List<Player>(MaxPlayers);
        private readonly GaspPoseBuffer[] _poses = new GaspPoseBuffer[MaxPlayers];
        private readonly bool[] _slotUsed = new bool[MaxPlayers];
        private float[] _scratch;
        private GaspSkeleton _skel;

        /// <summary>新层开始混入（参数为剖面名）。</summary>
        public event Action<string> BlendStarted;
        /// <summary>某层淡入到位（权重达到 1）。</summary>
        public event Action<string> BlendCompleted;
        /// <summary>某层淡出完毕并被移除。</summary>
        public event Action<string> BlendFinished;

        /// <summary>启用 Inertialization：淡入/淡出按临界阻尼惯性化响应，切换走逐骨偏差衰减（见 <see cref="GaspInertializer"/>）。</summary>
        public bool InertializationEnabled;
        /// <summary>惯性化持续时间（秒）；Play 未指定 fadeOut 时作为缺省值。</summary>
        public float InertializationDuration = 0.20f;

        // 逐骨惯性化：切换时捕获“上一帧输出 − 新剪辑姿态”的偏差并衰减叠加，替代交叉淡入淡出。
        private readonly GaspInertializer _inertial = new GaspInertializer();
        private Transform[] _lastOutput;
        private bool[] _lastCovered;
        private bool _hasLastOutput;
        private bool _inertialPending;
        private float _pendingInertialDuration = 0.20f;
        // 根偏航抵消的惯性过渡：记录切换前最后一次输出的抵消值与当前是否待过渡。
        private float _lastTurnCancel;
        private float _inertialFromTurnYaw;
        private bool _hasInertialTurnYaw;

        /// <summary>惯性化偏差是否仍在衰减（诊断/自检）。</summary>
        public bool InertializationActive => _inertial.IsActive;
        /// <summary>本次惯性化覆盖的骨骼数（诊断/自检）。</summary>
        public int InertializedBoneCount => _inertial.BoneCount;

        // 跨库混合伙伴层（多库 PoseSearch 协同）：主层之外按权重叠加来自次级特征库的剪辑姿态。
        private int _partnerClip = -1;
        private float _partnerTime;
        private bool _partnerLoop;
        private float _partnerWeight;
        private float _partnerPlayRate = 1f;
        private GaspPoseBuffer _partnerPose;

        public int MainClip => _players.Count > 0 ? _players[_players.Count - 1].Clip : -1;
        public float MainTime => _players.Count > 0 ? _players[_players.Count - 1].Time : 0f;
        public int PlayerCount => _players.Count;
        public bool HasBlendPartner => _partnerClip >= 0 && _partnerWeight > 1e-4f;
        public int BlendPartnerClip => _partnerClip;
        public float BlendPartnerTime => _partnerTime;
        public float BlendPartnerWeight => _partnerWeight;

        /// <summary>当前主播放器的有效权重（Inertialization 开启时为曲线权重）。</summary>
        public float MainWeight => _players.Count > 0 ? EffectiveWeight(_players[_players.Count - 1]) : 0f;

        private float EffectiveWeight(Player p)
        {
            if (!InertializationEnabled)
                return p.Weight;
            if (p.Target >= p.Weight)
                return GaspBlendCurves.EvaluateInertial(p.Weight);
            return 1f - GaspBlendCurves.EvaluateInertial(1f - p.Weight);
        }

        /// <summary>
        /// 当前混合栈内各层整体转向剪辑在各自当前时间点的姿态偏航（弧度，正=右转）按有效权重加权之和。
        /// 本工程角色朝向由输入/ECS 驱动，播放 Stand_Turn / *_Turn / *_Reface 这类带整体转向的剪辑时，
        /// 上层需要把这份偏航从姿态里抵消掉，否则 Actor 转一次、动画再转一次（双倍转向）。
        /// 掩码叠加层（只驱动上半身）不参与抵扣。
        /// </summary>
        public float GetTurnYawCancel(GaspMotionDatabase motion)
        {
            if (motion == null || _players.Count == 0)
                return 0f;
            float sum = 0f;
            for (int i = 0; i < _players.Count; i++)
            {
                var p = _players[i];
                if (p.Mask != null || p.Clip < 0)
                    continue;
                float w = EffectiveWeight(p);
                if (w <= 0f)
                    continue;
                sum += motion.SampleTurnYaw(p.Clip, p.Time) * w;
            }
            // 惯性化切换时旧层瞬时退出，根偏航抵消也必须按同一衰减因子过渡，
            // 否则整体转向剪辑（Turn/Reface）切到 Idle/循环时身体偏航会在首帧跳一下。
            if (_hasInertialTurnYaw && _inertial.IsActive)
            {
                float decay = _inertial.CurrentDecay;
                if (decay > 0f)
                    sum += (_inertialFromTurnYaw - sum) * decay;
                else
                    _hasInertialTurnYaw = false;
            }
            // 跨库伙伴层若也是整体转向剪辑，其根偏航同样参与抵消。
            if (_partnerClip >= 0 && _partnerWeight > 1e-4f)
                sum += motion.SampleTurnYaw(_partnerClip, _partnerTime) * Mathf.Saturate(_partnerWeight);
            _lastTurnCancel = sum;
            return sum;
        }

        /// <summary>设置跨库混合伙伴层（次级特征库选中的剪辑）：按权重叠加到主层输出上。</summary>
        public void SetBlendPartner(int clip, float time, bool loop, float weight, float playRate = 1f)
        {
            _partnerClip = clip;
            _partnerTime = Mathf.Max(0f, time);
            _partnerLoop = loop;
            _partnerWeight = Mathf.Saturate(weight);
            _partnerPlayRate = Mathf.Clamp(playRate, 0.05f, 2.5f);
        }

        public void ClearBlendPartner()
        {
            _partnerClip = -1;
            _partnerTime = 0f;
            _partnerWeight = 0f;
        }

        /// <summary>设置主播放器播放速率（用于按实际移动速度抵消滑步）。</summary>
        public void SetMainPlayRate(float rate)
        {
            if (_players.Count > 0)
                // 上限与服务端/翻越计划压缩倍率口径一致（≤4x）：旧 2.5 上限会把短时长攀爬请求的 3x+ 倍率截断，
                // 导致动画比位移/计划慢、起身段被拖长。
                _players[_players.Count - 1].PlayRate = Mathf.Clamp(rate, 0.2f, 4f);
        }

        /// <summary>
        /// 直接定位主播放器时间（同一剪辑内跳转分段/根运动同步用；Play 对同剪辑小幅时间差会忽略，
        /// 需要显式跳转时调用本方法）。
        /// </summary>
        public void SetMainTime(float time)
        {
            if (_players.Count > 0)
                _players[_players.Count - 1].Time = Mathf.Max(0f, time);
        }

        public void Init(GaspSkeleton skeleton, int stride)
        {
            _skel = skeleton;
            _scratch = new float[stride];
            for (int i = 0; i < MaxPlayers; i++)
                _poses[i] = new GaspPoseBuffer(skeleton.Count);
            _partnerPose = new GaspPoseBuffer(skeleton.Count);
            _partnerClip = -1;
            _partnerTime = 0f;
            _partnerWeight = 0f;
            _partnerPlayRate = 1f;
            _inertial.Reset();
            _inertialPending = false;
            _hasInertialTurnYaw = false;
            _lastTurnCancel = 0f;
            _inertialFromTurnYaw = 0f;
            _hasLastOutput = false;
            _lastOutput = null;
            _lastCovered = null;
        }

        public void Play(int clip, float time, bool loop, float fadeIn, float fadeOut)
            => PlayMasked(clip, time, loop, fadeIn, fadeOut, null, "", fadeExisting: true);

        /// <summary>
        /// 叠加层：新增带掩码的层但**不**淡出已有层（上层动作在基础运动之上混合）。
        /// 与掩码配合时，未被掩码覆盖的骨骼仍完全由基础层决定。
        /// </summary>
        public void PlayOverlay(int clip, float time, bool loop, float fadeIn, float fadeOut, bool[] mask, string profile)
            => PlayMasked(clip, time, loop, fadeIn, fadeOut, mask, profile, fadeExisting: false);

        /// <summary>
        /// 带骨骼掩码/剖面名的播放：掩码只让该层作用于指定骨骼子树（如只混上半身）。
        /// 掩码为 null 时等价于 <see cref="Play(int,float,bool,float,float)"/>。
        /// </summary>
        public void PlayMasked(int clip, float time, bool loop, float fadeIn, float fadeOut, bool[] mask, string profile, bool fadeExisting = true)
        {
            if (_players.Count > 0)
            {
                var main = _players[_players.Count - 1];
                if (main.Clip == clip)
                {
                    float delta = Mathf.Abs(main.Time - time);
                    if (delta < 0.12f)
                        return;
                }
            }

            // 惯性化切换：旧层直接退出混合（不交叉淡入淡出），平滑全部交给逐骨偏差衰减；
            // 需要上一帧已有输出可作参照，首帧/叠加层仍走原有交叉淡入淡出。
            bool inertialSwitch = fadeExisting && InertializationEnabled && _hasLastOutput && _players.Count > 0;

            if (fadeExisting)
            {
                for (int i = 0; i < _players.Count; i++)
                {
                    _players[i].Target = 0f;
                    if (inertialSwitch)
                    {
                        _players[i].Weight = 0f;
                        _players[i].FadeOut = 0.001f;
                    }
                    else
                    {
                        _players[i].FadeOut = Mathf.Max(0.05f, fadeOut);
                    }
                }
            }
            if (inertialSwitch)
            {
                _inertialPending = true;
                _pendingInertialDuration = Mathf.Max(0.02f, fadeOut > 0f ? fadeOut : InertializationDuration);
            }

            var player = new Player
            {
                Clip = clip,
                Time = time,
                Weight = inertialSwitch ? 1f : 0f,
                Target = 1f,
                FadeIn = inertialSwitch ? 0.001f : Mathf.Max(0.02f, fadeIn),
                FadeOut = Mathf.Max(0.05f, fadeOut),
                Loop = loop,
                Slot = AcquireSlot(),
                Mask = mask,
                Profile = profile ?? "",
            };
            _players.Add(player);
            TrimToMax();
            if (!string.IsNullOrEmpty(player.Profile))
                BlendStarted?.Invoke(player.Profile);
        }

        /// <summary>只淡出指定剖面名的层（叠加层移除，不影响基础层）。</summary>
        public void StopProfile(string profile, float fadeOut = 0.1f)
        {
            if (string.IsNullOrEmpty(profile))
                return;
            for (int i = 0; i < _players.Count; i++)
            {
                if (string.Equals(_players[i].Profile, profile, StringComparison.Ordinal))
                {
                    _players[i].Target = 0f;
                    _players[i].FadeOut = Mathf.Max(0.05f, fadeOut);
                }
            }
        }

        public void StopAll(float fadeOut)
        {
            for (int i = 0; i < _players.Count; i++)
            {
                _players[i].Target = 0f;
                _players[i].FadeOut = Mathf.Max(0.05f, fadeOut);
            }
        }

        public void Update(float dt, GaspAnimationDatabase db)
        {
            _inertial.Tick(dt);
            if (_partnerClip >= 0 && _partnerClip < db.Clips.Count)
            {
                _partnerTime += dt * _partnerPlayRate;
                var pc = db.Clips[_partnerClip];
                if (pc.Loop)
                {
                    if (_partnerTime > pc.Length)
                        _partnerTime %= pc.Length;
                }
                else if (_partnerTime > pc.Length)
                {
                    _partnerTime = pc.Length;
                }
            }
            for (int i = _players.Count - 1; i >= 0; i--)
            {
                var p = _players[i];
                p.Time += dt * Mathf.Max(0.05f, p.PlayRate);
                var clip = db.Clips[p.Clip];
                if (clip.Loop)
                {
                    if (p.Time > clip.Length)
                        p.Time %= clip.Length;
                }
                else if (p.Time > clip.Length)
                {
                    p.Time = clip.Length;
                }

                StepPlayerWeight(p, dt, i);
            }
        }

        /// <summary>
        /// 只推进混合层权重与惯性化衰减，不改写任何层的时间（时间轴由外部写入时使用）。
        /// 翻越期间 <see cref="GaspAnimator.SetTraversalClipTime"/> 按计划逐帧写入主层时间，
        /// 但不能因此跳过权重推进与 <see cref="GaspInertializer.Tick"/>：
        /// 否则切换瞬间捕获的惯性偏差永远不衰减（<c>_elapsed</c> 停在 0 → 衰减因子恒为 1），
        /// 整段翻越姿态都被上一帧（站立/行走）的逐骨偏差扭曲，观感就是“身体被拖上去、腿脚还是旧姿势”。
        /// </summary>
        public void UpdateBlendState(float dt)
        {
            _inertial.Tick(dt);
            for (int i = _players.Count - 1; i >= 0; i--)
                StepPlayerWeight(_players[i], dt, i);
        }

        private void StepPlayerWeight(Player p, float dt, int index)
        {
            if (p.Target > p.Weight)
            {
                p.Weight = Mathf.Min(1f, p.Weight + dt / p.FadeIn);
            }
            else if (p.Target < p.Weight)
            {
                p.Weight = Mathf.Max(0f, p.Weight - dt / p.FadeOut);
            }

            if (!p.ReportedCompleted && p.Target >= 1f && p.Weight >= 0.999f)
            {
                p.ReportedCompleted = true;
                if (!string.IsNullOrEmpty(p.Profile))
                    BlendCompleted?.Invoke(p.Profile);
            }

            if (p.Weight <= 0.0005f && p.Target <= 0f)
            {
                ReleaseSlot(p.Slot);
                _players.RemoveAt(index);
                if (!string.IsNullOrEmpty(p.Profile))
                    BlendFinished?.Invoke(p.Profile);
            }
        }

        /// <summary>
        /// 输出混合后的**未转正**局部姿态。covered 节点由 GASP 接管；
        /// baseLocal 为当前动画图的原始局部矩阵（未做 Z-up 修正），用于淡入淡出衔接。
        /// </summary>
        public void Evaluate(GaspAnimationDatabase db, Matrix[] baseLocal, GaspPoseBuffer outPose)
        {
            outPose.Resize(_skel.Count);
            Array.Copy(_skel.Bind, outPose.Local, _skel.Count);
            Array.Clear(outPose.Covered, 0, _skel.Count);
            if (_players.Count == 0)
                return;

            for (int i = 0; i < _players.Count; i++)
            {
                var p = _players[i];
                var clip = db.Clips[p.Clip];
                GaspPoseUtil.SampleClip(clip, p.Time, _skel, _poses[p.Slot], _scratch);
            }

            // 惯性化捕获：新剪辑（主层）已在本帧采样，用"上一帧最终输出 − 新剪辑姿态"逐骨建偏差。
            if (_inertialPending)
            {
                int main = _players.Count - 1;
                var mainPose = _poses[_players[main].Slot];
                _inertial.Capture(_lastOutput, _lastCovered, mainPose, _skel.Count, _pendingInertialDuration);
                _inertialFromTurnYaw = _lastTurnCancel;
                _hasInertialTurnYaw = _inertial.IsActive;
                _inertialPending = false;
            }

            for (int node = 0; node < _skel.Count; node++)
            {
                float total = 0f;
                Quaternion rot = Quaternion.Identity;
                Vector3 trans = Vector3.Zero;
                Vector3 scale = Vector3.Zero;
                bool hasRot = false;
                for (int i = 0; i < _players.Count; i++)
                {
                    var p = _players[i];
                    float w = EffectiveWeight(p);
                    if (w <= 0f)
                        continue;
                    var pose = _poses[p.Slot];
                    if (p.Mask != null && !p.Mask[node])
                        continue;
                    if (!pose.Covered[node])
                        continue;
                    var t = pose.Local[node];
                    trans += t.Translation * w;
                    scale += new Vector3(t.Scale.X, t.Scale.Y, t.Scale.Z) * w;
                    if (!hasRot)
                    {
                        rot = t.Orientation;
                        hasRot = true;
                        total = w;
                    }
                    else
                    {
                        total += w;
                        rot = Quaternion.Slerp(rot, t.Orientation, w / Mathf.Max(total, 1e-5f));
                    }
                }
                if (!hasRot || total <= 0f)
                    continue;

                var blended = new Transform
                {
                    Translation = trans / total,
                    Orientation = Quaternion.Normalize(rot),
                };
                var s = scale / total;
                blended.Scale = new Float3(s.X, s.Y, s.Z);

                if (total < 0.999f && baseLocal != null)
                {
                    baseLocal[node].Decompose(out Transform baseT);
                    float w = Mathf.Saturate(total);
                    blended.Translation = Vector3.Lerp(baseT.Translation, blended.Translation, w);
                    blended.Orientation = Quaternion.Normalize(Quaternion.Slerp(baseT.Orientation, blended.Orientation, w));
                    blended.Scale = Float3.Lerp(baseT.Scale, blended.Scale, w);
                }

                outPose.Local[node] = blended;
                outPose.Covered[node] = true;
            }

            // 跨库伙伴层混合：来自次级特征库的剪辑姿态按权重叠到主层输出上（逐骨位置/旋转/缩放插值）。
            if (_partnerClip >= 0 && _partnerClip < db.Clips.Count && _partnerWeight > 1e-4f && _partnerPose != null)
            {
                var pclip = db.Clips[_partnerClip];
                GaspPoseUtil.SampleClip(pclip, _partnerTime, _skel, _partnerPose, _scratch);
                float pw = Mathf.Saturate(_partnerWeight);
                for (int node = 0; node < _skel.Count; node++)
                {
                    if (!_partnerPose.Covered[node])
                        continue;
                    var pt = _partnerPose.Local[node];
                    if (!outPose.Covered[node])
                    {
                        outPose.Local[node] = pt;
                        outPose.Covered[node] = true;
                        continue;
                    }
                    var cur = outPose.Local[node];
                    outPose.Local[node] = new Transform
                    {
                        Translation = Vector3.Lerp(cur.Translation, pt.Translation, pw),
                        Orientation = Quaternion.Normalize(Quaternion.Slerp(cur.Orientation, pt.Orientation, pw)),
                        Scale = Float3.Lerp(cur.Scale, pt.Scale, pw),
                    };
                }
            }

            // 惯性化叠加：把剩余偏差按阻尼衰减加回混合结果（衰减到 0 时输出就是纯新剪辑姿态）。
            if (InertializationEnabled && _inertial.IsActive)
                _inertial.Apply(outPose);

            // 记录本帧最终输出，作为下一次切换的惯性参照。
            if (InertializationEnabled)
            {
                if (_lastOutput == null || _lastOutput.Length != _skel.Count)
                {
                    _lastOutput = new Transform[_skel.Count];
                    _lastCovered = new bool[_skel.Count];
                }
                Array.Copy(outPose.Local, _lastOutput, _skel.Count);
                Array.Copy(outPose.Covered, _lastCovered, _skel.Count);
                _hasLastOutput = true;
            }
        }

        private int AcquireSlot()
        {
            for (int i = 0; i < MaxPlayers; i++)
            {
                if (!_slotUsed[i])
                {
                    _slotUsed[i] = true;
                    return i;
                }
            }
            return 0;
        }

        private void ReleaseSlot(int slot)
        {
            if (slot >= 0 && slot < MaxPlayers)
                _slotUsed[slot] = false;
        }

        private void TrimToMax()
        {
            while (_players.Count > MaxPlayers)
            {
                var p = _players[0];
                ReleaseSlot(p.Slot);
                _players.RemoveAt(0);
            }
        }
    }
}
