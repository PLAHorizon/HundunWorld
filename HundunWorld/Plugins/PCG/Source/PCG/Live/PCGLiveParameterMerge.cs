// PCG 插件 - 线上内容与天气桥的覆盖合并
// 属于 FlaxEngine PCG 插件。见 docs/PCG_LIVE_WORLD_M4_2026-12-08.md。
//
// 同一个 PCGVolume 上可能同时有三个写入者：场景文档（作者手填）、天气桥（每帧变化的天气量）、
// 线上内容包（服务端签发的分块参数）。它们都往同一个 `ParameterOverrides` 数组里写，
// 谁\"整体替换\"谁就会把另外两个静默抹掉——表现是\"推送完之后天气不生效了\"，却没有任何报错。
//
// 这里定下一条唯一且可解释的规则：
//   * 每个写入者只改**自己拥有**的参数名；
//   * 遇到同名的外来值，保留外来值，不覆盖；
//   * 天气桥的名字优先级最高（连续模拟值必须唯一），线上内容包遇到天气名就让位；
//   * 顺序保持\"先来后到\"：已有条目原样留下，新条目追加，于是重复合并不会抖动数组。

using System;
using System.Collections.Generic;
using PCG.Graph;
using PCG.Runtime;

namespace PCG.Live
{
    /// <summary>把线上内容包的参数覆盖并入体积现有的覆盖。</summary>
    public static class PCGLiveParameterMerge
    {
        /// <summary>
        /// 计算合并后的覆盖列表。
        /// </summary>
        /// <param name="existing">体积当前的覆盖（可能是空的）。</param>
        /// <param name="liveDesired">线上内容包想写的覆盖；同名重复时后者胜。</param>
        /// <param name="weatherOwns">判断某个名字是否归天气桥；返回 true 时线上内容让位。可为 null。</param>
        /// <param name="into">接收结果的列表；会被清空。</param>
        /// <returns>结果是否与 <paramref name="existing"/> 不同（按名字与值比较，忽略顺序）。</returns>
        public static bool Merge(
            PCGParameterOverride[] existing,
            IReadOnlyList<PCGParameterOverride> liveDesired,
            Func<string, bool> weatherOwns,
            List<PCGParameterOverride> into)
        {
            if (into == null)
                throw new ArgumentNullException(nameof(into));

            into.Clear();

            var liveByName = new Dictionary<string, PCGParameterOverride>(StringComparer.Ordinal);
            var liveOrder = new List<string>();

            if (liveDesired != null)
            {
                for (int i = 0; i < liveDesired.Count; i++)
                {
                    var item = liveDesired[i];
                    string name = item.ParameterName;

                    if (string.IsNullOrEmpty(name))
                        continue;

                    if (!liveByName.ContainsKey(name))
                        liveOrder.Add(name);

                    liveByName[name] = item;
                }
            }

            // 天气桥拥有同名参数时，线上内容不参与该名字：既不改已有值，也不新写。
            var blocked = new HashSet<string>(StringComparer.Ordinal);

            if (weatherOwns != null)
            {
                for (int i = 0; i < liveOrder.Count; i++)
                {
                    string name = liveOrder[i];
                    if (weatherOwns(name))
                        blocked.Add(name);
                }
            }

            // 保留所有\"不是本轮线上内容要改\"的条目：场景文档、天气值以及别的来源都在这里。
            if (existing != null)
            {
                for (int i = 0; i < existing.Length; i++)
                {
                    var item = existing[i];
                    string name = item.ParameterName;

                    if (string.IsNullOrEmpty(name))
                        continue;

                    if (liveByName.ContainsKey(name) && !blocked.Contains(name))
                        continue;

                    into.Add(item);
                }
            }

            for (int i = 0; i < liveOrder.Count; i++)
            {
                string name = liveOrder[i];

                if (blocked.Contains(name))
                    continue;

                into.Add(liveByName[name]);
            }

            return !SameByName(existing, into);
        }

        /// <summary>
        /// 把场景文档（作者）的参数并入体积现有的覆盖：作者只改自己上一次写过的名字，
        /// 其余名字（线上内容包、天气桥、手改）原样保留。
        /// </summary>
        /// <remarks>
        /// 与 <see cref="Merge"/> 的区别是"谁拥有这个名字"的知识来源：线上内容包知道
        /// 自己这一版要写谁（<paramref name="liveDesired"/>），而场景文档不带这份清单，
        /// 只能记住自己上次写了什么。没有这份记忆，整份文档重放就无法区分
        /// "作者改了自己的参数"（应该覆盖）与"别人的值刚好同名"（应该让位）。
        /// </remarks>
        /// <param name="existing">体积当前的覆盖（可能是空的）。</param>
        /// <param name="authored">场景文档这一次声明要写的覆盖；同名重复时后者胜。</param>
        /// <param name="previouslyAuthored">上一次由文档写进去的名字；只有这些名字允许被改或撤掉。</param>
        /// <param name="externallyOwned">别的写入者（天气桥）拥有这个名字时返回 true，作者让位。可为 null。</param>
        /// <param name="into">接收结果的列表；会被清空。</param>
        /// <param name="written">这一次归文档所有的名字；下次调用时作为 <paramref name="previouslyAuthored"/>。</param>
        /// <returns>结果是否与 <paramref name="existing"/> 不同（按名字与值比较，忽略顺序）。</returns>
        public static bool MergeAuthored(
            PCGParameterOverride[] existing,
            IReadOnlyList<PCGParameterOverride> authored,
            ICollection<string> previouslyAuthored,
            Func<string, bool> externallyOwned,
            List<PCGParameterOverride> into,
            List<string> written)
        {
            if (into == null)
                throw new ArgumentNullException(nameof(into));
            if (written == null)
                throw new ArgumentNullException(nameof(written));

            into.Clear();
            written.Clear();

            var desired = new Dictionary<string, PCGParameterOverride>(StringComparer.Ordinal);
            var order = new List<string>();

            if (authored != null)
            {
                for (int i = 0; i < authored.Count; i++)
                {
                    var item = authored[i];
                    string name = item.ParameterName;

                    if (string.IsNullOrEmpty(name))
                        continue;

                    if (!desired.ContainsKey(name))
                        order.Add(name);

                    desired[name] = item;
                }
            }

            var blocked = new HashSet<string>(StringComparer.Ordinal);

            if (externallyOwned != null)
            {
                for (int i = 0; i < order.Count; i++)
                    if (externallyOwned(order[i]))
                        blocked.Add(order[i]);
            }

            // 现有条目：外来值留下；文档上次写过、这次要改或撤掉的名字让路。
            var kept = new HashSet<string>(StringComparer.Ordinal);

            if (existing != null)
            {
                for (int i = 0; i < existing.Length; i++)
                {
                    var item = existing[i];
                    string name = item.ParameterName;

                    if (string.IsNullOrEmpty(name))
                        continue;

                    bool desiredNow = desired.ContainsKey(name);
                    bool wasAuthored = previouslyAuthored != null && previouslyAuthored.Contains(name);

                    if (wasAuthored && (!desiredNow || !blocked.Contains(name)))
                        continue;

                    into.Add(item);
                    kept.Add(name);

                    // 外来写入者暂时占着作者写过的槽位：值不覆盖，但归属仍留在文档这边，
                    // 等外部写入者撤走，文档的值还能落地。
                    if (desiredNow && blocked.Contains(name) && wasAuthored && !written.Contains(name))
                        written.Add(name);
                }
            }

            for (int i = 0; i < order.Count; i++)
            {
                string name = order[i];

                if (blocked.Contains(name) || kept.Contains(name))
                    continue;

                into.Add(desired[name]);
                written.Add(name);
            }

            return !SameByName(existing, into);
        }

        private static bool SameByName(
            PCGParameterOverride[] existing, List<PCGParameterOverride> merged)
        {
            int existingCount = 0;

            if (existing != null)
            {
                for (int i = 0; i < existing.Length; i++)
                    if (!string.IsNullOrEmpty(existing[i].ParameterName))
                        existingCount++;
            }

            if (existingCount != merged.Count)
                return false;

            var map = new Dictionary<string, PCGParameterOverride>(existingCount, StringComparer.Ordinal);

            if (existing != null)
            {
                for (int i = 0; i < existing.Length; i++)
                    if (!string.IsNullOrEmpty(existing[i].ParameterName))
                        map[existing[i].ParameterName] = existing[i];
            }

            for (int i = 0; i < merged.Count; i++)
            {
                var item = merged[i];

                if (!map.TryGetValue(item.ParameterName, out var old))
                    return false;

                if (old.ApplyMap != item.ApplyMap || !SameValue(old.Value, item.Value))
                    return false;
            }

            return true;
        }

        private static bool SameValue(PCGParameterValue a, PCGParameterValue b)
        {
            if (a.Number != b.Number)
                return false;

            if (a.Vector.X != b.Vector.X || a.Vector.Y != b.Vector.Y || a.Vector.Z != b.Vector.Z)
                return false;

            if (a.Color.R != b.Color.R || a.Color.G != b.Color.G ||
                a.Color.B != b.Color.B || a.Color.A != b.Color.A)
                return false;

            if (a.AssetId != b.AssetId)
                return false;

            return string.Equals(a.Text, b.Text, StringComparison.Ordinal);
        }
    }
}