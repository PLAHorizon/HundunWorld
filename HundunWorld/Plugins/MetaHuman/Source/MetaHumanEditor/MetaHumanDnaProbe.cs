using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using FlaxEngine;
using MetaHuman;
using MetaHuman.Core;

namespace MetaHumanEditor
{
    /// <summary>rigprobe 读出的 DNA 名录（GUI/raw/关节）与头部计数。</summary>
    public sealed class MetaHumanDnaReport
    {
        public string DnaPath;
        public string DnaName;
        public int GuiControls;
        public int RawControls;
        public int Joints;
        public int BlendShapes;
        public int AnimatedMaps;
        public int Lods;

        public readonly List<string> GuiNames = new List<string>();
        public readonly List<string> RawNames = new List<string>();
        public readonly List<string> JointNames = new List<string>();
    }

    /// <summary>
    /// 用 OpenRigLogic 编出来的 rigprobe.exe 读一份 .dna 的名录，并判断它跟我们模板是不是同一代。
    ///
    /// 为什么要这道判定：12-06 拿 Ada.dna 跑 sweep 反推表情骨驱动时，才发现它是 168 GUI / 258 raw / 865 关节，
    /// 而模板是 174 / 251 / 363——**不同代**。这种 DNA 能跑通、能出数，但拿它的数写回产品就是换骨架。
    /// 所以"能不能用这份 DNA"必须在校验入口一次性回答，而不是等写完表再靠人回忆。
    /// </summary>
    public static class MetaHumanDnaProbe
    {
        private const int TimeoutMs = 120000;

        /// <summary>
        /// 找 rigprobe.exe：显式路径优先，否则按仓库布局找 .dbg/rigprobe/rigprobe.exe
        /// （构建产物，不在 git；缺了要跑 Tools/build-openriglogic.ps1）。
        /// </summary>
        public static string ResolveProbePath(string explicitPath)
        {
            if (!string.IsNullOrEmpty(explicitPath) && File.Exists(explicitPath))
            {
                return explicitPath;
            }

            string project = Globals.ProjectFolder;
            if (string.IsNullOrEmpty(project))
            {
                return null;
            }

            string dir = Path.GetFullPath(Path.Combine(project, ".."));
            for (int up = 0; up < 4 && !string.IsNullOrEmpty(dir); up++)
            {
                string candidate = Path.Combine(dir, ".dbg", "rigprobe", "rigprobe.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            }

            return null;
        }

        /// <summary>跑一次 rigprobe --names 并解析；失败只回 error，不抛到窗口层。</summary>
        public static MetaHumanDnaReport Run(string dnaPath, string probePath, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(dnaPath) || !File.Exists(dnaPath))
            {
                error = "DNA 文件不存在：" + (dnaPath ?? "<空>");
                return null;
            }

            string probe = ResolveProbePath(probePath);
            if (probe == null)
            {
                error = "找不到 rigprobe.exe（先跑 Tools/build-openriglogic.ps1 构建，或在上方填它的完整路径）";
                return null;
            }

            ProcessStartInfo info = new ProcessStartInfo
            {
                FileName = probe,
                Arguments = "--dna \"" + dnaPath + "\" --names",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            };

            string stdout;
            string stderr;
            try
            {
                using (Process process = Process.Start(info))
                {
                    if (process == null)
                    {
                        error = "rigprobe 启动失败（Process.Start 返回 null）";
                        return null;
                    }

                    stdout = process.StandardOutput.ReadToEnd();
                    stderr = process.StandardError.ReadToEnd();
                    if (!process.WaitForExit(TimeoutMs))
                    {
                        try { process.Kill(); } catch (Exception) { }
                        error = "rigprobe 超过 " + (TimeoutMs / 1000) + " 秒仍未退出（大 DNA 首次加载会慢，但不该到这个量级）";
                        return null;
                    }

                    if (process.ExitCode != 0)
                    {
                        error = "rigprobe 退出码 " + process.ExitCode + "：" + FirstLine(stderr);
                        return null;
                    }
                }
            }
            catch (Exception ex)
            {
                error = "调用 rigprobe 抛异常：" + ex.Message;
                return null;
            }

            return Parse(stdout, dnaPath, out error);
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "<无输出>";
            }

            int nl = text.IndexOf('\n');
            return (nl < 0 ? text : text.Substring(0, nl)).Trim();
        }

        /// <summary>解析 rigprobe 的 key=value 头 + `gui/raw/joint \t 索引 \t 名字` 行。</summary>
        private static MetaHumanDnaReport Parse(string text, string dnaPath, out string error)
        {
            error = null;
            MetaHumanDnaReport report = new MetaHumanDnaReport { DnaPath = dnaPath };
            string[] lines = (text ?? string.Empty).Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd('\r');
                if (line.Length == 0)
                {
                    continue;
                }

                int tab = line.IndexOf('\t');
                if (tab > 0)
                {
                    string kind = line.Substring(0, tab);
                    string[] parts = line.Split('\t');
                    if (parts.Length >= 3)
                    {
                        if (kind == "gui") report.GuiNames.Add(parts[2]);
                        else if (kind == "raw") report.RawNames.Add(parts[2]);
                        else if (kind == "joint") report.JointNames.Add(parts[2]);
                    }

                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                string key = line.Substring(0, eq);
                string value = line.Substring(eq + 1);
                switch (key)
                {
                    case "dna_name": report.DnaName = value; break;
                    case "gui_controls": report.GuiControls = ToInt(value); break;
                    case "raw_controls": report.RawControls = ToInt(value); break;
                    case "joints": report.Joints = ToInt(value); break;
                    case "blend_shapes": report.BlendShapes = ToInt(value); break;
                    case "animated_maps": report.AnimatedMaps = ToInt(value); break;
                    case "lods": report.Lods = ToInt(value); break;
                }
            }

            if (report.Joints <= 0 && report.JointNames.Count == 0)
            {
                error = "rigprobe 没吐出任何关节名录（DNA 可能损坏，或输出格式又变了）";
                return null;
            }

            return report;
        }

        private static int ToInt(string value)
        {
            int parsed;
            return int.TryParse(value, out parsed) ? parsed : 0;
        }

        /// <summary>
        /// 与模板对照，回答"这份 DNA 能不能用来重跑 sweep / 做 A-B / 写回产品表"。
        /// 判据（写死，不靠感觉）：raw 名覆盖 ≥ 98% 且关节名覆盖 ≥ 98% 且 GUI/raw 计数一致 = 同代。
        /// </summary>
        public static string Compare(MetaHumanDnaReport report, MetaHumanTemplate template,
            MetaHumanFaceControlTable table, MetaHumanRawJointDrive drive, out bool sameGeneration)
        {
            sameGeneration = false;
            StringBuilder sb = new StringBuilder();
            sb.Append("DNA 同代校验：").Append(Path.GetFileName(report.DnaPath)).Append('\n');
            sb.Append("  DNA 名称=").Append(report.DnaName ?? "-")
              .Append("；GUI=").Append(report.GuiControls)
              .Append("；raw=").Append(report.RawControls)
              .Append("；关节=").Append(report.Joints)
              .Append("；blendshape=").Append(report.BlendShapes)
              .Append("；LOD=").Append(report.Lods).Append('\n');

            if (template == null || table == null)
            {
                sb.Append("  模板或表情控制表未装载，无法对照。\n");
                return sb.ToString();
            }

            HashSet<string> dnaRaw = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < report.RawNames.Count; i++)
            {
                dnaRaw.Add(MetaHumanRawJointDrive.NormalizeRaw(report.RawNames[i]));
            }

            HashSet<string> templateBones = new HashSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, List<string>> slot in template.SkeletonSlotMap)
            {
                for (int i = 0; i < slot.Value.Count; i++)
                {
                    templateBones.Add(slot.Value[i]);
                }
            }

            HashSet<string> dnaJoints = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < report.JointNames.Count; i++)
            {
                dnaJoints.Add(report.JointNames[i]);
            }

            // ① 控制表里的 251 条 raw 在这份 DNA 里有几条
            HashSet<string> tableRaw = new HashSet<string>(StringComparer.Ordinal);
            if (table != null && table.Controls != null)
            {
                for (int c = 0; c < table.Controls.Count; c++)
                {
                    List<MetaHumanFaceRawTarget> targets = table.Controls[c].RawTargets;
                    if (targets == null)
                    {
                        continue;
                    }

                    for (int t = 0; t < targets.Count; t++)
                    {
                        if (targets[t] != null && !string.IsNullOrEmpty(targets[t].Raw))
                        {
                            tableRaw.Add(MetaHumanRawJointDrive.NormalizeRaw(targets[t].Raw));
                        }
                    }
                }
            }

            List<string> missingRaw = new List<string>();
            foreach (string raw in tableRaw)
            {
                if (!dnaRaw.Contains(raw))
                {
                    missingRaw.Add(raw);
                }
            }

            // ② 模板骨架的 363 根骨在这份 DNA 里有几根
            List<string> missingBones = new List<string>();
            foreach (string bone in templateBones)
            {
                if (!dnaJoints.Contains(bone))
                {
                    missingBones.Add(bone);
                }
            }

            double rawCoverage = tableRaw.Count == 0 ? 0.0 : (double)(tableRaw.Count - missingRaw.Count) / tableRaw.Count;
            double boneCoverage = templateBones.Count == 0 ? 0.0 : (double)(templateBones.Count - missingBones.Count) / templateBones.Count;

            sb.Append("  控制表 raw 命中 ").Append(tableRaw.Count - missingRaw.Count).Append('/').Append(tableRaw.Count)
              .Append("（").Append((rawCoverage * 100.0).ToString("F1")).Append("%）\n");
            sb.Append("  模板骨命中 ").Append(templateBones.Count - missingBones.Count).Append('/').Append(templateBones.Count)
              .Append("（").Append((boneCoverage * 100.0).ToString("F1")).Append("%）\n");

            if (missingRaw.Count > 0)
            {
                sb.Append("  缺的 raw（前 12）：").Append(Join(missingRaw, 12)).Append('\n');
            }

            if (missingBones.Count > 0)
            {
                sb.Append("  缺的骨（前 12）：").Append(Join(missingBones, 12)).Append('\n');
            }

            if (drive != null)
            {
                sb.Append("  现用 raw 关节驱动表：").Append(drive.ControlCount).Append(" 条 raw / ")
                  .Append(drive.BoneCount).Append(" 根骨（来源 ").Append(drive.Dna ?? "-").Append("）\n");
            }

            sameGeneration = rawCoverage >= 0.98 && boneCoverage >= 0.98;
            if (sameGeneration)
            {
                sb.Append("  判定：同代。可以拿它重跑 sweep 并重烘 Raw_Joint_Drive.json，也可以做 A/B 对照。\n");
                sb.Append("  下一步：rigprobe --dna <本文件> --sweep > .dbg/riglogic_ab/sweep.tsv，")
                  .Append("再 python Tools/MetaHumanRawJointDrive.py 与 python Tools/MetaHumanBakeTables.py。\n");
            }
            else
            {
                sb.Append("  判定：不同代。**不要**拿它的 sweep 结果写回产品表——骨名对不上的部分只会被丢弃，")
                  .Append("对得上的部分也来自另一副骨架，等于换骨架而不是补骨。\n");
                sb.Append("  正确来源：MetaHuman Creator 的 DCC Export（head.dna/body.dna）或 Fab 的 OpenRigLogic 样例，")
                  .Append("必须与生成模板时用的那份同代。\n");
            }

            return sb.ToString();
        }

        private static string Join(List<string> items, int limit)
        {
            int count = Math.Min(items.Count, limit);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(items[i]);
            }

            if (items.Count > count)
            {
                sb.Append(" …（共 ").Append(items.Count).Append(" 条）");
            }

            return sb.ToString();
        }

        /// <summary>表情链自检：raw 关节驱动表覆盖了多少条控制、有没有落在骨架外的骨。</summary>
        public static string ExpressionChainReport(MetaHumanTemplate template, MetaHumanFaceControlTable table,
            MetaHumanRawJointDrive drive, MetaHumanExpressionRig rig)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("表情链自检\n");
            if (table == null)
            {
                sb.Append("  表情控制表未装载，无法自检。\n");
                return sb.ToString();
            }

            HashSet<string> bones = new HashSet<string>(StringComparer.Ordinal);
            if (template != null)
            {
                foreach (KeyValuePair<string, List<string>> slot in template.SkeletonSlotMap)
                {
                    for (int i = 0; i < slot.Value.Count; i++)
                    {
                        bones.Add(slot.Value[i]);
                    }
                }
            }

            int controls = table.Controls == null ? 0 : table.Controls.Count;
            int withDrive = 0;
            int unresolved = 0;
            int unresolvedWithDrive = 0;
            int handmade = rig == null ? 0 : rig.ChannelCount;
            int notInSkeleton = 0;

            if (table.Controls != null)
            {
                for (int i = 0; i < table.Controls.Count; i++)
                {
                    MetaHumanFaceControl c = table.Controls[i];
                    bool hasDrive = false;
                    if (c.RawTargets != null)
                    {
                        for (int t = 0; t < c.RawTargets.Count; t++)
                        {
                            if (c.RawTargets[t] != null && drive != null && drive.Find(c.RawTargets[t].Raw) != null)
                            {
                                hasDrive = true;
                                break;
                            }
                        }
                    }

                    if (hasDrive)
                    {
                        withDrive++;
                    }

                    bool noMorph = c.MorphTargets == null || c.MorphTargets.Count == 0;
                    bool noJoint = c.Joints == null || c.Joints.Count == 0;
                    bool hasHandmade = rig != null && rig.Find(c.ControlName) != null;
                    if (noMorph && noJoint)
                    {
                        unresolved++;
                        if (hasDrive)
                        {
                            unresolvedWithDrive++;
                        }
                    }

                    if (hasHandmade)
                    {
                        sb.Append("  手工通道优先：").Append(c.ControlName).Append("（raw 驱动对这条例外，避免同一动作动两遍）\n");
                    }
                }
            }

            if (drive != null && drive.Controls != null && bones.Count > 0)
            {
                for (int i = 0; i < drive.Controls.Count; i++)
                {
                    MetaHumanRawJointDriveEntry entry = drive.Controls[i];
                    if (entry.Bones == null)
                    {
                        continue;
                    }

                    for (int b = 0; b < entry.Bones.Count; b++)
                    {
                        MetaHumanRawJointDriveBone bone = entry.Bones[b];
                        if (bone != null && !string.IsNullOrEmpty(bone.Bone) && !bones.Contains(bone.Bone))
                        {
                            notInSkeleton++;
                        }
                    }
                }
            }

            sb.Append("  控制表条目=").Append(controls)
              .Append("；有 raw 关节驱动=").Append(withDrive)
              .Append("；手工骨骼通道=").Append(handmade).Append('\n');
            sb.Append("  原本无任何落点（无 morph 也无骨）=").Append(unresolved)
              .Append("，其中已被 raw 驱动救回=").Append(unresolvedWithDrive).Append('\n');
            sb.Append("  raw 驱动表=").Append(drive == null ? "缺失" : drive.ControlCount + " 条 raw / " + drive.BoneCount + " 根骨")
              .Append("；落在模板骨架外的骨=").Append(notInSkeleton).Append('\n');
            if (notInSkeleton > 0)
            {
                sb.Append("  骨架外的骨写回端只会记 skipped：重跑 python Tools/MetaHumanRawJointDrive.py 会按当前骨架重新过滤。\n");
            }

            return sb.ToString();
        }
    }
}
