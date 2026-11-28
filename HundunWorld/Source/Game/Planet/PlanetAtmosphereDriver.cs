using System;
using System.Globalization;
using FlaxEngine;

namespace HundunWorld.Game.Planet
{
    /// <summary>
    /// 大气高度雾驱动：按观测高度在近场/远场密度之间线性插值，驱动场景中的 <see cref="ExponentialHeightFog"/>，
    /// 让高空俯瞰时远景地表向蓝灰色空气透视衰减。
    /// <para>只用一支高度雾 + 高度线性插值密度，不做多层雾/后处理；每帧仅在密度档位越档时写引擎字段。</para>
    /// </summary>
    public class PlanetAtmosphereDriver : Script
    {
        [Serialize] public float NearDensityPerCm = 2.0e-7f;
        [Serialize] public float FarDensityPerCm = 6.0e-8f;
        [Serialize] public float HeightFalloffPerCm = 5.0e-5f;
        [Serialize] public float MaxOpacity = 0.85f;
        [Serialize] public Color FogColor = new Color(0.60f, 0.70f, 0.82f, 1f);
        [Serialize] public float NearAltitudeCm = 100000f;
        [Serialize] public float FarAltitudeCm = 30000000f;

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private float _lastT = float.NaN;
        private bool _hasApplied;

        private ExponentialHeightFog _fog;

        /// <summary>
        /// 高度雾宿主。宿主本身是 <see cref="ExponentialHeightFog"/> 时直接用；否则在宿主下按名
        /// <c>PlanetAtmosphereFog</c> 查/建子 Actor。场景里脚本节点通常不是雾 Actor，不能只做一次 as 转换，
        /// 否则整段静默空转（§13.87）。
        /// </summary>
        public ExponentialHeightFog Fog
        {
            get
            {
                if (_fog) return _fog;
                _fog = Actor as ExponentialHeightFog;
                if (_fog) return _fog;
                var host = Actor;
                if (!host) return null;
                _fog = host.GetChild("PlanetAtmosphereFog") as ExponentialHeightFog;
                if (_fog) return _fog;
                try
                {
                    _fog = new ExponentialHeightFog { Name = "PlanetAtmosphereFog" };
                    _fog.Parent = host;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[PlanetAtmosphere] 创建高度雾失败: {ex.Message}");
                    _fog = null;
                }
                return _fog;
            }
        }

        /// <summary>
        /// 在 <paramref name="parent"/> 下按名字 <c>PlanetAtmosphereFog</c> 查/建高度雾并挂载本脚本。
        /// 重复调用返回同一实例；创建失败记警告并返回 null。
        /// </summary>
        public static PlanetAtmosphereDriver Ensure(SceneObject parent)
        {
            if (parent == null)
            {
                Debug.LogWarning("[PlanetAtmosphere] 创建高度雾失败: parent 为空");
                return null;
            }

            if (parent is not Actor parentActor)
            {
                Debug.LogWarning("[PlanetAtmosphere] 创建高度雾失败: parent 不是 Actor");
                return null;
            }

            try
            {
                var fog = parentActor.GetChild("PlanetAtmosphereFog") as ExponentialHeightFog;
                if (fog == null)
                {
                    fog = new ExponentialHeightFog { Name = "PlanetAtmosphereFog" };
                    fog.Parent = parentActor;
                }

                var driver = fog.GetScript<PlanetAtmosphereDriver>();
                if (driver == null)
                {
                    driver = fog.AddScript<PlanetAtmosphereDriver>();
                }
                return driver;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PlanetAtmosphere] 创建高度雾失败: {ex.Message}");
                return null;
            }
        }

        public override void OnUpdate()
        {
            var fog = Fog;
            if (fog == null) return;

            var camera = FlaxEngine.Camera.MainCamera;
            float cameraY = camera != null ? camera.Position.Y : 0f;
            var player = HundunWorldGame.Instance?.LocalPlayerActor;
            float groundY = player != null ? player.Position.Y : 0f;
            float altitudeCm = Mathf.Max(0f, cameraY - groundY);

            float span = FarAltitudeCm - NearAltitudeCm;
            float t = span > 1e-6f
                ? Mathf.Clamp((altitudeCm - NearAltitudeCm) / span, 0f, 1f)
                : (altitudeCm >= FarAltitudeCm ? 1f : 0f);

            if (_hasApplied && Mathf.Abs(t - _lastT) <= 0.005f) return;

            _lastT = t;
            _hasApplied = true;

            float density = Mathf.Lerp(NearDensityPerCm, FarDensityPerCm, t);
            fog.FogDensity = density;
            fog.FogHeightFalloff = HeightFalloffPerCm;
            fog.FogMaxOpacity = MaxOpacity;
            fog.FogInscatteringColor = FogColor;
            fog.StartDistance = 0f;
            fog.FogCutoffDistance = 0f;

            Debug.Log($"[PlanetAtmosphere] planet_atmosphere built=1 density={F(density)} falloff={F(HeightFalloffPerCm)} " +
                      $"color={F(FogColor.R)},{F(FogColor.G)},{F(FogColor.B)} altitude_cm={F(altitudeCm)}");
        }

        private static string F(float v) => v.ToString("G6", Inv);
    }
}