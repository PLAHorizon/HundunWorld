using FlaxEngine;

namespace HundunWorld.GAS.Gasp
{
    /// <summary>
    /// 逐骨惯性化（UE FAnimNode_Inertialization 同思路）：
    /// 切换瞬间把"上一帧姿态 − 新剪辑姿态"的逐骨偏差存成快照，随后按临界阻尼曲线衰减叠加到新姿态上。
    /// 与交叉淡入淡出相比：
    /// - 切换首帧输出与上一帧完全一致（姿态连续，不会出现两段剪辑求平均导致的脚部拖滑/停顿）；
    /// - 衰减段起始速度与末端速度都为 0（惯性保持、无过冲），曲线复用 <see cref="GaspBlendCurves.DecayPoseOffset"/>。
    /// 只作用于新姿态覆盖到的骨骼（<see cref="GaspPoseBuffer.Covered"/>），未覆盖骨骼仍由图/绑定姿态决定。
    /// </summary>
    public sealed class GaspInertializer
    {
        private Vector3[] _translationDelta;
        private Quaternion[] _rotationDelta;
        private Vector3[] _scaleDelta;
        private bool[] _active;
        private int _count;

        private float _elapsed;
        private float _duration = 0.2f;
        private bool _hasCapture;

        /// <summary>是否仍持有未衰减完的惯性偏差。</summary>
        public bool IsActive => _hasCapture;

        /// <summary>本次惯性化时长（秒）。</summary>
        public float Duration => _duration;

        /// <summary>本次惯性偏差覆盖的骨骼数（诊断/断言用）。</summary>
        public int BoneCount { get; private set; }

        /// <summary>当前衰减因子（1→0；未激活时为 0）。供根偏航抵消等按层权重的通道与姿态同步衰减。</summary>
        public float CurrentDecay
        {
            get
            {
                if (!_hasCapture)
                    return 0f;
                if (_elapsed <= 0f)
                    return 1f;
                if (_elapsed >= _duration)
                    return 0f;
                return GaspBlendCurves.DecayPoseOffset(_elapsed, _duration);
            }
        }

        public void Reset()
        {
            _hasCapture = false;
            _elapsed = 0f;
            BoneCount = 0;
            if (_active != null)
                System.Array.Clear(_active, 0, _count);
        }

        private void EnsureCapacity(int count)
        {
            if (_count == count && _active != null)
                return;
            _count = count;
            _translationDelta = new Vector3[count];
            _rotationDelta = new Quaternion[count];
            _scaleDelta = new Vector3[count];
            _active = new bool[count];
        }

        /// <summary>
        /// 捕获惯性偏差：<paramref name="prevLocal"/> 为切换前最后一帧写出的局部姿态，
        /// <paramref name="incoming"/> 为新剪辑在切换时刻的姿态（只对双方都覆盖的骨骼生效）。
        /// </summary>
        public void Capture(Transform[] prevLocal, bool[] prevCovered, GaspPoseBuffer incoming, int count, float duration)
        {
            if (prevLocal == null || incoming == null || count <= 0 || incoming.Local == null)
            {
                Reset();
                return;
            }
            EnsureCapacity(count);
            int n = Mathf.Min(count, Mathf.Min(prevLocal.Length, incoming.Local.Length));
            int active = 0;
            for (int node = 0; node < n; node++)
            {
                bool ok = incoming.Covered[node]
                          && (prevCovered == null || (node < prevCovered.Length && prevCovered[node]));
                if (!ok)
                {
                    _active[node] = false;
                    continue;
                }
                var prev = prevLocal[node];
                var next = incoming.Local[node];
                _active[node] = true;
                _translationDelta[node] = prev.Translation - next.Translation;
                _rotationDelta[node] = RotationDelta(next.Orientation, prev.Orientation);
                _scaleDelta[node] = new Vector3(
                    prev.Scale.X - next.Scale.X,
                    prev.Scale.Y - next.Scale.Y,
                    prev.Scale.Z - next.Scale.Z);
                active++;
            }
            for (int node = n; node < _count; node++)
                _active[node] = false;
            BoneCount = active;
            _elapsed = 0f;
            _duration = Mathf.Max(0.01f, duration);
            _hasCapture = active > 0;
        }

        /// <summary>由 from 转到 to 的偏差旋转：Compose(from, RotationDelta(from, to)) ≈ to。</summary>
        public static Quaternion RotationDelta(Quaternion from, Quaternion to)
            => Quaternion.Normalize(Quaternion.Multiply(Quaternion.Invert(from), to));

        /// <summary>按行向量矩阵约定合成旋转：Compose(a, b) 把 a 与 b 续接（与 Quaternion.Multiply 同语义）。</summary>
        public static Quaternion Compose(Quaternion a, Quaternion b)
            => Quaternion.Normalize(Quaternion.Multiply(a, b));

        /// <summary>推进衰减时间；到时长后自动失效。返回当前衰减因子（1→0）。</summary>
        public float Tick(float dt)
        {
            if (!_hasCapture)
                return 0f;
            _elapsed += Mathf.Max(0f, dt);
            if (_elapsed >= _duration)
            {
                _hasCapture = false;
                BoneCount = 0;
                return 0f;
            }
            return GaspBlendCurves.DecayPoseOffset(_elapsed, _duration);
        }

        /// <summary>把剩余惯性偏差叠加到混合后的局部姿态上（只作用于新姿态覆盖到的骨骼）。</summary>
        public void Apply(GaspPoseBuffer pose)
        {
            if (!_hasCapture || pose == null || pose.Local == null)
                return;
            float decay = CurrentDecay;
            if (decay <= 1e-5f)
                return;
            int n = Mathf.Min(_count, Mathf.Min(pose.Local.Length, pose.Covered.Length));
            for (int node = 0; node < n; node++)
            {
                if (!_active[node] || !pose.Covered[node])
                    continue;
                var t = pose.Local[node];
                t.Translation += _translationDelta[node] * decay;
                var delta = Quaternion.Slerp(Quaternion.Identity, _rotationDelta[node], decay);
                t.Orientation = Compose(t.Orientation, delta);
                var s = _scaleDelta[node] * decay;
                t.Scale = new Float3(t.Scale.X + s.X, t.Scale.Y + s.Y, t.Scale.Z + s.Z);
                pose.Local[node] = t;
            }
        }
    }
}
