using System;
using System.Collections.Generic;
using FlaxEngine;

namespace HundunWorld.Game.Gasp
{
    /// <summary>单段布娃娃刚体定义（纯数据，可在无物理场景的离线测试里验证计划）。</summary>
    public struct GaspRagdollBodyPlan
    {
        public string Name;
        public int Bone;
        public int ParentBody;
        public float Radius;
        public float Mass;
    }

    /// <summary>
    /// 基于 Flax 物理刚体 + 球形关节（SphericalJoint）的逐骨布娃娃系统：
    /// 进入 Ragdoll 时按当前姿态为 pelvis/spine/head/上肢/下肢创建 RigidBody + SphereCollider，
    /// 相邻刚体用 SphericalJoint 连接在子骨骼关节处；每帧把刚体世界变换写回 AnimatedModel 组件姿态，
    /// 形成真正的逐骨碰撞、关节约束与堆叠效果。
    /// </summary>
    public sealed class GaspFlaxRagdoll
    {
        public bool Active { get; private set; }
        public bool IsSettled { get; private set; }
        public float Elapsed { get; private set; }
        public string LastError { get; private set; }
        public int BodyCount => _bodies != null ? _bodies.Count : 0;
        public int JointCount => _joints != null ? _joints.Count : 0;
        /// <summary>Ragdoll 期间被临时转为触发器的角色自身碰撞体数量（BodyCollider 等）。</summary>
        public int FilteredOwnerColliderCount => _filteredColliders != null ? _filteredColliders.Count : 0;
        public RigidBody RootBody => _bodies != null && _bodies.Count > 0 ? _bodies[0].Body : null;

        private struct OwnerColliderState
        {
            public Collider Collider;
            public bool WasTrigger;
        }

        private readonly List<OwnerColliderState> _filteredColliders = new List<OwnerColliderState>();

        private struct BodyEntry
        {
            public RigidBody Body;
            public SphereCollider Collider;
            public int Bone;
            public Matrix InitialWorld;
        }

        private readonly List<BodyEntry> _bodies = new List<BodyEntry>();
        private readonly List<SphericalJoint> _joints = new List<SphericalJoint>();
        private int[] _nodeBody;
        private Matrix[] _nodeOffset;
        private Matrix[] _bodyWorld;
        private Vector3[] _initialBodyCenters;
        private AnimatedModel _model;

        /// <summary>
        /// 纯数据：按骨架生成逐骨刚体计划。返回的 ParentBody 指向列表内索引（-1 为根）。
        /// 每根可用骨骼生成一段；缺失骨骼自动跳过并把子骨挂到上一条可用刚体。
        /// </summary>
        public static List<GaspRagdollBodyPlan> BuildPlan(GaspSkeleton skel)
        {
            var plans = new List<GaspRagdollBodyPlan>();
            if (skel == null)
                return plans;
            string[] names =
            {
                "pelvis", "spine_02", "head",
                "upperarm_l", "lowerarm_l", "hand_l",
                "upperarm_r", "lowerarm_r", "hand_r",
                "thigh_l", "calf_l", "foot_l",
                "thigh_r", "calf_r", "foot_r",
            };
            float[] radii = { 12f, 11f, 10f, 6f, 5f, 4f, 6f, 5f, 4f, 8f, 6f, 5f, 8f, 6f, 5f };
            float[] masses = { 14f, 16f, 5f, 3f, 2f, 1f, 3f, 2f, 1f, 8f, 4f, 2f, 8f, 4f, 2f };
            int[] parents = { -1, 0, 1, 1, 3, 4, 1, 6, 7, 0, 9, 10, 0, 12, 13 };

            for (int i = 0; i < names.Length; i++)
            {
                int bone = skel.Find(names[i]);
                if (bone < 0)
                    continue;
                int parentBody = -1;
                if (parents[i] >= 0)
                {
                    // 向上回溯到最近一个已经规划的真实刚体，跳过缺失的中间骨。
                    int p = parents[i];
                    while (p >= 0)
                    {
                        string pn = names[p];
                        for (int k = plans.Count - 1; k >= 0; k--)
                        {
                            if (plans[k].Name == pn)
                            {
                                parentBody = k;
                                break;
                            }
                        }
                        if (parentBody >= 0)
                            break;
                        p = parents[p];
                    }
                }
                plans.Add(new GaspRagdollBodyPlan
                {
                    Name = names[i],
                    Bone = bone,
                    ParentBody = parentBody,
                    Radius = radii[i],
                    Mass = masses[i],
                });
            }
            return plans;
        }

        public bool Begin(GaspSkeleton skel, AnimatedModel model, Matrix[] componentPose,
            Vector3 baseVelocity, Vector3 impulse, Actor spawnParent)
        {
            End();
            LastError = null;
            if (skel == null || model == null || componentPose == null || componentPose.Length < skel.Count || spawnParent == null)
            {
                LastError = "missing skeleton/model/pose/scene parent";
                return false;
            }
            _model = model;
            var parent = spawnParent.Parent ?? spawnParent;
            // 关键：必须在生成布娃娃刚体之前过滤角色自身的 BodyCollider/其它碰撞体，
            // 否则原地生成的骨盆刚体会立刻与自身胶囊碰撞并把角色弹飞。
            FilterOwnerColliders(spawnParent);
            var plans = BuildPlan(skel);
            if (plans.Count == 0)
            {
                LastError = "empty ragdoll plan";
                RestoreOwnerColliders();
                return false;
            }

            // 模型空间组件姿态 -> 刚体世界矩阵。
            Transform mt = model.Transform;
            Matrix modelWorld = Matrix.Transformation(mt.Scale, mt.Orientation, mt.Translation);
            Matrix[] world = new Matrix[skel.Count];
            for (int i = 0; i < skel.Count; i++)
                world[i] = componentPose[i] * modelWorld;

            var bodyInitialWorld = new Matrix[plans.Count];
            for (int i = 0; i < plans.Count; i++)
            {
                var plan = plans[i];
                Vector3 p = world[plan.Bone].TranslationVector;
                Quaternion q = Quaternion.RotationMatrix(world[plan.Bone]);
                q.Normalize();

                var rb = new RigidBody
                {
                    Name = "GaspRagdoll_" + plan.Name,
                    IsActive = true,
                    EnableSimulation = true,
                    IsKinematic = false,
                    EnableGravity = true,
                    UseCCD = true,
                    LinearDamping = 0.05f,
                    AngularDamping = 0.6f,
                    MaxAngularVelocity = 14f,
                    Mass = plan.Mass,
                    OverrideMass = true,
                };
                Level.SpawnActor(rb, parent);
                rb.Position = p;
                rb.Orientation = q;
                rb.Scale = Vector3.One;
                rb.IsActive = true;

                var col = rb.AddChild<SphereCollider>();
                col.Name = "GaspRagdollCol_" + plan.Name;
                col.Radius = plan.Radius;
                col.LocalPosition = Vector3.Zero;
                col.IsActive = true;

                // 初始速度：角色当前速度 + 受击冲量；给四肢一点随机角速度让布娃娃自然展开。
                rb.LinearVelocity = baseVelocity + impulse;
                rb.AngularVelocity = new Vector3(i * 0.37f - 1.0f, (i % 3 - 1) * 0.6f, (i % 2 == 0 ? 0.8f : -0.8f));

                bodyInitialWorld[i] = Matrix.Transformation(Vector3.One, q, p);
                _bodies.Add(new BodyEntry
                {
                    Body = rb,
                    Collider = col,
                    Bone = plan.Bone,
                    InitialWorld = bodyInitialWorld[i],
                });
            }

            // 关节：父刚体作为 joint 的父 Actor，Target = 子刚体，锚点取子骨初始世界位置（解剖关节处）。
            for (int i = 0; i < plans.Count; i++)
            {
                int pb = plans[i].ParentBody;
                if (pb < 0 || pb >= _bodies.Count)
                    continue;
                Vector3 jointPos = world[plans[i].Bone].TranslationVector;
                try
                {
                    var joint = new SphericalJoint
                    {
                        Name = "GaspRagdollJoint_" + plans[i].Name,
                        IsActive = true,
                        // joint 挂载在父刚体 Actor 下，Target 指向子刚体：约束父/子骨骼在解剖关节处连接。
                        Target = _bodies[i].Body,
                        EnableCollision = false,
                        EnableAutoAnchor = false,
                        BreakForce = float.MaxValue,
                        BreakTorque = float.MaxValue,
                        Flags = SphericalJointFlag.None,
                    };
                    Level.SpawnActor(joint, _bodies[pb].Body);
                    joint.IsActive = true;
                    joint.SetJointLocation(jointPos);
                    _joints.Add(joint);
                }
                catch (Exception ex)
                {
                    LastError = "joint " + plans[i].Name + ": " + ex.Message;
                }
            }

            // 全部骨骼分配到最近的刚体，并记录相对该刚体的初始世界偏移（保持蒙皮闭环）。
            _nodeBody = new int[skel.Count];
            _nodeOffset = new Matrix[skel.Count];
            _bodyWorld = new Matrix[plans.Count];
            _initialBodyCenters = new Vector3[plans.Count];
            for (int i = 0; i < plans.Count; i++)
            {
                _bodyWorld[i] = bodyInitialWorld[i];
                _initialBodyCenters[i] = world[plans[i].Bone].TranslationVector;
            }
            int[] boneToBody = new int[skel.Count];
            for (int i = 0; i < boneToBody.Length; i++)
                boneToBody[i] = -1;
            for (int b = 0; b < plans.Count; b++)
                boneToBody[plans[b].Bone] = b;
            for (int i = 0; i < skel.Count; i++)
            {
                int cur = i;
                int body = -1;
                while (cur >= 0)
                {
                    if (cur < boneToBody.Length && boneToBody[cur] >= 0)
                    {
                        body = boneToBody[cur];
                        break;
                    }
                    cur = cur < skel.Parents.Length ? skel.Parents[cur] : -1;
                }
                if (body < 0) body = 0;
                _nodeBody[i] = body;
                _nodeOffset[i] = world[i] * Matrix.Invert(bodyInitialWorld[body]);
            }

            Elapsed = 0f;
            IsSettled = false;
            Active = true;
            return true;
        }

        public void Update(float dt)
        {
            if (!Active)
                return;
            Elapsed += dt;
            float maxSpeed = 0f;
            for (int i = 0; i < _bodies.Count; i++)
            {
                var rb = _bodies[i].Body;
                if (rb == null)
                    continue;
                maxSpeed = Mathf.Max(maxSpeed, rb.LinearVelocity.Length);
            }
            IsSettled = maxSpeed < 35f && Elapsed > 0.5f;
        }

        /// <summary>把刚体世界变换写回 AnimatedModel 组件姿态（所有骨骼刚性跟随最近刚体）。</summary>
        public void SyncPose(Matrix[] componentPose, GaspSkeleton skel, AnimatedModel model)
        {
            if (!Active || componentPose == null || skel == null || model == null || _bodies == null || _nodeBody == null || _nodeBody.Length < skel.Count)
                return;
            if (model != _model)
                _model = model;
            for (int i = 0; i < _bodies.Count; i++)
            {
                var rb = _bodies[i].Body;
                if (rb == null)
                    continue;
                _bodyWorld[i] = Matrix.Transformation(Vector3.One, rb.Orientation, rb.Position);
            }
            Transform mt = model.Transform;
            Matrix modelWorld = Matrix.Transformation(mt.Scale, mt.Orientation, mt.Translation);
            Matrix modelWorldInv = Matrix.Invert(modelWorld);
            for (int i = 0; i < skel.Count && i < componentPose.Length; i++)
            {
                int body = Mathf.Clamp(_nodeBody[i], 0, _bodyWorld.Length - 1);
                componentPose[i] = _nodeOffset[i] * _bodyWorld[body] * modelWorldInv;
            }
            model.SetCurrentPose(componentPose, false);
        }

        /// <summary>
        /// 递归收集角色根节点下的全部 Collider（BodyCollider、武器/受击盒等），
        /// Ragdoll 期间临时设为触发器使其不与布娃娃刚体发生实体碰撞，结束/销毁时恢复原状态。
        /// </summary>
        private void FilterOwnerColliders(Actor ownerRoot)
        {
            if (ownerRoot == null)
                return;
            CollectOwnerColliders(ownerRoot, 0);
        }

        private void CollectOwnerColliders(Actor actor, int depth)
        {
            if (actor == null || depth > 16)
                return;
            if (actor is Collider c)
            {
                bool wasTrigger = false;
                try { wasTrigger = c.IsTrigger; } catch { wasTrigger = false; }
                if (!wasTrigger)
                {
                    try { c.IsTrigger = true; } catch { }
                    _filteredColliders.Add(new OwnerColliderState { Collider = c, WasTrigger = wasTrigger });
                }
            }
            var children = actor.GetChildren<Actor>();
            for (int i = 0; i < children.Length; i++)
                CollectOwnerColliders(children[i], depth + 1);
        }

        private void RestoreOwnerColliders()
        {
            for (int i = _filteredColliders.Count - 1; i >= 0; i--)
            {
                var state = _filteredColliders[i];
                if (state.Collider == null)
                    continue;
                try { state.Collider.IsTrigger = state.WasTrigger; } catch { }
            }
            _filteredColliders.Clear();
        }

        public void End()
        {
            RestoreOwnerColliders();
            for (int i = 0; i < _joints.Count; i++)
            {
                if (_joints[i] != null)
                    FlaxEngine.Object.Destroy(_joints[i]);
            }
            _joints.Clear();
            for (int i = 0; i < _bodies.Count; i++)
            {
                if (_bodies[i].Body != null)
                    FlaxEngine.Object.Destroy(_bodies[i].Body);
            }
            _bodies.Clear();
            _nodeBody = null;
            _nodeOffset = null;
            _bodyWorld = null;
            _initialBodyCenters = null;
            _model = null;
            Active = false;
            IsSettled = false;
            Elapsed = 0f;
        }
    }
}
