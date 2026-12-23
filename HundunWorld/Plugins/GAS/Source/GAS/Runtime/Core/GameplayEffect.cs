using System;
using System.Collections.Generic;

namespace HundunWorld.GAS.Core
{
    /// <summary>
    /// 属性与轻量 GameplayEffect 聚合器（不依赖 Flax 引擎，可离线单测）：
    /// - 属性保存 Base 值、上限与聚合后的当前值；
    /// - Instant 效果直接改写 Base，Timed/Infinite 效果持续聚合 modifiers（add / multiply / override）；
    /// - 带 period 的效果按周期对 Base 施加 periodic 修饰（DoT/HoT）；
    /// - 持续效果附带 tag，供标签门禁/再生抑制读取。
    /// </summary>
    public sealed class GaspAttributeSet
    {
        private sealed class ActiveEffect
        {
            public GameplayEffectDefinition Def;
            public float ExpiresAt;
            public float NextPeriodAt;
        }

        private readonly Dictionary<string, AttributeDefinition> _defs = new Dictionary<string, AttributeDefinition>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _base = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _values = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _max = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        private readonly List<ActiveEffect> _active = new List<ActiveEffect>();

        public GaspAttributeSet()
        {
        }

        public GaspAttributeSet(IEnumerable<AttributeDefinition> definitions)
        {
            Reset(definitions);
        }

        public int AttributeCount => _values.Count;
        public int ActiveEffectCount => _active.Count;

        public void Reset(IEnumerable<AttributeDefinition> definitions)
        {
            _defs.Clear();
            _base.Clear();
            _values.Clear();
            _max.Clear();
            _active.Clear();
            if (definitions == null)
                return;
            foreach (var def in definitions)
            {
                if (def == null || string.IsNullOrEmpty(def.name))
                    continue;
                float max = def.maxValue > 0f ? def.maxValue : def.defaultValue;
                _defs[def.name] = def;
                _base[def.name] = def.defaultValue;
                _max[def.name] = max;
                _values[def.name] = ClampValue(def.defaultValue, max);
            }
        }

        public bool HasAttribute(string name)
            => !string.IsNullOrEmpty(name) && _values.ContainsKey(name);

        public AttributeDefinition GetDefinition(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            _defs.TryGetValue(name, out var def);
            return def;
        }

        public float GetValue(string name)
        {
            if (string.IsNullOrEmpty(name))
                return 0f;
            return _values.TryGetValue(name, out float value) ? value : 0f;
        }

        public float GetBaseValue(string name)
        {
            if (string.IsNullOrEmpty(name))
                return 0f;
            return _base.TryGetValue(name, out float value) ? value : 0f;
        }

        public float GetMaxValue(string name)
        {
            if (string.IsNullOrEmpty(name))
                return 0f;
            return _max.TryGetValue(name, out float value) ? value : 0f;
        }

        /// <summary>设置 Base 值（可同时覆盖上限）；聚合值由当前持续效果重算。</summary>
        public float SetBaseValue(string name, float value, float maxOverride = 0f)
        {
            if (string.IsNullOrEmpty(name))
                return 0f;
            if (maxOverride > 0f)
                _max[name] = maxOverride;
            float max = GetMaxValue(name);
            value = ClampValue(value, max);
            _base[name] = value;
            Recompute(name);
            return GetValue(name);
        }

        public float SetValue(string name, float value) => SetBaseValue(name, value);

        public float ApplyDelta(string name, float delta)
        {
            if (string.IsNullOrEmpty(name) || Math.Abs(delta) <= 1e-7f)
                return GetValue(name);
            float max = GetMaxValue(name);
            float next = ClampValue(GetBaseValue(name) + delta, max);
            _base[name] = next;
            Recompute(name);
            return GetValue(name);
        }

        // ───────────────────────── GameplayEffect ─────────────────────────

        public bool ApplyEffect(GameplayEffectDefinition def, float now, out bool applied)
        {
            applied = false;
            if (def == null || string.IsNullOrEmpty(def.name))
                return false;

            // duration == 0：Instant 效果，直接修改 Base。
            if (def.duration == 0f)
            {
                var touched = new List<string>();
                if (def.modifiers != null)
                {
                    for (int i = 0; i < def.modifiers.Length; i++)
                        ApplyToBase(def.modifiers[i], touched);
                }
                RecomputeAll(touched);
                applied = true;
                return true;
            }

            // Timed (>0) 或 Infinite (<0)：注册持续效果；同名效果刷新持续时间。
            ActiveEffect existing = null;
            for (int i = 0; i < _active.Count; i++)
            {
                if (string.Equals(_active[i].Def.name, def.name, StringComparison.OrdinalIgnoreCase))
                {
                    existing = _active[i];
                    break;
                }
            }
            if (existing != null)
            {
                existing.Def = def;
                existing.ExpiresAt = def.duration > 0f ? now + def.duration : float.PositiveInfinity;
                existing.NextPeriodAt = def.period > 0f ? now + def.period : float.PositiveInfinity;
            }
            else
            {
                _active.Add(new ActiveEffect
                {
                    Def = def,
                    ExpiresAt = def.duration > 0f ? now + def.duration : float.PositiveInfinity,
                    NextPeriodAt = def.period > 0f ? now + def.period : float.PositiveInfinity,
                });
            }
            RecomputeAll(CollectAttributes(def));
            applied = true;
            return true;
        }

        public bool ApplyEffect(GameplayEffectDefinition def, float now) => ApplyEffect(def, now, out _);

        public bool RemoveEffect(string name, float now)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            for (int i = 0; i < _active.Count; i++)
            {
                if (!string.Equals(_active[i].Def.name, name, StringComparison.OrdinalIgnoreCase))
                    continue;
                var def = _active[i].Def;
                _active.RemoveAt(i);
                RecomputeAll(CollectAttributes(def));
                return true;
            }
            return false;
        }

        public void ClearActiveEffects()
        {
            if (_active.Count == 0)
                return;
            var touched = new List<string>();
            for (int i = 0; i < _active.Count; i++)
                AppendAttributes(_active[i].Def, touched);
            _active.Clear();
            RecomputeAll(touched);
        }

        public bool HasActiveEffect(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            for (int i = 0; i < _active.Count; i++)
            {
                if (string.Equals(_active[i].Def.name, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public float GetEffectRemaining(string name, float now)
        {
            if (string.IsNullOrEmpty(name))
                return 0f;
            for (int i = 0; i < _active.Count; i++)
            {
                var e = _active[i];
                if (!string.Equals(e.Def.name, name, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (float.IsPositiveInfinity(e.ExpiresAt))
                    return float.PositiveInfinity;
                return Math.Max(0f, e.ExpiresAt - now);
            }
            return 0f;
        }

        /// <summary>持续效果附带的 tag（层级匹配）：State.Debuff.Slow 满足 State.Debuff / State 查询。</summary>
        public bool HasActiveEffectTag(GameplayTag query)
        {
            if (!query.IsValid)
                return _active.Count > 0;
            for (int i = 0; i < _active.Count; i++)
            {
                string owned = _active[i].Def.tag;
                if (!string.IsNullOrEmpty(owned) && GameplayTag.MatchesName(owned, query.Name))
                    return true;
            }
            return false;
        }

        public bool HasActiveEffectTag(string tag) => HasActiveEffectTag(GameplayTag.FromName(tag));

        public void CollectEffectTags(List<string> into)
        {
            if (into == null)
                return;
            for (int i = 0; i < _active.Count; i++)
            {
                string tag = _active[i].Def.tag;
                if (!string.IsNullOrEmpty(tag) && !into.Contains(tag))
                    into.Add(tag);
            }
        }

        public List<string> GetActiveEffectNames()
        {
            var result = new List<string>(_active.Count);
            for (int i = 0; i < _active.Count; i++)
                result.Add(_active[i].Def.name);
            return result;
        }

        /// <summary>推进持续效果：触发到期周期修饰并移除过期效果。</summary>
        public void Tick(float now, float dt)
        {
            if (_active.Count == 0)
                return;
            var touched = new List<string>();
            bool changed = false;
            for (int i = _active.Count - 1; i >= 0; i--)
            {
                var e = _active[i];
                var def = e.Def;
                if (def.period > 0f && e.NextPeriodAt <= now)
                {
                    // 防止一次长 dt 造成无界循环。
                    int guard = 0;
                    while (e.NextPeriodAt <= now && e.NextPeriodAt <= e.ExpiresAt && guard++ < 64)
                    {
                        var mods = def.modifiers;
                        if (mods != null)
                        {
                            for (int m = 0; m < mods.Length; m++)
                            {
                                var mod = mods[m];
                                if (mod != null && mod.periodic)
                                {
                                    ApplyModifierToBase(mod, touched);
                                    changed = true;
                                }
                            }
                        }
                        e.NextPeriodAt += Math.Max(0.01f, def.period);
                    }
                }
                if (now >= e.ExpiresAt)
                {
                    _active.RemoveAt(i);
                    AppendAttributes(def, touched);
                    changed = true;
                }
            }
            if (changed)
                RecomputeAll(touched);
        }

        // ───────────────────────── 内部聚合 ─────────────────────────

        private static float ClampValue(float value, float max)
        {
            if (max > 0f)
            {
                if (value > max) value = max;
            }
            return value < 0f ? 0f : value;
        }

        private bool IsContinuous(GameplayEffectDefinition def, GameplayEffectModifierDefinition mod)
            => mod != null && !(def.period > 0f && mod.periodic);

        private void Recompute(string name)
        {
            if (string.IsNullOrEmpty(name) || !_base.ContainsKey(name))
                return;
            float value = _base[name];
            int activeCount = _active.Count;
            for (int a = 0; a < activeCount; a++)
            {
                var e = _active[a];
                var def = e.Def;
                if (def?.modifiers == null)
                    continue;
                for (int m = 0; m < def.modifiers.Length; m++)
                {
                    var mod = def.modifiers[m];
                    if (!IsContinuous(def, mod))
                        continue;
                    if (!string.Equals(mod.attribute, name, StringComparison.OrdinalIgnoreCase))
                        continue;
                    value = ApplyOperation(value, mod);
                }
            }
            _values[name] = ClampValue(value, GetMaxValue(name));
        }

        private static float ApplyOperation(float current, GameplayEffectModifierDefinition mod)
        {
            switch ((mod.operation ?? "add").Trim().ToLowerInvariant())
            {
                case "multiply":
                case "mul":
                    return current * mod.magnitude;
                case "override":
                case "set":
                    return mod.magnitude;
                default:
                    return current + mod.magnitude;
            }
        }

        private void ApplyModifierToBase(GameplayEffectModifierDefinition mod, List<string> touched)
        {
            if (mod == null || string.IsNullOrEmpty(mod.attribute))
                return;
            float current = GetBaseValue(mod.attribute);
            _base[mod.attribute] = ClampValue(ApplyOperation(current, mod), GetMaxValue(mod.attribute));
            if (!touched.Contains(mod.attribute))
                touched.Add(mod.attribute);
        }

        private void ApplyToBase(GameplayEffectModifierDefinition mod, List<string> touched)
            => ApplyModifierToBase(mod, touched);

        private void RecomputeAll(List<string> names)
        {
            if (names == null)
                return;
            for (int i = 0; i < names.Count; i++)
                Recompute(names[i]);
        }

        private static List<string> CollectAttributes(GameplayEffectDefinition def)
        {
            var list = new List<string>();
            AppendAttributes(def, list);
            return list;
        }

        private static void AppendAttributes(GameplayEffectDefinition def, List<string> into)
        {
            if (def?.modifiers == null || into == null)
                return;
            for (int i = 0; i < def.modifiers.Length; i++)
            {
                var mod = def.modifiers[i];
                if (mod != null && !string.IsNullOrEmpty(mod.attribute) && !into.Contains(mod.attribute))
                    into.Add(mod.attribute);
            }
        }
    }
}
