using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using Horizon.Game.GAS.Contracts;
using HundunWorld.GAS.Abilities;
using HundunWorld.GAS.Gasp;

namespace HundunWorld.GAS.Core
{
    /// <summary>
    /// GAS 纯运行时状态与规则（不依赖 Flax Script 生命周期）：
    /// 负责属性聚合、GameplayEffect、能力授予/激活/结束、标签层级、冷却与成本、
    /// 输入映射到能力的派发，以及汇总 GaspMotionIntent。
    /// 组件 GASAbilitySystemComponent 仅作为引擎适配层（Tick/输入轮询/Actor 查找）。
    /// 该层可脱离 Flax 原生运行时做离线确定性验证。
    /// </summary>
    public sealed class GASAbilityRuntime
    {
        private readonly Dictionary<string, AttributeDefinition> _attributeDefs = new Dictionary<string, AttributeDefinition>(StringComparer.OrdinalIgnoreCase);
        private readonly GaspAttributeSet _attributeSet = new GaspAttributeSet();
        private readonly Dictionary<string, float> _cooldownExpiry = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly HashSet<string> _looseTags = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<GameplayAbilitySpec> _specs = new List<GameplayAbilitySpec>();

        private GASRuntimeConfig _config;
        private int _nextHandleId;

        /// <summary>可选宿主组件：传给能力用于上下文/命令访问；离线测试可为 null。</summary>
        public GASAbilitySystemComponent Owner;
        /// <summary>时间源；为空时使用 Flax 的 Time.GameTime。</summary>
        public Func<float> Clock;
        /// <summary>可选警告日志回调（组件层接到 Debug.LogWarning）。</summary>
        public Action<string> WarningLog;
        /// <summary>能力进/退时通知 GASP 运动层（组件层接到 GaspAnimator.NotifyGasAbilityTransition）。</summary>
        public Action<GameplayAbility, bool> MotionTransition;

        public GASRuntimeConfig Config => _config;
        public bool IsInitialized { get; private set; }
        public int GrantedAbilityCount => _specs.Count;
        public int ActiveGameplayEffectCount => _attributeSet.ActiveEffectCount;
        public int AttributeCount => _attributeSet.AttributeCount;

        private float Now => Clock != null ? Clock() : Time.GameTime;

        private void Warn(string message)
        {
            WarningLog?.Invoke(message);
        }

        /// <summary>载入属性定义并重置属性集；若宿主已有体力值/上限则继承（主工程 PlayerController 基准）。</summary>
        public void Initialize(GASRuntimeConfig config, IGaspCharacterContext context)
        {
            _config = config;
            _attributeDefs.Clear();
            _attributeSet.Reset(config?.Attributes);
            if (config != null)
            {
                foreach (var def in config.Attributes)
                {
                    if (def == null || string.IsNullOrEmpty(def.name))
                        continue;
                    _attributeDefs[def.name] = def;
                }
            }
            if (context != null && _attributeSet.HasAttribute("Stamina"))
            {
                float max = context.MaxStamina > 0f ? context.MaxStamina : _attributeSet.GetMaxValue("Stamina");
                _attributeSet.SetBaseValue("Stamina", Mathf.Clamp(context.CurrentStamina, 0f, max), max);
            }
            IsInitialized = true;
        }

        public void ResetInitialized() => IsInitialized = false;

        /// <summary>按配置优先级授予全部能力（可激活即激活）。</summary>
        public void GrantConfiguredAbilities()
        {
            _specs.Clear();
            _nextHandleId = 0;
            if (_config == null)
                return;
            var defs = _config.Abilities.OrderByDescending(d => d?.priority ?? 0).ToList();
            foreach (var def in defs)
                GrantAbilityInternal(def, def?.level > 0 ? def.level : 1, def?.activateOnGranted ?? false);
        }

        // ───────────────────────── 能力授予/生命周期 ─────────────────────────

        /// <summary>按数据定义授予能力（运行时动态发放），返回句柄；失败返回无效句柄。</summary>
        public GameplayAbilitySpecHandle GrantAbility(AbilityDefinition def, int level = 1, bool activate = false)
            => GrantAbilityInternal(def, level, activate)?.Handle ?? default;

        /// <summary>按名称从 Content/GAS/Abilities 配置中查找并授予能力。</summary>
        public GameplayAbilitySpecHandle GrantAbility(string abilityName, int level = 1, bool activate = false)
        {
            var def = _config?.FindAbility(abilityName);
            return GrantAbilityInternal(def, level, activate)?.Handle ?? default;
        }

        private GameplayAbilitySpec GrantAbilityInternal(AbilityDefinition def, int level, bool activate)
        {
            if (def == null)
                return null;
            var ability = GaspAbilityFactory.Create(Owner, def);
            if (ability == null)
                return null;
            level = Math.Max(1, level);
            ability.Level = level;
            var spec = new GameplayAbilitySpec
            {
                Handle = new GameplayAbilitySpecHandle(++_nextHandleId),
                Ability = ability,
                Level = level,
            };
            ability.Bind(Owner, spec.Handle);
            _specs.Add(spec);
            try
            {
                ability.OnAbilityAdded();
            }
            catch (Exception ex)
            {
                Warn($"[GAS] 能力授予回调异常: {ex.Message}");
            }
            if (activate)
                TryActivateAbility(spec.Handle);
            return spec;
        }

        private GameplayAbilitySpec FindSpec(GameplayAbilitySpecHandle handle)
        {
            for (int i = 0; i < _specs.Count; i++)
            {
                if (_specs[i].Handle == handle)
                    return _specs[i];
            }
            return null;
        }

        /// <summary>动态移除能力（激活中的会先取消），触发 OnAbilityRemoved。</summary>
        public bool RemoveAbility(GameplayAbilitySpecHandle handle)
        {
            var spec = FindSpec(handle);
            if (spec == null)
                return false;
            if (spec.IsActive)
                EndAbility(handle, true);
            bool removed = _specs.Remove(spec);
            if (removed)
            {
                try { spec.Ability?.OnAbilityRemoved(); }
                catch (Exception ex) { Warn($"[GAS] 能力移除回调异常: {ex.Message}"); }
            }
            return removed;
        }

        /// <summary>按名称移除全部同名能力，返回移除数量。</summary>
        public int RevokeAbility(string abilityName)
        {
            if (string.IsNullOrEmpty(abilityName))
                return 0;
            var handles = new List<GameplayAbilitySpecHandle>();
            for (int i = 0; i < _specs.Count; i++)
            {
                if (_specs[i].Ability != null &&
                    string.Equals(_specs[i].Ability.AbilityName, abilityName, StringComparison.OrdinalIgnoreCase))
                    handles.Add(_specs[i].Handle);
            }
            int count = 0;
            for (int i = 0; i < handles.Count; i++)
            {
                if (RemoveAbility(handles[i]))
                    count++;
            }
            return count;
        }

        public bool SetAbilityLevel(GameplayAbilitySpecHandle handle, int level)
        {
            var spec = FindSpec(handle);
            if (spec?.Ability == null)
                return false;
            level = Math.Max(1, level);
            spec.Level = level;
            spec.Ability.Level = level;
            return true;
        }

        public int GetAbilityLevel(GameplayAbilitySpecHandle handle)
        {
            var spec = FindSpec(handle);
            return spec != null ? spec.Level : 0;
        }

        public GameplayAbility GetAbility(GameplayAbilitySpecHandle handle)
            => FindSpec(handle)?.Ability;

        public GameplayAbility GetAbilityByName(string abilityName)
        {
            if (string.IsNullOrEmpty(abilityName))
                return null;
            for (int i = 0; i < _specs.Count; i++)
            {
                var a = _specs[i].Ability;
                if (a != null && string.Equals(a.AbilityName, abilityName, StringComparison.OrdinalIgnoreCase))
                    return a;
            }
            return null;
        }

        public bool IsAbilityActive(GameplayAbilitySpecHandle handle)
        {
            var spec = FindSpec(handle);
            return spec != null && spec.IsActive;
        }

        public void Tick(float dt)
        {
            if (dt <= 0f)
                return;

            float now = Now;
            if (_cooldownExpiry.Count > 0)
            {
                List<string> expired = null;
                foreach (var pair in _cooldownExpiry)
                {
                    if (pair.Value <= now)
                    {
                        expired ??= new List<string>();
                        expired.Add(pair.Key);
                    }
                }
                if (expired != null)
                {
                    for (int i = 0; i < expired.Count; i++)
                        _cooldownExpiry.Remove(expired[i]);
                }
            }

            _attributeSet.Tick(now, dt);

            // 复制一份快照再 Tick，避免能力在 Tick 内 EndAbility 修改集合。
            var snapshot = _specs.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                var spec = snapshot[i];
                if (!spec.IsActive || spec.Ability == null)
                    continue;
                try
                {
                    spec.Ability.TickAbility(dt);
                }
                catch (Exception ex)
                {
                    Warn($"[GAS] 能力 Tick 异常 {spec.Ability.AbilityName}: {ex.Message}");
                }
            }

            TickAttributeRegen(dt);
        }

        private void TickAttributeRegen(float dt)
        {
            foreach (var pair in _attributeDefs)
            {
                var def = pair.Value;
                if (def == null || def.regenPerSecond <= 0f)
                    continue;
                if (HasAnyTagNames(def.suppressRegenTags))
                    continue;
                _attributeSet.ApplyDelta(def.name, def.regenPerSecond * dt);
            }
        }

        // ───────────────────────── 标签 ─────────────────────────

        public void SetLooseTag(GameplayTag tag, bool enabled)
        {
            if (!tag.IsValid)
                return;
            if (enabled)
                _looseTags.Add(tag.Name);
            else
                _looseTags.Remove(tag.Name);
        }

        public void SetLooseTag(string tag, bool enabled) => SetLooseTag(GameplayTag.FromName(tag), enabled);

        public bool HasMatchingGameplayTag(GameplayTag tag)
        {
            if (!tag.IsValid)
                return true;
            // 层级匹配：持有 State.Sprinting 时查询 State / State.Sprinting 都命中。
            foreach (string loose in _looseTags)
            {
                if (GameplayTag.MatchesName(loose, tag.Name))
                    return true;
            }
            if (_cooldownExpiry.Count > 0)
            {
                float now = Now;
                foreach (var pair in _cooldownExpiry)
                {
                    if (pair.Value > now && GameplayTag.MatchesName(pair.Key, tag.Name))
                        return true;
                }
            }
            if (_attributeSet.HasActiveEffectTag(tag))
                return true;
            for (int i = 0; i < _specs.Count; i++)
            {
                var spec = _specs[i];
                if (spec.IsActive && spec.Ability != null && spec.Ability.AbilityTags.Has(tag))
                    return true;
            }
            return false;
        }

        public bool HasMatchingGameplayTag(string tag) => HasMatchingGameplayTag(GameplayTag.FromName(tag));

        public bool HasAllTags(GameplayTagContainer required)
        {
            if (required == null)
                return true;
            for (int i = 0; i < required.Count; i++)
            {
                if (!HasMatchingGameplayTag(required.Tags[i]))
                    return false;
            }
            return true;
        }

        public bool HasAnyTag(GameplayTagContainer tags)
        {
            if (tags == null)
                return false;
            for (int i = 0; i < tags.Count; i++)
            {
                if (HasMatchingGameplayTag(tags.Tags[i]))
                    return true;
            }
            return false;
        }

        private bool HasAnyTagNames(string[] names)
        {
            if (names == null)
                return false;
            for (int i = 0; i < names.Length; i++)
            {
                if (!string.IsNullOrEmpty(names[i]) && HasMatchingGameplayTag(GameplayTag.FromName(names[i])))
                    return true;
            }
            return false;
        }

        public List<string> CollectTags()
        {
            var result = new List<string>(_looseTags);
            if (_cooldownExpiry.Count > 0)
            {
                float now = Now;
                foreach (var pair in _cooldownExpiry)
                {
                    if (pair.Value > now && !result.Contains(pair.Key))
                        result.Add(pair.Key);
                }
            }
            _attributeSet.CollectEffectTags(result);
            for (int i = 0; i < _specs.Count; i++)
            {
                var spec = _specs[i];
                if (!spec.IsActive || spec.Ability == null)
                    continue;
                foreach (var tag in spec.Ability.AbilityTags.Tags)
                {
                    if (tag.IsValid && !result.Contains(tag.Name))
                        result.Add(tag.Name);
                }
            }
            return result;
        }

        // ───────────────────────── 属性 ─────────────────────────

        public float GetAttribute(string name) => _attributeSet.GetValue(name);

        public float GetMaxAttribute(string name) => _attributeSet.GetMaxValue(name);

        public float GetBaseAttribute(string name) => _attributeSet.GetBaseValue(name);

        public float SetAttributeValue(string name, float value)
        {
            if (string.IsNullOrEmpty(name))
                return 0f;
            return _attributeSet.SetValue(name, value);
        }

        public float ApplyAttributeDelta(string name, float delta)
        {
            if (string.IsNullOrEmpty(name) || Mathf.Abs(delta) <= 1e-7f)
                return GetAttribute(name);
            return _attributeSet.ApplyDelta(name, delta);
        }

        // ───────────────────────── GameplayEffect ─────────────────────────

        public bool ApplyGameplayEffect(string effectName)
        {
            var def = _config?.FindEffect(effectName);
            return ApplyGameplayEffect(def);
        }

        public bool ApplyGameplayEffect(GameplayEffectDefinition def)
        {
            if (def == null)
                return false;
            bool ok = _attributeSet.ApplyEffect(def, Now, out bool applied);
            return ok && applied;
        }

        public bool RemoveGameplayEffect(string effectName)
            => _attributeSet.RemoveEffect(effectName, Now);

        public bool HasGameplayEffect(string effectName) => _attributeSet.HasActiveEffect(effectName);

        public float GetGameplayEffectRemaining(string effectName)
            => _attributeSet.GetEffectRemaining(effectName, Now);

        private void ApplyAbilityEffects(string[] effectNames)
        {
            if (effectNames == null || effectNames.Length == 0 || _config == null)
                return;
            for (int i = 0; i < effectNames.Length; i++)
            {
                string name = effectNames[i];
                if (string.IsNullOrEmpty(name))
                    continue;
                var def = _config.FindEffect(name);
                if (def == null)
                {
                    Warn($"[GAS] 未找到 GameplayEffect 定义: {name}");
                    continue;
                }
                ApplyGameplayEffect(def);
            }
        }

        private void RemoveAbilityEffects(string[] effectNames)
        {
            if (effectNames == null || effectNames.Length == 0)
                return;
            float now = Now;
            for (int i = 0; i < effectNames.Length; i++)
            {
                if (!string.IsNullOrEmpty(effectNames[i]))
                    _attributeSet.RemoveEffect(effectNames[i], now);
            }
        }

        // ───────────────────────── 输入派发 ─────────────────────────

        public bool IsAbilityInputHeld(GameplayAbilitySpecHandle handle)
        {
            var spec = FindSpec(handle);
            return spec != null && spec.InputHeld;
        }

        public void AbilityInputTagPressed(GameplayTag inputTag)
        {
            if (!inputTag.IsValid)
                return;
            bool any = false;
            var matches = new List<GameplayAbilitySpec>();
            for (int i = 0; i < _specs.Count; i++)
            {
                var spec = _specs[i];
                if (spec.Ability != null && spec.Ability.InputTag == inputTag)
                {
                    spec.InputHeld = true;
                    matches.Add(spec);
                    any = true;
                }
            }
            if (!any)
                return;
            matches.Sort((a, b) => (b.Ability?.Priority ?? 0).CompareTo(a.Ability?.Priority ?? 0));
            for (int i = 0; i < matches.Count; i++)
            {
                var spec = matches[i];
                if (spec.IsActive)
                {
                    // 激活中的能力可消费重复按键（如滑铲中按 X 由 GA_Crouch 处理，不由 GA_Slide 消费）。
                    if (spec.Ability != null && spec.Ability.OnInputPressedWhileActive())
                        break;
                    continue;
                }
                if (TryActivateAbility(spec.Handle))
                    break; // 同一输入命中多个能力时，高优先级能力激活后不再向下穿透
            }
        }

        public void AbilityInputTagPressed(string inputTag) => AbilityInputTagPressed(GameplayTag.FromName(inputTag));

        public void AbilityInputTagReleased(GameplayTag inputTag)
        {
            if (!inputTag.IsValid)
                return;
            for (int i = 0; i < _specs.Count; i++)
            {
                var spec = _specs[i];
                if (spec.Ability == null || spec.Ability.InputTag != inputTag)
                    continue;
                spec.InputHeld = false;
                if (spec.IsActive && spec.Ability.CancelOnInputReleased)
                    spec.Ability.InputReleased();
            }
        }

        public void AbilityInputTagReleased(string inputTag) => AbilityInputTagReleased(GameplayTag.FromName(inputTag));

        // ───────────────────────── 激活/提交/结束 ─────────────────────────

        public bool TryActivateAbility(GameplayAbilitySpecHandle handle)
        {
            var spec = FindSpec(handle);
            return spec != null && TryActivateAbility(spec);
        }

        private bool TryActivateAbility(GameplayAbilitySpec spec)
        {
            if (spec == null || spec.Ability == null || spec.IsActive || spec.Ability.Active)
                return false;
            var ability = spec.Ability;
            if (!HasAllTags(ability.ActivationRequiredTags))
                return false;
            if (HasAnyTag(ability.ActivationBlockedTags))
                return false;
            if (IsAbilityOnCooldown(ability))
                return false;
            if (!string.IsNullOrEmpty(ability.CostAttribute) && ability.CostAmount > 0f
                && GetAttribute(ability.CostAttribute) < ability.CostAmount)
                return false;
            bool canActivate;
            try
            {
                canActivate = ability.CanActivate();
            }
            catch (Exception ex)
            {
                Warn($"[GAS] 能力可激活判定异常 {ability.AbilityName}: {ex.Message}");
                return false;
            }
            if (!canActivate)
                return false;

            if (ability.CommitOnActivate && !CommitAbility(spec.Handle))
                return false;

            spec.IsActive = true;
            ability.Active = true;
            try
            {
                // 运动匹配层通知放进同一个 try：通知抛异常必须回滚能力状态，
                // 否则能力会永久停在 Active，后续运动匹配意图一直带着它。
                MotionTransition?.Invoke(ability, true);
                ApplyAbilityEffects(ability.EffectsOnActivate);
                ability.ActivateAbility();
            }
            catch (Exception ex)
            {
                Warn($"[GAS] 能力激活异常 {ability.AbilityName}: {ex}");
                EndAbility(spec.Handle, true);
                return false;
            }
            return true;
        }

        /// <summary>提交成本与冷却；供 CommitOnActivate=false 的能力在成功后手动调用。</summary>
        public bool CommitAbility(GameplayAbilitySpecHandle handle)
        {
            var spec = FindSpec(handle);
            if (spec?.Ability == null)
                return false;
            var ability = spec.Ability;
            if (!string.IsNullOrEmpty(ability.CostAttribute) && ability.CostAmount > 0f)
            {
                if (GetAttribute(ability.CostAttribute) < ability.CostAmount)
                    return false;
                ApplyAttributeDelta(ability.CostAttribute, -ability.CostAmount);
            }
            if (ability.CooldownDuration > 0f)
            {
                string tag = ResolveCooldownTagName(ability);
                if (!string.IsNullOrEmpty(tag))
                    _cooldownExpiry[tag] = Now + ability.CooldownDuration;
            }
            return true;
        }

        private static string ResolveCooldownTagName(GameplayAbility ability)
        {
            if (ability == null)
                return null;
            if (ability.CooldownTag.IsValid)
                return ability.CooldownTag.Name;
            if (ability.CooldownDuration > 0f)
                return "Cooldown." + ability.AbilityName;
            return null;
        }

        private bool IsAbilityOnCooldown(GameplayAbility ability)
        {
            string tag = ResolveCooldownTagName(ability);
            if (string.IsNullOrEmpty(tag))
                return false;
            if (_cooldownExpiry.TryGetValue(tag, out float expiry) && expiry > Now)
                return true;
            return ability.CooldownDuration > 0f && ability.CooldownTag.IsValid
                && HasMatchingGameplayTag(ability.CooldownTag);
        }

        public bool IsOnCooldown(GameplayAbilitySpecHandle handle)
        {
            var spec = FindSpec(handle);
            return spec?.Ability != null && IsAbilityOnCooldown(spec.Ability);
        }

        public float GetCooldownRemaining(GameplayAbilitySpecHandle handle)
        {
            var spec = FindSpec(handle);
            if (spec?.Ability == null)
                return 0f;
            string tag = ResolveCooldownTagName(spec.Ability);
            if (string.IsNullOrEmpty(tag) || !_cooldownExpiry.TryGetValue(tag, out float expiry))
                return 0f;
            return Mathf.Max(0f, expiry - Now);
        }

        public void EndAbility(GameplayAbilitySpecHandle handle, bool cancelled = false)
        {
            var spec = FindSpec(handle);
            if (spec == null || spec.Ability == null)
                return;
            if (!spec.IsActive && !spec.Ability.Active)
                return;
            spec.IsActive = false;
            spec.Ability.Active = false;
            try
            {
                MotionTransition?.Invoke(spec.Ability, false);
            }
            catch (Exception ex)
            {
                Warn($"[GAS] 能力结束通知异常 {spec.Ability.AbilityName}: {ex.Message}");
            }
            try
            {
                spec.Ability.OnEndAbility(cancelled);
            }
            catch (Exception ex)
            {
                Warn($"[GAS] 能力结束异常 {spec.Ability.AbilityName}: {ex.Message}");
            }
            try
            {
                ApplyAbilityEffects(spec.Ability.EffectsOnEnd);
            }
            catch (Exception ex)
            {
                Warn($"[GAS] 能力结束效果异常 {spec.Ability.AbilityName}: {ex.Message}");
            }
            RemoveAbilityEffects(spec.Ability.EffectsToRemoveOnEnd);
        }

        public void CancelAbility(GameplayAbilitySpecHandle handle) => EndAbility(handle, true);

        public void CancelAllAbilities()
        {
            var snapshot = _specs.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                if (snapshot[i].IsActive)
                    EndAbility(snapshot[i].Handle, true);
            }
        }

        /// <summary>发送 Gameplay 事件：按 TriggerOnGameplayEventTags 触发/通知能力。</summary>
        public void SendGameplayEvent(GameplayTag eventTag, string payload = "")
        {
            if (!eventTag.IsValid)
                return;
            var snapshot = _specs.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                var spec = snapshot[i];
                if (spec.Ability == null || !spec.Ability.TriggerOnGameplayEventTags.Has(eventTag))
                    continue;
                spec.Ability.LastEventPayload = payload ?? "";
                if (spec.IsActive)
                {
                    spec.Ability.HandleGameplayEvent(eventTag, payload ?? "");
                }
                else
                {
                    TryActivateAbility(spec);
                }
            }
        }

        public string LastAbilitySummary()
        {
            var active = new List<string>();
            for (int i = 0; i < _specs.Count; i++)
            {
                if (_specs[i].IsActive && _specs[i].Ability != null)
                    active.Add(_specs[i].Ability.AbilityName);
            }
            return string.Join(",", active);
        }

        /// <summary>
        /// 汇总当前激活能力的 Motion Matching 意图：按能力优先级合并模式、步态覆盖、
        /// 连续性偏置、播放速率/轨迹/朝向缩放、查询级历史偏置窗口与重置标志。
        /// </summary>
        public GaspMotionIntent BuildMotionIntent()
        {
            var intent = new GaspMotionIntent();
            var signature = new List<string>();
            bool modeSet = false;
            bool matcherSet = false;
            bool profileSet = false;
            bool biasSet = false;
            bool gaitSet = false;
            float playRateScale = 1f;
            float trajectoryScale = 1f;
            float facingScale = 1f;
            bool recentPenaltySet = false;
            bool recentWindowSet = false;
            bool continuationWindowSet = false;
            bool envAwareSet = false;
            bool envEvasionSet = false;
            bool envAnticipationSet = false;

            var ordered = _specs.OrderByDescending(s => s.Ability?.Priority ?? 0).ToArray();
            for (int i = 0; i < ordered.Length; i++)
            {
                var spec = ordered[i];
                if (!spec.IsActive || spec.Ability == null)
                    continue;
                var ability = spec.Ability;
                signature.Add(ability.AbilityName);
                var motion = ability.Motion;
                if (motion == null)
                    continue;
                if (!modeSet && !string.IsNullOrEmpty(motion.mode))
                {
                    intent.Mode = motion.mode;
                    modeSet = true;
                }
                if (!matcherSet && !string.IsNullOrEmpty(motion.matcher))
                {
                    intent.Matcher = motion.matcher;
                    matcherSet = true;
                }
                if (!profileSet && !string.IsNullOrEmpty(motion.featureProfile))
                {
                    intent.FeatureProfile = motion.featureProfile;
                    profileSet = true;
                }
                if (!gaitSet && motion.gaitOverride.HasValue)
                {
                    intent.HasGaitOverride = true;
                    intent.GaitOverride = motion.gaitOverride.Value;
                    gaitSet = true;
                }
                if (!biasSet && motion.continuationBias.HasValue)
                {
                    intent.HasContinuationBias = true;
                    intent.ContinuationBias = motion.continuationBias.Value;
                    biasSet = true;
                }
                if (motion.playRateScale.HasValue && motion.playRateScale.Value > 0f)
                    playRateScale *= motion.playRateScale.Value;
                if (motion.trajectoryScale.HasValue && motion.trajectoryScale.Value > 0f)
                    trajectoryScale *= motion.trajectoryScale.Value;
                if (motion.facingScale.HasValue && motion.facingScale.Value >= 0f)
                    facingScale *= motion.facingScale.Value;
                if (!recentPenaltySet && motion.recentSelectionPenalty.HasValue)
                {
                    intent.RecentSelectionPenalty = motion.recentSelectionPenalty.Value;
                    recentPenaltySet = true;
                }
                if (!recentWindowSet && motion.recentSelectionWindow.HasValue)
                {
                    intent.RecentSelectionWindow = motion.recentSelectionWindow.Value;
                    recentWindowSet = true;
                }
                if (!continuationWindowSet && motion.continuationWindow.HasValue)
                {
                    intent.ContinuationWindow = motion.continuationWindow.Value;
                    continuationWindowSet = true;
                }
                if (motion.resetMatcherOnEnter)
                    intent.ResetMatcherOnEnter = true;
                if (motion.resetMatcherOnExit)
                    intent.ResetMatcherOnExit = true;
                if (!envAwareSet && motion.environmentAware.HasValue)
                {
                    intent.EnvironmentAware = motion.environmentAware.Value;
                    envAwareSet = true;
                }
                if (!envEvasionSet && motion.environmentEvasion.HasValue)
                {
                    intent.EnvironmentEvasion = motion.environmentEvasion.Value;
                    envEvasionSet = true;
                }
                if (!envAnticipationSet && motion.environmentAnticipation.HasValue)
                {
                    intent.EnvironmentAnticipation = motion.environmentAnticipation.Value;
                    envAnticipationSet = true;
                }
            }

            intent.PlayRateScale = playRateScale;
            intent.TrajectoryScale = trajectoryScale;
            intent.FacingScale = facingScale;
            intent.ActiveSignature = string.Join("|", signature);
            return intent;
        }
    }
}
