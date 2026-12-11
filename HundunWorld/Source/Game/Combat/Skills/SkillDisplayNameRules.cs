using System;

namespace HundunWorld.Game.Combat.Skills
{
    /// <summary>
    /// 技能显示名的纯规则（不依赖 Flax，可链进测试工程）。
    /// <para>
    /// 口径见 docs/命名简化对照表_2026-12-03.md §8：客户端只显示末段招名，
    /// 五行 / 阶 / 境由 UI 独立标签承载。<see cref="FromFullName"/> 只用于显示，
    /// 动画映射、配置查表、种子脚本一律仍用全名。
    /// </para>
    /// </summary>
    public static class SkillDisplayNameRules
    {
        /// <summary>从「金·青锋三式·启锋」取「启锋」；无分隔符时原样返回。</summary>
        public static string FromFullName(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return string.Empty;
            int split = fullName.LastIndexOf('·');
            return split < 0 || split == fullName.Length - 1
                ? fullName
                : fullName.Substring(split + 1);
        }

        /// <summary>
        /// 取显示名：优先内容表里的 displayName；老档/网络下行没有该字段时按全名末段回退。
        /// </summary>
        public static string Pick(string displayName, string fullName)
        {
            return string.IsNullOrWhiteSpace(displayName) ? FromFullName(fullName) : displayName;
        }
    }
}
