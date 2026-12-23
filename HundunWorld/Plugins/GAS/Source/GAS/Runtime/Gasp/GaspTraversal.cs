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

        public bool Done => Elapsed >= Duration;
        public float Alpha => Mathf.Saturate(Duration <= 1e-4f ? 1f : Elapsed / Duration);

        /// <summary>
        /// 把当前时间进度映射成空间进度：有 distance_from_ledge 曲线时按曲线归一化值推进
        /// （贴近/离开边缘的速度跟随 UE 资产曲线），无曲线时回退到 smoothstep。
        /// </summary>
        public float EvaluateWarpedAlpha()
        {
            float a = Alpha;
            if (DistanceCurve == null || DistanceCurve.Length < 2)
                return Mathf.SmoothStep(0f, 1f, a);
            float range = DistanceCurveMax - DistanceCurveMin;
            if (range < 1e-4f)
                return Mathf.SmoothStep(0f, 1f, a);
            float pos = a * (DistanceCurve.Length - 1);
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
                else if (action == GaspTraversalAction.Vault)
                {
                    // 参考 OnCompleted：Vault 结束进入 Falling，不吸附平台顶面。
                    // 水平越过薄障碍（后缘 + 曲线残余根运动；无曲线时默认 LandingOffset），Y 回到起跳脚高，
                    // 之后由重力落向后方真实地面；同时避免在顶面登记落点支撑把角色悬在空中。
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
                    // Mantle/Climb：落到平台顶面（前缘向内 LandingOffset）。
                    end = frontPos + inward * Settings.LandingOffset;
                    end.Y = frontPos.Y;
                    // 抬高弧线与高度成比例：跨越墙沿时脚部已越过顶面，避免斜穿墙体。
                    arcHeight = Mathf.Clamp(Mathf.Max(Settings.ArcHeight, ledge.Height * 0.5f), 0f, 240f);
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
                end = ledge.TopPoint - n * Settings.LandingOffset;
                end.Y = ledge.TopPoint.Y;
            }

            float clipLength = Database.Clips[clip].Length;
            float explicitLength = usedChooser && montage != null && montage.Length > 0.05f ? montage.Length : clipLength;
            float maxDuration = Settings.MaxDuration > 0.2f ? Settings.MaxDuration : 2.0f;
            float duration = clipDurationOverride > 0f
                ? clipDurationOverride
                : Mathf.Min(explicitLength, maxDuration);
            duration = Mathf.Clamp(duration, 0.2f, maxDuration);
            float playRate = explicitLength > 0.01f ? Mathf.Clamp(explicitLength / duration, 1f, 4f) : 1f;

            var curve = Database.Clips[clip].DistanceFromLedge;
            float curveMin = 0f, curveMax = 0f;
            if (curve != null && curve.Length >= 2)
            {
                curveMin = curve[0];
                curveMax = curve[0];
                for (int i = 1; i < curve.Length; i++)
                {
                    if (curve[i] < curveMin) curveMin = curve[i];
                    if (curve[i] > curveMax) curveMax = curve[i];
                }
            }
            Plan = new GaspTraversalPlan
            {
                Clip = clip,
                ClipName = Database.Clips[clip].Name,
                Duration = Mathf.Max(0.2f, duration),
                StartPosition = feetPosition,
                EndPosition = end,
                StartRotation = rotation,
                EndRotation = rotation,
                ArcHeight = arcHeight,
                Elapsed = 0f,
                PlayRate = playRate,
                DistanceCurve = curve != null && curve.Length >= 2 ? curve : null,
                DistanceCurveMin = curveMin,
                DistanceCurveMax = curveMax,
                Montage = montage,
                MontageName = montage != null ? montage.Name : "",
                ActionName = action.ToString(),
                ChooserAction = (byte)chooserAction,
                MontageStartTime = 0f,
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
