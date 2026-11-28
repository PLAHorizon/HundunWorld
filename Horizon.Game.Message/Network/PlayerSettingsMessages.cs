using System;
using Horizon.Game.Message.Enums;
using MemoryPack;
using Orleans;

namespace Horizon.Game.Message.Network
{
    /// <summary>账号级游戏设置快照。所有偏好由服务端归一化后落库，客户端按回执收敛。</summary>
    [MemoryPackable]
    [GenerateSerializer]
    [Serializable]
    public partial class PlayerSettingsData
    {
        [MemoryPackOrder(0)] [Id(0)] public int SchemaVersion { get; set; } = 1;

        // 画面显示
        [MemoryPackOrder(1)] [Id(1)] public int QualityPreset { get; set; } = 2;
        [MemoryPackOrder(2)] [Id(2)] public int ResolutionWidth { get; set; } = 1920;
        [MemoryPackOrder(3)] [Id(3)] public int ResolutionHeight { get; set; } = 1080;
        [MemoryPackOrder(4)] [Id(4)] public bool Fullscreen { get; set; } = true;
        [MemoryPackOrder(5)] [Id(5)] public bool VSync { get; set; } = true;
        [MemoryPackOrder(6)] [Id(6)] public int TargetFPS { get; set; } = 60;
        [MemoryPackOrder(7)] [Id(7)] public float RenderScale { get; set; } = 1f;
        [MemoryPackOrder(8)] [Id(8)] public bool ShadowsEnabled { get; set; } = true;
        [MemoryPackOrder(9)] [Id(9)] public int ShadowQuality { get; set; } = 2;
        [MemoryPackOrder(10)] [Id(10)] public bool AntiAliasing { get; set; } = true;
        [MemoryPackOrder(11)] [Id(11)] public bool MotionBlur { get; set; }
        [MemoryPackOrder(12)] [Id(12)] public bool Bloom { get; set; } = true;
        [MemoryPackOrder(13)] [Id(13)] public bool DepthOfField { get; set; } = true;
        [MemoryPackOrder(14)] [Id(14)] public bool DynamicLighting { get; set; }
        [MemoryPackOrder(15)] [Id(15)] public bool UiAnimations { get; set; } = true;

        // 声音音效
        [MemoryPackOrder(16)] [Id(16)] public float MasterVolume { get; set; } = 1f;
        [MemoryPackOrder(17)] [Id(17)] public float BGMVolume { get; set; } = 0.7f;
        [MemoryPackOrder(18)] [Id(18)] public float SFXVolume { get; set; } = 0.8f;
        [MemoryPackOrder(19)] [Id(19)] public float VoiceVolume { get; set; } = 0.9f;
        [MemoryPackOrder(20)] [Id(20)] public float AmbientVolume { get; set; } = 0.6f;
        [MemoryPackOrder(21)] [Id(21)] public bool UISfxEnabled { get; set; } = true;
        [MemoryPackOrder(22)] [Id(22)] public bool VoiceChatEnabled { get; set; }

        // 操作控制
        [MemoryPackOrder(23)] [Id(23)] public float MouseSensitivity { get; set; } = 1f;
        [MemoryPackOrder(24)] [Id(24)] public bool InvertYAxis { get; set; }
        [MemoryPackOrder(25)] [Id(25)] public float CameraDistance { get; set; } = 8f;
        [MemoryPackOrder(26)] [Id(26)] public bool ShowDamageNumbers { get; set; } = true;
        [MemoryPackOrder(27)] [Id(27)] public bool ShowOtherPlayerEffects { get; set; } = true;
        [MemoryPackOrder(28)] [Id(28)] public float SkillIndicatorOpacity { get; set; } = 0.8f;

        // 游戏玩法
        [MemoryPackOrder(29)] [Id(29)] public bool AutoPickup { get; set; } = true;
        [MemoryPackOrder(30)] [Id(30)] public int PickupQualityFilter { get; set; }
        [MemoryPackOrder(31)] [Id(31)] public bool AutoAcceptTeamInvite { get; set; }
        [MemoryPackOrder(32)] [Id(32)] public bool ShowQuestTracker { get; set; } = true;
        [MemoryPackOrder(33)] [Id(33)] public int MaxTrackedQuests { get; set; } = 3;
        [MemoryPackOrder(34)] [Id(34)] public string ChatFontSize { get; set; } = "normal";
        [MemoryPackOrder(35)] [Id(35)] public bool ShowCombatLog { get; set; } = true;

        // 隐私账户
        [MemoryPackOrder(36)] [Id(36)] public bool AllowTradeRequests { get; set; } = true;
        [MemoryPackOrder(37)] [Id(37)] public bool AllowTeamInvites { get; set; } = true;
        [MemoryPackOrder(38)] [Id(38)] public bool AllowWhispers { get; set; } = true;
        [MemoryPackOrder(39)] [Id(39)] public bool ShowOnlineStatus { get; set; } = true;

        // 可访问性
        [MemoryPackOrder(40)] [Id(40)] public float UIScale { get; set; } = 1f;
        [MemoryPackOrder(41)] [Id(41)] public bool ColorblindMode { get; set; }
        [MemoryPackOrder(42)] [Id(42)] public float SubtitleSize { get; set; } = 1f;
    }

    /// <summary>设置页右侧账号面板所需的服务端事实；不向客户端下发手机号/邮箱正文。</summary>
    [MemoryPackable]
    [GenerateSerializer]
    [Serializable]
    public partial class PlayerSettingsAccountInfo
    {
        [MemoryPackOrder(0)] [Id(0)] public ulong CharacterId { get; set; }
        [MemoryPackOrder(1)] [Id(1)] public string CharacterName { get; set; } = string.Empty;
        [MemoryPackOrder(2)] [Id(2)] public long UserId { get; set; }
        [MemoryPackOrder(3)] [Id(3)] public int ServerId { get; set; }
        [MemoryPackOrder(4)] [Id(4)] public int ZoneId { get; set; }
        [MemoryPackOrder(5)] [Id(5)] public bool PhoneBound { get; set; }
        [MemoryPackOrder(6)] [Id(6)] public bool EmailBound { get; set; }
        [MemoryPackOrder(7)] [Id(7)] public bool RealNameVerified { get; set; }
    }

    /// <summary>账号设置同步。SnapshotRequest=true 为拉取，否则提交 Settings 全量终态。</summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(265, ServiceType.Game)]
    public partial class PlayerSettingsSyncMessage : MessageUnion, INetworkMessage
    {
        public PlayerSettingsSyncMessage()
        {
            base.Type = MessageType.PlayerSettingsSync;
            base.ServiceType = ServiceType.Game;
        }

        [MemoryPackOrder(0)] [Id(0)] public ulong CharacterId { get; set; }
        [MemoryPackOrder(1)] [Id(1)] public bool SnapshotRequest { get; set; }
        [MemoryPackOrder(2)] [Id(2)] public PlayerSettingsData Settings { get; set; } = new();
        [MemoryPackOrder(3)] [Id(3)] public bool Success { get; set; }
        [MemoryPackOrder(4)] [Id(4)] public string Message { get; set; } = string.Empty;
        [MemoryPackOrder(5)] [Id(5)] public PlayerSettingsAccountInfo Account { get; set; } = new();
        [MemoryPackOrder(6)] [Id(6)] public MessageType Type { get; set; } = MessageType.PlayerSettingsSync;
        [MemoryPackOrder(7)] [Id(7)] public ServiceType Service { get; set; } = ServiceType.Game;
    }
}
