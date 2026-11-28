using System;
using FlaxEngine;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Core;
using HundunWorld.Game.Services;

namespace HundunWorld.Game.Network
{
    /// <summary>
    /// 账号设置客户端缓存：本地立即应用，服务端回执再归一化回灌。
    /// 回包只写缓存与 <see cref="Revision"/>，页面在主线程轮询版本后刷新。
    /// </summary>
    public sealed class PlayerSettingsClientService
    {
        public static PlayerSettingsClientService Instance { get; } = new PlayerSettingsClientService();

        private readonly object _gate = new object();
        private ManagedHundunWorld.Network.Handlers.PlayerSettingsMessageHandler _handler;
        private PlayerSettingsAccountInfo _account = new PlayerSettingsAccountInfo();
        private PlayerSettingsData _settings = new PlayerSettingsData();
        private PlayerSettingsData _queuedSettings;
        private bool _hasSnapshot;
        private bool _pending;
        private bool _lastSuccess;
        private string _lastMessage = string.Empty;
        private int _revision;

        private PlayerSettingsClientService() { }

        public int Revision { get { lock (_gate) return _revision; } }
        public bool HasSnapshot { get { lock (_gate) return _hasSnapshot; } }
        public bool Pending { get { lock (_gate) return _pending; } }
        public bool LastSuccess { get { lock (_gate) return _lastSuccess; } }
        public string LastMessage { get { lock (_gate) return _lastMessage; } }

        public PlayerSettingsAccountInfo Account
        {
            get
            {
                lock (_gate)
                {
                    return new PlayerSettingsAccountInfo
                    {
                        CharacterId = _account.CharacterId,
                        CharacterName = _account.CharacterName,
                        UserId = _account.UserId,
                        ServerId = _account.ServerId,
                        ZoneId = _account.ZoneId,
                        PhoneBound = _account.PhoneBound,
                        EmailBound = _account.EmailBound,
                        RealNameVerified = _account.RealNameVerified,
                    };
                }
            }
        }

        public void ApplyCachedSettings()
        {
            PlayerSettingsData snapshot;
            lock (_gate)
            {
                if (!_hasSnapshot || !_lastSuccess) return;
                snapshot = _settings;
            }
            ApplyServerSettings(snapshot);
        }

        public void EnsureAttached()
        {
            var nm = HundunWorldGame.Instance?.NetworkManager;
            var handler = nm?.GetHandler<ManagedHundunWorld.Network.Handlers.PlayerSettingsMessageHandler>();
            if (handler == null || ReferenceEquals(handler, _handler)) return;

            if (_handler != null)
                _handler.SettingsSynced -= OnSettingsSynced;

            _handler = handler;
            _handler.SettingsSynced += OnSettingsSynced;
        }

        public bool RequestSnapshot()
        {
            EnsureAttached();
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || game.PlayerId == 0) return false;

            lock (_gate)
            {
                if (_pending) return true;
                _pending = true;
                _lastMessage = "正在同步设置…";
                _revision++;
            }

            _ = nm.SendAsync(new PlayerSettingsSyncMessage
            {
                CharacterId = game.PlayerId,
                SnapshotRequest = true,
            }).ContinueWith(task =>
            {
                if (!task.IsFaulted && task.Result) return;
                lock (_gate)
                {
                    _pending = false;
                    _lastSuccess = false;
                    _lastMessage = "设置同步失败，请检查网络后重试";
                    _revision++;
                }
            }, System.Threading.Tasks.TaskScheduler.Default);
            return true;
        }

        public bool SaveCurrentSettings()
        {
            EnsureAttached();
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || game.PlayerId == 0) return false;

            var settings = CaptureLocalSettings();
            lock (_gate)
            {
                if (_pending)
                {
                    _queuedSettings = settings;
                    return true;
                }
            }
            return SendSave(game.PlayerId, nm, settings);
        }

        private bool SendSave(ulong characterId, NetworkManager nm, PlayerSettingsData settings)
        {
            lock (_gate)
            {
                _pending = true;
                _lastMessage = "正在保存设置…";
                _revision++;
            }

            _ = nm.SendAsync(new PlayerSettingsSyncMessage
            {
                CharacterId = characterId,
                SnapshotRequest = false,
                Settings = settings,
            }).ContinueWith(task =>
            {
                if (!task.IsFaulted && task.Result) return;
                lock (_gate)
                {
                    _pending = false;
                    _queuedSettings = null;
                    _lastSuccess = false;
                    _lastMessage = "设置保存失败，请检查网络后重试";
                    _revision++;
                }
            }, System.Threading.Tasks.TaskScheduler.Default);
            return true;
        }

        private void OnSettingsSynced(PlayerSettingsSyncMessage message)
        {
            if (message == null) return;

            lock (_gate)
            {
                _pending = false;
                _lastSuccess = message.Success;
                _lastMessage = message.Message ?? string.Empty;
                if (message.Account != null)
                    _account = message.Account;

                if (message.Success && message.Settings != null)
                {
                    _settings = message.Settings;
                    _hasSnapshot = true;
                }
                _revision++;
            }

            Debug.Log($"[SETTINGS] sync success={message.Success} request={message.SnapshotRequest} message={message.Message}");

            PlayerSettingsData queued;
            lock (_gate)
            {
                queued = _queuedSettings;
                _queuedSettings = null;
            }

            if (queued != null)
            {
                var game = HundunWorldGame.Instance;
                var nm = game?.NetworkManager;
                if (nm != null && game.PlayerId != 0)
                    SendSave(game.PlayerId, nm, queued);
                else
                {
                    lock (_gate)
                        _queuedSettings = queued;
                }
            }
        }

        private static PlayerSettingsData CaptureLocalSettings()
        {
            var s = GameStateManager.Instance.Settings;
            return new PlayerSettingsData
            {
                QualityPreset = s.QualityPreset,
                ResolutionWidth = s.ResolutionWidth,
                ResolutionHeight = s.ResolutionHeight,
                Fullscreen = s.Fullscreen,
                VSync = s.VSync,
                TargetFPS = s.TargetFPS,
                RenderScale = s.RenderScale,
                ShadowsEnabled = s.ShadowsEnabled,
                ShadowQuality = s.ShadowQuality,
                AntiAliasing = s.AntiAliasing,
                MotionBlur = s.MotionBlur,
                Bloom = s.Bloom,
                DepthOfField = s.DepthOfField,
                DynamicLighting = s.DynamicLighting,
                UiAnimations = s.UiAnimations,
                MasterVolume = s.MasterVolume,
                BGMVolume = s.BGMVolume,
                SFXVolume = s.SFXVolume,
                VoiceVolume = s.VoiceVolume,
                AmbientVolume = s.AmbientVolume,
                UISfxEnabled = s.UISfxEnabled,
                VoiceChatEnabled = s.VoiceChatEnabled,
                MouseSensitivity = s.MouseSensitivity,
                InvertYAxis = s.InvertYAxis,
                CameraDistance = s.CameraDistance,
                ShowDamageNumbers = s.ShowDamageNumbers,
                ShowOtherPlayerEffects = s.ShowOtherPlayerEffects,
                SkillIndicatorOpacity = s.SkillIndicatorOpacity,
                AutoPickup = s.AutoPickup,
                PickupQualityFilter = s.PickupQualityFilter,
                AutoAcceptTeamInvite = s.AutoAcceptTeamInvite,
                ShowQuestTracker = s.ShowQuestTracker,
                MaxTrackedQuests = s.MaxTrackedQuests,
                ChatFontSize = s.ChatFontSize,
                ShowCombatLog = s.ShowCombatLog,
                AllowTradeRequests = s.AllowTradeRequests,
                AllowTeamInvites = s.AllowTeamInvites,
                AllowWhispers = s.AllowWhispers,
                ShowOnlineStatus = s.ShowOnlineStatus,
                UIScale = s.UIScale,
                ColorblindMode = s.ColorblindMode,
                SubtitleSize = s.SubtitleSize,
            };
        }

        private static void ApplyServerSettings(PlayerSettingsData d)
        {
            GameStateManager.Instance.UpdateSettings(s =>
            {
                s.QualityPreset = d.QualityPreset;
                s.ResolutionWidth = d.ResolutionWidth;
                s.ResolutionHeight = d.ResolutionHeight;
                s.Fullscreen = d.Fullscreen;
                s.VSync = d.VSync;
                s.TargetFPS = d.TargetFPS;
                s.RenderScale = d.RenderScale;
                s.ShadowsEnabled = d.ShadowsEnabled;
                s.ShadowQuality = d.ShadowQuality;
                s.AntiAliasing = d.AntiAliasing;
                s.MotionBlur = d.MotionBlur;
                s.Bloom = d.Bloom;
                s.DepthOfField = d.DepthOfField;
                s.DynamicLighting = d.DynamicLighting;
                s.UiAnimations = d.UiAnimations;
                s.MasterVolume = d.MasterVolume;
                s.BGMVolume = d.BGMVolume;
                s.SFXVolume = d.SFXVolume;
                s.VoiceVolume = d.VoiceVolume;
                s.AmbientVolume = d.AmbientVolume;
                s.UISfxEnabled = d.UISfxEnabled;
                s.VoiceChatEnabled = d.VoiceChatEnabled;
                s.MouseSensitivity = d.MouseSensitivity;
                s.InvertYAxis = d.InvertYAxis;
                s.CameraDistance = d.CameraDistance;
                s.ShowDamageNumbers = d.ShowDamageNumbers;
                s.ShowOtherPlayerEffects = d.ShowOtherPlayerEffects;
                s.SkillIndicatorOpacity = d.SkillIndicatorOpacity;
                s.AutoPickup = d.AutoPickup;
                s.PickupQualityFilter = d.PickupQualityFilter;
                s.AutoAcceptTeamInvite = d.AutoAcceptTeamInvite;
                s.ShowQuestTracker = d.ShowQuestTracker;
                s.MaxTrackedQuests = d.MaxTrackedQuests;
                s.ChatFontSize = d.ChatFontSize;
                s.ShowCombatLog = d.ShowCombatLog;
                s.AllowTradeRequests = d.AllowTradeRequests;
                s.AllowTeamInvites = d.AllowTeamInvites;
                s.AllowWhispers = d.AllowWhispers;
                s.ShowOnlineStatus = d.ShowOnlineStatus;
                s.UIScale = d.UIScale;
                s.ColorblindMode = d.ColorblindMode;
                s.SubtitleSize = d.SubtitleSize;
            });

            var config = GameConfigurationService.Instance;
            _ = config.SetMouseSensitivityAsync(d.MouseSensitivity);
            string[] qualityKeys = { "Low", "Medium", "High", "Ultra" };
            int quality = d.QualityPreset < 0 ? 0 : (d.QualityPreset >= qualityKeys.Length ? qualityKeys.Length - 1 : d.QualityPreset);
            _ = config.SetGraphicsQualityAsync(qualityKeys[quality]);
            _ = config.SetResolutionAsync(d.ResolutionWidth, d.ResolutionHeight);
            _ = config.SetVSyncAsync(d.VSync);
            _ = config.SetFrameRateAsync(d.TargetFPS);
        }
    }
}
