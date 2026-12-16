using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse_Conversion.Animations.PSA;
using SharpGLTF.Schema2;
using SharpGLTF.Transforms;

namespace UEAssetConverter
{
    /// <summary>
    /// 把 CUE4Parse 解出的骨骼动画写成 glTF：一棵骨骼节点树 + 每个通道的关键帧。
    /// 之所以自己写而不是用库自带的导出器：CUE4Parse-Conversion 的网格导出不含动画，
    /// 动画只出 ActorX/UEFormat，而 Flax 的导入器只认 FBX/glTF 系列。
    /// </summary>
    public static class UeGltfAnimationWriter
    {
        public static string Write(CAnimSet animSet, string tempFolder, string name, List<string> warnings)
        {
            if (animSet == null)
                throw new ArgumentNullException(nameof(animSet));

            USkeleton skeleton = animSet.Skeleton;
            FMeshBoneInfo[] bones = skeleton != null && skeleton.ReferenceSkeleton != null
                ? skeleton.ReferenceSkeleton.FinalRefBoneInfo
                : null;
            FTransform[] refPose = skeleton != null && skeleton.ReferenceSkeleton != null
                ? skeleton.ReferenceSkeleton.FinalRefBonePose
                : null;

            if (bones == null || bones.Length == 0)
            {
                warnings.Add("骨架没有骨骼表，跳过 glTF 动画写出（动画需要骨骼名与层级）。");
                return null;
            }

            if (animSet.Sequences == null || animSet.Sequences.Count == 0)
            {
                warnings.Add("动画集里没有序列，跳过 glTF 写出。");
                return null;
            }

            ModelRoot model = ModelRoot.CreateModel();
            Scene scene = model.UseScene("Skeleton");

            Node[] nodes = new Node[bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                string boneName = GetBoneName(bones[i], i);
                int parentIndex = bones[i].ParentIndex;

                Node parent = parentIndex >= 0 && parentIndex < i ? nodes[parentIndex] : null;
                Node node = parent != null ? parent.CreateNode(boneName) : scene.CreateNode(boneName);

                if (refPose != null && i < refPose.Length)
                    node.LocalTransform = ToAffineTransform(refPose[i]);

                nodes[i] = node;
            }

            int channels = 0;
            foreach (CAnimSequence sequence in animSet.Sequences)
            {
                if (sequence == null || sequence.Tracks == null || sequence.Tracks.Count == 0)
                    continue;

                string animName = string.IsNullOrEmpty(sequence.Name) ? name : sequence.Name;
                Animation animation = model.CreateAnimation(animName);

                int trackCount = Math.Min(sequence.Tracks.Count, nodes.Length);
                for (int t = 0; t < trackCount; t++)
                {
                    CAnimTrack track = sequence.Tracks[t];
                    if (track == null)
                        continue;

                    Node node = nodes[t];

                    var translation = BuildVectorKeys(track.KeyPos, track.KeyPosTime, track.KeyTime);
                    if (translation != null && translation.Count > 1)
                    {
                        animation.CreateTranslationChannel(node, translation);
                        channels++;
                    }

                    var rotation = BuildQuaternionKeys(track.KeyQuat, track.KeyQuatTime, track.KeyTime);
                    if (rotation != null && rotation.Count > 1)
                    {
                        animation.CreateRotationChannel(node, rotation);
                        channels++;
                    }

                    var scale = BuildVectorKeys(track.KeyScale, track.KeyScaleTime, track.KeyTime);
                    if (scale != null && scale.Count > 1)
                    {
                        animation.CreateScaleChannel(node, scale);
                        channels++;
                    }
                }
            }

            if (channels == 0)
            {
                warnings.Add("所有轨道都没有关键帧，未写 glTF 动画。");
                return null;
            }

            Directory.CreateDirectory(tempFolder);
            string path = Path.Combine(tempFolder, UeTextureExporter.SanitizeFileName(name) + ".gltf");
            model.SaveGLTF(path, new WriteSettings { JsonIndented = true });
            return path;
        }

        private static string GetBoneName(FMeshBoneInfo bone, int index)
        {
            string name = bone.Name.ToString();
            return string.IsNullOrEmpty(name) ? "bone_" + index : name;
        }

        /// <summary>UE 是 Z 轴朝上，glTF 是 Y 轴朝上：交换 Y/Z 与 CUE4Parse 网格导出保持同一套约定。</summary>
        private static AffineTransform ToAffineTransform(FTransform transform)
        {
            FQuat rotation = transform.Rotation;
            FVector translation = transform.Translation;
            FVector scale = transform.Scale3D;

            var result = new AffineTransform(
                new Vector3((float)scale.X, (float)scale.Z, (float)scale.Y),
                new Quaternion((float)rotation.X, (float)rotation.Z, (float)rotation.Y, (float)rotation.W),
                new Vector3((float)translation.X, (float)translation.Z, (float)translation.Y));

            return result;
        }

        private static Dictionary<float, Vector3> BuildVectorKeys(FVector[] values, float[] ownTimes, float[] fallbackTimes)
        {
            if (values == null || values.Length == 0)
                return null;

            float[] times = ownTimes != null && ownTimes.Length == values.Length ? ownTimes : fallbackTimes;
            if (times == null || times.Length == 0)
            {
                // 没有时间轴就按帧号铺开，至少能用。
                times = new float[values.Length];
                for (int i = 0; i < times.Length; i++)
                    times[i] = i / 30.0f;
            }

            var keys = new Dictionary<float, Vector3>(values.Length);
            int count = Math.Min(values.Length, times.Length);
            for (int i = 0; i < count; i++)
            {
                var value = new Vector3((float)values[i].X, (float)values[i].Z, (float)values[i].Y);
                keys[times[i]] = value;
            }

            return keys.Count > 0 ? keys : null;
        }

        private static Dictionary<float, Quaternion> BuildQuaternionKeys(FQuat[] values, float[] ownTimes, float[] fallbackTimes)
        {
            if (values == null || values.Length == 0)
                return null;

            float[] times = ownTimes != null && ownTimes.Length == values.Length ? ownTimes : fallbackTimes;
            if (times == null || times.Length == 0)
            {
                times = new float[values.Length];
                for (int i = 0; i < times.Length; i++)
                    times[i] = i / 30.0f;
            }

            var keys = new Dictionary<float, Quaternion>(values.Length);
            int count = Math.Min(values.Length, times.Length);
            for (int i = 0; i < count; i++)
            {
                var value = new Quaternion((float)values[i].X, (float)values[i].Z, (float)values[i].Y, (float)values[i].W);
                keys[times[i]] = value;
            }

            return keys.Count > 0 ? keys : null;
        }
    }
}
