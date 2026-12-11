using System.Collections.Generic;
using System.Threading.Tasks;
using FlaxEngine;
using HundunWorld.Game.Network.MessageHandlers;
using HundunWorld.Game.PCG;
using Weather.Runtime;

namespace HundunWorld.Game.Planet;

/// <summary>Game 侧区域事实 → Weather 插件的适配与自动引导。</summary>
public sealed class WorldWeatherRuntimeBootstrap : Script
{
    private float _timer;
    private long _lastRequestedRegion;
    private float _calibrationTimer;
    private RegionWeatherPcgBridge? _pcgBridge;
    private float _noSnapshotSeconds;
    private bool _loggedNoSnapshot;
    private bool _loggedQueryFailure;
    /// <summary>仅显式离线调试场景开启；普通联网重连/迁移空窗不得伪造 RegionId=1。</summary>
    [Serialize] public bool EnableLocalDebugWhenNoOwner;

    /// <summary>无权威区域时用独立预览区域驱动镜头（不驱动 PCG、不联网），便于离线观察时间与天气变化。</summary>
    [Serialize] public bool EnablePreviewWhenNoAuthority = true;

    public override void OnStart()
    {
        var director = EnsureDirector();
        long owner = PlanetRegionWatches.OwnerRegionId;
        if (owner <= 0)
        {
            if (EnableLocalDebugWhenNoOwner && !director.LocalDebugMode) director.EnableLocalMode();
            else if (EnablePreviewWhenNoAuthority && !director.LocalDebugMode && !director.PreviewMode)
                director.EnablePreviewMode();
        }
        EnsurePcgBridge();
        FlaxEngine.Debug.Log(
            $"[WorldWeather] bootstrap ready owner={owner} " +
            $"mode={(director.LocalDebugMode ? "local" : director.PreviewMode ? "preview" : "online")} " +
            $"effects={(director.Effects != null)}");
    }

    public override void OnUpdate()
    {
        _timer += Time.DeltaTime;
        if (_timer < 1f) return;
        _timer = 0;

        var director = EnsureDirector();
        EnsurePcgBridge();
        long region = PlanetRegionWatches.OwnerRegionId;
        if (region <= 0)
        {
            if (EnableLocalDebugWhenNoOwner && !director.LocalDebugMode) director.EnableLocalMode();
            else if (!director.LocalDebugMode && EnablePreviewWhenNoAuthority && !director.PreviewMode)
                director.EnablePreviewMode();

            // 本地模式/预览必须保留自己的驱动缓存；只有真正无钟可走时才清理全部旧区域。
            if (director.LocalDebugMode)
            {
                director.RetainSubscribedRegions(new HashSet<long> { director.LocalRegionId });
            }
            else if (director.PreviewMode)
            {
                director.RetainSubscribedRegions(new HashSet<long> { WeatherDirector.PreviewRegionId });
            }
            else
            {
                var disconnected = new HashSet<long>();
                foreach (var removed in director.RetainSubscribedRegions(disconnected))
                    _pcgBridge?.CancelRegion(removed);
            }
            return;
        }

        // 有 Owner 但长时间没有权威快照（服务器未启动/网关不可用/查询失败）时，
        // 用独立预览区域兜底驱动镜头，保证 World 场景仍能看到时间与天气变化；
        // 快照到达后立即切回权威状态，不向 PCG 提供预览区域。
        bool hasSnapshot = director.Cache[region] != null;
        if (hasSnapshot)
        {
            _noSnapshotSeconds = 0;
            if (director.PreviewMode) director.DisablePreviewMode();
        }
        else
        {
            _noSnapshotSeconds += 1f;
            if (EnablePreviewWhenNoAuthority && !director.LocalDebugMode && !director.PreviewMode && _noSnapshotSeconds >= 3f)
            {
                director.EnablePreviewMode();
                if (!_loggedNoSnapshot)
                {
                    FlaxEngine.Debug.LogWarning(
                        $"[WorldWeather] 区域 {region} 在 3 秒内未取得权威快照，已启用离线预览；快照到达后自动切回。");
                    _loggedNoSnapshot = true;
                }
            }
        }

        if (director.LocalDebugMode) director.SetLocalMode(false);
        if (hasSnapshot || !director.PreviewMode)
        {
            if (director.Cache.OwnerRegionId != region)
            {
                director.SetOwnerRegion(region);
                _lastRequestedRegion = 0;
            }
        }

        var allowed = new HashSet<long> { region };
        var subscribed = PlanetRegionWatches.SubscribedRegionIds;
        if (subscribed != null)
        {
            foreach (var id in subscribed)
            {
                if (id > 0) allowed.Add(id);
            }
        }
        // 预览期间保留预览缓存；PCG 仍会因 Owner 存在而拒绝预览区域。
        if (director.PreviewMode) allowed.Add(WeatherDirector.PreviewRegionId);

        foreach (var removed in director.RetainSubscribedRegions(allowed))
            _pcgBridge?.CancelRegion(removed);

        _calibrationTimer += 1f;
        bool calibrate = _calibrationTimer >= 30f;
        if (calibrate) _calibrationTimer = 0;

        if (_lastRequestedRegion != region || !hasSnapshot || calibrate)
        {
            _lastRequestedRegion = region;
            _ = QueryOwnerAsync(region);
        }

        foreach (var id in allowed)
        {
            if (id != region && id != WeatherDirector.PreviewRegionId && director.Cache[id] == null)
                _ = WeatherClientBridge.QueryAsync(id);
        }
    }

    private async Task QueryOwnerAsync(long region)
    {
        bool sent = await WeatherClientBridge.QueryAsync(region);
        if (sent || _loggedQueryFailure) return;
        _loggedQueryFailure = true;
        FlaxEngine.Debug.LogWarning(
            "[WorldWeather] 区域快照查询未能发送（网络未连接或会话不可用）；当前使用本地预览，恢复连接后自动校准。");
    }

    private WeatherDirector EnsureDirector()
    {
        var director = WeatherDirector.Instance;
        if (director == null)
        {
            var actor = new EmptyActor { Name = "WorldWeatherDirector", Parent = Actor };
            director = actor.AddScript<WeatherDirector>();
        }

        // 即使导演已存在，也补齐缺失的效果组件，避免只有环境参数而没有降水表现。
        if (director.Effects == null)
        {
            var parent = director.Actor ?? Actor;
            var effectsActor = new EmptyActor { Name = "WorldWeatherEffects", Parent = parent };
            director.Effects = effectsActor.AddScript<WeatherEffects>();
        }
        director.Effects.Configure(director.SoundVolume, director.MaxParticles, true);
        return director;
    }

    private void EnsurePcgBridge()
    {
        if (_pcgBridge != null) return;
        var existing = SeasonForestDemo.Instance?.Actor?.GetScript<RegionWeatherPcgBridge>();
        if (existing != null)
        {
            _pcgBridge = existing;
            return;
        }

        var actor = new EmptyActor { Name = "RegionWeatherPCGBridge", Parent = Actor };
        _pcgBridge = actor.AddScript<RegionWeatherPcgBridge>();
    }
}
