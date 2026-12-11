using System;
using FlaxEngine;
using Horizon.Planet.Content;
using HundunWorld.Game.Planet;

namespace HundunWorld.Game.PCG
{
    /// <summary>
    /// GM 地形笔刷：鼠标射线落点 + 圆环预览 + 连续涂抹。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么不放在面板里直接算落点</b>：面板是 GUI 控件，它只知道鼠标在窗口里的像素；
    /// "这一像素对应世界哪里"要靠相机与物理，两者都可能为空（自由相机、切场景中）。
    /// 所以落点判定收在这里，面板只负责开/关与参数。
    /// </para>
    /// <para>
    /// <b>为什么优先物理射线、失败再退回高度场</b>：地形碰撞是跟着 patch 走的，
    /// 刚抬起来还没烹饪完的那一小段时间里射线会打空；这时按"相机射线与地形基准平面相交"取点，
    /// 笔刷不会因为一次打空就整段失灵。两者都拿不到才认输（<see cref="HasPoint"/> 为假）。
    /// </para>
    /// <para>
    /// <b>连续涂抹必须节流并合并</b>：一次拖动如果每帧落一个算子，几秒就能撞上 512 个/区的上限，
    /// 而且每个算子都要重建一遍脏 patch。这里按时间节流（默认 0.15 s），
    /// 并在 <see cref="RegionContentRuntime.AddOpAt"/> 里把落点过近的算子合并掉。
    /// </para>
    /// </remarks>
    public static class RegionBrush
    {
        /// <summary>笔刷是否开启（面板上的"笔刷"开关）。</summary>
        public static bool Active;

        /// <summary>当前笔刷类型（按住 Shift 反向：抬升↔压低、山脊↔挖河）。</summary>
        public static HeightOpKind Kind = HeightOpKind.Raise;

        /// <summary>笔刷半径（米，10–500）。</summary>
        public static float RadiusM = 80.0f;

        /// <summary>笔刷强度（米，1–100）。</summary>
        public static float StrengthM = 20.0f;

        /// <summary>两次落点之间的最小间隔（秒）。</summary>
        public static float IntervalSeconds = 0.15f;

        /// <summary>半径上下限（与区域文档的算子限额一致）。</summary>
        public const float MinRadiusM = 10.0f;
        public const float MaxRadiusM = 500.0f;

        /// <summary>强度上下限。</summary>
        public const float MinStrengthM = 1.0f;
        public const float MaxStrengthM = 100.0f;

        /// <summary>正按着左键连续涂抹（体积刷新要等抬手 + 地形重传完成后再跑）。</summary>
        public static bool IsPainting => _painting;

        /// <summary>本帧是否有可用落点（面板可据此显示坐标/告警）。</summary>
        public static bool HasPoint { get; private set; }

        /// <summary>落点的区域局部坐标（米）。</summary>
        public static double EastM { get; private set; }

        /// <summary>落点的区域局部南向坐标（米）。</summary>
        public static double SouthM { get; private set; }

        /// <summary>落点的世界坐标（厘米，画圆环用）。</summary>
        public static Vector3 PointWorld { get; private set; }

        private static float _timer;
        private static bool _painting;

        /// <summary>每帧入口（由 GM 面板 Tick 调；面板没开就不该调）。</summary>
        public static void Tick(PlanetNearFieldDriver driver, bool pointerOverPanel)
        {
            if (!Active || driver == null)
            {
                HasPoint = false;
                FinishStroke();
                return;
            }

            if (!TryResolvePoint(driver, out var world, out double eastM, out double southM))
            {
                // 射线打空也要把这一笔收尾：否则地形已经改过，植被/体积却永远停在旧高度。
                HasPoint = false;
                FinishStroke();
                return;
            }

            HasPoint = true;
            PointWorld = world;
            EastM = eastM;
            SouthM = southM;

            // 改半径：Ctrl + 滚轮。**裸滚轮留给相机缩放**——运行时编辑时既要看远看近，
            // 也要快速调笔刷；把滚轮独占给半径会让"编辑时不能缩放"（2026-12-06 用户反馈）。
            // 面板上另有「半径 ±」按钮，不记快捷键也能改。
            if (!pointerOverPanel && Input.GetKey(KeyboardKeys.Control))
            {
                float wheel = Input.MouseScrollDelta;

                if (Mathf.Abs(wheel) > 0.001f)
                    RadiusM = Mathf.Clamp(RadiusM + wheel * 10.0f, MinRadiusM, MaxRadiusM);
            }

            DrawGizmo();

            if (pointerOverPanel)
                return;

            if (Input.GetMouseButton(MouseButton.Left))
            {
                _timer += Time.DeltaTime;

                if (_timer >= IntervalSeconds)
                {
                    _timer = 0.0f;
                    Dab(eastM, southM);
                }
            }
            else
            {
                // 抬手才重摆散布：拖动期间只重建地形，否则每 0.15 s 重摆一次整窗植被。
                FinishStroke();

                _timer = IntervalSeconds;
            }

            if (Input.GetKeyDown(KeyboardKeys.Escape))
            {
                Active = false;
                FinishStroke();
            }
        }

        /// <summary>关掉笔刷（面板关闭/会话结束时调，避免隐藏状态下继续涂抹）。</summary>
        public static void Stop()
        {
            Active = false;
            HasPoint = false;
            FinishStroke();
        }

        /// <summary>
        /// 一笔结束：放开植被重摆、按新地形重摆一次，并把受影响的 PCG 体积排队重建。
        /// <para>三条出口（抬手 / 射线打空 / 关笔刷）都必须走这里：漏一条就会留下
        /// "地形改了、上面的东西还在旧高度"的现场。</para>
        /// </summary>
        private static void FinishStroke()
        {
            if (!_painting)
            {
                PlanetScatterRenderer.SetTerrainEditing(false);
                return;
            }

            _painting = false;

            // 统一入口：植被重摆 + 城市按新地面重建 + PCG 体积排队重跑。
            RegionContentRuntime.OnTerrainEdited();
        }

        private static void Dab(double eastM, double southM)
        {
            if (!RegionContentRuntime.HasEditSession)
                return;

            var kind = Kind;

            // Shift 反向：抬升↔压低、山脊↔挖河、压平保持不变（压平没有反向语义）。
            if (Input.GetKey(KeyboardKeys.Shift))
            {
                if (kind == HeightOpKind.Raise) kind = HeightOpKind.Lower;
                else if (kind == HeightOpKind.Lower) kind = HeightOpKind.Raise;
                else if (kind == HeightOpKind.Ridge) kind = HeightOpKind.Carve;
                else if (kind == HeightOpKind.Carve) kind = HeightOpKind.Ridge;
            }

            RegionContentRuntime.AddOpAt(kind, eastM, southM, RadiusM, StrengthM,
                rebuildScatter: false, merge: true, out _);
            _painting = true;
        }

        private static void DrawGizmo()
        {
            // 圆环贴在地面附近（落点已经是命中点），再加一根强度杆让"抬/压"一眼可读。
            var ground = PointWorld + Vector3.Up * 2.0f;
            var color = Input.GetKey(KeyboardKeys.Shift)
                ? new Color(0.95f, 0.45f, 0.35f)
                : new Color(0.98f, 0.80f, 0.35f);

            DebugDraw.DrawCircle(ground, Vector3.Up, RadiusM * 100.0f, color, 0.0f);

            float strengthCm = StrengthM * 100.0f;
            DebugDraw.DrawLine(PointWorld, PointWorld + Vector3.Up * strengthCm, color, 0.0f);
            DebugDraw.DrawSphere(new BoundingSphere(PointWorld, 20.0f), color, 0.0f);
        }

        /// <summary>射线落点（多边形工具也复用它，保证两种工具取点口径一致）。</summary>
        public static bool TryResolvePoint(PlanetNearFieldDriver driver, out Vector3 world,
                                           out double eastM, out double southM)
        {
            world = Vector3.Zero;
            eastM = 0.0;
            southM = 0.0;

            var camera = Camera.MainCamera;

            if (camera == null)
                return false;

            var ray = camera.ConvertMouseToRay(Input.MousePosition);

            if (Physics.RayCast(ray.Position, ray.Direction, out RayCastHit hit, 2_000_000.0f))
            {
                world = hit.Point;
                return driver.TryWorldToRegionM(world, out eastM, out southM);
            }

            // 回退：相机射线与该处地形基准平面求交（地形还没烹饪完时仍能落点）。
            var anchor = driver.RegionOriginWorld;

            if (Mathf.Abs(ray.Direction.Y) < 1e-4f)
                return false;

            float t = (anchor.Y - ray.Position.Y) / ray.Direction.Y;

            if (t <= 0.0f)
                return false;

            world = ray.Position + ray.Direction * t;
            return driver.TryWorldToRegionM(world, out eastM, out southM);
        }
    }
}
