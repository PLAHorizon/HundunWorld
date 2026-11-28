using System;
using Horizon.Game.Core;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using MemoryPack;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 2026-11-08 实机卡点离线复现器：客户端 SendAsync 返回 true，但网关对
/// <see cref="PlanetLocalFrameReportMessage"/>（union 262）从不进入 handler，而同链路
/// <see cref="FastTravelRequestMessage"/>（union 226）可达。本组把"pack → 线路帧 → unpack → Body 类型"
/// 在进程内跑一遍，判定丢弃到底发生在序列化/解包层还是路由层。
/// </summary>
public class PlanetLocalFrameWireRoundTripTests
{
    private readonly ITestOutputHelper _out;
    public PlanetLocalFrameWireRoundTripTests(ITestOutputHelper output) => _out = output;

    private static byte[] ClientStyleWireFrame<T>(T message, MessageType type) where T : MessageUnion, INetworkMessage
    {
        // 复刻客户端 HorizonMessageAdapter.CreateHorizonMessage + PackMessage 的线路帧布局：
        // RawData 用具体类型序列化（客户端泛型 T 推导），Body 以 MessageUnion 身份进 packet。
        var packet = new HorizonMessagePacket
        {
            Header = new MessageHeader { MessageType = type, CharacterId = 39 },
            ServiceType = ((INetworkMessage)message).ServiceType,
            Body = message,
            RawData = MemoryPackSerializer.Serialize(message),
        };
        var payload = MemoryPackSerializer.Serialize(packet);
        const int headerLength = 8; // 4 len + 1 type + 1 compress + 2 checksum
        var frame = new byte[headerLength + payload.Length];
        var span = frame.AsSpan();
        BitConverter.TryWriteBytes(span.Slice(0, 4), payload.Length);
        span[4] = (byte)type;
        span[5] = 0;
        BitConverter.TryWriteBytes(span.Slice(6, 2), HorizonProtocol.CalculateChecksum(payload));
        payload.CopyTo(frame, headerLength);
        return frame;
    }

    [Fact]
    public void NewMessage_RoundTrips_ThroughGatewayUnpack()
    {
        var adapter = new HorizonMessageAdapter();
        var msg = new PlanetLocalFrameReportMessage
        {
            EntityId = 39,
            RegionId = 828663030710537302L,
            AnchorX = 0f,
            AnchorY = -871515.6f,
            AnchorZ = 0f,
        };
        var frame = ClientStyleWireFrame(msg, MessageType.PlanetLocalFrameReport);
        var unpacked = adapter.UnpackMessage(frame);
        _out.WriteLine($"unpacked BodyType={unpacked.Body?.GetType().Name ?? "null"} HeaderType={unpacked.Header.MessageType}");
        Assert.IsType<PlanetLocalFrameReportMessage>(unpacked.Body);
        var back = (PlanetLocalFrameReportMessage)unpacked.Body;
        Assert.Equal(828663030710537302L, back.RegionId);
        Assert.Equal(-871515.6f, back.AnchorY);
    }

    [Fact]
    public void Control_FastTravel_RoundTrips_SamePath()
    {
        var adapter = new HorizonMessageAdapter();
        var msg = new FastTravelRequestMessage { EntityId = 39, X = 1f, Y = 2f, Z = 3f, Yaw = 0f };
        var frame = ClientStyleWireFrame(msg, MessageType.FastTravelRequest);
        var unpacked = adapter.UnpackMessage(frame);
        _out.WriteLine($"control BodyType={unpacked.Body?.GetType().Name ?? "null"}");
        Assert.IsType<FastTravelRequestMessage>(unpacked.Body);
    }

    [Fact]
    public void UnionTag_IsPresentInSerializedBody()
    {
        // 直接以 MessageUnion 身份序列化，确认 262 真的进了 union 开关（而不是被生成器漏掉）。
        MessageUnion union = new PlanetLocalFrameReportMessage { EntityId = 39 };
        var bytes = MemoryPackSerializer.Serialize(union);
        var back = MemoryPackSerializer.Deserialize<MessageUnion>(bytes);
        _out.WriteLine($"union roundtrip type={back?.GetType().Name ?? "null"} bytes={bytes.Length}");
        Assert.IsType<PlanetLocalFrameReportMessage>(back);
    }
}