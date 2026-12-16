using MetaHuman;
using System;
using System.Collections.Generic;

namespace HundunWorld.Game.UI.Ink.Pages.CharacterCreation
{
    /// <summary>
    /// 创角三级目录的 C# 侧入口。
    /// <para>
    /// 规则**只有一份**：<c>Tools/SculptCatalog/cc-sculpt-catalog.json</c>。
    /// 本类只做匹配与命名，数据全部来自生成物 <see cref="CcSculptCatalogData"/>
    /// （由 <c>Tools/MetaHumanSculptCatalogAudit.py</c> 写出）。改目录请改 JSON，不要在这里加表。
    /// </para>
    /// <para>
    /// 这里刻意不用 System.Text.RegularExpressions：Flax 游戏工程的引用集里没有这个程序集，
    /// 用了就编译不过（CS1069，2026-12-12 实编报错）。解析用字串前缀与切分。
    /// </para>
    /// </summary>
    public static class CcSculptCatalog
    {
        private const string FacePrefix = "face.";
        private const string FaceZonePrefix = "face.zone.";

        private static readonly Dictionary<string, string> ZoneNames =
            ToMap(CcSculptCatalogData.ZoneKeys, CcSculptCatalogData.ZoneNames);
        private static readonly Dictionary<string, string> AxisNames =
            ToMap(CcSculptCatalogData.AxisKeys, CcSculptCatalogData.AxisNames);
        private static readonly Dictionary<string, string> SideNames =
            ToMap(CcSculptCatalogData.SideKeys, CcSculptCatalogData.SideNames);

        private static readonly CcCatalogPart[] NoParts = new CcCatalogPart[0];
        private static readonly string[] PrimaryNamesCache = BuildPrimaryNames();

        private static string[] _excludePrefixes;

        /// <summary>匹配顺序：精确 id → zone → Kind。反了会让 Kind=Makeup 的第一项吞掉唇妆/腮红。</summary>
        private enum MatchMode
        {
            Id,
            Zone,
            Kind,
        }

        private static Dictionary<string, string> ToMap(string[] keys, string[] values)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(keys.Length, StringComparer.Ordinal);
            for (int i = 0; i < keys.Length; i++)
            {
                map[keys[i]] = values[i];
            }

            return map;
        }

        private static string[] BuildPrimaryNames()
        {
            CcCatalogPrimary[] primaries = CcSculptCatalogData.Primaries;
            string[] names = new string[primaries.Length];
            for (int i = 0; i < primaries.Length; i++)
            {
                names[i] = primaries[i].Name;
            }

            return names;
        }

        /// <summary>一级分类名（顺序即界面顺序）。</summary>
        public static string[] PrimaryNames { get { return PrimaryNamesCache; } }

        public static int PrimaryCount { get { return CcSculptCatalogData.Primaries.Length; } }

        public static CcCatalogPart[] PartsOf(int primary)
        {
            CcCatalogPrimary[] primaries = CcSculptCatalogData.Primaries;
            return primary < 0 || primary >= primaries.Length ? NoParts : primaries[primary].Parts;
        }

        /// <summary>取 zone 记号（<c>face.zone.eyelid_upper.l.tx</c> → <c>eyelid_upper</c>）。</summary>
        public static string ZoneOf(string paramId)
        {
            if (string.IsNullOrEmpty(paramId))
            {
                return string.Empty;
            }

            string rest = paramId;
            if (rest.StartsWith(FaceZonePrefix, StringComparison.Ordinal))
            {
                rest = rest.Substring(FaceZonePrefix.Length);
            }
            else if (rest.StartsWith(FacePrefix, StringComparison.Ordinal))
            {
                rest = rest.Substring(FacePrefix.Length);
            }

            int dot = rest.IndexOf('.');
            return dot > 0 ? rest.Substring(0, dot) : rest;
        }

        /// <summary>
        /// 从 id 推中文名：「zone 中文·宽/高/前后（左/右）」。推不出返回空。
        /// 模板里 441 条 advanced 参数没有中文显示名，界面上不能直接印英文原始名。
        /// </summary>
        public static string SuggestName(string paramId)
        {
            // 只认 face.<zone>.<side>.<axis> 与 face.zone.<zone>.<side>.<axis>。
            if (string.IsNullOrEmpty(paramId) || !paramId.StartsWith(FacePrefix, StringComparison.Ordinal))
            {
                return string.Empty;
            }

            string rest = paramId.Substring(FacePrefix.Length);
            if (rest.StartsWith("zone.", StringComparison.Ordinal))
            {
                rest = rest.Substring("zone.".Length);
            }

            string[] parts = rest.Split('.');
            if (parts.Length != 3)
            {
                return string.Empty;
            }

            string axis = parts[2];
            if (axis != "tx" && axis != "ty" && axis != "tz")
            {
                return string.Empty;
            }

            string zone;
            if (!ZoneNames.TryGetValue(parts[0], out zone))
            {
                return string.Empty;
            }

            string name = zone + "·" + AxisNames[axis];
            string side = parts[1];
            return side == "c" ? name : name + "（" + SideNames[side] + "）";
        }

        /// <summary>滑杆标题：有中文显示名用显示名，否则用自动名，最后退回原始名。</summary>
        public static string CaptionOf(MetaHumanParameter param)
        {
            if (param == null)
            {
                return string.Empty;
            }

            string display = param.DisplayName;
            if (!string.IsNullOrEmpty(display) && HasCjk(display))
            {
                return display;
            }

            string guess = SuggestName(param.Id);
            if (!string.IsNullOrEmpty(guess))
            {
                return guess;
            }

            return string.IsNullOrEmpty(display) ? param.Id : display;
        }

        /// <summary>是否属于「有意不进创角」的通道（表情通道等，见 JSON 的 exclude）。</summary>
        public static bool IsExcluded(string paramId)
        {
            if (string.IsNullOrEmpty(paramId))
            {
                return false;
            }

            if (_excludePrefixes == null)
            {
                CcCatalogExclude[] rules = CcSculptCatalogData.Exclude;
                string[] prefixes = new string[rules.Length];
                for (int i = 0; i < rules.Length; i++)
                {
                    prefixes[i] = rules[i].Prefix;
                }

                _excludePrefixes = prefixes;
            }

            for (int i = 0; i < _excludePrefixes.Length; i++)
            {
                if (paramId.StartsWith(_excludePrefixes[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>把一个模板参数定位到三级目录；定位不到返回 false（审计口径要求 0 条）。</summary>
        public static bool TryLocate(MetaHumanParameter param, out int primary, out int part, out int item)
        {
            primary = -1;
            part = -1;
            item = -1;

            if (param == null || string.IsNullOrEmpty(param.Id) || IsExcluded(param.Id))
            {
                return false;
            }

            string zone = ZoneOf(param.Id);
            string kind = param.Kind.ToString();

            return TryMatch(param, zone, kind, MatchMode.Id, out primary, out part, out item)
                   || TryMatch(param, zone, kind, MatchMode.Zone, out primary, out part, out item)
                   || TryMatch(param, zone, kind, MatchMode.Kind, out primary, out part, out item);
        }

        private static bool TryMatch(MetaHumanParameter param, string zone, string kind, MatchMode mode,
                                     out int primary, out int part, out int item)
        {
            CcCatalogPrimary[] primaries = CcSculptCatalogData.Primaries;
            for (int a = 0; a < primaries.Length; a++)
            {
                CcCatalogPart[] parts = primaries[a].Parts;
                for (int b = 0; b < parts.Length; b++)
                {
                    CcCatalogItem[] items = parts[b].Items;
                    for (int c = 0; c < items.Length; c++)
                    {
                        if (Matches(items[c], param, zone, kind, mode))
                        {
                            primary = a;
                            part = b;
                            item = c;
                            return true;
                        }
                    }
                }
            }

            primary = -1;
            part = -1;
            item = -1;
            return false;
        }

        private static bool Matches(CcCatalogItem item, MetaHumanParameter param, string zone, string kind, MatchMode mode)
        {
            switch (mode)
            {
                case MatchMode.Id:
                    return item.Ids != null && Array.IndexOf(item.Ids, param.Id) >= 0;
                case MatchMode.Zone:
                    return item.Zones != null && item.Zones.Length > 0 && Array.IndexOf(item.Zones, zone) >= 0;
                default:
                    // Kind 只吃没有 zone 的项，否则同 Kind 的第一项会把别人的参数全吞掉。
                    return item.Kinds != null && item.Kinds.Length > 0
                           && (item.Zones == null || item.Zones.Length == 0)
                           && Array.IndexOf(item.Kinds, kind) >= 0;
            }
        }

        /// <summary>把一套模板的参数按三级目录装好。界面只读这个索引，不自己再分一次。</summary>
        public static CcSculptIndex Build(MetaHumanTemplate template)
        {
            CcSculptIndex index = new CcSculptIndex();
            if (template == null)
            {
                return index;
            }

            foreach (MetaHumanParameter param in template.All())
            {
                if (IsExcluded(param.Id))
                {
                    index.ExcludedCount++;
                    continue;
                }

                int a, b, c;
                if (TryLocate(param, out a, out b, out c))
                {
                    index.Add(a, b, c, param);
                    continue;
                }

                // 目录没点到、但前缀属于某个一级的：落进该一级的「进阶」兜底桶。
                // 兜底桶必须是**可数的**（FallbackCount），否则参数被吞掉也看不出来。
                int fallbackPrimary;
                if (TryFallbackPrimary(param.Id, out fallbackPrimary))
                {
                    index.AddFallback(fallbackPrimary, param);
                }
                else
                {
                    index.Unplaced.Add(param);
                }
            }

            return index;
        }

        /// <summary>按 <see cref="CcSculptCatalogData.FallbackPrefixes"/> 把参数归到某个一级（兜底桶）。</summary>
        public static bool TryFallbackPrimary(string paramId, out int primary)
        {
            primary = -1;
            if (string.IsNullOrEmpty(paramId))
            {
                return false;
            }

            CcCatalogPrefix[] prefixes = CcSculptCatalogData.FallbackPrefixes;
            for (int i = 0; i < prefixes.Length; i++)
            {
                if (!paramId.StartsWith(prefixes[i].Prefix, StringComparison.Ordinal))
                {
                    continue;
                }

                string[] names = PrimaryNamesCache;
                for (int a = 0; a < names.Length; a++)
                {
                    if (string.Equals(names[a], prefixes[i].Primary, StringComparison.Ordinal))
                    {
                        primary = a;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool HasCjk(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch >= '\u4e00' && ch <= '\u9fff')
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>三级目录的参数索引：<c>[一级][二级][三级]</c>。</summary>
    public sealed class CcSculptIndex
    {
        private readonly List<MetaHumanParameter>[][][] _slots;
        private readonly List<MetaHumanParameter>[] _fallback;

        public int ExcludedCount;

        /// <summary>没归到任何部位的参数（审计要求 0 条；非空时界面会在最后补一节）。</summary>
        public readonly List<MetaHumanParameter> Unplaced = new List<MetaHumanParameter>();

        /// <summary>落进各一级「进阶」兜底桶的条数（目标值是 0；非 0 说明目录漏了口径）。</summary>
        public int FallbackCount
        {
            get
            {
                int total = 0;
                for (int i = 0; i < _fallback.Length; i++)
                {
                    total += _fallback[i].Count;
                }

                return total;
            }
        }

        public CcSculptIndex()
        {
            CcCatalogPrimary[] primaries = CcSculptCatalogData.Primaries;
            _slots = new List<MetaHumanParameter>[primaries.Length][][];
            _fallback = new List<MetaHumanParameter>[primaries.Length];
            for (int a = 0; a < primaries.Length; a++)
            {
                _fallback[a] = new List<MetaHumanParameter>();
            }

            for (int a = 0; a < primaries.Length; a++)
            {
                CcCatalogPart[] parts = primaries[a].Parts;
                _slots[a] = new List<MetaHumanParameter>[parts.Length][];
                for (int b = 0; b < parts.Length; b++)
                {
                    CcCatalogItem[] items = parts[b].Items;
                    _slots[a][b] = new List<MetaHumanParameter>[items.Length];
                    for (int c = 0; c < items.Length; c++)
                    {
                        _slots[a][b][c] = new List<MetaHumanParameter>();
                    }
                }
            }
        }

        public void Add(int primary, int part, int item, MetaHumanParameter param)
        {
            _slots[primary][part][item].Add(param);
        }

        /// <summary>落进某个一级的「进阶」兜底桶。</summary>
        public void AddFallback(int primary, MetaHumanParameter param)
        {
            if (primary < 0 || primary >= _fallback.Length)
            {
                return;
            }

            _fallback[primary].Add(param);
        }

        /// <summary>取某个一级的兜底参数（界面把它摆在「进阶（兜底）」组里，不让参数消失）。</summary>
        public List<MetaHumanParameter> FallbackOf(int primary)
        {
            if (primary < 0 || primary >= _fallback.Length)
            {
                return new List<MetaHumanParameter>();
            }

            return _fallback[primary];
        }

        /// <summary>取某一项的滑杆参数；越界返回空表（界面不摆空网格）。</summary>
        public List<MetaHumanParameter> At(int primary, int part, int item)
        {
            if (primary < 0 || primary >= _slots.Length
                || part < 0 || part >= _slots[primary].Length
                || item < 0 || item >= _slots[primary][part].Length)
            {
                return new List<MetaHumanParameter>();
            }

            return _slots[primary][part][item];
        }
    }
}
