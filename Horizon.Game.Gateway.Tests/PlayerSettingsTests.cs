using System.Text.Json;
using Horizon.Game.Core.Handlers;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using MemoryPack;
using Xunit;

namespace Horizon.Game.Gateway.Tests.Contract;

public class PlayerSettingsTests
{
    [Fact]
    public void DefaultSnapshot_MatchesLocalDefaults()
    {
        var settings = new PlayerSettingsData();

        Assert.Equal(2, settings.QualityPreset);
        Assert.Equal(1920, settings.ResolutionWidth);
        Assert.Equal(1080, settings.ResolutionHeight);
        Assert.Equal(60, settings.TargetFPS);
        Assert.True(settings.VSync);
        Assert.True(settings.DepthOfField);
        Assert.False(settings.DynamicLighting);
        Assert.True(settings.UiAnimations);
        Assert.Equal(0.7f, settings.BGMVolume);
        Assert.Equal(3, settings.MaxTrackedQuests);
        Assert.Equal("normal", settings.ChatFontSize);
    }

    [Fact]
    public void SyncMessage_MemoryPack_RoundTripsAllSettingsAndAccountFacts()
    {
        var original = new PlayerSettingsSyncMessage
        {
            CharacterId = 8823,
            SnapshotRequest = false,
            Success = true,
            Message = "设置已保存",
            Settings = new PlayerSettingsData
            {
                QualityPreset = 3,
                ResolutionWidth = 2560,
                ResolutionHeight = 1440,
                TargetFPS = 144,
                MasterVolume = 0.25f,
                DynamicLighting = true,
                UiAnimations = false,
                MaxTrackedQuests = 5,
                ChatFontSize = "large",
                AllowWhispers = false,
            },
            Account = new PlayerSettingsAccountInfo
            {
                CharacterId = 8823,
                CharacterName = "沈砚秋",
                UserId = 1640,
                ServerId = 7,
                ZoneId = 19,
                PhoneBound = true,
                EmailBound = false,
                RealNameVerified = true,
            },
        };

        var restored = MemoryPackSerializer.Deserialize<PlayerSettingsSyncMessage>(
            MemoryPackSerializer.Serialize(original))!;

        Assert.Equal(MessageType.PlayerSettingsSync, restored.Type);
        Assert.Equal(ServiceType.Game, restored.Service);
        Assert.Equal(original.CharacterId, restored.CharacterId);
        Assert.Equal(original.Success, restored.Success);
        Assert.Equal(original.Message, restored.Message);
        Assert.Equal(3, restored.Settings.QualityPreset);
        Assert.Equal(2560, restored.Settings.ResolutionWidth);
        Assert.Equal(1440, restored.Settings.ResolutionHeight);
        Assert.Equal(144, restored.Settings.TargetFPS);
        Assert.Equal(0.25f, restored.Settings.MasterVolume);
        Assert.True(restored.Settings.DynamicLighting);
        Assert.False(restored.Settings.UiAnimations);
        Assert.Equal(5, restored.Settings.MaxTrackedQuests);
        Assert.Equal("large", restored.Settings.ChatFontSize);
        Assert.False(restored.Settings.AllowWhispers);
        Assert.Equal(original.Account.CharacterId, restored.Account.CharacterId);
        Assert.Equal(original.Account.CharacterName, restored.Account.CharacterName);
        Assert.Equal(original.Account.UserId, restored.Account.UserId);
        Assert.Equal(original.Account.ServerId, restored.Account.ServerId);
        Assert.Equal(original.Account.ZoneId, restored.Account.ZoneId);
        Assert.Equal(original.Account.PhoneBound, restored.Account.PhoneBound);
        Assert.Equal(original.Account.EmailBound, restored.Account.EmailBound);
        Assert.Equal(original.Account.RealNameVerified, restored.Account.RealNameVerified);
    }

    [Fact]
    public void SyncMessage_IsRegisteredUnderStableUnionTag()
    {
        var registration = typeof(MessageUnion)
            .GetCustomAttributes(typeof(MemoryPackUnionAttribute), false)
            .Cast<MemoryPackUnionAttribute>()
            .Single(attribute => attribute.Type == typeof(PlayerSettingsSyncMessage));
        Assert.Equal(265, (int)registration.Tag);
    }

    [Fact]
    public void Normalize_ClampsNumbersAndRejectsNonFiniteFloats()
    {
        var normalized = PlayerSettingsNormalizer.Normalize(new PlayerSettingsData
        {
            QualityPreset = 99,
            ResolutionWidth = 1,
            ResolutionHeight = 99999,
            TargetFPS = 1,
            RenderScale = float.NaN,
            ShadowQuality = -4,
            MasterVolume = 4f,
            MouseSensitivity = float.PositiveInfinity,
            CameraDistance = 0f,
            SkillIndicatorOpacity = -1f,
            PickupQualityFilter = 99,
            MaxTrackedQuests = 0,
            ChatFontSize = "HUGE",
            UIScale = float.NegativeInfinity,
            SubtitleSize = 9f,
        });

        Assert.Equal(3, normalized.QualityPreset);
        Assert.Equal(640, normalized.ResolutionWidth);
        Assert.Equal(4320, normalized.ResolutionHeight);
        Assert.Equal(30, normalized.TargetFPS);
        Assert.Equal(0.5f, normalized.RenderScale);
        Assert.Equal(0, normalized.ShadowQuality);
        Assert.Equal(1f, normalized.MasterVolume);
        Assert.Equal(0.1f, normalized.MouseSensitivity);
        Assert.Equal(3f, normalized.CameraDistance);
        Assert.Equal(0f, normalized.SkillIndicatorOpacity);
        Assert.Equal(5, normalized.PickupQualityFilter);
        Assert.Equal(1, normalized.MaxTrackedQuests);
        Assert.Equal("normal", normalized.ChatFontSize);
        Assert.Equal(0.75f, normalized.UIScale);
        Assert.Equal(1.5f, normalized.SubtitleSize);
    }

    [Fact]
    public void StoredSettingsJson_ReloadsWithoutLosingNewFields()
    {
        var saved = PlayerSettingsNormalizer.Normalize(new PlayerSettingsData
        {
            DepthOfField = false,
            DynamicLighting = true,
            UiAnimations = false,
            VoiceChatEnabled = true,
        });
        var payload = JsonSerializer.Serialize(saved);
        var restored = JsonSerializer.Deserialize<PlayerSettingsData>(payload);

        Assert.NotNull(restored);
        Assert.False(restored.DepthOfField);
        Assert.True(restored.DynamicLighting);
        Assert.False(restored.UiAnimations);
        Assert.True(restored.VoiceChatEnabled);
    }
}
