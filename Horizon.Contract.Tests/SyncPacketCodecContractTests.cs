using System;
using Horizon.Game.Message.Sync;
using Horizon.Game.Message.Sync.Components;

namespace Horizon.Game.Gateway.Tests.Contract;

/// <summary>
/// 阶段 0.5 — 协议契约测试基线：SyncPacketCodec 全部 16 种包的序列化往返。
/// <para>
/// 契约要点（改动任何一项即破坏协议兼容，需 bump <see cref="SyncProtocolVersion"/>）：
/// 1. 每种包 Encode → Decode 后所有字段逐位一致；
/// 2. 帧头格式固定：[Kind:1][Compression:1][PayloadLength:4][Payload]；
/// 3. Snapshot ≥ 256B 走 LZ4 压缩，其余包永不压缩；
/// 4. 非法帧必须抛出异常（fail-fast），不允许静默降级。
/// </para>
/// </summary>
public class SyncPacketCodecContractTests
{
    private static T Roundtrip<T>(T packet) where T : SyncPacket
    {
        SyncPacketCodec.Encode(packet, out var frame, out var frameLength);
        try
        {
            var decoded = SyncPacketCodec.Decode(frame.AsSpan(0, frameLength));
            Assert.IsType<T>(decoded);
            return (T)decoded!;
        }
        finally
        {
            SyncPacketCodec.ReturnFrame(frame);
        }
    }

    [Fact]
    public void Handshake_Roundtrip_PreservesAllFields()
    {
        var packet = new HandshakePacket
        {
            LocalCharacterId = 10001,
            InitialClientTick = 12345,
            InitialX = 10.5f, InitialY = 20.5f, InitialZ = 0.5f,
            FormulaVersion = 4,
            ShardId = 3,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.Handshake, decoded.Kind);
        Assert.Equal(SyncProtocolVersion.Current, decoded.ProtocolVersion);
        Assert.Equal(packet.LocalCharacterId, decoded.LocalCharacterId);
        Assert.Equal(packet.InitialClientTick, decoded.InitialClientTick);
        Assert.Equal(packet.InitialX, decoded.InitialX);
        Assert.Equal(packet.InitialY, decoded.InitialY);
        Assert.Equal(packet.InitialZ, decoded.InitialZ);
        Assert.Equal(packet.FormulaVersion, decoded.FormulaVersion);
        Assert.Equal(packet.ShardId, decoded.ShardId);
    }

    [Fact]
    public void Input_Roundtrip_PreservesAllFields()
    {
        var packet = new InputPacket
        {
            ClientTick = 777,
            InputBits = 0b1011,
            LookYaw = 1.23f, LookPitch = -0.45f,
            MoveX = 0.7f, MoveY = -0.3f,
            CharacterId = 42,
            PredictedEndX = 1.1f, PredictedEndY = 2.2f, PredictedEndZ = 3.3f,
            MaxSpeed = 6.5f,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.Input, decoded.Kind);
        Assert.Equal(packet.ClientTick, decoded.ClientTick);
        Assert.Equal(packet.InputBits, decoded.InputBits);
        Assert.Equal(packet.LookYaw, decoded.LookYaw);
        Assert.Equal(packet.LookPitch, decoded.LookPitch);
        Assert.Equal(packet.MoveX, decoded.MoveX);
        Assert.Equal(packet.MoveY, decoded.MoveY);
        Assert.Equal(packet.CharacterId, decoded.CharacterId);
        Assert.Equal(packet.PredictedEndX, decoded.PredictedEndX);
        Assert.Equal(packet.PredictedEndY, decoded.PredictedEndY);
        Assert.Equal(packet.PredictedEndZ, decoded.PredictedEndZ);
        Assert.Equal(packet.MaxSpeed, decoded.MaxSpeed);
    }

    [Fact]
    public void Snapshot_SmallBaseline_Roundtrip_WithoutCompression()
    {
        var packet = new SnapshotPacket
        {
            ServerTick = 5000,
            BaselineTick = 0,
            Deltas = new[]
            {
                new EntityDelta { EntityId = 1, Kind = EntityDeltaKind.Spawn,
                    Identity = new NetworkIdentityAuthComponent { NetworkId = 1, EntityType = 0, OwnerId = 9 },
                    Transform = new AuthTransformComponent { X = 0f, Y = 0f, Z = 0f, Yaw = 0f } },
            },
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.Snapshot, decoded.Kind);
        Assert.Equal(packet.ServerTick, decoded.ServerTick);
        Assert.Equal(packet.BaselineTick, decoded.BaselineTick);
        Assert.Single(decoded.Deltas);
        Assert.Equal(EntityDeltaKind.Spawn, decoded.Deltas[0].Kind);
        Assert.Equal(1ul, decoded.Deltas[0].EntityId);
        Assert.Equal(9ul, decoded.Deltas[0].Identity!.Value.OwnerId);
    }

    [Fact]
    public void Snapshot_LargeDelta_IsLz4Compressed_AndRoundtrips()
    {
        var deltas = new EntityDelta[64];
        for (int i = 0; i < deltas.Length; i++)
        {
            deltas[i] = new EntityDelta
            {
                EntityId = (ulong)(i + 1),
                Kind = EntityDeltaKind.Update,
                Transform = new AuthTransformComponent
                {
                    X = i * 1.1f, Y = i * 2.2f, Z = i * 3.3f,
                    Yaw = i * 0.01f, ServerTick = 100 + i,
                },
            };
        }

        var packet = new SnapshotPacket { ServerTick = 9000, BaselineTick = 100, Deltas = deltas };

        SyncPacketCodec.Encode(packet, out var frame, out var frameLength);
        try
        {
            // 帧头压缩标记必须是 LZ4
            Assert.Equal((byte)SyncPacketCodec.CompressionKind.Lz4, frame[1]);

            var decoded = (SnapshotPacket)SyncPacketCodec.Decode(frame.AsSpan(0, frameLength))!;
            Assert.Equal(packet.ServerTick, decoded.ServerTick);
            Assert.Equal(packet.BaselineTick, decoded.BaselineTick);
            Assert.Equal(deltas.Length, decoded.Deltas.Length);
            Assert.Equal(deltas[63].Transform!.Value.X, decoded.Deltas[63].Transform!.Value.X);
            Assert.Equal(deltas[63].EntityId, decoded.Deltas[63].EntityId);
        }
        finally
        {
            SyncPacketCodec.ReturnFrame(frame);
        }
    }

    [Fact]
    public void Event_Roundtrip_PreservesEvents()
    {
        var packet = new EventPacket
        {
            ServerTick = 300,
            Events = new[]
            {
                new SyncEvent { Kind = SyncEventKind.Damage, SourceEntityId = 1, TargetEntityId = 2, IntValue = 120, FloatValue = 1.5f },
                new SyncEvent { Kind = SyncEventKind.Vfx, SourceEntityId = 3, Payload = new byte[] { 0x01, 0x02, 0x03 } },
            },
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.Event, decoded.Kind);
        Assert.Equal(packet.ServerTick, decoded.ServerTick);
        Assert.Equal(2, decoded.Events.Length);
        Assert.Equal(SyncEventKind.Damage, decoded.Events[0].Kind);
        Assert.Equal(120, decoded.Events[0].IntValue);
        Assert.Equal(1.5f, decoded.Events[0].FloatValue);
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03 }, decoded.Events[1].Payload);
    }

    [Fact]
    public void WorldChunkDiff_Roundtrip_PreservesPayload()
    {
        var packet = new WorldChunkDiffPacket
        {
            ChunkMortonKey = 0xABCDEF123456,
            DiffSeqStart = 100, DiffSeqEnd = 120,
            BaselineVersion = 3, WorldPatchVersion = 7,
            Payload = new byte[] { 9, 8, 7, 6, 5 },
            PayloadCompressed = true,
            PayloadType = WorldChunkDiffPayloadType.EntityDelta,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.WorldChunkDiff, decoded.Kind);
        Assert.Equal(packet.ChunkMortonKey, decoded.ChunkMortonKey);
        Assert.Equal(packet.DiffSeqStart, decoded.DiffSeqStart);
        Assert.Equal(packet.DiffSeqEnd, decoded.DiffSeqEnd);
        Assert.Equal(packet.BaselineVersion, decoded.BaselineVersion);
        Assert.Equal(packet.WorldPatchVersion, decoded.WorldPatchVersion);
        Assert.Equal(packet.Payload, decoded.Payload);
        Assert.True(decoded.PayloadCompressed);
        Assert.Equal(WorldChunkDiffPayloadType.EntityDelta, decoded.PayloadType);
    }

    [Fact]
    public void WorldPatchManifest_Roundtrip_PreservesFields()
    {
        var packet = new WorldPatchManifestPacket
        {
            BaselineVersion = 5, WorldPatchVersion = 11,
            ManifestUrl = "https://cdn.example.com/manifest.json",
            ManifestSha256 = "a1b2c3d4e5f6",
            PatchCutoverDiffSeq = 4096,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.WorldPatchManifest, decoded.Kind);
        Assert.Equal(packet.BaselineVersion, decoded.BaselineVersion);
        Assert.Equal(packet.WorldPatchVersion, decoded.WorldPatchVersion);
        Assert.Equal(packet.ManifestUrl, decoded.ManifestUrl);
        Assert.Equal(packet.ManifestSha256, decoded.ManifestSha256);
        Assert.Equal(packet.PatchCutoverDiffSeq, decoded.PatchCutoverDiffSeq);
    }

    [Fact]
    public void InputAck_Roundtrip_PreservesFields()
    {
        var packet = new InputAckPacket
        {
            LastProcessedClientTick = 888,
            ServerTick = 999,
            EchoClientTick = 777,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.InputAck, decoded.Kind);
        Assert.Equal(packet.LastProcessedClientTick, decoded.LastProcessedClientTick);
        Assert.Equal(packet.ServerTick, decoded.ServerTick);
        Assert.Equal(packet.EchoClientTick, decoded.EchoClientTick);
    }

    [Fact]
    public void ReconnectResume_Roundtrip_PreservesFields()
    {
        var packet = new ReconnectResumePacket
        {
            LocalCharacterId = 88,
            LastAppliedSnapshotTick = 12345,
            LastAppliedDiffSeq = 67890,
            BaselineVersion = 4, WorldPatchVersion = 9,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.ReconnectResume, decoded.Kind);
        Assert.Equal(packet.LocalCharacterId, decoded.LocalCharacterId);
        Assert.Equal(packet.LastAppliedSnapshotTick, decoded.LastAppliedSnapshotTick);
        Assert.Equal(packet.LastAppliedDiffSeq, decoded.LastAppliedDiffSeq);
        Assert.Equal(packet.BaselineVersion, decoded.BaselineVersion);
        Assert.Equal(packet.WorldPatchVersion, decoded.WorldPatchVersion);
    }

    [Fact]
    public void InteractionSync_Roundtrip_PreservesFields()
    {
        var packet = new InteractionSyncPacket
        {
            SlotIdx = 2, InteractableId = 1234L, InteractorId = 5678L,
            StateBits = 0b101, ServerTick = 42,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.InteractionSync, decoded.Kind);
        Assert.Equal(packet.SlotIdx, decoded.SlotIdx);
        Assert.Equal(packet.InteractableId, decoded.InteractableId);
        Assert.Equal(packet.InteractorId, decoded.InteractorId);
        Assert.Equal(packet.StateBits, decoded.StateBits);
        Assert.Equal(packet.ServerTick, decoded.ServerTick);
    }

    [Fact]
    public void SceneObjectSync_Roundtrip_PreservesFields()
    {
        var packet = new SceneObjectSyncPacket
        {
            ObjectId = 555, StateBits = 0b011,
            CooldownEndTick = 111, OwnerCharacterId = 222,
            HasTransform = true,
            TransformX = 1.1f, TransformY = 2.2f, TransformZ = 3.3f,
            TransformPitch = 0.1f, TransformYaw = 0.2f, TransformRoll = 0.3f,
            ServerTick = 333,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.SceneObjectSync, decoded.Kind);
        Assert.Equal(packet.ObjectId, decoded.ObjectId);
        Assert.Equal(packet.StateBits, decoded.StateBits);
        Assert.Equal(packet.CooldownEndTick, decoded.CooldownEndTick);
        Assert.Equal(packet.OwnerCharacterId, decoded.OwnerCharacterId);
        Assert.True(decoded.HasTransform);
        Assert.Equal(packet.TransformX, decoded.TransformX);
        Assert.Equal(packet.TransformY, decoded.TransformY);
        Assert.Equal(packet.TransformZ, decoded.TransformZ);
        Assert.Equal(packet.TransformPitch, decoded.TransformPitch);
        Assert.Equal(packet.TransformYaw, decoded.TransformYaw);
        Assert.Equal(packet.TransformRoll, decoded.TransformRoll);
        Assert.Equal(packet.ServerTick, decoded.ServerTick);
    }

    [Fact]
    public void SceneObjectSync_WithoutTransform_Roundtrips()
    {
        var packet = new SceneObjectSyncPacket
        {
            ObjectId = 1, StateBits = 0, HasTransform = false, ServerTick = 1,
        };

        var decoded = Roundtrip(packet);
        Assert.False(decoded.HasTransform);
        Assert.Equal(0f, decoded.TransformX);
    }

    [Fact]
    public void SubscriptionUpdate_Roundtrip_PreservesChunkSets()
    {
        var packet = new SubscriptionUpdatePacket
        {
            AddedChunks = new ulong[] { 1, 2, 3 },
            RemovedChunks = new ulong[] { 4, 5 },
            PositionX = 10f, PositionY = 20f, PositionZ = 30f,
            HasPosition = true,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.SubscriptionUpdate, decoded.Kind);
        Assert.Equal(new ulong[] { 1, 2, 3 }, decoded.AddedChunks);
        Assert.Equal(new ulong[] { 4, 5 }, decoded.RemovedChunks);
        Assert.Equal(10f, decoded.PositionX);
        Assert.Equal(20f, decoded.PositionY);
        Assert.Equal(30f, decoded.PositionZ);
        Assert.True(decoded.HasPosition);
    }

    [Fact]
    public void HandshakeReject_Roundtrip_PreservesFields()
    {
        var packet = new HandshakeRejectPacket
        {
            ServerVersion = 8, MinimumVersion = 5,
            Reason = "Protocol version too old",
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.HandshakeReject, decoded.Kind);
        Assert.Equal(packet.ServerVersion, decoded.ServerVersion);
        Assert.Equal(packet.MinimumVersion, decoded.MinimumVersion);
        Assert.Equal(packet.Reason, decoded.Reason);
    }

    [Fact]
    public void CombatAction_Roundtrip_PreservesFields()
    {
        var packet = new CombatActionPacket
        {
            AttackerId = 11, TargetId = 22,
            ActionKind = CombatActionKind.SkillCast,
            SkillId = 101, ClientTick = 202,
            AttackerYaw = 0.77f,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.CombatAction, decoded.Kind);
        Assert.Equal(packet.AttackerId, decoded.AttackerId);
        Assert.Equal(packet.TargetId, decoded.TargetId);
        Assert.Equal(CombatActionKind.SkillCast, decoded.ActionKind);
        Assert.Equal(packet.SkillId, decoded.SkillId);
        Assert.Equal(packet.ClientTick, decoded.ClientTick);
        Assert.Equal(packet.AttackerYaw, decoded.AttackerYaw);
    }

    [Fact]
    public void Damage_Roundtrip_PreservesFields()
    {
        var packet = new DamagePacket
        {
            AttackerId = 1, TargetId = 2, DamageAmount = 150,
            DamageType = 3, IsCritical = true,
            RemainingHp = 500, MaxHp = 1000, SkillId = 7, ServerTick = 99,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.Damage, decoded.Kind);
        Assert.Equal(packet.AttackerId, decoded.AttackerId);
        Assert.Equal(packet.TargetId, decoded.TargetId);
        Assert.Equal(packet.DamageAmount, decoded.DamageAmount);
        Assert.Equal(packet.DamageType, decoded.DamageType);
        Assert.True(decoded.IsCritical);
        Assert.Equal(packet.RemainingHp, decoded.RemainingHp);
        Assert.Equal(packet.MaxHp, decoded.MaxHp);
        Assert.Equal(packet.SkillId, decoded.SkillId);
        Assert.Equal(packet.ServerTick, decoded.ServerTick);
    }

    [Fact]
    public void Death_Roundtrip_PreservesFields()
    {
        var packet = new DeathPacket
        {
            EntityId = 3, KillerId = 1,
            DeathType = DeathKind.KilledByPlayer,
            RespawnDelaySeconds = 10f, ServerTick = 88,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.Death, decoded.Kind);
        Assert.Equal(packet.EntityId, decoded.EntityId);
        Assert.Equal(packet.KillerId, decoded.KillerId);
        Assert.Equal(DeathKind.KilledByPlayer, decoded.DeathType);
        Assert.Equal(packet.RespawnDelaySeconds, decoded.RespawnDelaySeconds);
        Assert.Equal(packet.ServerTick, decoded.ServerTick);
    }

    [Fact]
    public void BaselineResyncRequest_Roundtrip_PreservesFields()
    {
        var packet = new BaselineResyncRequestPacket
        {
            ExpectedBaselineTick = 4000,
            ClientLastAppliedTick = 3500,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.BaselineResyncRequest, decoded.Kind);
        Assert.Equal(packet.ExpectedBaselineTick, decoded.ExpectedBaselineTick);
        Assert.Equal(packet.ClientLastAppliedTick, decoded.ClientLastAppliedTick);
    }

    // =========================================================================
    // v18：鼠标点击玩法（选中目标 / 点击寻路 / 世界物品宝箱）
    // =========================================================================

    [Fact]
    public void TargetSelect_Roundtrip_PreservesFields()
    {
        var packet = new TargetSelectPacket
        {
            CharacterId = 11, TargetId = 22, TargetKind = 4, ClientTick = 33,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.TargetSelect, decoded.Kind);
        Assert.Equal(packet.CharacterId, decoded.CharacterId);
        Assert.Equal(packet.TargetId, decoded.TargetId);
        Assert.Equal(packet.TargetKind, decoded.TargetKind);
        Assert.Equal(packet.ClientTick, decoded.ClientTick);
    }

    [Fact]
    public void TargetState_Roundtrip_PreservesFields()
    {
        var packet = new TargetStatePacket
        {
            CharacterId = 11, TargetId = 0, TargetKind = 0, ServerTick = 99,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.TargetState, decoded.Kind);
        Assert.Equal(packet.CharacterId, decoded.CharacterId);
        Assert.Equal(0UL, decoded.TargetId);
        Assert.Equal(packet.ServerTick, decoded.ServerTick);
    }

    [Fact]
    public void NavPathRequest_Roundtrip_PreservesFields()
    {
        var packet = new NavPathRequestPacket
        {
            CharacterId = 7, ClientTick = 123, DestX = 1.5f, DestY = 2.5f, DestZ = 3.5f,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.NavPathRequest, decoded.Kind);
        Assert.Equal(packet.CharacterId, decoded.CharacterId);
        Assert.Equal(packet.ClientTick, decoded.ClientTick);
        Assert.Equal(packet.DestX, decoded.DestX);
        Assert.Equal(packet.DestY, decoded.DestY);
        Assert.Equal(packet.DestZ, decoded.DestZ);
    }

    [Fact]
    public void NavPathResult_Roundtrip_PreservesWaypoints()
    {
        var packet = new NavPathResultPacket
        {
            ClientTick = 123,
            ResultCode = NavPathResultCode.Ok,
            Waypoints = new[] { 1f, 2f, 3f, 4f, 5f, 6f },
            ServerTick = 456,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.NavPathResult, decoded.Kind);
        Assert.Equal(packet.ClientTick, decoded.ClientTick);
        Assert.Equal(NavPathResultCode.Ok, decoded.ResultCode);
        Assert.Equal(packet.Waypoints, decoded.Waypoints);
        Assert.Equal(packet.ServerTick, decoded.ServerTick);
    }

    [Fact]
    public void WorldObjectInteract_Roundtrip_PreservesFields()
    {
        var packet = new WorldObjectInteractPacket
        {
            CharacterId = 7, ObjectId = 0x4000000000000001UL,
            ObjectKind = WorldObjectKind.Chest, IntentBits = 0x01, ClientTick = 88,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.WorldObjectInteract, decoded.Kind);
        Assert.Equal(packet.CharacterId, decoded.CharacterId);
        Assert.Equal(packet.ObjectId, decoded.ObjectId);
        Assert.Equal(WorldObjectKind.Chest, decoded.ObjectKind);
        Assert.Equal(packet.IntentBits, decoded.IntentBits);
        Assert.Equal(packet.ClientTick, decoded.ClientTick);
    }

    [Fact]
    public void WorldObjectState_Roundtrip_PreservesFields()
    {
        var packet = new WorldObjectStatePacket
        {
            ObjectId = 0x4000000000000002UL,
            ObjectKind = WorldObjectKind.Item,
            TemplateId = 50001,
            StateBits = SceneObjectStateBits.Opened,
            OwnerCharacterId = 7,
            Removed = true,
            HasTransform = true,
            X = 1f, Y = 2f, Z = 3f, Yaw = 0.5f,
            ServerTick = 321,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.WorldObjectState, decoded.Kind);
        Assert.Equal(packet.ObjectId, decoded.ObjectId);
        Assert.Equal(WorldObjectKind.Item, decoded.ObjectKind);
        Assert.Equal(packet.TemplateId, decoded.TemplateId);
        Assert.Equal(packet.StateBits, decoded.StateBits);
        Assert.Equal(packet.OwnerCharacterId, decoded.OwnerCharacterId);
        Assert.True(decoded.Removed);
        Assert.True(decoded.HasTransform);
        Assert.Equal(packet.X, decoded.X);
        Assert.Equal(packet.Yaw, decoded.Yaw);
        Assert.Equal(packet.ServerTick, decoded.ServerTick);
    }

    [Fact]
    public void EveryPacket_Encodes_ToExpectedFrameHeader()
    {
        var packet = new HandshakePacket { LocalCharacterId = 1 };
        SyncPacketCodec.Encode(packet, out var frame, out var frameLength);
        try
        {
            // 帧头 [0] = Kind, [1] = Compression(None), [2..6) = payload length
            Assert.Equal((byte)SyncPacketKind.Handshake, frame[0]);
            Assert.Equal((byte)SyncPacketCodec.CompressionKind.None, frame[1]);
            Assert.Equal(frameLength - SyncPacketCodec.FrameHeaderSize,
                frame[2] | (frame[3] << 8) | (frame[4] << 16) | (frame[5] << 24));
        }
        finally
        {
            SyncPacketCodec.ReturnFrame(frame);
        }
    }

    [Fact]
    public void Decode_TooShortFrame_Throws()
    {
        var tooShort = new byte[SyncPacketCodec.FrameHeaderSize - 1];
        Assert.Throws<ArgumentException>(() => SyncPacketCodec.Decode(tooShort));
    }

    [Fact]
    public void Decode_CorruptPayloadLength_Throws()
    {
        // 帧头声明 payload 长度远超实际字节数
        var frame = new byte[SyncPacketCodec.FrameHeaderSize + 4];
        frame[0] = (byte)SyncPacketKind.Handshake;
        frame[1] = (byte)SyncPacketCodec.CompressionKind.None;
        frame[5] = 0x7F; // payloadLength = 0x7F000000，远超帧长

        Assert.Throws<ArgumentException>(() => SyncPacketCodec.Decode(frame));
    }

    [Fact]
    public void Decode_UnknownCompressionKind_Throws()
    {
        var payload = MemoryPack.MemoryPackSerializer.Serialize<SyncPacket>(new HandshakePacket());
        var frame = new byte[SyncPacketCodec.FrameHeaderSize + payload.Length];
        frame[0] = (byte)SyncPacketKind.Handshake;
        frame[1] = 0xEE; // 非法压缩标记
        frame[2] = (byte)(payload.Length & 0xFF);
        frame[3] = (byte)((payload.Length >> 8) & 0xFF);
        frame[4] = (byte)((payload.Length >> 16) & 0xFF);
        frame[5] = (byte)((payload.Length >> 24) & 0xFF);
        Buffer.BlockCopy(payload, 0, frame, SyncPacketCodec.FrameHeaderSize, payload.Length);

        Assert.Throws<NotSupportedException>(() => SyncPacketCodec.Decode(frame));
    }

    [Fact]
    public void ProtocolVersion_IsStable_AtCurrent()
    {
        // 契约护栏：当前协议版本与代码库声明一致，任何 schema 变更必须显式 bump
        // v22 = TraversalRequestPacket 追加 LandOnSupport（跨越空隙落点登记支撑）。
        Assert.Equal(22, SyncProtocolVersion.Current);
        Assert.Equal(5, SyncProtocolVersion.MinimumSupported);
        Assert.Equal(4, Horizon.Game.Sim.MovementFormula.FormulaVersion);
    }

    [Fact]
    public void Kind_Enum_And_MemoryPackUnionTags_StayInSync()
    {
        // 契约护栏：SyncPacketKind 与 MemoryPackUnion tag 偏移保持一致
        Assert.Equal(SyncPacketKind.Handshake, (SyncPacketKind)1);
        Assert.Equal(SyncPacketKind.Snapshot, (SyncPacketKind)2);
        Assert.Equal(SyncPacketKind.Input, (SyncPacketKind)3);
        Assert.Equal(SyncPacketKind.Event, (SyncPacketKind)4);
        Assert.Equal(SyncPacketKind.BaselineResyncRequest, (SyncPacketKind)16);
        // v20：快速旅行（union tag = Kind - 1，见 SyncPackets.cs 的 union 列表）
        Assert.Equal(SyncPacketKind.FastTravelRequest, (SyncPacketKind)27);
        Assert.Equal(SyncPacketKind.FastTravelResult, (SyncPacketKind)28);
    }

    [Fact]
    public void FastTravelRequest_Roundtrip_PreservesAllFields()
    {
        var packet = new FastTravelRequestPacket
        {
            CharacterId = 49,
            ClientTick = 1795827738589,
            X = 13697.5f,
            Y = 4.75f,
            Z = 328.5f,
            Yaw = 1.25f,
            PoiTag = "poi.chengdu.xindu",
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.FastTravelRequest, decoded.Kind);
        Assert.Equal(packet.CharacterId, decoded.CharacterId);
        Assert.Equal(packet.ClientTick, decoded.ClientTick);
        Assert.Equal(packet.X, decoded.X);
        Assert.Equal(packet.Y, decoded.Y);
        Assert.Equal(packet.Z, decoded.Z);
        Assert.Equal(packet.Yaw, decoded.Yaw);
        Assert.Equal(packet.PoiTag, decoded.PoiTag);
    }

    [Fact]
    public void FastTravelResult_Roundtrip_PreservesAllFields()
    {
        var packet = new FastTravelResultPacket
        {
            CharacterId = 49,
            ClientTick = 1795827738589,
            Accepted = true,
            X = 13697.5f,
            Y = 4.75f,
            Z = 328.5f,
            Yaw = 1.25f,
            ServerTick = 72390,
        };

        var decoded = Roundtrip(packet);
        Assert.Equal(SyncPacketKind.FastTravelResult, decoded.Kind);
        Assert.Equal(packet.CharacterId, decoded.CharacterId);
        Assert.Equal(packet.ClientTick, decoded.ClientTick);
        Assert.Equal(packet.Accepted, decoded.Accepted);
        Assert.Equal(packet.X, decoded.X);
        Assert.Equal(packet.Y, decoded.Y);
        Assert.Equal(packet.Z, decoded.Z);
        Assert.Equal(packet.Yaw, decoded.Yaw);
        Assert.Equal(packet.ServerTick, decoded.ServerTick);
    }
}
