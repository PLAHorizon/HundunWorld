using System;
using FlaxEngine;

namespace Weather.Runtime;

/// <summary>
/// 世界空间三维雪晶模拟 + 交叉晶体面片透视绘制。
/// 每片雪花都是世界里带完整三轴朝向（偏航/俯仰/滚转）的三维雪晶：它在三个互相垂直的晶体面
/// （XY / XZ / YZ）上都有一层纯白雪晶纹理，像真实雪晶一样绕三轴翻滚；每个面片的四个角
/// 都用相机视图投影矩阵逐点透视投影（近角大、远角小、掠射变窄），因此从任何角度看都是立体的。
/// 绘制走 UI Canvas 的 Render2D 贴图三角形批处理：纯白雪晶（RGB 恒为 255）按深度由远到近叠加，
/// 上千个体在同一批次里混合，不再依赖会被色调映射压灰的 DebugDraw。
/// </summary>
public sealed class SnowParticleField : IDisposable
{
    private const int LayerCount = 4;
    private const int PlanesPerFlake = 3;
    private const int VertsPerPlane = 6;
    private const int VertsPerFlake = PlanesPerFlake * VertsPerPlane;

    private sealed class LayerDef
    {
        public float BudgetRatio;
        public float BaseAlpha;
        public int[] Variants;
        public float[] VariantWeights;
        public float RadiusMin, RadiusMax;
        public float FallMin, FallMax;
        public float SwayMin, SwayMax;
        public float FreqMin, FreqMax;
        public float TurbMin, TurbMax;
        public float WindowRadiusFactor;
        public float WindowMinRadius, WindowMaxRadius;
        public float UpCm, DownCm;
        public float NearFadeStart, NearFadeEnd;
        public float TumbleScale;
    }

    // 层顺序：0=贴脸大晶体，1=近景，2=中景，3=远景。
    // Variants 对应雪晶图集格子：0 星枝 / 1 六角环板 / 2 六臂星 / 3 放射臂板 / 4 柔光斑 / 5 六角环细节 / 6 点 / 7 细星芒。
    private static readonly LayerDef[] LayerDefs =
    {
        new LayerDef
        {
            BudgetRatio = .05f, BaseAlpha = .62f, Variants = new[] { 4, 0, 1, 2 }, VariantWeights = new[] { .55f, .20f, .13f, .12f },
            RadiusMin = 10f, RadiusMax = 19f, FallMin = 45f, FallMax = 85f,
            SwayMin = 16f, SwayMax = 38f, FreqMin = .25f, FreqMax = .65f,
            TurbMin = 10f, TurbMax = 34f,
            WindowRadiusFactor = .08f, WindowMinRadius = 480f, WindowMaxRadius = 900f,
            UpCm = 460f, DownCm = 260f, NearFadeStart = 40f, NearFadeEnd = 90f, TumbleScale = .55f,
        },
        new LayerDef
        {
            BudgetRatio = .22f, BaseAlpha = .98f, Variants = new[] { 0, 1, 2, 3, 5 }, VariantWeights = new[] { .26f, .24f, .26f, .16f, .08f },
            RadiusMin = 4.5f, RadiusMax = 10.5f, FallMin = 70f, FallMax = 140f,
            SwayMin = 10f, SwayMax = 32f, FreqMin = .45f, FreqMax = 1.20f,
            TurbMin = 22f, TurbMax = 68f,
            WindowRadiusFactor = .11f, WindowMinRadius = 750f, WindowMaxRadius = 1150f,
            UpCm = 950f, DownCm = 450f, NearFadeStart = 25f, NearFadeEnd = 70f, TumbleScale = 1f,
        },
        new LayerDef
        {
            BudgetRatio = .33f, BaseAlpha = .94f, Variants = new[] { 1, 2, 3, 5, 6 }, VariantWeights = new[] { .24f, .28f, .20f, .18f, .10f },
            RadiusMin = 2.2f, RadiusMax = 5.0f, FallMin = 75f, FallMax = 150f,
            SwayMin = 16f, SwayMax = 48f, FreqMin = .30f, FreqMax = .90f,
            TurbMin = 28f, TurbMax = 85f,
            WindowRadiusFactor = .27f, WindowMinRadius = 1600f, WindowMaxRadius = 2900f,
            UpCm = 2200f, DownCm = 850f, NearFadeStart = 70f, NearFadeEnd = 180f, TumbleScale = 1f,
        },
        new LayerDef
        {
            BudgetRatio = .40f, BaseAlpha = .82f, Variants = new[] { 1, 2, 5, 6 }, VariantWeights = new[] { .15f, .20f, .30f, .35f },
            RadiusMin = 1.0f, RadiusMax = 2.6f, FallMin = 68f, FallMax = 130f,
            SwayMin = 20f, SwayMax = 60f, FreqMin = .20f, FreqMax = .60f,
            TurbMin = 28f, TurbMax = 90f,
            WindowRadiusFactor = .72f, WindowMinRadius = 4200f, WindowMaxRadius = 7800f,
            UpCm = 4200f, DownCm = 1100f, NearFadeStart = 180f, NearFadeEnd = 420f, TumbleScale = .8f,
        },
    };

    private struct Flake
    {
        public Vector3 Position;
        public float Radius;
        public float FallSpeed;
        public float SwayAmp;
        public float SwayFreq;
        public float SwayPhase;
        public float TurbAmp;
        public float Rank;
        public float TwinkleSpeed;
        public float TwinklePhase;
        public float Yaw, Pitch, Roll;
        public float YawSpeed, PitchSpeed, RollSpeed;
        public float DrawRadius;
        public float DrawAlpha;
        public int Variant;
    }

    private sealed class LayerRuntime
    {
        public float WindowRadius;
        public Flake[] Flakes;
    }

    private LayerRuntime[] _layers;
    private bool _initialized;
    private bool _hasContent;
    private int _builtBudget;
    private float _builtCoverage;
    private Vector3 _lastCenter;
    private float _blizzardBlend;
    private uint _rngState = 0x9E3779B9u;

    private int _simulatedCount;
    private int _drawnCount;

    // 绘图缓冲：每片雪花固定写 3 个面片 × 6 个顶点 = 18 个顶点，数组长度与预算严格一致，逐帧零分配。
    private Float2[] _drawVerts;
    private Float2[] _drawUvs;
    private Color[] _drawColors;

    // 当前帧投影缓存（DrawSnow 内写入，避免每顶点重复传大矩阵）。
    private Matrix _vp;
    private float _drawWidth;
    private float _drawHeight;

    // 雪晶图集（虚拟纹理资产，首次绘制时解码加载一次）。
    private FlaxEngine.Texture _atlasTexture;
    private GPUTexture _atlasGpu;
    private bool _atlasFailed;

    public int SimulatedCount => _simulatedCount;
    public int DrawnCount => _drawnCount;
    public float BlizzardBlend => _blizzardBlend;
    public bool HasContent => _hasContent;

    /// <summary>没有在下雪时调用：下一场雪会重新播种，不残留上一场的位置。</summary>
    public void Deactivate()
    {
        _initialized = false;
        _hasContent = false;
        _blizzardBlend = 0f;
        _drawnCount = 0;
    }

    public void Dispose()
    {
        _atlasGpu = null;
        if (_atlasTexture != null)
        {
            try { FlaxEngine.Object.Destroy(_atlasTexture); }
            catch (Exception) { }
            _atlasTexture = null;
        }
        _drawVerts = null;
        _drawUvs = null;
        _drawColors = null;
        _layers = null;
        _initialized = false;
        _hasContent = false;
    }

    /// <summary>取得雪晶图集的 GPU 纹理；首次调用会解码内嵌 PNG 并创建虚拟纹理资产。</summary>
    public GPUTexture EnsureAtlas()
    {
        if (_atlasGpu != null) return _atlasGpu;
        if (_atlasFailed) return null;
        try
        {
            if (_atlasTexture == null)
            {
                byte[] png = Convert.FromBase64String(SnowAtlasData.PngBase64);
                _atlasTexture = FlaxEngine.Texture.FromMemory(png, ImageFormat.PNG, true);
                if (_atlasTexture == null)
                {
                    _atlasFailed = true;
                    Debug.LogWarning("[WorldWeather] 雪晶图集创建失败（Texture.FromMemory 返回 null）。");
                    return null;
                }
            }
            if (_atlasTexture.IsLoaded && _atlasTexture.Texture != null)
                _atlasGpu = _atlasTexture.Texture;
        }
        catch (Exception ex)
        {
            _atlasFailed = true;
            Debug.LogWarning($"[WorldWeather] 雪晶图集加载异常：{ex.Message}");
        }
        return _atlasGpu;
    }

    /// <summary>
    /// 推进一帧雪粒（纯模拟，不绘制），返回本帧可见（不透明度大于阈值）的雪粒数。
    /// </summary>
    public int Simulate(Camera camera, Vector3 center, float coverageRadiusCm, bool blizzard,
        float intensity, float windSpeedMeters, double windDirectionDegrees,
        int ceiling, float dt, int budget, float sizeScale)
    {
        if (dt <= 0f) return 0;

        budget = Mathf.Clamp(budget, 200, 3600);
        if (ceiling > 0) budget = Math.Min(budget, ceiling);
        if (budget <= 0)
        {
            Deactivate();
            return 0;
        }

        bool coverageChanged = Mathf.Abs(coverageRadiusCm - _builtCoverage) > Mathf.Max(300f, _builtCoverage * .2f);
        if (!_initialized || _builtBudget != budget || coverageChanged)
            Build(center, coverageRadiusCm, budget);

        // 传送/切图：旧雪粒全部留在原地，直接在新位置重新播种，避免拖出一条雪带。
        Vector3 moved = center - _lastCenter;
        moved.Y = 0f;
        if (moved.LengthSquared > 15000f * 15000f)
            SeedAll(center);
        _lastCenter = center;

        float targetBlend = blizzard ? 1f : 0f;
        _blizzardBlend = Mathf.Lerp(_blizzardBlend, targetBlend, 1f - Mathf.Exp(-dt * 1.4f));

        float time = (float)Time.GameTime;
        float density = Mathf.Lerp(.40f + .60f * Mathf.Saturate(intensity), 1f, _blizzardBlend);
        float sizeMul = Mathf.Max(.1f, sizeScale)
                        * Mathf.Lerp(.82f, 1.15f, Mathf.Saturate(intensity))
                        * Mathf.Lerp(1f, 1.14f, _blizzardBlend);
        float fallMul = Mathf.Lerp(.92f, 1.12f, Mathf.Saturate(intensity))
                        * Mathf.Lerp(1f, 1.85f, _blizzardBlend);

        double radians = windDirectionDegrees * Math.PI / 180.0;
        float windX = (float)Math.Cos(radians);
        float windZ = (float)Math.Sin(radians);
        float windCms = Mathf.Max(0f, windSpeedMeters) * 100f;
        float gust = 1f + _blizzardBlend * (.40f * Mathf.Sin(time * .67f) + .26f * Mathf.Sin(time * 1.31f + 1.1f)
                                            + .14f * Mathf.Sin(time * 2.17f + 2.3f))
                     + .06f * Mathf.Sin(time * .41f + .7f);
        float windResponse = Mathf.Lerp(.55f, 1.5f, _blizzardBlend);
        float windVx = windX * windCms * windResponse * gust;
        float windVz = windZ * windCms * windResponse * gust;

        Vector3 cameraPosition = camera != null ? camera.Position : center;
        int visible = 0;

        for (int layerIndex = 0; layerIndex < LayerCount; layerIndex++)
        {
            LayerDef def = LayerDefs[layerIndex];
            LayerRuntime layer = _layers[layerIndex];
            Flake[] flakes = layer.Flakes;
            float windowR = layer.WindowRadius;
            float span = def.UpCm + def.DownCm;
            float bottom = center.Y - def.DownCm;
            float top = center.Y + def.UpCm;
            float radialStart = windowR * .80f;
            float radialSpan = windowR * .20f;
            float nearFadeSpan = Mathf.Max(1f, def.NearFadeEnd - def.NearFadeStart);
            float baseAlpha = def.BaseAlpha;

            for (int i = 0; i < flakes.Length; i++)
            {
                ref Flake f = ref flakes[i];
                Vector3 p = f.Position;

                float wx = p.X;
                float wz = p.Z;
                float noiseX = wx * .0031f + time * .045f;
                float noiseZ = wz * .0031f + time * .032f;
                float turbX = (ValueNoise(noiseX, noiseZ) - .5f) * 2f * f.TurbAmp;
                float turbZ = (ValueNoise(noiseX + 31.7f, noiseZ + 17.3f) - .5f) * 2f * f.TurbAmp * .85f;

                float swayT = f.SwayFreq * time + f.SwayPhase;
                float swayVx = f.SwayAmp * f.SwayFreq * Mathf.Cos(swayT);
                float swayVz = f.SwayAmp * f.SwayFreq * Mathf.Cos(swayT + 1.73f) * .8f;
                float lift = _blizzardBlend * 48f * Mathf.Sin(time * 1.2f + f.SwayPhase)
                             + 10f * Mathf.Sin(time * .8f + f.TwinklePhase);

                p.X += (windVx + swayVx + turbX) * dt;
                p.Z += (windVz + swayVz + turbZ) * dt;
                p.Y += (lift - f.FallSpeed * fallMul) * dt;

                // 以覆盖中心为窗口回绕：相机在窗口内移动时雪花留在世界原处，只有跨界才从另一侧回来。
                float rx = Wrap(p.X - center.X, -windowR, windowR);
                float rz = Wrap(p.Z - center.Z, -windowR, windowR);
                float y = Wrap(p.Y - bottom, 0f, span) + bottom;
                p.X = center.X + rx;
                p.Z = center.Z + rz;
                p.Y = y;
                f.Position = p;

                // 三维翻滚（偏航/俯仰/滚转），让每片雪晶翻面、立起、掠过镜头。
                float tumble = def.TumbleScale;
                f.Yaw += f.YawSpeed * tumble * dt;
                f.Pitch += f.PitchSpeed * tumble * dt;
                f.Roll += f.RollSpeed * tumble * dt;

                float alert = Mathf.Saturate((density - f.Rank) / .07f);
                float alpha = 0f;
                if (alert > 0f)
                {
                    alert = Smooth01(alert);
                    float radialFade = 1f - Smooth01((Mathf.Sqrt(rx * rx + rz * rz) - radialStart) / radialSpan);
                    float verticalFade = Smooth01((top - y) / (span * .12f)) * Smooth01((y - bottom) / (span * .10f));
                    float dx = p.X - cameraPosition.X;
                    float dy = p.Y - cameraPosition.Y;
                    float dz = p.Z - cameraPosition.Z;
                    float distance = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
                    float proximity = Smooth01((distance - def.NearFadeStart) / nearFadeSpan);
                    float twinkle = .86f + .14f * Mathf.Sin(time * f.TwinkleSpeed + f.TwinklePhase);
                    alpha = baseAlpha * alert * radialFade * verticalFade * proximity * twinkle;
                }
                f.DrawRadius = f.Radius * sizeMul;
                f.DrawAlpha = alpha;
                if (alpha > .012f) visible++;
            }
        }

        _hasContent = true;
        _drawnCount = visible;
        return visible;
    }

    /// <summary>
    /// 把当前雪晶按相机透视投影后用 Render2D 一次批量绘制：
    /// 每片雪晶由三个互相垂直的晶体面片组成，面片四角全部做世界→屏幕的逐点透视投影，
    /// 并按各面朝向相机的权重分配不透明度（正对镜头的面最亮，侧立的面自动变淡），翻滚时呈立体晶簇。
    /// </summary>
    public int DrawSnow(GPUTexture atlas, Float2 size, Camera camera)
    {
        if (!_hasContent || atlas == null || camera == null || _layers == null || _drawVerts == null) return 0;
        float width = size.X, height = size.Y;
        if (width < 2f || height < 2f) return 0;

        camera.GetMatrices(out Matrix view, out Matrix projection);
        _vp = view * projection;
        _drawWidth = width;
        _drawHeight = height;

        Vector3 camPos = camera.Position;
        Vector3 forward = camera.Transform.Forward;
        if (forward.LengthSquared < 1e-6f) forward = Vector3.Forward;
        forward = forward.Normalized;
        Vector3 right = Vector3.Cross(Vector3.Up, forward);
        if (right.LengthSquared < 1e-4f) right = Vector3.Right;
        else right = right.Normalized;
        Vector3 up = Vector3.Cross(forward, right).Normalized;

        float fov = camera.FieldOfView;
        if (fov < 5f || fov > 170f) fov = 60f;
        float focal = (height * .5f) / Mathf.Tan(fov * .5f * ((float)Math.PI / 180f));

        Float2[] verts = _drawVerts;
        Float2[] uvs = _drawUvs;
        Color[] colors = _drawColors;
        int cursor = 0;
        int drawn = 0;

        // 由远到近：layer 3 → 0，先画的三角形在底层，近处雪晶叠在远处上面。
        for (int layerIndex = LayerCount - 1; layerIndex >= 0; layerIndex--)
        {
            LayerRuntime layer = _layers[layerIndex];
            Flake[] flakes = layer.Flakes;

            for (int i = 0; i < flakes.Length; i++)
            {
                ref Flake f = ref flakes[i];
                int slot = cursor;
                cursor += VertsPerFlake;

                bool flakeDrawn = false;
                if (f.DrawAlpha > .012f && f.DrawRadius > .02f)
                {
                    Vector3 world = f.Position;
                    float depth = (world.X - camPos.X) * forward.X + (world.Y - camPos.Y) * forward.Y + (world.Z - camPos.Z) * forward.Z;
                    if (depth > 8f && TryProject(world, out float sx, out float sy))
                    {
                        float pxR = f.DrawRadius * focal / depth;
                        int cell = f.Variant;
                        if (pxR < 2.4f)
                        {
                            // 亚像素小雪花：单个雪白亮点，保证远景仍有厚实雪幕，不参与三面片（看不清形状还会过曝）。
                            float half = Mathf.Max(1.5f, pxR);
                            WriteScreenQuad(slot, sx - half, sy - half, sx + half, sy - half, sx + half, sy + half, sx - half, sy + half, 6, f.DrawAlpha);
                            WriteDegenerate(slot + VertsPerPlane);
                            WriteDegenerate(slot + VertsPerPlane * 2);
                            flakeDrawn = true;
                        }
                        else if (cell == 4)
                        {
                            // 前景失焦柔光斑：始终正对相机的圆形散景，不做三面片。
                            float half = pxR * 1.04f;
                            WriteScreenQuad(slot, sx - half, sy - half, sx + half, sy - half, sx + half, sy + half, sx - half, sy + half, 4, f.DrawAlpha);
                            WriteDegenerate(slot + VertsPerPlane);
                            WriteDegenerate(slot + VertsPerPlane * 2);
                            flakeDrawn = true;
                        }
                        else
                        {
                            int mask = WriteCrystalTriple(slot, f, world, cell, camPos);
                            for (int p = 0; p < PlanesPerFlake; p++)
                            {
                                if ((mask & (1 << p)) == 0) WriteDegenerate(slot + p * VertsPerPlane);
                            }
                            flakeDrawn = mask != 0;
                        }
                    }
                }

                if (!flakeDrawn)
                {
                    for (int p = 0; p < PlanesPerFlake; p++)
                        WriteDegenerate(slot + p * VertsPerPlane);
                }
                if (flakeDrawn) drawn++;
            }
        }

        if (cursor == verts.Length && drawn > 0)
            Render2D.DrawTexturedTriangles(atlas, verts, uvs, colors);

        _drawnCount = drawn;
        return drawn;
    }

    /// <summary>
    /// 三维晶簇：用雪晶的三轴朝向生成 XY / XZ / YZ 三个互相垂直的面片，
    /// 每个面片四角做世界→屏幕透视投影；各面片按朝向权重分 alpha，合起来像立体雪晶在翻滚。
    /// 返回值是成功写入的面片位掩码（bit0=XY, bit1=XZ, bit2=YZ），未写入的槽位由调用方补退化三角形。
    /// </summary>
    private int WriteCrystalTriple(int slot, in Flake f, Vector3 world, int cell, Vector3 camPos)
    {
        float cy = Mathf.Cos(f.Yaw), sy = Mathf.Sin(f.Yaw);
        float cp = Mathf.Cos(f.Pitch), sp = Mathf.Sin(f.Pitch);
        float cr = Mathf.Cos(f.Roll), sr = Mathf.Sin(f.Roll);

        // 局部三轴在相机/世界空间中的朝向（R = Ry(yaw) * Rx(pitch) * Rz(roll)）。
        var ax = new Vector3(cr * cy + sr * sp * sy, sr * cp, -cr * sy + sr * sp * cy);
        var ay = new Vector3(-sr * cy + cr * sp * sy, cr * cp, sr * sy + cr * sp * cy);
        var az = new Vector3(cp * sy, -sp, cp * cy);

        // 观察者相对雪晶的视线方向（单位向量）。
        float vx = camPos.X - world.X;
        float vy = camPos.Y - world.Y;
        float vz = camPos.Z - world.Z;
        float vl = Mathf.Sqrt(vx * vx + vy * vy + vz * vz);
        if (vl < 1e-4f) return 0;
        vx /= vl; vy /= vl; vz /= vl;

        // 三个面的法线分别是 az / ay / ax，正对镜头的面权重趋近 1，侧立的面趋近 0；权重平方和 ≈ 1。
        float w0 = az.X * vx + az.Y * vy + az.Z * vz;
        float w1 = ay.X * vx + ay.Y * vy + ay.Z * vz;
        float w2 = ax.X * vx + ax.Y * vy + ax.Z * vz;
        w0 *= w0; w1 *= w1; w2 *= w2;

        float radius = f.DrawRadius;
        int mask = 0;
        if (WritePlane(slot, 0, world, ax, ay, radius, w0, f.DrawAlpha, cell)) mask |= 1;
        if (WritePlane(slot, 1, world, ax, az, radius, w1, f.DrawAlpha, cell)) mask |= 2;
        if (WritePlane(slot, 2, world, ay, az, radius, w2, f.DrawAlpha, cell)) mask |= 4;
        return mask;
    }

    private bool WritePlane(int slotBase, int plane, Vector3 world, Vector3 axisU, Vector3 axisV,
        float radius, float weight, float flakeAlpha, int cell)
    {
        int at = slotBase + plane * VertsPerPlane;
        if (weight < .055f)
            return false;

        Vector3 ur = axisU * radius;
        Vector3 vr = axisV * radius;
        Vector3 c0 = world - ur - vr; // TL
        Vector3 c1 = world + ur - vr; // TR
        Vector3 c2 = world + ur + vr; // BR
        Vector3 c3 = world - ur + vr; // BL

        if (!TryProject(c0, out float x0, out float y0)) return false;
        if (!TryProject(c1, out float x1, out float y1)) return false;
        if (!TryProject(c2, out float x2, out float y2)) return false;
        if (!TryProject(c3, out float x3, out float y3)) return false;

        float alpha = Mathf.Clamp(flakeAlpha * weight, 0f, 1f);
        WriteScreenQuad(at, x0, y0, x1, y1, x2, y2, x3, y3, cell, alpha);
        return true;
    }

    /// <summary>把世界坐标经当前相机 ViewProjection 做透视除法并映射到界面像素坐标。</summary>
    private bool TryProject(Vector3 world, out float sx, out float sy)
    {
        Matrix vp = _vp;
        float w = world.X * vp.M14 + world.Y * vp.M24 + world.Z * vp.M34 + vp.M44;
        if (w <= 1f)
        {
            sx = sy = 0f;
            return false;
        }
        Vector3 clip = Vector3.Transform(world, vp);
        float ndcX = clip.X / w;
        float ndcY = clip.Y / w;
        if (ndcX < -1.45f || ndcX > 1.45f || ndcY < -1.45f || ndcY > 1.45f)
        {
            sx = sy = 0f;
            return false;
        }
        sx = (ndcX * .5f + .5f) * _drawWidth;
        sy = (1f - (ndcY * .5f + .5f)) * _drawHeight;
        return true;
    }

    /// <summary>写入一个贴图四边形（两个三角形，6 个顶点）：TL, TR, BR / TL, BR, BL。</summary>
    private void WriteScreenQuad(int at, float x0, float y0, float x1, float y1,
        float x2, float y2, float x3, float y3, int cell, float alpha)
    {
        int col = cell % SnowAtlasData.Columns;
        int row = cell / SnowAtlasData.Columns;
        if (row >= SnowAtlasData.Rows) row = SnowAtlasData.Rows - 1;
        float u0 = col * (1f / SnowAtlasData.Columns);
        float v0 = row * (1f / SnowAtlasData.Rows);
        float u1 = u0 + 1f / SnowAtlasData.Columns;
        float v1 = v0 + 1f / SnowAtlasData.Rows;

        Float2[] verts = _drawVerts;
        Float2[] uvs = _drawUvs;
        Color[] colors = _drawColors;

        var p0 = new Float2(x0, y0);
        var p1 = new Float2(x1, y1);
        var p2 = new Float2(x2, y2);
        var p3 = new Float2(x3, y3);
        verts[at] = p0; verts[at + 1] = p1; verts[at + 2] = p2;
        verts[at + 3] = p0; verts[at + 4] = p2; verts[at + 5] = p3;

        uvs[at] = new Float2(u0, v0); uvs[at + 1] = new Float2(u1, v0); uvs[at + 2] = new Float2(u1, v1);
        uvs[at + 3] = new Float2(u0, v0); uvs[at + 4] = new Float2(u1, v1); uvs[at + 5] = new Float2(u0, v1);

        var c = new Color(1f, 1f, 1f, Mathf.Clamp(alpha, 0f, 1f));
        colors[at] = c; colors[at + 1] = c; colors[at + 2] = c;
        colors[at + 3] = c; colors[at + 4] = c; colors[at + 5] = c;
    }

    private void WriteDegenerate(int at)
    {
        var off = new Float2(-10000f, -10000f);
        Float2[] verts = _drawVerts;
        verts[at] = off; verts[at + 1] = off; verts[at + 2] = off;
        verts[at + 3] = off; verts[at + 4] = off; verts[at + 5] = off;
        var uv0 = new Float2(0f, 0f);
        Float2[] uvs = _drawUvs;
        uvs[at] = uv0; uvs[at + 1] = uv0; uvs[at + 2] = uv0;
        uvs[at + 3] = uv0; uvs[at + 4] = uv0; uvs[at + 5] = uv0;
        var clear = new Color(1f, 1f, 1f, 0f);
        Color[] colors = _drawColors;
        colors[at] = clear; colors[at + 1] = clear; colors[at + 2] = clear;
        colors[at + 3] = clear; colors[at + 4] = clear; colors[at + 5] = clear;
    }

    private void Build(Vector3 center, float coverageRadiusCm, int budget)
    {
        _rngState = 0x9E3779B9u;
        _builtBudget = budget;
        _builtCoverage = coverageRadiusCm;
        _layers = new LayerRuntime[LayerCount];
        _simulatedCount = 0;

        int remaining = budget;
        for (int layerIndex = 0; layerIndex < LayerCount; layerIndex++)
        {
            LayerDef def = LayerDefs[layerIndex];
            int count = layerIndex == LayerCount - 1
                ? Math.Max(1, remaining)
                : Math.Max(1, (int)Math.Round(budget * def.BudgetRatio));
            remaining -= count;
            _simulatedCount += count;

            var layer = new LayerRuntime
            {
                WindowRadius = Mathf.Clamp(coverageRadiusCm * def.WindowRadiusFactor,
                    def.WindowMinRadius, def.WindowMaxRadius),
            };
            var flakes = new Flake[count];
            for (int i = 0; i < count; i++)
                flakes[i] = MakeFlake(def, layer.WindowRadius, center);
            layer.Flakes = flakes;
            _layers[layerIndex] = layer;
        }

        int vertexCount = budget * VertsPerFlake;
        _drawVerts = new Float2[vertexCount];
        _drawUvs = new Float2[vertexCount];
        _drawColors = new Color[vertexCount];
        _hasContent = false;
        _initialized = true;
        _lastCenter = center;
    }

    private void SeedAll(Vector3 center)
    {
        for (int layerIndex = 0; layerIndex < LayerCount; layerIndex++)
        {
            LayerDef def = LayerDefs[layerIndex];
            LayerRuntime layer = _layers[layerIndex];
            Flake[] flakes = layer.Flakes;
            for (int i = 0; i < flakes.Length; i++)
            {
                float angle = Next01() * Mathf.TwoPi;
                float rad = Mathf.Sqrt(Next01()) * layer.WindowRadius;
                float bottom = center.Y - def.DownCm;
                flakes[i].Position = new Vector3(
                    center.X + Mathf.Cos(angle) * rad,
                    bottom + Next01() * (def.UpCm + def.DownCm),
                    center.Z + Mathf.Sin(angle) * rad);
            }
        }
        _lastCenter = center;
    }

    private Flake MakeFlake(LayerDef def, float windowRadius, Vector3 center)
    {
        float angle = Next01() * Mathf.TwoPi;
        float rad = Mathf.Sqrt(Next01()) * windowRadius;
        float bottom = center.Y - def.DownCm;
        float speedScale = Next01() < .3f ? .25f : 1f;
        return new Flake
        {
            Position = new Vector3(
                center.X + Mathf.Cos(angle) * rad,
                bottom + Next01() * (def.UpCm + def.DownCm),
                center.Z + Mathf.Sin(angle) * rad),
            Radius = Mathf.Lerp(def.RadiusMin, def.RadiusMax, Next01() * Next01()),
            FallSpeed = Mathf.Lerp(def.FallMin, def.FallMax, Next01()),
            SwayAmp = Mathf.Lerp(def.SwayMin, def.SwayMax, Next01()),
            SwayFreq = Mathf.Lerp(def.FreqMin, def.FreqMax, Next01()),
            SwayPhase = Next01() * Mathf.TwoPi,
            TurbAmp = Mathf.Lerp(def.TurbMin, def.TurbMax, Next01()),
            Rank = Next01(),
            TwinkleSpeed = Mathf.Lerp(.7f, 2.2f, Next01()),
            TwinklePhase = Next01() * Mathf.TwoPi,
            // 三轴姿态在整个球面上随机分布，避免所有雪晶都"正对镜头"显得像二维贴纸。
            Yaw = Next01() * Mathf.TwoPi,
            Pitch = Mathf.Lerp(-1.5708f, 1.5708f, Next01()),
            Roll = Next01() * Mathf.TwoPi,
            YawSpeed = Mathf.Lerp(-.85f, .85f, Next01()) * speedScale,
            PitchSpeed = Mathf.Lerp(-1.10f, 1.10f, Next01()) * speedScale,
            RollSpeed = Mathf.Lerp(-1.25f, 1.25f, Next01()) * speedScale,
            Variant = PickVariant(def),
        };
    }

    private int PickVariant(LayerDef def)
    {
        float total = 0f;
        for (int i = 0; i < def.VariantWeights.Length; i++) total += def.VariantWeights[i];
        float roll = Next01() * total;
        for (int i = 0; i < def.VariantWeights.Length; i++)
        {
            roll -= def.VariantWeights[i];
            if (roll <= 0f) return def.Variants[i];
        }
        return def.Variants[def.Variants.Length - 1];
    }

    private static float Smooth01(float x)
    {
        x = Mathf.Saturate(x);
        return x * x * (3f - 2f * x);
    }

    private static float Wrap(float value, float min, float range)
    {
        float span = range - min;
        float t = value - min;
        t -= Mathf.Floor(t / span) * span;
        return t + min;
    }

    private float Next01()
    {
        uint x = _rngState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rngState = x;
        return (x & 0xFFFFFF) / 16777215f;
    }

    /// <summary>二维 value noise（0–1），与 <see cref="WeatherEffects"/> 的云团扰动同源。</summary>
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
}
