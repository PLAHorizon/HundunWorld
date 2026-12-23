using System;
using System.Collections.Generic;

namespace HundunWorld.GAS.Core
{
    /// <summary>
    /// 轻量 GameplayTag：采用 UE 风格的点分层级语义（State.Sprinting 是 State 的子标签），
    /// 相等比较保持精确匹配，查询/容器匹配使用层级包含。
    /// </summary>
    [Serializable]
    public struct GameplayTag : IEquatable<GameplayTag>
    {
        public string Name;

        public static readonly GameplayTag None = new GameplayTag("");

        public GameplayTag(string name)
        {
            Name = name ?? "";
        }

        public bool IsValid => !string.IsNullOrEmpty(Name);

        /// <summary>父标签（去掉最后一段）；根标签返回 None。</summary>
        public GameplayTag Parent
        {
            get
            {
                if (string.IsNullOrEmpty(Name))
                    return None;
                int dot = Name.LastIndexOf('.');
                return dot > 0 ? new GameplayTag(Name.Substring(0, dot)) : None;
            }
        }

        /// <summary>该标签是否等于 <paramref name="parent"/> 或为其后代（State.Sprinting 匹配 State）。</summary>
        public bool IsChildOf(GameplayTag parent)
        {
            if (!parent.IsValid)
                return false;
            return MatchesName(Name ?? "", parent.Name);
        }

        /// <summary>本标签是否满足查询 <paramref name="query"/>（精确或为 query 的后代）。</summary>
        public bool Matches(GameplayTag query)
        {
            if (!query.IsValid)
                return true;
            return MatchesName(Name ?? "", query.Name);
        }

        /// <summary>字符串快速层级匹配：owned == query 或 owned 以 query + "." 开头。</summary>
        public static bool MatchesName(string owned, string query)
        {
            if (string.IsNullOrEmpty(query))
                return true;
            if (string.IsNullOrEmpty(owned))
                return false;
            if (string.Equals(owned, query, StringComparison.Ordinal))
                return true;
            return owned.Length > query.Length
                && owned.StartsWith(query, StringComparison.Ordinal)
                && owned[query.Length] == '.';
        }

        public static GameplayTag FromName(string name) => new GameplayTag(name);

        public bool Equals(GameplayTag other)
            => string.Equals(Name ?? "", other.Name ?? "", StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is GameplayTag other && Equals(other);

        public override int GetHashCode() => (Name ?? "").GetHashCode();

        public override string ToString() => Name ?? "";

        public static bool operator ==(GameplayTag a, GameplayTag b) => a.Equals(b);
        public static bool operator !=(GameplayTag a, GameplayTag b) => !a.Equals(b);
        public static implicit operator GameplayTag(string name) => new GameplayTag(name);
    }

    /// <summary>标签容器：能力配置/激活条件/授予标签都使用它。</summary>
    [Serializable]
    public sealed class GameplayTagContainer
    {
        private readonly List<GameplayTag> _tags = new List<GameplayTag>();

        public GameplayTagContainer()
        {
        }

        public GameplayTagContainer(IEnumerable<string> names)
        {
            if (names == null)
                return;
            foreach (var name in names)
                Add(GameplayTag.FromName(name));
        }

        public int Count => _tags.Count;
        public IReadOnlyList<GameplayTag> Tags => _tags;

        public void Add(GameplayTag tag)
        {
            if (tag.IsValid && !_tags.Contains(tag))
                _tags.Add(tag);
        }

        public bool Remove(GameplayTag tag) => _tags.Remove(tag);

        /// <summary>层级匹配：既有标签精确等于 query，或为 query 的后代标签时返回 true。</summary>
        public bool Has(GameplayTag tag)
        {
            if (!tag.IsValid)
                return true;
            for (int i = 0; i < _tags.Count; i++)
            {
                if (_tags[i].Matches(tag))
                    return true;
            }
            return false;
        }

        /// <summary>精确匹配（不展开父子层级），用于需要区分 State.Sprint 与 State.Sprint.Hold 的场合。</summary>
        public bool HasExact(GameplayTag tag)
        {
            if (!tag.IsValid)
                return true;
            for (int i = 0; i < _tags.Count; i++)
            {
                if (_tags[i] == tag)
                    return true;
            }
            return false;
        }

        /// <summary>返回容器中所有满足 query 的标签（含子标签）。</summary>
        public List<GameplayTag> GetMatchingChildTags(GameplayTag query, bool includeParent = true)
        {
            var result = new List<GameplayTag>();
            for (int i = 0; i < _tags.Count; i++)
            {
                var t = _tags[i];
                if (!t.Matches(query))
                    continue;
                if (!includeParent && t == query)
                    continue;
                result.Add(t);
            }
            return result;
        }

        public bool HasAny(GameplayTagContainer other)
        {
            if (other == null || other.Count == 0)
                return false;
            for (int i = 0; i < other._tags.Count; i++)
            {
                if (Has(other._tags[i]))
                    return true;
            }
            return false;
        }

        public bool HasAll(GameplayTagContainer other)
        {
            if (other == null)
                return true;
            for (int i = 0; i < other._tags.Count; i++)
            {
                if (!Has(other._tags[i]))
                    return false;
            }
            return true;
        }

        public void Clear() => _tags.Clear();

        public List<string> ToNames()
        {
            var names = new List<string>(_tags.Count);
            for (int i = 0; i < _tags.Count; i++)
                names.Add(_tags[i].Name);
            return names;
        }
    }
}
