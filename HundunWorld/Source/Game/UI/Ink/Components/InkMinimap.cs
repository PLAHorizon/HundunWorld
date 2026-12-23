using System;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.Map;
using HundunWorld.Game.Navigation;
using HundunWorld.Game.Network;
using HundunWorld.Game.Planet;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Components
{
    /// <summary>
    /// 小地图实体类型枚举。
    /// 用于 <see cref="InkMinimap.AddEntity"/> 标记实体阵营，
    /// 不同阵营绘制不同颜色的点位。
    /// </summary>
    public enum InkMinimapEntityType
    {
        /// <summary>玩家本体 — 青色（固定钉在小地图圆心）</summary>
        Player,

        /// <summary>友方 — 翡翠亮色</summary>
        Friendly,

        /// <summary>敌方 — 朱红亮色</summary>
        Enemy,

        /// <summary>NPC — 鎏金亮色</summary>
        NPC,

        /// <summary>点击移动的目的地 — 纸白实心点 + 环描边，与阵营/交互点区分</summary>
        Destination
    }

    /// <summary>
    /// 圆形小地图外框样式。
    /// </summary>
    public enum InkMinimapFrameStyle
    {
        /// <summary>普通圆形（默认）：圆内透明，仅一圈细圆环轮廓 + 方位字，场景可从圆内透出。</summary>
        Plain,

        /// <summary>雷达：在圆内叠加同心圆网格、十字线与四方位点（旧样式）。</summary>
        Radar,

        /// <summary>贴图：用 <see cref="InkMinimap.FrameTexture"/> 作外框贴图，取代矢量细圆环。</summary>
        Texture
    }

    /// <summary>
    /// 圆形小地图。
    /// 默认 <see cref="InkMinimapFrameStyle.Plain"/>：圆内透明、只保留一圈细圆环，
    /// 实体点位与地形快照直接浮于场景之上；另有雷达网格样式与贴图外框（预留）。
    /// 实体坐标 relativeX/relativeZ 范围为 -1~1，线性映射到小地图半径内。
    /// </summary>
    public class InkMinimap : ContainerControl
    {
        /// <summary>圆形边框的分段数（越大越圆滑）</summary>
        private const int CircleSegments = 64;

        /// <summary>细圆环厚度（像素）</summary>
        private const float RingThickness = 1f;

        /// <summary>外框样式。默认普通圆形。</summary>
        public InkMinimapFrameStyle FrameStyle { get; set; } = InkMinimapFrameStyle.Plain;

        /// <summary>
        /// 外框贴图（预留接口）。<see cref="FrameStyle"/> 为 <see cref="InkMinimapFrameStyle.Texture"/> 时生效：
        /// 按控件矩形（再外扩 <see cref="FrameTextureInflate"/> 像素）拉伸绘制，取代矢量细圆环；
        /// 未赋值时自动回退为细圆环。贴图可用 <c>Content.LoadAsync&lt;Texture&gt;(路径)</c> 载入。
        /// </summary>
        public Texture FrameTexture { get; set; }

        /// <summary>外框贴图相对控件矩形的外扩像素（贴图自带外扩装饰时使用）。</summary>
        public float FrameTextureInflate { get; set; }

        /// <summary>实体点位距边框的内边距，避免点位贴边</summary>
        private const float EntityPadding = 8f;

        /// <summary>常规实体点半径（像素）</summary>
        private const float EntityDotRadius = 4f;

        /// <summary>玩家实体点半径（像素），略大以突出主体</summary>
        private const float PlayerDotRadius = 5f;

        /// <summary>地形兴趣点半径（像素）</summary>
        private const float LandmarkRadius = 2.5f;

        /// <summary>实体列表（类型 + 归一化坐标 x/z，范围 -1~1）</summary>
        private System.Collections.Generic.List<(InkMinimapEntityType type, float x, float z)> _entities
            = new System.Collections.Generic.List<(InkMinimapEntityType, float, float)>();

        /// <summary>地形快照/兴趣点列表（相对坐标 + 半径 + 颜色）</summary>
        private System.Collections.Generic.List<(float x, float z, float radius, Color color)> _landmarks
            = new System.Collections.Generic.List<(float, float, float, Color)>();

        /// <summary>
        /// 视野外但仍要指路的标记（POI 勾了 <c>bPinToMapEdge</c>）：
        /// 刷新时刻相对锚点的归一化坐标（x=东/右，z=南/下，已除以 NavigationRange）+ 样式。
        /// 绘制时再扣除玩家从锚点位移的差值，贴到圆盘内缘画朝外箭头；若已进入范围则直接画点位。
        /// </summary>
        private readonly System.Collections.Generic.List<(InkMinimapEntityType type, float relX, float relZ)> _edgeMarkers
            = new System.Collections.Generic.List<(InkMinimapEntityType, float, float)>();

        /// <summary>贴边箭头距圆盘边缘的内缩像素（给三角留出图形空间）。</summary>
        private const float EdgeArrowInset = 10f;

        /// <summary>贴边箭头三角形半径（像素）。</summary>
        private const float EdgeArrowSize = 4.5f;

        /// <summary>贴边箭头三角形顶点缓冲（每帧复用，避免逐标记分配）。</summary>
        private readonly Float2[] _edgeArrowTriangle = new Float2[3];

        /// <summary>当前玩家朝向角度（度），0=正北，顺时针增加</summary>
        public float PlayerYaw { get; set; } = 0f;

        /// <summary>导航路径的世界点列（空表示当前没有自动移动）</summary>
        private readonly System.Collections.Generic.List<Vector3> _navPathWorld
            = new System.Collections.Generic.List<Vector3>();

        /// <summary>
        /// 构造函数：透明背景、不裁剪子控件。
        /// 默认尺寸 160x160，可由外部修改 <see cref="Control.Size"/>。
        /// </summary>
        public InkMinimap()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Size = new Float2(160f, 160f);
            AutoFocus = false;

            for (int i = 0; i < _terrainColors.Length; i++)
                _terrainColors[i] = TerrainTint;
        }

        /// <summary>
        /// 添加一个实体点位。
        /// 坐标会被钳制到 -1~1 范围，绘制时线性映射到小地图半径内。
        /// </summary>
        /// <param name="type">实体类型（决定点位颜色）</param>
        /// <param name="relativeX">相对 X 坐标，-1=最左，1=最右</param>
        /// <param name="relativeZ">相对 Z 坐标，-1=最上，1=最下（映射到屏幕 Y 轴）</param>
        public void AddEntity(InkMinimapEntityType type, float relativeX, float relativeZ)
        {
            if (!float.IsFinite(relativeX) || !float.IsFinite(relativeZ)) return;

            // 按圆周钳制而不是逐轴钳制：正方形四角（如 1,1）离圆心 1.414，
            // 逐轴钳制会把它原样留在角落，绘制时点位会落到圆盘外。
            float x = relativeX;
            float z = relativeZ;
            float lenSq = x * x + z * z;
            if (lenSq > 1f)
            {
                float inv = 1f / Mathf.Sqrt(lenSq);
                x *= inv;
                z *= inv;
            }
            _entities.Add((type, x, z));
        }

        /// <summary>
        /// 清除所有已添加的实体点位。
        /// </summary>
        public void ClearEntities()
        {
            _entities.Clear();
            _edgeMarkers.Clear();
        }

        /// <summary>小地图显示半径（世界单位）：以玩家为中心，超出该半径的标记不显示。</summary>
        public float NavigationRange { get; set; } = 30000f;

        /// <summary>
        /// 小地图可视范围的最近/最远边界（世界单位，cm）。
        /// <para>
        /// 上限按"一屏装得下整个 level 14 区域"定：区域边长 ≈ 6.1 km（≈610,000 cm），
        /// 取 5 km 留一点余量；再远就没有任何数据源（同区 POI 都在几公里内，跨区标记尚未接入），
        /// 只会把圆盘缩成一圈空白。原上限 8000 cm（80 m）连一个村都装不下。
        /// </para>
        /// </summary>
        public const float MinNavigationRange = 200f;
        public const float MaxNavigationRange = 500000f;

        /// <summary>
        /// 按倍率缩放小地图可视范围，并立即重投影点位。
        /// <paramref name="factor"/> &lt; 1 = 放大（看得更近），&gt; 1 = 缩小（看得更远）。
        /// </summary>
        public void ZoomBy(float factor)
        {
            if (factor <= 0f) return;

            float next = Mathf.Clamp(NavigationRange * factor, MinNavigationRange, MaxNavigationRange);
            if (Mathf.Abs(next - NavigationRange) < 0.01f) return;

            NavigationRange = next;

            // 不等 0.5s 的刷新节流：按钮按下去就该立刻看到远近变化
            RefreshFromNavigation();
        }

        /// <summary>从 NarrativePro 导航刷新点位的时间间隔（秒）。</summary>
        public float NavigationRefreshInterval { get; set; } = 0.5f;

        /// <summary>
        /// 是否显示实时地形底图（默认开启）。地形由 <see cref="MinimapTerrainRenderer"/> 的
        /// 俯视正交相机渲染正式场景（地形网格 / 植被 / 建筑）得到，不是行星瓦片的纯色放大版本。
        /// </summary>
        public bool TerrainEnabled { get; set; } = true;

        /// <summary>最近一次 <see cref="RefreshFromNavigation"/> 成功取得的玩家位置，作为点位刷新时的锚点。</summary>
        private Vector3 _navPlayerAnchor;
        private bool _hasNavPlayerAnchor;

        /// <summary>每帧实时取得的玩家位置：地形相机用它连续跟随，点位/路径用它与锚点的差值做帧间平移。</summary>
        private Vector3 _livePlayerPos;
        private bool _hasLivePlayerPos;

        /// <summary>小地图地形圆盘扇形顶点缓冲（每帧复用，避免逐帧分配）。</summary>
        private readonly Float2[] _terrainVerts = new Float2[CircleSegments + 1];
        private readonly Float2[] _terrainUvs = new Float2[CircleSegments + 1];
        private readonly Color[] _terrainColors = new Color[CircleSegments + 1];
        private readonly ushort[] _terrainIndices = CreateTerrainFanIndices();

        /// <summary>实时地形贴图略压成偏冷的墨绿调（0.88/0.90/0.88），与暗色 HUD 协调。</summary>
        private static readonly Color TerrainTint = new Color(0.88f, 0.90f, 0.88f, 1f);

        /// <summary>
        /// 本地角色图标颜色：青色（与友方翡翠绿、NPC 金、敌人朱红区分开）。
        /// </summary>
        private static readonly Color PlayerCyan = new Color(52f / 255f, 227f / 255f, 240f / 255f, 1f);

        /// <summary>
        /// 实时正交相机底图的最大可视半径（cm）。
        /// <para>
        /// 近景地形常驻窗口只有 5×5 patch（约 2.54 km，半宽 1.27 km），再往外壳层当前在 PIE 里
        /// 建不出 Model（<c>new Model()</c> 失败），会直接露出天空/浅色背景 —— 就是缩小到最后
        /// 三档时整盘变白的原因。因此视野超过近景窗口覆盖范围前就切到行星瓦片底图（与大地图同源的真实地形）。
        /// 950 m 时正交相机视野半宽 950×1.25 = 1.1875 km，仍在窗口内。
        /// </para>
        /// </summary>
        private const float MaxLiveTerrainRange = 95000f;

        /// <summary>远距离底图：行星瓦片演化地形图层（与大地图同一份 <see cref="PlanetMapTileSource"/>）。</summary>
        private readonly InkMapTerrainLayer _terrain = new InkMapTerrainLayer();

        private float _terrainRetryTimer;
        private bool _terrainInitFailureLogged;

        /// <summary>
        /// 小地图共用的行星瓦片服务：同一时间只保留一份（64 槽 GPU 纹理 + 常驻 worker + DEM 栅格）。
        /// 仅在缩小到需要远距离底图时装配，离开 GameWorld / 打开大地图时由宿主释放。
        /// </summary>
        private static PlanetMapTileSource _sharedTerrainSource;
        private static uint _sharedTerrainVersion;

        private static ushort[] CreateTerrainFanIndices()
        {
            var indices = new ushort[CircleSegments * 3];
            for (int i = 0; i < CircleSegments; i++)
            {
                int ringA = i + 1;
                int ringB = i + 1 == CircleSegments ? 1 : i + 2;
                indices[i * 3] = 0;
                indices[i * 3 + 1] = (ushort)ringA;
                indices[i * 3 + 2] = (ushort)ringB;
            }
            return indices;
        }

        /// <summary>
        /// 释放小地图共用的地形资源（幂等）：实时正交相机贴图 + 远距离行星瓦片服务。
        /// 保留旧方法名以兼容现有调用点（离开 GameWorld / 打开全屏大地图时回收）。
        /// </summary>
        public static void ReleaseSharedTerrainSource()
        {
            try
            {
                MinimapTerrainRenderer.ReleaseShared();
            }
            catch (Exception e)
            {
                FlaxEngine.Debug.LogWarning("[InkMinimap] 释放实时地形相机失败：" + e.Message);
            }

            var source = _sharedTerrainSource;
            _sharedTerrainSource = null;
            _sharedTerrainVersion = 0;
            if (source == null) return;

            try
            {
                source.Dispose();
            }
            catch (Exception e)
            {
                FlaxEngine.Debug.LogWarning("[InkMinimap] 释放远距离地形瓦片服务失败：" + e.Message);
            }
        }

        private static PlanetMapTileSource GetOrCreateSharedTerrainSource(uint terrainVersion)
        {
            if (_sharedTerrainSource != null &&
                _sharedTerrainVersion == terrainVersion &&
                !_sharedTerrainSource.IsFailed)
                return _sharedTerrainSource;

            ReleaseSharedTerrainSource();

            var source = PlanetMapTileSource.CreateFromDem(terrainVersion);
            _sharedTerrainSource = source;
            _sharedTerrainVersion = terrainVersion;
            return source;
        }

        /// <summary>
        /// 缩小到近景窗口之外后，按需装配行星瓦片底图服务（与大地图共用）。失败时保留墨色圆底并按节流重试。
        /// </summary>
        private void EnsureTerrainSource(float dt)
        {
            if (!TerrainEnabled)
            {
                if (_terrain.Source != null) _terrain.Source = null;
                return;
            }

            uint terrainVersion = PlanetRegionTransfers.Caliber.TerrainVersion;
            if (terrainVersion == 0) terrainVersion = 1;

            if (_terrain.Source != null)
            {
                if (ReferenceEquals(_terrain.Source, _sharedTerrainSource) &&
                    _sharedTerrainVersion == terrainVersion &&
                    !_terrain.Source.IsFailed)
                    return;
                _terrain.Source = null;
            }

            _terrainRetryTimer -= dt;
            if (_terrainRetryTimer > 0f) return;
            _terrainRetryTimer = 5f;

            try
            {
                _terrain.Source = GetOrCreateSharedTerrainSource(terrainVersion);
                _terrainRetryTimer = 0f;
            }
            catch (Exception e)
            {
                _terrain.Source = null;
                _terrainRetryTimer = 30f;
                if (!_terrainInitFailureLogged)
                {
                    _terrainInitFailureLogged = true;
                    FlaxEngine.Debug.LogWarning("[InkMinimap] 远距离地形底图装配失败（保留墨色圆底）：" + e.Message);
                }
            }
        }

        private float _navRefreshTimer;
        private bool _navInitialized;

        /// <summary>投影后的路径像素坐标（每帧复用，避免逐帧分配）</summary>
        private readonly System.Collections.Generic.List<Float2> _navPathScreen
            = new System.Collections.Generic.List<Float2>();

        private Vector3 _navPathOrigin = Vector3.Zero;
        private bool _hasNavPathOrigin;

        public override void Update(float dt)
        {
            base.Update(dt);

            // 首次更新立刻投影一次：否则玩家点与地形要等半个刷新周期才出现。
            if (!_navInitialized)
            {
                _navInitialized = true;
                _navRefreshTimer = NavigationRefreshInterval;
            }

            // 每帧取实时玩家位置：地形相机连续跟随、实体/路径按帧间位移平移，
            // 不等 0.5s 的导航刷新节拍（否则小地图会一格一格地跳）。
            _hasLivePlayerPos = PluginNavigationBridge.TryGetPlayerPose(out var livePos, out var liveYaw);
            if (_hasLivePlayerPos)
            {
                _livePlayerPos = livePos;
                PlayerYaw = liveYaw;
            }

            float range = NavigationRange > 0f ? NavigationRange : 1f;
            bool terrainActive = TerrainEnabled && Visible && VisibleInHierarchy && _hasLivePlayerPos;
            if (terrainActive && range <= MaxLiveTerrainRange)
            {
                // 近中景：俯视正交相机实时渲染正式场景（地形/植被/建筑）。
                MinimapTerrainRenderer.Shared.Tick(_livePlayerPos, range, dt);
            }
            else
            {
                // 远景（超出近景地形窗口）或不可见：停掉实时相机，远景改走行星瓦片底图。
                MinimapTerrainRenderer.Shared.Pause();
                if (terrainActive) EnsureTerrainSource(dt);
            }

            _navRefreshTimer += dt;
            if (_navRefreshTimer < NavigationRefreshInterval) return;

            _navRefreshTimer = 0f;
            RefreshFromNavigation();
            RefreshNavigationPath();
        }

        /// <summary>
        /// 刷新自动移动的面包屑路径。与点位刷新同频：路径本身由插件按 4Hz 重算，
        /// 这里再高频也没有新数据。目的地清除后路径随之清空。
        /// </summary>
        private void RefreshNavigationPath()
        {
            if (!PluginNavigationBridge.TryGetMoveDestinationPath(_navPathWorld))
            {
                _hasNavPathOrigin = false;
                return;
            }

            // 世界点列必须锚在与点位同一个玩家坐标上，否则路径与目的地圆点会互相错位
            if (!PluginNavigationBridge.TryGetPlayerPose(out var playerPos, out _))
            {
                _navPathWorld.Clear();
                _hasNavPathOrigin = false;
                return;
            }

            _navPathOrigin = playerPos;
            _hasNavPathOrigin = true;
        }

        /// <summary>
        /// 左键点击圆盘内部（不含外圈装饰）时触发。战斗 HUD 用它打开大地图——
        /// 小地图只显示附近一小圈，玩家点它通常是想看更大的范围。
        /// </summary>
        public event Action Clicked;

        /// <inheritdoc />
        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left)
            {
                var center = new Float2(Width * 0.5f, Height * 0.5f);
                float radius = Mathf.Min(Width, Height) * 0.5f;
                if (radius > 0f && Float2.Distance(location, center) <= radius)
                {
                    Clicked?.Invoke();
                    return true;
                }
            }

            return base.OnMouseUp(location, button);
        }

        /// <summary>
        /// 从 NarrativePro 插件导航刷新玩家位置/朝向与 POI 点位（玩家为圆心，坐标归一化到 -1~1）。
        /// <para>
        /// 插件导航不可用（场景无 MapTileBoundsActor / 无 POI / 无导航组件）时返回 false 且**不清空**现有点位，
        /// 因此既有调用方（AddEntity 手工喂数据）的展示不受影响。
        /// </para>
        /// </summary>
        /// <returns>是否完成刷新。</returns>
        public bool RefreshFromNavigation()
        {
            var views = new System.Collections.Generic.List<MapMarkerView>();
            bool hasNavigationMarkers = PluginNavigationBridge.TryGetMarkers(views);
            if (!PluginNavigationBridge.TryGetPlayerPose(out var playerPos, out var yaw)) return false;

            _navPlayerAnchor = playerPos;
            _hasNavPlayerAnchor = true;
            PlayerYaw = yaw;
            ClearEntities();

            AddEntity(InkMinimapEntityType.Player, 0f, 0f);

            float range = NavigationRange <= 0f ? 1f : NavigationRange;
            if (hasNavigationMarkers)
            {
                foreach (var v in views)
                {
                    // 迷雾语义：小地图只显示已发现的目标；未发现的 POI 由世界地图以「？」提示方位
                    if (v.IsDiscoverable && !v.Discovered) continue;

                    float x = (v.WorldPosition.X - playerPos.X) / range;
                    float z = (v.WorldPosition.Z - playerPos.Z) / range;

                    // 支持快速旅行的 POI 用翡翠色（友方样式）区分，其余按 NPC 样式；
                    // 移动目的地走独立样式（实心点 + 环）
                    var type = v.Tag == PluginNavigationBridge.MoveDestinationTag
                        ? InkMinimapEntityType.Destination
                        : (v.SupportsFastTravel ? InkMinimapEntityType.Friendly : InkMinimapEntityType.NPC);

                    // 圆盘范围判定必须用圆周而不是外接正方形：落在正方形四角、但
                    // 离圆心超过 NavigationRange 的目标若按点位画，会被画到圆盘外。
                    if (x * x + z * z > 1f)
                    {
                        // 视野外：只有显式要求贴边的标记（界碑等）才在圆盘内缘挂一个方向箭头。
                        // 方向仍是"玩家→标记"的平面方向：同区（区域边长 ≈ 6.1 km）内
                        // 局地平面与大圆方位的差可以忽略，跨区标记目前没有数据源。
                        if (!v.PinToMapEdge) continue;
                        if (!TryGetUnitDirection(x, z, out _, out _)) continue;
                        _edgeMarkers.Add((type, x, z));
                        continue;
                    }

                    AddEntity(type, x, z);
                }
            }

            // 队友点位：DS 同步到的 Actor 才算；超出 NavigationRange 的直接忽略。
            AddPartyEntities(playerPos, range);
            return true;
        }

        /// <summary>
        /// 把视野外的相对坐标（已除以 <see cref="NavigationRange"/>）压到单位圆上，
        /// 得到贴边箭头方向。与玩家重合（长度为 0）或非有限值时返回 false。
        /// </summary>
        private static bool TryGetUnitDirection(float x, float z, out float dirX, out float dirZ)
        {
            dirX = 0f;
            dirZ = 0f;

            float len = Mathf.Sqrt(x * x + z * z);
            if (!(len > 1e-4f) || float.IsNaN(len) || float.IsInfinity(len)) return false;

            dirX = x / len;
            dirZ = z / len;
            return true;
        }

        /// <summary>
        /// 队伍成员点位：只用本地同步到的真实 Actor 位置，超出小地图半径则忽略；
        /// 不在线或尚未同步（不在 AOI）的队友不画，避免编造位置。
        /// </summary>
        private void AddPartyEntities(Vector3 playerPos, float range)
        {
            var team = TeamClientService.Instance.CurrentTeam;
            if (team?.Members == null || range <= 0f) return;
            ulong selfId = HundunWorld.Game.HundunWorldGame.Instance?.PlayerId ?? 0UL;

            foreach (var member in team.Members)
            {
                if (member == null || member.CharacterId == 0UL || member.CharacterId == selfId) continue;
                var actor = HundunWorld.Game.FlaxActorSyncSystem.Instance?.GetActorForEntity(member.CharacterId);
                if (actor == null) continue;

                float x = (actor.Position.X - playerPos.X) / range;
                float z = (actor.Position.Z - playerPos.Z) / range;
                if (x * x + z * z > 1f) continue;
                AddEntity(InkMinimapEntityType.Friendly, x, z);
            }
        }

        /// <summary>
        /// 添加一个地形快照/兴趣点。
        /// 用于在地图上绘制地形块（水域、山地、建筑等）。
        /// </summary>
        /// <param name="relativeX">相对 X 坐标，-1=最左，1=最右</param>
        /// <param name="relativeZ">相对 Z 坐标，-1=最上，1=最下</param>
        /// <param name="radius">相对半径（0~1），决定地形块在小地图上的大小</param>
        /// <param name="color">地形块颜色</param>
        public void AddLandmark(float relativeX, float relativeZ, float radius, Color color)
        {
            _landmarks.Add((
                Mathf.Clamp(relativeX, -1f, 1f),
                Mathf.Clamp(relativeZ, -1f, 1f),
                Mathf.Clamp(radius, 0.02f, 1f),
                color));
        }

        /// <summary>
        /// 清除所有地形快照/兴趣点。
        /// </summary>
        public void ClearLandmarks()
        {
            _landmarks.Clear();
        }

        /// <inheritdoc />
        public override void Draw()
        {
            if (!Visible || Width <= 0f || Height <= 0f)
                return;

            var center = new Float2(Width * 0.5f, Height * 0.5f);
            float radius = Mathf.Min(Width, Height) * 0.5f;
            if (radius <= 0f)
                return;

            float innerRadius = Mathf.Max(0f, radius - RingThickness);
            float entityRadius = Mathf.Max(0f, radius - RingThickness - EntityPadding);

            // 圆内底色：HUD 叠在 3D 世界上，亮场景（雪地/沙漠）里没有底色时圆盘与方位字几乎看不见。
            // 半透明墨底（0.5）既压住背景又保留一点透视感，与 HUD 其它浮层口径一致。
            var discBase = InkWashTheme.BaseDefault;
            InkRenderHelper.FillCircle(center, radius, new Color(discBase.R, discBase.G, discBase.B, 0.50f));

            // 1.5 实时地形底图：俯视正交相机渲染的玩家周围正式场景，圆内按玩家中心与
            //     NavigationRange 采样，和下面的点位共用同一范围口径；未就绪时自然露出上面的水墨圆底。
            DrawTerrain(center, entityRadius);

            // 2. 雷达样式专属：四方位点 + 同心圆网格（普通圆形不画，保持圆内干净）
            if (FrameStyle == InkMinimapFrameStyle.Radar)
            {
                DrawCompassMarks(center, radius);
                DrawRangeRings(center, innerRadius);
            }

            // 2. 地形快照 / 兴趣点（半透明块）
            for (int i = 0; i < _landmarks.Count; i++)
            {
                var lm = _landmarks[i];
                float px = center.X + lm.x * entityRadius;
                float py = center.Y + lm.z * entityRadius;
                var pos = new Float2(px, py);
                float lmR = Mathf.Max(1f, lm.radius * entityRadius);
                InkRenderHelper.FillCircle(pos, lmR, lm.color);
            }

            // 3. 导航路径（自动移动中）：线画在点位之下，目的地圆点压在线端上
            DrawNavPath(center, entityRadius);

            // 4. 实体点位：点位坐标是 RefreshFromNavigation 时刻相对锚点的；玩家随后走出去的位移
            //    在这里按帧间差值扣掉，使点位与实时地形/路径保持同步而不必每帧重建导航数据。
            float shiftX = 0f, shiftZ = 0f;
            if (_hasLivePlayerPos && _hasNavPlayerAnchor)
            {
                float range = NavigationRange <= 0f ? 1f : NavigationRange;
                shiftX = (_livePlayerPos.X - _navPlayerAnchor.X) / range;
                shiftZ = (_livePlayerPos.Z - _navPlayerAnchor.Z) / range;
            }

            for (int i = 0; i < _entities.Count; i++)
            {
                var entity = _entities[i];
                float entityX = entity.x;
                float entityZ = entity.z;
                if (entity.type == InkMinimapEntityType.Player)
                {
                    // 本地角色永远钉在圆盘正中央：不参与锚点差值平移，也不信任外部传入的坐标。
                    entityX = 0f;
                    entityZ = 0f;
                }
                else
                {
                    entityX -= shiftX;
                    entityZ -= shiftZ;
                    // 按圆周钳制：逐轴钳制到 [-1,1] 仍会落在正方形四角，点位会画到圆盘外。
                    float lenSq = entityX * entityX + entityZ * entityZ;
                    if (lenSq > 1f)
                    {
                        float inv = 1f / Mathf.Sqrt(lenSq);
                        entityX *= inv;
                        entityZ *= inv;
                    }
                }

                float px = center.X + entityX * entityRadius;
                float py = center.Y + entityZ * entityRadius;
                var pos = new Float2(px, py);

                Color color = GetEntityColor(entity.type);
                float dotRadius = entity.type == InkMinimapEntityType.Player
                    ? PlayerDotRadius
                    : EntityDotRadius;

                // 玩家点位附加外发光与方向三角
                if (entity.type == InkMinimapEntityType.Player)
                {
                    Color glow = new Color(color.R, color.G, color.B, 0.35f);
                    InkRenderHelper.FillCircle(pos, dotRadius + 4f, glow);
                    DrawPlayerDirection(pos, dotRadius + 2f, PlayerYaw, color);
                }

                InkRenderHelper.FillCircle(pos, dotRadius, color);

                // 目的地：外套一圈环描边，避免与 NPC 的金色点混淆
                if (entity.type == InkMinimapEntityType.Destination)
                    DrawCircleOutline(pos, dotRadius + 4f, color, 1.5f);
            }

            // 4.5 视野外标记的贴边箭头（画在点位上、外框下；跟随玩家帧间位移实时校正）
            DrawEdgeMarkers(center, radius, entityRadius, shiftX, shiftZ);

            // 5. 外框（最上层，覆盖所有内容）：优先用贴图，否则细圆环
            if (FrameStyle == InkMinimapFrameStyle.Texture && FrameTexture != null)
            {
                float pad = FrameTextureInflate;
                var frameRect = new Rectangle(-pad, -pad, Width + pad * 2f, Height + pad * 2f);
                Render2D.DrawTexture(FrameTexture, frameRect, Color.White);
            }
            else
            {
                DrawCircleOutline(center, radius, InkWashTheme.BorderGold, RingThickness);
            }

            // 6. 方向标签（N/E/S/W）
            DrawDirectionLabels(center, radius);
        }

        /// <summary>
        /// 在圆盘内画实时地形：把 <see cref="MinimapTerrainRenderer"/> 输出的贴图按
        /// 「玩家当前 X/Z ± <see cref="NavigationRange"/>」映射到圆盘（与实体点位同一条
        /// <c>(world - player) / range × drawRadius</c> 口径）。
        /// <para>
        /// 贴图始终以玩家当前 X/Z 为正交相机中心渲染（玩家一动就重渲染），因此圆盘圆心固定采样
        /// 贴图中心，本地角色当前位置永远处于小地图正中；再乘上由投影矩阵标定的 U/V 方向符号，
        /// 保证北朝上、东朝右且与点位严格对齐。
        /// </para>
        /// </summary>
        private void DrawTerrain(Float2 center, float drawRadius)
        {
            if (!TerrainEnabled || drawRadius <= 0f) return;

            bool hasPlayerPos = _hasLivePlayerPos || _hasNavPlayerAnchor;
            if (!hasPlayerPos) return;

            Vector3 playerPos = _hasLivePlayerPos ? _livePlayerPos : _navPlayerAnchor;
            float range = NavigationRange <= 0f ? 1f : NavigationRange;

            // 远景：视野超出近景常驻地形窗口，改画行星瓦片底图（真实 DEM/混合地形，和大地图同源），
            // 避免窗口外没有几何时露出浅色天空（缩小到最后三档整盘变白）。
            if (range > MaxLiveTerrainRange)
            {
                DrawTerrainAtlas(center, drawRadius, playerPos, range);
                return;
            }

            var renderer = MinimapTerrainRenderer.Shared;
            var texture = renderer.Texture;
            if (texture == null || !renderer.IsReady) return;

            float renderedRange = renderer.RenderedRange;
            if (!(renderedRange > 0f) || !float.IsFinite(renderedRange)) return;

            float uSign = renderer.UAxisSign;
            float northSign = renderer.NorthNdcSign;

            // 贴图每帧以玩家当前 X/Z 为相机中心渲染（MinimapTerrainRenderer.Tick 只要玩家挪动
            // 超过 0.5cm 就立刻重渲染），所以圆盘圆心固定采样贴图正中心，不再做帧间 UV 平移补偿：
            // 本地角色当前位置永远对应小地图圆心，不会出现地形滞后/偏移。
            //
            // Flax 离屏 SceneRenderTask 的 GPUTexture 经 Render2D 采样时的坐标翻转与投影 NDC 不一致：
            // 实测 U 方向需取反（否则东西对调），V 方向保持投影符号（否则南北对调）：
            //   圆盘右（+X 东）→ u = 0.5 - radiusUv·uSign
            //   圆盘上（-Z 北）→ v = 0.5 - radiusUv·northSign
            _terrainVerts[0] = center;
            _terrainUvs[0] = new Float2(0.5f, 0.5f);

            float radiusUv = 0.5f * range / renderedRange;
            float step = Mathf.TwoPi / CircleSegments;
            for (int i = 0; i < CircleSegments; i++)
            {
                float angle = i * step;
                float cos = Mathf.Cos(angle);
                float sin = Mathf.Sin(angle);
                _terrainVerts[i + 1] = center + new Float2(cos * drawRadius, sin * drawRadius);

                // 圆盘上该像素对应的世界点：玩家 + (cos·range, 0, sin·range)（屏幕 y 向下 = 世界 +Z 南）
                _terrainUvs[i + 1] = new Float2(
                    0.5f - cos * radiusUv * uSign,
                    0.5f - sin * radiusUv * northSign);
            }

            Render2D.DrawTexturedTriangles(texture, _terrainIndices, _terrainVerts, _terrainUvs, _terrainColors);

            // 轻墨罩：让实时地形压进水墨 HUD，不抢实体点位与路径。
            var discBase = InkWashTheme.BaseDefault;
            InkRenderHelper.FillCircle(center, drawRadius, new Color(discBase.R, discBase.G, discBase.B, 0.14f));
        }

        /// <summary>
        /// 远景底图：与大地图同一套行星瓦片地形（<see cref="InkMapTerrainLayer.DrawInDisc"/>），
        /// 以玩家实时位置为圆心、<paramref name="range"/> 为半径裁成圆盘。
        /// </summary>
        private void DrawTerrainAtlas(Float2 center, float drawRadius, Vector3 playerPos, float range)
        {
            if (_terrain.Source == null || !_terrain.IsAvailable) return;
            if (!PluginNavigationBridge.TryGetLocalRegionFrame(out var frame)) return;

            float side = drawRadius * 2f;
            var rect = new Rectangle(center.X - drawRadius, center.Y - drawRadius, side, side);
            var projection = new InkMapProjection(
                new Float2(playerPos.X, playerPos.Z),
                range * 2f,
                new Float2(0.5f, 0.5f),
                1f,
                Float2.Zero,
                rect);
            _terrain.DrawInDisc(in projection, in frame, center, drawRadius, 0.16f);
        }

        /// <summary>
        /// 绘制视野外标记的贴边箭头：贴在圆盘内缘、尖端朝外指向目标。
        /// 颜色沿用标记样式（界碑翡翠 / NPC 金 / 目的地纸白），形状与圆内点位区分开，
        /// 让玩家一眼看出"这个还没走到，在地图外面那个方向"。
        /// </summary>
        private void DrawEdgeMarkers(Float2 center, float radius, float entityRadius, float shiftX, float shiftZ)
        {
            if (_edgeMarkers.Count == 0) return;

            float ringRadius = Mathf.Max(0f, radius - EdgeArrowInset);
            if (ringRadius <= 0f) return;

            for (int i = 0; i < _edgeMarkers.Count; i++)
            {
                var marker = _edgeMarkers[i];

                // 扣掉玩家相对锚点的位移：目标方向/是否已进入范围都按当前帧算，
                // 不能停在刷新那一刻的位置，否则走动时箭头方向会滞后甚至指向旧方位。
                float rx = marker.relX - shiftX;
                float rz = marker.relZ - shiftZ;
                float lenSq = rx * rx + rz * rz;

                if (lenSq <= 1f)
                {
                    // 已进入圆盘范围但还没到下一次刷新：直接按实时位置画点位（不等 0.5s）。
                    if (entityRadius > 0f)
                    {
                        var pos = new Float2(center.X + rx * entityRadius, center.Y + rz * entityRadius);
                        Color color = GetEntityColor(marker.type);
                        InkRenderHelper.FillCircle(pos, EntityDotRadius, color);
                        if (marker.type == InkMinimapEntityType.Destination)
                            DrawCircleOutline(pos, EntityDotRadius + 4f, color, 1.5f);
                    }
                    continue;
                }

                if (!TryGetUnitDirection(rx, rz, out float dirX, out float dirZ)) continue;
                var dir = new Float2(dirX, dirZ);
                var perp = new Float2(-dirZ, dirX);
                var baseCenter = center + dir * ringRadius;

                _edgeArrowTriangle[0] = baseCenter + dir * EdgeArrowSize;
                _edgeArrowTriangle[1] = baseCenter - dir * (EdgeArrowSize * 0.4f) + perp * EdgeArrowSize;
                _edgeArrowTriangle[2] = baseCenter - dir * (EdgeArrowSize * 0.4f) - perp * EdgeArrowSize;

                Render2D.FillTriangles(_edgeArrowTriangle, GetEntityColor(marker.type));
            }
        }

        /// <summary>
        /// 绘制自动移动的面包屑路径：纸白虚线 + 半透明垫底，按小地图圆盘裁剪。
        /// 投影与 <see cref="RefreshFromNavigation"/> 的点位共用同一玩家锚点与范围，
        /// 所以线与目的地圆点不会各走各的。
        /// </summary>
        private void DrawNavPath(Float2 center, float drawRadius)
        {
            if (!_hasNavPathOrigin || drawRadius <= 0f || _navPathWorld.Count < 2) return;

            float range = NavigationRange <= 0f ? 1f : NavigationRange;
            _navPathScreen.Clear();

            // 路径世界点用实时玩家位置投影（与地形平移/点位位移保持同一帧口径）
            Vector3 pathOrigin = _hasLivePlayerPos ? _livePlayerPos : _navPathOrigin;
            for (int i = 0; i < _navPathWorld.Count; i++)
            {
                var world = _navPathWorld[i];
                float x = (world.X - pathOrigin.X) / range;
                float z = (world.Z - pathOrigin.Z) / range;
                _navPathScreen.Add(center + new Float2(x, z) * drawRadius);
            }

            var baseColor = InkWashTheme.PaperBright;

            // 垫底：圆内是透出的场景，细虚线单独放上去对比度不够
            InkNavPathPainter.DrawInDisc(_navPathScreen, center, drawRadius,
                new Color(baseColor.R, baseColor.G, baseColor.B, 0.22f),
                InkNavPathPainter.DefaultThickness + 3f,
                InkNavPathPainter.DefaultDashLength, InkNavPathPainter.DefaultGapLength);

            InkNavPathPainter.DrawInDisc(_navPathScreen, center, drawRadius,
                new Color(baseColor.R, baseColor.G, baseColor.B, 0.85f),
                InkNavPathPainter.DefaultThickness,
                InkNavPathPainter.DefaultDashLength, InkNavPathPainter.DefaultGapLength);
        }

        /// <summary>
        /// 绘制东南西北四个方位标记。
        /// </summary>
        private static void DrawCompassMarks(Float2 center, float radius)
        {
            float markRadius = radius - 6f;
            if (markRadius <= 0f)
                return;

            float markSize = 2.5f;
            Color markColor = InkWashTheme.BorderNeutralL3;

            // 北
            InkRenderHelper.FillCircle(center + new Float2(0f, -markRadius), markSize, markColor);
            // 南
            InkRenderHelper.FillCircle(center + new Float2(0f, markRadius), markSize, markColor);
            // 东
            InkRenderHelper.FillCircle(center + new Float2(markRadius, 0f), markSize, markColor);
            // 西
            InkRenderHelper.FillCircle(center + new Float2(-markRadius, 0f), markSize, markColor);
        }

        /// <summary>
        /// 绘制同心圆范围网格。
        /// </summary>
        private static void DrawRangeRings(Float2 center, float radius)
        {
            if (radius <= 0f)
                return;

            Color ringColor = InkWashTheme.BorderNeutralL3;

            for (int i = 1; i <= 3; i++)
            {
                float r = radius * (i / 4f);
                DrawCircleOutline(center, r, ringColor, 1f);
            }

            // 十字方向线
            Render2D.DrawLine(center + new Float2(-radius, 0f), center + new Float2(radius, 0f), ringColor, 1f);
            Render2D.DrawLine(center + new Float2(0f, -radius), center + new Float2(0f, radius), ringColor, 1f);
        }

        /// <summary>
        /// 绘制玩家朝向三角。
        /// </summary>
        private static void DrawPlayerDirection(Float2 center, float radius, float yawDeg, Color color)
        {
            if (radius <= 0f)
                return;

            float angleRad = Mathf.DegreesToRadians * yawDeg;
            float dirX = Mathf.Sin(angleRad);
            float dirY = -Mathf.Cos(angleRad);

            float tipLen = radius + 3f;
            float baseHalf = radius * 0.6f;

            var tip = center + new Float2(dirX * tipLen, dirY * tipLen);
            var baseCenter = center + new Float2(dirX * radius * 0.3f, dirY * radius * 0.3f);
            var perp = new Float2(-dirY, dirX) * baseHalf;
            var base1 = baseCenter + perp;
            var base2 = baseCenter - perp;

            var vertices = new Float2[] { tip, base1, base2 };
            Render2D.FillTriangles(vertices, color);
        }

        /// <summary>
        /// 绘制北/东/南/西方位文字标签。
        /// 对齐 combat-hud-v2.html 设计：
        /// 北方位使用鎏金亮色（GoldBright）突出主方位，
        /// 南/东/西使用褪色纸色（PaperFaded）作为次要方位，
        /// 字体采用 Display（毛笔书法）字号 11，与设计 .compass 一致。
        /// </summary>
        private static void DrawDirectionLabels(Float2 center, float radius)
        {
            if (radius <= 24f)
                return;

            var font = InkWashTheme.GetFont(InkWashTheme.FontRole.Display);
            if (font == null)
            {
                font = InkWashTheme.GetFont(InkWashTheme.FontRole.Heading);
            }
            if (font == null)
                return;

            var fontRef = new FontReference(font, 11f);
            float labelOffset = radius - 12f;

            // 北：Flat 用宣纸白强调主方位，Legacy 保留鎏金。
            DrawLabel(fontRef, center + new Float2(0f, -labelOffset), "北",
                InkFlatTokens.Enabled ? InkFlatTokens.TextPrimary : InkWashTheme.GoldBright);
            // 南/东/西：褪色纸色（次要方位，对齐设计 .compass-s/.compass-w/.compass-e 的 ink-paper-faded）
            Color fadedColor = InkWashTheme.PaperFaded;
            DrawLabel(fontRef, center + new Float2(0f, labelOffset), "南", fadedColor);
            DrawLabel(fontRef, center + new Float2(labelOffset, 0f), "东", fadedColor);
            DrawLabel(fontRef, center + new Float2(-labelOffset, 0f), "西", fadedColor);
        }

        private static void DrawLabel(FontReference fontRef, Float2 center, string text, Color color)
        {
            // 字号提升至 14px 以适配 11px 字体的毛笔书法字形
            float size = 14f;
            var rect = new Rectangle(center.X - size * 0.5f, center.Y - size * 0.5f, size, size);
            var font = fontRef.GetFont();
            if (font != null)
            {
                Render2D.DrawText(font, text, rect, color,
                    TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
            }
        }

        /// <summary>
        /// 根据实体类型返回对应点位颜色。
        /// </summary>
        /// <param name="type">实体类型</param>
        /// <returns>对应主题色</returns>
        private static Color GetEntityColor(InkMinimapEntityType type)
        {
            return type switch
            {
                InkMinimapEntityType.Player => PlayerCyan,
                InkMinimapEntityType.Friendly => InkWashTheme.JadeBright,
                InkMinimapEntityType.Enemy => InkWashTheme.VermilionBright,
                InkMinimapEntityType.NPC => InkWashTheme.GoldBright,
                InkMinimapEntityType.Destination => InkWashTheme.PaperBright,
                _ => InkWashTheme.GoldBright
            };
        }

        /// <summary>
        /// 使用多段 <see cref="Render2D.DrawLine"/> 近似绘制圆环描边。
        /// </summary>
        /// <param name="center">圆心</param>
        /// <param name="radius">圆半径</param>
        /// <param name="color">描边颜色</param>
        /// <param name="thickness">线宽</param>
        private static void DrawCircleOutline(Float2 center, float radius, Color color, float thickness)
        {
            if (radius <= 0f)
                return;

            float angleStep = Mathf.TwoPi / CircleSegments;
            for (int i = 0; i < CircleSegments; i++)
            {
                float a1 = i * angleStep;
                float a2 = (i + 1) * angleStep;
                var p1 = center + new Float2(Mathf.Cos(a1) * radius, Mathf.Sin(a1) * radius);
                var p2 = center + new Float2(Mathf.Cos(a2) * radius, Mathf.Sin(a2) * radius);
                Render2D.DrawLine(p1, p2, color, thickness);
            }
        }
    }
}
