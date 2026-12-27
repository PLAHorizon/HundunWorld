using System;
using System.Collections.Generic;
using FlaxEngine;

namespace HundunWorld.GAS.Gasp
{
    /// <summary>UE5 GASP Traversal 动作类型。</summary>
    public enum GaspTraversalAction : byte
    {
        /// <summary>自动分类（默认按高度/手侧选 Mantle，兼容旧行为）。</summary>
        Auto = 0,
        Mantle = 1,
        Vault = 2,
        Hurdle = 3,
        Climb = 4,
        Catch = 5,
    }

    /// <summary>翻越检测结果（世界空间，厘米）。对齐 UE GASP Traversal 检查输出（front/back ledge、back floor、depth/height）。</summary>
    public struct GaspLedgeInfo
    {
        public bool Found;
        public Vector3 WallPoint;
        public Vector3 TopPoint;
        public Vector3 WallNormal;
        public float Height;
        /// <summary>0=左手, 1=右手（按角色右向量判定）。</summary>
        public byte Side;
        /// <summary>动作类型（见 <see cref="GaspTraversalAction"/>）；0=Auto 走传统 Mantle 高度/手侧选库。</summary>
        public byte Action;
        /// <summary>步态：0=stand,1=walk,2=run,3=sprint。</summary>
        public byte Gait;
        /// <summary>是否从空中触发（用于 Catch 抓边）。</summary>
        public bool FromAir;
        public bool IsValid => Found;

        // ── UE GASP Traversal 几何字段（HasFrontLedge 为 true 时启用 Chooser 选库） ──
        public bool HasFrontLedge;
        public Vector3 FrontLedgeLocation;
        public Vector3 FrontLedgeNormal;
        public bool HasBackLedge;
        public Vector3 BackLedgeLocation;
        public Vector3 BackLedgeNormal;
        public bool HasBackFloor;
        public Vector3 BackFloorLocation;
        /// <summary>障碍深度（前缘到后缘水平距离，厘米；深障碍给 >=60 的估计值）。</summary>
        public float ObstacleDepth;
        /// <summary>后缘到后方地面的高度差（厘米）。</summary>
        public float BackLedgeHeight;
        /// <summary>UE EMovementMode 值：1=Walking，3=Falling，5=Flying。</summary>
        public byte MovementMode;
        /// <summary>水平速度（厘米/秒）。</summary>
        public float PlanarSpeed;
    }

    /// <summary>
    /// 翻越动作分类器：把 GASP Traversal 剪辑族（Mantle/Vault/Hurdle/Climb/Catch）对应到检测结果。
    /// 仅设置 Action/Gait/FromAir，不改变高度/手侧等既有几何字段。
    /// </summary>
    public static class GaspTraversalClassifier
    {
        public const float ClimbMinHeight = 200f;
        public const float RunVaultMinHeight = 80f;
        public const float RunVaultMaxHeight = 115f;

        public static byte GaitFromSpeed(float planarSpeed, float walkRef, float runRef, float sprintRef)
        {
            if (planarSpeed <= 1f || walkRef <= 0.01f)
                return 0;
            if (planarSpeed < walkRef * 0.25f)
                return 0;
            if (planarSpeed < (walkRef + runRef) * 0.5f)
                return 1;
            if (planarSpeed < (runRef + sprintRef) * 0.5f)
                return 2;
            return 3;
        }

        public static void Classify(ref GaspLedgeInfo ledge, float planarSpeed, bool grounded,
            float walkRef = 200f, float runRef = 400f, float sprintRef = 600f)
        {
            ledge.FromAir = !grounded;
            ledge.Gait = GaitFromSpeed(planarSpeed, walkRef, runRef, sprintRef);
            if (!grounded)
            {
                ledge.Action = (byte)GaspTraversalAction.Catch;
                return;
            }
            if (ledge.Height >= ClimbMinHeight)
            {
                ledge.Action = (byte)GaspTraversalAction.Climb;
                return;
            }
            if (ledge.Gait >= 2 && ledge.Height <= RunVaultMaxHeight)
            {
                ledge.Action = (byte)(ledge.Height <= RunVaultMinHeight
                    ? GaspTraversalAction.Hurdle
                    : GaspTraversalAction.Vault);
                return;
            }
            ledge.Action = (byte)GaspTraversalAction.Mantle;
        }
    }

    /// <summary>引擎侧翻越探测器接口（射线实现见 FlaxTraversalProbe；测试可替换）。</summary>
    public interface IGaspTraversalProbe
    {
        bool TryFindLedge(Vector3 feetWorld, Vector3 moveDirWorld, out GaspLedgeInfo info);
    }

    public sealed class GaspTraversalSettings
    {
        public float MinHeight = 45f;
        public float MaxHeight = 220f;
        public float OneMeterMaxHeight = 120f;
        /// <summary>落地时从墙沿向平台内侧偏移（厘米）。</summary>
        public float LandingOffset = 45f;
        public float CooldownSeconds = 0.4f;
        public float ArcHeight = 8f;
        /// <summary>翻越计划最长时长（与权威 TraversalLimits.MaxDuration=2s 对齐）；超出时通过播放倍率压缩动画。</summary>
        public float MaxDuration = 2.0f;
        /// <summary>
        /// 上顶类（Mantle/Climb）计划目标时长上限（秒，必须 ≤ 权威 MaxDuration）：动作本身偏长（2.25m 攀爬剪辑 2.7s+），
        /// 收敛到更短的连续动作时长；“站上台面起身”段由 PlayRate 同步加速，避免起身过慢。
        /// </summary>
        public float TopLandingMaxDuration = 1.15f;
    }

    /// <summary>
    /// 一次翻越的运动扭曲计划：起点=角色脚底，终点=平台顶内侧；位置按 smoothstep 分配，
    /// 中段略抬形成小弧线。这里的输出只描述“应该在哪”，真正移动仍由位移权威层消费。
    /// </summary>
    public sealed class GaspTraversalPlan
    {
        public int Clip;
        public string ClipName;
        public float Duration;
        public Vector3 StartPosition;
        public Vector3 EndPosition;
        public Quaternion StartRotation;
        public Quaternion EndRotation;
        public float ArcHeight = 8f;
        public float Elapsed;
        /// <summary>动画播放倍率 = 原始剪辑时长 / 计划时长（计划被 MaxDuration 压缩时同步加速动画）。</summary>
        public float PlayRate = 1f;
        /// <summary>剪辑的 distance_from_ledge 曲线（非空时用它做时间/位移扭曲）。</summary>
        public float[] DistanceCurve;
        public float DistanceCurveMin;
        public float DistanceCurveMax;
        /// <summary>Chooser 选出的 Traversal Montage（非空时动画层按 Montage 播放并驱动 MovingTraversal 等曲线）。</summary>
        public GaspMontage Montage;
        public string MontageName = "";
        public string ActionName = "";
        /// <summary>CHT_TraversalAnims 输出的 ActionType（1=Hurdle，2=Vault，3=Mantle）。</summary>
        public byte ChooserAction;
        public float MontageStartTime;
        public float MontageLength;
        public bool FromChooser;

        // ---------- 参考 GASP-Godot _update_warp_targets 的 MotionWarping 目标（Flax 世界空间，厘米） ----------
        public bool HasWarpFrontLedge;
        public Vector3 WarpFrontLedgePosition;
        public Quaternion WarpFrontLedgeRotation;
        public bool HasWarpBackLedge;
        public Vector3 WarpBackLedgePosition;
        public bool HasWarpBackFloor;
        public Vector3 WarpBackFloorPosition;
        public float WarpBackFloorTime;

        /// <summary>剪辑总时长（秒），用于把 [CurveStartTime, CurveEndTime] 换算成曲线采样位置。</summary>
        public float ClipLength;
        /// <summary>实际播放的剪辑起始时间（根运动对齐后可能晚于 0，跳过跑近/准备段）。</summary>
        public float CurveStartTime;
        /// <summary>实际播放的剪辑结束时间（BlendOut 通知起点，动作真正交还给移动系统的时刻）。</summary>
        public float CurveEndTime;
        /// <summary>
        /// 上顶类（Mantle/Climb）专用：动画根运动垂直抬升到达顶面的归一化时刻（0~1）。
        /// &gt;0 时启用"攀爬节奏曲线"：前 <see cref="RaisedTopOutT"/> 段按慢起慢停完成全部抬升，
        /// 之后保持在顶面收势（对齐动画 rmY 到顶后锁死的真实形态），消除"电梯式缓慢上升"。
        /// 0 = 不启用（平地越障/无抬升类）。
        /// </summary>
        public float RaisedTopOutT;

        public bool Done => Elapsed >= Duration;
        public float Alpha => Mathf.Saturate(Duration <= 1e-4f ? 1f : Elapsed / Duration);

        /// <summary>
        /// 空间进度曲线：与共享层 <c>TraversalMath</c> 同一条 Hermite 缓动（抬升类快起缓停、平地类近匀速），
        /// 端点速度非零，避免 smoothstep 起步停顿/落地急停的“滞涩、僵硬”。
        /// 参数 a=起点斜率、b=终点斜率：抬升（攀爬/爬高）a=1.4,b=0.4；平地（跨越/翻越）a=1.15,b=0.75。
        /// </summary>
        public static float EaseProgress(float t, bool raised)
        {
            t = Mathf.Clamp(t, 0f, 1f);
            float a = raised ? 1.4f : 1.15f;
            float b = raised ? 0.4f : 0.75f;
            float t2 = t * t;
            float t3 = t2 * t;
            return a * (t3 - 2f * t2 + t) + (-2f * t3 + 3f * t2) + b * (t3 - t2);
        }

        /// <summary>
        /// 把当前时间进度映射成空间进度：有 distance_from_ledge 曲线时按 [CurveStartTime, CurveEndTime]
        /// 播放窗口内的曲线值归一化推进（位移速度跟随 UE 资产根运动），无曲线时用 <see cref="EaseProgress"/>。
        /// 上顶类（<see cref="RaisedTopOutT"/> &gt; 0）走专属"攀爬节奏曲线"：抓墙慢起、引体中段爆发、
        /// 在动画到顶时刻 <see cref="RaisedTopOutT"/> 完成全部抬升并保持到顶面收势。
        /// </summary>
        public float EvaluateWarpedAlpha()
        {
            float a = Alpha;
            bool raised = EndPosition.Y - StartPosition.Y > 10f;

            // 上顶类专属节奏：动画根运动垂直抬升到顶后（rmY 锁死），位移必须同步停在顶面收势，
            // 否则身体会在动画已站稳的阶段继续被曲线匀速顶上去 → "坐电梯般缓慢上升"。
            if (RaisedTopOutT > 0.01f && raised)
            {
                if (a >= RaisedTopOutT)
                    return 1f;
                // 抓墙期（前段）几乎不抬身（对齐动画前 ~18% rmY≈0），引体期爆发跨上。
                const float grabPhase = 0.22f;
                float localT = a / RaisedTopOutT;
                if (localT < grabPhase)
                    return (localT / grabPhase) * 0.08f;
                float pullT = (localT - grabPhase) / (1f - grabPhase);
                float pull = Mathf.SmoothStep(0f, 1f, pullT);
                return 0.08f + pull * 0.92f;
            }

            if (DistanceCurve == null || DistanceCurve.Length < 2)
                return EaseProgress(a, raised);
            float range = DistanceCurveMax - DistanceCurveMin;
            if (range < 1e-4f)
                return EaseProgress(a, raised);
            float pos;
            if (CurveEndTime > CurveStartTime + 1e-4f && ClipLength > 1e-4f)
            {
                float time = CurveStartTime + (CurveEndTime - CurveStartTime) * a;
                pos = Mathf.Clamp(time / ClipLength, 0f, 1f) * (DistanceCurve.Length - 1);
            }
            else
            {
                pos = a * (DistanceCurve.Length - 1);
            }
            int i0 = Mathf.Clamp((int)Mathf.Floor(pos), 0, DistanceCurve.Length - 1);
            int i1 = Mathf.Min(i0 + 1, DistanceCurve.Length - 1);
            float frac = pos - i0;
            float v = DistanceCurve[i0] + (DistanceCurve[i1] - DistanceCurve[i0]) * frac;
            return Mathf.Clamp((v - DistanceCurveMin) / range, 0f, 1f);
        }

        public Vector3 EvaluatePosition()
        {
            float t = EvaluateWarpedAlpha();
            var p = Vector3.Lerp(StartPosition, EndPosition, t);
            p.Y += ArcHeight * Mathf.Sin(Alpha * Mathf.Pi);
            return p;
        }

        public Quaternion EvaluateRotation()
        {
            float t = Mathf.SmoothStep(0f, 1f, Alpha);
            return Quaternion.Slerp(StartRotation, EndRotation, t);
        }

        public Vector3 EvaluateVelocity(float dt)
        {
            if (dt <= 1e-5f)
                return Vector3.Zero;
            float old = Elapsed;
            Elapsed = Mathf.Max(0f, old - dt);
            var prev = EvaluatePosition();
            Elapsed = Mathf.Min(Duration, old + dt);
            var next = EvaluatePosition();
            Elapsed = old;
            return (next - prev) / (2f * dt);
        }
    }

    /// <summary>按动作类型/步态/左右脚/高度选择 Traversal 剪辑；Auto 保持传统 Mantle 高度+手侧语义。</summary>
    public static class GaspTraversalSelector
    {
        public static int Select(GaspAnimationDatabase db, in GaspLedgeInfo ledge, out string reason)
        {
            reason = null;
            if (db == null || !db.IsLoaded)
            {
                reason = "动画库未加载";
                return -1;
            }
            if (!ledge.Found)
            {
                reason = "没有检测到边缘";
                return -1;
            }
            var action = (GaspTraversalAction)ledge.Action;
            if (action == GaspTraversalAction.Auto || action == GaspTraversalAction.Mantle)
                return SelectMantleAlias(db, in ledge, out reason);

            int clip = SelectDetailed(db, in ledge, action, out reason);
            if (clip >= 0)
                return clip;
            // 细分动作缺剪辑时回退到传统 Mantle，避免整条翻越链路不可用。
            return SelectMantleAlias(db, in ledge, out reason);
        }

        /// <summary>传统 GASP_Mantle_1m/2m 别名选库（Auto/Mantle 与降级回退共用）。</summary>
        private static int SelectMantleAlias(GaspAnimationDatabase db, in GaspLedgeInfo ledge, out string reason)
        {
            reason = null;
            bool oneMeter = ledge.Height <= 120f;
            string heightToken = oneMeter ? "Mantle_1m" : "Mantle_2m";
            string sideToken = ledge.Side == 0 ? "LH" : "RH";

            int fallback = -1;
            for (int i = 0; i < db.Clips.Count; i++)
            {
                var clip = db.Clips[i];
                if (clip.Tag != GaspClipTag.Traversal)
                    continue;
                if (clip.Name.IndexOf(heightToken, System.StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (fallback < 0)
                    fallback = i;
                // 2m 只有一条；1m 优先匹配手侧。
                if (!oneMeter || clip.Name.IndexOf(sideToken, System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return i;
            }
            if (fallback >= 0)
            {
                reason = "手侧剪辑缺失，回退同高度剪辑";
                return fallback;
            }
            reason = "没有高度匹配的 Mantle 剪辑";
            return -1;
        }

        private static int SelectDetailed(GaspAnimationDatabase db, in GaspLedgeInfo ledge,
            GaspTraversalAction action, out string reason)
        {
            string token;
            switch (action)
            {
                case GaspTraversalAction.Vault: token = "_Vault_"; break;
                case GaspTraversalAction.Hurdle: token = "_Hurdle_"; break;
                case GaspTraversalAction.Climb: token = "_Climb_Start_"; break;
                case GaspTraversalAction.Catch: token = "_Catch_"; break;
                default: token = ""; break;
            }
            if (string.IsNullOrEmpty(token))
            {
                reason = "未知 Traversal 动作类型";
                return -1;
            }

            string gaitWord = ledge.Gait >= 3 ? "run" : (ledge.Gait == 2 ? "run" : (ledge.Gait == 1 ? "walk" : "stand"));
            string foot = ledge.Side == 0 ? "Lfoot" : "Rfoot";
            string altFoot = ledge.Side == 0 ? "Rfoot" : "Lfoot";
            string catchStyle = ledge.Height < 90f ? "low" : (ledge.Height < 150f ? "med" : "high");

            int best = -1;
            int bestScore = int.MinValue;
            for (int i = 0; i < db.Clips.Count; i++)
            {
                var clip = db.Clips[i];
                if (clip.Tag != GaspClipTag.Traversal)
                    continue;
                string n = clip.Name;
                if (n.IndexOf(token, System.StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                int score = 10;
                if (n.IndexOf(gaitWord, System.StringComparison.OrdinalIgnoreCase) >= 0) score += 6;
                if (n.EndsWith(foot, System.StringComparison.OrdinalIgnoreCase)) score += 4;
                else if (n.EndsWith(altFoot, System.StringComparison.OrdinalIgnoreCase)) score += 1;
                if (action == GaspTraversalAction.Catch)
                {
                    if (n.IndexOf(catchStyle, System.StringComparison.OrdinalIgnoreCase) >= 0) score += 8;
                    else if (n.IndexOf("Cliff", System.StringComparison.OrdinalIgnoreCase) >= 0 && catchStyle == "high") score += 5;
                }
                // 标准版优先于 V2 变体。
                if (n.IndexOf("_V2_", System.StringComparison.OrdinalIgnoreCase) >= 0) score -= 1;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = i;
                }
            }
            if (best >= 0)
            {
                reason = $"action={action} gait={gaitWord} side={foot} score={bestScore}";
                return best;
            }
            reason = $"没有匹配的 {action} 剪辑";
            return -1;
        }
    }

    /// <summary>
    /// 翻越状态机。只负责检测→选库→运动扭曲计划；位移由调用方按权威层消费。
    /// </summary>
    public sealed class GaspTraversalController
    {
        public GaspTraversalSettings Settings = new GaspTraversalSettings();
        public GaspAnimationDatabase Database;
        public bool Active { get; private set; }
        public GaspTraversalPlan Plan { get; private set; }
        public GaspLedgeInfo Ledge { get; private set; }
        public int StartCount { get; private set; }
        public int FinishCount { get; private set; }
        public int RejectCount { get; private set; }
        public string LastReason { get; private set; } = "";
        public bool StartedThisTick { get; private set; }
        public bool FinishedThisTick { get; private set; }

        private float _cooldown;

        public bool TryStart(in GaspLedgeInfo ledge, Vector3 feetPosition, Quaternion rotation, float now,
            float clipDurationOverride = -1f, float planarSpeed = -1f, bool grounded = true)
        {
            StartedThisTick = false;
            LastReason = "";
            if (Active)
            {
                LastReason = "已在翻越中";
                RejectCount++;
                return false;
            }
            if (_cooldown > 0f)
            {
                LastReason = $"冷却中 {_cooldown:F2}s";
                RejectCount++;
                return false;
            }
            if (!ledge.Found)
            {
                LastReason = "没有检测到边缘";
                RejectCount++;
                return false;
            }
            if (ledge.Height < Settings.MinHeight || ledge.Height > Settings.MaxHeight)
            {
                LastReason = $"高度超范围 {ledge.Height:F0}cm";
                RejectCount++;
                return false;
            }

            int clip = -1;
            GaspMontage montage = null;
            int chooserAction = 0;
            var action = (GaspTraversalAction)ledge.Action;
            bool usedChooser = false;
            float speed = planarSpeed >= 0f ? planarSpeed : ledge.PlanarSpeed;
            int gait = ledge.Gait;
            if (gait == 0 && speed > 1f)
                gait = (int)GaspTraversalClassifier.GaitFromSpeed(speed, 200f, 400f, 600f);
            int movementMode = ledge.MovementMode != 0 ? ledge.MovementMode : (grounded ? 1 : 3);

            // 优先走 UE GASP 的 CHT_TraversalAnims Chooser：几何条件 → ActionType + 候选 Montage。
            if (ledge.HasFrontLedge && Database != null)
            {
                var root = Database.FindTraversalChooser(null);
                if (root != null)
                {
                    var ctx = new GaspTraversalChooserContext
                    {
                        HasFrontLedge = true,
                        HasBackLedge = ledge.HasBackLedge,
                        HasBackFloor = ledge.HasBackFloor,
                        ObstacleHeight = ledge.Height,
                        ObstacleDepth = ledge.ObstacleDepth,
                        BackLedgeHeight = ledge.BackLedgeHeight,
                        MovementMode = movementMode,
                        Gait = gait,
                        Speed = speed,
                    };
                    var valid = new List<string>();
                    var result = GaspTraversalChooserEvaluator.EvaluateDetailed(Database, root, ctx, valid);
                    chooserAction = result.ActionType;
                    if (chooserAction != 0 && valid.Count > 0)
                    {
                        montage = PickMontage(valid, ledge.Side, out clip);
                        if (montage != null && clip >= 0)
                        {
                            usedChooser = true;
                            if (chooserAction == 1)
                                action = GaspTraversalAction.Hurdle;
                            else if (chooserAction == 2)
                                action = GaspTraversalAction.Vault;
                            else if (chooserAction == 3)
                                action = ledge.Height >= GaspTraversalClassifier.ClimbMinHeight
                                    ? GaspTraversalAction.Climb
                                    : GaspTraversalAction.Mantle;
                            else
                                action = GaspTraversalAction.Mantle;
                        }
                    }
                    // 高而窄的障碍（顶面深度 < 59cm、高度超出 Hurdle 上限）会被根表路由到 Hurdles，
                    // 但 Hurdles 子表按高度（≤约 125cm）筛不到候选 → Chooser 空手而回并退回传统路径
                    //（无 Montage、完整攀爬动作被 2s 上限硬压、位移单调斜升像坐电梯）。
                    // 这类几何实际要“攀上顶面”而非翻过去：用顶面攀爬上下文（无后缘/无后方地面、
                    // 顶面视为深平台）再问一次 Chooser，命中 Mantles 子表的 Climb_Start_2_5 / Mantle_1_0 Montage。
                    if (!usedChooser)
                    {
                        valid.Clear();
                        var mantleCtx = new GaspTraversalChooserContext
                        {
                            HasFrontLedge = true,
                            HasBackLedge = false,
                            HasBackFloor = false,
                            ObstacleHeight = ledge.Height,
                            ObstacleDepth = Mathf.Max(ledge.ObstacleDepth, 60f),
                            BackLedgeHeight = ledge.BackLedgeHeight,
                            MovementMode = movementMode,
                            Gait = gait,
                            Speed = speed,
                        };
                        var mantleResult = GaspTraversalChooserEvaluator.EvaluateDetailed(Database, root, mantleCtx, valid);
                        int mantleAction = mantleResult.ActionType;
                        if (mantleAction == 3 && valid.Count > 0)
                        {
                            montage = PickMontage(valid, ledge.Side, out clip);
                            if (montage != null && clip >= 0)
                            {
                                usedChooser = true;
                                chooserAction = mantleAction;
                                action = ledge.Height >= GaspTraversalClassifier.ClimbMinHeight
                                    ? GaspTraversalAction.Climb
                                    : GaspTraversalAction.Mantle;
                            }
                        }
                    }
                    if (!usedChooser)
                        LastReason = $"chooser action={chooserAction} valid={valid.Count}";
                }
            }

            // 无 Chooser 数据/未命中（含旧测试夹具）时回退传统剪辑族选库，保持旧行为。
            if (!usedChooser)
            {
                clip = GaspTraversalSelector.Select(Database, ledge, out string reason);
                if (clip < 0)
                {
                    LastReason = string.IsNullOrEmpty(LastReason) ? (reason ?? "没有可用剪辑") : LastReason + " / " + reason;
                    RejectCount++;
                    return false;
                }
                if (!string.IsNullOrEmpty(LastReason))
                    LastReason += $" -> fallback {Database.Clips[clip].Name}";
            }

            Vector3 end;
            Vector3 inwardDir = Vector3.Zero;
            float arcHeight = Settings.ArcHeight;
            Vector3 warpFrontPos = default;
            Quaternion warpFrontRot = rotation;
            bool hasWarpFront = false, hasWarpBackLedge = false, hasWarpBackFloor = false;
            Vector3 warpBackLedgePos = default, warpBackFloorPos = default;
            float warpBackFloorTime = 0f;
            if (usedChooser)
            {
                var frontN = ledge.FrontLedgeNormal;
                frontN.Y = 0f;
                if (frontN.LengthSquared < 1e-5f)
                {
                    frontN = ledge.WallNormal;
                    frontN.Y = 0f;
                }
                if (frontN.LengthSquared < 1e-5f)
                    frontN = Vector3.Backward;
                frontN.Normalize();
                var frontPos = ledge.FrontLedgeLocation;
                if (frontPos == Vector3.Zero)
                    frontPos = new Vector3(ledge.WallPoint.X, ledge.TopPoint.Y, ledge.WallPoint.Z);
                var inward = -frontN;
                inwardDir = inward;

                var chosenClip = Database.Clips[clip];
                var warpCurve = chosenClip.DistanceFromLedge;
                var curveData = warpCurve != null && warpCurve.Length >= 2 ? warpCurve : null;
                float curveFinal = curveData != null ? curveData[curveData.Length - 1] : 0f;

                // 复刻参考 _update_warp_targets：FrontLedge 总是设置（位置抬高 0.5cm，朝向墙内）。
                if (ledge.HasFrontLedge)
                {
                    warpFrontPos = frontPos + Vector3.Up * 0.5f;
                    var faceWall = new Vector3(inward.X, 0f, inward.Z);
                    warpFrontRot = Quaternion.RotationYawPitchRoll(Mathf.Atan2(faceWall.X, faceWall.Z), 0f, 0f);
                    hasWarpFront = true;
                }

                // Vault/Hurdle：Montage 上 BackLedge 窗口结束时刻采样 distance_from_ledge 曲线。
                float dBackLedge = curveFinal;
                GaspWarpWindow backLedgeWin = null;
                if (montage != null && curveData != null)
                {
                    var backWins = new List<GaspWarpWindow>();
                    montage.CollectWarpWindows("BackLedge", backWins);
                    if (backWins.Count > 0)
                    {
                        backLedgeWin = backWins[0];
                        if (ledge.HasBackLedge)
                        {
                            warpBackLedgePos = ledge.BackLedgeLocation;
                            hasWarpBackLedge = true;
                        }
                        float rate = montage.RateScale > 0.01f ? montage.RateScale : 1f;
                        dBackLedge = chosenClip.SampleCurve("distance_from_ledge", backLedgeWin.EndTime * rate, curveFinal);
                    }
                }

                // Hurdle：BackFloor 窗口结束时刻曲线值与 BackLedge 的差值，沿 backLedgeNormal 推出落地目标。
                float dBackFloor = curveFinal;
                if (montage != null && curveData != null && action == GaspTraversalAction.Hurdle)
                {
                    var floorWins = new List<GaspWarpWindow>();
                    montage.CollectWarpWindows("BackFloor", floorWins);
                    if (floorWins.Count > 0)
                    {
                        var floorWin = floorWins[0];
                        float rate = montage.RateScale > 0.01f ? montage.RateScale : 1f;
                        dBackFloor = chosenClip.SampleCurve("distance_from_ledge", floorWin.EndTime * rate, curveFinal);
                        if (hasWarpBackLedge)
                        {
                            var p = ledge.BackLedgeLocation + ledge.BackLedgeNormal * Mathf.Abs(dBackLedge - dBackFloor);
                            p.Y = ledge.BackFloorLocation.Y;
                            warpBackFloorPos = p;
                            warpBackFloorTime = floorWin.EndTime;
                            hasWarpBackFloor = true;
                        }
                    }
                }

                bool landOnFloor = (action == GaspTraversalAction.Vault || action == GaspTraversalAction.Hurdle) && ledge.HasBackFloor;
                if (landOnFloor)
                {
                    if (action == GaspTraversalAction.Hurdle && hasWarpBackFloor && curveData != null)
                    {
                        // SkewWarp 复刻：BackFloor 窗口把根运动拉到落地目标后，残余根运动 = 曲线终值 - 窗口值，
                        // 终点 = 目标 + 残余（与参考 montage 结束位置一致，不再用固定 LandingOffset 猜）。
                        float residual = Mathf.Max(0f, curveFinal - dBackFloor);
                        end = warpBackFloorPos + inward * residual;
                        end.Y = ledge.BackFloorLocation.Y;
                    }
                    else
                    {
                        // Vault/Hurdle：落到障碍后方地面（后缘再向外 LandingOffset）。
                        end = ledge.BackFloorLocation + inward * Settings.LandingOffset;
                        end.Y = ledge.BackFloorLocation.Y;
                    }
                    // 抛物线弧高必须越过障碍高度。
                    arcHeight = Mathf.Clamp(Mathf.Max(Settings.ArcHeight, ledge.Height + 15f), 0f, 240f);
                }
                else if (action == GaspTraversalAction.Vault || action == GaspTraversalAction.Hurdle)
                {
                    // 参考 OnCompleted：Vault 结束进入 Falling，不吸附平台顶面。
                    // 水平越过薄障碍（后缘 + 曲线残余根运动；无曲线时默认 LandingOffset），Y 回到起跳脚高，
                    // 之后由重力落向后方真实地面；同时避免在顶面登记落点支撑把角色悬在空中。
                    // Hurdle 无后方地面时同样走这里：旧实现会掉进 Mantle 分支落到顶面高度，
                    // 窄障碍顶面落点越过后缘 → 服务端登记悬空落点支撑 → 角色卡在半空僵硬滑移。
                    var basePos = ledge.HasBackLedge
                        ? ledge.BackLedgeLocation
                        : frontPos + inward * Mathf.Min(ledge.ObstacleDepth, 80f);
                    float residual = Settings.LandingOffset;
                    if (hasWarpBackLedge && backLedgeWin != null && curveData != null)
                        residual = Mathf.Max(0f, curveFinal - dBackLedge);
                    end = basePos + inward * residual;
                    end.Y = feetPosition.Y;
                    arcHeight = Mathf.Clamp(Mathf.Max(Settings.ArcHeight, ledge.Height + 15f), 0f, 240f);
                }
                else
                {
                    // Mantle/Climb：落到平台顶面（前缘向内）。窄障碍顶面深度可能小于 LandingOffset，
                    // 固定内缩 45cm 会越过顶面后缘落到空中 → 落点按顶面深度一半收敛，保证脚下真有顶面支撑。
                    float topInset = ResolveTopLandingInset(ledge, Settings.LandingOffset);
                    end = frontPos + inward * topInset;
                    end.Y = frontPos.Y;
                    // 上顶类只叠加小幅越沿弧线：旧版按 height*0.5 加弧（2.3m 墙 +115cm）会让中段比顶面还高，
                    // 人物像坐电梯一样斜向上飘；小弧让垂直高度单调升到顶面，贴合攀爬动画的拉起节奏。
                    arcHeight = Mathf.Clamp(Settings.ArcHeight + ledge.Height * 0.05f, 0f, 24f);
                }
                // 权威层限制水平位移 ≤250cm，预留 10cm 安全边。
                const float MaxPlanarDistance = 240f;
                var flat = new Vector3(end.X - feetPosition.X, 0f, end.Z - feetPosition.Z);
                float flatLen = flat.Length;
                if (flatLen > MaxPlanarDistance)
                {
                    float k = MaxPlanarDistance / flatLen;
                    end.X = feetPosition.X + flat.X * k;
                    end.Z = feetPosition.Z + flat.Z * k;
                }
            }
            else
            {
                var n = ledge.WallNormal;
                n.Y = 0f;
                if (n.LengthSquared < 1e-5f)
                    n = Vector3.Backward;
                n.Normalize();
                // 顶面落点同样按顶面深度收敛：窄障碍顶面深度不足 LandingOffset 时不会落到顶面外悬空。
                float topInset = ResolveTopLandingInset(ledge, Settings.LandingOffset);
                inwardDir = -n;
                if (ledge.HasFrontLedge && ledge.FrontLedgeLocation != Vector3.Zero)
                    end = ledge.FrontLedgeLocation + inwardDir * topInset;
                else
                    end = ledge.TopPoint + inwardDir * topInset;
                end.Y = ledge.TopPoint.Y;
            }

            var clipInfo = Database.Clips[clip];
            float clipLength = clipInfo.Length;

            // 有效“动作段”终点：优先取 Montage 的 BlendOut 通知起点（BP_NotifyState_MontageBlendOut 之后
            // 角色已交还给移动系统，后续只是跑出去/收势）。旧实现拿整段 Montage（常 2~3.3s）压到 2s，
            // 动画提前淡出、位移曲线却还拖满 2s → 攀爬/爬高/跨越全程“滞涩 + 僵硬滑动”。
            float montageRate = montage != null && montage.RateScale > 0.01f ? montage.RateScale : 1f;
            float motionEnd = usedChooser && montage != null && montage.Length > 0.05f ? montage.Length : clipLength;
            // 上顶类（Mantle/Climb）：BlendOut 通知区间（如 Climb_Start_2_5 的 1.89s~2.75s）仍包含
            // 抬腿跨上/起身的实质动作；旧实现取区间起点当动作结束，会在引体拉起结束处直接切回 MM
            //（只剩伸手抓拉、没有抬腿，身体被位移曲线顶上去）。改为播到 BlendOut 结束（Montage 有效尾段）。
            // 平地越障（Vault/Hurdle）：BlendOut 起点即已越过障碍，沿用起点尽快交还移动系统。
            bool topLandingAction = action == GaspTraversalAction.Mantle || action == GaspTraversalAction.Climb;
            if (usedChooser && montage != null && montage.BlendOutWindows.Count > 0)
            {
                float boStart = montage.BlendOutWindows[0].StartTime;
                float boEnd = montage.BlendOutWindows[0].EndTime;
                if (topLandingAction && boEnd > boStart + 0.05f && boEnd <= clipLength + 0.05f)
                    motionEnd = boEnd;
                else if (boStart > 0.05f && boStart < motionEnd)
                    motionEnd = boStart;
            }
            float clipEnd = usedChooser ? Mathf.Clamp(motionEnd * montageRate, 0.05f, clipLength) : clipLength;

            // 上顶类（Mantle/Climb）动作窗口校准（按动画自身根运动相位取窗口）：
            // 动画真实节奏 = 抓沿起势 → 引体拉起 → 抬腿跨上（rmY 封顶）→ 站定收势（rmY 不变，仅 BlendOut 淡出）。
            // 旧实现两种截法都不连贯：播到 BlendOut 结束再压到 2s → 跨腿上台一闪而过；
            // 掐在 rmY 封顶 → 跨腿上台半途截断直接切待机，与“站到台面”的动画断开。
            // 现在终点 = 封顶后保留一小段站定收势（不越过 Montage 有效尾段），让“跨腿上台→站到台面”
            // 在同一段动画里连贯完成；起点在下方只保留起手抓沿姿态约 0.15s，删掉根运动开始前的静止拖时。
            float topOutClipTime = -1f;
            float riseStartClipTime = -1f;
            bool raisedPlanEarly = end.Y - feetPosition.Y > 10f;
            if (usedChooser && topLandingAction && raisedPlanEarly && clipInfo.HasRootMotionTranslation
                && clipInfo.RootMotionSourcePositions != null && clipInfo.RootMotionSourcePositions.Length >= 4)
            {
                topOutClipTime = FindVerticalRootPlateauTime(clipInfo, 0f, clipEnd);
                if (topOutClipTime > 0.5f)
                {
                    riseStartClipTime = FindVerticalRootRiseTime(clipInfo, 0f, clipEnd);
                    // 封顶后只保留 0.12s 站定收势（压缩后约 0.07s）：姿态落到站定即交还待机，起身不再拖慢。
                    float settleEnd = Mathf.Min(clipEnd, topOutClipTime + 0.12f);
                    clipEnd = Mathf.Max(topOutClipTime, settleEnd);
                }
            }

            // 水平位移方向 & 离前缘的水平距离：把根运动/时长对齐到真实几何。
            float flatDx = end.X - feetPosition.X;
            float flatDz = end.Z - feetPosition.Z;
            float travel = Mathf.Sqrt(flatDx * flatDx + flatDz * flatDz);
            Vector3 travelDir = inwardDir;
            if (travel > 1e-3f)
                travelDir = new Vector3(flatDx / travel, 0f, flatDz / travel);
            else if (travelDir.LengthSquared < 1e-6f)
                travelDir = Vector3.Forward;
            if (travelDir.LengthSquared > 1e-6f)
                travelDir.Normalize();

            float gap = 0f;
            if (usedChooser)
            {
                var frontRef = ledge.HasFrontLedge
                    ? ledge.FrontLedgeLocation
                    : new Vector3(ledge.WallPoint.X, ledge.TopPoint.Y, ledge.WallPoint.Z);
                gap = (frontRef.X - feetPosition.X) * travelDir.X + (frontRef.Z - feetPosition.Z) * travelDir.Z;
                if (gap < 0f) gap = 0f;
                // 计划被权威水平位移上限截短到够不到前沿 → 直接拒绝，避免“在半空/墙前落地”。
                if (travel > 0.5f && travel < gap + 1f)
                {
                    LastReason = $"离边缘太远：需要 {gap:F0}cm，上限只剩 {travel:F0}cm";
                    RejectCount++;
                    return false;
                }
            }

            // 根运动对齐：按剪辑 root 的真实前向位移取播放起点 t0，使播放窗口内动画“地面速度”
            // 与计划位移一致（否则动画在原地跑 500cm/s、身体只挪 140cm/s → 脚底打滑）。
            // 仅用于平地越障（Vault/Hurdle 含跑近段）：上顶类（Mantle/Climb）的 UE 根运动（2.5m 攀爬约 2.8m）
            // 远大于贴墙落点的真实位移，若后移起点会裁掉伸手抓沿/引体起手段，让动画从半空姿态开播。
            float t0 = 0f;
            bool travelAdjusted = false;
            if (!topLandingAction && usedChooser && clipInfo.HasRootMotionTranslation && clipInfo.RootMotionSourcePositions != null
                && clipInfo.RootMotionSourcePositions.Length >= 2 && clipEnd > 0.05f)
            {
                Vector3 rmBase = clipInfo.SampleRootMotionSourcePosition(0f);
                float rEnd = clipInfo.SampleRootMotionSourcePosition(clipEnd).Y - rmBase.Y;
                if (rEnd > 20f)
                {
                    float target = Mathf.Min(travel, 240f);
                    float rStartTarget = rEnd - target;
                    // 只有剪辑根运动明显超过计划位移（>20cm，例如跑动变体含跑近段）才后移起点；
                    // 几厘米的差值是站立短剪辑的自然收尾，后移只会白白丢掉起手姿态。
                    if (rStartTarget > 20f)
                    {
                        // 根运动累计位移单调递增：二分找到“剩余位移恰好等于计划位移”的起点。
                        float lo = 0f, hi = clipEnd;
                        for (int it = 0; it < 28; it++)
                        {
                            float mid = (lo + hi) * 0.5f;
                            float rm = clipInfo.SampleRootMotionSourcePosition(mid).Y - rmBase.Y;
                            if (rm < rStartTarget) lo = mid;
                            else hi = mid;
                        }
                        t0 = (lo + hi) * 0.5f;
                    }
                    float spanTravel = rEnd - (clipInfo.SampleRootMotionSourcePosition(t0).Y - rmBase.Y);
                    if (spanTravel > 5f && spanTravel < travel - 1f)
                    {
                        // 站立/慢走短剪辑的根运动比几何目标短：终点收缩到真实根运动位移（仍须越过前沿）。
                        if (spanTravel >= gap + 10f)
                        {
                            travel = spanTravel;
                            travelAdjusted = true;
                        }
                    }
                    else if (rEnd > travel * 1.06f)
                    {
                        travelAdjusted = true;
                    }
                }
            }
            if (travelAdjusted)
            {
                end.X = feetPosition.X + travelDir.X * travel;
                end.Z = feetPosition.Z + travelDir.Z * travel;
            }

            // 上顶类窗口起点：只保留起手抓沿姿态约 0.15s，删掉根运动开始前长时间原地不动的拖时段。
            if (topLandingAction && topOutClipTime > 0f && riseStartClipTime > 0.15f)
                t0 = Mathf.Max(0f, riseStartClipTime - 0.15f);

            // 计划时长 = 播放窗口时长（[t0, clipEnd]）；超上限才压缩并用 PlayRate 同步加速动画。
            // 下限与服务端 TraversalLimits.MinDuration=0.25s 对齐（旧实现 0.2s 会被权威拒绝）。
            float maxDuration = Settings.MaxDuration > 0.25f ? Settings.MaxDuration : 2.0f;
            // 上顶类动作偏长：收敛到更短的目标时长（TopLandingMaxDuration），由 PlayRate 同步加速，
            // 避免“跨腿上台→站到台面”整段动画拖太久；等待动画与位移仍用同一时长，天然同步。
            float durationCap = maxDuration;
            if (topLandingAction && topOutClipTime > 0f && Settings.TopLandingMaxDuration > 0.25f)
                durationCap = Mathf.Min(durationCap, Settings.TopLandingMaxDuration);
            float span = Mathf.Max(0.05f, clipEnd - t0);
            float duration;
            if (clipDurationOverride > 0f)
            {
                duration = Mathf.Clamp(clipDurationOverride, 0.25f, durationCap);
            }
            else
            {
                duration = Mathf.Clamp(span, 0.25f, durationCap);
            }
            float playRate = Mathf.Clamp(span / duration, 0.25f, 4f);

            var curve = clipInfo.DistanceFromLedge;
            bool hasCurve = curve != null && curve.Length >= 2;
            float curveMin = 0f, curveMax = 0f;
            if (hasCurve)
            {
                // 曲线归一化范围取实际播放窗口 [t0, clipEnd]，起点/终点进度恰好 0/1。
                float v0 = clipInfo.SampleCurve("distance_from_ledge", t0, curve[0]);
                float v1 = clipInfo.SampleCurve("distance_from_ledge", clipEnd, curve[curve.Length - 1]);
                if (v1 > v0 + 1e-3f)
                {
                    curveMin = v0;
                    curveMax = v1;
                }
                else
                {
                    curveMin = curve[0];
                    curveMax = curve[0];
                    for (int i = 1; i < curve.Length; i++)
                    {
                        if (curve[i] < curveMin) curveMin = curve[i];
                        if (curve[i] > curveMax) curveMax = curve[i];
                    }
                }
            }
            // 供日志/烟雾检查：动作真正结束的剪辑时间（上顶类 = 根运动封顶 + 站定收势）。
            float explicitLength = clipEnd;

            // 上顶类节奏锚点：扫描播放窗口 [t0, clipEnd] 内根运动 rmY，找到"到达峰值并锁死"的时刻。
            // 位移曲线在该归一化时刻前完成全部抬升、之后保持在顶面收势——避免动画已站稳而身体还在爬升。
            float raisedTopOutT = 0f;
            bool raisedPlan = end.Y - feetPosition.Y > 10f;
            if (topLandingAction && raisedPlan && clipInfo.HasRootMotionTranslation
                && clipInfo.RootMotionSourcePositions != null && clipInfo.RootMotionSourcePositions.Length >= 4
                && clipEnd > t0 + 0.1f)
            {
                float rmBaseY = clipInfo.SampleRootMotionSourcePosition(t0).Y;
                float rmPeakY = rmBaseY;
                float peakT = t0;
                int pts = clipInfo.RootMotionSourcePositions.Length;
                float clipRate = clipInfo.Length > 1e-4f ? clipInfo.Length : 1f;
                // 窗口内逐点扫描 rmY；记录最大抬升首次出现的时刻。
                for (int f = 0; f < pts; f++)
                {
                    float ft = (float)f / (pts - 1) * clipRate;
                    if (ft < t0 - 1e-4f || ft > clipEnd + 1e-4f)
                        continue;
                    float y = clipInfo.RootMotionSourcePositions[f].Y - rmBaseY;
                    if (y > rmPeakY + 0.5f)
                    {
                        rmPeakY = y;
                        peakT = ft;
                    }
                }
                if (rmPeakY > 20f)
                {
                    // 归一化到计划播放窗口：窗口终点 = 封顶 + 站定收势，锚点在 0.8 左右（约 80% 处身体到顶，
                    // 余下 ~0.25s 与动画的“站定收势”同步收尾，不再到顶后久站）。
                    // 仍钳制下限 0.55，避免极端短剪辑的抬升段被压太短。
                    float spanClip = clipEnd - t0;
                    float nt = (peakT - t0) / spanClip;
                    raisedTopOutT = Mathf.Clamp(nt, 0.55f, 1f);
                    // 攀爬节奏曲线本身已含"慢起-爆发-到顶保持"的抬升形状，中段不需要再叠加抛物线弧，
                    // 否则弧峰与快抬段重叠会让身体越过顶面（peakY > endY）。收敛为仅保留极小的越沿余量。
                    arcHeight = Mathf.Min(arcHeight, 2f);
                }
            }

            Plan = new GaspTraversalPlan
            {
                Clip = clip,
                ClipName = clipInfo.Name,
                Duration = duration,
                StartPosition = feetPosition,
                EndPosition = end,
                StartRotation = rotation,
                EndRotation = rotation,
                ArcHeight = arcHeight,
                Elapsed = 0f,
                PlayRate = playRate,
                DistanceCurve = hasCurve ? curve : null,
                DistanceCurveMin = curveMin,
                DistanceCurveMax = curveMax,
                ClipLength = clipLength,
                CurveStartTime = t0,
                CurveEndTime = clipEnd,
                RaisedTopOutT = raisedTopOutT,
                Montage = montage,
                MontageName = montage != null ? montage.Name : "",
                ActionName = action.ToString(),
                ChooserAction = (byte)chooserAction,
                MontageStartTime = t0,
                MontageLength = explicitLength,
                FromChooser = usedChooser,
                HasWarpFrontLedge = hasWarpFront,
                WarpFrontLedgePosition = warpFrontPos,
                WarpFrontLedgeRotation = warpFrontRot,
                HasWarpBackLedge = hasWarpBackLedge,
                WarpBackLedgePosition = warpBackLedgePos,
                HasWarpBackFloor = hasWarpBackFloor,
                WarpBackFloorPosition = warpBackFloorPos,
                WarpBackFloorTime = warpBackFloorTime,
            };
            var stored = ledge;
            stored.Action = (byte)action;
            stored.Gait = (byte)gait;
            stored.FromAir = !grounded;
            Ledge = stored;
            Active = true;
            StartedThisTick = true;
            StartCount++;
            return true;
        }

        /// <summary>
        /// 顶面落点的内缩距离：宽平台沿用 <paramref name="landingOffset"/>（45cm），
        /// 窄障碍顶面（<see cref="GaspLedgeInfo.ObstacleDepth"/> 较小）收敛到顶面深度一半，避免落点越过顶面后缘悬空。
        /// </summary>
        private static float ResolveTopLandingInset(in GaspLedgeInfo ledge, float landingOffset)
        {
            float depth = ledge.HasBackLedge && ledge.ObstacleDepth > 0.5f ? ledge.ObstacleDepth : 220f;
            return Mathf.Min(landingOffset, Mathf.Max(depth * 0.5f, 2.5f));
        }

        /// <summary>
        /// 扫描剪辑 [from, to] 窗口内的垂直根运动，返回抬升“封顶”时刻（最后一次显著上升的采样时间）。
        /// 攀爬/上顶动画在该时刻之后根运动垂直分量不再抬升（只是 BlendOut 收势/站立），
        /// 可作为动作窗口的真实终点；无抬升或数据缺失返回 -1。
        /// </summary>
        private static float FindVerticalRootPlateauTime(GaspClip clip, float from, float to)
        {
            if (clip == null || !clip.HasRootMotionTranslation || clip.RootMotionSourcePositions == null)
                return -1f;
            int pts = clip.RootMotionSourcePositions.Length;
            if (pts < 4 || clip.Length <= 1e-4f)
                return -1f;
            float baseY = clip.SampleRootMotionSourcePosition(from).Y;
            float peakY = 0f;
            float peakT = from;
            for (int f = 0; f < pts; f++)
            {
                float ft = (float)f / (pts - 1) * clip.Length;
                if (ft < from - 1e-4f || ft > to + 1e-4f)
                    continue;
                float y = clip.RootMotionSourcePositions[f].Y - baseY;
                if (y > peakY + 0.5f)
                {
                    peakY = y;
                    peakT = ft;
                }
            }
            return peakY > 20f ? peakT : -1f;
        }

        /// <summary>
        /// 扫描剪辑 [from, to] 窗口内的垂直根运动，返回抬升首次开始的时刻（相对 <paramref name="from"/> 的基线抬升超过 5cm）。
        /// 用于在窗口超长时裁掉起手前的静止准备段（该时刻之前动画尚未真正抬身），保留原速抬升段。
        /// </summary>
        private static float FindVerticalRootRiseTime(GaspClip clip, float from, float to)
        {
            if (clip == null || !clip.HasRootMotionTranslation || clip.RootMotionSourcePositions == null)
                return -1f;
            int pts = clip.RootMotionSourcePositions.Length;
            if (pts < 4 || clip.Length <= 1e-4f)
                return -1f;
            float baseY = clip.SampleRootMotionSourcePosition(from).Y;
            for (int f = 0; f < pts; f++)
            {
                float ft = (float)f / (pts - 1) * clip.Length;
                if (ft < from - 1e-4f || ft > to + 1e-4f)
                    continue;
                if (clip.RootMotionSourcePositions[f].Y - baseY > 5f)
                    return ft;
            }
            return -1f;
        }

        /// <summary>在 Chooser 给出的候选 Montage 中按存在性与左右脚侧别挑选，返回可播放剪辑索引。</summary>
        private GaspMontage PickMontage(List<string> valid, byte side, out int clip)
        {
            clip = -1;
            if (Database == null || valid == null)
                return null;
            string sideToken = side == 0 ? "Lfoot" : "Rfoot";
            GaspMontage first = null;
            int firstClip = -1;
            for (int i = 0; i < valid.Count; i++)
            {
                var m = FindMontage(valid[i]);
                if (m == null)
                    continue;
                int c = ResolveMontageClip(Database, m);
                if (c < 0)
                    continue;
                if (first == null)
                {
                    first = m;
                    firstClip = c;
                }
                if (m.Name.IndexOf(sideToken, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    clip = c;
                    return m;
                }
            }
            if (first != null)
            {
                clip = firstClip;
                return first;
            }
            return null;
        }

        private GaspMontage FindMontage(string name)
        {
            if (Database == null || string.IsNullOrEmpty(name))
                return null;
            for (int i = 0; i < Database.Montages.Count; i++)
            {
                if (string.Equals(Database.Montages[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return Database.Montages[i];
            }
            for (int i = 0; i < Database.Montages.Count; i++)
            {
                if (Database.Montages[i].Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                    return Database.Montages[i];
            }
            return null;
        }

        /// <summary>解析 Montage 主段引用的剪辑在动画库中的索引。</summary>
        public static int ResolveMontageClip(GaspAnimationDatabase db, GaspMontage m)
        {
            if (db == null || m == null)
                return -1;
            var seg = m.PrimarySegment;
            if (seg != null && !string.IsNullOrEmpty(seg.AnimReference))
            {
                int idx = db.FindClipIndex(seg.AnimReference);
                if (idx >= 0)
                    return idx;
            }
            for (int i = 0; i < m.Sections.Count; i++)
            {
                var linked = m.Sections[i].LinkedSequence;
                if (!string.IsNullOrEmpty(linked))
                {
                    int idx = db.FindClipIndex(linked);
                    if (idx >= 0)
                        return idx;
                }
            }
            return -1;
        }

        public void Tick(float dt)
        {
            FinishedThisTick = false;
            if (_cooldown > 0f)
                _cooldown = Mathf.Max(0f, _cooldown - dt);
            if (!Active || Plan == null)
                return;

            Plan.Elapsed += dt;
            if (Plan.Done)
            {
                Active = false;
                FinishedThisTick = true;
                FinishCount++;
                _cooldown = Settings.CooldownSeconds;
            }
        }

        public void Cancel()
        {
            Active = false;
            Plan = null;
            _cooldown = Settings.CooldownSeconds;
        }

        public Vector3 CurrentPosition => Plan != null ? Plan.EvaluatePosition() : Vector3.Zero;
        public Quaternion CurrentRotation => Plan != null ? Plan.EvaluateRotation() : Quaternion.Identity;
    }
}
