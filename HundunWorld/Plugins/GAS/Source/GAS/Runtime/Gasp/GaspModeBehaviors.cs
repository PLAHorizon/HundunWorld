using FlaxEngine;

namespace HundunWorld.GAS.Gasp
{
    /// <summary>空中剪辑分类：起跳、下落循环、落地。</summary>
    public enum GaspAirClipKind
    {
        Takeoff,
        Fall,
        Land,
    }

    /// <summary>Air 多剪辑匹配的输入上下文（全部使用 GASP 的厘米/弧度口径）。</summary>
    public struct GaspAirContext
    {
        public Vector3 PlanarVelocity;
        public Vector3 Forward;
        public float VerticalSpeed;
        public float FallPeak;
        public float WalkSpeed;
        public float RunSpeed;
        public float SprintSpeed;
        /// <summary>0=左脚，1=右脚；用于匹配 *_Lfoot/*_Rfoot 落地/起跳变体。</summary>
        public int FootSide;
        public bool Heavy;
        /// <summary>起跳环境（见 <see cref="GaspJumpGapKind"/>）：0=普通，1=Across（跨越空隙），2=Cliff（跳崖）。</summary>
        public byte GapKind;
    }

    /// <summary>起跳环境分类：决定是否匹配 Jump_F_Start_Across / Jump_F_Start_Cliff 起跳剪辑。</summary>
    public enum GaspJumpGapKind : byte
    {
        None = 0,
        /// <summary>前方有一段空隙、且对岸有同高可落脚台面（两段高墙/平台之间的空隙）。</summary>
        Across = 1,
        /// <summary>前方是空隙/悬崖且探测范围内没有对岸台面（跳下高处）。</summary>
        Cliff = 2,
    }

    /// <summary>
    /// 起跳空隙判定（纯函数，按前方支撑采样序列判定，便于离线测试）：
    /// 从角色前方逐段探测“脚下同高是否有支撑面”，找第一段连续无支撑区间——
    /// 宽度 ≥ <see cref="MinGapWidth"/> 且其后重新出现支撑 → <see cref="GaspJumpGapKind.Across"/>；
    /// 宽度 ≥ <see cref="MinGapWidth"/> 且到采样末尾都没有支撑 → <see cref="GaspJumpGapKind.Cliff"/>。
    /// 单点/过窄缺口（≤20cm，台阶缝/碰撞缝噪声）忽略，避免普通起跳误匹配。
    /// </summary>
    public static class GaspJumpGap
    {
        /// <summary>首个采样距离（厘米）：避开角色胶囊自身半径范围。</summary>
        public const float StartDistance = 20f;
        /// <summary>采样步长（厘米）。</summary>
        public const float Step = 20f;
        /// <summary>有效空隙的最小宽度（厘米）。</summary>
        public const float MinGapWidth = 30f;
        /// <summary>最远跨越距离（厘米）：覆盖冲刺跳与 Across 翻越可达的长距离空隙。</summary>
        public const float MaxDistance = 700f;

        /// <summary>采样点数量（距离 = StartDistance + i*Step，i=0..Count-1）。</summary>
        public static int SampleCount => (int)((MaxDistance - StartDistance) / Step) + 1;

        public static GaspJumpGapKind Classify(bool[] samples)
        {
            if (samples == null || samples.Length == 0)
                return GaspJumpGapKind.None;
            float gapStart = -1f, gapEnd = -1f;
            for (int i = 0; i < samples.Length; i++)
            {
                float d = StartDistance + i * Step;
                if (!samples[i])
                {
                    if (gapStart < 0f) gapStart = d;
                    gapEnd = d;
                }
                else if (gapStart >= 0f)
                {
                    // 越过空隙后重新踩到同高支撑面：空隙够宽就是跨越（Across）。
                    if (d - gapStart >= MinGapWidth)
                        return GaspJumpGapKind.Across;
                    gapStart = -1f; // 窄缝噪声，继续找
                }
            }
            if (gapStart >= 0f && gapEnd - gapStart >= MinGapWidth)
                return GaspJumpGapKind.Cliff;
            return GaspJumpGapKind.None;
        }
    }

    /// <summary>
    /// Air Jump/Fall/Land 多剪辑选择器：按 步态（Stand/Walk/Run/Sprint）、前后方向、轻重落地、
    /// 左右脚从库内 79 条 Air 剪辑里打分选最合适的一条；匹配不到时回退到 GASP_ 规范别名。
    /// </summary>
    public static class GaspAirSelector
    {
        public static int Select(GaspAnimationDatabase db, in GaspAirContext ctx, GaspAirClipKind kind, out string reason)
        {
            reason = "";
            if (db == null || !db.IsLoaded)
                return -1;
            string gait = GaitWord(in ctx);
            string dir = DirectionWord(in ctx);
            string foot = ctx.FootSide == 1 ? "Rfoot" : "Lfoot";
            string altFoot = ctx.FootSide == 1 ? "Lfoot" : "Rfoot";

            if (kind == GaspAirClipKind.Fall)
                return SelectFall(db, out reason);

            int best = -1;
            int bestScore = int.MinValue;
            for (int i = 0; i < db.Clips.Count; i++)
            {
                var clip = db.Clips[i];
                if (clip.Tag != GaspClipTag.Air)
                    continue;
                string n = clip.Name;
                if (IsAlias(n))
                    continue;
                int score = -1000;
                if (kind == GaspAirClipKind.Takeoff)
                {
                    if (n.IndexOf("_Start", System.StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    score = 10;
                    if (HasWord(n, gait)) score += 8;
                    if (n.IndexOf("_" + dir + "_", System.StringComparison.OrdinalIgnoreCase) >= 0) score += 4;
                    if (n.EndsWith(foot, System.StringComparison.OrdinalIgnoreCase)) score += 3;
                    else if (n.EndsWith(altFoot, System.StringComparison.OrdinalIgnoreCase)) score += 1;
                    // 起跳环境匹配：跨越空隙用 Across、跳崖用 Cliff；普通起跳仍压低这两类避免误选。
                    bool isAcross = n.IndexOf("Across", System.StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isCliff = n.IndexOf("Cliff", System.StringComparison.OrdinalIgnoreCase) >= 0;
                    if (ctx.GapKind == (byte)GaspJumpGapKind.Across)
                    {
                        if (isAcross) score += 20;
                        else if (isCliff) score -= 8;
                        else score -= 8;
                    }
                    else if (ctx.GapKind == (byte)GaspJumpGapKind.Cliff)
                    {
                        if (isCliff) score += 20;
                        else if (isAcross) score -= 8;
                        else score -= 8;
                    }
                    else if (isCliff || isAcross)
                    {
                        score -= 3;
                    }
                }
                else
                {
                    if (n.IndexOf("_Land", System.StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    if (n.IndexOf("_Off", System.StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;
                    score = 10;
                    string weightWord = ctx.Heavy ? "Heavy" : "Light";
                    if (HasWord(n, weightWord)) score += 8;
                    if (HasWord(n, gait)) score += 6;
                    if (n.IndexOf("_" + dir + "_", System.StringComparison.OrdinalIgnoreCase) >= 0) score += 3;
                    if (n.EndsWith(foot, System.StringComparison.OrdinalIgnoreCase)) score += 2;
                    else if (n.EndsWith(altFoot, System.StringComparison.OrdinalIgnoreCase)) score += 1;
                    // Roll/Stumble 属于特殊落地，只有确实需要时才优先；避免抢占普通 Heavy/Light。
                    if (n.IndexOf("Roll", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("Stumble", System.StringComparison.OrdinalIgnoreCase) >= 0) score -= 4;
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    best = i;
                }
            }

            if (best < 0)
            {
                string alias = kind == GaspAirClipKind.Takeoff
                    ? "GASP_JumpLoop"
                    : (ctx.Heavy ? "GASP_Land_Heavy" : "GASP_Land_Light");
                best = FindExact(db, alias);
                reason = "fallback:" + alias;
            }
            else
            {
                reason = "gait=" + gait + " dir=" + dir + " foot=" + foot + " score=" + bestScore;
            }
            return best;
        }

        public static int SelectFall(GaspAnimationDatabase db, out string reason)
        {
            int exact = FindExact(db, "GASP_FallLoop");
            if (exact >= 0)
            {
                reason = "GASP_FallLoop";
                return exact;
            }
            int best = -1;
            for (int i = 0; i < db.Clips.Count; i++)
            {
                var c = db.Clips[i];
                if (c.Tag == GaspClipTag.Air && c.Loop &&
                    c.Name.IndexOf("Fall", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    best = i;
                    break;
                }
            }
            reason = best >= 0 ? db.Clips[best].Name : "none";
            return best;
        }

        public static string GaitWord(in GaspAirContext ctx)
        {
            float speed = new Vector3(ctx.PlanarVelocity.X, 0f, ctx.PlanarVelocity.Z).Length;
            float walk = ctx.WalkSpeed > 1f ? ctx.WalkSpeed : 200f;
            float run = ctx.RunSpeed > 1f ? ctx.RunSpeed : 400f;
            float sprint = ctx.SprintSpeed > 1f ? ctx.SprintSpeed : 600f;
            if (speed < Mathf.Max(60f, walk * 0.45f)) return "Stand";
            if (speed < Mathf.Max(120f, (walk + run) * 0.5f)) return "Walk";
            if (speed < Mathf.Max(200f, (run + sprint) * 0.5f)) return "Run";
            return "Sprint";
        }

        public static string DirectionWord(in GaspAirContext ctx)
        {
            Vector3 v = new Vector3(ctx.PlanarVelocity.X, 0f, ctx.PlanarVelocity.Z);
            Vector3 f = new Vector3(ctx.Forward.X, 0f, ctx.Forward.Z);
            if (v.LengthSquared < 1f || f.LengthSquared < 1e-4f)
                return "F";
            return Vector3.Dot(v.Normalized, f.Normalized) < -0.25f ? "B" : "F";
        }

        private static bool IsAlias(string name)
            => name.StartsWith("GASP_", System.StringComparison.OrdinalIgnoreCase);

        private static bool HasWord(string name, string word)
            => name.IndexOf(word, System.StringComparison.OrdinalIgnoreCase) >= 0;

        private static int FindExact(GaspAnimationDatabase db, string name)
        {
            for (int i = 0; i < db.Clips.Count; i++)
            {
                if (string.Equals(db.Clips[i].Name, name, System.StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }
    }

    public enum GaspSlideStyle
    {
        FootOut = 0,
        KneesOut = 1,
    }

    public enum GaspSlideClipPhase
    {
        Into,
        Loop,
        Out,
    }

    /// <summary>Slide 剪辑选择：进入（按左右脚）→ 循环 → 退出（按静止/移动与蹲姿）。</summary>
    public static class GaspSlideSelector
    {
        public static int Select(GaspAnimationDatabase db, GaspSlideStyle style, GaspSlideClipPhase phase,
            int footSide, bool moving, bool crouching, byte gait, out string reason)
        {
            reason = "";
            if (db == null || !db.IsLoaded)
                return -1;
            string styleToken = style == GaspSlideStyle.KneesOut ? "Slide_KneesOut" : "Slide_FootOut";
            string foot = footSide == 1 ? "Rfoot" : "Lfoot";
            string altFoot = footSide == 1 ? "Lfoot" : "Rfoot";
            int best = -1;
            int bestScore = int.MinValue;
            for (int i = 0; i < db.Clips.Count; i++)
            {
                var c = db.Clips[i];
                if (c.Tag != GaspClipTag.Slide)
                    continue;
                string n = c.Name;
                int score;
                if (phase == GaspSlideClipPhase.Into)
                {
                    if (n.IndexOf("_Into_", System.StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    score = n.IndexOf(styleToken, System.StringComparison.OrdinalIgnoreCase) >= 0 ? 10 : 0;
                    if (n.EndsWith(foot, System.StringComparison.OrdinalIgnoreCase)) score += 4;
                    else if (n.EndsWith(altFoot, System.StringComparison.OrdinalIgnoreCase)) score += 1;
                }
                else if (phase == GaspSlideClipPhase.Loop)
                {
                    if (n.IndexOf("_Loop", System.StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    score = n.IndexOf(styleToken, System.StringComparison.OrdinalIgnoreCase) >= 0 ? 10 : 0;
                }
                else
                {
                    if (n.IndexOf("_Out_", System.StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    score = n.IndexOf(styleToken, System.StringComparison.OrdinalIgnoreCase) >= 0 ? 10 : 0;
                    if (moving)
                    {
                        string moveWord = gait >= 3 ? "Run" : (gait == 2 ? "Run" : "Walk");
                        if (n.IndexOf("_Out_Moving_" + moveWord, System.StringComparison.OrdinalIgnoreCase) >= 0) score += 8;
                        else if (n.IndexOf("_Out_Moving_", System.StringComparison.OrdinalIgnoreCase) >= 0) score += 3;
                    }
                    else
                    {
                        string idleWord = crouching ? "Idle_Crouch" : "Idle_Stand";
                        if (n.IndexOf("_Out_" + idleWord, System.StringComparison.OrdinalIgnoreCase) >= 0) score += 8;
                        else if (n.IndexOf("_Out_Idle_", System.StringComparison.OrdinalIgnoreCase) >= 0) score += 2;
                    }
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    best = i;
                }
            }
            reason = best >= 0 ? db.Clips[best].Name : "none";
            return best;
        }
    }

    /// <summary>
    /// AimOffset / Lean / LookAt 的曲线权重与纯几何计算。
    /// 这些行为作为程序化叠加层作用在脊柱/头部骨骼上，由对应 GASP 曲线门控：
    /// disable_ao、disable_additive_leans、lookatpoi_head_weight。
    /// </summary>
    public static class GaspOverlayBehaviors
    {
        public static float AimOffsetScale(GaspClip clip, float time)
        {
            if (clip == null) return 1f;
            float disable = clip.HasCurve("disable_ao")
                ? clip.SampleCurve("disable_ao", time, 0f)
                : 0f;
            return 1f - Mathf.Saturate(disable);
        }

        public static float LeanScale(GaspClip clip, float time)
        {
            if (clip == null) return 1f;
            float disable = clip.HasCurve("disable_additive_leans")
                ? clip.SampleCurve("disable_additive_leans", time, 0f)
                : 0f;
            return 1f - Mathf.Saturate(disable);
        }

        public static float LookAtWeight(GaspClip clip, float time)
        {
            if (clip != null && clip.HasCurve("lookatpoi_head_weight"))
                return Mathf.Saturate(clip.SampleCurve("lookatpoi_head_weight", time, 1f));
            return 1f;
        }

        /// <summary>按角速度和速度计算奔跑倾斜角（度）；正负号由转向方向决定。</summary>
        public static float ComputeLeanDegrees(float yawRateRad, float planarSpeed, float referenceSpeed, float maxDegrees)
        {
            if (maxDegrees <= 0f || planarSpeed < 20f)
                return 0f;
            float speedScale = Mathf.Clamp(planarSpeed / Mathf.Max(1f, referenceSpeed), 0f, 1f);
            float turnScale = Mathf.Clamp(yawRateRad / 2.5f, -1f, 1f);
            return -turnScale * speedScale * maxDegrees;
        }

        /// <summary>
        /// 把目标点相对头部的位置转换到模型局部方向后，算出头部需要的水平/俯仰角（弧度，已限幅）。
        /// modelForward 只需水平方向；返回的 yaw 绕上轴、pitch 绕右轴。
        /// </summary>
        public static void ComputeLookAtAngles(Vector3 localDirection, Vector3 modelForward,
            float maxYawRad, float maxPitchRad, out float yaw, out float pitch)
        {
            yaw = 0f;
            pitch = 0f;
            Vector3 f = new Vector3(modelForward.X, 0f, modelForward.Z);
            if (f.LengthSquared < 1e-5f)
                f = Vector3.Forward;
            f.Normalize();
            Vector3 right = Vector3.Cross(Vector3.Up, f);
            if (right.LengthSquared < 1e-5f)
                right = Vector3.Right;
            right.Normalize();
            Vector3 horiz = new Vector3(localDirection.X, 0f, localDirection.Z);
            float horizLen = horiz.Length;
            yaw = Mathf.Atan2(Vector3.Dot(horiz, right), Vector3.Dot(horiz, f));
            pitch = Mathf.Atan2(localDirection.Y, Mathf.Max(horizLen, 0.001f));
            yaw = Mathf.Clamp(yaw, -maxYawRad, maxYawRad);
            pitch = Mathf.Clamp(pitch, -maxPitchRad, maxPitchRad);
        }
    }
}
