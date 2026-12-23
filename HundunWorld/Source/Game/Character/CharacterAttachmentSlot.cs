using FlaxEngine;
using HundunWorld.Game.Equipment;
using System;

namespace HundunWorld.Game.Character
{
    /// <summary>
    /// 角色挂载槽位，保存已挂载的 Actor 及其局部偏移，并在每帧同步到目标骨骼。
    /// </summary>
    public class CharacterAttachmentSlot
    {
        public EquipmentSlot Slot;
        public Actor AttachedActor;
        public string BoneName;
        public Vector3 LocalOffset;
        public Quaternion LocalRotation;
        public Vector3 LocalScale;

        /// <summary>
        /// 装备类型，用于管理器按类型卸载。
        /// </summary>
        public EquipmentType Type;

        /// <summary>是否程序化外观（换身体模型时需要按新骨架重解算偏移）。</summary>
        public bool IsProcedural;

        /// <summary>
        /// 静态网格挂件是否按角色轴解算（与 <see cref="IsProcedural"/> 独立）。
        /// 为 true 时走与程序化挂件相同的 boneInv 抵消逻辑：把 Spec* 从角色轴换算到骨骼本地，
        /// 抵消挂载骨骼自身的朝向。面饰 facemask.flax 用此标志，避免被头骨本地轴转到右耳。
        /// </summary>
        public bool ResolveActorSpace;

        /// <summary>
        /// 是否跟随骨骼世界缩放。静态网格挂件（带贴图的剑等）按美术原尺度（cm）建模，
        /// 乘上骨骼世界缩放会被拉成长条，因此置 false。
        /// </summary>
        public bool UseBoneScale = true;

        /// <summary>程序化外观形状（同一槽换装时模型未变可复用）。</summary>
        public EquipProcShape ProcShape;

        /// <summary>程序化外观的原始挂载定义（角色轴 / 骨骼本地）。</summary>
        public EquipAttachSpace ProcSpace;
        public Vector3 SpecOffset;
        public Quaternion SpecRotation = Quaternion.Identity;
        public Vector3 SpecScale = Vector3.One;

        public CharacterAttachmentSlot(EquipmentSlot slot, Actor attachedActor, string boneName, Vector3 offset, Quaternion rotation, Vector3 scale)
        {
            Slot = slot;
            AttachedActor = attachedActor;
            BoneName = boneName;
            LocalOffset = offset;
            LocalRotation = rotation;
            LocalScale = scale;
        }

        /// <summary>
        /// 将挂载 Actor 同步到指定 AnimatedModel 的骨骼上。
        /// </summary>
        public void SyncToBone(AnimatedModel animatedModel)
        {
            if (AttachedActor == null) return;

            // 安全校验：避免在 SkinnedModel 未加载时调用 GetNodeTransformation 触发断言
            if (animatedModel == null || animatedModel.SkinnedModel == null || !animatedModel.SkinnedModel.IsLoaded)
            {
                // 如果骨骼模型未就绪，至少保持子 Actor 的本地变换，避免异常
                if (string.IsNullOrEmpty(BoneName))
                {
                    AttachedActor.LocalPosition = LocalOffset;
                    AttachedActor.LocalOrientation = LocalRotation;
                    AttachedActor.LocalScale = LocalScale;
                }
                return;
            }

            if (string.IsNullOrEmpty(BoneName))
            {
                AttachedActor.LocalPosition = LocalOffset;
                AttachedActor.LocalOrientation = LocalRotation;
                AttachedActor.LocalScale = LocalScale;
                return;
            }

            // 通过 FindSkinnedNodeName 做大小写修正，避免 "Head" vs "head" 之类的拼写差异导致找不到骨骼
            var resolvedBoneName = EquipmentDatabase.FindSkinnedNodeName(animatedModel.SkinnedModel, BoneName) ?? BoneName;
            animatedModel.GetNodeTransformation(resolvedBoneName, out Matrix worldMatrix, true);

            // 全零矩阵 = 骨骼不存在（Flax 找不到骨名时返回零矩阵），安全跳过
            if (worldMatrix.M11 == 0f && worldMatrix.M44 == 0f) return;

            var worldPosition = worldMatrix.TranslationVector;
            var worldRot = Quaternion.RotationMatrix(worldMatrix);
            var worldScale = worldMatrix.ScaleVector;

            AttachedActor.Position = worldPosition + LocalOffset * worldRot;
            AttachedActor.Orientation = worldRot * LocalRotation;
            // 程序化挂件网格本身按 cm 建模，不吃骨髓架缩放（骨骼世界矩阵可能带非均匀/负缩放，
            // 乘进去会把挂件拉成细条或巨大扁片）；其余挂件保持原有按骨骼缩放的行为。
            AttachedActor.Scale = (IsProcedural || !UseBoneScale) ? LocalScale : worldScale * LocalScale;
        }

        /// <summary>
        /// 按当前骨架绑定姿势把程序化挂载定义解算为骨骼本地偏移/旋转/缩放。
        /// <para>Actor 空间：偏移与旋转按角色朝向（<paramref name="actorWorldRotation"/>）解释，再换算到骨骼本地；\n        /// BoneLocal 空间：偏移与旋转直接就是骨骼本地值（+X 沿骨骼）。</para>
        /// 骨架未加载/骨骼缺失/矩阵异常时返回 false，保留上一次的局部值。
        /// </summary>
        public bool ResolveProcedural(AnimatedModel animatedModel, Quaternion actorWorldRotation)
        {
            if ((!IsProcedural && !ResolveActorSpace) || string.IsNullOrEmpty(BoneName)) return false;
            if (animatedModel == null || animatedModel.SkinnedModel == null || !animatedModel.SkinnedModel.IsLoaded) return false;

            // 通过 FindSkinnedNodeName 做大小写修正
            var resolvedBoneName = EquipmentDatabase.FindSkinnedNodeName(animatedModel.SkinnedModel, BoneName) ?? BoneName;
            animatedModel.GetNodeTransformation(resolvedBoneName, out Matrix boneWorld, true);

            // 全零矩阵 = 骨骼不存在
            if (boneWorld.M11 == 0f && boneWorld.M44 == 0f) return false;

            var bonePos = boneWorld.TranslationVector;
            if (!float.IsFinite(bonePos.X) || !float.IsFinite(bonePos.Y) || !float.IsFinite(bonePos.Z)) return false;

            var boneRot = Quaternion.RotationMatrix(boneWorld);
            if (!float.IsFinite(boneRot.X) || !float.IsFinite(boneRot.Y) || !float.IsFinite(boneRot.Z) || !float.IsFinite(boneRot.W)) return false;

            LocalScale = SpecScale;

            if (ProcSpace == EquipAttachSpace.BoneLocal)
            {
                LocalOffset = SpecOffset;
                LocalRotation = SpecRotation;
                return true;
            }

            // 单位四元数共轭即逆旋转
            var boneInv = new Quaternion(-boneRot.X, -boneRot.Y, -boneRot.Z, boneRot.W);
            var worldOffset = SpecOffset * actorWorldRotation;
            LocalOffset = worldOffset * boneInv;
            LocalRotation = boneInv * (actorWorldRotation * SpecRotation);
            return true;
        }
    }
}
