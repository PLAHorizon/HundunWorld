using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MetaHuman.Core
{
    /// <summary>
    /// raw 表情控制 → 关节驱动表（UE 同源）。
    ///
    /// 为什么要这张表：UE 的求值链是 GUI→raw→（关节 + blendshape），我们此前的表情骨骼表
    /// （<see cref="MetaHumanExpressionRig"/>）只手工解了 7 条控制（眨眼/上下眼睑/张口），
    /// 其余 167 条没有骨映射，只能退回控制表里那套"把骨沿某个轴整块平推"的粗落点。
    /// 这份表是 OpenRigLogic 5.8 对每条 raw 单独取 +1 的实测结果，
    /// 即 UE 运行时真会怎么动——按 raw 值线性缩放后写回，语义与 RigLogic 的关节关键帧一致。
    ///
    /// 口径：
    /// <list type="bullet">
    /// <item>平移 cm、旋转 度，都是相对静止位的**局部增量**（旋转绕骨自身原点）。</item>
    /// <item>只收模板骨架里存在的骨，写回端不会因为它们不存在而记 skipped。</item>
    /// <item>旋转三轴同时非零时按 XYZ 顺序合成（DNA behavior 里的真实顺序探针未取，如实记在 RotationOrder）。</item>
    /// </list>
    /// </summary>
    public class MetaHumanRawJointDrive
    {
        public string Source { get; set; }

        public string Dna { get; set; }

        /// <summary>三轴旋转的合成顺序（当前生成器固定 XYZ）。</summary>
        public string RotationOrder { get; set; }

        public List<MetaHumanRawJointDriveEntry> Controls { get; set; }

        private Dictionary<string, MetaHumanRawJointDriveEntry> _byRaw;
        private int _boneCount;

        private static readonly JsonSerializerOptions Opts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        };

        public static MetaHumanRawJointDrive FromJson(string json)
        {
            MetaHumanRawJointDrive drive = JsonSerializer.Deserialize<MetaHumanRawJointDrive>(json, Opts);
            if (drive == null)
            {
                throw new InvalidDataException("raw 关节驱动表反序列化得到 null");
            }

            drive.BuildIndex();
            return drive;
        }

        /// <summary>raw 名在 DNA 里是点号（CTRL_expressions.browDownL），控制表里是下划线，统一后再比。</summary>
        public static string NormalizeRaw(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return string.Empty;
            }

            return name.Replace('.', '_').ToLowerInvariant();
        }

        private void BuildIndex()
        {
            _byRaw = new Dictionary<string, MetaHumanRawJointDriveEntry>(StringComparer.Ordinal);
            _boneCount = 0;
            if (Controls == null)
            {
                Controls = new List<MetaHumanRawJointDriveEntry>();
                return;
            }

            for (int i = 0; i < Controls.Count; i++)
            {
                MetaHumanRawJointDriveEntry entry = Controls[i];
                if (entry == null || string.IsNullOrEmpty(entry.Raw))
                {
                    continue;
                }

                if (entry.Bones == null)
                {
                    entry.Bones = new List<MetaHumanRawJointDriveBone>();
                }

                _boneCount += entry.Bones.Count;
                _byRaw[NormalizeRaw(entry.Raw)] = entry;
            }
        }

        public int ControlCount
        {
            get { return _byRaw == null ? 0 : _byRaw.Count; }
        }

        public int BoneCount
        {
            get { return _boneCount; }
        }

        /// <summary>按 raw 名取条目；查不到返回 null（说明这条 raw 在 DNA 里没有实测数据）。</summary>
        public MetaHumanRawJointDriveEntry Find(string raw)
        {
            if (_byRaw == null || string.IsNullOrEmpty(raw))
            {
                return null;
            }

            MetaHumanRawJointDriveEntry entry;
            return _byRaw.TryGetValue(NormalizeRaw(raw), out entry) ? entry : null;
        }
    }

    /// <summary>一条 raw 控制驱动的骨清单（已按幅度截断到配置的 top-N）。</summary>
    public class MetaHumanRawJointDriveEntry
    {
        public string Raw { get; set; }

        /// <summary>DNA 里的原名（带点号），排查时用来对照 rigprobe 的输出。</summary>
        public string DnaRaw { get; set; }

        /// <summary>RigLogic 里这条 raw 实际驱动的关节数（含我们骨架没有的），用来判断截断比例。</summary>
        public int MovedInDna { get; set; }

        public int Kept { get; set; }

        public List<MetaHumanRawJointDriveBone> Bones { get; set; }
    }

    /// <summary>单根骨在这条 raw 取 1 时的局部增量。</summary>
    public class MetaHumanRawJointDriveBone
    {
        [JsonPropertyName("n")]
        public string Bone { get; set; }

        /// <summary>[rx, ry, rz]，度。</summary>
        [JsonPropertyName("r")]
        public List<float> RotationDeg { get; set; }

        /// <summary>[tx, ty, tz]，厘米。</summary>
        [JsonPropertyName("t")]
        public List<float> TranslationCm { get; set; }
    }
}
