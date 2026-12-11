using FlaxEngine;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network.Handlers;
using HundunWorld.Game.PCG;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ManagedHundunWorld.Network.Handlers
{
    /// <summary>
    /// PCG 场景文档下发处理器：只做一次转交，落地逻辑在 <see cref="PcgSceneClientBridge"/>。
    /// </summary>
    /// <remarks>
    /// 与其余客户端处理器一致：继承 <see cref="BaseMessageHandler"/> 即会被 NetworkManager 的
    /// 程序集反射扫描自动注册，无需在任何装配表里追加。
    /// </remarks>
    public class PcgSceneMessageHandler : BaseMessageHandler
    {
        public override List<MessageType> MessageTypes => new List<MessageType>
        {
            MessageType.PcgSceneUpdate
        };

        // 服务端 PcgSceneUpdateMessage 标注为 ServiceType.System，ValidateMessage 会按此校验。
        public override ServiceType ServiceType => ServiceType.System;

        public PcgSceneMessageHandler() : base(MessageType.PcgSceneUpdate)
        {
        }

        public override async Task HandleAsync(HorizonMessagePacket message)
        {
            if (message?.Body == null)
            {
                Debug.LogWarning("[PcgSceneMessageHandler] 收到空消息体");
                return;
            }

            if (message.Body is PcgSceneUpdateMessage update)
            {
                Debug.Log($"[PcgSceneMessageHandler] 收到场景文档 #{update.Revision}" +
                          (update.RegionId != 0 ? $"（区域 {update.RegionId}）" : string.Empty) +
                          (update.IsSnapshot ? "（补发）" : "（广播）") +
                          $"，{update.Document?.Length ?? 0} 字符");

                // 网络线程 → 主线程（落地会建 Actor / 跑生成 / 改采样器）。
                // 区域文档走区域运行时（改星球高度场），整场景文档仍走原来的桥（改 PCG 体积）。
                if (update.RegionId != 0)
                    RegionContentRuntime.OnUpdateReceived(update);
                else
                    PcgSceneClientBridge.OnUpdateReceived(update);
            }
            else
            {
                Debug.LogWarning($"[PcgSceneMessageHandler] 未知的消息体类型: {message.Body.GetType().Name}");
            }

            await Task.CompletedTask;
        }
    }
}
