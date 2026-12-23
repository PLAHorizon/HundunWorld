using System;
using System.Collections.Generic;
using FlaxEngine;
using HundunWorld.Game.Equipment;

namespace HundunWorld.Game.Character
{
    /// <summary>
    /// 一件“蒙皮装备件”的运行时跟随器：把一个自带骨架/贴图的 SkinnedModel（如 IdaFaber 护甲件）
    /// 以独立 AnimatedModel 挂在角色身上，逐帧把主角色骨骼姿态复制给它。
    /// <para>
    /// 复制的不是裸矩阵，而是按绑定姿势做了一次“蒙皮增量迁移”：
    /// <c>A_armor = B_armor * inv(B_main) * A_main</c>（B = 模型空间绑定终矩阵，A = 当前终矩阵），
    /// 这样两套骨架绑定比例/局部轴不同也能贴合主角色姿态（与头盔挂件同思路，但按骨逐根）。
    /// 刚性模式（RigidBone 非空）则整件按指定主骨骼的增量刚性跟随（手持物/武器）。
    /// </para>
    /// </summary>
    public sealed class SkinnedAttachment
    {
        public EquipmentSlot Slot;
        public AnimatedModel Actor;
        public SkinnedModel Model;
        public MaterialBase Material;

        private struct BoneCopy
        {
            public int ArmorNodeIndex;
            public int MainNodeIndex;
            public string ArmorNode;
            public string MainNode;
            public Matrix BindArmor;
            public Matrix InvBindMain;
        }

        private readonly List<BoneCopy> _copies = new List<BoneCopy>();
        private SkinnedModel _boundMain;
        private string _rigidBone;
        private Matrix _rigidOffset = Matrix.Identity;

        public int CopyCount => _copies.Count;
        public bool IsRigid => !string.IsNullOrEmpty(_rigidBone);
        public string RigidBoneName => _rigidBone;
        public string BoundMainPath => _boundMain != null ? _boundMain.Path : null;
        public int LastMissingBones;
        public string LastMissingSample;

        /// <summary>配置刚性跟随（必须在第一次 Sync 之前调用）。</summary>
        public void SetRigid(string boneName, Vector3 offset, Quaternion rotation)
        {
            _rigidBone = boneName;
            _rigidOffset = Matrix.Transformation(Vector3.One, rotation, offset);
        }

        /// <summary>按当前主角色骨架重建绑定缓存（主模型变化时自动重来）。</summary>
        public void Bind(AnimatedModel main)
        {
            _copies.Clear();
            LastMissingBones = 0;
            LastMissingSample = null;
            _boundMain = null;

            if (main == null || Model == null) return;
            var mainModel = main.SkinnedModel;
            if (mainModel == null || !mainModel.IsLoaded || !Model.IsLoaded) return;
            var armorNodes = Model.Nodes;
            var mainNodes = mainModel.Nodes;
            if (armorNodes == null || armorNodes.Length == 0 || mainNodes == null || mainNodes.Length == 0) return;

            var armorBind = ComputeBindMatrices(armorNodes);
            var mainBind = ComputeBindMatrices(mainNodes);
            if (armorBind == null || mainBind == null) return;

            var mainByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < mainNodes.Length; i++)
            {
                var name = mainNodes[i].Name;
                if (!string.IsNullOrEmpty(name)) mainByName[name] = i;
            }

            if (!string.IsNullOrEmpty(_rigidBone))
            {
                if (!mainByName.TryGetValue(_rigidBone, out int mainIdx)) return;
                var invMain = Matrix.Invert(mainBind[mainIdx]);
                if (!IsFinite(invMain)) return;
                for (int i = 0; i < armorNodes.Length; i++)
                {
                    if (!IsFinite(armorBind[i])) continue;
                    _copies.Add(new BoneCopy
                    {
                        ArmorNodeIndex = i,
                        MainNodeIndex = mainIdx,
                        ArmorNode = armorNodes[i].Name,
                        MainNode = _rigidBone,
                        BindArmor = armorBind[i],
                        InvBindMain = invMain,
                    });
                }
            }
            else
            {
                // 先做同名骨骼直接映射；套装件里还有大量主骨架没有的专属骨
                // （如护肩的 ac_shoulderpad_l/r、披风 ac_cloak_*、头发 ac_hair_*），
                // 这些骨如果不跟随，会停在绑定姿势，角色蹲下时护肩就会悬在空中。
                var armorToMain = new int[armorNodes.Length];
                for (int i = 0; i < armorToMain.Length; i++) armorToMain[i] = -1;
                for (int i = 0; i < armorNodes.Length; i++)
                {
                    var name = armorNodes[i].Name;
                    if (string.IsNullOrEmpty(name)) continue;
                    if (mainByName.TryGetValue(name, out int mainIdx))
                        armorToMain[i] = mainIdx;
                }

                var missing = new List<string>();
                for (int i = 0; i < armorNodes.Length; i++)
                {
                    var name = armorNodes[i].Name;
                    if (string.IsNullOrEmpty(name)) continue;

                    int mainIdx = armorToMain[i];
                    if (mainIdx < 0)
                    {
                        // 专属骨没有同名主骨：沿骨架父链找到最近一根已映射到主骨架的祖先，
                        // 用该祖先的绑定→当前增量刚性带动它（保留它相对祖先的绑定偏移）。
                        int cur = armorNodes[i].ParentIndex;
                        int guard = 0;
                        while (cur >= 0 && cur < armorNodes.Length && guard++ < armorNodes.Length)
                        {
                            if (armorToMain[cur] >= 0)
                            {
                                mainIdx = armorToMain[cur];
                                break;
                            }
                            cur = armorNodes[cur].ParentIndex;
                        }
                        if (mainIdx < 0)
                        {
                            missing.Add(name);
                            continue;
                        }
                    }
                    if (!IsFinite(armorBind[i]) || !IsFinite(mainBind[mainIdx])) continue;
                    var invMain = Matrix.Invert(mainBind[mainIdx]);
                    if (!IsFinite(invMain)) continue;
                    _copies.Add(new BoneCopy
                    {
                        ArmorNodeIndex = i,
                        MainNodeIndex = mainIdx,
                        ArmorNode = name,
                        MainNode = mainNodes[mainIdx].Name,
                        BindArmor = armorBind[i],
                        InvBindMain = invMain,
                    });
                }
                LastMissingBones = missing.Count;
                if (missing.Count > 0)
                    LastMissingSample = string.Join(",", missing.GetRange(0, Math.Min(8, missing.Count)));
            }

            _boundMain = mainModel;
}

        /// <summary>每帧在主角色动画求值之后调用：复制整身局部变换与逐骨姿态。</summary>
        public void Sync(AnimatedModel main)
        {
            if (Actor == null || Model == null || main == null) return;
            var mainModel = main.SkinnedModel;
            if (mainModel == null || !mainModel.IsLoaded) return;
            if (!ReferenceEquals(mainModel, _boundMain) || _copies.Count == 0)
            {
                Bind(main);
                if (_copies.Count == 0) return;
            }

            // 模型空间对齐：装备件 Actor 与主身体 Actor 保持同一整身变换（父节点相同）。
            Actor.LocalPosition = main.LocalPosition;
            Actor.LocalOrientation = main.LocalOrientation;
            Actor.LocalScale = main.LocalScale;

            for (int i = 0; i < _copies.Count; i++)
            {
                var c = _copies[i];
                main.GetNodeTransformation(c.MainNodeIndex, out Matrix aMain, false);
                if (!IsFinite(aMain)) continue;
                Matrix aArmor;
                if (_rigidOffset != Matrix.Identity)
                    aArmor = c.BindArmor * _rigidOffset * c.InvBindMain * aMain;
                else
                    aArmor = c.BindArmor * c.InvBindMain * aMain;
                Actor.SetNodeTransformation(c.ArmorNodeIndex, aArmor, false);
            }
        }

        /// <summary>
        /// 骨架绑定终矩阵：<c>final[node] = local[node] * final[parent]</c>（行向量约定，与
        /// <see cref="EquipmentDatabase.TryGetBindNodeTransformation"/> 同序）。
        /// </summary>
        private static Matrix[] ComputeBindMatrices(SkeletonNode[] nodes)
        {
            if (nodes == null || nodes.Length == 0) return null;
            var result = new Matrix[nodes.Length];
            var state = new byte[nodes.Length]; // 0=未算 1=计算中 2=完成
            for (int i = 0; i < nodes.Length; i++)
            {
                int cur = i;
                int guard = 0;
                while (cur >= 0 && cur < nodes.Length && state[cur] == 0 && guard++ < nodes.Length)
                {
                    state[cur] = 1;
                    int p = nodes[cur].ParentIndex;
                    if (p < 0 || p >= nodes.Length || state[p] != 0) break;
                    cur = p;
                }
                // 从栈顶（最靠近根的未完成节点）往下累加
                var chain = new List<int>();
                cur = i;
                guard = 0;
                while (cur >= 0 && cur < nodes.Length && state[cur] == 1 && guard++ < nodes.Length)
                {
                    chain.Add(cur);
                    int p = nodes[cur].ParentIndex;
                    if (p < 0 || p >= nodes.Length || state[p] != 1) break;
                    cur = p;
                }
                for (int k = chain.Count - 1; k >= 0; k--)
                {
                    int idx = chain[k];
                    Matrix local = nodes[idx].LocalTransform.GetWorld();
                    int p = nodes[idx].ParentIndex;
                    result[idx] = (p >= 0 && p < nodes.Length && state[p] == 2)
                        ? local * result[p]
                        : local;
                    state[idx] = 2;
                }
            }
            return result;
        }

        private static bool IsFinite(Matrix m)
        {
            return float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14)
                && float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24)
                && float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34)
                && float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);
        }
    }
}
