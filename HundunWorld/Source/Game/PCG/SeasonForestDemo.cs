using System;
using FlaxEngine;
using HundunWorld.Game.Planet;
using HundunWorld.Game.UI;
using PCG.Runtime;
using Weather.Runtime;

namespace HundunWorld.Game.PCG
{
    /// <summary>
    /// 出生点四季森林 Demo：在 Flax 世界原点（新手村默认出生点）周围用 PCG 实时生成一片林子，
    /// 切换季节时整片重掷，并同步换掉光照与雾色。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么要"切换 = 换图 + 重生成"</b>：四季的差别不是几个标量（树高度、石头数量），
    /// 而是"长什么、长多密"；把它写进四张图里，比在一张图里塞四组分支更好读，也更容易单独调。
    /// 体积的 <c>Generate()</c> 会先按名字前缀清掉上一批产出，所以换图不会留下两季叠在一起。
    /// </para>
    /// <para>
    /// <b>为什么不在场景里预摆体积</b>：体积的生成范围、模式、种子都与季节绑定，
    /// 让脚本在运行时建并持有它，季节切换只需要改一个字段，不必去场景里找第二个真值源。
    /// </para>
    /// <para>
    /// <b>生成时机</b>：近景地形由 <see cref="PlanetNearFieldDriver"/> 流式铺出来，太早跑图会把树
    /// 落到还没有地面的地方；所以先等"至少一块 patch 就位"，失败就每秒重试，最多等
    /// <see cref="MaxGenerateAttempts"/> 次。季节切换时用户已经在世界里，直接生成。
    /// </para>
    /// </remarks>
    public sealed class SeasonForestDemo : Script
    {
        /// <summary>四季。</summary>
        public enum ForestSeason
        {
            Spring = 0,
            Summer = 1,
            Autumn = 2,
            Winter = 3,
        }

        /// <summary>林子半径（米）。体积是正方形，边长 = 2 × 半径。</summary>
        [Serialize] public float RadiusM = 120.0f;

        /// <summary>图级种子；同一季节同一种子每次生成的布局完全一致。</summary>
        [Serialize] public int Seed = 20261204;

        /// <summary>开场季节。</summary>
        [Serialize] public ForestSeason StartSeason = ForestSeason.Spring;

        /// <summary>是否在开场自动生成一次。</summary>
        [Serialize] public bool AutoGenerate = true;

        /// <summary>按哪个键切到下一季（F6）。</summary>
        [Serialize] public KeyboardKeys CycleKey = KeyboardKeys.F6;

        /// <summary>最多等多少次"地形就位"再放弃自动生成。</summary>
        [Serialize] public int MaxGenerateAttempts = 60;

        /// <summary>当前季节。</summary>
        public ForestSeason Season { get; private set; }

        /// <summary>最近一次生成是否成功（诊断用）。</summary>
        public bool LastGenerateOk { get; private set; }

        /// <summary>开场自动生成是否已有结论（成功，或重试次数用尽后放弃）。过场加载就绪判定用。</summary>
        public bool IsGenerationSettled => !AutoGenerate || _generated;

        /// <summary>当前持有的四季森林体积（只读，过场加载就绪判定用）。</summary>
        public PCGVolume Volume => _volume;

        /// <summary>当前场景里的这份 Demo（聊天指令用）。</summary>
        public static SeasonForestDemo Instance { get; private set; }

        private PCGVolume _volume;
        private RegionWeatherPcgBridge? _weatherBridge;
        private PlanetNearFieldDriver _driver;
        private float _lookTimer;
        private float _generateTimer;
        private int _attempts;
        private bool _generated;
        private string _lastError;

        private static readonly string[] GraphNames =
        {
            "forest_spring", "forest_summer", "forest_autumn", "forest_winter",
        };

        private static readonly string[] SeasonNames = { "春", "夏", "秋", "冬" };

        public override void OnStart()
        {
            base.OnStart();

            Instance = this;
            Season = StartSeason;

            EnsureVolume();
            ApplySeasonLook();

            Debug.Log($"[PCG/四季森林] ready center={Actor.Position} radius={RadiusM:0} m season={SeasonNames[(int)Season]}");
        }

        public override void OnUpdate()
        {
            base.OnUpdate();

            if (Input.GetKeyDown(CycleKey))
                CycleSeason();

            // 雾 Actor 与近景地形都可能比本脚本晚就绪：每秒补一次外观，最多补 5 秒。
            if (_lookTimer < 5.0f)
            {
                _lookTimer += Time.DeltaTime;

                if (_lookTimer >= 1.0f)
                {
                    _lookTimer = 0.0f;
                    ApplySeasonLook();
                }
            }

            if (!AutoGenerate || _generated || _volume == null)
                return;

            _generateTimer += Time.DeltaTime;

            if (_generateTimer < 0.5f)
                return;

            _generateTimer = 0.0f;
            _attempts++;

            if (TerrainReady() && TryGenerate())
            {
                _generated = true;
                return;
            }

            if (_attempts >= MaxGenerateAttempts)
            {
                _generated = true;
                Debug.LogWarning($"[PCG/四季森林] 自动生成放弃（已尝试 {_attempts} 次）：{_lastError}");
            }
        }

        public override void OnDestroy()
        {
            if (ReferenceEquals(Instance, this))
                Instance = null;

            base.OnDestroy();
        }

        /// <summary>切到下一季并立即重生成。</summary>
        public void CycleSeason() =>
            SetSeason((ForestSeason)(((int)Season + 1) % 4));

        /// <summary>切到指定季节：换图、重生成、换光照与雾色。</summary>
        public void SetSeason(ForestSeason season)
        {
            Season = season;
            _generated = false;
            _attempts = 0;
            _generateTimer = 0.0f;

            // 通用 RegionWeatherPcgBridge 存在时，由它按区域/生态指纹统一排队重建；
            // 旧 F6//pcg season 仅保留手动预览与状态展示，避免两个系统同时 Clear/Generate。
            if (_weatherBridge == null) _weatherBridge = FindScript<RegionWeatherPcgBridge>();
            if (_weatherBridge == null)
            {
                EnsureVolume();
                TryGenerate();
            }

            ApplySeasonLook();

            // 天气期图（雪压/风暴）优先于季图：这时按 F6 换季只改基底，林相要等天气回到平时才看得见。
            string takeover = _weatherBridge != null ? "（雪压/风暴期由天气期图接管）" : string.Empty;
            UIHelper.ShowToast($"四季森林 → {SeasonNames[(int)season]}{takeover}", ToastType.Info);
            Debug.Log($"[PCG/四季森林] season={SeasonNames[(int)season]} graph={GraphNames[(int)season]} " +
                      $"actors={(LastGenerateOk ? _volume?.GeneratedActorCount ?? 0 : -1)}");
        }

        /// <summary>按名字切季（<c>/pcg season spring</c>）。未知名字返回 false。</summary>
        public static bool TrySetSeasonByName(string name)
        {
            if (Instance == null || string.IsNullOrWhiteSpace(name))
                return false;

            switch (name.Trim().ToLowerInvariant())
            {
            case "0":
            case "spring":
            case "春":
                Instance.SetSeason(ForestSeason.Spring);
                return true;
            case "1":
            case "summer":
            case "夏":
                Instance.SetSeason(ForestSeason.Summer);
                return true;
            case "2":
            case "autumn":
            case "秋":
                Instance.SetSeason(ForestSeason.Autumn);
                return true;
            case "3":
            case "winter":
            case "冬":
                Instance.SetSeason(ForestSeason.Winter);
                return true;
            case "next":
            case "下一季":
                Instance.CycleSeason();
                return true;
            default:
                return false;
            }
        }

        /// <summary>一句话状态（<c>/pcg status</c> 用）。</summary>
        public static string Describe()
        {
            if (Instance == null)
                return "四季森林未挂载";

            int actors = Instance._volume != null ? Instance._volume.GeneratedActorCount : 0;
            return $"四季森林：{SeasonNames[(int)Instance.Season]}，半径 {Instance.RadiusM:0} m，" +
                   $"Actor {actors}，生成 {(Instance.LastGenerateOk ? "成功" : "未完成")}";
        }

        /// <summary>供通用区域 PCG 桥取得既有体积，不暴露给网络或 UI。</summary>
        internal PCGVolume? GetPrivateVolumeForWeatherBridge()
        {
            EnsureVolume();
            return _volume;
        }

        private void EnsureVolume()
        {
            if (_volume != null || Actor == null)
                return;

            float radiusCm = Mathf.Max(20.0f, RadiusM) * 100.0f;

            _volume = new PCGVolume
            {
                Name = "PCG_SeasonForest",
                Parent = Actor,
                LocalPosition = Vector3.Zero,
                LocalOrientation = Quaternion.Identity,
                LocalScale = Vector3.One,
                GraphPath = GraphNames[(int)Season],
                Mode = PCGGenerationMode.Runtime,
                Seed = Seed,
                Partitioned = false,
                Volume = new BoundingBox(
                    new Vector3(-radiusCm, -200000.0f, -radiusCm),
                    new Vector3(radiusCm, 300000.0f, radiusCm)),
            };
        }

        private bool TryGenerate()
        {
            if (_volume == null)
                return false;

            _volume.GraphPath = GraphNames[(int)Season];
            _volume.Seed = Seed;

            try
            {
                LastGenerateOk = _volume.Generate();

                if (LastGenerateOk)
                {
                    ApplySeasonLook();
                }
                else
                {
                    _lastError = "Generate() 没有产出（图未加载/编译失败或体积为空）";
                }
            }
            catch (Exception ex)
            {
                LastGenerateOk = false;
                _lastError = ex.GetType().Name + ": " + ex.Message;
                Debug.LogWarning($"[PCG/四季森林] 生成异常：{_lastError}");
            }

            return LastGenerateOk;
        }

        private bool TerrainReady()
        {
            if (_driver == null)
                _driver = FindScript<PlanetNearFieldDriver>();

            if (_driver == null)
                return true;   // 没有近景地形（合成走查/其它场景）时照常生成，别把 Demo 卡死

            var desired = _driver.DesiredPatches;

            if (desired == null || desired.Count == 0)
                return false;

            for (int i = 0; i < desired.Count; i++)
            {
                if (_driver.IsPatchReady(desired[i]))
                    return true;
            }

            return false;
        }

        /// <summary>按季节改太阳与雾。找不到光照/雾时静默跳过（不是生成失败）。</summary>
        private void ApplySeasonLook()
        {
            SeasonLook look = LookOf(Season);
            // WeatherDirector 已按连续游戏时间驱动同一支方向光。这里再按 1Hz 写死季节亮度/颜色，
            // 会与导演的逐帧值互相覆盖，肉眼表现为太阳周期性频闪；有导演时必须让出太阳控制权。
            var director = WeatherDirector.Instance;
            if (director == null || !director.Enabled)
            {
                var sun = Level.GetActors<DirectionalLight>();

                if (sun != null && sun.Length > 0 && sun[0] != null)
                {
                    sun[0].Color = look.Sun;
                    sun[0].Brightness = look.SunBrightness;
                }
            }

            var fog = Level.GetActors<ExponentialHeightFog>();

            if (fog != null && fog.Length > 0 && fog[0] != null)
            {
                fog[0].FogInscatteringColor = look.Fog;
                fog[0].FogDensity = look.FogDensity;
            }

            var atmosphere = FindScript<PlanetAtmosphereDriver>();

            if (atmosphere != null)
                atmosphere.FogColor = look.Fog;
        }

        private readonly struct SeasonLook
        {
            public SeasonLook(Color sun, float sunBrightness, Color fog, float fogDensity)
            {
                Sun = sun;
                SunBrightness = sunBrightness;
                Fog = fog;
                FogDensity = fogDensity;
            }

            public Color Sun { get; }
            public float SunBrightness { get; }
            public Color Fog { get; }
            public float FogDensity { get; }
        }

        private static SeasonLook LookOf(ForestSeason season)
        {
            switch (season)
            {
            case ForestSeason.Spring:
                return new SeasonLook(new Color(1.00f, 0.97f, 0.90f), 1.55f,
                                      new Color(0.78f, 0.86f, 0.72f), 1.2e-6f);
            case ForestSeason.Summer:
                return new SeasonLook(new Color(1.00f, 0.99f, 0.94f), 1.90f,
                                      new Color(0.72f, 0.82f, 0.92f), 0.9e-6f);
            case ForestSeason.Autumn:
                return new SeasonLook(new Color(1.00f, 0.82f, 0.55f), 1.65f,
                                      new Color(0.86f, 0.74f, 0.55f), 1.3e-6f);
            default:
                return new SeasonLook(new Color(0.86f, 0.92f, 1.00f), 1.30f,
                                      new Color(0.88f, 0.93f, 0.98f), 1.8e-6f);
            }
        }

        private T FindScript<T>() where T : Script
        {
            var actors = Level.GetActors<Actor>();

            if (actors == null)
                return null;

            for (int i = 0; i < actors.Length; i++)
            {
                var script = actors[i]?.GetScript<T>();

                if (script != null && script.Enabled)
                    return script;
            }

            return null;
        }
    }
}
