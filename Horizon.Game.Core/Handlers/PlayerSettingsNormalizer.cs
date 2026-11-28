using Horizon.Game.Message.Network;

namespace Horizon.Game.Core.Handlers
{
    /// <summary>账号设置的服务端归一化规则；保存与读取共用同一份终态。</summary>
    public static class PlayerSettingsNormalizer
    {
        public static PlayerSettingsData Normalize(PlayerSettingsData? source)
        {
            var s = source ?? new PlayerSettingsData();
            return new PlayerSettingsData
            {
                SchemaVersion = 1,
                QualityPreset = ClampInt(s.QualityPreset, 0, 3),
                ResolutionWidth = ClampInt(s.ResolutionWidth, 640, 7680),
                ResolutionHeight = ClampInt(s.ResolutionHeight, 480, 4320),
                Fullscreen = s.Fullscreen,
                VSync = s.VSync,
                TargetFPS = ClampInt(s.TargetFPS, 30, 240),
                RenderScale = ClampFloat(s.RenderScale, 0.5f, 2f),
                ShadowsEnabled = s.ShadowsEnabled,
                ShadowQuality = ClampInt(s.ShadowQuality, 0, 4),
                AntiAliasing = s.AntiAliasing,
                MotionBlur = s.MotionBlur,
                Bloom = s.Bloom,
                DepthOfField = s.DepthOfField,
                DynamicLighting = s.DynamicLighting,
                UiAnimations = s.UiAnimations,
                MasterVolume = ClampFloat(s.MasterVolume, 0f, 1f),
                BGMVolume = ClampFloat(s.BGMVolume, 0f, 1f),
                SFXVolume = ClampFloat(s.SFXVolume, 0f, 1f),
                VoiceVolume = ClampFloat(s.VoiceVolume, 0f, 1f),
                AmbientVolume = ClampFloat(s.AmbientVolume, 0f, 1f),
                UISfxEnabled = s.UISfxEnabled,
                VoiceChatEnabled = s.VoiceChatEnabled,
                MouseSensitivity = ClampFloat(s.MouseSensitivity, 0.1f, 5f),
                InvertYAxis = s.InvertYAxis,
                CameraDistance = ClampFloat(s.CameraDistance, 3f, 20f),
                ShowDamageNumbers = s.ShowDamageNumbers,
                ShowOtherPlayerEffects = s.ShowOtherPlayerEffects,
                SkillIndicatorOpacity = ClampFloat(s.SkillIndicatorOpacity, 0f, 1f),
                AutoPickup = s.AutoPickup,
                PickupQualityFilter = ClampInt(s.PickupQualityFilter, 0, 5),
                AutoAcceptTeamInvite = s.AutoAcceptTeamInvite,
                ShowQuestTracker = s.ShowQuestTracker,
                MaxTrackedQuests = ClampInt(s.MaxTrackedQuests, 1, 10),
                ChatFontSize = s.ChatFontSize is "small" or "large" ? s.ChatFontSize : "normal",
                ShowCombatLog = s.ShowCombatLog,
                AllowTradeRequests = s.AllowTradeRequests,
                AllowTeamInvites = s.AllowTeamInvites,
                AllowWhispers = s.AllowWhispers,
                ShowOnlineStatus = s.ShowOnlineStatus,
                UIScale = ClampFloat(s.UIScale, 0.75f, 1.5f),
                ColorblindMode = s.ColorblindMode,
                SubtitleSize = ClampFloat(s.SubtitleSize, 0.75f, 1.5f),
            };
        }

        private static int ClampInt(int value, int min, int max)
            => value < min ? min : (value > max ? max : value);

        private static float ClampFloat(float value, float min, float max)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return min;
            return value < min ? min : (value > max ? max : value);
        }
    }
}
