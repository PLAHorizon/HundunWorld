using System.Collections.Generic;
using System.Threading.Tasks;
using FlaxEngine;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network.Handlers;
using HundunWorld.Game.PCG;

namespace HundunWorld.Game.Network.MessageHandlers;

/// <summary>
/// PCG 实时内容包处理器：只做一次转交，解封与落地都在 <see cref="PcgLiveClientBridge"/>。
/// </summary>
/// <remarks>
/// <para>
/// 与其余客户端处理器一致：继承 <see cref="BaseMessageHandler"/> 即会被 NetworkManager 的
/// 程序集反射扫描自动注册，不必在任何装配表里追加。
/// </para>
/// <para>
/// 这一层刻意不解析内容：<see cref="PcgLivePackWireMessage.TryGetPack"/> 只回答"信封与内容对不对得上"，
/// 世界是否匹配、修订是否前进、签名是否有效由桥里的 <c>PcgLivePackPolicy</c> 裁决。
/// 网络线程只做转交，桥自己把它切到主线程（落地会建 Actor、跑生成）。
/// </para>
/// </remarks>
public sealed class PcgLivePackMessageHandler : BaseMessageHandler
{
    /// <inheritdoc />
    public override List<MessageType> MessageTypes { get; } = new()
    {
        MessageType.PcgLivePack,
    };

    /// <summary>服务端把内容包标注为 <see cref="ServiceType.System"/>，校验按此进行。</summary>
    public override ServiceType ServiceType => ServiceType.System;

    /// <inheritdoc />
    public override async Task HandleAsync(HorizonMessagePacket message)
    {
        if (message?.Body == null)
        {
            Debug.LogWarning("[PcgLivePack] 收到空消息体");
            return;
        }

        if (message.Body is not PcgLivePackWireMessage wire)
        {
            Debug.LogWarning($"[PcgLivePack] 未知的消息体类型: {message.Body.GetType().Name}");
            return;
        }

        Debug.Log($"[PcgLivePack] 收到内容包 rev={wire.Revision} pack={wire.PackId}" +
                  (wire.Snapshot ? "（整包快照）" : "（增量）") +
                  $"，原文 {wire.Payload?.Length ?? 0} 字符");

        // 解封 + 授权 + 落地全在桥里；它保证失败时只是"这一包没落地"，而不是半版生效。
        PcgLiveClientBridge.OnWireReceived(wire);

        await Task.CompletedTask;
    }
}
