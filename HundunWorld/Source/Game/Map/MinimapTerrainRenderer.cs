using System;
using FlaxEngine;
using HundunWorld.Game;

namespace HundunWorld.Game.Map
{
    /// <summary>
    /// 小地图实时地形渲染：把 NarrativePro 插件 <c>MapTileBaker</c> 的「俯视正交相机 + 离屏渲染」
    /// 思路改造成运行时单相机，把玩家周围 <c>NavigationRange</c> 内的正式场景（地形网格、植被、建筑等）
    /// 渲染到一张小尺寸 <see cref="GPUTexture"/>，供 <c>InkMinimap</c> 裁成圆盘。
    /// <para>
    /// <b>为什么不再用行星瓦片 <c>PlanetMapTileSource</c>：</b>行星瓦片最细一级（L15）每瓦片约 3.05 km、
    /// 每纹素约 11.9 m，而战斗 HUD 小地图半径只有 12 m（±2 个纹素），整张圆盘只会是一块被放大成纯色的草地；
    /// 本地正交相机直接看正式地形与场景物件，在小半径下仍有可用细节，也天然包含玩家周围的建筑/植被。
    /// </para>
    /// <para>
    /// <b>开销控制：</b>渲染任务按需 one-shot 启用（仅移动超过半径 10% / 缩放变化 / 静止 2 秒时请求一帧），
    /// 平时 <c>Enabled=false</c>；圆盘内每帧按玩家实时位置平移采样，既不卡顿也不逐帧重渲染整套场景。
    /// </para>
    /// </summary>
    public sealed class MinimapTerrainRenderer
    {
        /// <summary>输出贴图边长（像素）。</summary>
        public const int TextureSize = 256;

        /// <summary>渲染窗口相对小地图可视半径的外扩倍率：给两次重渲染之间的平移留余量，避免圆盘露边。</summary>
        public const float Overscan = 1.25f;

        /// <summary>相机基础高度（cm）：正交俯视只需保证在玩家附近地形之上，不受视差影响。</summary>
        private const float BaseCameraHeight = 8000f;

        /// <summary>
        /// 相机高度上限（cm）：只用于近景地形窗口内，别把相机抬得太高（高度雾/远景背景会冲淡画面）。
        /// </summary>
        private const float MaxCameraHeight = 120000f;

        private const float CameraNearPlane = 10f;

        /// <summary>玩家位置相对上次渲染中心移动超过该距离（cm）就立刻重新居中渲染，保证圆盘中心永远是当前位置。</summary>
        private const float MoveEpsilonCm = 0.5f;

        /// <summary>初始化后稍等一帧再取投影矩阵（等新 Actor 完成场景注册/变换刷新）。</summary>
        private const float InitialWarmupSeconds = 0.02f;

        /// <summary>静止时定期刷新一帧，反映附近其他角色/动态物变化。</summary>
        private const float IdleRefreshInterval = 2f;

        private static MinimapTerrainRenderer _shared;

        /// <summary>全局共享实例：传统/V2 HUD 切换时复用同一套相机/纹理。</summary>
        public static MinimapTerrainRenderer Shared => _shared ?? (_shared = new MinimapTerrainRenderer());

        /// <summary>释放共享实例（幂等）：离开 GameWorld 或打开全屏大地图时调用。</summary>
        public static void ReleaseShared()
        {
            var renderer = _shared;
            _shared = null;
            renderer?.Dispose();
        }

        private GPUTexture _texture;
        private SceneRenderTask _task;
        private EmptyActor _cameraRoot;
        private Camera _camera;
        private FlaxEngine.Scene _hostScene;

        private bool _initialized;
        private bool _disposed;
        private bool _hasRenderedPose;
        private bool _hasTexture;
        private bool _loggedReady;
        private bool _loggedCalibration;

        private float _initRetryTimer;
        private float _initWarmup;
        private float _sinceRender;
        private int _framesToRender;

        private Vector3 _renderedPlayer;
        private float _renderedRange;
        private float _uSign = 1f;
        private float _northNdcSign = 1f;

        /// <summary>当前可采样的地形贴图；尚未出图时为 null。</summary>
        public GPUTexture Texture => _hasTexture && _texture != null && _texture.IsAllocated ? _texture : null;

        /// <summary>贴图已出图且带有渲染中心信息，可绘制。</summary>
        public bool IsReady => Texture != null && _hasRenderedPose;

        /// <summary>最近一次渲染时的玩家位置（贴图中心对应的世界坐标）。</summary>
        public Vector3 RenderedPlayer => _renderedPlayer;

        /// <summary>最近一次渲染覆盖的世界半径（cm，已含 <see cref="Overscan"/>）。</summary>
        public float RenderedRange => _renderedRange;

        /// <summary>世界 +X（东）投影后的 NDC X 符号（+1 = 东在相机画面右侧），由投影矩阵标定得出。</summary>
        public float UAxisSign => _uSign;

        /// <summary>
        /// 世界 -Z（北）投影后的 NDC Y 符号（+1 = 北在相机画面上方），由投影矩阵标定得出。
        /// 注意：离屏 RenderTask 贴图在 Render2D 采样时竖直翻转，调用方换算 V 时要按此符号取反。
        /// </summary>
        public float NorthNdcSign => _northNdcSign;

        /// <summary>给日志/排查用的状态文本。</summary>
        public string Status { get; private set; } = "实时地形相机未初始化";

        private MinimapTerrainRenderer()
        {
        }

        /// <summary>
        /// 每帧驱动：按需为玩家当前位置请求一帧正交地形渲染。不可用时静默返回，由调用方保留水墨圆底。
        /// </summary>
        /// <param name="playerPos">当前玩家世界位置（cm）。</param>
        /// <param name="range">小地图可视世界半径（cm）。</param>
        /// <param name="dt">帧间隔（秒）。</param>
        public void Tick(Vector3 playerPos, float range, float dt)
        {
            if (_disposed) return;
            if (!(range > 0f) || !float.IsFinite(range)) return;
            if (!(dt > 0f) || !float.IsFinite(dt)) dt = 0f;

            if (_initRetryTimer > 0f) _initRetryTimer -= dt;
            if (_initWarmup > 0f) _initWarmup -= dt;

            // 上一帧的 one-shot 渲染已经发生：先关掉任务；若本帧玩家继续移动会立即重新打开，
            // 所以“移动中每帧重渲染、静止后自动停”都由同一套倒计完成。
            if (_framesToRender > 0)
            {
                _framesToRender--;
                if (_framesToRender == 0)
                {
                    if (_task != null) _task.Enabled = false;
                    if (!_hasTexture)
                    {
                        _hasTexture = true;
                        Status = "实时地形相机已出图";
                        if (!_loggedReady)
                        {
                            _loggedReady = true;
                            FlaxEngine.Debug.Log(
                                $"[InkMinimap] 实时地形底图就绪：{TextureSize}x{TextureSize} 正交相机渲染正式场景地形");
                        }
                    }
                }
            }

            if (!EnsureInitialized()) return;

            _sinceRender += dt;

            bool needRender = !_hasRenderedPose;
            if (!needRender)
            {
                float dx = playerPos.X - _renderedPlayer.X;
                float dz = playerPos.Z - _renderedPlayer.Z;
                // 玩家一动就立刻把相机重新摆到当前位置（不再靠两张贴图之间的 UV 平移找补）：
                // 圆盘中心 = 贴图中心 = 玩家当前 X/Z，不会出现“人还在正中、地形却偏了”的滞后。
                if (dx * dx + dz * dz > MoveEpsilonCm * MoveEpsilonCm) needRender = true;
                else if (Mathf.Abs(range - _renderedRange / Overscan) > range * 0.001f) needRender = true;
                else if (Mathf.Abs(playerPos.Y - _renderedPlayer.Y) > 800f) needRender = true;
                else if (_sinceRender >= IdleRefreshInterval) needRender = true;
            }

            if (!needRender || _initWarmup > 0f) return;

            PrepareRender(playerPos, range);

            if (_task != null)
            {
                _task.Enabled = true;
                _task.CameraCut();
                _framesToRender = 1;
                _sinceRender = 0f;
                _hasRenderedPose = true;
            }
        }

        /// <summary>小地图不可见时停掉尚未渲染的 one-shot 任务（保留贴图与相机，回来即可继续）。</summary>
        public void Pause()
        {
            if (_task != null && _framesToRender > 0)
            {
                _framesToRender = 0;
                _task.Enabled = false;
                // 首帧还没出图就暂停：撤销“已摆好相机”的标记，恢复可见时立刻重排首帧
                if (!_hasTexture) _hasRenderedPose = false;
            }
        }

        private bool EnsureInitialized()
        {
            if (_initialized) return _task != null && _camera != null && _cameraRoot != null;
            if (_initRetryTimer > 0f) return false;

            var local = HundunWorldGame.Instance?.LocalPlayerActor;
            var scene = local != null ? local.Scene : null;
            if (scene == null)
            {
                _initRetryTimer = 0.5f;
                return false;
            }

            var desc = GPUTextureDescription.New2D(TextureSize, TextureSize, PixelFormat.R8G8B8A8_UNorm);
            var texture = new GPUTexture();
            // GPUTexture.Init 返回 true 表示失败（0=成功）
            if (texture.Init(ref desc))
            {
                FlaxEngine.Object.Destroy(texture);
                _initRetryTimer = 10f;
                Status = "GPUTexture 初始化失败";
                FlaxEngine.Debug.LogWarning("[InkMinimap] 实时地形底图 GPUTexture 初始化失败（保留水墨圆底）");
                return false;
            }

            var cameraRoot = new EmptyActor { Name = "InkMinimapTerrainCamera" };
            if (Level.SpawnActor(cameraRoot, scene))
            {
                cameraRoot = null;
                texture.ReleaseGPU();
                FlaxEngine.Object.Destroy(texture);
                _initRetryTimer = 5f;
                Status = "相机 Actor 创建失败";
                FlaxEngine.Debug.LogWarning("[InkMinimap] 实时地形相机创建失败（保留水墨圆底）");
                return false;
            }

            var camera = cameraRoot.AddChild<Camera>();
            if (camera == null)
            {
                FlaxEngine.Object.Destroy(cameraRoot);
                texture.ReleaseGPU();
                FlaxEngine.Object.Destroy(texture);
                _initRetryTimer = 5f;
                Status = "相机组件创建失败";
                FlaxEngine.Debug.LogWarning("[InkMinimap] 实时地形相机组件创建失败（保留水墨圆底）");
                return false;
            }

            camera.UsePerspective = false;
            camera.OrthographicSize = 1f; // 每帧按投影矩阵标定，不依赖引擎对正交高度的语义
            camera.NearPlane = CameraNearPlane;
            camera.FarPlane = BaseCameraHeight * 2f + 4000f;
            cameraRoot.Orientation = Quaternion.LookRotation(new Vector3(0f, -1f, 0f), new Vector3(0f, 0f, -1f));

            var task = new SceneRenderTask
            {
                Order = -200,
                Output = texture,
                Camera = camera,
                ActorsSource = ActorsSources.Scenes,
                Enabled = false,
            };
            // 小地图只要干净的俯视地面：关掉后处理/阴影/雾，减少 256² 离屏渲染开销与鬼影。
            task.ViewFlags &= ~(ViewFlags.Bloom | ViewFlags.LensFlares | ViewFlags.EyeAdaptation
                | ViewFlags.MotionBlur | ViewFlags.DepthOfField | ViewFlags.AntiAliasing
                | ViewFlags.SSR | ViewFlags.AO | ViewFlags.GI | ViewFlags.Reflections
                | ViewFlags.Particles | ViewFlags.Fog | ViewFlags.Shadows | ViewFlags.ContactShadows);

            _texture = texture;
            _cameraRoot = cameraRoot;
            _camera = camera;
            _task = task;
            _hostScene = scene;
            _initialized = true;
            _hasRenderedPose = false;
            _hasTexture = false;
            _framesToRender = 0;
            _sinceRender = 0f;
            _initWarmup = InitialWarmupSeconds; // 等一帧让新 Actor 完成场景注册/变换刷新后再取投影矩阵
            Status = "实时地形相机待首帧";

            Level.SceneUnloading -= OnSceneUnloading;
            Level.SceneUnloading += OnSceneUnloading;
            return true;
        }

        /// <summary>
        /// 摆放正交相机并用 <see cref="Camera.GetMatrices"/> 标定视幅与画面方向：
        /// 不猜 <see cref="Camera.OrthographicSize"/> 是整高还是半高，也不猜顶视相机朝上的是 -Z 还是 +Z，
        /// 全部以引擎返回的视图投影矩阵为准。
        /// </summary>
        private void PrepareRender(Vector3 playerPos, float range)
        {
            float renderedRange = range * Overscan;
            float cameraHeight = Mathf.Clamp(range * 1.0f + 6000f, BaseCameraHeight, MaxCameraHeight);

            _cameraRoot.Position = new Vector3(playerPos.X, playerPos.Y + cameraHeight, playerPos.Z);
            _cameraRoot.Orientation = Quaternion.LookRotation(new Vector3(0f, -1f, 0f), new Vector3(0f, 0f, -1f));

            _camera.UsePerspective = false;
            _camera.OrthographicSize = 1f;
            _camera.NearPlane = CameraNearPlane;
            _camera.FarPlane = cameraHeight * 2f + 4000f;

            var viewport = new Viewport(0f, 0f, TextureSize, TextureSize);
            _camera.GetMatrices(out var view, out var projection, ref viewport);
            var viewProjection = view * projection;

            var eastPoint = new Vector3(playerPos.X + renderedRange, playerPos.Y, playerPos.Z);
            var northPoint = new Vector3(playerPos.X, playerPos.Y, playerPos.Z - renderedRange);
            var eastClip = Vector3.TransformCoordinate(eastPoint, viewProjection);
            var northClip = Vector3.TransformCoordinate(northPoint, viewProjection);

            float eastNdc = eastClip.X;
            float northNdc = northClip.Y;

            if (float.IsFinite(eastNdc) && Mathf.Abs(eastNdc) > 1e-5f)
            {
                _camera.OrthographicSize = Mathf.Abs(eastNdc);
                _uSign = eastNdc >= 0f ? 1f : -1f;
            }
            else
            {
                _camera.OrthographicSize = 2f * renderedRange;
                _uSign = 1f;
            }

            _northNdcSign = northNdc >= 0f ? 1f : -1f;

            if (!_loggedCalibration)
            {
                _loggedCalibration = true;
                FlaxEngine.Debug.Log(
                    $"[InkMinimap] 实时地形相机标定：eastNdc={eastNdc:F3} northNdc={northNdc:F3} " +
                    $"orthoSize={_camera.OrthographicSize:F1} range={range:F0} uSign={_uSign} northSign={_northNdcSign}");
            }

            _renderedPlayer = playerPos;
            _renderedRange = renderedRange;
        }

        private void OnSceneUnloading(FlaxEngine.Scene scene, Guid sceneId)
        {
            if (!_initialized || scene == null || scene != _hostScene) return;

            FlaxEngine.Debug.Log("[InkMinimap] 宿主场景卸载，释放实时地形相机");
            Teardown(false);
            Status = "宿主场景卸载，待重建";
        }

        private void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Teardown(true);
        }

        private void Teardown(bool destroyActors)
        {
            Level.SceneUnloading -= OnSceneUnloading;

            _framesToRender = 0;
            _hasRenderedPose = false;
            _hasTexture = false;
            _loggedReady = false;
            _loggedCalibration = false;

            if (_task != null)
            {
                try
                {
                    _task.Enabled = false;
                    _task.Camera = null;
                    _task.Output = null;
                }
                catch
                {
                }

                FlaxEngine.Object.Destroy(_task);
                _task = null;
            }

            if (_texture != null)
            {
                try
                {
                    _texture.ReleaseGPU();
                }
                catch
                {
                }

                FlaxEngine.Object.Destroy(_texture);
                _texture = null;
            }

            if (_cameraRoot != null)
            {
                if (destroyActors && !Engine.IsRequestingExit)
                    FlaxEngine.Object.Destroy(_cameraRoot);
                _cameraRoot = null;
            }

            _camera = null;
            _hostScene = null;
            _initialized = false;
            Status = "实时地形相机已释放";
        }
    }
}
