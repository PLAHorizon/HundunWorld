using System;
using System.Collections.Generic;
using FlaxEngine;

namespace HundunWorld.Game.Character
{
    /// <summary>
    /// ALS 剪辑里的 MetaHuman 通道按 UE Z-up 烘，Ada 骨架导入 Flax 后是 Y-up（厘米）。
    /// 直接播放会让整副骨架多转 −90°X：实测 pelvis 局部平移 (0, 2.94, −95.74)，而绑定姿态是 (0, 87.07, −2.09)。
    /// 动画更新后把每个节点的姿态矩阵换成 R_x(+90°)·M·R_x(−90°)，即绕 Actor 原点把姿态转正；
    /// 只对「挂了动画图的 Ada 身体」生效，不改资产、对无图状态零影响。
    /// </summary>
    public static class MetaHumanClipFrameFix
    {
        private static readonly Matrix ToModel = Matrix.RotationX(-Mathf.PiOverTwo);
        private static readonly Matrix ToClip = Matrix.RotationX(Mathf.PiOverTwo);
        private static readonly Dictionary<AnimatedModel, Action> Handlers = new Dictionary<AnimatedModel, Action>();
        private static readonly Dictionary<AnimatedModel, Matrix[]> Buffers = new Dictionary<AnimatedModel, Matrix[]>();
        private static readonly HashSet<AnimatedModel> Inside = new HashSet<AnimatedModel>();
        private static readonly Dictionary<AnimatedModel, int> ProbeNodes = new Dictionary<AnimatedModel, int>();
        private static readonly Dictionary<AnimatedModel, bool> Decisions = new Dictionary<AnimatedModel, bool>();
        private static int _logged;
        private static int _loggedSkip;

        public static void Attach(AnimatedModel model)
        {
            if (model == null || Handlers.ContainsKey(model))
            {
                return;
            }
            Action handler = () => Apply(model);
            Handlers[model] = handler;
            model.AnimationUpdated += handler;
        }

        public static void Detach(AnimatedModel model)
        {
            if (model == null)
            {
                return;
            }
            if (Handlers.TryGetValue(model, out Action handler))
            {
                model.AnimationUpdated -= handler;
                Handlers.Remove(model);
            }
            Buffers.Remove(model);
            ProbeNodes.Remove(model);
            Decisions.Remove(model);
        }

        private static void Apply(AnimatedModel model)
        {
            if (model == null || model.SkinnedModel == null || model.AnimationGraph == null)
            {
                return;
            }

            // 注意：**不按资产名**决定要不要转，而是按姿态数据自检后在首次有效帧锁定（见 NeedsZUpConversion）。
            // 2026-12-14 的教训：bodyShape 系列体型网格与 Ada 的绑定口径不同，
            // 对它无条件套用 Rx(−90)·M·Rx(+90) 会把整具人掀成侧躺；但反过来，
            // 以后换成别的骨架时又可能需要这层转换 —— 所以判据必须是数据，不是文件名。
            if (!Inside.Add(model))
            {
                return;
            }
            try
            {
                int count = model.SkinnedModel.Nodes.Length;
                if (count <= 0)
                {
                    return;
                }
                if (!Buffers.TryGetValue(model, out Matrix[] pose) || pose.Length != count)
                {
                    pose = new Matrix[count];
                    Buffers[model] = pose;
                }
                model.GetCurrentPose(out pose, false);
                if (pose == null || pose.Length == 0)
                {
                    return;
                }

                if (!NeedsZUpConversion(model, pose))
                {
                    // 这套骨架的剪辑没被压歪：此时再转一次就是"把人掀倒"，必须跳过。
                    if (_loggedSkip < 3)
                    {
                        _loggedSkip++;
                        Debug.Log("[MetaHumanClipFrameFix] 姿态本身已在 Y-up 口径，跳过转正: model="
                                  + (model.Parent != null ? model.Parent.Name : model.Name) + ", nodes=" + count);
                    }
                    return;
                }

                for (int i = 0; i < pose.Length; i++)
                {
                    pose[i] = ToModel * pose[i] * ToClip;
                }
                model.SetCurrentPose(pose, false);
                if (_logged < 3)
                {
                    _logged++;
                    Debug.Log("[MetaHumanClipFrameFix] 姿态已按 Z-up→Y-up 转正: model="
                              + (model.Parent != null ? model.Parent.Name : model.Name) + ", nodes=" + count);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[MetaHumanClipFrameFix] 姿态转正失败: " + ex.Message);
            }
            finally
            {
                Inside.Remove(model);
            }
        }

        /// <summary>
        /// 自检：这套骨架当前这帧的姿态是否被"Z-up 烘的剪辑"压歪了，值得做一次坐标转正。
        /// <para>
        /// 判据来自实测基线：Ada 绑定姿态里 pelvis 局部平移是 <c>(0, 87.07, −2.09)</c>（Y 就是身高量级），
        /// 而被 Z-up 剪辑压歪时变成 <c>(0, 2.94, −95.74)</c> —— 也就是**身高方向从 Y 换到了 Z**。
        /// 所以只看这一条：竖直量级跑到 Z 上去了 ⇒ 需要转正；Y 仍是身高量级 ⇒ 已经是 Y-up，转了反而躺倒。
        /// </para>
        /// <para>
        /// 用数据而不是资产名判，是因为这张判据对任何骨架都成立；按文件名分支只会在换资产时再次踩坑
        /// （2026-12-14 实机侧躺就是这么来的：bodyShape 明明已经正确，却照样被转了 90°）。
        /// </para>
        /// </summary>
        private static bool NeedsZUpConversion(AnimatedModel model, Matrix[] pose)
        {
            // 判定**一次性锁定**：每帧重判会来回翻转 —— 转换后的姿态若被下一帧读回来，
            // 判据就从"Z 上是身高"变成"Y 上是身高"，于是逐帧 转/不转 交替，画面会抖。
            if (Decisions.TryGetValue(model, out bool decided))
            {
                return decided;
            }

            int index = FindVerticalProbeNode(model);
            if (index < 0 || index >= pose.Length)
            {
                // 找不到判据骨：按历史行为转（Ada 那套仍是默认口径）。
                return true;
            }

            Vector3 translation = pose[index].TranslationVector;
            float magnitudeY = Mathf.Abs(translation.Y);
            float magnitudeZ = Mathf.Abs(translation.Z);

            // 只在两种特征都很明确时才锁定：Z 上明显是身高 ⇒ 需要转；Y 上明显是身高 ⇒ 不需要。
            // 中间态（两者都小 / 接近）说明这一帧还没产出有效姿态，本轮按历史行为处理，不锁定。
            const float dominant = 3f;
            const float meaningful = 10f;   // cm：低于这个量级说明不是"身高方向"
            if (magnitudeZ > meaningful && magnitudeZ > magnitudeY * dominant)
            {
                Decisions[model] = true;
                Debug.Log("[MetaHumanClipFrameFix] 判定需要 Z-up→Y-up 转正（pelvis/Z=" + translation.Z.ToString("F1")
                          + "cm）: model=" + (model.Parent != null ? model.Parent.Name : model.Name));
                return true;
            }

            if (magnitudeY > meaningful && magnitudeY > magnitudeZ * dominant)
            {
                Decisions[model] = false;
                Debug.Log("[MetaHumanClipFrameFix] 判定无需转正，姿态本身已是 Y-up（pelvis/Y=" + translation.Y.ToString("F1")
                          + "cm）: model=" + (model.Parent != null ? model.Parent.Name : model.Name));
                return false;
            }

            return true;
        }

        /// <summary>
        /// 找"竖直判据骨"：优先 pelvis（两套骨架都有），其次 hips / root。
        /// 索引按骨架缓存，避免每帧遍历几百个节点。
        /// </summary>
        private static int FindVerticalProbeNode(AnimatedModel model)
        {
            if (ProbeNodes.TryGetValue(model, out int cached))
            {
                return cached;
            }

            int found = -1;
            var nodes = model.SkinnedModel.Nodes;
            for (int pass = 0; pass < 3 && found < 0; pass++)
            {
                string wanted = pass == 0 ? "pelvis" : (pass == 1 ? "hips" : "root");
                for (int i = 0; i < nodes.Length; i++)
                {
                    string name = nodes[i].Name;
                    if (!string.IsNullOrEmpty(name) && string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        found = i;
                        break;
                    }
                }
            }

            ProbeNodes[model] = found;
            return found;
        }
    }
}
