using System;
using System.Collections.Generic;
using System.Globalization;

namespace HundunWorld.GAS.Core
{
    /// <summary>已授予能力的句柄。</summary>
    public readonly struct GameplayAbilitySpecHandle : IEquatable<GameplayAbilitySpecHandle>
    {
        public readonly int Id;

        public GameplayAbilitySpecHandle(int id)
        {
            Id = id;
        }

        public bool IsValid => Id > 0;

        public bool Equals(GameplayAbilitySpecHandle other) => Id == other.Id;
        public override bool Equals(object obj) => obj is GameplayAbilitySpecHandle other && Equals(other);
        public override int GetHashCode() => Id;
        public static bool operator ==(GameplayAbilitySpecHandle a, GameplayAbilitySpecHandle b) => a.Id == b.Id;
        public static bool operator !=(GameplayAbilitySpecHandle a, GameplayAbilitySpecHandle b) => a.Id != b.Id;
    }

    /// <summary>能力授予实例：记录句柄、激活状态与输入按住状态。</summary>
    public sealed class GameplayAbilitySpec
    {
        public GameplayAbilitySpecHandle Handle;
        public GameplayAbility Ability;
        public int Level = 1;
        public bool IsActive;
        public bool InputHeld;
    }

    /// <summary>合并后的动作运动意图快照：由 ASC 按激活能力优先级合并，供 GaspAnimator/MM 每帧读取。</summary>
    public sealed class GaspMotionIntent
    {
        public string Mode = "";
        public string Matcher = "";
        /// <summary>特征模式名（per-schema 权重）；空=默认等权。</summary>
        public string FeatureProfile = "";
        public bool HasGaitOverride;
        public float GaitOverride = -1f;
        public bool HasContinuationBias;
        public float ContinuationBias = 150f;
        public float PlayRateScale = 1f;
        public float TrajectoryScale = 1f;
        /// <summary>朝向预测通道缩放（缩放喂给 MM 的偏航角速度；0 表示忽略转向预测）。</summary>
        public float FacingScale = 1f;
        /// <summary>查询级历史偏置/续播窗口覆盖（来自能力 motion 配置；null 用 GaspAnimator 默认值）。</summary>
        public float? RecentSelectionPenalty;
        public float? RecentSelectionWindow;
        public float? ContinuationWindow;
        public bool ResetMatcherOnEnter;
        public bool ResetMatcherOnExit;
        /// <summary>环境感知覆盖（来自能力 motion 配置；null 用 GaspAnimator 默认值）。</summary>
        public bool? EnvironmentAware;
        public float? EnvironmentEvasion;
        public float? EnvironmentAnticipation;
        public string ActiveSignature = "";
    }

    /// <summary>
    /// 轻量 GameplayAbility 基类：提供标签/输入/成本/冷却/生命周期接口；
    /// 具体动作由数据定义驱动（见 Abilities/GaspAbilities.cs）。
    /// </summary>
    public class GameplayAbility
    {
        public string AbilityName = "";
        public string Behavior = "";
        public int Priority = 0;
        /// <summary>能力等级（由授予时的 Spec 决定，可在运行时 SetAbilityLevel 调整）。</summary>
        public int Level { get; internal set; } = 1;

        public GameplayTag InputTag = GameplayTag.None;
        public GameplayTagContainer AbilityTags = new GameplayTagContainer();
        public GameplayTagContainer ActivationRequiredTags = new GameplayTagContainer();
        public GameplayTagContainer ActivationBlockedTags = new GameplayTagContainer();
        public GameplayTagContainer TriggerOnGameplayEventTags = new GameplayTagContainer();

        public string CostAttribute = "";
        public float CostAmount = 0f;
        public float CooldownDuration = 0f;
        public GameplayTag CooldownTag = GameplayTag.None;
        public bool CommitOnActivate = true;
        public bool ActivateOnGranted = false;
        public bool CancelOnInputReleased = true;

        public Dictionary<string, string> Parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public MotionDefinition Motion = new MotionDefinition();
        /// <summary>激活时/结束时应用的 GameplayEffect 名称（来自能力 JSON）。</summary>
        public string[] EffectsOnActivate = Array.Empty<string>();
        public string[] EffectsOnEnd = Array.Empty<string>();
        public string[] EffectsToRemoveOnEnd = Array.Empty<string>();
        public string LastEventPayload = "";

        public GameplayAbilitySpecHandle Handle { get; private set; }
        public GASAbilitySystemComponent ASC { get; private set; }
        public bool Active { get; internal set; }

        public void Bind(GASAbilitySystemComponent asc, GameplayAbilitySpecHandle handle)
        {
            ASC = asc;
            Handle = handle;
        }

        public float GetFloat(string key, float defaultValue = 0f)
        {
            if (Parameters.TryGetValue(key, out string raw)
                && float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
                return value;
            return defaultValue;
        }

        public int GetInt(string key, int defaultValue = 0)
        {
            if (Parameters.TryGetValue(key, out string raw)
                && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                return value;
            return defaultValue;
        }

        public bool GetBool(string key, bool defaultValue = false)
        {
            if (Parameters.TryGetValue(key, out string raw)
                && bool.TryParse(raw, out bool value))
                return value;
            return defaultValue;
        }

        public string GetString(string key, string defaultValue = "")
        {
            return Parameters.TryGetValue(key, out string raw) && raw != null ? raw : defaultValue;
        }

        /// <summary>激活前检查（标签/冷却/成本检查由 ASC 统一完成，这里做动作专属条件）。</summary>
        public virtual bool CanActivate() => true;

        /// <summary>执行能力效果。能力可以保持激活（持续型）或立即 EndAbility（瞬时型）。</summary>
        public virtual void ActivateAbility()
        {
        }

        /// <summary>激活期间每帧驱动。</summary>
        public virtual void TickAbility(float dt)
        {
        }

        /// <summary>绑定的输入键松开时回调。</summary>
        public virtual void InputReleased()
        {
        }

        /// <summary>
        /// 能力已激活时再次收到同一输入键：返回 true 表示已消费（不再向下穿透到同输入的其他能力），
        /// 用于 Interaction/Ragdoll 这类再次按键提前结束/起身的切换型能力。
        /// </summary>
        public virtual bool OnInputPressedWhileActive() => false;

        /// <summary>能力结束回调（cancelled=true 表示被取消/失败）。</summary>
        public virtual void OnEndAbility(bool cancelled)
        {
        }

        /// <summary>能力授予时回调。</summary>
        public virtual void OnAbilityAdded()
        {
        }

        /// <summary>能力被移除（Revoke/RemoveAbility）时回调。</summary>
        public virtual void OnAbilityRemoved()
        {
        }

        /// <summary>Gameplay 事件处理；默认返回是否已处理。</summary>
        public virtual bool HandleGameplayEvent(GameplayTag eventTag, string payload)
        {
            return false;
        }
    }
}
