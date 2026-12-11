using System;
using System.Collections.Generic;
using FlaxEngine;
using Horizon.Planet;
using Horizon.Planet.Content;
using HundunWorld.Game.Planet;

namespace HundunWorld.Game.PCG
{
    /// <summary>
    /// 群落多边形工具：左键落点、右键闭合，画出"强制群系"或"排除区"。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么不用笔刷</b>：笔刷改的是高程，是一组算子；群落多边形改的是"这一片长什么"，
    /// 语义是面而不是算子。把它硬塞进笔刷会得到一堆半径不同的圆，既拼不出街区，也没法与城市街区对齐。
    /// </para>
    /// <para>
    /// 顶点在区域局部米坐标里保存，提交时进 <see cref="BiomeRegion.Vertices"/>；
    /// 同一个工具同时服务"强制雪原/森林"与"广场/路面不长东西"两种用途，靠 <see cref="BiomeId"/> 的正负区分。
    /// </para>
    /// </remarks>
    public static class RegionPolygonTool
    {
        /// <summary>工具是否开启。</summary>
        public static bool Active;

        /// <summary>多边形语义：≥ 0 强制该群系，&lt; 0 表示排除区。</summary>
        public static int BiomeId = -1;

        /// <summary>相邻顶点的最小间距（米）：步进太密会让多边形超过顶点上限。</summary>
        public const double MinVertexSpacingM = 2.0;

        private static readonly List<RegionVec2> _points = new List<RegionVec2>();

        /// <summary>已落下的顶点数（面板显示用）。</summary>
        public static int VertexCount => _points.Count;

        /// <summary>开启工具。</summary>
        public static void Start(int biomeId)
        {
            BiomeId = biomeId;
            Active = true;
            _points.Clear();
        }

        /// <summary>关掉工具并丢弃未闭合的顶点。</summary>
        public static void Stop()
        {
            Active = false;
            _points.Clear();
        }

        /// <summary>每帧入口（由 GM 面板 Tick 调）。</summary>
        public static void Tick(PlanetNearFieldDriver driver, bool pointerOverPanel)
        {
            if (!Active || driver == null)
                return;

            bool hasPoint = RegionBrush.TryResolvePoint(driver, out var world,
                out double eastM, out double southM);

            if (hasPoint)
                DrawGizmo(world, driver);

            if (pointerOverPanel)
                return;

            if (hasPoint && Input.GetMouseButtonDown(MouseButton.Left))
            {
                if (_points.Count == 0 || DistanceToLast(eastM, southM) >= MinVertexSpacingM)
                    _points.Add(new RegionVec2((float)eastM, (float)southM));
            }

            if (Input.GetMouseButtonDown(MouseButton.Right))
            {
                if (!TryClose(out string error))
                    Debug.LogWarning("[PCG/Polygon] 闭合失败：" + error);
            }

            if (Input.GetKeyDown(KeyboardKeys.Escape))
                Stop();
        }

        /// <summary>闭合并写进编辑草稿；成功返回 true（顶点已清空）。</summary>
        public static bool TryClose(out string error)
        {
            error = null;

            if (_points.Count < 3)
            {
                error = $"至少需要 3 个顶点（当前 {_points.Count}）。";
                return false;
            }

            var vertices = _points.ToArray();

            if (!RegionContentRuntime.AddBiomePolygon(vertices, BiomeId, out error))
                return false;

            _points.Clear();
            return true;
        }

        private static double DistanceToLast(double eastM, double southM)
        {
            var last = _points[_points.Count - 1];
            double dx = last.X - eastM;
            double dz = last.Z - southM;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        private static void DrawGizmo(Vector3 cursorWorld, PlanetNearFieldDriver driver)
        {
            var color = BiomeId < 0
                ? new Color(0.95f, 0.40f, 0.35f)     // 排除区：红
                : new Color(0.45f, 0.90f, 0.60f);    // 强制群系：绿

            if (driver == null)
                return;

            for (int i = 1; i < _points.Count; i++)
            {
                if (TryWorld(_points[i - 1], driver, out var a) && TryWorld(_points[i], driver, out var b))
                    DebugDraw.DrawLine(a, b, color, 0.0f);
            }

            if (_points.Count > 0)
            {
                if (TryWorld(_points[_points.Count - 1], driver, out var last))
                    DebugDraw.DrawLine(last, cursorWorld, color, 0.0f);

                for (int i = 0; i < _points.Count; i++)
                    if (TryWorld(_points[i], driver, out var p))
                        DebugDraw.DrawSphere(new BoundingSphere(p, 25.0f), color, 0.0f);
            }

            DebugDraw.DrawSphere(new BoundingSphere(cursorWorld, 20.0f), color, 0.0f);
        }

        private static bool TryWorld(RegionVec2 point, PlanetNearFieldDriver driver, out Vector3 world)
        {
            world = Vector3.Zero;

            var terrain = driver.EngineTerrain;

            if (terrain == null)
                return false;

            // 顶点只在 XZ 上有意义；Y 用该处地面高程，线才不会悬空或埋进山里。
            // 地面高程要含 GM 编辑覆盖层：否则改完地形后多边形的顶点线还停在旧地面上。
            double elevation = driver.TryGetGroundElevationMCm(point.X, point.Z, out double groundCm)
                ? groundCm
                : 0.0;

            world = terrain.Position + new Vector3(point.X * 100.0f, (float)(elevation + 200.0), point.Z * 100.0f);
            return true;
        }
    }
}
