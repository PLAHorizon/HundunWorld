using System;
using System.Collections.Generic;
using FlaxEngine;
using Horizon.Game.Weather.Contracts.Weather;

namespace Weather.Runtime;

/// <summary>
/// 可替换天气资源绑定。ParticleSystem/AudioClip 均来自项目资产；
/// 未配置时只记录一次缺失并停用对应效果，不生成假资源。
/// </summary>
[Serializable]
public sealed class WeatherEffectBinding
{
    public WeatherKind Kind;
    public ParticleSystem? Precipitation;
    public AudioClip? AmbientLoop;
    public AudioClip? Thunder;

    /// <summary>该粒子来自共享系统而非本天气专属资产（诊断用）。</summary>
    public bool SharedParticle;
}

/// <summary>
/// 当前区域降水与环境声。降水粒子按世界格点重锚，闪电在触发瞬间落到世界坐标后不再跟随镜头；
/// 只有覆盖窗口的选取参考相机，视觉对象本身不挂在相机变换下。
/// </summary>
public sealed class WeatherEffects : Script
{
    [Serialize] public WeatherEffectBinding[] Bindings = Array.Empty<WeatherEffectBinding>();
    /// <summary>旧相机跟随距离，仅为场景序列化兼容保留；当前实现已不再跟随相机。</summary>
    [Serialize] public float FollowDistanceCm = 1800;
    [Serialize] public float LightningMinIntervalSeconds = 7;
    [Serialize] public float LightningMaxIntervalSeconds = 18;
    [Serialize] public float MasterVolume = .35f;
    [Serialize] public int MaxActiveParticles = 4000;
    [Serialize] public bool EnableLightning = true;

    /// <summary>闪电在观察者周围的水平落点范围（米）。只用于触发瞬间选点。</summary>
    [Serialize] public float LightningMinDistanceMeters = 55f;
    [Serialize] public float LightningMaxDistanceMeters = 140f;
    /// <summary>闪电光源相对相机高度（米）；它是世界高度，不随镜头旋转改变。</summary>
    [Serialize] public float LightningHeightAboveCameraMeters = 35f;
    [Serialize] public float LightningBoltLengthMeters = 90f;
    [Serialize] public float LightningBoltJitterMeters = 8f;
    [Serialize] public float LightningRadiusMeters = 120f;
    [Serialize] public float LightningBrightness = 8f;
    [Serialize] public float LightningFlashSeconds = .18f;
    /// <summary>闪电粒子系统；留空则按 LightningParticleContentPath 自动加载，最终回退到共享天气粒子。</summary>
    [Serialize] public ParticleSystem? LightningParticleSystem;
    [Serialize] public string LightningParticleContentPath = "Content/Materials/Particle System.flax";
    /// <summary>每个折线节点瞬时喷出的粒子数；只在闪击触发瞬间生成，不持续发射。</summary>
    [Serialize] public int LightningParticlesPerNode = 6;
    /// <summary>闪电粒子播放速度，越大衰减越快。</summary>
    [Serialize] public float LightningParticleSimulationSpeed = 3.5f;

    /// <summary>降水粒子发射器的世界锚点重基参数：只在玩家离开当前覆盖块时才整体迁移。</summary>
    [Serialize] public float ParticleAnchorHeightOffsetCm = 600f;
    [Serialize] public float ParticleAnchorCellMeters = 15f;
    [Serialize] public float ParticleAnchorVerticalRebaseMeters = 18f;

    /// <summary>按约定路径自动加载粒子/音频，显式 Bindings 优先。</summary>
    [Serialize] public bool AutoBindFromContent = true;
    [Serialize] public string ParticleContentFolder = "Content/Weather/Particles";
    [Serialize] public string AudioContentFolder = "Content/Weather/Audio";

    /// <summary>缺少逐天气粒子时使用的共享粒子系统；项目内已有默认 Particle System 资产。</summary>
    [Serialize] public string SharedParticleContentPath = "Content/Materials/Particle System.flax";

    /// <summary>没有绑定粒子资产时，用调试线段绘制雨雪，保证天气变化可见。</summary>
    [Serialize] public bool UseProceduralPrecipitation = true;

    /// <summary>
    /// 程序化降水的滴数上限。覆盖面积由 <see cref="CoverageRadiusMeters"/> 决定，
    /// 预算不够时只放宽中远场格距，绝不为了省性能把范围缩回去。
    /// 默认 1800：默认视距（约 100 m）下三层都能跑基准格距（近 1.25 m / 中 2.8 m / 远 6.5 m）。
    /// </summary>
    [Serialize] public int ProceduralMaxDrops = 1800;

    /// <summary>降水覆盖半径（米）。≤0 表示跟随相机远裁剪面，即"铺满当前视距"。</summary>
    [Serialize] public float CoverageRadiusMeters;

    /// <summary>跟随远裁剪面时使用的比例；1 表示一直铺到视距尽头。</summary>
    [Serialize, Range(0.3f, 1f)] public float CoverageFarPlaneFraction = .85f;

    [Serialize] public float MinCoverageRadiusMeters = 30f;
    [Serialize] public float MaxCoverageRadiusMeters = 120f;

    /// <summary>雨幕顶部相对覆盖中心的抬升高度（米）；雨从天而降，不必绕到相机脚下。</summary>
    [Serialize] public float VerticalUpMeters = 45f;
    /// <summary>雨幕底部相对覆盖中心的下沉高度（米）。</summary>
    [Serialize] public float VerticalDownMeters = 12f;

    /// <summary>
    /// 快速移动时把覆盖中心沿速度方向前推的秒数。跑动/飞行时雨幕才不会被甩在身后，
    /// 也不会出现"往前跑，前方一片无雨"的空窗。
    /// </summary>
    [Serialize] public float MotionLookAheadSeconds = .35f;

    /// <summary>
    /// 世界空间的降水场扰动：雨幕按云团尺度成团结块、随风平移。
    /// 关掉就是全域均匀降水（旧行为，但同样保持世界锚定）。
    /// </summary>
    [Serialize] public bool SpatialWeatherVariation = true;

    /// <summary>降水线段参与深度测试，让雨雪被地形、树木与建筑正确遮挡。</summary>
    [Serialize] public bool PrecipitationDepthTest = true;

    /// <summary>是否用独立雪粒模拟替换旧的下雪/暴风雪线段效果（关掉则回退到与雨共用的短竖线）。</summary>
    [Serialize] public bool UseSnowflakeParticles = true;

    /// <summary>雪晶预算（四层合计，独立于雨滴线段预算 ProceduralMaxDrops，仅受 MaxActiveParticles 上限约束）。</summary>
    [Serialize, Range(200, 3400)] public int SnowflakeBudget = 2600;

    /// <summary>雪粒尺寸缩放（1 为默认）。</summary>
    [Serialize, Range(.5f, 2f)] public float SnowflakeSizeScale = 1f;

    public void Configure(float volume, int maxParticles, bool lightning)
    {
        MasterVolume = Mathf.Clamp(volume, 0, 1);
        MaxActiveParticles = Math.Max(0, maxParticles);
        EnableLightning = lightning;
    }

    private readonly Dictionary<WeatherKind, ParticleEffect> _particles = new();
    private readonly Dictionary<WeatherKind, WeatherEffectBinding> _runtimeBindings = new();
    private readonly SnowParticleField _snowField = new();
    private UICanvas? _snowCanvas;
    private SnowOverlay? _snowOverlay;
    private ParticleSystem? _sharedParticles;
    private AudioSource? _ambient;
    private AudioSource? _thunder;
    private PointLight? _flashLight;
    private float _flashRemaining;
    private WeatherKind _activeKind = (WeatherKind)(-1);
    private float _lightningTimer = 8;
    private float _nextLightning = 10;
    private WeatherState _state;
    private bool _missingWarned;
    private float _budgetTimer;
    private bool _particleSpawnSuspended;
    private bool _snowFieldLogged;

    // 降水粒子只在跨越覆盖块时重锚：格点内部粒子永远停在世界里，不会被相机拖着走。
    private Vector3 _particleAnchor;
    private Vector3 _lastAnchorObserver;
    private bool _hasParticleAnchor;
    // 闪电的落点与粒子节点在触发时一次性生成，闪光期间固定在世界中。
    private const int LightningBoltSegments = 10;
    private readonly Vector3[] _lightningBolt = new Vector3[LightningBoltSegments + 1];
    private readonly List<ParticleEffect> _lightningBoltParticles = new();
    private ParticleSystem? _lightningParticleSystem;
    private int _flashSerial;
    private Vector3 _lightningStrikePoint;
    private int _lastLightningParticleCount;

    // 覆盖中心的前瞻速度（cm/s，只取水平分量）。相机瞬移时不参与估计。
    private Vector3 _lastCameraPosition;
    private Vector3 _cameraVelocity;
    private bool _hasMotionSample;
    // 世界空间降水场的漂移量（米）：云团按风速平移，雨幕随之在场景里推演。
    private float _noiseOffsetX;
    private float _noiseOffsetZ;
    private float _lastCoverageRadiusMeters;
    private int _lastDrawnDrops;

    public override void OnStart()
    {
        _ambient = new AudioSource { Name = "WeatherAmbient", Parent = Actor, IsLooping = true, Volume = 0 };
        _thunder = new AudioSource { Name = "WeatherThunder", Parent = Actor, IsLooping = false, Volume = 0 };
        // 闪电光源必须是世界 Actor，不能作为天气宿主的子节点：宿主重锚时闪击不应被一起拖走。
        _flashLight = new PointLight
        {
            Name = "WeatherLightning",
            Parent = null,
            Color = new Color(.9f, .95f, 1f),
            Brightness = 0,
            Radius = Mathf.Max(100f, LightningRadiusMeters) * 100f,
        };
        AutoBindBindings();
        if (WeatherDirector.Instance != null)
            WeatherDirector.Instance.EnvironmentChanged += OnEnvironment;
    }

    public override void OnUpdate()
    {
        UpdateFlash();

        var camera = Camera.MainCamera;
        if (camera == null) return;

        // 粒子发射器跟世界块走，不跟相机逐帧走；程序化雨雪继续使用相机处的覆盖窗口。
        UpdateParticleAnchor(camera);
        if (!UseProceduralPrecipitation) return;

        var kind = _state.Kind;
        if (_state.Precipitation <= 0.02 || !IsPrecipitation(kind))
        {
            _snowField.Deactivate();
            _lastDrawnDrops = 0;
            return;
        }
        // 已有专属粒子资产时不再叠加调试线段；共享默认粒子外观不确定，
        // 因此共享绑定仍保留程序化降水，保证雨雪一定可见。
        var activeBinding = Find(kind);
        if (activeBinding?.Precipitation != null && !activeBinding.SharedParticle)
        {
            _snowField.Deactivate();
            return;
        }

        int ceiling = MaxActiveParticles > 0 ? Math.Min(ProceduralMaxDrops, MaxActiveParticles) : ProceduralMaxDrops;
        if (ceiling <= 0)
        {
            _snowField.Deactivate();
            _lastDrawnDrops = 0;
            return;
        }

        float dt = Mathf.Max(Time.DeltaTime, 1e-4f);
        Vector3 cameraPosition = camera.Position;
        UpdateMotionSample(cameraPosition, dt);

        // 覆盖中心以相机为圆心，并按速度前推：快速移动时雨幕跟着"要到的地方"走，
        // 而不是等相机到了才开始补雨。
        Vector3 center = cameraPosition + _cameraVelocity * Mathf.Max(0f, MotionLookAheadSeconds);
        float radius = ResolveCoverageRadius(camera);
        _lastCoverageRadiusMeters = radius * .01f;

        AdvanceWeatherField(dt);

        // 下雪/暴风雪走三维雪晶模拟：每片雪晶有完整三轴朝向与翻滚，经相机透视投影后由 UI 覆盖层批量绘制。
        if (UseSnowflakeParticles && (kind is WeatherKind.Snow or WeatherKind.Blizzard))
        {
            _lastDrawnDrops = _snowField.Simulate(
                camera,
                center,
                radius,
                kind == WeatherKind.Blizzard,
                (float)_state.Precipitation,
                (float)_state.WindSpeed,
                _state.WindDirectionDegrees,
                MaxActiveParticles > 0 ? MaxActiveParticles : SnowflakeBudget,
                dt,
                SnowflakeBudget,
                SnowflakeSizeScale);
            EnsureSnowOverlay();
            if (!_snowFieldLogged)
            {
                _snowFieldLogged = true;
                Debug.Log($"[WorldWeather] 三维雪晶(三面片透视)启用 kind={kind} 模拟={_snowField.SimulatedCount} 可见={_lastDrawnDrops} 预算={SnowflakeBudget} 覆盖半径={radius * .01f:0.#}m 覆盖层={(_snowOverlay != null ? "已挂载" : "未挂载")}");
            }
            return;
        }

        _snowField.Deactivate();
        _lastDrawnDrops = DrawPrecipitation(kind, center, radius, ceiling);
    }

    /// <summary>
    /// 首次下雪时创建独立的低优先级 UICanvas 与全屏雪粒覆盖层：
    /// Order=900 保证在 3D 场景之上、主 UI（InkWashUICanvas=1300）之下，不拦截任何鼠标事件。
    /// </summary>
    private void EnsureSnowOverlay()
    {
        try
        {
            if (_snowCanvas != null && _snowOverlay != null && _snowOverlay.Parent != null) return;

            var scene = Actor != null ? Actor.Scene : null;
            if (scene == null) scene = Level.GetScene(0);
            if (scene == null) return;

            var canvas = new UICanvas
            {
                Name = "WeatherSnowCanvas",
                RenderMode = CanvasRenderMode.ScreenSpace,
                ReceivesEvents = false,
            };
            Level.SpawnActor(canvas, scene);
            canvas.Order = 900;
            if (canvas.GUI == null)
            {
                Debug.LogWarning("[WorldWeather] WeatherSnowCanvas.GUI 为空，雪晶覆盖层不可用。");
                FlaxEngine.Object.Destroy(canvas);
                return;
            }

            var overlay = new SnowOverlay { Field = _snowField };
            canvas.GUI.AddChild(overlay);
            _snowCanvas = canvas;
            _snowOverlay = overlay;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[WorldWeather] 创建雪晶覆盖层失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 把粒子发射器锚在世界格点上。相机在块内移动时发射器完全静止；只有离开当前覆盖块
    /// （或相机高度变化过大）才整体重基，且新锚点仍吸附格点，避免逐帧跟镜头平移。
    /// </summary>
    private void UpdateParticleAnchor(Camera camera)
    {
        if (_particles.Count == 0 || Actor == null) return;

        Vector3 observer = camera.Position;
        float radiusCm = ResolveCoverageRadius(camera);
        float rebaseCm = Mathf.Clamp(radiusCm * .45f, 1500f, 6000f);
        float cellCm = Mathf.Max(100f, ParticleAnchorCellMeters * 100f);
        float verticalRebaseCm = Mathf.Max(1f, ParticleAnchorVerticalRebaseMeters) * 100f;

        Vector3 horizontalDelta = observer - _lastAnchorObserver;
        horizontalDelta.Y = 0f;
        bool moved = !_hasParticleAnchor
                     || horizontalDelta.LengthSquared > rebaseCm * rebaseCm
                     || Mathf.Abs(observer.Y - _lastAnchorObserver.Y) > verticalRebaseCm;
        if (!moved) return;

        _lastAnchorObserver = observer;
        _particleAnchor = new Vector3(
            SnapTo(observer.X, cellCm),
            observer.Y + ParticleAnchorHeightOffsetCm,
            SnapTo(observer.Z, cellCm));
        Actor.Position = _particleAnchor;
        _hasParticleAnchor = true;
    }

    /// <summary>相机速度的平滑估计；瞬移（一帧超过 200m）不参与，否则前瞻会把整片雨幕甩飞。</summary>
    private void UpdateMotionSample(Vector3 position, float dt)
    {
        if (!_hasMotionSample)
        {
            _lastCameraPosition = position;
            _cameraVelocity = Vector3.Zero;
            _hasMotionSample = true;
            return;
        }

        Vector3 delta = position - _lastCameraPosition;
        _lastCameraPosition = position;

        if (delta.LengthSquared > 20000f * 20000f)
        {
            // 传送/换图：上一帧的位置已经毫无参考价值，直接归零。
            _cameraVelocity = Vector3.Zero;
            return;
        }

        Vector3 instant = delta / dt;
        float blend = Mathf.Clamp(dt * 6f, 0f, 1f);
        _cameraVelocity = Vector3.Lerp(_cameraVelocity, instant, blend);
        // 只前瞻水平位移：相机俯仰/上下起伏不该把雨幕整体抬高或压低。
        _cameraVelocity.Y = 0f;
    }

    /// <summary>覆盖半径：默认跟随相机远裁剪面（= 当前视距），并夹在可配置上下限之间。</summary>
    private float ResolveCoverageRadius(Camera camera)
    {
        float radius = CoverageRadiusMeters * 100f;
        if (radius <= 1f)
        {
            float farPlane = camera != null && camera.FarPlane > 0f ? camera.FarPlane : 12000f;
            radius = farPlane * Mathf.Clamp(CoverageFarPlaneFraction, .3f, 1f);
        }

        float min = Mathf.Max(5f, MinCoverageRadiusMeters) * 100f;
        float max = Mathf.Max(MinCoverageRadiusMeters + 5f, MaxCoverageRadiusMeters) * 100f;
        return Mathf.Clamp(radius, min, max);
    }

    /// <summary>云团随风漂移：降水强度与风向的世界空间扰动按这个位移推进。</summary>
    private void AdvanceWeatherField(float dt)
    {
        if (!SpatialWeatherVariation) return;
        double radians = _state.WindDirectionDegrees * Math.PI / 180.0;
        float wind = (float)_state.WindSpeed;
        // 云比地面风慢一些，0.6 足够让雨幕"走起来"又不至于飞出去。
        _noiseOffsetX += (float)Math.Cos(radians) * wind * dt * .6f;
        _noiseOffsetZ += (float)Math.Sin(radians) * wind * dt * .6f;
    }

    /// <summary>
    /// 按世界空间格点绘制降水：每个格子的雨滴位置只由格点索引与时间决定，
    /// 所以相机怎么走，雨滴在世界里都是钉子一样不动的——这是"场景中的天气"而不是"贴在镜头上的天气"。
    /// </summary>
    /// <returns>本帧实际绘制的滴数（诊断用）。</returns>
    private int DrawPrecipitation(WeatherKind kind, Vector3 center, float radiusCm, int ceiling)
    {
        double time = Time.GameTime;
        float precip = (float)_state.Precipitation;
        float windSpeed = (float)_state.WindSpeed;
        double radians = _state.WindDirectionDegrees * Math.PI / 180.0;
        float windX = (float)Math.Cos(radians) * windSpeed;
        float windZ = (float)Math.Sin(radians) * windSpeed;
        Color color = PrecipitationColor(kind);
        float fallSpeed = FallSpeedCmPerSecond(kind) * (.65f + .7f * precip);
        float height = Mathf.Max(1000f, (VerticalUpMeters + VerticalDownMeters) * 100f);
        float topY = center.Y + Mathf.Max(1f, VerticalUpMeters) * 100f;

        // 分层：近处格子小、看得清；远处格子大、兜住视距尽头。
        float[] cells = { 1.25f, 2.8f, 6.5f };
        float[] inners = { 0f, 15f, 40f };
        float[] outers = { 15f, 40f, float.MaxValue };

        // 近场优先：近处的雨密度决定"是不是在下雨"的观感，预算不够时只放宽中远场格距，
        // 绝不把覆盖范围缩回去（那正是旧实现的毛病）。
        int nearCells = CountLayerCells(radiusCm, inners[0], outers[0], cells[0] * 100f);
        float nearScale = 1f;
        if (nearCells > ceiling)
        {
            nearScale = Mathf.Sqrt((float)nearCells / ceiling);
            nearCells = CountLayerCells(radiusCm, inners[0], outers[0], cells[0] * 100f * nearScale);
        }
        int outerRaw = CountLayerCells(radiusCm, inners[1], outers[1], cells[1] * 100f)
                     + CountLayerCells(radiusCm, inners[2], outers[2], cells[2] * 100f);
        int outerBudget = Mathf.Max(1, ceiling - nearCells);
        float outerScale = outerRaw > outerBudget ? Mathf.Sqrt((float)outerRaw / outerBudget) : 1f;

        int drawn = 0;
        for (int layer = 0; layer < cells.Length; layer++)
        {
            float cell = cells[layer] * (layer == 0 ? nearScale : outerScale) * 100f;
            float inner = Mathf.Min(inners[layer] * 100f, radiusCm);
            float outer = Mathf.Min(outers[layer] * 100f, radiusCm);
            if (outer <= inner) continue;

            // 圆心的水平分量吸附到格距整数倍：相机微动时格点不动，雨滴不会整体跟着漂。
            float originX = SnapTo(center.X, cell);
            float originZ = SnapTo(center.Z, cell);
            int baseIx = (int)Mathf.Round(originX / cell);
            int baseIz = (int)Mathf.Round(originZ / cell);
            int steps = Mathf.CeilToInt(outer / cell);
            float inner2 = inner * inner;
            float outer2 = outer * outer;

            for (int iz = -steps; iz <= steps; iz++)
            {
                float cz = (iz + .5f) * cell;
                float cz2 = cz * cz;
                if (cz2 >= outer2) continue;
                int gz = baseIz + iz;

                for (int ix = -steps; ix <= steps; ix++)
                {
                    if (drawn >= ceiling) return drawn;
                    float cx = (ix + .5f) * cell;
                    float d2 = cx * cx + cz2;
                    if (d2 < inner2 || d2 >= outer2) continue;

                    int gx = baseIx + ix;
                    float local = precip;
                    if (SpatialWeatherVariation)
                    {
                        // 12m 量级的团块：视野内能看到"这边大、那边小"的阵性，而不是一整片均匀雨幕。
                        float wx = originX + cx;
                        float wz = originZ + cz;
                        float noise = ValueNoise(wx * .01f * InvNoiseWavelength - _noiseOffsetX,
                                                 wz * .01f * InvNoiseWavelength - _noiseOffsetZ);
                        local *= .5f + noise;
                    }
                    if (local <= .04f) continue;

                    float h1 = Hash01(gx, gz, 11);
                    float h2 = Hash01(gx, gz, 23);
                    float h3 = Hash01(gx, gz, 37);

                    float phase = (float)(time * fallSpeed / height) + h1;
                    float fall = phase - Mathf.Floor(phase);
                    float headX = originX + cx + (h2 - .5f) * cell * .9f;
                    float headZ = originZ + cz + (h3 - .5f) * cell * .9f;

                    // 风把雨吹斜：位移按"这一滴已经落了多久"算，静止时也保持世界锚定。
                    float fallSeconds = fall * height / Mathf.Max(1f, fallSpeed);
                    float maxDrift = height * .3f;
                    float driftX = Mathf.Clamp(windX * fallSeconds * 100f, -maxDrift, maxDrift);
                    float driftZ = Mathf.Clamp(windZ * fallSeconds * 100f, -maxDrift, maxDrift);
                    var head = new Vector3(headX + driftX, topY - fall * height, headZ + driftZ);

                    // 远场格距大、滴子稀，线条拉长一点才能在屏幕上接成一片雨幕而不是一排孤立的点。
                    float length = LineLength(kind, fallSpeed, local) * (layer == 2 ? 1.6f : 1f);
                    float exposure = length / Mathf.Max(1f, fallSpeed);
                    var tail = head + new Vector3(windX * exposure * 100f, -length, windZ * exposure * 100f);

                    DebugDraw.DrawLine(head, tail, color, 0f, PrecipitationDepthTest);
                    drawn++;
                }
            }
        }

        return drawn;
    }

    private const float InvNoiseWavelength = 1f / 12f;

    private static float SnapTo(float value, float step)
    {
        if (step <= 0f) return value;
        return Mathf.Round(value / step) * step;
    }

    /// <summary>统计单层圆环（米制输入、厘米制格距）内的格数；用来在预算内反推合适的格距。</summary>
    private static int CountLayerCells(float radiusCm, float innerMeters, float outerMeters, float cellCm)
    {
        float inner = Mathf.Min(innerMeters * 100f, radiusCm);
        float outer = Mathf.Min(outerMeters * 100f, radiusCm);
        if (outer <= inner || cellCm <= 1f) return 0;

        int steps = Mathf.CeilToInt(outer / cellCm);
        float inner2 = inner * inner;
        float outer2 = outer * outer;
        int total = 0;
        for (int iz = -steps; iz <= steps; iz++)
        {
            float cz = (iz + .5f) * cellCm;
            float cz2 = cz * cz;
            if (cz2 >= outer2) continue;
            for (int ix = -steps; ix <= steps; ix++)
            {
                float cx = (ix + .5f) * cellCm;
                float d2 = cx * cx + cz2;
                if (d2 < inner2 || d2 >= outer2) continue;
                total++;
            }
        }
        return total;
    }

    /// <summary>下落速度（cm/s）：决定雨丝的倾斜与长度，也与真实雨速同量级。</summary>
    private static float FallSpeedCmPerSecond(WeatherKind kind) => kind switch
    {
        WeatherKind.Drizzle => 700f,
        WeatherKind.Rain => 1400f,
        WeatherKind.HeavyRain => 2000f,
        WeatherKind.Thunderstorm => 2300f,
        WeatherKind.Sleet => 900f,
        WeatherKind.Snow => 170f,
        WeatherKind.Blizzard => 260f,
        WeatherKind.Hail => 1700f,
        _ => 1200f,
    };

    /// <summary>线段长度（cm）：按曝光时间和降水强度给出，雨急雨长、雪短而缓。</summary>
    private static float LineLength(WeatherKind kind, float fallSpeed, float intensity)
    {
        if (kind is WeatherKind.Snow or WeatherKind.Blizzard) return 14f + 26f * Mathf.Saturate(intensity);
        if (kind == WeatherKind.Hail) return 42f;
        if (kind == WeatherKind.Sleet) return 38f;
        return Mathf.Clamp(fallSpeed * .055f * (.6f + .8f * intensity), 30f, 420f);
    }

    /// <summary>二维 value noise（0–1）：用小整数 hash 插值，避免每帧分配。</summary>
    private static float ValueNoise(float x, float z)
    {
        int x0 = (int)Math.Floor(x);
        int z0 = (int)Math.Floor(z);
        float fx = x - x0;
        float fz = z - z0;
        float sx = fx * fx * (3f - 2f * fx);
        float sz = fz * fz * (3f - 2f * fz);
        float a = Hash01(x0, z0, 7);
        float b = Hash01(x0 + 1, z0, 7);
        float c = Hash01(x0, z0 + 1, 7);
        float d = Hash01(x0 + 1, z0 + 1, 7);
        float ab = a + (b - a) * sx;
        float cd = c + (d - c) * sx;
        return ab + (cd - ab) * sz;
    }

    /// <summary>世界格点 hash：同一格点在任何时刻、任何相机位置都得到同一个值。</summary>
    private static float Hash01(int x, int z, int salt)
    {
        unchecked
        {
            uint h = (uint)x * 73856093u ^ (uint)z * 19349663u ^ (uint)salt * 83492791u;
            h ^= h >> 13;
            h *= 0x5bd1e995u;
            h ^= h >> 15;
            return (h & 0xFFFFFF) / 16777215f;
        }
    }

    private static bool IsPrecipitation(WeatherKind kind)
        => kind is WeatherKind.Drizzle or WeatherKind.Rain or WeatherKind.HeavyRain
            or WeatherKind.Thunderstorm or WeatherKind.Sleet or WeatherKind.Snow
            or WeatherKind.Blizzard or WeatherKind.Hail;

    private static Color PrecipitationColor(WeatherKind kind) => kind switch
    {
        WeatherKind.Snow or WeatherKind.Blizzard => new Color(.95f, .97f, 1f, .75f),
        WeatherKind.Hail => new Color(.9f, .95f, 1f, .85f),
        WeatherKind.Sleet => new Color(.85f, .9f, 1f, .6f),
        _ => new Color(.65f, .75f, .92f, .5f),
    };

    private void UpdateFlash()
    {
        if (_flashRemaining <= 0 || _flashLight == null) return;

        _flashRemaining -= Time.DeltaTime;
        float decay = Mathf.Max(1f, LightningBrightness) / Mathf.Max(.05f, LightningFlashSeconds);
        _flashLight.Brightness = Mathf.Max(0f, _flashLight.Brightness - Time.DeltaTime * decay);
        if (_flashRemaining > 0) return;

        _flashLight.Brightness = 0;
        StopLightningParticles();
    }

    /// <summary>确保每个折线节点都有一个真实粒子发射器；发射器是世界 Actor，不挂在相机或天气宿主体下。</summary>
    private void EnsureLightningParticles()
    {
        if (_lightningParticleSystem == null) return;

        int count = LightningBoltSegments + 1;
        for (int i = _lightningBoltParticles.Count; i < count; i++)
        {
            var effect = new ParticleEffect
            {
                Name = $"WeatherLightningParticle_{i}",
                Parent = null,
                ParticleSystem = _lightningParticleSystem,
                IsLooping = false,
                PlayOnStart = false,
                UpdateWhenOffscreen = true,
                SimulationSpeed = Mathf.Max(.1f, LightningParticleSimulationSpeed),
                CanSpawn = false,
                SortOrder = 20,
            };
            _lightningBoltParticles.Add(effect);
        }

        foreach (var effect in _lightningBoltParticles)
            if (effect != null) effect.ParticleSystem = _lightningParticleSystem;
    }

    /// <summary>闪击结束后停掉粒子模拟，避免残留发射器继续更新。</summary>
    private void StopLightningParticles()
    {
        foreach (var effect in _lightningBoltParticles)
            if (effect != null) effect.Stop();
    }

    /// <summary>把已经固定的世界折线一次性喷成真实粒子；不重新计算节点，也不会跟随镜头。</summary>
    private void PlayLightningParticles()
    {
        EnsureLightningParticles();
        if (_lightningBoltParticles.Count == 0) return;

        int burst = Mathf.Clamp(LightningParticlesPerNode, 1, 64);
        int last = _lightningBolt.Length - 1;
        _lastLightningParticleCount = 0;

        for (int i = 0; i <= last; i++)
        {
            var effect = _lightningBoltParticles[i];
            if (effect == null) continue;

            Vector3 direction = i < last
                ? _lightningBolt[i + 1] - _lightningBolt[i]
                : _lightningBolt[i] - _lightningBolt[i - 1];
            if (direction.LengthSquared < 1f) direction = Vector3.Down;

            effect.Position = _lightningBolt[i];
            effect.Orientation = Quaternion.LookRotation(direction, Vector3.Up);
            effect.SimulationSpeed = Mathf.Max(.1f, LightningParticleSimulationSpeed);
            effect.ResetSimulation();
            effect.CanSpawn = true;
            effect.Play();
            effect.SpawnParticles(burst);
            effect.CanSpawn = false;
            _lastLightningParticleCount += burst;
        }
    }

    /// <summary>在闪击点上方生成一条折线；所有点一次性写入世界坐标，闪光期间不再改变。</summary>
    private void BuildLightningBolt(int serial)
    {
        float halfLength = Mathf.Max(10f, LightningBoltLengthMeters) * 50f;
        float jitter = Mathf.Max(0f, LightningBoltJitterMeters) * 100f;
        int last = _lightningBolt.Length - 1;

        for (int i = 0; i <= last; i++)
        {
            float t = i / (float)last;
            float taper = Mathf.Sin(t * Mathf.Pi);
            float jx = (Hash01(serial + i, 17, 61) - .5f) * jitter * taper;
            float jz = (Hash01(serial + i, 29, 97) - .5f) * jitter * taper;
            _lightningBolt[i] = _lightningStrikePoint
                                + new Vector3(jx, halfLength - t * halfLength * 2f, jz);
        }
    }

    /// <summary>运行时注入/替换某天气的粒子与音频；优先于序列化 Bindings。</summary>
    public void SetBinding(WeatherKind kind, ParticleSystem? precipitation, AudioClip? ambientLoop, AudioClip? thunder)
        => _runtimeBindings[kind] = new WeatherEffectBinding
        {
            Kind = kind,
            Precipitation = precipitation,
            AmbientLoop = ambientLoop,
            Thunder = thunder,
        };

    /// <summary>
    /// 约定路径自动绑定：<c>{ParticleContentFolder}/{Kind}.particle</c>、
    /// <c>{AudioContentFolder}/{Kind}.wav|ogg</c>、<c>{AudioContentFolder}/Thunder.wav</c>。
    /// 逐天气资产缺失时回退到项目内共享 <c>Particle System</c>；仍无粒子时才用程序化降水。
    /// </summary>
    private void AutoBindBindings()
    {
        if (!AutoBindFromContent) return;

        int bound = 0;
        foreach (WeatherKind kind in Enum.GetValues(typeof(WeatherKind)))
        {
            if (FindSerialized(kind) != null || _runtimeBindings.ContainsKey(kind)) continue;

            var precipitation = TryLoadAsset<ParticleSystem>($"{ParticleContentFolder}/{kind}.particle");
            var loop = TryLoadAsset<AudioClip>($"{AudioContentFolder}/{kind}.wav")
                       ?? TryLoadAsset<AudioClip>($"{AudioContentFolder}/{kind}.ogg");
            var thunder = kind is WeatherKind.Thunderstorm or WeatherKind.HeavyRain or WeatherKind.Blizzard
                ? TryLoadAsset<AudioClip>($"{AudioContentFolder}/Thunder.wav")
                : null;
            if (precipitation == null && loop == null && thunder == null) continue;

            _runtimeBindings[kind] = new WeatherEffectBinding
            {
                Kind = kind,
                Precipitation = precipitation,
                AmbientLoop = loop,
                Thunder = thunder,
            };
            bound++;
        }

        // 逐天气粒子缺省时，复用项目内已有共享粒子系统，保证雨雪等可见。
        int sharedBound = 0;
        _sharedParticles ??= TryLoadAsset<ParticleSystem>(SharedParticleContentPath) ?? FindAnyParticleSystem();
        if (_sharedParticles != null)
        {
            foreach (WeatherKind kind in Enum.GetValues(typeof(WeatherKind)))
            {
                if (!IsPrecipitation(kind)) continue;
                if (Find(kind)?.Precipitation != null) continue;

                var existing = _runtimeBindings.TryGetValue(kind, out var current) ? current : null;
                var loop = existing?.AmbientLoop
                           ?? TryLoadAsset<AudioClip>($"{AudioContentFolder}/{kind}.wav")
                           ?? TryLoadAsset<AudioClip>($"{AudioContentFolder}/{kind}.ogg");
                var thunder = existing?.Thunder
                              ?? (kind is WeatherKind.Thunderstorm or WeatherKind.HeavyRain or WeatherKind.Blizzard
                                  ? TryLoadAsset<AudioClip>($"{AudioContentFolder}/Thunder.wav")
                                  : null);
                _runtimeBindings[kind] = new WeatherEffectBinding
                {
                    Kind = kind,
                    Precipitation = _sharedParticles,
                    AmbientLoop = loop,
                    Thunder = thunder,
                    SharedParticle = true,
                };
                sharedBound++;
            }
        }

        _lightningParticleSystem = LightningParticleSystem
                                   ?? TryLoadAsset<ParticleSystem>(LightningParticleContentPath)
                                   ?? _sharedParticles;

        if (bound > 0 || sharedBound > 0)
            Debug.Log($"[WorldWeather] 自动绑定天气资源：专属 {bound} 组，共享粒子 {sharedBound} 组。");
        else
            Debug.Log("[WorldWeather] 未找到天气粒子/音频资源，已启用程序化降水回退；" +
                      $"可放置 {ParticleContentFolder}/<Kind>.particle 与 {AudioContentFolder}/<Kind>.wav 后自动绑定。");
    }

    private static bool AssetExists(string path)
    {
        try
        {
            if (Content.GetAssetInfo(path, out _)) return true;
            int dot = path.LastIndexOf('.');
            if (dot > 0 && Content.GetAssetInfo(path.Substring(0, dot), out _)) return true;
        }
        catch
        {
            // 打包后路径解析差异按缺失处理。
        }
        return false;
    }

    private static T? TryLoadAsset<T>(string path) where T : Asset
    {
        if (!AssetExists(path)) return null;
        try { return Content.Load<T>(path, 5000.0f); }
        catch { return null; }
    }

    /// <summary>
    /// 按类型查找任意已注册粒子系统。项目内路径可能因重复注册而无法稳定 Load，
    /// 用内容库类型索引兜底，确保雨天至少能拿到可播放的粒子。
    /// </summary>
    private static ParticleSystem? FindAnyParticleSystem()
    {
        try
        {
            var ids = Content.GetAllAssetsByType(typeof(ParticleSystem));
            if (ids == null) return null;
            for (int i = 0; i < ids.Length; i++)
            {
                var asset = Content.Load<ParticleSystem>(ids[i], 5000.0f);
                if (asset != null) return asset;
            }
        }
        catch
        {
            // 无内容库（如打包裁剪）时按缺失处理。
        }
        return null;
    }

    private void OnEnvironment(Horizon.Game.Weather.Contracts.Pcg.RegionEnvironmentSnapshot env)
    {
        // 具体强度由下面的 UpdateWeather 接收；事件仅用于切区时立即清理旧效果。
        if (WeatherDirector.Instance?.Cache.Current?.RegionId != env.RegionId) return;
    }

    public void UpdateWeather(WeatherState state)
    {
        _state = state;
        // 注意：这里刻意不再把 Actor 放到相机上。天气宿主的位置只由 UpdateParticleAnchor
        // 的世界格点重基决定，否则其子粒子与闪光灯都会跟着第三人称镜头漂移。

        if (_activeKind != state.Kind)
        {
            SwitchEffect(state.Kind);
            _activeKind = state.Kind;
        }
        UpdateParticleBudget();

        if (_ambient != null)
        {
            var binding = Find(state.Kind);
            if (binding?.AmbientLoop != null && _ambient.Clip != binding.AmbientLoop)
            {
                _ambient.Clip = binding.AmbientLoop;
                _ambient.Play();
            }
            float target = MasterVolume * (state.Kind is WeatherKind.Clear or WeatherKind.PartlyCloudy ? .025f : .12f + (float)state.Precipitation * .25f);
            if (_ambient.Clip == null) target = 0;
            if (Mathf.Abs(_ambient.Volume - target) > .005f)
                _ambient.Volume = Mathf.Lerp(_ambient.Volume, target, Mathf.Clamp(Time.DeltaTime * 2f, 0f, 1f));
        }

        if (EnableLightning && state.LightningActivity > .1f)
        {
            _lightningTimer += Time.DeltaTime;
            if (_lightningTimer >= _nextLightning)
            {
                _lightningTimer = 0;
                _nextLightning = Mathf.Lerp(LightningMaxIntervalSeconds, LightningMinIntervalSeconds, (float)state.LightningActivity);
                FlashAndThunder();
            }
        }
        else
        {
            _lightningTimer = 0;
        }
    }

    private void UpdateParticleBudget()
    {
        _budgetTimer += Time.DeltaTime;
        if (_budgetTimer < .5f) return;
        _budgetTimer = 0;

        int count = 0;
        foreach (var pair in _particles)
        {
            var effect = pair.Value;
            if (effect == null || !effect.IsPlaying) continue;
            try { count += effect.ParticlesCount; } catch { /* 资源尚未加载时按 0 处理。 */ }
        }

        bool suspend = MaxActiveParticles <= 0 || count > MaxActiveParticles;
        if (suspend == _particleSpawnSuspended) return;
        _particleSpawnSuspended = suspend;

        // 引擎没有统一的全局粒子数缩放接口；超预算时暂停发射，已有粒子自然消亡，
        // 数量回到预算内后恢复当前天气发射。
        foreach (var pair in _particles)
        {
            if (pair.Value != null) pair.Value.CanSpawn = !suspend && pair.Key == _activeKind;
        }
    }

    private void SwitchEffect(WeatherKind kind)
    {
        foreach (var pair in _particles)
            if (pair.Value != null) pair.Value.Stop();

        var binding = Find(kind);
        if (binding?.Precipitation == null)
        {
            if (!_missingWarned && kind is WeatherKind.Rain or WeatherKind.HeavyRain or WeatherKind.Snow or WeatherKind.Blizzard)
            {
                Debug.LogWarning($"[WorldWeather] 未配置 {kind} 的 ParticleSystem，天气逻辑与环境参数仍正常。");
                _missingWarned = true;
            }
            return;
        }

        // 雪/暴风雪由独立雪粒场绘制时，不再叠加共享默认粒子系统：
        // 该共享资产外观是给雨用的短线条，继续播放会盖住新雪粒，看起来仍是"短竖线"。
        if (binding.SharedParticle && UseProceduralPrecipitation && UseSnowflakeParticles
            && (kind is WeatherKind.Snow or WeatherKind.Blizzard))
            return;

        if (!_particles.TryGetValue(kind, out var effect) || effect == null)
        {
            effect = new ParticleEffect
            {
                Name = $"Weather_{kind}",
                Parent = Actor,
                ParticleSystem = binding.Precipitation,
                IsLooping = true,
                UpdateWhenOffscreen = true,
                SimulationSpeed = ParticleSpeed(kind),
            };
            _particles[kind] = effect;
        }
        effect.SimulationSpeed = ParticleSpeed(kind);
        effect.CanSpawn = !_particleSpawnSuspended && MaxActiveParticles > 0;
        effect.Play();

        if (_ambient != null && binding.AmbientLoop != null && _ambient.Clip != binding.AmbientLoop)
        {
            _ambient.Clip = binding.AmbientLoop;
            _ambient.Play();
        }
    }

    /// <summary>把资源绑定与缺失清单追加到诊断页行列表。</summary>
    public void AppendDiagnostics(List<string> lines)
    {
        if (lines == null) return;
        lines.Add($"[效果] 显式绑定={Bindings?.Length ?? 0} 运行时={_runtimeBindings.Count} 程序化降水={(UseProceduralPrecipitation ? "开" : "关")} 粒子上限={MaxActiveParticles} 音量={MasterVolume:F2}");
        lines.Add($"[效果] 降水覆盖半径={_lastCoverageRadiusMeters:0.#}m 本帧降水={_lastDrawnDrops}/{ProceduralMaxDrops} 前瞻={MotionLookAheadSeconds:F2}s 速度={_cameraVelocity.Length / 100f:F1}m/s 空间推演={(SpatialWeatherVariation ? "开" : "关")}");
        lines.Add($"[效果] 雪晶：模拟={_snowField.SimulatedCount} 实绘={_snowField.DrawnCount}/{SnowflakeBudget} 暴雪混合={_snowField.BlizzardBlend:0.00} 尺寸缩放={SnowflakeSizeScale:0.00} 覆盖层={(_snowOverlay != null ? "已挂载" : "未挂载")}");
        lines.Add($"[效果] 共享粒子={(_sharedParticles != null ? "已加载" : "未找到")} 路径={SharedParticleContentPath}");
        lines.Add($"[效果] 粒子世界锚={(_hasParticleAnchor ? _particleAnchor.ToString() : "未初始化")} " +
                  $"相机跟随=关 重基块={ParticleAnchorCellMeters:0.#}m");
        lines.Add($"[效果] 闪击世界点={(_flashRemaining > 0 ? _lightningStrikePoint.ToString() : "无")} " +
                  $"距离={LightningMinDistanceMeters:0}~{LightningMaxDistanceMeters:0}m " +
                  $"粒子系统={(_lightningParticleSystem != null ? "已加载" : "缺")} " +
                  $"节点={_lightningBoltParticles.Count} 瞬时粒子={_lastLightningParticleCount}");

        foreach (WeatherKind kind in Enum.GetValues(typeof(WeatherKind)))
        {
            if (!IsPrecipitation(kind)) continue;
            var binding = Find(kind);
            string particle = binding?.Precipitation == null ? "缺" : binding.SharedParticle ? "有(共享)" : "有";
            string audio = binding?.AmbientLoop != null ? "有" : "缺";
            lines.Add($"  {kind}：粒子={particle} 音效={audio}");
        }

        string thunder = Find(WeatherKind.Thunderstorm)?.Thunder != null ? "有" : "缺";
        lines.Add($"[效果] 雷声={thunder}；约定路径 {ParticleContentFolder}/<Kind>.particle、{AudioContentFolder}/<Kind>.wav");
    }

    /// <summary>共享粒子系统在不同天气下的播放速度，近似雨急雪缓。</summary>
    private static float ParticleSpeed(WeatherKind kind) => kind switch
    {
        WeatherKind.Drizzle => 1.1f,
        WeatherKind.Rain => 1.6f,
        WeatherKind.HeavyRain => 2.2f,
        WeatherKind.Thunderstorm => 2.4f,
        WeatherKind.Sleet => .9f,
        WeatherKind.Snow => .35f,
        WeatherKind.Blizzard => .6f,
        WeatherKind.Hail => 1.4f,
        _ => 1f,
    };

    private WeatherEffectBinding? Find(WeatherKind kind)
    {
        if (_runtimeBindings.TryGetValue(kind, out var runtime) && runtime != null) return runtime;
        return FindSerialized(kind);
    }

    private WeatherEffectBinding? FindSerialized(WeatherKind kind)
    {
        if (Bindings == null) return null;
        for (int i = 0; i < Bindings.Length; i++)
            if (Bindings[i]?.Kind == kind) return Bindings[i];
        return null;
    }

    private void FlashAndThunder()
    {
        // 落点只在触发瞬间参考相机位置，之后完全留在世界坐标里。
        // 旧实现每帧把宿主放到相机上，光源和粒子因此跟着镜头跑，天空闪击失去意义。
        var camera = Camera.MainCamera;
        if (camera != null)
        {
            int serial = ++_flashSerial;
            double angle = Hash01(serial, 17, 137) * Mathf.TwoPi;
            float minDistance = Mathf.Max(5f, LightningMinDistanceMeters);
            float maxDistance = Mathf.Max(minDistance, LightningMaxDistanceMeters);
            float distance = Mathf.Lerp(minDistance, maxDistance, Hash01(serial, 29, 211)) * 100f;
            Vector3 observer = camera.Position;

            _lightningStrikePoint = new Vector3(
                observer.X + (float)Math.Cos(angle) * distance,
                observer.Y + Mathf.Max(-20f, LightningHeightAboveCameraMeters) * 100f,
                observer.Z + (float)Math.Sin(angle) * distance);

            if (_flashLight != null)
            {
                _flashLight.Position = _lightningStrikePoint;
                _flashLight.Radius = Mathf.Max(100f, LightningRadiusMeters) * 100f;
                _flashLight.Brightness = Mathf.Max(1f, LightningBrightness);
            }
            _flashRemaining = Mathf.Max(.05f, LightningFlashSeconds);
            BuildLightningBolt(serial);
            PlayLightningParticles();
        }

        var binding = Find(_activeKind);
        if (_thunder != null && binding?.Thunder != null)
        {
            _thunder.Clip = binding.Thunder;
            _thunder.Volume = .35f + (float)_state.LightningActivity * .45f;
            _thunder.Play();
        }
    }

    public override void OnDestroy()
    {
        if (WeatherDirector.Instance != null)
            WeatherDirector.Instance.EnvironmentChanged -= OnEnvironment;
        foreach (var effect in _particles.Values)
        {
            if (effect != null) effect.Stop();
        }
        foreach (var effect in _particles.Values)
        {
            if (effect != null) Actor.Destroy(effect);
        }
        _particles.Clear();
        if (_ambient != null) { _ambient.Stop(); Actor.Destroy(_ambient); _ambient = null; }
        if (_thunder != null) { _thunder.Stop(); Actor.Destroy(_thunder); _thunder = null; }
        if (_flashLight != null) { FlaxEngine.Object.Destroy(_flashLight); _flashLight = null; }
        foreach (var effect in _lightningBoltParticles)
        {
            if (effect != null) { effect.Stop(); FlaxEngine.Object.Destroy(effect); }
        }
        _lightningBoltParticles.Clear();
        _flashRemaining = 0;
        _lastLightningParticleCount = 0;
        _hasParticleAnchor = false;
        _snowField.Deactivate();
        try
        {
            if (_snowOverlay != null)
            {
                _snowOverlay.Field = null;
                _snowOverlay = null;
            }
            if (_snowCanvas != null)
            {
                FlaxEngine.Object.Destroy(_snowCanvas);
                _snowCanvas = null;
            }
        }
        catch (Exception) { }
        _snowField.Dispose();
        _runtimeBindings.Clear();
        base.OnDestroy();
    }
}
