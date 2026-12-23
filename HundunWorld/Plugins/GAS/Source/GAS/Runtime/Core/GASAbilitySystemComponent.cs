using System;
using System.Collections.Generic;
using FlaxEngine;
using Horizon.Game.GAS.Contracts;
using HundunWorld.GAS.Gasp;

namespace HundunWorld.GAS.Core
{
    /// <summary>
    /// 轻量 Gameplay Ability System 组件（Flax 引擎适配层）：负责生命周期、输入轮询、
    /// Actor 接口/Actor 脚本查找；核心规则全部委托给纯运行时 <see cref="GASAbilityRuntime"/>。
    /// 挂在角色 Actor 上，与 GASP 运行时同处插件内。
    /// </summary>
    public sealed class GASAbilitySystemComponent : Script
    {
        private readonly Dictionary<string, KeyboardKeys> _inputKeys = new Dictionary<string, KeyboardKeys>(StringComparer.OrdinalIgnoreCase);
        private readonly GASAbilityRuntime _runtime = new GASAbilityRuntime();

        private GASRuntimeConfig _config;
        private IGaspCharacterContext _context;
        private IGaspAbilityCommandSink _commands;
        private bool _initialized;
        private bool _initializing;
        /// <summary>宿主 Actor 正在销毁：OnUpdate 立即停跑，避免延迟销毁窗口内被 SceneTicking 调用。</summary>
        private bool _destroying;
        private bool _loggedInitError;

        [Tooltip("是否轮询 InputMapping 里的键盘按键；怪物/NPC 等非玩家角色必须关闭，避免本机按键误触发它们的能力")]
        public bool EnableInputPolling = true;

        public bool IsInitialized => _initialized;
        public int GrantedAbilityCount => _runtime.GrantedAbilityCount;
        public int ActiveGameplayEffectCount => _runtime.ActiveGameplayEffectCount;

        public override void OnUpdate()
        {
            // 宿主 Actor 正在销毁或引擎正在退出：不再初始化/驱动能力，避免踩到正在释放的句柄。
            if (_destroying)
                return;
            EnsureInitialized();
            Tick(Time.DeltaTime);
        }

        /// <summary>宿主 Actor 即将销毁：置位后 OnUpdate 立即停跑。</summary>
        public void MarkDestroying()
        {
            _destroying = true;
            _initialized = false;
            _runtime.ResetInitialized();
        }

        public void EnsureInitialized()
        {
            if (_destroying || _initialized || _initializing)
                return;
            _initializing = true;
            try
            {
                _config = GASRuntimeConfig.Load();
                _runtime.Owner = this;
                _runtime.Clock = () => Time.GameTime;
                _runtime.WarningLog = msg => Debug.LogWarning(msg);
                _runtime.MotionTransition = NotifyMotionTransition;
                ResolveActorInterfaces();
                _runtime.Initialize(_config, _context);
                RegisterInputKeys();
                // 激活授予即激活的能力时 TryActivateAbility 会再次进入 EnsureInitialized，
                // 这里先置 _initialized=true（_initializing 也提供重入保护），失败时在 catch 回滚。
                _initialized = true;
                _runtime.GrantConfiguredAbilities();
                Debug.Log($"[GAS] 初始化完成 actor={Actor?.Name} abilities={_runtime.GrantedAbilityCount} attributes={_runtime.AttributeCount} effects={_config.Effects.Count} inputs={_inputKeys.Count}");
            }
            catch (Exception ex)
            {
                _initialized = false;
                _runtime.ResetInitialized();
                if (!_loggedInitError)
                {
                    _loggedInitError = true;
                    Debug.LogError("[GAS] 初始化失败: " + ex);
                }
            }
            finally
            {
                _initializing = false;
            }
        }

        private void ResolveActorInterfaces()
        {
            if (Actor == null)
                return;
            var scripts = Actor.Scripts;
            if (scripts == null)
                return;
            for (int i = 0; i < scripts.Length; i++)
            {
                var script = scripts[i];
                if (script == null)
                    continue;
                if (_context == null && script is IGaspCharacterContext context)
                    _context = context;
                if (_commands == null && script is IGaspAbilityCommandSink commands)
                    _commands = commands;
            }
        }

        private void RegisterInputKeys()
        {
            _inputKeys.Clear();
            if (_config == null)
                return;
            foreach (var entry in _config.InputMapping)
            {
                if (entry == null || string.IsNullOrEmpty(entry.key) || string.IsNullOrEmpty(entry.inputTag))
                    continue;
                if (Enum.TryParse(entry.key, true, out KeyboardKeys key))
                    _inputKeys[entry.inputTag] = key;
            }
        }

        public void Tick(float dt)
        {
            if (!_initialized)
                return;
            if (dt <= 0f)
                return;
            _runtime.Tick(dt);
            PollMappedKeys();
        }

        private void PollMappedKeys()
        {
            if (!EnableInputPolling || _inputKeys.Count == 0)
                return;
            foreach (var pair in _inputKeys)
            {
                if (Input.GetKeyDown(pair.Value))
                    AbilityInputTagPressed(GameplayTag.FromName(pair.Key));
                else if (Input.GetKeyUp(pair.Value))
                    AbilityInputTagReleased(GameplayTag.FromName(pair.Key));
            }
        }

        // ───────────────────────── 标签 ─────────────────────────

        public void SetLooseTag(GameplayTag tag, bool enabled) => _runtime.SetLooseTag(tag, enabled);

        public void SetLooseTag(string tag, bool enabled) => _runtime.SetLooseTag(tag, enabled);

        public bool HasMatchingGameplayTag(GameplayTag tag) => _runtime.HasMatchingGameplayTag(tag);

        public bool HasMatchingGameplayTag(string tag) => _runtime.HasMatchingGameplayTag(tag);

        public bool HasAllTags(GameplayTagContainer required) => _runtime.HasAllTags(required);

        public bool HasAnyTag(GameplayTagContainer tags) => _runtime.HasAnyTag(tags);

        public List<string> CollectTags() => _runtime.CollectTags();

        // ───────────────────────── 属性 ─────────────────────────

        public float GetAttribute(string name) => _runtime.GetAttribute(name);

        public float GetMaxAttribute(string name) => _runtime.GetMaxAttribute(name);

        public float GetBaseAttribute(string name) => _runtime.GetBaseAttribute(name);

        public float SetAttributeValue(string name, float value) => _runtime.SetAttributeValue(name, value);

        public float ApplyAttributeDelta(string name, float delta) => _runtime.ApplyAttributeDelta(name, delta);

        // ───────────────────────── GameplayEffect ─────────────────────────

        /// <summary>按 Content/GAS/Effects.json 中的名称应用效果（Instant/Timed/Infinite）。</summary>
        public bool ApplyGameplayEffect(string effectName)
        {
            EnsureInitialized();
            return _runtime.ApplyGameplayEffect(effectName);
        }

        public bool ApplyGameplayEffect(GameplayEffectDefinition def) => _runtime.ApplyGameplayEffect(def);

        public bool RemoveGameplayEffect(string effectName) => _runtime.RemoveGameplayEffect(effectName);

        public bool HasGameplayEffect(string effectName) => _runtime.HasGameplayEffect(effectName);

        public float GetGameplayEffectRemaining(string effectName) => _runtime.GetGameplayEffectRemaining(effectName);

        // ───────────────────────── 输入映射 ─────────────────────────

        public GameplayTag GetInputTag(string action, string fallback)
        {
            EnsureInitialized();
            string raw = _config?.ResolveInputTag(action, fallback) ?? fallback;
            return GameplayTag.FromName(raw ?? "");
        }

        public bool IsAbilityInputHeld(GameplayAbilitySpecHandle handle) => _runtime.IsAbilityInputHeld(handle);

        public void AbilityInputTagPressed(GameplayTag inputTag)
        {
            EnsureInitialized();
            if (!inputTag.IsValid)
                return;
            _runtime.AbilityInputTagPressed(inputTag);
        }

        public void AbilityInputTagPressed(string inputTag) => AbilityInputTagPressed(GameplayTag.FromName(inputTag));

        public void AbilityInputTagReleased(GameplayTag inputTag)
        {
            EnsureInitialized();
            if (!inputTag.IsValid)
                return;
            _runtime.AbilityInputTagReleased(inputTag);
        }

        public void AbilityInputTagReleased(string inputTag) => AbilityInputTagReleased(GameplayTag.FromName(inputTag));

        // ───────────────────────── 能力生命周期 ─────────────────────────

        /// <summary>按数据定义授予能力（运行时动态发放），返回句柄；失败返回无效句柄。</summary>
        public GameplayAbilitySpecHandle GrantAbility(AbilityDefinition def, int level = 1, bool activate = false)
        {
            EnsureInitialized();
            return _runtime.GrantAbility(def, level, activate);
        }

        /// <summary>按名称从 Content/GAS/Abilities 配置中查找并授予能力。</summary>
        public GameplayAbilitySpecHandle GrantAbility(string abilityName, int level = 1, bool activate = false)
        {
            EnsureInitialized();
            return _runtime.GrantAbility(abilityName, level, activate);
        }

        /// <summary>动态移除能力（激活中的会先取消），触发 OnAbilityRemoved。</summary>
        public bool RemoveAbility(GameplayAbilitySpecHandle handle) => _runtime.RemoveAbility(handle);

        /// <summary>按名称移除全部同名能力，返回移除数量。</summary>
        public int RevokeAbility(string abilityName) => _runtime.RevokeAbility(abilityName);

        public bool SetAbilityLevel(GameplayAbilitySpecHandle handle, int level) => _runtime.SetAbilityLevel(handle, level);

        public int GetAbilityLevel(GameplayAbilitySpecHandle handle) => _runtime.GetAbilityLevel(handle);

        public GameplayAbility GetAbility(GameplayAbilitySpecHandle handle) => _runtime.GetAbility(handle);

        public GameplayAbility GetAbilityByName(string abilityName) => _runtime.GetAbilityByName(abilityName);

        public bool IsAbilityActive(GameplayAbilitySpecHandle handle) => _runtime.IsAbilityActive(handle);

        public bool TryActivateAbility(GameplayAbilitySpecHandle handle)
        {
            EnsureInitialized();
            return _runtime.TryActivateAbility(handle);
        }

        /// <summary>提交成本与冷却；供 CommitOnActivate=false 的能力在成功后手动调用。</summary>
        public bool CommitAbility(GameplayAbilitySpecHandle handle) => _runtime.CommitAbility(handle);

        public bool IsOnCooldown(GameplayAbilitySpecHandle handle) => _runtime.IsOnCooldown(handle);

        public float GetCooldownRemaining(GameplayAbilitySpecHandle handle) => _runtime.GetCooldownRemaining(handle);

        public void EndAbility(GameplayAbilitySpecHandle handle, bool cancelled = false) => _runtime.EndAbility(handle, cancelled);

        public void CancelAbility(GameplayAbilitySpecHandle handle) => _runtime.CancelAbility(handle);

        public void CancelAllAbilities() => _runtime.CancelAllAbilities();

        /// <summary>发送 Gameplay 事件：按 TriggerOnGameplayEventTags 触发/通知能力。</summary>
        public void SendGameplayEvent(GameplayTag eventTag, string payload = "")
        {
            EnsureInitialized();
            if (!eventTag.IsValid)
                return;
            _runtime.SendGameplayEvent(eventTag, payload);
        }

        public void SendGameplayEvent(string eventTag, string payload = "") => SendGameplayEvent(GameplayTag.FromName(eventTag), payload);

        public string LastAbilitySummary() => _runtime.LastAbilitySummary();

        /// <summary>能力进入/退出时通知 GASP 运动匹配层：按 JSON motion 配置重置连续性或保留惯性化。</summary>
        private void NotifyMotionTransition(GameplayAbility ability, bool entered)
        {
            if (ability == null || ability.Motion == null || Actor == null)
                return;
            bool reset = entered ? ability.Motion.resetMatcherOnEnter : ability.Motion.resetMatcherOnExit;
            if (!reset)
                return;
            var animator = Actor.GetScript<GaspAnimator>();
            animator?.NotifyGasAbilityTransition(ability.AbilityName, ability.Behavior, ability.Motion, entered);
        }

        /// <summary>
        /// 汇总当前激活能力的 Motion Matching 意图：由纯运行时按能力优先级合并模式、步态覆盖、
        /// 连续性偏置、播放速率/轨迹/朝向缩放、查询级历史偏置窗口与重置标志。
        /// </summary>
        public GaspMotionIntent BuildMotionIntent()
        {
            EnsureInitialized();
            return _runtime.BuildMotionIntent();
        }

        // ───────────────────────── 主工程桥接访问 ─────────────────────────

        public IGaspCharacterContext GetCharacterContext()
        {
            if (_context == null)
                ResolveActorInterfaces();
            return _context;
        }

        public IGaspAbilityCommandSink GetCommandSink()
        {
            if (_commands == null)
                ResolveActorInterfaces();
            return _commands;
        }
    }
}
