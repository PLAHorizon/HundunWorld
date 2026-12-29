using System.Collections.Generic;
using FlaxEngine;

namespace HundunWorld.Game.Rendering.Lighting
{
    /// <summary>
    /// World 场景光追光照：用引擎的软件光线追踪（Global SDF + 表面图集 + Irradiance 探针）替换原来的假光照。
    /// 1. DDGI 全局光照：探针向场景发射光线，得到物体/地面之间的间接反弹光与间接遮蔽（阴影里不再死黑）；
    /// 2. 光追反射：DDGI 探针反射 + SSR 软件追踪模式，屏幕外物体也能被反射；
    /// 3. 天光改用实时天空 cubemap：环境光跟随大气散射天空、昼夜与天气，不再是一张固定的静态 cubemap；
    /// 4. 太阳：加长阴影距离 + 屏幕空间接触阴影，近景细节与远景阴影兼顾；
    /// 5. 夜晚补光：太阳落山后接管主方向光当月光（延时渲染只认主方向光，另建月光灯照不到地形）+ 天光冷色环境底噪；
    /// 6. 为场景内模型补生成 SDF：光追射线靠 Global SDF 命中几何体，没有 SDF 的模型对光追是"透明"的。
    /// 玩家可在设置页「画面显示 → 光线追踪」切换关闭/低/中/高/极高（QualityLevel / SetQualityLevel），运行期即时生效。
    /// 只改渲染参数，不改场景资产，随 World 场景加载生效、卸载自动清理。
    /// </summary>
    public class WorldRayTracedLighting : Script
    {
        /// <summary>启用 DDGI 全局光照（软件光追）。</summary>
        [Serialize] public bool EnableGlobalIllumination = true;

        /// <summary>启用光追反射（DDGI 探针反射 + SDF 软件追踪 SSR）。</summary>
        [Serialize] public bool EnableRayTracedReflections = true;

        /// <summary>天光改用实时天空（RealtimeSkybox），跟随大气散射天空/昼夜/天气。</summary>
        [Serialize] public bool EnableRealtimeSkyAmbient = true;

        /// <summary>为缺 SDF 的模型运行时生成 SDF，让光追射线能命中场景几何体。</summary>
        [Serialize] public bool GenerateModelSdf = true;

        /// <summary>夜晚补光：入夜后接管主方向光当月光（含阴影）+ 天光环境底噪，避免实时天空在夜里全黑。</summary>
        [Serialize] public bool EnableNightLighting = true;

        /// <summary>白天实时天空天光亮度：WeatherDirector 把天空放大到约 5 倍亮度，全强度实时天光/天光反射会让白墙/白甲整片发蓝，压低后以自然日光为主。</summary>
        [Serialize] public float SkyLightBrightness = 0.32f;

        /// <summary>白天天光颜色（暖白）：实时天空是饱和蓝天，用暖白染色抵消环境光与天光反射里的蓝光。</summary>
        [Serialize] public Color SkyLightColor = new Color(1.0f, 0.84f, 0.62f);

        /// <summary>夜间天光颜色（近中性白，夜间隔压暗天空后不泛蓝）。</summary>
        [Serialize] public Color SkyLightColorNight = new Color(1.0f, 0.96f, 0.92f);

        /// <summary>深夜时实时天光亮度：夜空自带偏蓝的环境光，压低后用中性加法环境色补回，避免夜晚泛蓝。</summary>
        [Serialize] public float SkyLightNightBrightness = 0.28f;

        /// <summary>全局光照覆盖距离（cm）。</summary>
        [Serialize] public float GIDistance = 20000f;

        /// <summary>白天 DDGI 间接光强度：实时天空的蓝天非常亮，全强度会把白墙/角色整片染蓝，压低后以自然日光为主。</summary>
        [Serialize] public float GIIntensityDay = 0.15f;

        /// <summary>夜间 DDGI 间接光强度：夜间照明以直射月光为主，不靠反射光。</summary>
        [Serialize] public float GIIntensityNight = 0.0672f;

        /// <summary>DDGI 多次反弹强度（压低避免间接光累积发灰泛蓝）。</summary>
        [Serialize] public float GIBounceIntensity = 0.4f;

        /// <summary>屏幕空间/软件光追反射强度：反射会采样到很亮的蓝天，强度过高会让白墙/白甲泛蓝，压低到只保留淡淡的反光。</summary>
        [Serialize] public float ReflectionIntensity = 0.3f;

        /// <summary>太阳阴影距离（cm）。引擎默认 5000（50m）在开放世界里远景会完全没有影子。</summary>
        [Serialize] public float SunShadowsDistance = 15000f;

        /// <summary>太阳阴影淡出距离（cm）。</summary>
        [Serialize] public float SunShadowsFadeDistance = 1500f;

        /// <summary>屏幕空间接触阴影射线长度（0~0.4，0 关闭）。</summary>
        [Serialize] public float ContactShadowsLength = 0.05f;

        /// <summary>满夜时月光亮度（接管主方向光后的亮度），同时作为全天的光照下限。太暗会导致夜晚全黑，按白天太阳 8 的量级取约六成。</summary>
        [Serialize] public float MoonLightBrightness = 5.04f;

        /// <summary>月光颜色（中性白，不再偏蓝）。</summary>
        [Serialize] public Color MoonLightColor = new Color(0.98f, 0.98f, 0.99f);

        /// <summary>月光仰角（度）。抬高到接近正午太阳高度，避免低角度被远景地形挡住使近处一片全黑。</summary>
        [Serialize] public float MoonElevation = 55f;

        /// <summary>月光方位（度），与正午太阳方位一致，保证夜晚直接光照方向与白天类似。</summary>
        [Serialize] public float MoonYaw = -35f;

        /// <summary>满夜时天光环境底噪强度（给 SkyLight 加一层环境光，托住夜晚的暗部）。</summary>
        [Serialize] public float NightAmbientStrength = 1.456f;

        /// <summary>夜间环境光底色（中性灰，避免夜晚整体泛蓝）。</summary>
        [Serialize] public Color NightAmbientColor = new Color(0.76f, 0.77f, 0.80f);

        /// <summary>Sky.SunPower 低于此值视为满夜。</summary>
        [Serialize] public float NightSkyPowerFull = 2f;

        /// <summary>Sky.SunPower 高于此值视为白天。与 NightSkyPowerFull 一起构成早晚过渡带，拉宽到 2–26 让晨昏与正午/深夜之间平滑渐变。</summary>
        [Serialize] public float NightSkyPowerNone = 26f;

        /// <summary>夜间天空亮度上限（Sky.SunPower）：夜晚把大气天空压到接近全黑，避免蓝天被天光/反射/GI 采样后把整场染蓝。</summary>
        [Serialize] public float NightSkyPowerCap = 0.04f;

        /// <summary>晨昏暖色：太阳仰角低于 GoldenHourAngle 后直射光逐渐向此暖色偏移，抵消早晚白光的生硬反差。</summary>
        [Serialize] public Color GoldenHourTint = new Color(1.0f, 0.72f, 0.46f);

        /// <summary>晨昏暖色最大偏移比例（0 不改色，1 完全变暖色）。</summary>
        [Serialize] public float GoldenHourStrength = 0.45f;

        /// <summary>晨昏暖色起始太阳仰角（度）：高于此仰角为纯日光，低于后逐渐偏暖。</summary>
        [Serialize] public float GoldenHourAngle = 22f;

        private const string PostFxVolumeName = "WorldRayTracedPostFx";
        private const string PreviewRigPrefix = "CharacterPreview3D";

        // ===== 光追等级（0关闭 1低 2中 3高 4极高），玩家可在设置页实时切换 =====
        public const int MinQualityLevel = 0;
        public const int MaxQualityLevel = 4;
        private static readonly string[] QualityLevelNames = { "关闭", "低", "中", "高", "极高" };

        private static int _qualityLevel = -1;
        private static WorldRayTracedLighting _active;

        /// <summary>当前光追等级。未显式设置过时从本机设置（GameSettings.RayTracingQuality）读取。</summary>
        public static int QualityLevel
        {
            get
            {
                if (_qualityLevel < 0)
                {
                    int level = 3;
                    try { level = HundunWorld.Game.Core.GameStateManager.Instance.Settings.RayTracingQuality; }
                    catch { }
                    _qualityLevel = Mathf.Clamp(level, MinQualityLevel, MaxQualityLevel);
                }
                return _qualityLevel;
            }
        }

        /// <summary>设置光追等级并立即作用到当前 World 场景（不在场景中时只记住，下次场景加载生效）。</summary>
        public static void SetQualityLevel(int level)
        {
            level = Mathf.Clamp(level, MinQualityLevel, MaxQualityLevel);
            if (_qualityLevel == level) return;
            _qualityLevel = level;
            if (_active != null) _active.ApplyQualityLevel();
        }

        private bool _applied;
        private PostFxVolume _volume;
        private SkyLight _skyLight;
        private Sky _sky;
        private DirectionalLight _sun;
        private float _nightFactor;
        private float _weatherSkyPower = 8f;
        private float _writtenSkyPower = float.NaN;
        private readonly HashSet<System.Guid> _sdfScanned = new HashSet<System.Guid>();

        public override void OnStart()
        {
            EnsureApplied();
        }

        /// <summary>幂等入口：WorldSceneInitializer 在场景加载时显式调用一次（不依赖 AddScript 后的 OnStart 时机）。</summary>
        public void EnsureApplied()
        {
            if (_applied) return;
            _applied = true;
            _active = this;

            var scene = Actor != null ? Actor.Scene : null;
            ApplySkyLight(scene);
            ApplySun(scene);
            ApplyPostFx(scene);
            EnsureRayTracingGeometry(scene);
            FlaxEngine.Debug.Log(
                $"[WorldRayTracedLighting] 光追等级={QualityLevel}（{QualityLevelNames[QualityLevel]}）");

            // 运行期 AddScript 的 OnUpdate 不保证会走脚本更新循环，这里直接挂引擎全局晚更新事件更稳
            // （必须在 WeatherDirector.OnUpdate 之后写太阳/天空，所以只用 LateUpdate）
            if (EnableNightLighting)
            {
                _sky = FindInScene<Sky>(scene);
                Scripting.LateUpdate += OnEngineLateUpdate;
                FlaxEngine.Debug.Log(
                    $"[WorldRayTracedLighting] 夜晚补光就绪：月光亮度={MoonLightBrightness:F2} 方向=({MoonElevation:F0},{MoonYaw:F0}) " +
                    $"环境底噪={NightAmbientStrength:F2}");
            }
        }

        public override void OnDestroy()
        {
            Scripting.LateUpdate -= OnEngineLateUpdate;
            if (_active == this) _active = null;
            if (_volume != null)
            {
                FlaxEngine.Object.Destroy(_volume);
                _volume = null;
            }
            base.OnDestroy();
        }

        /// <summary>按当前光追等级重建后处理体积、接触阴影与 SDF（运行期在设置页切换档位时调用）。</summary>
        private void ApplyQualityLevel()
        {
            if (!_applied) return;
            var scene = Actor != null ? Actor.Scene : null;
            ApplyPostFx(scene);
            ApplySunContactShadows();
            if (QualityLevel > 0) EnsureRayTracingGeometry(scene);
            FlaxEngine.Debug.Log(
                $"[WorldRayTracedLighting] 光追等级已切换：{QualityLevel}（{QualityLevelNames[QualityLevel]}）");
        }

        /// <summary>天光：固定 cubemap → 实时天空 cubemap（环境光与天空/昼夜/天气一致）。</summary>
        private void ApplySkyLight(FlaxEngine.Scene scene)
        {
            if (!EnableRealtimeSkyAmbient) return;

            var skyLight = FindInScene<SkyLight>(scene);
            if (skyLight == null)
            {
                FlaxEngine.Debug.LogWarning("[WorldRayTracedLighting] 未找到 SkyLight，跳过实时天光配置");
                return;
            }

            string oldMode = skyLight.Mode.ToString();
            skyLight.Mode = SkyLight.Modes.RealtimeSkybox;
            skyLight.CustomTexture = null;
            skyLight.Brightness = SkyLightBrightness;
            skyLight.Color = SkyLightColor;
            _skyLight = skyLight;
            FlaxEngine.Debug.Log(
                $"[WorldRayTracedLighting] SkyLight -> RealtimeSkybox (原模式 {oldMode}, Brightness={SkyLightBrightness:F2})");
        }

        /// <summary>太阳：加长阴影距离 + 接触阴影（屏幕空间光线步进）。亮度/颜色/朝向仍由 WeatherDirector 驱动。</summary>
        private void ApplySun(FlaxEngine.Scene scene)
        {
            var sun = FindSun(scene);
            if (sun == null)
            {
                FlaxEngine.Debug.LogWarning("[WorldRayTracedLighting] 未找到 DirectionalLight，跳过太阳阴影配置");
                return;
            }
            _sun = sun;

            sun.CascadeCount = 4;
            sun.ShadowsDistance = SunShadowsDistance;
            sun.ShadowsFadeDistance = SunShadowsFadeDistance;
            ApplySunContactShadows();

            FlaxEngine.Debug.Log(
                $"[WorldRayTracedLighting] Sun 阴影: distance={sun.ShadowsDistance:F0} fade={sun.ShadowsFadeDistance:F0} " +
                $"contact={sun.ContactShadowsLength:F3} cascades={sun.CascadeCount}");
        }

        /// <summary>屏幕空间接触阴影随光追等级启用/加强：关闭与低档不启用，高档保持原值，极高档加长。</summary>
        private void ApplySunContactShadows()
        {
            if (_sun == null) return;
            float length = QualityLevel switch
            {
                0 => 0f,
                1 => 0f,
                2 => ContactShadowsLength * 0.6f,
                3 => ContactShadowsLength,
                _ => Mathf.Min(0.4f, ContactShadowsLength * 1.6f),
            };
            _sun.ContactShadowsLength = Mathf.Clamp(length, 0f, 0.4f);
        }

        /// <summary>后处理体积：按光追等级配置 DDGI 全局光照 + DDGI 探针反射 + SDF 软件光追 SSR；等级 0 关闭并回退默认光照。</summary>
        private void ApplyPostFx(FlaxEngine.Scene scene)
        {
            int level = QualityLevel;

            if (level <= 0 || (!EnableGlobalIllumination && !EnableRayTracedReflections))
            {
                if (_volume != null)
                {
                    _volume.IsActive = false;
                    _volume = null;
                }
                FlaxEngine.Debug.Log("[WorldRayTracedLighting] 光追已关闭：回退引擎默认光照与屏幕空间反射");
                return;
            }

            // 已有体积（如上一局残留）直接复用
            if (_volume == null && scene != null)
            {
                var existing = scene.FindActor(PostFxVolumeName) as PostFxVolume;
                if (existing != null) _volume = existing;
            }

            var volume = _volume;
            if (volume == null)
            {
                volume = new PostFxVolume
                {
                    Name = PostFxVolumeName,
                    Parent = Actor,
                    IsBounded = false, // 非限定体积：整张 World 地图生效
                    BlendWeight = 1f,
                    BlendRadius = 0f,
                    Priority = 100,
                };
                _volume = volume;
            }
            volume.IsActive = true;

            if (EnableGlobalIllumination)
            {
                var gi = volume.GlobalIllumination;
                gi.OverrideFlags = GlobalIlluminationSettingsOverride.All;
                gi.Mode = FlaxEngine.GlobalIlluminationMode.DDGI;
                gi.Intensity = Mathf.Lerp(GIIntensityDay, GIIntensityNight, _nightFactor);
                gi.BounceIntensity = GIBounceIntensity;
                // 各档位：低=半分辨率间接光+环境探针反射，中=全分辨率间接光+DDGI 半分辨率反射，高=全分辨率 DDGI（默认），极高=加大范围与时间稳定性
                gi.TemporalResponse = level switch { 1 => 0.8f, 2 => 0.85f, 3 => 0.9f, _ => 0.95f };
                gi.Distance = level switch
                {
                    1 => Mathf.Min(GIDistance, 12000f),
                    2 => Mathf.Min(GIDistance, 16000f),
                    3 => GIDistance,
                    _ => Mathf.Max(GIDistance, 30000f),
                };
                gi.IndirectShadowsStrength = 1f;
                gi.IndirectResolution = level == 1 ? ResolutionMode.Half : ResolutionMode.Full;
                // 反射统一走环境探针（受天光颜色/亮度控制）：DDGI 探针反射会把高亮蓝天原样镜面映到光洁白板/白甲上，
                // 表现为大片蓝光，因此不再使用 DDGI 镜面反射
                gi.Reflections = ReflectionsMode.EnvironmentProbes;
                gi.ReflectionsResolution = level >= 3 ? ResolutionMode.Full : ResolutionMode.Half;
                volume.GlobalIllumination = gi;
            }

            if (EnableRayTracedReflections)
            {
                var ssr = volume.ScreenSpaceReflections;
                ssr.OverrideFlags = ScreenSpaceReflectionsSettingsOverride.All;
                ssr.Intensity = ReflectionIntensity;
                // 低档退回普通屏幕空间 SSR；中档起用 Global SDF 软件光追（屏幕外也能反射）；极高档全分辨率+8 采样
                ssr.TraceMode = level >= 2 ? ReflectionsTraceMode.SoftwareTracing : ReflectionsTraceMode.ScreenTracing;
                ssr.RayTracePassResolution = level >= 4 ? ResolutionMode.Full : ResolutionMode.Half;
                ssr.ResolvePassResolution = level >= 4 ? ResolutionMode.Full : ResolutionMode.Half;
                ssr.ResolveSamples = level switch { 1 => 1, 2 => 2, 3 => 4, _ => 8 };
                volume.ScreenSpaceReflections = ssr;
            }

            FlaxEngine.Debug.Log(
                $"[WorldRayTracedLighting] PostFx(等级{level}/{QualityLevelNames[level]}): GI={(EnableGlobalIllumination ? "DDGI" : "关闭")} " +
                $"reflections={(EnableRayTracedReflections ? (level >= 2 ? "SDF" : "屏幕空间") : "关闭")} " +
                $"distance={volume.GlobalIllumination.Distance:F0} giRes={volume.GlobalIllumination.IndirectResolution}");
        }

        /// <summary>为 World 场景里静态模型/植被引用的模型补 SDF，保证光追射线有几何体可打。</summary>
        private void EnsureRayTracingGeometry(FlaxEngine.Scene scene)
        {
            if (!GenerateModelSdf || QualityLevel <= 0) return;

            var statics = Level.GetActors<StaticModel>();
            if (statics != null)
            {
                for (int i = 0; i < statics.Length; i++)
                {
                    var sm = statics[i];
                    if (sm == null || sm.Scene != scene) continue;
                    RegisterModelSdf(sm.Model);
                }
            }

            var foliages = Level.GetActors<Foliage>();
            if (foliages != null)
            {
                for (int i = 0; i < foliages.Length; i++)
                {
                    var foliage = foliages[i];
                    if (foliage == null || foliage.Scene != scene) continue;
                    var types = foliage.FoliageTypes;
                    if (types == null) continue;
                    for (int j = 0; j < types.Length; j++)
                    {
                        var type = types[j];
                        if (type != null) RegisterModelSdf(type.Model);
                    }
                }
            }

            FlaxEngine.Debug.Log($"[WorldRayTracedLighting] SDF 扫描完成：已检查 {_sdfScanned.Count} 个模型");
        }

        private void RegisterModelSdf(Model model)
        {
            if (model == null) return;
            if (!_sdfScanned.Add(model.ID)) return;

            if (model.SDF.Texture != null) return;

            // 引擎约定：GenerateSDF 返回 true 表示失败
            bool failed = model.GenerateSDF(1.0f, 0, false, 0.6f, true);
            if (failed)
                failed = model.GenerateSDF(1.0f, 0, false, 0.6f, false);

            if (failed)
                FlaxEngine.Debug.LogWarning($"[WorldRayTracedLighting] 模型 SDF 生成失败: {model.ID}");
            else
                FlaxEngine.Debug.Log($"[WorldRayTracedLighting] 已为模型生成光追 SDF: {model.ID}");
        }

        /// <summary>
        /// 每帧末统一处理昼夜（此时 WeatherDirector 已在本帧 OnUpdate 写过太阳与天空，读到的是它本帧的值）：
        /// 1) 用 Sky.SunPower 在加宽的过渡带（NightSkyPowerFull–NightSkyPowerNone）算出平滑夜权重；
        /// 2) 夜晚把天空亮度压到接近全黑（否则大气天空在夜里仍是蓝色，会被天光/反射/GI 采样后把整场染蓝）；
        /// 3) 主方向光亮度始终不低于夜间光照亮度（阳光更暗时按夜间光照兜底），低角度逐步加晨昏暖色，入夜后颜色/朝向按同一夜权重平滑过渡到月光；
        /// 4) 天光环境色与 DDGI 间接光强度随同一夜权重更新，保证正午↔早晚↔深夜全程只做连续渐变。
        /// </summary>
        private void OnEngineLateUpdate()
        {
            if (!EnableNightLighting || !_applied) return;

            // 读取 WeatherDirector 本帧写入的天空亮度；但我们夜里会压暗 Sky.SunPower，
            // 若本帧读到的仍是我们上一帧写入的值（天气系统本帧没写，如尚未启动/暂停），要沿用上次天气值，避免自我反馈锁死在夜晚。
            float weatherSkyPower = 0f;
            if (_sky != null)
            {
                float raw = _sky.SunPower;
                if (Mathf.Abs(raw - _writtenSkyPower) < 0.01f)
                    weatherSkyPower = _weatherSkyPower;
                else
                    weatherSkyPower = _weatherSkyPower = raw;
            }
            float night = 0f;
            if (_sky != null)
            {
                float range = Mathf.Max(NightSkyPowerNone - NightSkyPowerFull, 0.1f);
                night = 1f - Mathf.Saturate((weatherSkyPower - NightSkyPowerFull) / range);
            }
            // 平滑夜权重（0 正午 → 1 深夜）：smoothstep 去掉两端折角。
            // 天空压暗、月光方向/颜色、天光环境与 GI 全用同一个权重，早晚只做连续渐变、不跳变。
            float nightSmooth = SmoothCurve(night);

            if (Mathf.Abs(nightSmooth - _nightFactor) >= 0.002f)
            {
                float last = _nightFactor;
                _nightFactor = nightSmooth;
                ApplyNightEnvironment(nightSmooth);

                if (Mathf.Abs(nightSmooth - last) > 0.1f)
                {
                    FlaxEngine.Debug.Log(
                        $"[WorldRayTracedLighting] 昼夜更新：night={nightSmooth:F2} skyPower={weatherSkyPower:F2} " +
                        $"sunBrightness={(_sun != null ? _sun.Brightness : 0f):F2}");
                }
            }

            // 夜间天空压暗到接近全黑：夜晚的大气天空仍呈蓝色，天光/反射/GI 采样它会让整个场景泛蓝
            // （按夜权重渐变，并记录写入值，避免被下帧误当成天气值产生反馈锁死）
            if (_sky != null && nightSmooth > 0f)
            {
                float capped = Mathf.Lerp(weatherSkyPower, Mathf.Min(weatherSkyPower, NightSkyPowerCap), nightSmooth);
                _sky.SunPower = capped;
                _writtenSkyPower = capped;
            }

            if (_sun == null) return;

            // 与 WeatherDirector 的亮度模型一致（sunBrightness = sunPower * 0.2），保证黄昏→夜晚平滑过渡
            float weatherBrightness = weatherSkyPower * 0.2f;
            // 光照下限：阳光亮度低于夜间光照亮度时直接抬到夜间光照亮度，避免黄昏/阴天比深夜还暗。
            // Mathf.Max 连续，亮度不会跳变；颜色/方向只在夜权重内渐变，白天不会因阴天突然换光向。
            _sun.Brightness = Mathf.Max(weatherBrightness, MoonLightBrightness);

            // WeatherDirector 本帧已写入太阳颜色与朝向，以当帧值为基准做晨昏暖色与月光的连续混合：
            // 太阳越低越暖（地平线附近最暖），仰角高于 GoldenHourAngle 后完全回归默认日光色。
            var sunAngles = _sun.LocalEulerAngles;
            float horizon = 1f - Mathf.Saturate(sunAngles.X / Mathf.Max(GoldenHourAngle, 0.01f));
            float golden = SmoothCurve(horizon);
            var sunsetColor = Color.Lerp(_sun.Color, GoldenHourTint, golden * GoldenHourStrength);
            _sun.Color = Color.Lerp(sunsetColor, MoonLightColor, nightSmooth);

            if (nightSmooth > 0f)
            {
                // 入夜后把太阳仰角/方位按同一夜权重平滑抬向月光方向：太阳落到地平线以下时入射方向仍从左上方来，
                // 不会出现从地下打光或方向突然翻转，与正午阳光、满夜月光都保持连续过渡。
                _sun.LocalEulerAngles = new Vector3(
                    Mathf.Lerp(sunAngles.X, MoonElevation, nightSmooth),
                    Mathf.Lerp(sunAngles.Y, MoonYaw, nightSmooth),
                    0f);
            }
        }

        /// <summary>0–1 的平滑曲线（smoothstep），两端斜率趋零，避免渐变起止出现折角。</summary>
        private static float SmoothCurve(float x)
        {
            x = Mathf.Saturate(x);
            return x * x * (3f - 2f * x);
        }

        /// <summary>昼夜系数变化时更新天光与 GI 间接光强度（只在昼夜变化时触发，不是每帧成本）。</summary>
        private void ApplyNightEnvironment(float night)
        {
            if (_skyLight != null)
            {
                // 入夜后压低实时天光，用中性加法环境色补回，避免夜间整体泛蓝
                _skyLight.Brightness = Mathf.Lerp(SkyLightBrightness, SkyLightNightBrightness, night);
                _skyLight.Color = new Color(
                    Mathf.Lerp(SkyLightColor.R, SkyLightColorNight.R, night),
                    Mathf.Lerp(SkyLightColor.G, SkyLightColorNight.G, night),
                    Mathf.Lerp(SkyLightColor.B, SkyLightColorNight.B, night),
                    1f);
                float a = NightAmbientStrength * night;
                _skyLight.AdditiveColor = new Color(
                    NightAmbientColor.R * a,
                    NightAmbientColor.G * a,
                    NightAmbientColor.B * a,
                    1f);
            }

            // DDGI 间接光强度随昼夜变化：实时天空的蓝天非常亮，白天全强度 DDGI 会把白墙/角色/植被整片染蓝，
            // 压低后只保留轻微间接光、以自然日光为主；夜间几乎不用反射光，照明以直射月光为主。
            if (_volume != null && _volume.IsActive && EnableGlobalIllumination)
            {
                var gi = _volume.GlobalIllumination;
                gi.Intensity = Mathf.Lerp(GIIntensityDay, GIIntensityNight, night);
                _volume.GlobalIllumination = gi;
            }
        }

        private static T FindInScene<T>(FlaxEngine.Scene scene) where T : Actor
        {
            var actors = Level.GetActors<T>();
            if (actors == null) return null;

            for (int i = 0; i < actors.Length; i++)
            {
                var a = actors[i];
                if (a == null || a.Scene != scene) continue;
                if ((a.Name ?? string.Empty).StartsWith(PreviewRigPrefix)) continue;
                return a;
            }
            return null;
        }

        /// <summary>优先名为 Sun 的方向光，跳过预览 rig 的灯。</summary>
        private static DirectionalLight FindSun(FlaxEngine.Scene scene)
        {
            var lights = Level.GetActors<DirectionalLight>();
            if (lights == null) return null;

            DirectionalLight fallback = null;
            for (int i = 0; i < lights.Length; i++)
            {
                var light = lights[i];
                if (light == null || light.Scene != scene) continue;
                if (IsPreviewRigChild(light)) continue;
                if (string.Equals(light.Name, "Sun", System.StringComparison.OrdinalIgnoreCase))
                    return light;
                if (fallback == null) fallback = light;
            }
            return fallback;
        }

        private static bool IsPreviewRigChild(Actor actor)
        {
            for (var a = actor; a != null; a = a.Parent)
            {
                var name = a.Name;
                if (!string.IsNullOrEmpty(name) && name.StartsWith(PreviewRigPrefix, System.StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
    }
}
