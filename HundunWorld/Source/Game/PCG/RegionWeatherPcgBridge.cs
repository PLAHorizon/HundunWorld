using System;
using System.Collections.Generic;
using FlaxEngine;
using Horizon.Game.Message.Network;
using Horizon.Game.Weather.Contracts.Calendar;
using Horizon.Game.Weather.Contracts.Pcg;
using Horizon.Game.Weather.Contracts.Weather;
using HundunWorld.Game.Planet;
using PCG.Graph;
using PCG.Live;
using PCG.Runtime;
using Weather.Runtime;

namespace HundunWorld.Game.PCG;

/// <summary>
/// 将当前区域天气映射到 PCGVolume。图路径只来自本地绑定，不接受网络指定。
/// </summary>
public sealed class RegionWeatherPcgBridge : Script
{
    [Serializable]
    public sealed class Binding
    {
        public string Id = string.Empty;
        public PCGVolume? Volume;
        public long RegionId;
        public string[] SeasonGraphs = { "forest_spring", "forest_summer", "forest_autumn", "forest_winter" };
        public TermGraphEntry[] SolarTermGraphs = Array.Empty<TermGraphEntry>();
        public WeatherGraphEntry[] WeatherPhaseGraphs = Array.Empty<WeatherGraphEntry>();
        public string[] GrowthStageTerms = Array.Empty<string>();
        public ParameterEntry[] GenerationFloatParameters = Array.Empty<ParameterEntry>();
        public int Seed = 20261204;
        public int StreamCellsPerRequest = 1;
        public bool RebuildOnStart = true;
        public string LastFingerprint = string.Empty;
    }

    [Serializable]
    public sealed class TermGraphEntry
    {
        public SolarTerm Term;
        public string Graph = string.Empty;
    }

    [Serializable]
    public sealed class WeatherGraphEntry
    {
        public WeatherEcologyPhase Phase;
        public string Graph = string.Empty;
    }

    [Serializable]
    public sealed class ParameterEntry
    {
        public string Name = string.Empty;
        public float Value;
    }

    [Serialize] public Binding[] Bindings = Array.Empty<Binding>();
    [Serialize] public int MaxRebuildsPerFrame = 1;
    /// <summary>每帧用于 PCG 重建/续跑的时间预算（毫秒）；与条数预算共同限制卡顿。</summary>
    [Serialize] public int MaxMillisecondsPerFrame = 4;
    /// <summary>连续天气值（积雪/风力）改了暴露参数之后，至少隔这么久才重跑一次生成。</summary>
    [Serialize] public float MaterialRebuildSeconds = 3f;

    public WeatherRebuildQueue Queue { get; } = new();
    public string LastError { get; private set; } = string.Empty;

    /// <summary>当前场景中的活动桥接；供诊断页读取，不参与区域真值。</summary>
    public static RegionWeatherPcgBridge? Active { get; private set; }

    private WeatherDirector? _director;
    private float _autoBindTimer;
    private float _evaluationTimer;
    private readonly Dictionary<long, RegionEnvironmentSnapshot> _latestByRegion = new();
    private long _lastOwnerRegion;
    private readonly Dictionary<string, (int Season, int Term, int Phase, float Temperature, float Humidity, float Snow, float Wind)> _materialValues = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (RegionEnvironmentSnapshot Environment, string Fingerprint)> _activeTargets = new(StringComparer.Ordinal);
    private readonly HashSet<string> _streaming = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _failedFingerprints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _streamingAttempts = new(StringComparer.Ordinal);
    // 图里没有声明的参数只警告一次；连续天气值每秒一变，不节流就会把日志刷满。
    private readonly HashSet<string> _unexposedParameterWarned = new(StringComparer.Ordinal);
    // 上一次真正写进体积的参数签名；没变就不再重建数组，也不动别人的覆盖。
    private readonly Dictionary<string, string> _overrideSignatures = new(StringComparer.Ordinal);
    private readonly List<PCGParameterOverride> _overrideBuffer = new(16);
    private int _appliedWeatherParameterCount;
    private string _unexposedParameterSummary = string.Empty;
    // 连续天气值改了槽位 ⇒ 需要重跑一次生成；但那些值每秒都在变，所以要按 MaterialRebuildSeconds 节流。
    private readonly HashSet<string> _materialDirty = new(StringComparer.Ordinal);
    private readonly Dictionary<string, float> _materialRebuiltAt = new(StringComparer.Ordinal);
    // 粗粒度的"真的变了"：积雪跨 5%、风速跨 5 m/s 才算一次；否则无风的日子里每秒的一点抖动
    // 也会让整片林子每 3 秒重掷一次，那比不联动还费。
    private readonly Dictionary<string, string> _materialDirtySignatures = new(StringComparer.Ordinal);

    /// <summary>本桥管理的天气/生长参数名；合并覆盖时这些名字归本桥，其余一律保留。</summary>
    private static readonly string[] WeatherParameterNames =
    {
        "Season", "SolarTermIndex", "GrowthStage", "WeatherEcologyPhase",
        "Temperature", "Humidity", "SnowCover", "WindStrength",
    };

    public override void OnStart()
    {
        Active = this;

        // 插件不能反向引用游戏层：把"哪些参数名归天气桥"交给场景导演，
        // 它重放文档时就不会拿旧参数把天气值盖掉。委托读静态 Active，不捕获本实例。
        PCGSceneDirector.ExternalParameterOwner ??= (volume, name) =>
            Active?.OwnsParameter(volume, name) ?? false;
        _director = WeatherDirector.Instance;
        if (_director != null) _director.RegionalEnvironmentChanged += OnEnvironment;
        Queue.MaxItemsPerFrame = MaxRebuildsPerFrame;
        TryAutoBindSeasonForest();
    }

    public override void OnUpdate()
    {
        // 检视面板里改预算应当立刻生效，而不是等下一次脚本重启。
        int itemsPerFrame = Math.Max(1, MaxRebuildsPerFrame);
        if (Queue.MaxItemsPerFrame != itemsPerFrame) Queue.MaxItemsPerFrame = itemsPerFrame;

        _autoBindTimer += Time.DeltaTime;
        if (_autoBindTimer > 2f)
        {
            _autoBindTimer = 0;
            TryAutoBindSeasonForest();
        }

        if (_director == null)
        {
            _director = WeatherDirector.Instance;
            if (_director != null) _director.RegionalEnvironmentChanged += OnEnvironment;
        }

        long owner = WeatherDirector.Instance?.Cache.OwnerRegionId ?? 0;
        if (owner != _lastOwnerRegion)
        {
            if (_lastOwnerRegion > 0) CancelOwnerFollowingRegion(_lastOwnerRegion);
            _lastOwnerRegion = owner;
        }

        _evaluationTimer += Time.DeltaTime;
        if (_evaluationTimer >= 1f)
        {
            _evaluationTimer = 0;
            foreach (var environment in _latestByRegion.Values)
                EvaluateMappings(environment);
            FlushMaterialRebuilds();
        }

        int streamingBudget = Math.Max(1, MaxRebuildsPerFrame);
        long frameStart = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var binding in Bindings)
        {
            if (streamingBudget <= 0) break;
            if (ElapsedMilliseconds(frameStart) >= MaxMillisecondsPerFrame) break;
            if (binding?.Volume == null || !_streaming.Contains(binding.Id)) continue;
            // 结构由线上内容包接管的体积，流式窗口归线上桥；这里再推一次会和它互相推翻。
            if (PCGLiveVolumeRegistry.IsLiveDriven(binding.Volume)) { _streaming.Remove(binding.Id); continue; }
            if (!_activeTargets.TryGetValue(binding.Id, out var target) || !IsRegionAllowed(binding, target.Environment.RegionId))
            {
                _streaming.Remove(binding.Id);
                continue;
            }

            try
            {
                binding.Volume.StreamCellsPerRequest = Math.Max(1, binding.StreamCellsPerRequest);
                var camera = Camera.MainCamera;
                if (camera != null)
                {
                    binding.Volume.StreamCenter = camera.Position;
                    // 未配置 StreamFollowTarget/外部 viewer source 时，相机是唯一可用观察者；
                    // 否则 UpdateStreaming 会因 viewers.Count==0 永远返回 false。
                    if (binding.Volume.StreamFollowTarget == null && binding.Volume.StreamViewerSource == null)
                        binding.Volume.StreamFollowTarget = camera;
                }
                bool requested = binding.Volume.UpdateStreaming();
                if (requested) streamingBudget--;
                if (binding.Volume.LastDeferredCells <= 0)
                {
                    _streaming.Remove(binding.Id);
                    binding.LastFingerprint = target.Fingerprint;
                    _failedFingerprints.Remove(binding.Id);
                    _streamingAttempts.Remove(binding.Id);
                    Debug.Log($"[WeatherPCG] region={target.Environment.RegionId} binding={binding.Id} 分块窗口完成 actors={binding.Volume.GeneratedActorCount}");
                }
            }
            catch (Exception ex)
            {
                _streaming.Remove(binding.Id);
                int attempts = _streamingAttempts.TryGetValue(binding.Id, out var n) ? n + 1 : 1;
                _streamingAttempts[binding.Id] = attempts;
                LastError = $"{binding.Id}: {ex.Message}";
                if (attempts < Math.Max(1, Queue.MaxAttempts))
                {
                    // 续跑异常不直接丢弃目标：按同一目标指纹重新入队，由 Generate 路径重试。
                    Queue.Enqueue(binding.Id, target.Environment, target.Fingerprint);
                }
                else
                {
                    _failedFingerprints[binding.Id] = target.Fingerprint;
                    Debug.LogWarning($"[WeatherPCG] {binding.Id} 分块续跑进入死信：{ex.Message}");
                }
                Debug.LogWarning($"[WeatherPCG] {binding.Id} 分块续跑失败(attempt={attempts})：{ex.Message}");
            }
        }

        // 逐条出队并检查时间预算：超预算时剩余任务留在队列，下帧继续，不丢任务。
        while (ElapsedMilliseconds(frameStart) < Math.Max(1, MaxMillisecondsPerFrame))
        {
            var batch = Queue.DequeueBatch(1);
            if (batch.Count == 0) break;
            var item = batch[0];
            var binding = Find(item.BindingId);
            if (binding?.Volume == null) continue;
            // 线上内容接管后，天气桥不再为这个体积换图/重掷；参数仍由 ApplyMaterialParameters 写。
            if (PCGLiveVolumeRegistry.IsLiveDriven(binding.Volume))
            {
                Queue.CancelBinding(binding.Id);
                _streaming.Remove(binding.Id);
                _activeTargets.Remove(binding.Id);
                continue;
            }
            // 出队后若同一绑定又收到新阶段，旧任务立即作废，不能覆盖最新目标。
            if (!Queue.IsCurrent(item) || !IsRegionAllowed(binding, item.RegionId)) continue;

            try
            {
                ApplyParameters(binding, item.Environment);
                ApplyMaterialParameters(binding, item.Environment);
                binding.Volume.GraphPath = CreateMapping(binding).ResolveGraphPath(item.Environment);
                binding.Volume.Seed = binding.Seed;
                binding.Volume.InvalidateCompilation();
                bool ok = binding.Volume.Generate();
                if (!ok) throw new InvalidOperationException("PCG Generate 返回 false（图缺失、编译失败或体积为空）。");
                // 生成之后图就编译好了，哪些参数真的存在已经可查：立刻按新的认知重排一次覆盖，
                // 把图没声明的名字去掉，免得它们跟着每次重建反复报 unknown override。
                ApplyMaterialParameters(binding, item.Environment, force: true);
                if (Queue.IsCurrent(item))
                {
                    if (binding.Volume.LastDeferredCells > 0)
                    {
                        _activeTargets[binding.Id] = (item.Environment, item.Fingerprint);
                        _streaming.Add(binding.Id);
                    }
                    else
                    {
                        binding.LastFingerprint = item.Fingerprint;
                        _failedFingerprints.Remove(binding.Id);
                    }
                }
                Debug.Log($"[WeatherPCG] region={item.RegionId} binding={binding.Id} graph={binding.Volume.GraphPath} fingerprint={item.Fingerprint} actors={binding.Volume.GeneratedActorCount}");
            }
            catch (Exception ex)
            {
                LastError = $"{binding.Id}: {ex.Message}";
                bool retry = Queue.RequeueAfterFailure(item, ex.Message);
                if (!retry) _failedFingerprints[binding.Id] = item.Fingerprint;
                Debug.LogWarning($"[WeatherPCG] region={item.RegionId} binding={binding.Id} 重建失败(retry={retry})：{ex.Message}");
            }
        }
    }

    private static double ElapsedMilliseconds(long startTimestamp)
        => (System.Diagnostics.Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 /
           System.Diagnostics.Stopwatch.Frequency;

    private void OnEnvironment(RegionEnvironmentSnapshot env)
    {
        // 每区最新环境单独保存；映射/指纹评估降为 1 Hz，避免每帧分配参数数组和字符串。
        _latestByRegion[env.RegionId] = env;
    }

    private void EvaluateMappings(RegionEnvironmentSnapshot env)
    {
        if (Bindings == null) return;
        for (int i = 0; i < Bindings.Length; i++)
        {
            var b = Bindings[i];
            if (b?.Volume == null) continue;
            // RegionId=0 只跟随当前 Owner；不能被邻区环境逐个评估，否则一个体积会在 A/B 间反复排队。
            long effectiveRegion = b.RegionId == 0 ? WeatherDirector.Instance?.Cache.OwnerRegionId ?? 0 : b.RegionId;
            if (effectiveRegion <= 0 || effectiveRegion != env.RegionId || !IsRegionAllowed(b, env.RegionId)) continue;

            try
            {
                ApplyMaterialParameters(b, env);

                // 图与流式窗口归线上内容包时，这里的评估只负责把天气参数写进去，不再排图重建。
                if (PCGLiveVolumeRegistry.IsLiveDriven(b.Volume)) continue;

                // 一秒一次评估：映射只建一次，图与指纹共用，别把同一份映射造两遍。
                var mapping = CreateMapping(b);
                string graph = mapping.ResolveGraphPath(env);
                string fingerprint = mapping.CreateFingerprint(env, graph).ToStableString();

                if (_activeTargets.TryGetValue(b.Id, out var active) && active.Fingerprint == fingerprint)
                    continue;
                if (_failedFingerprints.TryGetValue(b.Id, out var failed) && failed == fingerprint)
                    continue;

                if (string.IsNullOrEmpty(b.LastFingerprint))
                {
                    // 即使 RebuildOnStart=false，也只有现有图/种子/生成参数确实匹配时才能视为已完成；
                    // 否则自动接管的 Demo 可能停留在旧季节图，却被错误标记为最新目标。
                    bool existingMatches = !b.RebuildOnStart &&
                        string.Equals(b.Volume.GraphPath, graph, StringComparison.OrdinalIgnoreCase) &&
                        b.Volume.Seed == b.Seed;
                    if (!existingMatches) Queue.Enqueue(b.Id, env, fingerprint);
                    else b.LastFingerprint = fingerprint;
                }
                else if (b.LastFingerprint != fingerprint)
                {
                    Queue.Enqueue(b.Id, env, fingerprint);
                }
            }
            catch (Exception ex)
            {
                LastError = $"{b.Id}: {ex.Message}";
                Debug.LogWarning($"[WeatherPCG] 绑定 {b.Id} 映射失败：{ex.Message}");
            }
        }
    }

    private static PcgWeatherMapping CreateMapping(Binding b)
    {
        var mapping = new PcgWeatherMapping
        {
            SeasonGraphs = b.SeasonGraphs,
            Seed = b.Seed,
        };
        foreach (var x in b.SolarTermGraphs ?? Array.Empty<TermGraphEntry>())
            if (!string.IsNullOrWhiteSpace(x.Graph)) mapping.SolarTermGraphs[x.Term] = x.Graph;
        foreach (var x in b.WeatherPhaseGraphs ?? Array.Empty<WeatherGraphEntry>())
            if (!string.IsNullOrWhiteSpace(x.Graph)) mapping.WeatherPhaseGraphs[x.Phase] = x.Graph;
        foreach (var termName in b.GrowthStageTerms ?? Array.Empty<string>())
            if (Enum.TryParse<SolarTerm>(termName, true, out var term)) mapping.GrowthStageTerms.Add(term);
        foreach (var p in b.GenerationFloatParameters ?? Array.Empty<ParameterEntry>())
            if (!string.IsNullOrWhiteSpace(p.Name)) mapping.GenerationFloatParameters[p.Name] = p.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        return mapping;
    }

    private void ApplyMaterialParameters(Binding b, RegionEnvironmentSnapshot env, bool force = false)
    {
        float temperature = (float)Math.Round(env.TemperatureCelsius, 2);
        float humidity = (float)Math.Round(env.Humidity, 3);
        float snow = (float)Math.Round(env.SnowAmount, 3);
        float wind = (float)Math.Round(env.WindSpeed, 2);
        int season = (int)env.Season;
        int term = env.SolarTermIndex;
        int phase = (int)env.EcologyPhase;
        if (!force && _materialValues.TryGetValue(b.Id, out var old) &&
            old.Season == season && old.Term == term && old.Phase == phase &&
            old.Temperature == temperature && old.Humidity == humidity && old.Snow == snow && old.Wind == wind)
            return;

        _materialValues[b.Id] = (season, term, phase, temperature, humidity, snow, wind);

        // 先保留不归本桥管的覆盖：场景文档（PCGSceneDirector）与手配参数写的是同一个字段，
        // 整体替换会把它们悄无声息地抹掉。
        _overrideBuffer.Clear();
        var existing = b.Volume!.ParameterOverrides;
        for (int i = 0; existing != null && i < existing.Length; i++)
        {
            var item = existing[i];
            if (string.IsNullOrEmpty(item.ParameterName)) continue;
            if (IsOwnedParameter(b, item.ParameterName)) continue;
            _overrideBuffer.Add(item);
        }

        // 只下发图里真的声明过的参数：发一堆没人接的名字，只会换来每次生成的 unknown override 警告。
        int applied = 0;
        applied += AddIfExposed(b, "Season", (int)env.Season);
        applied += AddIfExposed(b, "SolarTermIndex", env.SolarTermIndex);
        applied += AddIfExposed(b, "GrowthStage", env.SolarTermIndex);
        applied += AddIfExposed(b, "WeatherEcologyPhase", (int)env.EcologyPhase);
        applied += AddIfExposed(b, "Temperature", temperature);
        applied += AddIfExposed(b, "Humidity", humidity);
        applied += AddIfExposed(b, "SnowCover", snow);
        applied += AddIfExposed(b, "WindStrength", wind);

        // 绑定的生成参数是**手写的**槽位值（"这块地密度 0.5"），不是天气量，所以不过映射：
        // 它跟场景文档、检查器里填的数属于同一类，而天气值才处在参数自己的量纲里。
        foreach (var p in b.GenerationFloatParameters ?? Array.Empty<ParameterEntry>())
            if (!string.IsNullOrWhiteSpace(p.Name)) applied += AddIfExposed(b, p.Name, p.Value, false);

        _appliedWeatherParameterCount = applied;

        // 签名没变就不重写数组：否则每秒一个新数组，体积的分区缓存还会误以为参数变了。
        string signature = SignatureOf(_overrideBuffer);
        bool known = _overrideSignatures.TryGetValue(b.Id, out var last);
        string coarse = $"{Math.Round(snow * 20f)}|{Math.Round(wind / 5f)}";
        bool coarseChanged = !_materialDirtySignatures.TryGetValue(b.Id, out var coarseLast) ||
                             !string.Equals(coarseLast, coarse, StringComparison.Ordinal);
        _materialDirtySignatures[b.Id] = coarse;

        if (!known || !string.Equals(last, signature, StringComparison.Ordinal))
        {
            _overrideSignatures[b.Id] = signature;
            b.Volume.ParameterOverrides = applied == 0 && _overrideBuffer.Count == 0
                ? Array.Empty<PCGParameterOverride>()
                : _overrideBuffer.ToArray();

            // 环境指纹刻意不含连续值，所以"雪更厚了"本身不会触发重建；不在这里补一刀，
            // 覆盖写进去了、林子还是上一次的那片。force 是生成之后的整理，那时刚跑过，不必再排。
            if (known && !force && coarseChanged) _materialDirty.Add(b.Id);
        }

        // 线上内容包接管的体积自己配流式窗口，天气桥只写参数，不碰这两项。
        if (!PCGLiveVolumeRegistry.IsLiveDriven(b.Volume))
        {
            b.Volume.StreamCellsPerRequest = Math.Max(0, b.StreamCellsPerRequest);
            if (b.Volume.Partitioned && b.StreamCellsPerRequest > 0)
            {
                b.Volume.Streaming = true;
                var camera = Camera.MainCamera;
                if (camera != null) b.Volume.StreamCenter = camera.Position;
            }
        }
    }

    /// <summary>
    /// 把"连续天气值改了槽位"兑现成一次真正的重建，并按 <see cref="MaterialRebuildSeconds"/> 节流。
    /// </summary>
    /// <remarks>
    /// 不节流的话积雪每秒都在变，队列里就永远是"重掷整片林子"，那比天气不驱动生成还糟。
    /// 排队时用的是**当前**的指纹：执行到这一项时会拿当时的环境重算覆盖，所以排进来的总是最新值。
    /// </remarks>
    private void FlushMaterialRebuilds()
    {
        if (_materialDirty.Count == 0) return;

        float now = Time.UnscaledGameTime;
        float interval = Math.Max(1f, MaterialRebuildSeconds);

        foreach (var id in new List<string>(_materialDirty))
        {
            var binding = Find(id);
            if (binding?.Volume == null)
            {
                _materialDirty.Remove(id);
                continue;
            }

            if (PCGLiveVolumeRegistry.IsLiveDriven(binding.Volume))
            {
                _materialDirty.Remove(id);
                continue;
            }

            long region = binding.RegionId == 0
                ? WeatherDirector.Instance?.Cache.OwnerRegionId ?? 0
                : binding.RegionId;

            if (region <= 0 || !IsRegionAllowed(binding, region) ||
                !_latestByRegion.TryGetValue(region, out var environment))
                continue;

            if (_materialRebuiltAt.TryGetValue(id, out float rebuiltAt) && now - rebuiltAt < interval)
                continue;

            // 与上一次成功的目标同指纹：队列只拦"还在队里"的同指纹，所以这里能排上队；
            // 生成完 LastFingerprint 仍是同一个值，评估那一路也不会因此循环排队。
            var mapping = CreateMapping(binding);
            string graph = mapping.ResolveGraphPath(environment);
            string fingerprint = mapping.CreateFingerprint(environment, graph).ToStableString();

            if (Queue.Enqueue(id, environment, fingerprint))
                _materialRebuiltAt[id] = now;

            _materialDirty.Remove(id);
        }
    }

    /// <summary>
    /// 这个名字对某个体积是否归天气桥。线上内容合并覆盖时用它决定"要不要让位"。
    /// </summary>
    public bool OwnsParameter(PCGVolume? volume, string name)
    {
        if (volume == null || string.IsNullOrEmpty(name) || Bindings == null)
            return false;

        for (int i = 0; i < Bindings.Length; i++)
        {
            var binding = Bindings[i];
            if (binding?.Volume != null && ReferenceEquals(binding.Volume, volume) &&
                IsOwnedParameter(binding, name))
                return true;
        }

        return false;
    }

    /// <summary>这个名字是否归本桥所有（天气值 + 绑定自己的生成参数）。</summary>
    private static bool IsOwnedParameter(Binding b, string name)
    {
        for (int i = 0; i < WeatherParameterNames.Length; i++)
            if (string.Equals(WeatherParameterNames[i], name, StringComparison.Ordinal)) return true;
        foreach (var p in b.GenerationFloatParameters ?? Array.Empty<ParameterEntry>())
            if (!string.IsNullOrWhiteSpace(p.Name) && string.Equals(p.Name, name, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>把一条天气值加进待写入覆盖；图里没有这个参数就不发，并只警告一次。</summary>
    /// <param name="applyMap">
    /// 这个值是否处在参数自己的量纲里（天气值）。为 true 时体积那边会先套定义上的 map；
    /// 手写的槽位值传 false，否则作者填的密度会被当成积雪输入再换算一次。
    /// </param>
    private int AddIfExposed(Binding b, string name, float value, bool applyMap = true)
    {
        if (!b.Volume!.IsParameterExposed(name))
        {
            if (_unexposedParameterWarned.Add(name))
            {
                Debug.LogWarning(
                    $"[WeatherPCG] 绑定 {b.Id} 的图没有暴露参数 {name}：该天气值不会改变生成结果。" +
                    "要在 PCG 图里把对应槽位标为 exposed 后才会生效。");
            }
            return 0;
        }

        _overrideBuffer.Add(P(name, value, applyMap));
        return 1;
    }

    private static string SignatureOf(List<PCGParameterOverride> overrides)
    {
        if (overrides.Count == 0) return string.Empty;
        var builder = new System.Text.StringBuilder(overrides.Count * 24);
        for (int i = 0; i < overrides.Count; i++)
            builder.Append(overrides[i].ParameterName).Append('=').Append(overrides[i].Value).Append(';');
        return builder.ToString();
    }

    private static void ApplyParameters(Binding b, RegionEnvironmentSnapshot env)
    {
        b.Volume!.StreamCellsPerRequest = Math.Max(0, b.StreamCellsPerRequest);
    }

    private static PCGParameterOverride P(string name, float value, bool applyMap) => new()
    {
        ParameterName = name,
        Value = PCGParameterValue.FromFloat(value),
        ApplyMap = applyMap,
    };

    private void TryAutoBindSeasonForest()
    {
        var demo = SeasonForestDemo.Instance;
        var volume = demo == null ? null : demo.GetPrivateVolumeForWeatherBridge();
        if (volume == null) return;
        if (Bindings == null) Bindings = Array.Empty<Binding>();
        foreach (var existing in Bindings)
            if (ReferenceEquals(existing?.Volume, volume)) return;

        Array.Resize(ref Bindings, Bindings.Length + 1);
        Bindings[^1] = new Binding
        {
            Id = "season_forest",
            Volume = volume,
            RegionId = 0,
            Seed = 20261204,
            RebuildOnStart = false,
            // 季图是基底；只有真的下雪/暴风雪、起暴风雨的那段时间才换成天气期图，
            // 于是"全态天气"不再只体现在光与雾上，林子本身也跟着变。
            WeatherPhaseGraphs = new[]
            {
                new WeatherGraphEntry { Phase = WeatherEcologyPhase.SnowCover, Graph = "forest_snow" },
                new WeatherGraphEntry { Phase = WeatherEcologyPhase.Blizzard, Graph = "forest_snow" },
                new WeatherGraphEntry { Phase = WeatherEcologyPhase.Storm, Graph = "forest_storm" },
                new WeatherGraphEntry { Phase = WeatherEcologyPhase.ThunderWind, Graph = "forest_storm" },
                new WeatherGraphEntry { Phase = WeatherEcologyPhase.Hail, Graph = "forest_storm" },
            },
        };
        Debug.Log("[WeatherPCG] 已自动接管 SeasonForestDemo 体积，区域节气/天气生态映射开始生效（含雪压/风暴天气期图）。");
    }

    private static bool IsRegionAllowed(Binding binding, long regionId)
    {
        if (regionId <= 0) return false;
        long owner = PlanetRegionWatches.OwnerRegionId;
        if (owner <= 0)
            return WeatherDirector.Instance?.LocalDebugMode == true &&
                   (binding.RegionId == 0 || binding.RegionId == regionId);

        // 跟随 Owner 的绑定绝不接受邻区任务；固定 Region 则必须仍在 Owner/邻区订阅集中。
        if (binding.RegionId == 0) return owner == regionId;
        if (binding.RegionId != regionId) return false;
        if (owner == regionId) return true;
        var subscribed = PlanetRegionWatches.SubscribedRegionIds;
        if (subscribed != null)
        {
            for (int i = 0; i < subscribed.Length; i++)
                if (subscribed[i] == regionId) return true;
        }
        return false;
    }

    public void CancelRegion(long regionId)
    {
        if (regionId <= 0) return;
        Queue.CancelRegion(regionId);
        var stale = new List<string>();
        foreach (var pair in _activeTargets)
            if (pair.Value.Environment.RegionId == regionId) stale.Add(pair.Key);
        foreach (var id in stale)
        {
            _activeTargets.Remove(id);
            _streaming.Remove(id);
            _failedFingerprints.Remove(id);
        }
        foreach (var binding in Bindings ?? Array.Empty<Binding>())
        {
            if (binding == null) continue;
            bool followsOwner = binding.RegionId == 0 && WeatherDirector.Instance?.Cache.OwnerRegionId == regionId;
            if (binding.RegionId == regionId || followsOwner)
            {
                Queue.CancelBinding(binding.Id);
                _streaming.Remove(binding.Id);
                _activeTargets.Remove(binding.Id);
            }
        }
        _latestByRegion.Remove(regionId);
    }

    private void CancelOwnerFollowingRegion(long regionId)
    {
        if (Bindings == null) return;
        foreach (var b in Bindings)
        {
            if (b is not { RegionId: 0 }) continue;
            Queue.CancelBinding(b.Id);
            _streaming.Remove(b.Id);
            _activeTargets.Remove(b.Id);
            _failedFingerprints.Remove(b.Id);
            // 保留旧 LastFingerprint；新指纹含 RegionId，会在下次评估时自然触发新区重建。
        }
        _latestByRegion.Remove(regionId);
    }

    private Binding? Find(string id)
    {
        if (Bindings == null) return null;
        for (int i = 0; i < Bindings.Length; i++) if (Bindings[i]?.Id == id) return Bindings[i];
        return null;
    }

    public static RegionWeatherPcgBridge? FindForVolume(PCGVolume volume)
    {
        var actors = Level.GetActors<Actor>();
        if (actors == null) return null;
        for (int i = 0; i < actors.Length; i++)
        {
            var bridge = actors[i]?.GetScript<RegionWeatherPcgBridge>();
            if (bridge == null) continue;
            if (bridge.Bindings == null) return bridge;
            foreach (var b in bridge.Bindings)
                if (ReferenceEquals(b?.Volume, volume)) return bridge;
        }
        return null;
    }

        /// <summary>是否还有未完成的天气驱动重建（队列待处理，或分块流送仍在续跑）。过场加载就绪判定用。</summary>
        public bool HasPendingWork => Queue.Count > 0 || _streaming.Count > 0;

        public string Describe() => $"queue={Queue.Describe()}; lastError={LastError}";

    /// <summary>把 PCG 队列、预算与失败状态追加到诊断页行列表。</summary>
    public void AppendDiagnostics(List<string> lines)
    {
        if (lines == null) return;
        lines.Add($"[PCG] 绑定={Bindings?.Length ?? 0} 队列={Queue.Count} 死信={Queue.DeadLetterCount} 流式={_streaming.Count} 失败指纹={_failedFingerprints.Count}");
        lines.Add($"[PCG] 每帧条数={MaxRebuildsPerFrame} 时间预算={MaxMillisecondsPerFrame}ms 最新环境={_latestByRegion.Count} 活动目标={_activeTargets.Count}");
        lines.Add($"[PCG/天气参数] 已下发={_appliedWeatherParameterCount} 图未暴露={(_unexposedParameterWarned.Count == 0 ? "无" : string.Join(",", _unexposedParameterWarned))}");
        if (Queue.Count > 0) lines.Add($"[PCG] 队列：{Queue.Describe()}");
        if (!string.IsNullOrEmpty(LastError)) lines.Add($"[PCG] 最后错误：{LastError}");
    }

    public override void OnDestroy()
    {
        if (ReferenceEquals(Active, this)) Active = null;
        if (_director != null) _director.RegionalEnvironmentChanged -= OnEnvironment;
        Queue.Clear();
        base.OnDestroy();
    }
}
