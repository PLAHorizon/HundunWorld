using System;
using FlaxEngine;
using Horizon.Game.GAS.Contracts;
using HundunWorld.GAS.Core;
using HundunWorld.GAS.Gasp;

namespace HundunWorld.GAS.Abilities
{
    /// <summary>按 JSON 能力定义的 type 字段创建对应动作能力。</summary>
    public static class GaspAbilityFactory
    {
        public static GameplayAbility Create(GASAbilitySystemComponent asc, AbilityDefinition def)
        {
            if (def == null)
                return null;
            GameplayAbility ability;
            switch ((def.type ?? "").Trim().ToLowerInvariant())
            {
                case "move":
                case "jump":
                case "sprint":
                case "crouch":
                case "slide":
                case "traversal":
                case "interaction":
                case "ragdoll":
                case "highleap":
                case "hover":
                    ability = CreateBehavior((def.type ?? "").Trim().ToLowerInvariant());
                    break;
                default:
                    ability = new GameplayAbility();
                    break;
            }

            ability.AbilityName = def.ability ?? def.type ?? "";
            ability.Behavior = def.type ?? "";
            ability.Priority = def.priority;
            ability.Level = def.level > 0 ? def.level : 1;
            ability.InputTag = GameplayTag.FromName(def.inputTag ?? "");
            ability.AbilityTags = new GameplayTagContainer(def.abilityTags);
            ability.ActivationRequiredTags = new GameplayTagContainer(def.activationRequiredTags);
            ability.ActivationBlockedTags = new GameplayTagContainer(def.activationBlockedTags);
            ability.TriggerOnGameplayEventTags = new GameplayTagContainer(def.triggerOnGameplayEventTags);
            ability.CostAttribute = def.cost?.attribute ?? "";
            ability.CostAmount = def.cost?.amount ?? 0f;
            if (def.cost != null && def.cost.perSecond > 0f)
                ability.Parameters["costPerSecond"] = def.cost.perSecond.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (def.cost != null && def.cost.minAttribute > 0f)
                ability.Parameters["minAttribute"] = def.cost.minAttribute.ToString(System.Globalization.CultureInfo.InvariantCulture);
            ability.CooldownDuration = def.cooldown?.duration ?? 0f;
            string cooldownTag = def.cooldown?.tag;
            if (string.IsNullOrEmpty(cooldownTag) && ability.CooldownDuration > 0f)
                cooldownTag = "Cooldown." + ability.AbilityName;
            ability.CooldownTag = GameplayTag.FromName(cooldownTag ?? "");
            ability.CommitOnActivate = def.commitOnActivate;
            ability.ActivateOnGranted = def.activateOnGranted;
            ability.CancelOnInputReleased = def.cancelOnInputReleased;
            ability.Motion = def.motion ?? new MotionDefinition();
            ability.EffectsOnActivate = def.effectsOnActivate ?? Array.Empty<string>();
            ability.EffectsOnEnd = def.effectsOnEnd ?? Array.Empty<string>();
            ability.EffectsToRemoveOnEnd = def.effectsToRemoveOnEnd ?? Array.Empty<string>();
            var parameters = GASRuntimeConfig.NormalizeParameters(def.parameters);
            foreach (var pair in parameters)
                ability.Parameters[pair.Key] = pair.Value;
            return ability;
        }

        private static GameplayAbility CreateBehavior(string type)
        {
            switch (type)
            {
                case "move": return new GAMoveAbility();
                case "jump": return new GAJumpAbility();
                case "sprint": return new GASprintAbility();
                case "crouch": return new GACrouchAbility();
                case "slide": return new GASlideAbility();
                case "traversal": return new GATraversalAbility();
                case "interaction": return new GAInteractionAbility();
                case "ragdoll": return new GARagdollAbility();
                case "highleap": return new GAHighLeapAbility();
                case "hover": return new GAHoverAbility();
                default: return new GameplayAbility();
            }
        }
    }

    /// <summary>动作能力公共辅助：从 ASC 解析角色上下文、命令槽与 GaspAnimator。</summary>
    public abstract class GaspAbilityBase : GameplayAbility
    {
        protected IGaspCharacterContext Context => ASC?.GetCharacterContext();
        protected IGaspAbilityCommandSink Commands => ASC?.GetCommandSink();
        protected GaspAnimator Animator => ASC?.Actor != null ? ASC.Actor.GetScript<GaspAnimator>() : null;
    }

    /// <summary>常驻运动能力：负责步态/空中/落地等 MM 底层表现的门面与标签。</summary>
    public sealed class GAMoveAbility : GaspAbilityBase
    {
        public override void ActivateAbility()
        {
            // 常驻能力：GaspAnimator 自行根据上下文分派 Ground/Air/Land；这里保持激活用于标签与查询。
        }
    }

    /// <summary>跳跃能力：把跳跃输入转成主工程的 ECS 输入位（仅边沿一帧）。</summary>
    public sealed class GAJumpAbility : GaspAbilityBase
    {
        public override void ActivateAbility()
        {
            Commands?.RequestJump();
            ASC?.EndAbility(Handle, false);
        }
    }

    /// <summary>
    /// 连按高跃能力（第 2 次及以上按空格）：只允许滞空激活，下发 ECS 高跃边沿位（InputBits bit9），
    /// 物理冲量由权威模拟按 17 米顶点计算；能力保持激活直到落地（提供 State.HighLeap 标签供浮空能力门禁与动捕分派）。
    /// </summary>
    public sealed class GAHighLeapAbility : GaspAbilityBase
    {
        public override bool CanActivate()
        {
            var ctx = Context;
            return ctx != null && !ctx.IsGrounded && !ctx.IsSliding;
        }

        public override void ActivateAbility()
        {
            Commands?.RequestHighLeap();
            // 保持激活直到落地（TickAbility 结束）；不在这里 EndAbility。
        }

        public override void TickAbility(float dt)
        {
            var ctx = Context;
            if (ctx == null || ctx.IsGrounded)
                ASC?.EndAbility(Handle, false);
        }

        /// <summary>滞空中继续连按（第 3 次及以上）：目标 17 米未达到时继续补冲量（已达标则权威模拟冲量为 0）。</summary>
        public override bool OnInputPressedWhileActive()
        {
            Commands?.RequestHighLeap();
            return true;
        }
    }

    /// <summary>
    /// 浮空前行能力：仅在 State.HighLeap（连按高跃滞空）期间按住 Shift 激活；
    /// 开启后权威模拟悬停当前高度，主工程 PlayerController 沿导航寻路（无目的地则沿视角朝向）推进。
    /// </summary>
    public sealed class GAHoverAbility : GaspAbilityBase
    {
        public override bool CanActivate()
        {
            var ctx = Context;
            return ctx != null && !ctx.IsGrounded && !ctx.IsSliding;
        }

        public override void ActivateAbility()
        {
            Commands?.SetHover(true);
        }

        public override void TickAbility(float dt)
        {
            var ctx = Context;
            if (ctx == null || ctx.IsGrounded || ASC == null || !ASC.IsAbilityInputHeld(Handle))
            {
                ASC?.EndAbility(Handle, false);
                return;
            }
        }

        public override void InputReleased()
        {
            ASC?.EndAbility(Handle, false);
        }

        public override void OnEndAbility(bool cancelled)
        {
            Commands?.SetHover(false);
        }
    }

    /// <summary>冲刺能力：持续型；按 JSON 的 cost.perSecond 从 Stamina 属性扣体力，松开/失效时恢复状态。</summary>
    public sealed class GASprintAbility : GaspAbilityBase
    {
        public override bool CanActivate()
        {
            var ctx = Context;
            if (ctx == null)
                return false;
            if (ctx.IsSliding || !ctx.CanSprint)
                return false;
            float minAttribute = GetFloat("minAttribute", 10f);
            if (!string.IsNullOrEmpty(CostAttribute) && ASC.GetAttribute(CostAttribute) <= minAttribute)
                return false;
            return true;
        }

        public override void ActivateAbility()
        {
            Commands?.SetSprinting(true);
        }

        public override void TickAbility(float dt)
        {
            var ctx = Context;
            if (ctx == null || !ctx.CanSprint || ctx.IsSliding || ASC == null || !ASC.IsAbilityInputHeld(Handle))
            {
                ASC?.EndAbility(Handle, true);
                return;
            }
            float rate = GetFloat("costPerSecond", 0f);
            if (rate > 0f && !string.IsNullOrEmpty(CostAttribute))
            {
                float value = ASC.ApplyAttributeDelta(CostAttribute, -rate * dt);
                float minAttribute = GetFloat("minAttribute", 10f);
                if (value <= minAttribute)
                {
                    ASC.EndAbility(Handle, false);
                    return;
                }
            }
        }

        public override void InputReleased()
        {
            ASC?.EndAbility(Handle, false);
        }

        public override void OnEndAbility(bool cancelled)
        {
            Commands?.SetSprinting(false);
        }
    }

    /// <summary>蹲伏能力：处理滑行中取消滑行，否则切换蹲伏；具体状态由主工程 PlayerController 维护。</summary>
    public sealed class GACrouchAbility : GaspAbilityBase
    {
        public override void ActivateAbility()
        {
            var ctx = Context;
            if (ctx != null && ctx.IsSliding)
                Commands?.EndSlide();
            else
                Commands?.ToggleCrouch();
            ASC?.EndAbility(Handle, false);
        }
    }

    /// <summary>滑铲能力：仅冲刺+接地+有移动输入时激活；滑行结束由主工程状态驱动能力结束。</summary>
    public sealed class GASlideAbility : GaspAbilityBase
    {
        public override bool CanActivate()
        {
            var ctx = Context;
            return ctx != null && ctx.IsSprinting && ctx.IsGrounded && ctx.HasMoveInput && !ctx.IsSliding;
        }

        public override void ActivateAbility()
        {
            Commands?.StartSlide();
        }

        public override void TickAbility(float dt)
        {
            var ctx = Context;
            if (ctx == null || !ctx.IsSliding)
                ASC?.EndAbility(Handle, false);
        }

        public override void OnEndAbility(bool cancelled)
        {
            if (cancelled)
                Commands?.EndSlide();
        }
    }

    /// <summary>翻越能力：入口只负责能力门禁与驱动 GaspTraversalDriver（探测/选库/权威由驱动完成）。</summary>
    public sealed class GATraversalAbility : GaspAbilityBase
    {
        private bool _started;

        public override bool CanActivate()
        {
            var driver = GetDriver();
            return driver != null && driver.Enable && driver.Controller != null && !driver.Controller.Active;
        }

        public override void ActivateAbility()
        {
            var driver = GetDriver();
            if (driver == null)
            {
                ASC?.EndAbility(Handle, true);
                return;
            }
            // 冷却时长同样由 JSON 定义驱动，写入驱动内部冷却节拍，保持翻越结束后的 0.4s 节流。
            if (CooldownDuration > 0f)
                driver.CooldownSeconds = CooldownDuration;
            if (!driver.TryBeginTraversal())
            {
                ASC?.EndAbility(Handle, true);
                return;
            }
            _started = true;
        }

        public override void TickAbility(float dt)
        {
            if (!_started)
                return;
            var driver = GetDriver();
            if (driver == null || driver.Controller == null || !driver.Controller.Active)
                ASC?.EndAbility(Handle, false);
        }

        public override bool HandleGameplayEvent(GameplayTag eventTag, string payload)
        {
            // 事件触发在未激活时由 ASC 的 SendGameplayEvent 走激活路径；激活中事件忽略。
            return true;
        }

        private GaspTraversalDriver GetDriver()
            => ASC?.Actor != null ? ASC.Actor.GetScript<GaspTraversalDriver>() : null;
    }

    /// <summary>交互能力：以 GaspAnimator.BeginInteraction/EndInteraction 驱动一整套交互 Montage。</summary>
    public sealed class GAInteractionAbility : GaspAbilityBase
    {
        public override void ActivateAbility()
        {
            var animator = Animator;
            if (animator == null || !animator.IsReady)
            {
                ASC?.EndAbility(Handle, true);
                return;
            }
            string typeName = GetString("interactionType", "BenchSit");
            if (!Enum.TryParse(typeName, true, out GaspInteractionType type))
                type = GaspInteractionType.BenchSit;
            string roleName = GetString("role", "Attacker");
            if (!Enum.TryParse(roleName, true, out GaspInteractionRole role))
                role = GaspInteractionRole.Attacker;
            if (!animator.BeginInteraction(type, GetInt("footSide", 0), (byte)GetInt("approach", 0), role, (byte)GetInt("gait", 0)))
                ASC?.EndAbility(Handle, true);
        }

        public override void TickAbility(float dt)
        {
            var animator = Animator;
            if (animator == null || !animator.IsInteractionActive)
                ASC?.EndAbility(Handle, false);
        }

        /// <summary>交互进行中再次按交互键：播放 Out 起身段结束交互（BenchSit 常驻待机用）。</summary>
        public override bool OnInputPressedWhileActive()
        {
            var animator = Animator;
            if (animator == null || !animator.IsInteractionActive)
                return false;
            animator.EndInteraction(GaspInteractionSection.OutStand);
            return true;
        }
    }

    /// <summary>布娃娃能力：以 GaspAnimator.BeginRagdoll 进入布娃娃，恢复站立后能力结束。</summary>
    public sealed class GARagdollAbility : GaspAbilityBase
    {
        public override void ActivateAbility()
        {
            var animator = Animator;
            if (animator == null || !animator.IsReady)
            {
                ASC?.EndAbility(Handle, true);
                return;
            }
            float impulseX = GetFloat("impulseX", 0f);
            float impulseY = GetFloat("impulseY", 0f);
            float impulseZ = GetFloat("impulseZ", 0f);
            animator.BeginRagdoll(new Vector3(impulseX, impulseY, impulseZ));
            if (!animator.IsRagdollActive)
                ASC?.EndAbility(Handle, true);
        }

        public override void TickAbility(float dt)
        {
            var animator = Animator;
            if (animator == null || !animator.IsRagdollActive)
                ASC?.EndAbility(Handle, false);
        }

        /// <summary>布娃娃期间再次按键：提前进入 GetUp 起身段。</summary>
        public override bool OnInputPressedWhileActive()
        {
            var animator = Animator;
            if (animator == null || !animator.IsRagdollActive)
                return false;
            animator.EndRagdoll();
            return true;
        }
    }
}
