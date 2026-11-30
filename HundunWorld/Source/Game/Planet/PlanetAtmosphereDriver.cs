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
        // 数值按引擎 1/m 口径标定（不是 1/cm）。
        [Serialize] public float NearDensityPerCm = 1.5e-6f;
        [Serialize] public float FarDensityPerCm = 3.0e-7f;
        [Serialize] public float HeightFalloffPerCm = 2.0e-6f;
        [Serialize] public float MaxOpacity = 0.9f;
        [Serialize] public Color FogColor = new Color(0.60f, 0.70f, 0.82f, 1f);
        [Serialize] public float NearAltitudeCm = 100000f;
        [Serialize] public float FarAltitudeCm = 30000000f;
        // 实测穹顶会覆盖地形（画面全平、饱和 0.003），默认关闭；保留代码供后续排查。
        [Serialize] public bool EnableSkyDome = false;
        [Serialize] public float SkyDomeRadiusFactor = 0.45f;
        [Serialize] public int SkyDomeSegments = 48;
        [Serialize] public int SkyDomeRings = 24;

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private float _lastT = float.NaN;
        private bool _hasApplied;

        private ExponentialHeightFog _fog;
        private Sky _sky;
        private bool _skyLookupDone;
        private StaticModel _dome;
        private bool _domeTried;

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
            var camera = FlaxEngine.Camera.MainCamera;

            float cameraY = camera != null ? camera.Position.Y : 0f;
            var player = HundunWorldGame.Instance?.LocalPlayerActor;
            float groundY = player != null ? player.Position.Y : 0f;
            float altitudeCm = Mathf.Max(0f, cameraY - groundY);

            var fog = Fog;
            if (fog != null)
            {
                float span = FarAltitudeCm - NearAltitudeCm;
                float t = span > 1e-6f
                    ? Mathf.Clamp((altitudeCm - NearAltitudeCm) / span, 0f, 1f)
                    : (altitudeCm >= FarAltitudeCm ? 1f : 0f);

                if (!_hasApplied || Mathf.Abs(t - _lastT) > 0.005f)
                {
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
            }

            FollowSky(camera);
            UpdateSkyDome(camera, altitudeCm);
        }

        /// <summary>
        /// 固定半径天空盒在相机离开原点后进入盒外、背面被剔除而变纯黑（PIE 实测 5 km/300 km 顶部像素恒为 0）。
        /// 每帧把天空盒中心对齐到相机位置即可恢复渲染；只写 Position，不动 Sun/Stars/材质。
        /// </summary>
        private void FollowSky(Camera camera)
        {
            if (!_skyLookupDone)
            {
                _skyLookupDone = true;
                var skies = Level.GetActors<Sky>();
                if (skies != null && skies.Length > 0)
                {
                    _sky = skies[0];
                    Debug.Log("[PlanetAtmosphere] planet_sky found=1 follow=1");
                }
                else
                {
                    _sky = null;
                    Debug.Log("[PlanetAtmosphere] planet_sky found=0");
                }
            }

            if (_sky != null && camera != null)
            {
                _sky.Position = camera.Position;
            }
        }

        /// <summary>
        /// 引擎 Sky 在 FarPlane 抬到 8.8e7 / 6.8e8 cm 后不再着色（far 深度精度失效），高空地平线以上恒纯黑。
        /// 这里一次性建程序化内翻球穹顶替代它；失败只记一次日志，不抛。
        /// </summary>
        private void EnsureSkyDome()
        {
            if (_dome != null || _domeTried || !EnableSkyDome) return;
            _domeTried = true;

            int segments = Math.Max(3, SkyDomeSegments);
            int rings = Math.Max(3, SkyDomeRings);

            try
            {
                var model = Content.CreateVirtualAsset<Model>();
                model.SetupLODs(new[] { 1 });
                model.SetupMaterialSlots(1);
                var mesh = model.GetMesh(0, 0) as Mesh;
                if (mesh == null) throw new InvalidOperationException("model.GetMesh(0,0) 为空");

                BuildDomeMesh(segments, rings, out var positions, out var indices, out var normals);
                // 同上：空 MeshAccessor 回写会清空刚上传的缓冲并触发 MeshBase::Init 断言。
                mesh.UpdateMesh(positions, indices, normals);

                var dome = new StaticModel
                {
                    Name = "PlanetSkyDome",
                    Model = model,

                };
                dome.Parent = Actor;

                var material = PlanetTerrainMaterial.LoadDefault() as Material;
                if (material != null && material.IsLoaded)
                {
                    try
                    {
                        var instance = Content.CreateVirtualAsset<MaterialInstance>();
                        instance.BaseMaterial = material;
                        instance.SetParameterValue("Color", FogColor);

                        if (dome.Entries != null && dome.Entries.Length > 0)
                        {
                            dome.Entries[0].Material = instance;
                        }
                        else
                        {
                            Debug.LogWarning("[PlanetAtmosphere] planet_skydome entries=0");
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[PlanetAtmosphere] planet_skydome material=null {ex.Message}");
                    }
                }
                else
                {
                    Debug.LogWarning("[PlanetAtmosphere] planet_skydome material=null");
                }

                var camera = FlaxEngine.Camera.MainCamera;
                float radius = camera != null
                    ? Mathf.Clamp(SkyDomeRadiusFactor * camera.FarPlane, 1e6f, 1e9f)
                    : 1e6f;
                dome.Scale = new Vector3(radius, radius, radius);
                if (camera != null)
                {
                    dome.Position = camera.Position;
                }

                _dome = dome;
                Debug.Log($"[PlanetAtmosphere] planet_skydome built=1 radius_cm={F(radius)} segments={segments} rings={rings} " +
                          $"color={F(FogColor.R)},{F(FogColor.G)},{F(FogColor.B)}");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PlanetAtmosphere] planet_skydome failed={ex.Message}");
            }
        }

        /// <summary>
        /// 每帧把穹顶贴到相机并按当前 FarPlane 缩放；低空（≤1 km）保持原观感不激活。
        /// </summary>
        private void UpdateSkyDome(Camera camera, float altitudeCm)
        {
            if (!EnableSkyDome || camera == null) return;

            if (_dome == null)
            {
                EnsureSkyDome();
                if (_dome == null) return;
            }

            float radius = Mathf.Clamp(SkyDomeRadiusFactor * camera.FarPlane, 1e6f, 1e9f);
            _dome.Position = camera.Position;
            _dome.Scale = new Vector3(radius, radius, radius);
            _dome.IsActive = altitudeCm > 100000f;
        }

        /// <summary>内翻球：单位球顶点 + 朝内法线；索引双面（正反两组绕序），与背面剔除/绕序无关。</summary>
        private static void BuildDomeMesh(int segments, int rings,
                                          out Float3[] positions, out UInt32[] indices, out Float3[] normals)
        {
            positions = new Float3[(rings + 1) * (segments + 1)];
            normals = new Float3[positions.Length];
            for (int i = 0; i <= rings; i++)
            {
                double theta = Math.PI * i / rings;
                float st = (float)Math.Sin(theta), ct = (float)Math.Cos(theta);
                for (int j = 0; j <= segments; j++)
                {
                    double phi = 2.0 * Math.PI * j / segments;
                    var n = new Float3(st * (float)Math.Cos(phi), ct, st * (float)Math.Sin(phi));
                    int k = i * (segments + 1) + j;
                    positions[k] = n;
                    normals[k] = -n;
                }
            }

            indices = new UInt32[rings * segments * 12];
            int w = 0;
            for (int i = 0; i < rings; i++)
            {
                for (int j = 0; j < segments; j++)
                {
                    uint a = (uint)(i * (segments + 1) + j);
                    uint b = a + 1;
                    uint c = a + (uint)(segments + 1);
                    uint d = c + 1;
                    // 正向绕序
                    indices[w++] = a; indices[w++] = b; indices[w++] = c;
                    indices[w++] = b; indices[w++] = d; indices[w++] = c;
                    // 反向绕序（双面）
                    indices[w++] = a; indices[w++] = c; indices[w++] = b;
                    indices[w++] = b; indices[w++] = c; indices[w++] = d;
                }
            }
        }

        private static string F(float v) => v.ToString("G6", Inv);
    }
}