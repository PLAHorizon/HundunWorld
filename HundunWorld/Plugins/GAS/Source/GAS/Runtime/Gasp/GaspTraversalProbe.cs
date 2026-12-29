using FlaxEngine;
using System;
using System.Linq;
using Horizon.Game.GAS.Contracts;
using HundunWorld.GAS.Core;

namespace HundunWorld.GAS.Gasp
{
    /// <summary>
    /// Flax 侧翻越探测器：胸高前向射线找墙 → 从墙内上方向下找平台顶 → 高度/坡度/距离过滤。
    /// 全部单位厘米。
    /// </summary>
    public sealed class FlaxTraversalProbe : IGaspTraversalProbe, IGaspGapProbe
    {
        public Actor Owner;
        public uint LayerMask = uint.MaxValue;

        public float ChestHeight = 70f;
        public float ForwardDistance = 120f;
        public float MinHeight = 45f;
        public float MaxHeight = 220f;
        public float TopProbeExtraUp = 60f;
        public float TopProbeExtraDown = 80f;
        public float MaxWallNormalY = 0.4f;
        public float MinTopNormalY = 0.7f;
        public float MaxHorizontalDistance = 245f;
        /// <summary>落顶面后头顶净空要求（厘米）：站立 120（参考 room 检查半高 60+半径 30 量级），蹲伏降低。</summary>
        public float CeilingClearance = 120f;
        /// <summary>参考 MIN_LEDGE_WIDTH=60：顶面横向半宽探测距离（厘米），避免对窄柱/杆误触发攀爬。</summary>
        public float LedgeWidthHalf = 28f;

        /// <summary>膝高兜底射线高度（cm）。胸高射线会从低于胸口的台面上方掠过。</summary>
        public float LowProbeHeight = 25f;

        public bool TryFindLedge(Vector3 feetWorld, Vector3 moveDirWorld, out GaspLedgeInfo info)
        {
            info = default;
            var dir = moveDirWorld;
            dir.Y = 0f;
            if (dir.LengthSquared < 1e-5f)
                return false;
            dir.Normalize();

            // 先按胸高找；矮台（顶面 < 胸口）会被胸高射线从上方掠过，所以再来一条膝高射线兜底。
            if (TryProbeAtHeight(feetWorld, dir, ChestHeight, out info))
                return true;
            if (LowProbeHeight > 0f && TryProbeAtHeight(feetWorld, dir, LowProbeHeight, out info))
            {
                Debug.Log($"[GaspTraversalProbe] low-ledge fallback hit h={LowProbeHeight:F0}cm");
                return true;
            }
            return false;
        }

        /// <summary>在指定射线高度做一次「找墙 → 从墙内侧向下找顶面」的完整探测。</summary>
        private bool TryProbeAtHeight(Vector3 feetWorld, Vector3 dir, float probeHeight, out GaspLedgeInfo info)
        {
            info = default;
            var start = feetWorld + Vector3.Up * probeHeight;
            if (!RayCastFirstNonSelf(start, dir, ForwardDistance, out RayCastHit wallHit))
            {
                Debug.Log($"[GaspTraversalProbe] wall miss h={probeHeight:F0} start=({start.X:F0},{start.Y:F0},{start.Z:F0}) dir=({dir.X:F2},{dir.Z:F2}) dist={ForwardDistance:F0} mask={LayerMask}");
                if (probeHeight >= ChestHeight && Physics.RayCast(start, dir, out RayCastHit anyHit, ForwardDistance, uint.MaxValue, true))
                    Debug.Log($"[GaspTraversalProbe] any-layer hit collider={anyHit.Collider?.Name} at=({anyHit.Point.X:F0},{anyHit.Point.Y:F0},{anyHit.Point.Z:F0}) n=({anyHit.Normal.X:F2},{anyHit.Normal.Y:F2},{anyHit.Normal.Z:F2})");
                return false;
            }

            var n = wallHit.Normal;
            if (Mathf.Abs(n.Y) > MaxWallNormalY)
            {
                Debug.Log($"[GaspTraversalProbe] wall normal too vertical h={probeHeight:F0} n=({n.X:F2},{n.Y:F2},{n.Z:F2}) at=({wallHit.Point.X:F0},{wallHit.Point.Y:F0},{wallHit.Point.Z:F0})");
                return false;
            }
            var planarNormal = n;
            planarNormal.Y = 0f;
            if (planarNormal.LengthSquared < 1e-5f)
                return false;
            planarNormal.Normalize();

            // 从“墙内侧上方”向下找平台顶：法线指向角色，向墙内 = -normal。
            // 先试 12cm 内缩（薄障碍物也能扫到顶面），未命中再退 25cm。
            RayCastHit topHit = default;
            bool hasTop = false;
            float downDistance = MaxHeight + TopProbeExtraUp + TopProbeExtraDown;
            float[] insets = { 12f, 25f };
            for (int ii = 0; ii < insets.Length && !hasTop; ii++)
            {
                var topStart = wallHit.Point - planarNormal * insets[ii] + Vector3.Up * (MaxHeight + TopProbeExtraUp);
                if (!RayCastFirstNonSelf(topStart, Vector3.Down, downDistance, out RayCastHit th))
                {
                    Debug.Log($"[GaspTraversalProbe] top miss h={probeHeight:F0} inset={insets[ii]:F0} from=({topStart.X:F0},{topStart.Y:F0},{topStart.Z:F0}) down={downDistance:F0}");
                    continue;
                }
                if (th.Normal.Y < MinTopNormalY)
                {
                    Debug.Log($"[GaspTraversalProbe] top not walkable h={probeHeight:F0} nY={th.Normal.Y:F2} at=({th.Point.X:F0},{th.Point.Y:F0},{th.Point.Z:F0})");
                    continue;
                }
                topHit = th;
                hasTop = true;
            }
            if (!hasTop)
                return false;

            float topY = topHit.Point.Y;
            float height = topY - feetWorld.Y;
            if (height < MinHeight || height > MaxHeight)
            {
                Debug.Log($"[GaspTraversalProbe] height reject h={probeHeight:F0} {height:F0}cm (allowed {MinHeight:F0}..{MaxHeight:F0}) " +
                          $"wall={wallHit.Collider?.Name}@({wallHit.Point.X:F0},{wallHit.Point.Y:F0},{wallHit.Point.Z:F0}) n=({n.X:F2},{n.Z:F2}) " +
                          $"top={topHit.Collider?.Name}@({topHit.Point.X:F0},{topHit.Point.Y:F0},{topHit.Point.Z:F0}) nY={topHit.Normal.Y:F2}");
                return false;
            }

            var frontXZ = new Vector3(wallHit.Point.X, topY, wallHit.Point.Z);
            var inward = -planarNormal;

            // 前缘上方净空（房间检查）：站到平台上时头顶不能被挡（站立 120cm，蹲伏由 Driver 调低）。
            if (RayCastFirstNonSelf(frontXZ + planarNormal * 3f + Vector3.Up * 4f, Vector3.Up, CeilingClearance, out RayCastHit ceilHit))
            {
                Debug.Log($"[GaspTraversalProbe] ceiling reject at=({ceilHit.Point.X:F0},{ceilHit.Point.Y:F0},{ceilHit.Point.Z:F0}) col={ceilHit.Collider?.Name}");
                return false;
            }

            // 参考 MIN_LEDGE_WIDTH=60：顶面横向左右各探 LedgeWidthHalf，太窄（柱子/栏杆端头）不能攀爬。
            var right = Vector3.Cross(Vector3.Up, dir);
            if (right.LengthSquared > 1e-5f)
            {
                right.Normalize();
                var widthProbe = frontXZ + inward * 12f;
                if (LedgeWidthHalf > 0f &&
                    (!TopSurfaceContinues(widthProbe + right * LedgeWidthHalf, topY) ||
                     !TopSurfaceContinues(widthProbe - right * LedgeWidthHalf, topY)))
                {
                    Debug.Log($"[GaspTraversalProbe] width reject half={LedgeWidthHalf:F0}cm at=({widthProbe.X:F0},{widthProbe.Y:F0},{widthProbe.Z:F0})");
                    return false;
                }
            }

            // 障碍深度：沿 inward 步进向下探测顶面是否延续，第一处掉出顶面即后缘。
            float depth = 0f;
            bool foundBack = false;
            for (float d = 5f; d <= 80f + 0.01f; d += 5f)
            {
                if (!TopSurfaceContinues(frontXZ + inward * d, topY))
                {
                    foundBack = true;
                    depth = d - 2.5f;
                    break;
                }
            }
            // 只在 80cm 内寻找后缘：更深的顶面是平台/高墙（Mantle/Climb 落顶面），
            // 不能把平台另一侧的地面当成 Vault/Hurdle 的落地后地面——否则 220cm 攀爬
            // 平台会被算成"翻到背后面地面"，终点超出 MaxHorizontalDistance 被直接拒绝。
            if (!foundBack)
                depth = 220f;
            depth = Mathf.Max(5f, depth);

            bool hasBackLedge = foundBack;
            var backLedge = frontXZ + inward * depth;
            var backLedgeNormal = inward;
            bool hasBackFloor = false;
            var backFloor = Vector3.Zero;
            float backLedgeHeight = 0f;
            if (hasBackLedge)
            {
                // 后缘外侧 (半径+2) 向下探测后方地面；与顶面高差 = BackLedgeHeight。
                var probeXZ = backLedge + inward * 32f;
                var ds = new Vector3(probeXZ.X, topY + 30f, probeXZ.Z);
                if (RayCastFirstNonSelf(ds, Vector3.Down, height + 200f, out RayCastHit fh) &&
                    fh.Normal.Y >= MinTopNormalY && fh.Point.Y < topY - 12f)
                {
                    hasBackFloor = true;
                    backFloor = fh.Point;
                    backLedgeHeight = Mathf.Abs(topY - fh.Point.Y);
                }
            }

            // 落点上方净空：不能只查前缘，内缩落点处被低檐/悬挑挡住同样不能站人。
            // 内缩距离与 GaspTraversalController 顶面落点一致（窄顶取深度一半），保证查的就是真实落点。
            float landingInset = Mathf.Min(Mathf.Max(depth * 0.5f, 2.5f), 45f);
            var landingXZ = frontXZ + inward * landingInset;
            if (!TopSurfaceContinues(landingXZ, topY))
            {
                Debug.Log($"[GaspTraversalProbe] landing unsupported inset={landingInset:F0} depth={depth:F0} at=({landingXZ.X:F0},{landingXZ.Y:F0},{landingXZ.Z:F0})");
                return false;
            }
            if (RayCastFirstNonSelf(landingXZ + Vector3.Up * 4f, Vector3.Up, CeilingClearance, out RayCastHit landingCeilHit))
            {
                Debug.Log($"[GaspTraversalProbe] landing ceiling reject at=({landingCeilHit.Point.X:F0},{landingCeilHit.Point.Y:F0},{landingCeilHit.Point.Z:F0}) col={landingCeilHit.Collider?.Name}");
                return false;
            }

            // 水平可达性：终点（后方地面或顶面内缩处）需在权威层允许范围内。
            // 已找到后缘但无后方地面时是 Vault：终点按越过「后缘 + LandingOffset」估算。
            var targetPoint = hasBackFloor
                ? backFloor + inward * 45f
                : (hasBackLedge ? backLedge + inward * 45f : frontXZ + inward * landingInset);
            var flatFeet = new Vector3(feetWorld.X, 0f, feetWorld.Z);
            var flatTop = new Vector3(targetPoint.X, 0f, targetPoint.Z);
            if (Vector3.Distance(flatFeet, flatTop) > MaxHorizontalDistance)
            {
                Debug.Log($"[GaspTraversalProbe] too far flat={Vector3.Distance(flatFeet, flatTop):F0}cm max={MaxHorizontalDistance:F0} depth={depth:F0} backFloor={hasBackFloor}");
                return false;
            }

            float sideOffset = Vector3.Dot(wallHit.Point - feetWorld, right);
            info = new GaspLedgeInfo
            {
                Found = true,
                WallPoint = wallHit.Point,
                TopPoint = topHit.Point,
                WallNormal = planarNormal,
                Height = height,
                Side = sideOffset >= 0f ? (byte)1 : (byte)0,
                HasFrontLedge = true,
                FrontLedgeLocation = frontXZ,
                FrontLedgeNormal = planarNormal,
                HasBackLedge = hasBackLedge,
                BackLedgeLocation = backLedge,
                BackLedgeNormal = backLedgeNormal,
                HasBackFloor = hasBackFloor,
                BackFloorLocation = backFloor,
                ObstacleDepth = depth,
                BackLedgeHeight = backLedgeHeight,
            };
            return true;
        }

        // ── 跨越空隙（Across）探测：复用环境感知的空隙探测核心（GaspGapSensor）──
        /// <summary>跨越空隙采样起点距离（厘米，避开角色胶囊半径）。</summary>
        public float GapStartDistance = 20f;
        /// <summary>跨越空隙采样步长（厘米）。</summary>
        public float GapStep = 20f;
        /// <summary>边缘/对岸台面深度细采样步长（厘米）。</summary>
        public float GapRefineStep = 5f;
        /// <summary>有效空隙最小宽度（厘米）。</summary>
        public float GapMinWidth = 20f;
        /// <summary>有效空隙最大宽度（厘米）。</summary>
        public float GapMaxWidth = 640f;
        /// <summary>跨越落点最远水平距离（厘米，须 ≤ 权威 TraversalLimits.MaxHorizontalDistance）。</summary>
        public float GapMaxDistance = 720f;
        /// <summary>近侧台面连续性容差（厘米）：与脚高差超过该值即视为离开近侧台面（空隙起点）。</summary>
        public float GapLevelTolerance = 15f;
        /// <summary>对岸允许的最高抬升（厘米，须 ≤ 权威 TraversalLimits.GapMaxRiseHeight）。</summary>
        public float GapMaxRise = 200f;
        /// <summary>对岸允许的最大落差（厘米，须 ≤ 权威 TraversalLimits.GapMaxDropHeight）。</summary>
        public float GapMaxDrop = 200f;
        /// <summary>对岸台面最小落脚深度（厘米，连续支撑长度）：覆盖 20~40cm 厚的高墙顶面。</summary>
        public float GapMinPlatformDepth = 12f;
        /// <summary>对岸顶面需高出空隙底面/地面多少厘米才认作对岸台面。</summary>
        public float GapFarLiftOverFloor = 15f;

        /// <summary>
        /// 跨越空隙探测：复用环境感知的 <see cref="GaspGapSensor"/>（与起跳剪辑 Across/Cliff 分类同一套射线与判据）：
        /// 定位近侧台面结束处（空隙前缘）→ 识别对岸台面（支持更高/更低）→ 细扫前缘与台面深度 →
        /// 落点内缩后校验支撑与头顶净空 → 返回 Action=Across 的落点；非空隙/条件不足返回 false 交给普通翻越或跳跃。
        /// </summary>
        public bool TryFindGap(Vector3 feetWorld, Vector3 moveDirWorld, out GaspLedgeInfo info)
        {
            info = default;
            var dir = moveDirWorld;
            dir.Y = 0f;
            if (dir.LengthSquared < 1e-5f)
                return false;
            dir.Normalize();

            var settings = new GaspGapSenseSettings
            {
                StartDistance = GapStartDistance,
                Step = GapStep,
                RefineStep = GapRefineStep,
                MinWidth = GapMinWidth,
                MaxWidth = GapMaxWidth,
                MaxDistance = GapMaxDistance,
                LevelTolerance = GapLevelTolerance,
                MaxRise = GapMaxRise,
                MaxDrop = GapMaxDrop,
                MinPlatformDepth = GapMinPlatformDepth,
                FarLiftOverFloor = GapFarLiftOverFloor,
                MinTopNormalY = MinTopNormalY,
                CeilingClearance = CeilingClearance,
                MaxInset = 45f,
            };
            if (!GaspGapSensor.Sense(Owner, LayerMask, feetWorld, dir, in settings, out var gap))
            {
                if (gap.IsGap && !string.IsNullOrEmpty(gap.RejectReason))
                    Debug.Log($"[GaspTraversalProbe] gap reject: {gap.RejectReason} gapW={gap.GapWidth:F0} farH={gap.Height:F0} depth={gap.PlatformDepth:F0}");
                return false;
            }

            info = new GaspLedgeInfo
            {
                Found = true,
                Action = (byte)GaspTraversalAction.Across,
                IsGapCrossing = true,
                WallPoint = gap.Landing,
                TopPoint = gap.Landing,
                WallNormal = -dir,
                Height = gap.Height,
                Side = 0,
                HasFrontLedge = false,
                HasBackLedge = false,
                HasBackFloor = false,
                ObstacleDepth = gap.PlatformDepth,
                GapWidth = gap.GapWidth,
                GapLandingLocation = gap.Landing,
                FrontLedgeLocation = gap.NearEdge,
                FrontLedgeNormal = -dir,
                MovementMode = 1,
            };
            Debug.Log($"[GaspTraversalProbe] gap found width={gap.GapWidth:F0}cm farH={gap.Height:F0}cm depth={gap.PlatformDepth:F0}cm landing=({gap.Landing.X:F0},{gap.Landing.Y:F0},{gap.Landing.Z:F0}) dist={gap.LandingDistance:F0}cm");
            return true;
        }

        /// <summary>在给定水平位置从顶面上方向下探测：命中顶面且高度未明显下降则认为顶面延续。</summary>
        private bool TopSurfaceContinues(Vector3 horizontalPoint, float topY)
        {
            var start = new Vector3(horizontalPoint.X, topY + 30f, horizontalPoint.Z);
            if (!RayCastFirstNonSelf(start, Vector3.Down, 90f, out RayCastHit hit))
                return false;
            return hit.Normal.Y >= MinTopNormalY && hit.Point.Y >= topY - 8f;
        }

        /// <summary>
        /// 落点支撑校验：在给定世界点（脚底）向下探测可站立表面，命中高度与点高度差在 tolerance 内才算有支撑。
        /// 服务端对「抬升落点」（EndZ &gt; StartZ + 10cm）会登记落点支撑；客户端起点必须确认终点脚下真有表面，
        /// 否则窄障碍顶面落空时会被服务端支撑悬停在半空（卡空中 + 纠正滑移 + 动画状态错乱）。
        /// </summary>
        public bool HasWalkableSurfaceAt(Vector3 pointWorld, float tolerance = 20f)
        {
            float reach = Mathf.Max(tolerance, 5f);
            var start = pointWorld + Vector3.Up * reach;
            if (!Physics.RayCastAll(start, Vector3.Down, out RayCastHit[] hits, reach * 2f, LayerMask, false))
                return false;
            // 遍历全部命中找可站立面：最靠近上方的命中可能是装饰/斜面/悬挑（非可站立），
            // 旧实现只看最近命中会被它们挡掉，导致落点/落点支撑校验随机失败。
            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                if (h.Collider == null || IsSelfOrChild(h.Collider))
                    continue;
                if (h.Normal.Y < MinTopNormalY)
                    continue;
                if (Mathf.Abs(h.Point.Y - pointWorld.Y) <= reach)
                    return true;
            }
            return false;
        }

        private bool RayCastFirstNonSelf(Vector3 start, Vector3 dir, float distance, out RayCastHit hit)
        {
            hit = default;
            // queryTriggers 必须为 false：POI/交互等球形触发器半径可达 700~1200m，射线起点常落在其内部，
            // PhysX 会在距离 0 处返回退化命中（Point==起点）；旧实现开了 true 且不按距离排序，
            // 会把触发器当"墙"→ 顶面向下射线落回地面 → height=-0cm → 翻越探测长期随机失败
            //（实机 2026-12-19：新生成障碍前 26 次 height reject -0cm，第 27 次才成功）。
            // 同时 RayCastAll 返回顺序不保证由近到远，必须显式按 Distance 排序后再取最近的非自身碰撞体。
            if (!Physics.RayCastAll(start, dir, out RayCastHit[] hits, distance, LayerMask, false))
                return false;
            System.Array.Sort(hits, (a, b) => a.Distance.CompareTo(b.Distance));
            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                if (h.Collider == null || IsSelfOrChild(h.Collider))
                    continue;
                hit = h;
                return true;
            }
            return false;
        }

        private bool IsSelfOrChild(Actor candidate)
        {
            Actor a = candidate;
            while (a != null)
            {
                if (a == Owner)
                    return true;
                a = a.Parent;
            }
            return false;
        }
    }

    /// <summary>
    /// 翻越驱动：检测 → 选 Mantle 剪辑 → 让 GaspAnimator 独占姿态 → 按计划输出位置。
    /// 正式游戏里位移权威在 ECS/服务端，应保持 AutoApplyMovement=false，由权威适配层消费
    /// Controller.CurrentPosition；测试/单机可直接开启。
    /// </summary>
    public class GaspTraversalDriver : Script
    {
        public bool Enable = true;
        [Tooltip("是否直接把计划位置写到 Actor（测试/单机）；正式联机必须由 ECS 权威消费")]
        public bool AutoApplyMovement;
        [Tooltip("正式联机：位移权威在服务端。关闭后仅本地播放动画/位移（单机夹具）")]
        public bool UseAuthorityMovement = true;
        public bool UseControllerMoveDirection = true;
        public float CooldownSeconds = 0.4f;
        [Tooltip("驱动支持的最高翻越高度（厘米）；250 可覆盖 Climb 2.5m 剪辑")]
        public float MaxTraversalHeight = 250f;

        [Tooltip("调试：请求一次翻越（夹具/输入层调用）")]
        public bool RequestStart;

        [Tooltip("翻越触发键（默认 F；旧 ClimbingSystem 已不再挂到玩家，此键当前空闲）")]
        public KeyboardKeys TriggerKey = KeyboardKeys.F;

        private GaspAnimator _gasp;
        private GaspTraversalController _controller;
        private FlaxTraversalProbe _probe;
        private float _nextAllowedTime;

        // ── 联机权威（UseAuthorityMovement）状态：协议与 ECS 细节由主工程适配器承接 ──
        private IGaspTraversalAuthority _authority;
        private bool _authoritySubscribed;
        private float _authorityRequestAt = -1f;
        private bool _authorityResolved;
        private bool _predictionActive;
        private float _lastHeartbeatAt;

        /// <summary>
        /// 自测：<c>%APPDATA%/HundunWorld/gasp_traversal_request.on</c> 存在时，启动 2 秒后自动请求一次翻越。
        /// PIE 自动化没有键盘注入通道，靠标记文件才能走到真实射线/权威链路；正常环境不会有这个文件。
        /// <c>gasp_traversal_synthetic.on</c> 同时存在时用合成边缘（不依赖真实地形），
        /// 以便在空地上验证「请求→服务端受理→权威位移→本地预测」整条链路。
        /// </summary>
        private float _autoRequestAt = -1f;
        private bool _autoRequested;
        private bool _autoSynthetic;
        private bool _autoRealBox;
        private bool _autoRealBoxLow;
        private bool _autoRealBoxTall;
        private bool _autoRealBoxMid;
        private bool _autoRealBoxThin;
        private Actor _testBox;
        private int _autoAttempts;
        private string _resultPath;

        /// <summary>自测/取证结果落盘（%APPDATA%/HundunWorld/gasp_traversal.result.txt）：日志被 Flax 裁剪后仍可取证。</summary>
        private void WriteResult(string message)
        {
            try
            {
                if (string.IsNullOrEmpty(_resultPath))
                {
                    string dir = System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HundunWorld");
                    System.IO.Directory.CreateDirectory(dir);
                    _resultPath = System.IO.Path.Combine(dir, "gasp_traversal.result.txt");
                }
                System.IO.File.AppendAllText(_resultPath, $"[{DateTime.Now:HH:mm:ss.fff}] {message}\n");
            }
            catch { }
        }

        /// <summary>合成边缘探针：把一条固定计划交给正常选库/校验/上行路径（只给自测用）。</summary>
        private sealed class StaticLedgeProbe : IGaspTraversalProbe
        {
            private readonly float _height;

            public StaticLedgeProbe(float height) => _height = height;

            public bool TryFindLedge(Vector3 feetWorld, Vector3 moveDirWorld, out GaspLedgeInfo info)
            {
                var dir = moveDirWorld;
                dir.Y = 0f;
                if (dir.LengthSquared < 1e-5f)
                    dir = Vector3.Forward;
                dir.Normalize();

                // 与真实探针同一几何口径：墙在身前，台面高 60cm，落点再往里 55cm。
                info = new GaspLedgeInfo
                {
                    Found = true,
                    WallPoint = feetWorld + dir * 90f + Vector3.Up * _height,
                    TopPoint = feetWorld + dir * 55f + Vector3.Up * _height,
                    WallNormal = -dir,
                    Height = _height,
                    Side = 0,
                };
                return true;
            }
        }

        public GaspTraversalController Controller => _controller;

        /// <summary>
        /// 翻越是否进行中：包含本地控制器 Active 与权威 ECS 预测未结束两种阶段。
        /// 实机发现本地动画/计划结束（约 1.35s）后权威预测仍会推进 1~2 秒才落顶，
        /// 宿主寻路必须以本属性冻结输入，直到预测真正结束再续接路线，避免半空恢复移动与位置不同步。
        /// </summary>
        public bool IsTraversing => (_controller != null && _controller.Active) || _predictionActive;
        public IGaspTraversalProbe ProbeOverride { get; set; }
        /// <summary>测试/夹具：替换跨越空隙探测器。</summary>
        public IGaspGapProbe GapProbeOverride { get; set; }
        public string LastMessage { get; private set; } = "";
        public Vector3 LastStartPosition { get; private set; }
        public Vector3 LastEndPosition { get; private set; }
        public string LastClip { get; private set; } = "";

        public override void OnStart()
        {
            _gasp = Actor.GetScript<GaspAnimator>();
            _probe = new FlaxTraversalProbe { Owner = Actor };
            _controller = new GaspTraversalController();
            _controller.Settings.CooldownSeconds = CooldownSeconds;
            _controller.Settings.MaxHeight = MaxTraversalHeight;
            _probe.MaxHeight = MaxTraversalHeight;
            BindAuthority();

            try
            {
                var marker = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "HundunWorld", "gasp_traversal_request.on");
                if (System.IO.File.Exists(marker))
                {
                    _autoRequestAt = Time.GameTime + 2f;
                    try
                    {
                        _resultPath = System.IO.Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                            "HundunWorld", "gasp_traversal.result.txt");
                        System.IO.File.WriteAllText(_resultPath,
                            $"[{DateTime.Now:HH:mm:ss.fff}] selftest armed\n");
                    }
                    catch { }
                    // 只有显式打开详细标记才启用动画器逐帧日志；默认关闭，避免日志暴涨触发 Flax 裁剪后停写。
                    if (_gasp != null && System.IO.File.Exists(System.IO.Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                            "HundunWorld", "gasp_traversal_verbose.on")))
                        _gasp.DebugLog = true;
                    _autoSynthetic = System.IO.File.Exists(System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "HundunWorld", "gasp_traversal_synthetic.on"));
                    var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    _autoRealBox = System.IO.File.Exists(System.IO.Path.Combine(appData, "HundunWorld", "gasp_traversal_realbox.on"));
                    _autoRealBoxLow = System.IO.File.Exists(System.IO.Path.Combine(appData, "HundunWorld", "gasp_traversal_realbox_low.on"));
                    // 220cm 高墙：高度≥200 走 Climb_Start 抓爬分类（验证攀爬）。
                    _autoRealBoxTall = System.IO.File.Exists(System.IO.Path.Combine(appData, "HundunWorld", "gasp_traversal_realbox_tall.on"));
                    // 100cm 中墙：冲刺触发时落在 (RunVaultMin, RunVaultMax] → Vault 分类（验证翻越障碍）。
                    _autoRealBoxMid = System.IO.File.Exists(System.IO.Path.Combine(appData, "HundunWorld", "gasp_traversal_realbox_mid.on"));
                    // 薄障碍（40cm 深）：Chooser 走 Hurdle/Vault 分支（BackLedge/BackFloor 运动扭曲验证）。
                    _autoRealBoxThin = System.IO.File.Exists(System.IO.Path.Combine(appData, "HundunWorld", "gasp_traversal_realbox_thin.on"));
                    Debug.Log($"[GaspTraversal] selftest armed (marker=gasp_traversal_request.on synthetic={_autoSynthetic})"
                              + " limits minH=20 maxH=250 maxD=250 tol=75");
                    WriteResult($"armed synthetic={_autoSynthetic} box={_autoRealBox} low={_autoRealBoxLow} tall={_autoRealBoxTall} mid={_autoRealBoxMid} thin={_autoRealBoxThin}");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[GaspTraversal] selftest marker read failed: {ex.Message}");
            }
        }

        public override void OnUpdate()
        {
            if (!Enable)
                return;
            if (_gasp == null)
                _gasp = Actor.GetScript<GaspAnimator>();
            if (_gasp == null || !_gasp.IsReady)
                return;
            if (_controller.Database == null)
                _controller.Database = _gasp.Database;

            if (RequestStart)
            {
                // 正常 F 键输入经 GAS 输入映射 → GA_Traversal → 本驱动；RequestStart 保留给自动化/夹具。
                RequestStart = false;
                TryBeginTraversal();
            }
            else if (_autoRequestAt > 0f && !_autoRequested && Time.GameTime >= _autoRequestAt)
            {
                if ((_autoRealBox || _autoRealBoxLow || _autoRealBoxTall || _autoRealBoxMid || _autoRealBoxThin) && _testBox == null)
                    SpawnRealTestBox(_autoRealBoxThin ? 80f : (_autoRealBoxLow ? 60f : (_autoRealBoxTall ? 220f : (_autoRealBoxMid ? 100f : 120f))),
                        _autoRealBoxThin ? 40f : 120f);
                if (_autoSynthetic && ProbeOverride == null)
                    ProbeOverride = new StaticLedgeProbe(60f);
                _autoAttempts++;
                if (_autoAttempts == 1)
                {
                    Debug.Log($"[GaspTraversal] selftest request fire synthetic={_autoSynthetic}");
                    WriteResult("request fire");
                }
                // 自测请求也走完整 GAS 链路（Input.Traversal → GA_Traversal → 驱动 → 权威适配器），
                // 与玩家按 F 键完全一致；无 ASC 时保留旧直连调用兜底。
                bool attemptAccepted;
                var asc = Actor.GetScript<GASAbilitySystemComponent>();
                if (asc != null && asc.IsInitialized)
                {
                    asc.AbilityInputTagPressed(asc.GetInputTag("Traversal", "Input.Traversal"));
                    attemptAccepted = _controller.Active;
                }
                else
                {
                    attemptAccepted = TryBeginTraversal();
                }
                if (attemptAccepted)
                {
                    _autoRequested = true;
                    Debug.Log($"[GaspTraversal] selftest accepted locally attempt={_autoAttempts} clip={LastClip} msg={LastMessage}");
                    WriteResult($"accepted locally attempt={_autoAttempts} clip={LastClip} msg={LastMessage}");
                }
                else if (_autoAttempts >= 30)
                {
                    // 30 秒都没就绪说明不是启动竞态：留一条带原因的终止日志，避免"标记没生效"被误读。
                    _autoRequested = true;
                    Debug.LogError($"[GaspTraversal] selftest give up after {_autoAttempts} attempts: {LastMessage}");
                    WriteResult($"give up attempts={_autoAttempts} msg={LastMessage}");
                }
                else
                {
                    // 世界/ECS/GASP 就绪有先后（实测 GaspAnimator READY 比首次 Update 晚约 0.5s），
                    // 自动请求必须重试而不是一次定生死。
                    _autoRequestAt = Time.GameTime + 1f;
                }
            }

            // 权威无回执兜底：网络/旧服务端会让请求石沉大海，本地预测不能无限进行下去
            // （实测：服务端不认这个包时会持续下发 Correction 把人拽回，形成纠正风暴）。
            if (_authorityRequestAt > 0f && !_authorityResolved && Time.GameTime - _authorityRequestAt > 3f)
            {
                Debug.LogWarning("[GaspTraversal] 权威 3s 无回执，取消本地翻越预测");
                AbortTraversal();
            }

            // 冷却衰减必须在非 Active 时也跑：Cancel() 会把 cooldown 设回 0.4s，
            // 若只在 Active 分支里 Tick，一次取消后 cooldown 永远不递减，翻越被永久锁死（实测 30 次重试全报"冷却中"）。
            // 与 ECS 翻越预测同一时钟推进：真实帧间隔钳制 [1/60, 0.1s]（与 LocalSimulationSystem.FrameDeltaSeconds 同口径），
            // 低帧率下计划/动画不再按 1/60 固定步被拖慢，也不会出现动画先播完、身体还在慢升的脱节。
            float tickDt = Mathf.Clamp(Time.DeltaTime, 1f / 60f, 0.1f);
            _controller.Tick(tickDt);
            if (_controller.Active && _controller.Plan != null && _gasp != null)
            {
                // 动画剪辑时间直接由计划进度写入（MontageStartTime + Elapsed * PlayRate），与位移/预测逐帧对齐。
                var syncPlan = _controller.Plan;
                _gasp.SetTraversalClipTime(syncPlan.MontageStartTime + syncPlan.Elapsed * syncPlan.PlayRate);
            }
            if (_controller.Active && Time.GameTime - _lastHeartbeatAt > 0.5f)
            {
                _lastHeartbeatAt = Time.GameTime;
                Debug.Log($"[GaspTraversal] hb active elapsed={_controller.Plan?.Elapsed:F2}/{_controller.Plan?.Duration:F2}"
                          + $" dt={Time.DeltaTime:F4} pending={_authorityRequestAt:F1} local={(_authority != null)}");
            }
            // 正式联机：位置由 ECS 预测/服务端权威推进，这里绝不写 Actor.Position。
            var applyHere = AutoApplyMovement || !UseAuthorityMovement;
            if (_controller.FinishedThisTick)
            {
                // Tick 结束时 Active 已置 false，必须先处理收尾（旧实现先 return 导致本地模式不收尾/不贴终点）。
                if (applyHere && _controller.Plan != null)
                {
                    Actor.Position = _controller.Plan.EndPosition;
                    Actor.Orientation = _controller.Plan.EndRotation;
                }
                LastMessage = "finished";
                var fp = _controller.Plan != null ? _controller.Plan.EndPosition : Actor.Position;
                Debug.Log($"[GaspTraversal] finished clip={LastClip} end=({Actor.Position.X:F0},{Actor.Position.Y:F0},{Actor.Position.Z:F0})");
                WriteResult($"finished clip={LastClip} actor=({Actor.Position.X:F1},{Actor.Position.Y:F1},{Actor.Position.Z:F1}) planEnd=({fp.X:F1},{fp.Y:F1},{fp.Z:F1}) action={_controller.Plan?.ActionName} montage={_controller.Plan?.MontageName}");
                _gasp.EndTraversal();
                _nextAllowedTime = Time.GameTime + CooldownSeconds;
                return;
            }
            if (!_controller.Active)
                return;

            if (applyHere)
            {
                Actor.Position = _controller.CurrentPosition;
                Actor.Orientation = _controller.CurrentRotation;
            }
        }

        public bool TryBeginTraversal()
        {
            if (!Enable || _gasp == null || !_gasp.IsReady || _controller == null)
                return false;
            if (_controller.Database == null)
                _controller.Database = _gasp.Database;
            if (_controller.Active || Time.GameTime < _nextAllowedTime)
                return false;

            Vector3 dir = Vector3.Forward;
            if (_probe != null && _probe.Owner != null)
                dir = _probe.Owner.Transform.Forward;
            var pc = ResolveContext();
            if (UseControllerMoveDirection && pc != null && pc.HasMoveInput)
            {
                var moveNative = pc.MoveDirectionWorld;
                dir = new Vector3(moveNative.X, moveNative.Y, moveNative.Z);
            }
            dir.Y = 0f;
            if (dir.LengthSquared < 1e-5f)
                dir = Actor.Transform.Forward;
            dir.Y = 0f;
            if (dir.LengthSquared < 1e-5f)
                return false;
            dir.Normalize();

            // UE GASP：地面探测距离 = map_range(local_vel.x, 0..500, 75..350)+胶囊半径 30（站立/慢走 105cm，满速 380cm）；
            // 空中固定 75+30=105cm。
            float speed = 0f;
            if (_gasp != null)
            {
                var lv = _gasp.LastPlanarVelocity;
                speed = Mathf.Sqrt(lv.X * lv.X + lv.Z * lv.Z);
            }
            // 站立时实际平面速度就是 0；不能用角色最大速度配置兜底，否则静止触发会被当成满速选 run 变体。
            bool grounded = pc == null || pc.IsGrounded;
            bool crouching = pc != null && pc.IsCrouching;
            _probe.MaxHeight = MaxTraversalHeight;
            // 与 GaspAnimator 环境感知共用同一层掩码，避免“环境看到/翻越看不到”的感知分叉。
            if (_gasp != null)
                _probe.LayerMask = _gasp.EnvironmentLayerMask == 0 ? uint.MaxValue : _gasp.EnvironmentLayerMask;
            // 参考 GASP 蹲伏半高 40 / 站立 60：蹲伏时降低前向射线高度与落点净空要求。
            _probe.ChestHeight = crouching ? 40f : 70f;
            _probe.CeilingClearance = crouching ? 85f : 120f;
            _probe.ForwardDistance = grounded
                ? 30f + Mathf.Lerp(75f, 350f, Mathf.Clamp(speed / 500f, 0f, 1f))
                : 105f;

            // 跨越空隙（Across）优先于普通翻越：对岸高墙顶比胸口高时，普通胸高射线会先命中对岸墙面
            // 并误判成 Mantle/Climb（横跨空隙的爬墙动作/直接被拒）→ 经常匹配不上 Across。
            // 空隙探测内部已排除“台阶/障碍顶面”（见 GaspGapSenseResult.IsGap），不会抢占 Hurdle/Vault/Mantle。
            // 另外允许短暂离地（土狼时间）：跑动中刚踏出边缘 1~2 帧再按跳也能起跨，条件是脚后方 30cm 内仍有落脚面。
            bool gapEligible = grounded
                || (speed > 30f && _probe.HasWalkableSurfaceAt(Actor.Position - dir * 30f, 35f));
            bool found = false;
            GaspLedgeInfo ledge = default;
            if (gapEligible && ProbeOverride == null)
            {
                IGaspGapProbe gapProbe = GapProbeOverride ?? (_probe as IGaspGapProbe);
                if (gapProbe != null && gapProbe.TryFindGap(Actor.Position, dir, out var gapLedge))
                {
                    // 落脚侧跟随步态相位（与跳跃起手 Across 剪辑左右脚匹配口径一致）。
                    gapLedge.Side = (byte)((_gasp != null ? _gasp.LastFootstepSide : 0) & 1);
                    ledge = gapLedge;
                    found = true;
                }
            }
            if (!found)
            {
                found = _probe.TryFindLedge(Actor.Position, dir, out ledge);
                if (!found && ProbeOverride != null)
                    found = ProbeOverride.TryFindLedge(Actor.Position, dir, out ledge);
            }
            if (!found)
            {
                LastMessage = "no ledge";
                Debug.Log($"[GaspTraversal] probe miss pos=({Actor.Position.X:F0},{Actor.Position.Y:F0},{Actor.Position.Z:F0})"
                          + $" dir=({dir.X:F2},{dir.Y:F2},{dir.Z:F2}) chest={_probe.ChestHeight:F0} speed={speed:F0} reach={_probe.ForwardDistance:F0}");
                return false;
            }
            // 按角色移动速度/是否在地面把边缘分类成 Mantle/Vault/Hurdle/Climb/Catch，
            // 作为 Chooser 未命中时的回退（Chooser 命中时由 CHT_TraversalAnims 决定 ActionType/Montage）。
            float walkRef = pc != null ? pc.MoveSpeed : 200f;
            float runRef = pc != null ? pc.MoveSpeed * pc.RunSpeedMultiplier : 400f;
            float sprintRef = pc != null ? pc.MoveSpeed * pc.SprintSpeedMultiplier : 600f;
            GaspTraversalClassifier.Classify(ref ledge, speed, grounded, walkRef, runRef, sprintRef);
            ledge.MovementMode = (byte)(grounded ? 1 : 3);
            ledge.PlanarSpeed = speed;
            if (!_controller.TryStart(ledge, Actor.Position, Actor.Orientation, Time.GameTime, -1f, speed, grounded))
            {
                LastMessage = _controller.LastReason;
                Debug.Log($"[GaspTraversal] start rejected: {_controller.LastReason} h={ledge.Height:F0} depth={ledge.ObstacleDepth:F0}"
                          + $" backLedge={ledge.HasBackLedge} backFloor={ledge.HasBackFloor} backH={ledge.BackLedgeHeight:F0} speed={speed:F0}");
                WriteResult($"start rejected reason={_controller.LastReason} h={ledge.Height:F0} depth={ledge.ObstacleDepth:F0} speed={speed:F0}");
                return false;
            }

            var startedPlan = _controller.Plan;
            // 落点支撑校验：与 SimWorld 登记落点临时支撑的判据一致（EndZ > StartZ + 10cm），
            // 抬升落点必须真有可站立表面；窄障碍顶面落空时拒绝起翻，避免服务端把角色悬停半空。
            if (ProbeOverride == null && _probe != null
                && startedPlan.EndPosition.Y > startedPlan.StartPosition.Y + 10f
                && !_probe.HasWalkableSurfaceAt(startedPlan.EndPosition))
            {
                _controller.Cancel();
                LastMessage = "落点无支撑（窄障碍顶面不足以落脚）";
                Debug.LogWarning($"[GaspTraversal] start rejected: landing unsupported end=({startedPlan.EndPosition.X:F0},{startedPlan.EndPosition.Y:F0},{startedPlan.EndPosition.Z:F0}) depth={ledge.ObstacleDepth:F0}");
                WriteResult($"start rejected reason=landing unsupported end=({startedPlan.EndPosition.X:F1},{startedPlan.EndPosition.Y:F1},{startedPlan.EndPosition.Z:F1}) depth={ledge.ObstacleDepth:F0}");
                return false;
            }

            LastClip = startedPlan.ClipName;
            LastStartPosition = startedPlan.StartPosition;
            LastEndPosition = startedPlan.EndPosition;
            bool began = _controller.Plan.Montage != null
                ? _gasp.BeginTraversalMontage(_controller.Plan.Montage, _controller.Plan.Clip, _controller.Plan.PlayRate, _controller.Plan.MontageStartTime)
                : _gasp.BeginTraversalWithRate(_controller.Plan.Clip, _controller.Plan.PlayRate);
            if (!began)
            {
                _controller.Cancel();
                LastMessage = "GASP 未就绪";
                return false;
            }

            // 正式联机：位移不走本地自绘——登记 ECS 预测并把计划提交给权威（服务端按同一曲线推进）。
            if (UseAuthorityMovement && !AutoApplyMovement)
            {
                if (!TryBeginAuthority(_controller.Plan, out string authorityReason))
                {
                    _controller.Cancel();
                    _gasp.EndTraversal();
                    LastMessage = authorityReason;
                    Debug.LogWarning($"[GaspTraversal] 权威侧未开始：{authorityReason}");
                    return false;
                }
            }

            LastMessage = "started";
            Debug.Log($"[GaspTraversal] start clip={LastClip} montage={startedPlan.MontageName} action={startedPlan.ActionName}"
                      + $" chooser={startedPlan.FromChooser} chooserAction={startedPlan.ChooserAction}"
                      + $" h={ledge.Height:F0} depth={ledge.ObstacleDepth:F0} backLedge={ledge.HasBackLedge} backFloor={ledge.HasBackFloor}"
                      + $" backH={ledge.BackLedgeHeight:F0} speed={speed:F0} side={ledge.Side}"
                      + $" duration={startedPlan.Duration:F2} rate={startedPlan.PlayRate:F2} arc={startedPlan.ArcHeight:F0}"
                      + $" start=({LastStartPosition.X:F0},{LastStartPosition.Y:F0},{LastStartPosition.Z:F0})"
                      + $" end=({LastEndPosition.X:F0},{LastEndPosition.Y:F0},{LastEndPosition.Z:F0})"
                      + (UseAuthorityMovement && !AutoApplyMovement ? " mode=authority" : " mode=local"));
            WriteResult($"start clip={LastClip} montage={startedPlan.MontageName} action={startedPlan.ActionName} chooser={startedPlan.FromChooser}/{startedPlan.ChooserAction}"
                        + $" h={ledge.Height:F0} depth={ledge.ObstacleDepth:F0} backLedge={ledge.HasBackLedge} backFloor={ledge.HasBackFloor} backH={ledge.BackLedgeHeight:F0}"
                        + $" speed={speed:F0} duration={startedPlan.Duration:F2} rate={startedPlan.PlayRate:F2} arc={startedPlan.ArcHeight:F0}"
                        + $" start=({LastStartPosition.X:F1},{LastStartPosition.Y:F1},{LastStartPosition.Z:F1}) end=({LastEndPosition.X:F1},{LastEndPosition.Y:F1},{LastEndPosition.Z:F1})");
            return true;
        }

        /// <summary>
        /// 完整中止当前翻越：撤销权威预测（ECS 翻越状态）、取消控制器并结束翻越动画。
        /// 宿主超时/强制中断时必须走这里——只调 <see cref="GaspTraversalController.Cancel"/> 会让
        /// ECS 预测继续按曲线推进、动画停在翻越态，表现为角色僵硬滑移且动画不恢复。
        /// </summary>
        public void AbortTraversal()
        {
            _authorityResolved = true;
            _authorityRequestAt = -1f;
            _predictionActive = false;
            _authority?.Cancel();
            if (_controller != null && _controller.Active)
                _controller.Cancel();
            _gasp?.EndTraversal();
        }

        /// <summary>
        /// 把 Flax（Y-up）的翻越计划换算成权威坐标请求（ECS Z-up、厘米），交给主工程适配器登记预测并上行。
        /// </summary>
        private bool TryBeginAuthority(GaspTraversalPlan plan, out string reason)
        {
            reason = null;
            if (_authority == null)
                BindAuthority();
            if (_authority == null)
            {
                reason = "未连接权威适配器";
                return false;
            }
            var request = new GaspTraversalRequest
            {
                EndX = plan.EndPosition.X,
                EndY = plan.EndPosition.Z,
                EndZ = plan.EndPosition.Y,
                Duration = plan.Duration,
                ArcHeight = plan.ArcHeight,
                EndYaw = YawOfQuaternion(plan.EndRotation),
                VerticalProfile = plan.VerticalProfile,
                ArcProfile = plan.ArcProfile,
                LandOnSupport = plan.LandOnSupport,
            };
            if (!_authority.Begin(request, out reason))
                return false;
            _authorityResolved = false;
            _predictionActive = true;
            _authorityRequestAt = Time.GameTime;
            return true;
        }

        private IGaspCharacterContext ResolveContext()
        {
            var scripts = Actor != null ? Actor.Scripts : null;
            if (scripts == null)
                return null;
            for (int i = 0; i < scripts.Length; i++)
            {
                if (scripts[i] is IGaspCharacterContext context)
                    return context;
            }
            return null;
        }

        private void BindAuthority()
        {
            if (_authority != null || Actor == null)
                return;
            var scripts = Actor.Scripts;
            if (scripts == null)
                return;
            for (int i = 0; i < scripts.Length; i++)
            {
                if (scripts[i] is IGaspTraversalAuthority authority)
                {
                    _authority = authority;
                    break;
                }
            }
            if (_authority != null && !_authoritySubscribed)
            {
                _authority.ResultReceived += OnAuthorityResult;
                _authority.Finished += OnPredictionFinished;
                _authority.Cancelled += OnPredictionCancelled;
                _authoritySubscribed = true;
            }
        }

        /// <summary>权威裁决回执：拒绝时撤销本地预测并结束动画，位置回正交给后续权威快照/修正。</summary>
        private void OnAuthorityResult(GaspTraversalResult result)
        {
            if (!UseAuthorityMovement || result == null)
                return;
            _authorityResolved = true;
            _authorityRequestAt = -1f;
            if (result.Accepted)
            {
                LastMessage = "authority accepted";
                Debug.Log($"[GaspTraversal] authority accepted tick={result.ClientTick}"
                          + $" end=({result.EndX:F2},{result.EndY:F2},{result.EndZ:F2}) serverTick={result.ServerTick}");
                WriteResult($"authority accepted tick={result.ClientTick} end=({result.EndX:F2},{result.EndY:F2},{result.EndZ:F2}) serverTick={result.ServerTick}");
                return;
            }
            var rejectReason = (GaspTraversalRejectReason)result.Status;
            LastMessage = "authority rejected：" + rejectReason;
            Debug.LogWarning($"[GaspTraversal] 服务端拒绝翻越：{rejectReason}");
            WriteResult($"authority rejected {rejectReason} status={(int)result.Status}");
            _predictionActive = false;
            if (_controller != null && _controller.Active)
                _controller.Cancel();
            _gasp?.EndTraversal();
        }

        private void OnPredictionFinished()
        {
            LastMessage = "finished(prediction)";
            WriteResult($"prediction finished actor=({Actor.Position.X:F1},{Actor.Position.Y:F1},{Actor.Position.Z:F1})");
            _predictionActive = false;
            _gasp?.EndTraversal();
            _nextAllowedTime = Time.GameTime + CooldownSeconds;
        }

        private void OnPredictionCancelled()
        {
            LastMessage = "cancelled(prediction)";
            _predictionActive = false;
            _gasp?.EndTraversal();
        }

        /// <summary>
        /// 自测：在玩家正前方 1.5m 生成一个 120×60×120cm 的碰撞盒（顶面 60cm），
        /// 用**真实探针**（胸高射线→顶面向下）验证 PIE game 模式里的物理查询与过滤，而不是合成边缘。
        /// </summary>
        private void SpawnRealTestBox(float boxHeight, float boxDepth = 120f)
        {
            var fwd = Actor.Transform.Forward;
            fwd.Y = 0f;
            if (fwd.LengthSquared < 1e-5f)
                fwd = Vector3.Forward;
            fwd.Normalize();

            var box = new BoxCollider { Name = "GaspTraversalTestBox" };
            Level.SpawnActor(box, Actor.Parent);
            // 近侧面固定在角色正前方 90cm；深度沿前进方向（40cm 薄障碍用于 Hurdle/Vault）。
            box.Position = Actor.Position + fwd * (90f + boxDepth * 0.5f) + Vector3.Up * (boxHeight * 0.5f);
            box.Orientation = Quaternion.RotationYawPitchRoll(YawOfQuaternion(Actor.Orientation), 0f, 0f);
            box.Scale = Vector3.One;
            box.Size = new Vector3(120f, boxHeight, boxDepth);
            box.IsActive = true;
            _testBox = box;
            Debug.Log($"[GaspTraversal] selftest real box spawned at=({box.Position.X:F0},{box.Position.Y:F0},{box.Position.Z:F0}) size=(120,{boxHeight:F0},{boxDepth:F0})");
            WriteResult($"box spawned pos=({box.Position.X:F1},{box.Position.Y:F1},{box.Position.Z:F1}) size=(120,{boxHeight:F0},{boxDepth:F0}) actor=({Actor.Position.X:F1},{Actor.Position.Y:F1},{Actor.Position.Z:F1}) yaw={YawOfQuaternion(Actor.Orientation):F1}");
        }

        public override void OnDestroy()
        {
            if (_testBox != null)
            {
                _testBox.IsActive = false;
                FlaxEngine.Object.Destroy(_testBox);
                _testBox = null;
            }
            if (_authoritySubscribed && _authority != null)
            {
                _authority.ResultReceived -= OnAuthorityResult;
                _authority.Finished -= OnPredictionFinished;
                _authority.Cancelled -= OnPredictionCancelled;
                _authoritySubscribed = false;
            }
        }

        /// <summary>
        /// 朝向四元数 → 服务端/客户端统一的 yaw（弧度）。本项目约定与 Flax Euler Y 一致：
        /// 前向 = (sin yaw, 0, cos yaw)，故 yaw = atan2(forward.X, forward.Z)。
        /// 旧实现写成 atan2(forward.Z, forward.X)（0 指向 Flax +X），导致朝 +Z 的翻越结束朝向
        /// 被服务端写成 90°——实机 2026-12-19 复现翻越完成后角色横转 90°（yaw=90.00001）。
        /// </summary>
        private static float YawOfQuaternion(Quaternion orientation)
        {
            var forward = Vector3.Transform(Vector3.Forward, orientation);
            return Mathf.Atan2(forward.X, forward.Z);
        }

        public override void OnDebugDraw()
        {
            if (_controller == null || !_controller.Active || _controller.Plan == null)
                return;
            DebugDraw.DrawSphere(new BoundingSphere(_controller.Plan.StartPosition, 10f), Color.Yellow);
            DebugDraw.DrawSphere(new BoundingSphere(_controller.Plan.EndPosition, 10f), Color.Green);
            DebugDraw.DrawSphere(new BoundingSphere(_controller.CurrentPosition, 8f), Color.Cyan);
        }
    }
}
