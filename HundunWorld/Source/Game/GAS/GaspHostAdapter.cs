using System;
using System.Linq;
using Arch.Core;
using FlaxEngine;
using Horizon.Game.ECS.Arch.Components;
using Horizon.Game.ECS.Arch.Core;
using Horizon.Game.ECS.Arch.Systems;
using Horizon.Game.GAS.Contracts;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using HundunWorld.Game.Character;

namespace HundunWorld.Game.GAS
{
    /// <summary>
    /// GAS 插件模型桥：主工程把模型朝向、旧驱动停用/恢复、MetaHuman 帧修正等辅助能力经契约注入插件，
    /// 避免插件反向引用 Game 程序集。
    /// </summary>
    public sealed class GaspModelBridgeAdapter : IGaspModelBridge
    {
        public void ApplyBodyModelYaw(object animatedModel)
        {
            if (animatedModel is AnimatedModel model)
                HundunWorldGame.ApplyBodyModelYaw(model);
        }

        public bool DisableLegacyDrivers(object actor, object model)
        {
            bool wasLegacyEnabled = false;
            if (actor is Actor flaxActor)
            {
                var legacy = flaxActor.GetScript<LocomotionGraphDriver>();
                if (legacy != null && legacy.Enabled)
                {
                    legacy.Enabled = false;
                    wasLegacyEnabled = true;
                }
            }
            if (model is AnimatedModel flaxModel)
            {
                // 旧"程序化待机"只适合空动画图且无人写姿态的情况：GASP 接管后仍会覆盖上身骨骼。
                var idleDriver = flaxModel.GetScript<ProceduralIdleDriver>();
                // 只在值确实变化时写 Enabled：ChangeID 只在值变化时安全，重复写会踩已释放句柄。
                if (idleDriver != null && idleDriver.Enabled)
                    idleDriver.Enabled = false;
            }
            return wasLegacyEnabled;
        }

        public void RestoreLegacyDrivers(object actor, object model, bool wasLegacyEnabled)
        {
            if (!wasLegacyEnabled || !(actor is Actor flaxActor))
                return;
            var legacy = flaxActor.GetScript<LocomotionGraphDriver>();
            if (legacy != null && !legacy.Enabled)
                legacy.Enabled = true;
        }

        public void AttachClipFrameFix(object model)
        {
            if (model is AnimatedModel flaxModel)
                MetaHumanClipFrameFix.Attach(flaxModel);
        }

        public void DetachClipFrameFix(object model)
        {
            if (model is AnimatedModel flaxModel)
                MetaHumanClipFrameFix.Detach(flaxModel);
        }
    }

    /// <summary>
    /// 翻越联机权威适配器：把 GAS 插件的契约请求接入既有 ECS 预测/GuardSync 链路，
    /// 并把服务端回执与本地预测结束事件回传给 GaspTraversalDriver。
    /// </summary>
    public sealed class GaspTraversalAuthorityAdapter : Script, IGaspTraversalAuthority
    {
        private LocalSimulationSystem _localSim;
        private int _localEntityId;
        private ulong _pendingCharacterId;
        private long _pendingClientTick;
        private bool _subscribed;

        public event Action<GaspTraversalResult> ResultReceived;
        public event Action Finished;
        public event Action Cancelled;

        public bool Begin(GaspTraversalRequest request, out string reason)
        {
            reason = null;
            if (request == null)
            {
                reason = "请求为空";
                return false;
            }
            var game = HundunWorldGame.Instance;
            var world = game?.ArchWorld;
            var host = game?.ArchHost;
            if (game == null || world == null || host == null)
            {
                reason = "ECS 世界未就绪";
                return false;
            }

            var sim = host.GetSystems(SystemGroup.FixedUpdate)
                .OfType<LocalSimulationSystem>()
                .FirstOrDefault();
            if (sim == null)
            {
                reason = "LocalSimulationSystem 未注册";
                return false;
            }

            // Arch 的 Entity.Id 从 0 开始，"Id==0"是合法实体，不能当"没找到"的哨兵。
            bool found = false;
            int entityId = 0;
            ulong characterId = 0;
            float startYaw = 0f;
            float predX = 0f, predY = 0f, predZ = 0f;
            var query = new QueryDescription()
                .WithAll<NetworkIdentityComponent, PredictedTransformComponent>();
            world.Query(in query, (Entity entity, ref NetworkIdentityComponent netId, ref PredictedTransformComponent pred) =>
            {
                if (netId.IsLocalPlayer)
                {
                    found = true;
                    entityId = entity.Id;
                    characterId = netId.EntityId;
                    startYaw = pred.Yaw;
                    predX = pred.X;
                    predY = pred.Y;
                    predZ = pred.Z;
                }
            });
            if (!found || characterId == 0)
            {
                reason = "本地玩家实体未就绪";
                return false;
            }

            var netPlan = new TraversalPlan
            {
                // 起点取预测位置而不是渲染 Actor 位置：服务端比较权威位置，插值位置在高速移动时可能超出 StartTolerance。
                StartX = predX,
                StartY = predY,
                StartZ = predZ,
                EndX = request.EndX,
                EndY = request.EndY,
                EndZ = request.EndZ,
                Duration = request.Duration,
                ArcHeight = request.ArcHeight,
                EndYaw = request.EndYaw,
                VerticalProfile = request.VerticalProfile,
                ArcProfile = request.ArcProfile,
                LandOnSupport = request.LandOnSupport,
            };

            var reject = TraversalMath.Validate(netPlan, netPlan.StartX, netPlan.StartY, netPlan.StartZ, new TraversalLimits());
            if (reject != TraversalRejectReason.None)
            {
                reason = "计划非法：" + reject
                    + $" start=({netPlan.StartX:F2},{netPlan.StartY:F2},{netPlan.StartZ:F2})"
                    + $" end=({netPlan.EndX:F2},{netPlan.EndY:F2},{netPlan.EndZ:F2})"
                    + $" dur={netPlan.Duration:F2} arc={netPlan.ArcHeight:F2}";
                return false;
            }

            if (!sim.BeginLocalTraversal(entityId, netPlan, startYaw))
            {
                reason = "本地已有进行中的翻越";
                return false;
            }

            var sender = game.GuardSyncSender;
            if (sender == null)
            {
                sim.CancelLocalTraversal(entityId);
                reason = "未连接同步通道";
                return false;
            }

            _localSim = sim;
            _localEntityId = entityId;
            _pendingCharacterId = characterId;
            _pendingClientTick = sim.CurrentClientTick;

            if (!_subscribed)
            {
                sim.LocalTraversalFinished += OnLocalTraversalFinished;
                sim.LocalTraversalCancelled += OnLocalTraversalCancelled;
                _subscribed = true;
            }

            var packet = new TraversalRequestPacket
            {
                CharacterId = characterId,
                ClientTick = _pendingClientTick,
                StartX = netPlan.StartX,
                StartY = netPlan.StartY,
                StartZ = netPlan.StartZ,
                EndX = netPlan.EndX,
                EndY = netPlan.EndY,
                EndZ = netPlan.EndZ,
                Duration = netPlan.Duration,
                ArcHeight = netPlan.ArcHeight,
                EndYaw = netPlan.EndYaw,
                CurveVersion = TraversalMath.Version,
                VerticalProfile = netPlan.VerticalProfile,
                ArcProfile = netPlan.ArcProfile,
                LandOnSupport = netPlan.LandOnSupport,
            };
            _ = sender.SendLocalAsync(packet, characterId);
            return true;
        }

        public void Cancel()
        {
            _localSim?.CancelLocalTraversal(_localEntityId);
        }

        /// <summary>由 HundunWorldGame 从 SyncPacketMessageHandler 转发权威裁决回执。</summary>
        public void HandleAuthorityResult(TraversalResultPacket result)
        {
            if (result == null)
                return;
            if (_pendingCharacterId == 0 || result.CharacterId != _pendingCharacterId)
                return;
            if (result.ClientTick != _pendingClientTick)
                return;

            if (!result.Accepted)
                _localSim?.CancelLocalTraversal(_localEntityId);

            ResultReceived?.Invoke(new GaspTraversalResult
            {
                Accepted = result.Accepted,
                Status = (byte)result.Status,
                EndX = result.EndX,
                EndY = result.EndY,
                EndZ = result.EndZ,
                ServerTick = result.ServerTick,
                ClientTick = result.ClientTick,
                CharacterId = result.CharacterId,
            });
        }

        private void OnLocalTraversalFinished(int entityId)
        {
            if (entityId != _localEntityId)
                return;
            Finished?.Invoke();
        }

        private void OnLocalTraversalCancelled(int entityId)
        {
            if (entityId != _localEntityId)
                return;
            Cancelled?.Invoke();
        }

        public override void OnDestroy()
        {
            if (_subscribed && _localSim != null)
            {
                _localSim.LocalTraversalFinished -= OnLocalTraversalFinished;
                _localSim.LocalTraversalCancelled -= OnLocalTraversalCancelled;
                _subscribed = false;
            }
            _localSim = null;
            base.OnDestroy();
        }
    }
}
