using System;
using System.Collections.Generic;
using System.IO;
using FlaxEngine;
using HundunWorld.GAS.Core;
using HundunWorld.GAS.Gasp;

namespace GaspHarness
{
    internal static class Program
    {
        private static bool SameTransform(Transform a, Transform b, float eps = 1e-2f)
        {
            var d = a.Translation - b.Translation;
            if ((float)Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z) > eps)
                return false;
            float qd = Math.Abs(Quaternion.Dot(Quaternion.Normalize(a.Orientation), Quaternion.Normalize(b.Orientation)));
            if (qd < 1f - 1e-4f)
                return false;
            return Math.Abs(a.Scale.X - b.Scale.X) + Math.Abs(a.Scale.Y - b.Scale.Y) + Math.Abs(a.Scale.Z - b.Scale.Z) <= eps;
        }

        private static bool IsFinite(Vector3 v)
            => !float.IsNaN(v.X) && !float.IsNaN(v.Y) && !float.IsNaN(v.Z)
               && !float.IsInfinity(v.X) && !float.IsInfinity(v.Y) && !float.IsInfinity(v.Z);
        private static int _pass;
        private static int _fail;

        /// <summary>两个矩阵逐元素最大差（离线断言用）。</summary>
        private static float MatrixDistance(Matrix a, Matrix b)
        {
            float best = 0f;
            for (int r = 0; r < 4; r++)
            {
                for (int c = 0; c < 4; c++)
                {
                    float d = Math.Abs(a[r, c] - b[r, c]);
                    if (d > best) best = d;
                }
            }
            return best;
        }

        /// <summary>与 GaspAnimator.RotateY 完全一致的绕 Y 旋转（模型↔世界换算用）。</summary>
        private static Vector3 RotY(Vector3 v, float radians)
        {
            float c = Mathf.Cos(radians);
            float s = Mathf.Sin(radians);
            return new Vector3(v.X * c + v.Z * s, v.Y, -v.X * s + v.Z * c);
        }

        /// <summary>左右镜像矩阵（局部 TRS 的 X 翻转对应的世界矩阵变换）：W' = S·W·S，S=diag(-1,1,1,1)。</summary>
        private static Matrix MirrorMatrixX(Matrix m)
        {
            var r = new Matrix();
            for (int row = 0; row < 4; row++)
            {
                for (int col = 0; col < 4; col++)
                {
                    float v = m[row, col];
                    if (row == 0) v = -v;
                    if (col == 0) v = -v;
                    r[row, col] = v;
                }
            }
            return r;
        }

        private static void Check(string name, bool ok, string detail = "")        {
            if (ok) _pass++;
            else _fail++;
            Console.WriteLine((ok ? "[PASS] " : "[FAIL] ") + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
        }

        private static int Main(string[] args)
        {
            string bin = args.Length > 0
                ? args[0]
                : Path.GetFullPath(Path.Combine("..", "..", "HundunWorld", "Content", "Gasp", "gasp_anims.bin"));
            Console.WriteLine("db=" + bin);
            var db = GaspAnimationDatabase.Load(bin);
            Check("db.loaded", db.IsLoaded, db.Error ?? "");
            if (!db.IsLoaded)
                return 1;

            var allNames = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < db.Clips.Count; i++)
            {
                foreach (var ch in db.Clips[i].Channels)
                {
                    if (seen.Add(ch.Name))
                        allNames.Add(ch.Name);
                }
            }
            Check("db.clips", db.Clips.Count >= 30, "clips=" + db.Clips.Count);
            // GASP UEFN 骨架 88 个控制里去掉武器/挂点/IK 辅助骨后约 78 根有效骨骼。
            Check("db.channels", allNames.Count >= 70, "channels=" + allNames.Count);
            Check("db.rate", Math.Abs(db.SampleRate - 30f) < 0.01f, "rate=" + db.SampleRate);

            // 6.0-contacts) GASP 接触/IK 开关曲线：脚部贴地 Plant/Unplant 权重的权威数据源。
            {
                int walk = FindClip(db, "M_Neutral_Walk_Loop_F");
                int run = FindClip(db, "M_Neutral_Run_Loop_F");
                int idle = FindClip(db, "M_Neutral_Stand_Idle_Loop");
                bool okShape = true;
                string detail = "";
                if (walk >= 0 && run >= 0 && idle >= 0)
                {
                    var wc = db.Clips[walk];
                    var rc = db.Clips[run];
                    var ic = db.Clips[idle];
                    float Mean(float[] a)
                    {
                        if (a == null || a.Length == 0) return -1f;
                        double s = 0; foreach (var v in a) s += v;
                        return (float)(s / a.Length);
                    }
                    float wL = Mean(wc.ContactL), wR = Mean(wc.ContactR);
                    float rL = Mean(rc.ContactL), rR = Mean(rc.ContactR);
                    float iL = Mean(ic.ContactL), iR = Mean(ic.ContactR);
                    okShape = wc.ContactL != null && wc.ContactR != null && wc.ContactL.Length == wc.FrameCount
                        && rc.ContactL != null && rc.ContactR != null && rc.ContactL.Length == rc.FrameCount
                        && ic.ContactL != null && ic.ContactR != null && ic.ContactL.Length == ic.FrameCount
                        && wL > 0.30f && wL < 0.65f && wR > 0.30f && wR < 0.65f
                        && rL > 0.06f && rL < 0.30f && rR > 0.06f && rR < 0.30f
                        && iL > 0.95f && iR > 0.95f; // 站立双脚常接触
                    detail = $"walkMean=({wL:F2},{wR:F2}) runMean=({rL:F2},{rR:F2}) idleMean=({iL:F2},{iR:F2})";
                }
                Check("db.contactCurves", okShape, detail);

                // 烘焙落脚时刻必须落在对应脚的接触区间内（contact >= 0.5）
                float worstContact = 1f;
                int totalPlants = 0;
                string worstClip = "-";
                for (int ci = 0; ci < db.Clips.Count; ci++)
                {
                    var c = db.Clips[ci];
                    if (c.BakedPlantTimes == null || c.BakedPlantSides == null) continue;
                    for (int i = 0; i < c.BakedPlantTimes.Length && i < c.BakedPlantSides.Length; i++)
                    {
                        int side = c.BakedPlantSides[i];
                        var curve = side == 0 ? c.ContactL : c.ContactR;
                        if (curve == null) continue;
                        totalPlants++;
                        float v = c.SampleScalar(curve, c.BakedPlantTimes[i], 1f);
                        if (v < worstContact) { worstContact = v; worstClip = c.Name; }
                    }
                }
                Check("db.contactMatchesPlants", totalPlants > 20 && worstContact >= 0.45f,
                    $"plants={totalPlants} worst={worstContact:F2} clip={worstClip}");

                int jump = FindClip(db, "GASP_JumpLoop");
                bool jumpOk = jump >= 0 && db.Clips[jump].DisableFootIkL != null && db.Clips[jump].DisablePelvis != null
                    && db.Clips[jump].DisableFootIkL.Length == db.Clips[jump].FrameCount;
                Check("db.ikDisableCurves", jumpOk, "GASP_JumpLoop DisableFootIk/Pelvis");
            }

            // 6.0-batch) 批量导入：全库按 Tag 覆盖参考工程各动作分组（Neutral 风格），不再只有手工白名单。
            {
                int ground = 0, air = 0, traversal = 0, crouch = 0, slide = 0, ragdoll = 0, aim = 0, interaction = 0, lookAt = 0, avoidance = 0, pose = 0;
                foreach (var c in db.Clips)
                {
                    switch (c.Tag)
                    {
                        case GaspClipTag.Ground: ground++; break;
                        case GaspClipTag.Air: air++; break;
                        case GaspClipTag.Traversal: traversal++; break;
                        case GaspClipTag.Crouch: crouch++; break;
                        case GaspClipTag.Slide: slide++; break;
                        case GaspClipTag.Ragdoll: ragdoll++; break;
                        case GaspClipTag.AimOffset: aim++; break;
                        case GaspClipTag.Interaction: interaction++; break;
                        case GaspClipTag.LookAt: lookAt++; break;
                        case GaspClipTag.Avoidance: avoidance++; break;
                        case GaspClipTag.Pose: pose++; break;
                    }
                }
                bool okTags = db.Clips.Count >= 900 && ground >= 450 && air >= 70 && traversal >= 40 && crouch >= 200
                    && slide >= 10 && ragdoll >= 25 && aim >= 40 && interaction >= 10 && lookAt >= 5 && avoidance >= 10 && pose >= 15;
                Check("db.batchClips", okTags,
                    $"clips={db.Clips.Count} Ground={ground} Air={air} Traversal={traversal} Crouch={crouch} Slide={slide} Ragdoll={ragdoll} "
                    + $"AimOffset={aim} Interaction={interaction} LookAt={lookAt} Avoidance={avoidance} Pose={pose}");
            }

            // 6.0-curves) GASPCRV1 全量标量曲线表：每条曲线都可按名访问，常用 GASP 曲线接入强类型字段。
            {
                int curveClips = 0, withPhase = 0, withWarp = 0, withLedge = 0, withSteerTime = 0, withTurnSteer = 0;
                bool keysLower = true;
                foreach (var c in db.Clips)
                {
                    if (c.Curves.Count > 0) curveClips++;
                    if (c.Phase != null) withPhase++;
                    if (c.EnableWarping != null) withWarp++;
                    if (c.DistanceFromLedge != null) withLedge++;
                    if (c.SteeringTargetTime != null) withSteerTime++;
                    if (c.EnableTurnInPlaceSteering != null) withTurnSteer++;
                    foreach (var key in c.Curves.Keys)
                        if (key != key.ToLowerInvariant()) keysLower = false;
                }
                bool okTrailer = curveClips >= 900 && keysLower && withPhase >= 300 && withWarp >= 600
                    && withLedge >= 20 && withSteerTime >= 20 && withTurnSteer >= 6;
                Check("db.curveTrailer", okTrailer,
                    $"curveClips={curveClips} phase={withPhase} warp={withWarp} ledge={withLedge} steerTime={withSteerTime} turnSteer={withTurnSteer} lower={keysLower}");

                int walk = FindClip(db, "M_Neutral_Walk_Loop_F");
                bool walkOk = false;
                string walkDetail = "missing";
                if (walk >= 0)
                {
                    var wc = db.Clips[walk];
                    if (wc.Phase != null && wc.Phase.Length == wc.FrameCount && wc.EnableWarping != null && wc.MoveDataSpeedCurve != null)
                    {
                        float pmin = wc.Phase[0], pmax = wc.Phase[0];
                        for (int i = 1; i < wc.Phase.Length; i++)
                        {
                            if (wc.Phase[i] < pmin) pmin = wc.Phase[i];
                            if (wc.Phase[i] > pmax) pmax = wc.Phase[i];
                        }
                        float direct = wc.SampleScalar(wc.Phase, wc.Length * 0.25f, -99f);
                        float byName = wc.SampleCurve("PHASE", wc.Length * 0.25f, -98f);
                        bool has = wc.HasCurve("phase") && wc.GetCurve("PHASE") == wc.Phase;
                        walkOk = (pmax - pmin) > 1.0f && has && Math.Abs(direct - byName) < 1e-5f;
                        walkDetail = $"phaseRange=[{pmin:F2},{pmax:F2}] direct={direct:F3} byName={byName:F3} has={has}";
                    }
                }
                Check("db.curvePhase", walkOk, walkDetail);

                int vault = FindClip(db, "M_Neutral_Traversal_Vault_1_0_stand_F_Lfoot");
                bool vaultOk = false;
                string vaultDetail = "missing";
                if (vault >= 0)
                {
                    var vc = db.Clips[vault];
                    if (vc.DistanceFromLedge != null && vc.DistanceFromLedge.Length > 0)
                    {
                        float dmin = vc.DistanceFromLedge[0], dmax = vc.DistanceFromLedge[0];
                        for (int i = 1; i < vc.DistanceFromLedge.Length; i++)
                        {
                            if (vc.DistanceFromLedge[i] < dmin) dmin = vc.DistanceFromLedge[i];
                            if (vc.DistanceFromLedge[i] > dmax) dmax = vc.DistanceFromLedge[i];
                        }
                        vaultOk = (dmax - dmin) > 100f;
                        vaultDetail = $"distanceFromLedge=[{dmin:F1},{dmax:F1}]";
                    }
                }
                Check("db.curveLedge", vaultOk, vaultDetail);

                int reface = FindClip(db, "M_Neutral_Crouch_Reface_Start_B_L_090");
                int turn = FindClip(db, "M_Neutral_Stand_Turn_090_L");
                bool steerOk = reface >= 0 && db.Clips[reface].SteeringTargetTime != null
                    && turn >= 0 && db.Clips[turn].EnableTurnInPlaceSteering != null;
                Check("db.curveSteering", steerOk,
                    $"reface={(reface >= 0 ? db.Clips[reface].SteeringTargetTime != null : false)} turn={(turn >= 0 ? db.Clips[turn].EnableTurnInPlaceSteering != null : false)}");

                // 6.0-warp) 曲线门控转向扭曲：enable_warping / disable_orientationwarping 必须影响权重。
                int walkGate = FindClip(db, "M_Neutral_Walk_Loop_F");
                int diamondGate = FindClip(db, "M_Neutral_Run_Diamond_FL_FR_Lfoot");
                float walkScale = walkGate >= 0 ? GaspPoseWarp.SteerWarpScale(db.Clips[walkGate], 0f) : -1f;
                float minScale = 2f, maxScale = -1f;
                if (diamondGate >= 0)
                {
                    var dc = db.Clips[diamondGate];
                    for (int f = 0; f < dc.FrameCount; f++)
                    {
                        float s = GaspPoseWarp.SteerWarpScale(dc, f / (float)dc.SampleRate);
                        if (s < minScale) minScale = s;
                        if (s > maxScale) maxScale = s;
                    }
                }
                Check("warp.curveGate", Mathf.Abs(walkScale - 1f) < 1e-4f && diamondGate >= 0 && minScale < 0.2f && maxScale > 0.8f,
                    $"walk={walkScale:F2} diamond=[{minScale:F2},{maxScale:F2}]");
            }


            // 真实 Ada 骨架（离线从 SkinnedModel .flax 解出）；缺失时退回合成骨架。
            string skelPath = args.Length > 1
                ? args[1]
                : Path.GetFullPath(Path.Combine("..", "_generated", "ada_skel.json"));
            GaspSkeleton skel = null;
            if (File.Exists(skelPath))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(skelPath));
                var arr = doc.RootElement.GetProperty("nodes");
                int n = arr.GetArrayLength();
                var names2 = new string[n];
                var parents2 = new int[n];
                var bind2 = new Transform[n];
                for (int i = 0; i < n; i++)
                {
                    var e = arr[i];
                    names2[i] = e.GetProperty("name").GetString();
                    parents2[i] = e.GetProperty("parent").GetInt32();
                    var t = e.GetProperty("translation");
                    var r = e.GetProperty("rotation");
                    var s = e.GetProperty("scale");
                    bind2[i] = new Transform(
                        new Vector3((float)t[0].GetDouble(), (float)t[1].GetDouble(), (float)t[2].GetDouble()),
                        new Quaternion((float)r[0].GetDouble(), (float)r[1].GetDouble(), (float)r[2].GetDouble(), (float)r[3].GetDouble()))
                    {
                        Scale = new Float3((float)s[0].GetDouble(), (float)s[1].GetDouble(), (float)s[2].GetDouble()),
                    };
                }
                skel = GaspSkeleton.Create(names2, parents2, bind2);
                Console.WriteLine("skeleton source=ada nodes=" + n);
            }
            else
            {
                var names = allNames.ToArray();
                var parents = new int[names.Length];
                var bind = new Transform[names.Length];
                int pelvis = Array.FindIndex(names, n => string.Equals(n, "pelvis", StringComparison.OrdinalIgnoreCase));
                if (pelvis < 0)
                {
                    Console.WriteLine("[FAIL] skeleton.pelvis missing");
                    return 1;
                }
                for (int i = 0; i < names.Length; i++)
                {
                    parents[i] = i == pelvis ? -1 : pelvis;
                    bind[i] = new Transform(Vector3.Zero);
                }
                bind[pelvis] = new Transform(new Vector3(0, 90, 0));
                SetBind(names, bind, "foot_l", new Vector3(-12, -90, 0));
                SetBind(names, bind, "foot_r", new Vector3(12, -90, 0));
                SetBind(names, bind, "head", new Vector3(0, 60, 0));
                SetBind(names, bind, "hand_l", new Vector3(-25, 40, 0));
                SetBind(names, bind, "hand_r", new Vector3(25, 40, 0));
                skel = GaspSkeleton.Create(names, parents, bind);
                Console.WriteLine("skeleton source=synthetic nodes=" + names.Length);
            }
            Check("skeleton.create", skel != null && skel.Pelvis >= 0 && skel.FootL >= 0 && skel.FootR >= 0);
                        {
                var missing = new System.Collections.Generic.List<string>();
                foreach (var n in allNames)
                {
                    if (skel.Find(n) < 0) missing.Add(n);
                }
                Console.WriteLine("  unmatched channels: " + string.Join(",", missing));
            }


            var mdb = new GaspMotionDatabase();
            bool built = mdb.Build(db, skel);
            Check("motiondb.build", built, mdb.Error ?? "");
            Check("motiondb.poses", mdb.Poses.Count > 500, "poses=" + mdb.Poses.Count + " ms=" + mdb.BuildMilliseconds.ToString("F1"));
            Check("motiondb.kdLazy", !mdb.IsKdTreeBuilt, "kdTreeBuiltBeforeFirstQuery=" + mdb.IsKdTreeBuilt);
            if (!built)
                return 1;

            bool finite = true;
            foreach (var p in mdb.Poses)
            {
                for (int i = 0; i < GaspFeatureSchema.Dimension; i++)
                {
                    if (float.IsNaN(p.Features[i]) || float.IsInfinity(p.Features[i]))
                    {
                        finite = false;
                        break;
                    }
                }
                if (!finite) break;
            }
            Check("motiondb.finite", finite);

            // 6.0-air) Air Jump/Fall/Land 多剪辑匹配：按步态/前后/轻重/左右脚打分选库。
            {
                var fwd = new Vector3(0f, 0f, 1f);
                var heavyCtx = new GaspAirContext
                {
                    PlanarVelocity = fwd * mdb.RunSpeed,
                    Forward = fwd,
                    WalkSpeed = mdb.WalkSpeed,
                    RunSpeed = mdb.RunSpeed,
                    SprintSpeed = mdb.SprintSpeed,
                    FootSide = 0,
                    Heavy = true,
                };
                int heavy = GaspAirSelector.Select(db, heavyCtx, GaspAirClipKind.Land, out _);
                var lightCtx = heavyCtx;
                lightCtx.PlanarVelocity = Vector3.Zero;
                lightCtx.FootSide = 1;
                lightCtx.Heavy = false;
                int light = GaspAirSelector.Select(db, lightCtx, GaspAirClipKind.Land, out _);
                var takeoffCtx = heavyCtx;
                takeoffCtx.PlanarVelocity = fwd * mdb.WalkSpeed;
                takeoffCtx.Heavy = false;
                int takeoff = GaspAirSelector.Select(db, takeoffCtx, GaspAirClipKind.Takeoff, out _);
                int fall = GaspAirSelector.SelectFall(db, out _);
                string heavyName = heavy >= 0 ? db.Clips[heavy].Name : "none";
                string lightName = light >= 0 ? db.Clips[light].Name : "none";
                string takeoffName = takeoff >= 0 ? db.Clips[takeoff].Name : "none";
                string fallName = fall >= 0 ? db.Clips[fall].Name : "none";
                bool ok = heavy >= 0 && db.Clips[heavy].Tag == GaspClipTag.Air &&
                          heavyName.Contains("Land_Run_Heavy") &&
                          light >= 0 && db.Clips[light].Tag == GaspClipTag.Air &&
                          lightName.Contains("Land_Stand_Light") &&
                          takeoff >= 0 && db.Clips[takeoff].Tag == GaspClipTag.Air &&
                          takeoffName.Contains("Start_Walk") &&
                          fall >= 0 && fallName == "GASP_FallLoop";
                Check("air.multiClip", ok, $"heavy={heavyName} light={lightName} takeoff={takeoffName} fall={fallName}");
            }

            // 6.0-air-gap) 起跳空隙匹配（v39）：两段高墙间空隙跳越应选 Jump_F_Start_Across；跳崖选 Cliff；
            //               普通起跳不误选；空隙分类纯函数覆盖 Across / Cliff / 窄缝噪声。
            {
                var fwd = new Vector3(0f, 0f, 1f);
                var gapCtx = new GaspAirContext
                {
                    PlanarVelocity = fwd * mdb.RunSpeed,
                    Forward = fwd,
                    WalkSpeed = mdb.WalkSpeed,
                    RunSpeed = mdb.RunSpeed,
                    SprintSpeed = mdb.SprintSpeed,
                    FootSide = 0,
                    Heavy = false,
                };
                gapCtx.GapKind = (byte)GaspJumpGapKind.Across;
                int acrossL = GaspAirSelector.Select(db, gapCtx, GaspAirClipKind.Takeoff, out _);
                gapCtx.FootSide = 1;
                int acrossR = GaspAirSelector.Select(db, gapCtx, GaspAirClipKind.Takeoff, out _);
                gapCtx.FootSide = 0;
                gapCtx.GapKind = (byte)GaspJumpGapKind.Cliff;
                int cliff = GaspAirSelector.Select(db, gapCtx, GaspAirClipKind.Takeoff, out _);
                gapCtx.GapKind = 0;
                int plain = GaspAirSelector.Select(db, gapCtx, GaspAirClipKind.Takeoff, out _);
                string nAcrossL = acrossL >= 0 ? db.Clips[acrossL].Name : "none";
                string nAcrossR = acrossR >= 0 ? db.Clips[acrossR].Name : "none";
                string nCliff = cliff >= 0 ? db.Clips[cliff].Name : "none";
                string nPlain = plain >= 0 ? db.Clips[plain].Name : "none";
                Check("air.gapSelect",
                    acrossL >= 0 && nAcrossL.Contains("Start_Across_Lfoot") &&
                    acrossR >= 0 && nAcrossR.Contains("Start_Across_Rfoot") &&
                    cliff >= 0 && nCliff.Contains("Start_Cliff") &&
                    plain >= 0 && !nPlain.Contains("Across") && !nPlain.Contains("Cliff") && nPlain.Contains("Start_Run"),
                    $"acrossL={nAcrossL} acrossR={nAcrossR} cliff={nCliff} plain={nPlain}");

                int count = GaspJumpGap.SampleCount;
                bool[] flat = new bool[count];
                for (int i = 0; i < count; i++) flat[i] = true;
                var kFlat = GaspJumpGap.Classify(flat);
                bool[] acrossSamples = (bool[])flat.Clone();
                bool[] cliffSamples = (bool[])flat.Clone();
                for (int i = 0; i < count; i++)
                {
                    float d = GaspJumpGap.StartDistance + i * GaspJumpGap.Step;
                    if (d >= 40f && d <= 160f) acrossSamples[i] = false;
                    if (d >= 60f) cliffSamples[i] = false;
                }
                var kAcross = GaspJumpGap.Classify(acrossSamples);
                var kCliff = GaspJumpGap.Classify(cliffSamples);
                bool[] narrowSamples = (bool[])flat.Clone();
                narrowSamples[2] = false; // 仅 20cm 单点缺口（台阶缝）应忽略
                var kNarrow = GaspJumpGap.Classify(narrowSamples);
                Check("air.gapClassify",
                    kFlat == GaspJumpGapKind.None && kAcross == GaspJumpGapKind.Across &&
                    kCliff == GaspJumpGapKind.Cliff && kNarrow == GaspJumpGapKind.None,
                    $"flat={kFlat} across={kAcross} cliff={kCliff} narrow={kNarrow} samples={count}");
            }

            // 6.0-slide) Slide 进入/循环/退出多剪辑选择。
            {
                int into = GaspSlideSelector.Select(db, GaspSlideStyle.FootOut, GaspSlideClipPhase.Into, 0, false, false, 0, out _);
                int loop = GaspSlideSelector.Select(db, GaspSlideStyle.FootOut, GaspSlideClipPhase.Loop, 0, false, false, 0, out _);
                int outRun = GaspSlideSelector.Select(db, GaspSlideStyle.FootOut, GaspSlideClipPhase.Out, 0, true, false, 3, out _);
                int outIdle = GaspSlideSelector.Select(db, GaspSlideStyle.FootOut, GaspSlideClipPhase.Out, 0, false, false, 0, out _);
                string nInto = into >= 0 ? db.Clips[into].Name : "none";
                string nLoop = loop >= 0 ? db.Clips[loop].Name : "none";
                string nOutRun = outRun >= 0 ? db.Clips[outRun].Name : "none";
                string nOutIdle = outIdle >= 0 ? db.Clips[outIdle].Name : "none";
                bool ok = into >= 0 && db.Clips[into].Tag == GaspClipTag.Slide && nInto.Contains("Slide_FootOut_Into") &&
                          loop >= 0 && nLoop.Contains("Slide_FootOut_Loop") &&
                          outRun >= 0 && nOutRun.Contains("Out_Moving_Run") &&
                          outIdle >= 0 && nOutIdle.Contains("Out_Idle_Stand");
                Check("slide.clipSelect", ok, $"into={nInto} loop={nLoop} outRun={nOutRun} outIdle={nOutIdle}");
            }

            // 6.0-overlay) AimOffset / Lean / LookAt 纯行为计算与曲线门控。
            {
                float lean0 = GaspOverlayBehaviors.ComputeLeanDegrees(0f, 300f, 400f, 10f);
                float leanLeft = GaspOverlayBehaviors.ComputeLeanDegrees(2f, 400f, 400f, 10f);
                float leanRight = GaspOverlayBehaviors.ComputeLeanDegrees(-2f, 400f, 400f, 10f);
                GaspOverlayBehaviors.ComputeLookAtAngles(new Vector3(0f, 0f, 10f), Vector3.Forward, 1f, 0.5f, out float yawF, out float pitchF);
                GaspOverlayBehaviors.ComputeLookAtAngles(new Vector3(100f, 100f, 1f), Vector3.Forward, 1f, 0.5f, out float yawLim, out float pitchLim);
                int walkGate2 = FindClip(db, "M_Neutral_Walk_Loop_F");
                float aimScale = walkGate2 >= 0 ? GaspOverlayBehaviors.AimOffsetScale(db.Clips[walkGate2], 0f) : -1f;
                float leanScale = walkGate2 >= 0 ? GaspOverlayBehaviors.LeanScale(db.Clips[walkGate2], 0f) : -1f;
                bool ok = Mathf.Abs(lean0) < 1e-4f && leanLeft < 0f && leanRight > 0f &&
                          Mathf.Abs(leanLeft) <= 10.001f && Mathf.Abs(leanRight) <= 10.001f &&
                          Mathf.Abs(yawF) < 1e-3f && Mathf.Abs(pitchF) < 1e-3f &&
                          Mathf.Abs(yawLim) <= 1.0001f && Mathf.Abs(pitchLim) <= 0.5001f &&
                          Mathf.Abs(aimScale - 1f) < 1e-4f && Mathf.Abs(leanScale - 1f) < 1e-4f;
                Check("overlay.math", ok, $"lean=[{leanLeft:F1},{leanRight:F1}] yawLim={yawLim:F2} pitchLim={pitchLim:F2} aim={aimScale:F2} leanCurve={leanScale:F2}");
            }

            // 6.0-crouch) Crouch 独立特征库：只含 Crouch 剪辑，可用于蹲伏 MM，KD 保持延迟构建。
            GaspMotionDatabase harnessCrouchDb = null;
            {
                var crouchDb = new GaspMotionDatabase();
                bool crouchBuilt = crouchDb.Build(db, skel, GaspClipTag.Crouch);
                harnessCrouchDb = crouchDb;
                Check("crouchdb.build", crouchBuilt && crouchDb.ModeTag == GaspClipTag.Crouch &&
                    crouchDb.Poses.Count > 2000 && crouchDb.WalkSpeed > 20f && !crouchDb.IsKdTreeBuilt,
                    $"built={crouchBuilt} poses={crouchDb.Poses.Count} walk={crouchDb.WalkSpeed:F0} ms={crouchDb.BuildMilliseconds:F0}");
            }

            // 5.0-retarget-p) 源→目标世界轴系必须由绑定骨架自动推导，而不是写死角度：
            //   最近实机身体的模型朝向（X 朝前）与离线 ada_skel（-Z 朝前）相差 90° 偏航，
            //   写死 Rx(-90) 会把四肢拧到错误平面（实机呈"奇形怪状"）。这里把目标骨架整体绕 Y 转 90°，
            //   断言自动推导的 SourceAxisFix 随之旋转、且重定向后的站立姿态等价于旋转前（误差 < 1cm）。
            {
                var bindQ = new Quaternion[skel.Count];
                var bindP = new Vector3[skel.Count];
                for (int i = 0; i < skel.Count; i++)
                {
                    int p = skel.Parents[i];
                    var lq = Quaternion.Normalize(skel.Bind[i].Orientation);
                    if (p < 0 || p >= skel.Count || p == i)
                    {
                        bindQ[i] = lq;
                        bindP[i] = skel.Bind[i].Translation;
                    }
                    else
                    {
                        bindQ[i] = Quaternion.Normalize(Quaternion.Multiply(bindQ[p], lq));
                        bindP[i] = bindP[p] + Vector3.Transform(skel.Bind[i].Translation, bindQ[p]);
                    }
                }
                var G = Quaternion.RotationY(Mathf.PiOverTwo);
                var rq = new Quaternion[skel.Count];
                var rp = new Vector3[skel.Count];
                for (int i = 0; i < skel.Count; i++)
                {
                    rq[i] = Quaternion.Normalize(Quaternion.Multiply(G, bindQ[i]));
                    rp[i] = Vector3.Transform(bindP[i], G);
                }
                var bindRot2 = new Transform[skel.Count];
                for (int i = 0; i < skel.Count; i++)
                {
                    int p = skel.Parents[i];
                    if (p < 0 || p >= skel.Count || p == i)
                    {
                        bindRot2[i] = new Transform(rp[i], rq[i]);
                    }
                    else
                    {
                        var invParent = Quaternion.Invert(rq[p]);
                        var localQ = Quaternion.Normalize(Quaternion.Multiply(invParent, rq[i]));
                        var localT = Vector3.Transform(rp[i] - rp[p], invParent);
                        bindRot2[i] = new Transform(localT, localQ);
                    }
                }
                var skelRot = GaspSkeleton.Create(skel.Names, skel.Parents, bindRot2);
                var dbRot = GaspAnimationDatabase.Load(bin);
                var mdbRot = new GaspMotionDatabase();
                bool builtRot = mdbRot.Build(dbRot, skelRot);
                var expectAxis = Quaternion.Normalize(Quaternion.Multiply(G, db.SourceAxisFix));
                float axisDot = builtRot ? Mathf.Abs(Quaternion.Dot(Quaternion.Normalize(dbRot.SourceAxisFix), expectAxis)) : 0f;
                Check("retarget.sourceAxisDerivedFromBind", builtRot && axisDot > 0.99f,
                    $"axis=({dbRot.SourceAxisFix.X:F3},{dbRot.SourceAxisFix.Y:F3},{dbRot.SourceAxisFix.Z:F3},{dbRot.SourceAxisFix.W:F3}) dot={axisDot:F4}");

                int idle = FindClip(db, "M_Neutral_Stand_Idle_Loop");
                if (builtRot && idle >= 0)
                {
                    var p1 = new GaspPoseBuffer(skel.Count);
                    var p2 = new GaspPoseBuffer(skel.Count);
                    var c = db.Clips[idle];
                    var c2 = dbRot.Clips[idle];
                    GaspPoseUtil.SampleClip(c, 0f, skel, p1, new float[Math.Max(db.MaxStride, 1)]);
                    GaspPoseUtil.SampleClip(c2, 0f, skelRot, p2, new float[Math.Max(dbRot.MaxStride, 1)]);
                    var l1 = new Matrix[skel.Count]; var w1 = new Matrix[skel.Count];
                    var l2 = new Matrix[skel.Count]; var w2 = new Matrix[skel.Count];
                    GaspPoseUtil.ComposeComponent(p1, skel, l1, w1, true);
                    GaspPoseUtil.ComposeComponent(p2, skelRot, l2, w2, true);
                    float worst = 0f;
                    string worstBone = "-";
                    foreach (var bn in new[] { "pelvis", "head", "hand_l", "foot_l", "foot_r" })
                    {
                        int i1 = skel.Find(bn);
                        int i2 = skelRot.Find(bn);
                        if (i1 < 0 || i2 < 0) continue;
                        var e1 = Vector3.Transform(w1[i1].TranslationVector, G);
                        var e2 = w2[i2].TranslationVector;
                        float d = (e1 - e2).Length;
                        if (d > worst) { worst = d; worstBone = bn; }
                    }
                    Check("retarget.invariantUnderTargetYaw", worst < 1.5f, $"worst={worst:F2}cm bone={worstBone}");
                }
            }

            // 5.0-retarget) 姿态重定向：GASP 能挂到真实角色骨架的前提。
            //   平移取目标骨架绑定值（骨长恒定），只有骨盆的升降按源骨架朝向折算后保留。
            {
                int walk = FindClip(db, "M_Neutral_Walk_Loop_F");
                int land = FindClip(db, "GASP_Land_Heavy");
                int mantle = FindClip(db, "GASP_Mantle_2m_LH");
                var pose = new GaspPoseBuffer(skel.Count);
                var scratch = new float[Math.Max(db.MaxStride, 1)];

                // (a) 重定向后除骨盆/根骨外，每根骨局部平移 == 绑定平移（不会再被源骨长拉开）
                int mismatch = 0;
                float worst = 0f;
                string worstBone = "-";
                if (walk >= 0)
                {
                    var c = db.Clips[walk];
                    GaspPoseUtil.SampleClip(c, c.Length * 0.5f, skel, pose, scratch);
                    for (int n = 0; n < skel.Count; n++)
                    {
                        if (!pose.Covered[n] || n == skel.Pelvis || n == skel.Root)
                            continue;
                        var d = pose.Local[n].Translation - skel.Bind[n].Translation;
                        float len = (float)Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
                        if (len > 1e-3f)
                        {
                            mismatch++;
                            if (len > worst) { worst = len; worstBone = skel.Names[n]; }
                        }
                    }
                }
                Check("retarget.boneLengthKept", walk >= 0 && mismatch == 0,
                    $"mismatch={mismatch} worst={worst:F2}cm bone={worstBone}");

                // (b) 对照：Raw 模式必须重现"源骨长"（这正是把身体撕成尖刺的原因）
                float rawWorst = 0f;
                if (walk >= 0)
                {
                    var c = db.Clips[walk];
                    GaspPoseUtil.SampleClip(c, c.Length * 0.5f, skel, pose, scratch, GaspRetargetMode.Raw, 1f);
                    for (int n = 0; n < skel.Count; n++)
                    {
                        if (!pose.Covered[n] || n == skel.Pelvis || n == skel.Root)
                            continue;
                        var d = pose.Local[n].Translation - skel.Bind[n].Translation;
                        float len = (float)Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
                        if (len > rawWorst)
                            rawWorst = len;
                    }
                }
                Check("retarget.rawKeepsSourceBoneLength", rawWorst > 5f, $"worst={rawWorst:F2}cm");

                // (d) 四元数乘法次序必须与矩阵合成一致（重定向公式 q = q_bind · (q_ref⁻¹ · q_clip) 依赖它）
                {
                    var qa = Quaternion.RotationAxis(Vector3.Up, 30f * Mathf.DegreesToRadians);
                    var qb = Quaternion.RotationAxis(Vector3.Right, 40f * Mathf.DegreesToRadians);
                    var qab = Quaternion.Multiply(qa, qb);
                    var mq = Matrix.Transformation(Vector3.One, qab, Vector3.Zero);
                    var ma = Matrix.Transformation(Vector3.One, qa, Vector3.Zero);
                    var mb = Matrix.Transformation(Vector3.One, qb, Vector3.Zero);
                    var mMul = ma * mb;
                    var mRev = mb * ma;
                    float dMul = MatrixDistance(mq, mMul);
                    float dRev = MatrixDistance(mq, mRev);
                    Check("retarget.quatMulOrder", dMul < 1e-4f || dRev < 1e-4f,
                        $"mul(A,B) ⇔ {(dMul <= dRev ? "A*B" : "B*A")}（A*B差={dMul:F4} B*A差={dRev:F4}）");
                }

                // (e) 重定向必须是恒等变换：当源参考朝向 == 目标绑定朝向（同一具骨架）时，
                //     重定向后的局部旋转必须**还原成剪辑里的旋转本身**。次序写反会得到
                //     bind·clip·ref⁻¹，关节位置大致还对、每根骨的朝向被拧偏成麻花。
                if (skel.Head >= 0)
                {
                    var qTest = Quaternion.RotationAxis(Vector3.Up, 35f * Mathf.DegreesToRadians);
                    var idClip = new GaspClip
                    {
                        Name = "harness_identity",
                        Length = 1f,
                        Fps = 30f,
                        SampleRate = 30,
                        FrameCount = 1,
                        Stride = 4,
                        Data = new[] { qTest.X, qTest.Y, qTest.Z, qTest.W },
                        Channels = new[]
                        {
                            new GaspChannel
                            {
                                Name = skel.Names[skel.Head],
                                Flags = GaspClip.FlagRotation,
                                NodeIndex = skel.Head,
                                Offset = 0,
                                RefRotation = skel.Bind[skel.Head].Orientation,
                                HasRefRotation = true,
                            },
                        },
                    };
                    var idPose = new GaspPoseBuffer(skel.Count);
                    GaspPoseUtil.SampleClip(idClip, 0f, skel, idPose, new float[4]);
                    float idDot = Mathf.Abs(Quaternion.Dot(Quaternion.Normalize(idPose.Local[skel.Head].Orientation),
                        Quaternion.Normalize(qTest)));
                    Check("retarget.identityWhenSameBind", idDot > 0.9999f, $"dot={idDot:F5}");
                }

                float PelvisLocalY(int ci, float t, GaspPoseBuffer p, float[] sc, out bool ok)
                {
                    ok = false;
                    if (ci < 0) return 0f;
                    var c = db.Clips[ci];
                    GaspPoseUtil.SampleClip(c, t, skel, p, sc);
                    ok = p.Covered[skel.Pelvis];
                    // 竖直量按骨架自身在骨盆父空间里的"上"方向投影：Ada 骨架根链是单位阵（即 Y 分量），
                    // bodyShape 系骨架根节点带朝向变换，竖直量并不落在局部 Y 上。
                    return Vector3.Dot(p.Local[skel.Pelvis].Translation, skel.PelvisLocalUp);
                }

                // (c) 骨盆升降符号/量级：落地下蹲必须"下沉"，2m 翻越必须"抬升"
                float landTop = 0f, landLow = 0f;
                if (land >= 0)
                {
                    var c = db.Clips[land];
                    landTop = PelvisLocalY(land, 0f, pose, scratch, out _);
                    landLow = landTop;
                    for (int f = 0; f < c.FrameCount; f++)
                    {
                        float y = PelvisLocalY(land, f / (float)c.SampleRate, pose, scratch, out _);
                        landLow = Math.Min(landLow, y);
                    }
                }
                // GASP Land_Heavy 相对根骨下沉约 22.5cm（根位移已剥离；旧 ALS 素材声称 >30cm）。
                Check("retarget.pelvisLandDip", land >= 0 && landTop - landLow > 15f,
                    $"dip={landTop - landLow:F1}cm (start={landTop:F1} low={landLow:F1})");

                float mantleStart = 0f, mantlePeak = 0f, mantleLow = 0f;
                if (mantle >= 0)
                {
                    var c = db.Clips[mantle];
                    mantleStart = PelvisLocalY(mantle, 0f, pose, scratch, out _);
                    mantlePeak = mantleStart;
                    mantleLow = mantleStart;
                    for (int f = 0; f < c.FrameCount; f++)
                    {
                        float y = PelvisLocalY(mantle, f / (float)c.SampleRate, pose, scratch, out _);
                        mantlePeak = Math.Max(mantlePeak, y);
                        mantleLow = Math.Min(mantleLow, y);
                    }
                }
                // 翻越：总抬升由根骨承担（剪辑自带 root motion，位移权威在 ECS 已被剥离），
                // 骨盆相对根骨的起伏是"收腿/悬垂/引体"那部分；GASP Climb_2.5 实测约 67cm。
                Check("retarget.pelvisMantleExcursion", mantle >= 0 && mantlePeak - mantleLow > 45f,
                    $"excursion={mantlePeak - mantleLow:F1}cm (start={mantleStart:F1} low={mantleLow:F1} peak={mantlePeak:F1})");
            }

            // 5.0a) 脚轨迹诊断（临时）：打印脚高/水平速度，给落脚阈值找依据。
            {
                foreach (var nm in new[] { "M_Neutral_Walk_Loop_F", "M_Neutral_Run_Loop_F", "M_Neutral_Stand_Idle_Loop" })
                {
                    int ci = FindClip(db, nm);
                    if (ci < 0) continue;
                    var c = db.Clips[ci];
                    int n = c.FrameCount;
                    var pp = new GaspPoseBuffer(skel.Count);
                    var sc = new float[Math.Max(db.MaxStride, 1)];
                    var lc = new Matrix[skel.Count];
                    var wc2 = new Matrix[skel.Count];
                    var ys = new float[n]; var yr = new float[n]; var sp = new float[n]; var spr = new float[n];
                    for (int f = 0; f < n; f++)
                    {
                        float t = f / (float)c.SampleRate;
                        GaspPoseUtil.SampleClip(c, t, skel, pp, sc);
                        GaspPoseUtil.ComposeComponent(pp, skel, lc, wc2, true);
                        ys[f] = wc2[skel.FootL].TranslationVector.Y;
                        yr[f] = wc2[skel.FootR].TranslationVector.Y;
                    }
                    for (int f = 0; f < n; f++)
                    {
                        int pv = (f - 1 + n) % n, nx = (f + 1) % n;
                        float dx = wc2[skel.FootL].TranslationVector.X; // placeholder overwritten below
                        GaspPoseUtil.SampleClip(c, pv / (float)c.SampleRate, skel, pp, sc);
                        GaspPoseUtil.ComposeComponent(pp, skel, lc, wc2, true);
                        var a = wc2[skel.FootL].TranslationVector;
                        var ar = wc2[skel.FootR].TranslationVector;
                        GaspPoseUtil.SampleClip(c, nx / (float)c.SampleRate, skel, pp, sc);
                        GaspPoseUtil.ComposeComponent(pp, skel, lc, wc2, true);
                        var b = wc2[skel.FootL].TranslationVector;
                        var br = wc2[skel.FootR].TranslationVector;
                        sp[f] = (float)Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z)) * c.SampleRate * 0.5f;
                        spr[f] = (float)Math.Sqrt((br.X - ar.X) * (br.X - ar.X) + (br.Z - ar.Z) * (br.Z - ar.Z)) * c.SampleRate * 0.5f;
                    }
                    var line = new System.Text.StringBuilder();
                    for (int f = 0; f < n; f += Math.Max(1, n / 8))
                        line.Append($"f{f}:L{ys[f]:F0}/{sp[f]:F0} R{yr[f]:F0}/{spr[f]:F0} | ");
                    // 局部旋转差异：确认腿部通道是否真的在动（排除"位置恒定是数据本身"）。
                    GaspPoseUtil.SampleClip(c, 0f, skel, pp, sc);
                    var qa = pp.Local[skel.ThighL].Orientation;
                    GaspPoseUtil.SampleClip(c, c.Length * 0.5f, skel, pp, sc);
                    var qb = pp.Local[skel.ThighL].Orientation;
                    float thighDeg = 2f * (float)Math.Acos(Mathf.Clamp(Mathf.Abs(Quaternion.Dot(Quaternion.Normalize(qa), Quaternion.Normalize(qb))), -1f, 1f)) * Mathf.RadiansToDegrees;
                    GaspPoseUtil.SampleClip(c, 0f, skel, pp, sc);
                    GaspPoseUtil.ComposeComponent(pp, skel, lc, wc2, true);
                    var ank0 = wc2[skel.FootL].TranslationVector;
                    var knee0 = wc2[skel.CalfL].TranslationVector;
                    GaspPoseUtil.SampleClip(c, c.Length * 0.5f, skel, pp, sc);
                    GaspPoseUtil.ComposeComponent(pp, skel, lc, wc2, true);
                    var ankH = wc2[skel.FootL].TranslationVector;
                    var kneeH = wc2[skel.CalfL].TranslationVector;
                    Console.WriteLine($"  FOOT {nm} thighLocalDelta={thighDeg:F1}deg ank0=({ank0.X:F1},{ank0.Y:F1},{ank0.Z:F1}) ankh=({ankH.X:F1},{ankH.Y:F1},{ankH.Z:F1}) knee0=({knee0.X:F1},{knee0.Y:F1},{knee0.Z:F1}) kneeh=({kneeH.X:F1},{kneeH.Y:F1},{kneeH.Z:F1})");
                    Console.WriteLine($"  FOOT {nm} len={c.Length:F2} n={n} " + line);
                    if (nm == "M_Neutral_Stand_Idle_Loop")
                    {
                        // 站立相位脚踝必须贴在绑定接地高度附近：重定向参考/坐标轴正确时约 7cm，
                        // 旧的全库均值参考会把脚踝抬到 ~13.6cm（+6.4cm 浮空）。
                        var bindPose = new GaspPoseBuffer(skel.Count);
                        bindPose.ResetFromBind(skel);
                        GaspPoseUtil.ComposeComponent(bindPose, skel, lc, wc2, true);
                        float bindAnkleY = wc2[skel.FootL].TranslationVector.Y;
                        float worstIdle = 0f, minL = float.MaxValue, maxL = float.MinValue, minR = float.MaxValue, maxR = float.MinValue;
                        for (int f = 0; f < n; f++)
                        {
                            float dev = Math.Max(Math.Abs(ys[f] - bindAnkleY), Math.Abs(yr[f] - bindAnkleY));
                            if (dev > worstIdle) worstIdle = dev;
                            if (ys[f] < minL) minL = ys[f];
                            if (ys[f] > maxL) maxL = ys[f];
                            if (yr[f] < minR) minR = yr[f];
                            if (yr[f] > maxR) maxR = yr[f];
                        }
                        Check("retarget.idleFeetGrounded", worstIdle < 3f,
                            $"bindAnkleY={bindAnkleY:F2} worstDev={worstIdle:F2}cm idleL=[{minL:F1},{maxL:F1}] idleR=[{minR:F1},{maxR:F1}]");
                    }
                }
            }

            // 5.0b) 落脚检测（Foley 数据源）：Walk/Run 每周期左右各一次且交替；待机 0 次。
            {
                int wi = FindClip(db, "M_Neutral_Walk_Loop_F");
                int ri = FindClip(db, "M_Neutral_Run_Loop_F");
                int ii = FindClip(db, "M_Neutral_Stand_Idle_Loop");
                if (wi >= 0)
                {
                    var wt = mdb.ClipPlantTimes[wi];
                    var ws = mdb.ClipPlantSides[wi];
                    bool alt = true;
                    for (int i = 1; i < ws.Length; i++)
                        if (ws[i] == ws[i - 1]) alt = false;
                    Check("foot.walkCount", wt.Length >= 2,
                        $"n={wt.Length} t=[{string.Join(",", wt)}] sides=[{string.Join(",", ws)}]");
                    Check("foot.walkAlternates", ws.Length >= 2 && alt, $"sides=[{string.Join(",", ws)}]");
                    if (wt.Length >= 2)
                    {
                        // 循环剪辑可能含多个步态周期（GASP Walk 4s 含 4 个周期）：相邻落脚间隔要明显
                        // 大于一帧抖动、且不超过半个长（防止漏检/丢步）。
                        float gap = wt[1] - wt[0];
                        Check("foot.walkGap", gap > 0.15f && gap < db.Clips[wi].Length * 0.5f + 0.05f,
                            $"gap={gap:F2} len={db.Clips[wi].Length:F2}");
                    }
                }
                if (ri >= 0)
                {
                    var rt = mdb.ClipPlantTimes[ri];
                    var rs = mdb.ClipPlantSides[ri];
                    bool ralt = true;
                    for (int i = 1; i < rs.Length; i++)
                        if (rs[i] == rs[i - 1]) ralt = false;
                    Check("foot.runCount", rt.Length >= 2, $"n={rt.Length} t=[{string.Join(",", rt)}]");
                    Check("foot.runAlternates", rs.Length >= 2 && ralt, $"sides=[{string.Join(",", rs)}]");
                }
                Check("foot.idleNone", ii < 0 || mdb.ClipPlantTimes[ii].Length == 0,
                    ii >= 0 ? $"n={mdb.ClipPlantTimes[ii].Length}" : "no idle clip");
            }

            // 5.0c) 脚步时间线（Foley 消费端）：(from,to] 跨点、边界、循环回绕、倒走不循环。
            {
                var times = new float[] { 0.1f, 0.6f };
                var hits = new List<int>();

                int n1 = GaspFootstepTimeline.Collect(times, 0f, 0.5f, false, 1f, hits);
                Check("foot.timelineForward", n1 == 1 && hits.Count == 1 && hits[0] == 0,
                    $"n={n1} hits=[{string.Join(",", hits)}]");

                int n2 = GaspFootstepTimeline.Collect(times, 0.1f, 0.6f, false, 1f, hits);
                Check("foot.timelineExclusiveFrom", n2 == 1 && hits.Count == 1 && hits[0] == 1,
                    $"n={n2} hits=[{string.Join(",", hits)}]");

                int n3 = GaspFootstepTimeline.Collect(times, 0f, 1f, false, 1f, hits);
                Check("foot.timelineBothInBigStep", n3 == 2 && hits.Count == 2 && hits[0] == 0 && hits[1] == 1,
                    $"n={n3} hits=[{string.Join(",", hits)}]");

                int n4 = GaspFootstepTimeline.Collect(times, 0.3f, 0.3f, false, 1f, hits);
                Check("foot.timelineEmpty", n4 == 0 && hits.Count == 0, $"n={n4}");

                // 循环回绕：从 0.5 走到 0.2 跨过 0 点，先命中 0.6 再命中 0.1。
                int n5 = GaspFootstepTimeline.Collect(times, 0.5f, 0.2f, true, 1f, hits);
                Check("foot.timelineLoopWrap", n5 == 2 && hits.Count == 2 && hits[0] == 1 && hits[1] == 0,
                    $"n={n5} hits=[{string.Join(",", hits)}]");

                // 非循环剪辑时间回退（不应该发生）不产生命中。
                int n6 = GaspFootstepTimeline.Collect(times, 0.5f, 0.2f, false, 1f, hits);
                Check("foot.timelineNoWrapWhenClamped", n6 == 0 && hits.Count == 0, $"n={n6}");
            }

            // 5.1) KD 树检索：独立暴力参照对拍 + 候选集召回 + LOD 候选上限。
            {
                var rng = new Random(20261101);
                int dim = GaspFeatureSchema.Dimension;

                // (a) 精确 KNN：KD 树 top-1 的平方距离必须等于独立暴力最小距离。
                int knnMismatch = 0;
                int knnCount = 200;
                var oneIdx = new int[1];
                var oneDist = new float[1];
                var q = new float[dim];
                for (int t = 0; t < knnCount; t++)
                {
                    int src = rng.Next(mdb.Poses.Count);
                    var f = mdb.Poses[src].Features;
                    for (int d = 0; d < dim; d++)
                        q[d] = f[d] + (float)((rng.NextDouble() - 0.5) * 0.2);
                    mdb.KdTree.QueryKnn(q, 1, oneIdx, oneDist);

                    float bruteMin = float.MaxValue;
                    for (int i = 0; i < mdb.Poses.Count; i++)
                    {
                        float d2 = GaspFeatureSchema.Distance(q, mdb.Poses[i].Features);
                        if (d2 < bruteMin) bruteMin = d2;
                    }
                    if (Math.Abs(bruteMin - oneDist[0]) > 1e-3f)
                        knnMismatch++;
                }
                Check("kd.knnExact", knnMismatch == 0, $"mismatch={knnMismatch}/{knnCount} visited={mdb.KdTree.LastVisited}/{mdb.Poses.Count} treeMs={mdb.KdTreeBuildMilliseconds:F0}");

                // (b) 稠密候选（64）必须包含最优解（代价不劣于暴力）；剪辑一致率另计（等代价并列帧不算错）。
                //     稀疏（24）给成本/质量权衡：只要求平均代价差距小、剪辑仍大体正确。
                int DenseOptimal = 0, DenseClipMatch = 0, SparseClipMatch = 0, SparseOptimal = 0, DenseTotal = 200;
                float sparseGapSum = 0f, sparseGapMax = 0f;
                int denseScoredMax = 0;
                for (int t = 0; t < DenseTotal; t++)
                {
                    int src = rng.Next(mdb.Poses.Count);
                    var f = mdb.Poses[src].Features;
                    for (int d = 0; d < dim; d++)
                        q[d] = f[d] + (float)((rng.NextDouble() - 0.5) * 0.4);

                    mdb.Search(q, -1, 0f, 0f, 0f, null, 0f, 0, out var brute, out _, 0);
                    mdb.Search(q, -1, 0f, 0f, 0f, null, 0f, 0, out var dense, out _, 128);
                    if (mdb.LastCandidatesScored > denseScoredMax) denseScoredMax = mdb.LastCandidatesScored;
                    mdb.Search(q, -1, 0f, 0f, 0f, null, 0f, 0, out var sparse, out _, 32);

                    if (dense.Cost <= brute.Cost + 1e-3f) DenseOptimal++;
                    if (sparse.Cost <= brute.Cost + 2f) SparseOptimal++;
                    if (dense.Clip == brute.Clip) DenseClipMatch++;
                    if (sparse.Clip == brute.Clip) SparseClipMatch++;
                    float gap = sparse.Cost - brute.Cost;
                    sparseGapSum += gap;
                    if (gap > sparseGapMax) sparseGapMax = gap;
                }
                // 标定：不同 K 的最优率/剪辑一致率（真实逐帧特征下，等代价并列大幅减少）。
                var probeKs = new[] { 16, 24, 32, 48, 64, 96, 128 };
                var probeLine = new System.Text.StringBuilder();
                var rng2 = new Random(20261101);
                var q2 = new float[dim];
                foreach (int kk in probeKs)
                {
                    int opt = 0, clipm = 0;
                    for (int t = 0; t < 120; t++)
                    {
                        int src = rng2.Next(mdb.Poses.Count);
                        var f = mdb.Poses[src].Features;
                        for (int d = 0; d < dim; d++)
                            q2[d] = f[d] + (float)((rng2.NextDouble() - 0.5) * 0.4);
                        mdb.Search(q2, -1, 0f, 0f, 0f, null, 0f, 0, out var bb, out _, 0);
                        mdb.Search(q2, -1, 0f, 0f, 0f, null, 0f, 0, out var kkBest, out _, kk);
                        if (kkBest.Cost <= bb.Cost + 1e-3f) opt++;
                        if (kkBest.Clip == bb.Clip) clipm++;
                    }
                    probeLine.Append($"K{kk}:opt{opt}/120 clip{clipm} | ");
                }
                Check("kd.kCalibration", true, probeLine.ToString());
                Check("kd.denseOptimal", DenseOptimal >= DenseTotal * 97 / 100, $"optimal={DenseOptimal}/{DenseTotal}");
                // 剪辑一致率不是硬门槛：同类剪辑（Stop_L/Stop_R、TurnIP 等）存在等代价并列，
                // 选哪一条取决于遍历顺序；真正的质量判据是 denseOptimal（代价不劣）+ sparseCostGap。
                Check("kd.denseClipMatch", DenseClipMatch >= DenseTotal * 70 / 100,
                    $"clipMatch={DenseClipMatch}/{DenseTotal} scoredMax={denseScoredMax}");
                // 稀疏档的“剪辑一致率”只是参考：方向相近的同类剪辑（Walk_LF/Walk_F…）常等代价；
                // 真正的质量门是代价最优率与平均代价差。
                Check("kd.sparseOptimalRate", SparseOptimal >= DenseTotal * 80 / 100,
                    $"optimal={SparseOptimal}/{DenseTotal} clipMatch={SparseClipMatch}");
                Check("kd.sparseClipMatch", SparseClipMatch >= DenseTotal * 65 / 100,
                    $"clipMatch={SparseClipMatch}/{DenseTotal} avgGap={sparseGapSum / DenseTotal:F2} maxGap={sparseGapMax:F1}");
                Check("kd.sparseCostGap", sparseGapSum / DenseTotal <= 50f,
                    $"avgGap={sparseGapSum / DenseTotal:F2} maxGap={sparseGapMax:F1}");
                Check("kd.lodBudget", denseScoredMax <= 129, $"scoredMax={denseScoredMax} total={mdb.Poses.Count}");
            }
            // 前向标定的不变量：把 "Walk_F 的标称速度" 用 ForwardYaw 换到世界口径必须指 +Z。
            // （ForwardYaw 本身随资产朝向变，不能写死成 0 或 π。）
            {
                int wi = FindClip(db, "M_Neutral_Walk_Loop_F");
                if (wi >= 0)
                {
                    var v = mdb.ClipNominalVelocity[wi];
                    var w = RotY(v, mdb.ForwardYaw);
                    float sp = Math.Max(1f, v.Length);
                    Check("calibration.forwardYaw", w.Z > 0.7f * sp && Math.Abs(w.X) < 0.4f * sp,
                        $"forwardYaw={mdb.ForwardYaw:F2} worldF=({w.X:F0},{w.Z:F0})");
                }
            }
            Check("calibration.gaitSpeeds", mdb.WalkSpeed > 20f && mdb.RunSpeed > mdb.WalkSpeed && mdb.SprintSpeed > mdb.RunSpeed,
                $"walk={mdb.WalkSpeed:F0} run={mdb.RunSpeed:F0} sprint={mdb.SprintSpeed:F0}");
            // Neutral 与 Relaxed 两套风格并存（Walk 200 vs 165）：标定必须锁 Neutral，
            // 否则基础移速 500 会落到 Relaxed 的 Sprint(585) 族，默认跑步被当成冲刺选剪辑（侧移滑步）。
            Check("calibration.neutralGait",
                Mathf.Abs(mdb.WalkSpeed - 200f) < 1.5f && Mathf.Abs(mdb.RunSpeed - 500f) < 1.5f && Mathf.Abs(mdb.SprintSpeed - 700f) < 1.5f,
                $"walk={mdb.WalkSpeed:F1} run={mdb.RunSpeed:F1} sprint={mdb.SprintSpeed:F1}");

            for (int ci = 0; ci < db.Clips.Count; ci++)
            {
                if (db.Clips[ci].Tag != GaspClipTag.Ground) continue;
                Console.WriteLine($"  nominal {db.Clips[ci].Name,-26} speed={mdb.ClipNominalSpeed[ci],7:F0} v=({mdb.ClipNominalVelocity[ci].X:F0},{mdb.ClipNominalVelocity[ci].Z:F0})");
            }
            Console.WriteLine($"  forwardYaw={mdb.ForwardYaw:F2} (rad), walk={mdb.WalkSpeed:F0} run={mdb.RunSpeed:F0} sprint={mdb.SprintSpeed:F0} cm/s");

            // 真实骨架下的脚部世界范围（证明烘焙/坐标修正是否合理）
            {
                var pose = new GaspPoseBuffer(skel.Count);
                var scratch = new float[Math.Max(db.MaxStride, 1)];
                var local = new Matrix[skel.Count];
                var world = new Matrix[skel.Count];
                foreach (var nm in new[] { "M_Neutral_Walk_Loop_F", "M_Neutral_Run_Loop_F", "M_Neutral_Sprint_Loop_F" })
                {
                    int ci = FindClip(db, nm);
                    if (ci < 0) continue;
                    var clip = db.Clips[ci];
                    float minLX = 1e9f, maxLX = -1e9f, minLY = 1e9f, maxLY = -1e9f, minLZ = 1e9f, maxLZ = -1e9f;
                    float minRY = 1e9f, maxRY = -1e9f;
                    for (int f = 0; f < clip.FrameCount; f++)
                    {
                        GaspPoseUtil.SampleClip(clip, f / clip.SampleRate, skel, pose, scratch);
                        GaspPoseUtil.BuildWorld(pose, skel, local, world);
                        var l = world[skel.FootL].TranslationVector;
                        var r = world[skel.FootR].TranslationVector;
                        minLX = Math.Min(minLX, l.X); maxLX = Math.Max(maxLX, l.X);
                        minLY = Math.Min(minLY, l.Y); maxLY = Math.Max(maxLY, l.Y);
                        minLZ = Math.Min(minLZ, l.Z); maxLZ = Math.Max(maxLZ, l.Z);
                        minRY = Math.Min(minRY, r.Y); maxRY = Math.Max(maxRY, r.Y);
                    }
                    Console.WriteLine($"  feet {nm,-20} L X[{minLX:F0},{maxLX:F0}] Y[{minLY:F0},{maxLY:F0}] Z[{minLZ:F0},{maxLZ:F0}] R Y[{minRY:F0},{maxRY:F0}]");
                }
            }

            // 1) 自洽检索：取每个地面剪辑中间帧的特征，应找回同一剪辑或同族。
            var recent = new Dictionary<long, float>();
            int exact = 0, family = 0, tested = 0;
            var mismatchSamples = new List<string>();
            for (int ci = 0; ci < db.Clips.Count; ci++)
            {
                var clip = db.Clips[ci];
                if (clip.Tag != GaspClipTag.Ground || clip.FrameCount < 3)
                    continue;
                int first = mdb.ClipFirstPose[ci];
                if (first < 0) continue;
                int frame = clip.FrameCount / 2;
                var pose = mdb.Poses[first + frame];
                // desiredYawRate=0.2：避开 <0.10 的“静止避让转身剪辑”惩罚，也不触发 >=0.5 的转身偏好，
                // 纯粹验证同姿势可被检索回来（全量库含大量 Turn/Stop 剪辑，0 会把它们自身也判罚掉）。
                mdb.Search(pose.Features, -1, 0f, 0f, 0f, recent, -10f, 0, out var best, out _, desiredYawRate: 0.2f);
                tested++;
                // 全量导入同时包含 Neutral/Relaxed 两套风格，同动作双风格姿态特征可能完全一致，
                // 检索命中另一风格的同名动作、或代价≈0 的近似同姿势都算自洽。
                string bestName = best.Valid ? db.Clips[best.Clip].Name : "";
                string probeName = clip.Name;
                bool sameAction = best.Valid && (best.Clip == ci
                    || string.Equals(bestName.Replace("M_Neutral_", "M_").Replace("M_Relaxed_", "M_"),
                        probeName.Replace("M_Neutral_", "M_").Replace("M_Relaxed_", "M_"),
                        StringComparison.OrdinalIgnoreCase)
                    || best.Cost <= 1f);
                if (sameAction) exact++;
                else if (mismatchSamples.Count < 8)
                    mismatchSamples.Add($"{clip.Name}->{(best.Valid ? bestName + ":" + best.Cost.ToString("F1") : "none")}");
                if (best.Valid && Family(db.Clips[best.Clip].Name) == Family(clip.Name)) family++;
            }
            Check("search.exact", tested > 0 && exact >= tested * 9 / 10,
                $"exact={exact}/{tested} samples=[{string.Join("; ", mismatchSamples)}]");
            Check("search.family", tested > 0 && family >= tested * 2 / 3, $"family={family}/{tested}");

            // 2) 逐剪辑检索：Run_F / Walk_F / Sprint 的中间帧应命中各自家族。
            foreach (var probe in new[] { "M_Neutral_Walk_Loop_F", "M_Neutral_Run_Loop_F", "M_Neutral_Sprint_Loop_F" })
            {
                int ci = FindClip(db, probe);
                if (ci < 0)
                {
                    Check("probe." + probe, false, "clip missing");
                    continue;
                }
                int first = mdb.ClipFirstPose[ci];
                int frame = db.Clips[ci].FrameCount / 2;
                mdb.Search(mdb.Poses[first + frame].Features, -1, 0f, 0f, 0f, recent, -10f, 0, out var best, out _);
                Check("probe." + probe, best.Valid && Family(db.Clips[best.Clip].Name) == Family(db.Clips[ci].Name),
                    "best=" + (best.Valid ? db.Clips[best.Clip].Name : "<none>"));
            }

            // 3) 查询构建：上一帧姿态用 Run 中间帧，轨迹给不同目标速度，检索结果应随速度改变。
            int runClip = FindClip(db, "M_Neutral_Run_Loop_F");
            int walkClip = FindClip(db, "M_Neutral_Walk_Loop_F");
            int sprintClip = FindClip(db, "M_Neutral_Sprint_Loop_F");
            int idleClip = FindClip(db, "M_Neutral_Stand_Idle_Loop");
            if (runClip >= 0 && idleClip >= 0)
            {
                var initial = new GaspPoseBuffer(skel.Count);
                var scratch = new float[Math.Max(db.MaxStride, 1)];
                GaspPoseUtil.SampleClip(db.Clips[runClip], 0.3f, skel, initial, scratch);
                var initLocal = new Matrix[skel.Count];
                var initComp = new Matrix[skel.Count];
                GaspPoseUtil.ComposeComponent(initial, skel, initLocal, initComp, true);
                var qb = new GaspQueryBuilder(skel, initComp, mdb.ForwardYaw);
                var query = new float[GaspFeatureSchema.Dimension];

                var stopInput = new GaspMotionInput
                {
                    Position = Vector3.Zero,
                    Yaw = 0f,
                    Velocity = Vector3.Zero,
                    Grounded = true,
                };
                // 停止查询应从站立/待机姿态出发（旧写法拿 Run 中间帧当当前姿态，语义不对）。
                var idlePose = new GaspPoseBuffer(skel.Count);
                GaspPoseUtil.SampleClip(db.Clips[idleClip], 0.5f, skel, idlePose, scratch);
                var idleLocal = new Matrix[skel.Count];
                var idleComp = new Matrix[skel.Count];
                GaspPoseUtil.ComposeComponent(idlePose, skel, idleLocal, idleComp, true);
                var stopQb = new GaspQueryBuilder(skel, idleComp, mdb.ForwardYaw);
                stopQb.Build(stopInput, 1f / 60f, query);
                mdb.Search(query, -1, 0f, 0f, 0f, recent, -10f, 0, out var stopBest, out _);
                Check("query.stop", stopBest.Valid && (Family(db.Clips[stopBest.Clip].Name) == "idle" || Family(db.Clips[stopBest.Clip].Name) == "stop"),
                    "best=" + (stopBest.Valid ? db.Clips[stopBest.Clip].Name : "<none>"));

                var walkInput = new GaspMotionInput
                {
                    Position = Vector3.Zero,
                    Yaw = 0f,
                    Velocity = new Vector3(0, 0, walkClip >= 0 ? mdb.ClipNominalSpeed[walkClip] : 150f),
                    DesiredVelocityLocal = RotY(new Vector3(0, 0, walkClip >= 0 ? mdb.ClipNominalSpeed[walkClip] : 150f), -mdb.ForwardYaw),
                    HasInput = true,
                    Grounded = true,
                };
                qb.Build(walkInput, 1f / 60f, query);
                mdb.Search(query, -1, 0f, 0f, 0f, recent, -10f, 1, out var walkBest, out _);
                Check("query.walk", walkBest.Valid && (Family(db.Clips[walkBest.Clip].Name) == "walk" || Family(db.Clips[walkBest.Clip].Name) == "run"),
                    "best=" + (walkBest.Valid ? db.Clips[walkBest.Clip].Name : "<none>"));

                var sprintInput = new GaspMotionInput
                {
                    Position = Vector3.Zero,
                    Yaw = 0f,
                    Velocity = new Vector3(0, 0, sprintClip >= 0 ? mdb.ClipNominalSpeed[sprintClip] : 600f),
                    DesiredVelocityLocal = RotY(new Vector3(0, 0, sprintClip >= 0 ? mdb.ClipNominalSpeed[sprintClip] : 600f), -mdb.ForwardYaw),
                    HasInput = true,
                    Grounded = true,
                };
                qb.Build(sprintInput, 1f / 60f, query);
                mdb.Search(query, -1, 0f, 0f, 0f, recent, -10f, 3, out var sprintBest, out _);
                Check("query.sprint", sprintBest.Valid && (Family(db.Clips[sprintBest.Clip].Name) == "sprint" || Family(db.Clips[sprintBest.Clip].Name) == "run"),
                    "best=" + (sprintBest.Valid ? db.Clips[sprintBest.Clip].Name : "<none>"));
            }

            // 4) 续播稳定性：连续 2 秒喂同一速度查询，剪辑不应每帧切换。
            int switches = 0, frames = 0;
            if (runClip >= 0)
            {
                var matcher = new GaspMotionMatcher { Database = mdb };
                var initial = new GaspPoseBuffer(skel.Count);
                var scratch = new float[Math.Max(db.MaxStride, 1)];
                GaspPoseUtil.SampleClip(db.Clips[runClip], 0f, skel, initial, scratch);
                var initLocal = new Matrix[skel.Count];
                var initComp = new Matrix[skel.Count];
                GaspPoseUtil.ComposeComponent(initial, skel, initLocal, initComp, true);
                var qb = new GaspQueryBuilder(skel, initComp, mdb.ForwardYaw);
                var query = new float[GaspFeatureSchema.Dimension];
                var input = new GaspMotionInput
                {
                    Velocity = new Vector3(0, 0, mdb.ClipNominalSpeed[runClip]),
                    DesiredVelocityLocal = RotY(new Vector3(0, 0, mdb.ClipNominalSpeed[runClip]), -mdb.ForwardYaw),
                    HasInput = true,
                    Grounded = true,
                };
                float now = 0f;
                for (int i = 0; i < 120; i++)
                {
                    qb.Build(input, 1f / 60f, query);
                    if (matcher.Update(query, 1f / 60f, now, 150f, 150f, 2))
                        switches++;
                    frames++;
                    now += 1f / 60f;
                }
                Check("matcher.continuity", matcher.HasCurrent && switches <= frames / 4, $"switches={switches}/{frames}");
                Check("matcher.family", matcher.HasCurrent && (Family(db.Clips[matcher.Current.Clip].Name) == "run" || Family(db.Clips[matcher.Current.Clip].Name) == "sprint" || Family(db.Clips[matcher.Current.Clip].Name) == "walk"),
                    "final=" + (matcher.HasCurrent ? db.Clips[matcher.Current.Clip].Name : "<none>"));
            }

            // 4.5) 与引擎探针对照：Walk_F t=0 的组件空间骨骼位置。
            {
                foreach (var cn in new[] { "M_Neutral_Walk_Loop_F", "M_Neutral_Run_Loop_F", "M_Neutral_Stand_Idle_Loop" })
                {
                    int ci = FindClip(db, cn);
                    if (ci < 0) continue;
                    var clip = db.Clips[ci];
                    var p = new GaspPoseBuffer(skel.Count);
                    var sc = new float[Math.Max(db.MaxStride, 1)];
                    var l = new Matrix[skel.Count];
                    var c = new Matrix[skel.Count];
                    GaspPoseUtil.SampleClip(clip, clip.Length * 0.4f, skel, p, sc);
                    GaspPoseUtil.ComposeComponent(p, skel, l, c, true);
                    int hn = skel.Find("hand_l");
                    float minY = 1e9f, maxY = -1e9f;
                    for (int f = 0; f < clip.FrameCount; f++)
                    {
                        GaspPoseUtil.SampleClip(clip, f / clip.SampleRate, skel, p, sc);
                        GaspPoseUtil.ComposeComponent(p, skel, l, c, true);
                        if (hn >= 0)
                        {
                            float y = c[hn].TranslationVector.Y;
                            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                        }
                    }
                    Console.WriteLine($"  handY {clip.Name} [{minY:F1},{maxY:F1}]");
                }
            }

            // 5) LegIK（组件空间）：解析双骨 IK 应把脚踝带到目标、保持骨长与脚朝向。
            {
                int ci = FindClip(db, "M_Neutral_Walk_Loop_F");
                if (ci >= 0 && skel.ThighL >= 0 && skel.CalfL >= 0 && skel.FootL >= 0)
                {
                    var clip = db.Clips[ci];
                    var scratch = new float[Math.Max(db.MaxStride, 1)];
                    var local = new Matrix[skel.Count];
                    var comp0 = new Matrix[skel.Count];
                    var pose = new GaspPoseBuffer(skel.Count);
                    GaspPoseUtil.SampleClip(clip, clip.Length * 0.35f, skel, pose, scratch);
                    GaspPoseUtil.ComposeComponent(pose, skel, local, comp0, true);

                    Vector3 ank0 = comp0[skel.FootL].TranslationVector;
                    Vector3 hip0 = comp0[skel.ThighL].TranslationVector;
                    Vector3 knee0 = comp0[skel.CalfL].TranslationVector;
                    float l1 = (knee0 - hip0).Length;
                    float l2 = (ank0 - knee0).Length;
                    var footRot0 = Quaternion.RotationMatrix(comp0[skel.FootL]);
                    Vector3 target = ank0 + new Vector3(0, 25f, 0);

                    float[] kerr = new float[4];
                    float[] aerr = new float[4];
                    int bestMode = -1;
                    for (int mode = 0; mode < 4; mode++)
                    {
                        var c = new Matrix[skel.Count];
                        var l = new Matrix[skel.Count];
                        var p2 = new GaspPoseBuffer(skel.Count);
                        GaspPoseUtil.SampleClip(clip, clip.Length * 0.35f, skel, p2, scratch);
                        GaspPoseUtil.ComposeComponent(p2, skel, l, c, true);
                        GaspLegSolver.SolveLegComponent(c, skel, skel.ThighL, skel.CalfL, skel.FootL, target, mode, out kerr[mode], out aerr[mode]);
                        if (kerr[mode] < 0.5f && aerr[mode] < 0.5f) bestMode = mode;
                    }
                    Check("legik.composeOrder", bestMode >= 0,
                        $"knee=[{kerr[0]:F1},{kerr[1]:F1},{kerr[2]:F1},{kerr[3]:F1}] ankle=[{aerr[0]:F1},{aerr[1]:F1},{aerr[2]:F1},{aerr[3]:F1}] best={bestMode}");
                    if (bestMode < 0) bestMode = 0;

                    var comp = new Matrix[skel.Count];
                    var loc = new Matrix[skel.Count];
                    var pose2 = new GaspPoseBuffer(skel.Count);
                    GaspPoseUtil.SampleClip(clip, clip.Length * 0.35f, skel, pose2, scratch);
                    GaspPoseUtil.ComposeComponent(pose2, skel, loc, comp, true);
                    GaspLegSolver.SolveLegComponent(comp, skel, skel.ThighL, skel.CalfL, skel.FootL, target, bestMode, out _, out float ankErr);
                    Vector3 ank1 = comp[skel.FootL].TranslationVector;
                    Vector3 knee1 = comp[skel.CalfL].TranslationVector;
                    float l1b = (knee1 - comp[skel.ThighL].TranslationVector).Length;
                    float l2b = (ank1 - knee1).Length;
                    float rotDot = Math.Abs(Quaternion.Dot(footRot0, Quaternion.RotationMatrix(comp[skel.FootL])));
                    Check("legik.solve", ankErr < 1.0f, $"err={ankErr:F2}cm kneeMove={(knee1 - knee0).Length:F1}cm");
                    Check("legik.boneLengths", Math.Abs(l1b - l1) < 0.5f && Math.Abs(l2b - l2) < 0.5f,
                        $"l1={l1:F1}/{l1b:F1} l2={l2:F1}/{l2b:F1}");
                    Check("legik.footRotation", rotDot > 0.995f, $"dot={rotDot:F4}");

                    // 不可达目标：到达极限但骨长保持。
                    var c3 = new Matrix[skel.Count];
                    var l3 = new Matrix[skel.Count];
                    var p3 = new GaspPoseBuffer(skel.Count);
                    GaspPoseUtil.SampleClip(clip, clip.Length * 0.35f, skel, p3, scratch);
                    GaspPoseUtil.ComposeComponent(p3, skel, l3, c3, true);
                    Vector3 unreachable = ank0 + new Vector3(0, 200f, 0);
                    GaspLegSolver.SolveLegComponent(c3, skel, skel.ThighL, skel.CalfL, skel.FootL, unreachable, bestMode, out _, out _);
                    Vector3 ank3 = c3[skel.FootL].TranslationVector;
                    Vector3 knee3 = c3[skel.CalfL].TranslationVector;
                    float reach = (ank3 - c3[skel.ThighL].TranslationVector).Length;
                    float l1c = (knee3 - c3[skel.ThighL].TranslationVector).Length;
                    float l2c = (ank3 - knee3).Length;
                    Check("legik.unreachable", reach <= (l1 + l2) + 0.5f && Math.Abs(l1c - l1) < 0.5f && Math.Abs(l2c - l2) < 0.5f,
                        $"reach={reach:F1}/{l1 + l2:F1}");

                    // 骨盆下沉要带动整副骨架（脚也跟着降）。
                    var c4 = new Matrix[skel.Count];
                    var l4 = new Matrix[skel.Count];
                    var p4 = new GaspPoseBuffer(skel.Count);
                    GaspPoseUtil.SampleClip(clip, clip.Length * 0.35f, skel, p4, scratch);
                    GaspPoseUtil.ComposeComponent(p4, skel, l4, c4, true);
                    float pelvisY0 = c4[skel.Pelvis].TranslationVector.Y;
                    float footY0 = c4[skel.FootL].TranslationVector.Y;
                    GaspLegSolver.OffsetPelvis(c4, skel, -10f);
                    float pelvisY1 = c4[skel.Pelvis].TranslationVector.Y;
                    float footY1 = c4[skel.FootL].TranslationVector.Y;
                    Check("legik.pelvisOffset", Math.Abs(pelvisY1 - (pelvisY0 - 10f)) < 0.1f && Math.Abs(footY1 - (footY0 - 10f)) < 0.1f,
                        $"pelvis {pelvisY0:F1}->{pelvisY1:F1} foot {footY0:F1}->{footY1:F1}");
                    float drop = GaspLegSolver.ComputePelvisDrop(ank0, ank0 + new Vector3(0, -15, 0), ank0, ank0, 25f);
                    Check("legik.pelvisDrop", Math.Abs(drop + 15f) < 0.01f, $"drop={drop:F1}");
                }
            }

            // 5.5) 方向性查询：前/后/左/右应命中对应方向族；BlendStack 淡入淡出/非循环钳制。
            {
                int dirWalkClip = FindClip(db, "M_Neutral_Walk_Loop_F");
                if (dirWalkClip >= 0)
                {
                    var init = new GaspPoseBuffer(skel.Count);
                    var sc = new float[Math.Max(db.MaxStride, 1)];
                    GaspPoseUtil.SampleClip(db.Clips[dirWalkClip], 0f, skel, init, sc);
                    var il = new Matrix[skel.Count];
                    var ic = new Matrix[skel.Count];
                    GaspPoseUtil.ComposeComponent(init, skel, il, ic, true);
                    var qb = new GaspQueryBuilder(skel, ic, mdb.ForwardYaw);
                    var query = new float[GaspFeatureSchema.Dimension];
                    float dirWalkSpeed = mdb.WalkSpeed;

                    GaspSearchResult DirQuery(Vector3 modelDir)
                    {
                        // 模型→世界 = RotY(modelDir, yaw + ForwardYaw)（harness 里 yaw=0）。
                        var worldDir = RotY(modelDir, mdb.ForwardYaw);
                        var input = new GaspMotionInput
                        {
                            Velocity = worldDir * dirWalkSpeed,
                            DesiredVelocityLocal = modelDir * dirWalkSpeed,
                            HasInput = true,
                            Grounded = true,
                        };
                        qb.Build(input, 1f / 60f, query);
                        mdb.Search(query, -1, 0f, 0f, 0f, recent, -10f, 1, out var best, out _);
                        return best;
                    }

                    // 方向一律取自库里的标称速度方向（不写死 ±X/±Z：模型前向随资产朝向变）。
                    Vector3 DirOf(string clipName)
                    {
                        int ci = FindClip(db, clipName);
                        var v = ci >= 0 ? mdb.ClipNominalVelocity[ci] : Vector3.Zero;
                        v.Y = 0f;
                        return v.LengthSquared > 1f ? v.Normalized : Vector3.Forward;
                    }

                    var fwd = DirQuery(DirOf("M_Neutral_Walk_Loop_F"));
                    var back = DirQuery(DirOf("M_Neutral_Walk_Loop_B"));
                    var left = DirQuery(DirOf("M_Neutral_Walk_Loop_FL"));
                    var right = DirQuery(DirOf("M_Neutral_Walk_Loop_FR"));
                    Check("query.dirF", fwd.Valid && db.Clips[fwd.Clip].Name.Contains("_F"), fwd.Valid ? db.Clips[fwd.Clip].Name : "<none>");
                    Check("query.dirB", back.Valid && (db.Clips[back.Clip].Name.Contains("_B") || db.Clips[back.Clip].Name.Contains("LB") || db.Clips[back.Clip].Name.Contains("RB")),
                        back.Valid ? db.Clips[back.Clip].Name : "<none>");
                    Check("query.dirL", left.Valid && db.Clips[left.Clip].Name.Contains("L"), left.Valid ? db.Clips[left.Clip].Name : "<none>");
                    Check("query.dirR", right.Valid && db.Clips[right.Clip].Name.Contains("R"), right.Valid ? db.Clips[right.Clip].Name : "<none>");

                    // 左右移步（侧移）：默认跑速 500cm/s 必须落在 Run 族并选到带方向的 Run 剪辑
                    // （修复前标定取到 Relaxed：500 被当成 Sprint(585)，侧移只能借用前方冲刺剪辑 → 僵硬滑步）。
                    {
                        var fwdDir = DirOf("M_Neutral_Walk_Loop_F");
                        var flDir = DirOf("M_Neutral_Walk_Loop_FL");
                        var leftDir = Vector3.Cross(fwdDir, Vector3.Up);
                        if (Vector3.Dot(leftDir, flDir) < 0f)
                            leftDir = -leftDir;
                        leftDir = new Vector3(leftDir.X, 0f, leftDir.Z);
                        if (leftDir.LengthSquared > 1e-4f) leftDir.Normalize();
                        float strafeSpeed = mdb.RunSpeed;
                        var strafeInput = new GaspMotionInput
                        {
                            Velocity = RotY(leftDir * strafeSpeed, mdb.ForwardYaw),
                            DesiredVelocityLocal = leftDir * strafeSpeed,
                            HasInput = true,
                            Grounded = true,
                            Gait = 2,
                        };
                        qb.Build(strafeInput, 1f / 60f, query);
                        mdb.Search(query, -1, 0f, 0f, 0f, recent, -10f, 2, out var strafeBest, out _);
                        string strafeName = strafeBest.Valid ? db.Clips[strafeBest.Clip].Name : "<none>";
                        // 期望：专用侧移剪辑（Run_Circle_Strafe_L）或带左向的 Run 剪辑；绝不能是 Sprint/正前方剪辑。
                        Check("query.strafeRunLeft",
                            strafeBest.Valid && strafeName.IndexOf("Run_", StringComparison.OrdinalIgnoreCase) >= 0
                            && (strafeName.IndexOf("Strafe_L", StringComparison.OrdinalIgnoreCase) >= 0
                                || strafeName.IndexOf("_FL", StringComparison.OrdinalIgnoreCase) >= 0
                                || strafeName.IndexOf("_BL", StringComparison.OrdinalIgnoreCase) >= 0
                                || strafeName.IndexOf("LL", StringComparison.OrdinalIgnoreCase) >= 0)
                            && strafeName.IndexOf("Sprint", StringComparison.OrdinalIgnoreCase) < 0,
                            $"{strafeName} speed={strafeSpeed:F0} nominal={mdb.ClipNominalSpeed[strafeBest.Clip]:F0}");

                        // 连续侧移 1.5s：剪辑应稳定在侧移族（不来回跳步），且标称速度与跑速一致（播放倍率≈1，不打滑）。
                        if (strafeBest.Valid)
                        {
                            var strafeMatcher = new GaspMotionMatcher { Database = mdb };
                            int strafeSwitches = 0;
                            float sNow = 0f;
                            float dt = 1f / 60f;
                            for (int i = 0; i < 90; i++)
                            {
                                qb.Build(strafeInput, dt, query);
                                if (strafeMatcher.Update(query, dt, sNow, 150f, 150f, 2))
                                    strafeSwitches++;
                                sNow += dt;
                            }
                            string finalName = strafeMatcher.HasCurrent ? db.Clips[strafeMatcher.Current.Clip].Name : "<none>";
                            float nominal = strafeMatcher.HasCurrent ? mdb.ClipNominalSpeed[strafeMatcher.Current.Clip] : 0f;
                            float rate = nominal > 20f ? strafeSpeed / nominal : 0f;
                            Check("matcher.strafeLateral",
                                strafeMatcher.HasCurrent && strafeSwitches <= 8
                                && finalName.IndexOf("Run_", StringComparison.OrdinalIgnoreCase) >= 0
                                && (finalName.IndexOf("Strafe_L", StringComparison.OrdinalIgnoreCase) >= 0
                                    || finalName.IndexOf("_FL", StringComparison.OrdinalIgnoreCase) >= 0
                                    || finalName.IndexOf("_BL", StringComparison.OrdinalIgnoreCase) >= 0)
                                && rate > 0.85f && rate < 1.25f,
                                $"final={finalName} switches={strafeSwitches}/90 nominal={nominal:F0} rate={rate:F2}");
                        }
                    }

                    // 调试绘制数据源：查询轨迹世界采样（过去=输入位置回退、未来=沿世界速度方向且保持平面）。
                    {
                        var origin = new Vector3(120f, 7f, -90f);
                        var tInput = new GaspMotionInput
                        {
                            Position = origin,
                            Yaw = 0f,
                            Velocity = new Vector3(0f, 0f, dirWalkSpeed),
                            DesiredVelocityLocal = RotY(new Vector3(0f, 0f, dirWalkSpeed), -mdb.ForwardYaw),
                            HasInput = true,
                            Grounded = true,
                        };
                        qb.Build(tInput, 1f / 60f, query);
                        var wt = qb.LastWorldTrajectory;
                        var tt = GaspFeatureSchema.TrajectoryTimes;
                        int pastCount = 0, futureCount = 0, pastBad = 0;
                        bool forwardOk = true, planarOk = true;
                        float prevZ = origin.Z;
                        for (int i = 0; i < wt.Length && i < tt.Length; i++)
                        {
                            if (tt[i] < 0f)
                            {
                                pastCount++;
                                if (Math.Abs(wt[i].X - origin.X) > 0.01f || Math.Abs(wt[i].Z - origin.Z) > 0.01f)
                                    pastBad++;
                            }
                            else
                            {
                                futureCount++;
                                if (Math.Abs(wt[i].X - origin.X) > 1f || wt[i].Z <= prevZ + 0.5f)
                                    forwardOk = false;
                                if (Math.Abs(wt[i].Y - origin.Y) > 1f)
                                    planarOk = false;
                                prevZ = wt[i].Z;
                            }
                        }
                        Check("traj.pastUsesPosition", pastCount == 3 && pastBad == 0, $"n={pastCount} bad={pastBad}");
                        Check("traj.futureForward", futureCount == 8 && forwardOk,
                            $"n={futureCount} endZ={wt[wt.Length - 1].Z:F1} originZ={origin.Z:F1}");
                        Check("traj.futurePlanar", planarOk, $"yEnd={wt[wt.Length - 1].Y:F1} originY={origin.Y:F1}");
                    }

                    // BlendStack：播放→双播放器淡入→旧播放器移除；非循环剪辑时间钳制。
                    var bs = new GaspBlendStack();
                    bs.Init(skel, Math.Max(db.MaxStride, 1));
                    int blendIdleClip = FindClip(db, "M_Neutral_Stand_Idle_Loop");
                    int walk2 = FindClip(db, "M_Neutral_Walk_Loop_F");
                    int mantle = FindClip(db, "GASP_Mantle_1m_LH");
                    if (blendIdleClip >= 0 && walk2 >= 0)
                    {
                        bs.Play(blendIdleClip, 0f, true, 0.1f, 0.1f);
                        bs.Update(0.2f, db);
                        var baseLocal = new Matrix[skel.Count];
                        var outPose = new GaspPoseBuffer(skel.Count);
                        bs.Evaluate(db, baseLocal, outPose);
                        Check("blend.single", bs.PlayerCount == 1 && outPose.Covered[skel.FootL], $"players={bs.PlayerCount}");

                        bs.Play(walk2, 0f, true, 0.1f, 0.1f);
                        bs.Update(0.05f, db);
                        bs.Evaluate(db, baseLocal, outPose);
                        Check("blend.crossfade", bs.PlayerCount == 2, $"players={bs.PlayerCount}");
                        bs.Update(0.5f, db);
                        bs.Evaluate(db, baseLocal, outPose);
                        Check("blend.settle", bs.PlayerCount == 1, $"players={bs.PlayerCount}");

                        if (mantle >= 0)
                        {
                            bs.Play(mantle, 0f, false, 0.02f, 0.02f);
                            bs.Update(db.Clips[mantle].Length + 1f, db);
                            Check("blend.nonLoopClamp", Mathf.Abs(bs.MainTime - db.Clips[mantle].Length) < 0.01f,
                                $"t={bs.MainTime:F2} len={db.Clips[mantle].Length:F2}");
                        }
                    }
                }
            }

            // 5.3c) 惯性化混合（UE Inertialization 口径）：切换首帧与上一帧姿态逐骨一致，
            //       偏差按阻尼曲线衰减到 0（衰减后输出=纯新剪辑姿态），交叠层不产生惯性捕获。
            {
                int inertIdle = FindClip(db, "M_Neutral_Stand_Idle_Loop");
                int inertWalk = FindClip(db, "M_Neutral_Walk_Loop_F");
                if (inertIdle >= 0 && inertWalk >= 0)
                {
                    var stack = new GaspBlendStack();
                    stack.Init(skel, Math.Max(db.MaxStride, 1));
                    stack.InertializationEnabled = true;
                    var prevOut = new GaspPoseBuffer(skel.Count);
                    var curOut = new GaspPoseBuffer(skel.Count);
                    var refPose = new GaspPoseBuffer(skel.Count);
                    var sc = new float[Math.Max(db.MaxStride, 1)];

                    stack.Play(inertIdle, 0.4f, true, 0.1f, 0.1f);
                    stack.Update(0.5f, db);
                    stack.Evaluate(db, null, prevOut);          // 建立“上一帧输出”参照（idle @ 0.9s）

                    // 切换到 walk：捕获帧（elapsed=0）输出必须与上一帧逐骨一致（姿态连续、无爆点）。
                    stack.Play(inertWalk, 0f, true, 0.1f, 0.25f);
                    stack.Evaluate(db, null, curOut);
                    float worstTrans = 0f, worstRot = 1f;
                    int bones = 0;
                    for (int bi = 0; bi < skel.Count; bi++)
                    {
                        if (!curOut.Covered[bi] || !prevOut.Covered[bi])
                            continue;
                        bones++;
                        float td = (curOut.Local[bi].Translation - prevOut.Local[bi].Translation).Length;
                        if (td > worstTrans) worstTrans = td;
                        float qd = Math.Abs(Quaternion.Dot(Quaternion.Normalize(curOut.Local[bi].Orientation),
                            Quaternion.Normalize(prevOut.Local[bi].Orientation)));
                        if (qd < worstRot) worstRot = qd;
                    }
                    Check("inertial.continuity",
                        stack.InertializationActive && bones > 20 && stack.InertializedBoneCount == bones
                        && worstTrans < 1e-3f && worstRot > 0.9999f,
                        $"bones={bones}/{stack.InertializedBoneCount} dT={worstTrans:F4}cm rotDot={worstRot:F5}");

                    // 半程：偏差按 DecayPoseOffset(0.125,0.25) 衰减（输出 = 当前新剪辑姿态 + 切换时刻偏差*decay）。
                    // 偏差基准必须是"切换时刻（t=0）的新剪辑姿态"，不是当前时刻的采样。
                    var switchPose = new GaspPoseBuffer(skel.Count);
                    GaspPoseUtil.SampleClip(db.Clips[inertWalk], 0f, skel, switchPose, sc);
                    stack.Update(0.125f, db);
                    stack.Evaluate(db, null, curOut);
                    GaspPoseUtil.SampleClip(db.Clips[inertWalk], stack.MainTime, skel, refPose, sc);
                    float decay = GaspBlendCurves.DecayPoseOffset(0.125f, 0.25f);
                    float maxOld = 0f, maxErr = 0f;
                    for (int bi = 0; bi < skel.Count; bi++)
                    {
                        if (!curOut.Covered[bi] || !refPose.Covered[bi] || !prevOut.Covered[bi] || !switchPose.Covered[bi])
                            continue;
                        var deltaT = prevOut.Local[bi].Translation - switchPose.Local[bi].Translation;
                        var expT = refPose.Local[bi].Translation + deltaT * decay;
                        float err = (curOut.Local[bi].Translation - expT).Length;
                        if (err > maxErr) maxErr = err;
                        if (deltaT.Length > maxOld) maxOld = deltaT.Length;
                    }
                    Check("inertial.decayCurve",
                        stack.InertializationActive && maxOld > 0.5f && maxErr < 2e-2f,
                        $"decay={decay:F3} maxDelta={maxOld:F2}cm maxErr={maxErr:F4}cm");

                    // 超过惯性时长后：偏差归零，输出必须与纯 walk 采样逐骨一致（无残留偏移）。
                    stack.Update(0.5f, db);
                    stack.Evaluate(db, null, curOut);
                    GaspPoseUtil.SampleClip(db.Clips[inertWalk], stack.MainTime, skel, refPose, sc);
                    float doneErr = 0f, doneRot = 1f;
                    for (int bi = 0; bi < skel.Count; bi++)
                    {
                        if (!curOut.Covered[bi] || !refPose.Covered[bi])
                            continue;
                        float d = (curOut.Local[bi].Translation - refPose.Local[bi].Translation).Length;
                        if (d > doneErr) doneErr = d;
                        float qd = Math.Abs(Quaternion.Dot(Quaternion.Normalize(curOut.Local[bi].Orientation),
                            Quaternion.Normalize(refPose.Local[bi].Orientation)));
                        if (qd < doneRot) doneRot = qd;
                    }
                    Check("inertial.decayDone",
                        !stack.InertializationActive && stack.PlayerCount == 1 && doneErr < 1e-3f && doneRot > 0.9999f,
                        $"active={stack.InertializationActive} players={stack.PlayerCount} dT={doneErr:F4}cm rotDot={doneRot:F5}");

                    // 根偏航抵消必须与姿态同衰减：整体转向剪辑→Idle 切换首帧抵消值保持旧剪辑值（无跳变），
                    // 随惯性衰减收敛到新剪辑的抵消值。
                    int turnClip = FindClip(db, "M_Neutral_Stand_Turn_090_L");
                    if (turnClip >= 0 && inertIdle >= 0)
                    {
                        var stack2 = new GaspBlendStack();
                        stack2.Init(skel, Math.Max(db.MaxStride, 1));
                        stack2.InertializationEnabled = true;
                        var po2 = new GaspPoseBuffer(skel.Count);
                        var co2 = new GaspPoseBuffer(skel.Count);
                        stack2.Play(turnClip, db.Clips[turnClip].Length * 0.45f, false, 0.1f, 0.1f);
                        stack2.Update(0.12f, db);
                        stack2.Evaluate(db, null, po2);
                        float oldCancel = stack2.GetTurnYawCancel(mdb);
                        stack2.Play(inertIdle, 0f, true, 0.1f, 0.25f);
                        stack2.Evaluate(db, null, co2);
                        float firstCancel = stack2.GetTurnYawCancel(mdb);
                        stack2.Update(0.125f, db);
                        stack2.Evaluate(db, null, co2);
                        float midCancel = stack2.GetTurnYawCancel(mdb);
                        stack2.Update(0.5f, db);
                        stack2.Evaluate(db, null, co2);
                        float endCancel = stack2.GetTurnYawCancel(mdb);
                        bool turnCont = Math.Abs(firstCancel - oldCancel) < 1e-3f
                            && Math.Abs(midCancel - endCancel) < Math.Abs(firstCancel - endCancel) - 1e-6f
                            && Math.Abs(endCancel) < 1e-2f;
                        Check("inertial.turnYawCancel", turnCont && Math.Abs(oldCancel) > 0.1f,
                            $"old={oldCancel:F3} first={firstCancel:F3} mid={midCancel:F3} end={endCancel:F3}");
                    }

                    // 旋转偏差合成方向：Compose(from, RotationDelta(from,to)) 必须还原 to（四元数约定回归）。
                    var qa = Quaternion.RotationYawPitchRoll(0.7f, -0.3f, 0.2f);
                    var qb = Quaternion.RotationYawPitchRoll(-0.4f, 0.5f, -0.6f);
                    var restored = GaspInertializer.Compose(qa, GaspInertializer.RotationDelta(qa, qb));
                    float rotBack = Math.Abs(Quaternion.Dot(Quaternion.Normalize(restored), Quaternion.Normalize(qb)));
                    Check("inertial.rotationDelta", rotBack > 0.99999f, $"rotDot={rotBack:F6}");
                }
            }

            // 5.4b) 转向扭曲纯几何：绕骨盆竖轴刚体旋转、枢轴不动、角度/钳制/逼近正确。
            {
                int walkW = FindClip(db, "M_Neutral_Walk_Loop_F");
                if (walkW >= 0)
                {
                    var wp = new GaspPoseBuffer(skel.Count);
                    var wsc = new float[Math.Max(db.MaxStride, 1)];
                    var wl = new Matrix[skel.Count];
                    var wc = new Matrix[skel.Count];
                    GaspPoseUtil.SampleClip(db.Clips[walkW], 0.3f, skel, wp, wsc);
                    GaspPoseUtil.ComposeComponent(wp, skel, wl, wc, true);

                    int pv = skel.Pelvis, hd = skel.Head, ft = skel.FootL;
                    var pivot0 = wc[pv].TranslationVector;
                    var head0 = wc[hd].TranslationVector;
                    var foot0 = wc[ft].TranslationVector;
                    float headDist0 = (head0 - pivot0).Length;
                    float footDist0 = (foot0 - pivot0).Length;

                    GaspPoseUtil.SampleClip(db.Clips[walkW], 0.3f, skel, wp, wsc);
                    GaspPoseUtil.ComposeComponent(wp, skel, wl, wc, true);
                    float applied = GaspPoseWarp.RotateYAbout(wc, pv, 30f * Mathf.DegreesToRadians);
                    var pivot1 = wc[pv].TranslationVector;
                    var head1 = wc[hd].TranslationVector;
                    var foot1 = wc[ft].TranslationVector;

                    Check("warp.pivotFixed", (pivot1 - pivot0).Length < 1e-3f,
                        $"d={(pivot1 - pivot0).Length:F4}");
                    Check("warp.rigidDistances",
                        Math.Abs((head1 - pivot1).Length - headDist0) < 1e-2f
                        && Math.Abs((foot1 - pivot1).Length - footDist0) < 1e-2f,
                        $"head {headDist0:F2}->{(head1 - pivot1).Length:F2} foot {footDist0:F2}->{(foot1 - pivot1).Length:F2}");

                    // 有符号水平角变化 ≈ 施加角（用 atan2 比较方向）。
                    float a0 = Mathf.Atan2(head0.Z - pivot0.Z, head0.X - pivot0.X);
                    float a1 = Mathf.Atan2(head1.Z - pivot1.Z, head1.X - pivot1.X);
                    float dAng = Mathf.Abs(GaspPoseWarp.WrapAngle(a1 - a0));
                    Check("warp.angleApplied",
                        Math.Abs(dAng - 30f * Mathf.DegreesToRadians) < 1f * Mathf.DegreesToRadians
                        && Math.Abs(applied - 30f * Mathf.DegreesToRadians) < 1e-4f,
                        $"dAng={dAng * Mathf.RadiansToDegrees:F2}deg applied={applied * Mathf.RadiansToDegrees:F2}deg");
                }

                // 钳制与速度缩放：60° 差、满速 → 30°；半速 → 15°；静止 → 0。
                float walkSp = Math.Max(1f, mdb.WalkSpeed);
                float sFull = GaspPoseWarp.ComputeSteer(60f * Mathf.DegreesToRadians, 0f, walkSp, walkSp, 30f);
                float sHalf = GaspPoseWarp.ComputeSteer(60f * Mathf.DegreesToRadians, 0f, walkSp * 0.5f, walkSp, 30f);
                float sNone = GaspPoseWarp.ComputeSteer(60f * Mathf.DegreesToRadians, 0f, 0f, walkSp, 30f);
                Check("warp.steerClampScale",
                    Math.Abs(sFull * Mathf.RadiansToDegrees - 30f) < 0.5f
                    && Math.Abs(sHalf * Mathf.RadiansToDegrees - 15f) < 0.5f
                    && Math.Abs(sNone) < 1e-6f,
                    $"full={sFull * Mathf.RadiansToDegrees:F1} half={sHalf * Mathf.RadiansToDegrees:F1} none={sNone:F3}");

                float ap = GaspPoseWarp.Approach(0f, 30f * Mathf.DegreesToRadians, 90f, 0.1f);
                Check("warp.approachRate", Math.Abs(ap * Mathf.RadiansToDegrees - 9f) < 0.2f,
                    $"after90degps_0.1s={ap * Mathf.RadiansToDegrees:F2}deg");
            }

            // 5.5b) 骨骼掩码分层 + 剖面通知：上半身叠加层不影响下半身；淡入到位/移除各发事件。
            {
                int walk3 = FindClip(db, "M_Neutral_Walk_Loop_F");
                int mantle3 = FindClip(db, "GASP_Mantle_1m_LH");
                var maskUp = GaspBoneMask.Subtree(skel, "spine_01");
                Check("mask.built", maskUp != null && GaspBoneMask.Count(maskUp) > 20,
                    $"count={(maskUp != null ? GaspBoneMask.Count(maskUp) : -1)}/{skel.Count}");
                if (maskUp != null)
                {
                    int pelvisN = skel.Pelvis, headN = skel.Head, handN = skel.HandL, footN = skel.FootL;
                    Check("mask.upperOnly",
                        !maskUp[pelvisN] && !maskUp[footN] && maskUp[headN] && maskUp[handN],
                        $"pelvis={maskUp[pelvisN]} foot={maskUp[footN]} head={maskUp[headN]} hand={maskUp[handN]}");
                }
                if (walk3 >= 0 && mantle3 >= 0 && maskUp != null)
                {
                    var events = new List<string>();
                    var stack = new GaspBlendStack();
                    stack.Init(skel, Math.Max(db.MaxStride, 1));
                    stack.BlendStarted += p => events.Add("start:" + p);
                    stack.BlendCompleted += p => events.Add("done:" + p);
                    stack.BlendFinished += p => events.Add("end:" + p);

                    stack.Play(walk3, 0.2f, true, 0.02f, 0.02f);
                    stack.Update(0.1f, db);
                    var basePose = new GaspPoseBuffer(skel.Count);
                    stack.Evaluate(db, null, basePose);

                    // walk 基础层会随时间推进：参考姿态必须按同一时刻直接采样，而不是比较更早的 basePose。
                    var walkScratch = new float[Math.Max(db.MaxStride, 1)];
                    var refPose = new GaspPoseBuffer(skel.Count);
                    float walkTimeBase = 0.2f + 0.1f;   // Play 起点 + 首次 Update

                    stack.PlayOverlay(mantle3, 0.2f, false, 0.05f, 0.05f, maskUp, "upper-test");
                    stack.Update(0.2f, db);
                    var mixed = new GaspPoseBuffer(skel.Count);
                    stack.Evaluate(db, null, mixed);
                    float tMixed = walkTimeBase + 0.2f;
                    if (db.Clips[walk3].Loop)
                        tMixed %= db.Clips[walk3].Length;
                    GaspPoseUtil.SampleClip(db.Clips[walk3], tMixed, skel, refPose, walkScratch);

                    int pelvisN = skel.Pelvis, headN = skel.Head, footN = skel.FootL;
                    Check("mask.lowerUntouched",
                        SameTransform(refPose.Local[pelvisN], mixed.Local[pelvisN])
                        && SameTransform(refPose.Local[footN], mixed.Local[footN]),
                        $"pelvisSame={SameTransform(refPose.Local[pelvisN], mixed.Local[pelvisN])}"
                        + $" footSame={SameTransform(refPose.Local[footN], mixed.Local[footN])}");
                    Check("mask.upperApplied", !SameTransform(refPose.Local[headN], mixed.Local[headN]),
                        $"headSame={SameTransform(refPose.Local[headN], mixed.Local[headN])}");
                    Check("mask.profileEvents",
                        events.Contains("start:upper-test") && events.Contains("done:upper-test"),
                        string.Join(",", events));

                    stack.StopProfile("upper-test", 0.05f);
                    stack.Update(0.2f, db);
                    var after = new GaspPoseBuffer(skel.Count);
                    stack.Evaluate(db, null, after);
                    float tAfter = tMixed + 0.2f;
                    if (db.Clips[walk3].Loop)
                        tAfter %= db.Clips[walk3].Length;
                    GaspPoseUtil.SampleClip(db.Clips[walk3], tAfter, skel, refPose, walkScratch);
                    Check("mask.profileFinished", events.Contains("end:upper-test"), string.Join(",", events));
                    Check("mask.layerRemoved", SameTransform(refPose.Local[headN], after.Local[headN]),
                        $"headSame={SameTransform(refPose.Local[headN], after.Local[headN])}");
                    stack.StopAll(0.05f);
                }
            }

            // 5.6b) 全剪辑绑定 + 根位移剥离：Mantle 必须真的在动，且根骨不得把整具骨架搬离 Actor。
            //       实机踩到：只有 Ground 剪辑被绑定，Mantle 通道全部未命中 → 回落 bind 姿态（躺姿、0 骨骼在动）。
            {
                int rootNode = skel.Find("root");
                Check("clip.rootNodeResolved", rootNode >= 0, $"root={rootNode}");

                // 全库不变量：每个非姿态类剪辑都真的有骨骼在动（此前 Air/Traversal 因未绑定是静态 bind 姿态）。
                // AimOffset / Pose 是按定义只有单一姿态的静态剪辑，允许不动；其余类别必须能采样出变化。
                // 采样点取 0/25%/50%/75%：部分转身剪辑（如 Idle_turn_right）只在开头 0.5s 有动作，
                // 只看 0 与中点会误判成静态。
                int staticClips = 0; string firstStatic = "";
                var staticByTag = new Dictionary<GaspClipTag, List<string>>();
                var pA = new GaspPoseBuffer(skel.Count);
                var pB = new GaspPoseBuffer(skel.Count);
                var scAll = new float[Math.Max(db.MaxStride, 1)];
                foreach (var cAll in db.Clips)
                {
                    bool animated = false;
                    if (cAll.Length > 0f)
                    {
                        GaspPoseUtil.SampleClip(cAll, 0f, skel, pA, scAll);
                        for (int k = 1; k <= 3 && !animated; k++)
                        {
                            GaspPoseUtil.SampleClip(cAll, cAll.Length * (k * 0.25f), skel, pB, scAll);
                            for (int bi = 0; bi < skel.Count; bi++)
                            {
                                float dt2 = (pA.Local[bi].Translation - pB.Local[bi].Translation).Length;
                                float dq = Math.Abs(Quaternion.Dot(pA.Local[bi].Orientation, pB.Local[bi].Orientation));
                                float dqAng = 2f * (float)Math.Acos(Mathf.Clamp(dq, -1f, 1f)) * Mathf.RadiansToDegrees;
                                if (Math.Max(dt2, dqAng) > 0.1f) { animated = true; break; }
                            }
                        }
                    }
                    if (!animated)
                    {
                        if (!staticByTag.TryGetValue(cAll.Tag, out var lst)) { lst = new List<string>(); staticByTag[cAll.Tag] = lst; }
                        lst.Add(cAll.Name);
                        if (cAll.Tag != GaspClipTag.AimOffset && cAll.Tag != GaspClipTag.Pose)
                        {
                            staticClips++;
                            if (firstStatic.Length == 0) firstStatic = cAll.Name;
                        }
                    }
                }
                var tagParts = new List<string>();
                foreach (var kv in staticByTag)
                {
                    int shown = kv.Value.Count < 6 ? kv.Value.Count : 6;
                    string names = string.Join(",", kv.Value.GetRange(0, shown));
                    tagParts.Add($"{kv.Key}={kv.Value.Count}[" + names + (kv.Value.Count > shown ? ",..." : "") + "]");
                }
                tagParts.Sort(StringComparer.Ordinal);
                string tagDetail = string.Join(";", tagParts);
                Check("clip.allClipsAnimate", staticClips == 0, $"staticMoving={staticClips} first='{firstStatic}' staticTotal={tagDetail}");

                int mantleIdx = FindClip(db, "GASP_Mantle_1m_LH");
                Check("clip.mantleExists", mantleIdx >= 0);
                if (mantleIdx >= 0)
                {
                    var cc = db.Clips[mantleIdx];
                    // ik_* 只在源绑定里存在（Ada 骨架没有这些 IK 助手骨），未命中是预期的；
                    // 其余任何未命中都说明"按名绑定失效"，会让整段剪辑静默回落到 bind 姿态。
                    int unbound = 0, unboundNonIk = 0;
                    string firstUnbound = "", firstNonIk = "";
                    for (int i = 0; i < cc.Channels.Length; i++)
                    {
                        if (cc.Channels[i].NodeIndex < 0)
                        {
                            unbound++;
                            if (firstUnbound.Length == 0)
                                firstUnbound = cc.Channels[i].Name;
                            if (!cc.Channels[i].Name.StartsWith("ik_", StringComparison.OrdinalIgnoreCase))
                            {
                                unboundNonIk++;
                                if (firstNonIk.Length == 0)
                                    firstNonIk = cc.Channels[i].Name;
                            }
                        }
                    }
                    Check("clip.mantleChannelsBound", unboundNonIk == 0,
                        $"channels={cc.Channels.Length} unbound={unbound} nonIk={unboundNonIk} first='{firstUnbound}' firstNonIk='{firstNonIk}'");

                    var poseA = new GaspPoseBuffer(skel.Count);
                    var poseB = new GaspPoseBuffer(skel.Count);
                    var sc2 = new float[Math.Max(db.MaxStride, 1)];
                    GaspPoseUtil.SampleClip(cc, 0f, skel, poseA, sc2);
                    GaspPoseUtil.SampleClip(cc, cc.Length * 0.5f, skel, poseB, sc2);
                    float motion = 0f;
                    int movedBones = 0;
                    for (int bi = 0; bi < skel.Count; bi++)
                    {
                        float dt2 = (poseA.Local[bi].Translation - poseB.Local[bi].Translation).Length;
                        float dq = Math.Abs(Quaternion.Dot(poseA.Local[bi].Orientation, poseB.Local[bi].Orientation));
                        float dqAng = 2f * (float)Math.Acos(Mathf.Clamp(dq, -1f, 1f)) * Mathf.RadiansToDegrees;
                        float m2 = Math.Max(dt2, dqAng);
                        if (m2 > 0.1f) movedBones++;
                        if (m2 > motion) motion = m2;
                    }
                    Check("clip.mantleAnimates", movedBones >= 10,
                        $"movedBones={movedBones}/{skel.Count} maxDelta={motion:F1}(cm|deg)");

                    // 根骨平移必须被剥离（位移权威在 ECS），否则会与翻越计划叠加成双倍位移。
                    var bindRootT = skel.Bind[rootNode].Translation;
                    float maxRootDev = 0f;
                    var pose2 = new GaspPoseBuffer(skel.Count);
                    var loc2 = new Matrix[skel.Count];
                    var cmp2 = new Matrix[skel.Count];
                    string pelvisTraj = "";
                    for (int phase = 0; phase <= 4; phase++)
                    {
                        float tt = cc.Length * phase / 4f;
                        GaspPoseUtil.SampleClip(cc, tt, skel, pose2, sc2);
                        maxRootDev = Math.Max(maxRootDev, (pose2.Local[rootNode].Translation - bindRootT).Length);
                        GaspPoseUtil.ComposeComponent(pose2, skel, loc2, cmp2, true);
                        var pv = cmp2[skel.Pelvis].TranslationVector;
                        pelvisTraj += $" t={tt:F1}:({pv.X:F0},{pv.Y:F0},{pv.Z:F0})";
                        if (phase == 0 || phase == 4)
                            Check($"clip.mantlePelvisUpright{phase}", pv.Y > 70f, $"pelvisY={pv.Y:F0}");
                    }
                    Check("clip.rootTranslationStripped", maxRootDev < 0.01f, $"maxRootDev={maxRootDev:F3}cm");
                    Check("clip.mantlePelvisDiag", true, pelvisTraj);
                }
            }

            // 5.6a) 待机候选：SecondaryMotion 是否全身直立、首尾是否闭合（可循环）。
            {
                int si = FindClip(db, "M_Neutral_Stand_Idle_Loop");
                Check("idle.secondaryExists", si >= 0);
                if (si >= 0)
                {
                    var ic = db.Clips[si];
                    var ip = new GaspPoseBuffer(skel.Count);
                    var isc = new float[Math.Max(db.MaxStride, 1)];
                    var il = new Matrix[skel.Count];
                    var iw = new Matrix[skel.Count];
                    GaspPoseUtil.SampleClip(ic, 0f, skel, ip, isc);
                    GaspPoseUtil.ComposeComponent(ip, skel, il, iw, true);
                    var p0 = iw[skel.Pelvis].TranslationVector;
                    var f0 = iw[skel.FootL].TranslationVector;
                    GaspPoseUtil.SampleClip(ic, ic.Length, skel, ip, isc);
                    GaspPoseUtil.ComposeComponent(ip, skel, il, iw, true);
                    var p1 = iw[skel.Pelvis].TranslationVector;
                    float loopGap = (p1 - p0).Length;
                    Check("idle.secondaryUpright", p0.Y > 80f && f0.Y < 20f,
                        $"pelvisY={p0.Y:F0} footLY={f0.Y:F0}");
                    Check("idle.secondaryLoopable", ic.Loop && loopGap < 2f,
                        $"loop={ic.Loop} pelvisGap={loopGap:F1}cm");
                    Check("idle.secondaryDiag", true,
                        $"len={ic.Length:F2} pelvis0=({p0.X:F0},{p0.Y:F0},{p0.Z:F0}) pelvisEnd=({p1.X:F0},{p1.Y:F0},{p1.Z:F0})");
                }
            }

            // 5.6) 全剪辑姿态健全性：局部平移/缩放有限、四元数归一、组件空间点到骨盆的距离有界。
            //      实机里 Mantle 后角色呈"炸开"状，先用离线数据回答"是剪辑本身坏了还是运行期接线/蒙皮"。
            {
                var poseBuf = new GaspPoseBuffer(skel.Count);
                var scratch = new float[Math.Max(db.MaxStride, 1)];
                var localM = new Matrix[skel.Count];
                var compM = new Matrix[skel.Count];
                float worst = 0f, worstScale = 0f, worstQuat = 0f, worstExtent = 0f;
                string worstClip = "", worstQuatClip = "";
                foreach (var clip in db.Clips)
                {
                    for (int phase = 0; phase < 3; phase++)
                    {
                        float t = clip.Length * phase / 3f;
                        GaspPoseUtil.SampleClip(clip, t, skel, poseBuf, scratch);
                        for (int i = 0; i < skel.Count; i++)
                        {
                            var tr = poseBuf.Local[i];
                            float len = (float)Math.Sqrt(
                                tr.Translation.X * tr.Translation.X
                                + tr.Translation.Y * tr.Translation.Y
                                + tr.Translation.Z * tr.Translation.Z);
                            if (len > worst) { worst = len; worstClip = clip.Name; }
                            float scaleErr = Math.Max(
                                Math.Abs(tr.Scale.X - 1f),
                                Math.Max(Math.Abs(tr.Scale.Y - 1f), Math.Abs(tr.Scale.Z - 1f)));
                            if (scaleErr > worstScale) worstScale = scaleErr;
                            float qlen = (float)Math.Sqrt(
                                tr.Orientation.X * tr.Orientation.X + tr.Orientation.Y * tr.Orientation.Y
                                + tr.Orientation.Z * tr.Orientation.Z + tr.Orientation.W * tr.Orientation.W);
                            float qerr = Math.Abs(qlen - 1f);
                            if (qerr > worstQuat) { worstQuat = qerr; worstQuatClip = clip.Name; }
                        }

                        GaspPoseUtil.ComposeComponent(poseBuf, skel, localM, compM, true);
                        var pelvis = compM[skel.Pelvis].TranslationVector;
                        for (int i = 0; i < skel.Count; i++)
                        {
                            var p = compM[i].TranslationVector;
                            float d = (p - pelvis).Length;
                            if (!IsFinite(p) || d > worstExtent) worstExtent = d;
                        }
                    }
                }
                Check("pose.localTranslationBounded", worst <= 300f,
                    $"worst={worst:F1}cm clip={worstClip}");
                Check("pose.scaleBounded", worstScale <= 0.15f, $"worstScaleErr={worstScale:F3}");
                Check("pose.quaternionNormalized", worstQuat <= 0.01f,
                    $"worstQuatErr={worstQuat:F4} clip={worstQuatClip}");
                Check("pose.extentBounded", worstExtent <= 400f, $"worstExtent={worstExtent:F1}cm");
            }

            // 5.7) 脚掌对齐地面：脚底法线（Ada 脚骨局部 X 轴）对齐地面、平移保持、最大倾角钳制。
            {
                int ci = FindClip(db, "M_Neutral_Walk_Loop_F");
                if (ci >= 0 && skel.FootL >= 0)
                {
                    var clip = db.Clips[ci];
                    var pose = new GaspPoseBuffer(skel.Count);
                    var sc = new float[Math.Max(db.MaxStride, 1)];
                    var local = new Matrix[skel.Count];
                    var comp = new Matrix[skel.Count];
                    GaspPoseUtil.SampleClip(clip, clip.Length * 0.2f, skel, pose, sc);
                    GaspPoseUtil.ComposeComponent(pose, skel, local, comp, true);

                    int foot = skel.FootL;
                    int ball = skel.BallL;
                    Vector3 footPos0 = comp[foot].TranslationVector;
                    float footBall0 = ball >= 0 ? (comp[ball].TranslationVector - footPos0).Length : 0f;
                    Matrix rot0 = comp[foot]; rot0.M41 = rot0.M42 = rot0.M43 = 0f;
                    Vector3 up0 = Vector3.Transform(Vector3.Right, rot0).Normalized;

                    // 平地：脚底法线应摆到正上方（超过上限时按上限留残差）。
                    float flatDeg = Mathf.Acos(Mathf.Clamp(Vector3.Dot(up0, Vector3.Up), -1f, 1f)) * Mathf.RadiansToDegrees;
                    float flatApplied = GaspLegSolver.AlignFootToGround(comp, skel, foot, Vector3.Up, 30f);
                    Matrix rot1 = comp[foot]; rot1.M41 = rot1.M42 = rot1.M43 = 0f;
                    Vector3 up1 = Vector3.Transform(Vector3.Right, rot1).Normalized;
                    float flatResidual = Mathf.Max(0f, flatDeg - 30f);
                    Check("footalign.flat",
                        Mathf.Abs(flatApplied - Mathf.Min(flatDeg, 30f)) < 0.5f
                        && Vector3.Dot(up1, Vector3.Up) > Mathf.Cos((flatResidual + 0.5f) * Mathf.DegreesToRadians),
                        $"before={flatDeg:F1}deg applied={flatApplied:F1} dot={Vector3.Dot(up1, Vector3.Up):F4}");

                    // 目标法线 = 当前脚底法线绕水平轴倾斜 20°：应精确走到目标。
                    Vector3 tiltAxis = Vector3.Cross(up0, Vector3.Forward);
                    if (tiltAxis.LengthSquared < 1e-4f)
                        tiltAxis = Vector3.Cross(up0, Vector3.Right);
                    tiltAxis.Normalize();
                    Vector3 normal20 = Vector3.Transform(up0, Quaternion.RotationAxis(tiltAxis, 20f * Mathf.DegreesToRadians)).Normalized;
                    var comp2 = new Matrix[skel.Count];
                    var local2 = new Matrix[skel.Count];
                    GaspPoseUtil.SampleClip(clip, clip.Length * 0.2f, skel, pose, sc);
                    GaspPoseUtil.ComposeComponent(pose, skel, local2, comp2, true);
                    float applied = GaspLegSolver.AlignFootToGround(comp2, skel, foot, normal20, 30f);
                    Vector3 footPos2 = comp2[foot].TranslationVector;
                    Matrix rot2 = comp2[foot]; rot2.M41 = rot2.M42 = rot2.M43 = 0f;
                    Vector3 up2 = Vector3.Transform(Vector3.Right, rot2).Normalized;
                    float footBall2 = ball >= 0 ? (comp2[ball].TranslationVector - footPos2).Length : 0f;
                    Check("footalign.align", Mathf.Abs(applied - 20f) < 1f && Vector3.Dot(up2, normal20) > 0.999f,
                        $"applied={applied:F1} dot={Vector3.Dot(up2, normal20):F3}");
                    Check("footalign.translation", (footPos2 - footPos0).Length < 0.05f,
                        $"d={(footPos2 - footPos0).Length:F3}");
                    Check("footalign.childFollow", ball < 0 || Mathf.Abs(footBall2 - footBall0) < 0.2f,
                        $"footBall {footBall0:F2}->{footBall2:F2}");

                    Vector3 normal80 = Vector3.Transform(up0, Quaternion.RotationAxis(tiltAxis, 80f * Mathf.DegreesToRadians)).Normalized;
                    var comp3 = new Matrix[skel.Count];
                    var local3 = new Matrix[skel.Count];
                    GaspPoseUtil.SampleClip(clip, clip.Length * 0.2f, skel, pose, sc);
                    GaspPoseUtil.ComposeComponent(pose, skel, local3, comp3, true);
                    float appliedClamp = GaspLegSolver.AlignFootToGround(comp3, skel, foot, normal80, 30f);
                    Matrix rot3 = comp3[foot]; rot3.M41 = rot3.M42 = rot3.M43 = 0f;
                    Vector3 up3 = Vector3.Transform(Vector3.Right, rot3).Normalized;
                    float tilt = Mathf.Acos(Mathf.Clamp(Vector3.Dot(up0, up3), -1f, 1f)) * Mathf.RadiansToDegrees;
                    Check("footalign.clamp", Mathf.Abs(appliedClamp - 30f) < 1f && Mathf.Abs(tilt - 30f) < 2f,
                        $"applied={appliedClamp:F1} tilt={tilt:F1}");
                }
            }

            // 6) Traversal 核心：选库、运动扭曲、状态机/冷却。
            {
                var tc = new GaspTraversalController { Database = db };
                var ledge = new GaspLedgeInfo
                {
                    Found = true,
                    WallPoint = new Vector3(0, 80, 300),
                    TopPoint = new Vector3(0, 100, 300),
                    WallNormal = new Vector3(0, 0, -1),
                    Height = 100f,
                    Side = 0,
                };
                int clipL = GaspTraversalSelector.Select(db, ledge, out string reasonL);
                Check("traversal.select1mL", clipL >= 0 && db.Clips[clipL].Name.Contains("Mantle_1m_LH"),
                    reasonL ?? (clipL >= 0 ? db.Clips[clipL].Name : "<none>"));
                var ledgeR = ledge; ledgeR.Side = 1;
                int clipR = GaspTraversalSelector.Select(db, ledgeR, out _);
                Check("traversal.select1mR", clipR >= 0 && db.Clips[clipR].Name.Contains("Mantle_1m_RH"),
                    clipR >= 0 ? db.Clips[clipR].Name : "<none>");
                var ledge2 = ledge; ledge2.Height = 180f;
                int clip2 = GaspTraversalSelector.Select(db, ledge2, out _);
                Check("traversal.select2m", clip2 >= 0 && db.Clips[clip2].Name.Contains("Mantle_2m"),
                    clip2 >= 0 ? db.Clips[clip2].Name : "<none>");
                var ledgeLow = ledge; ledgeLow.Height = 30f;
                var ledgeHigh = ledge; ledgeHigh.Height = 250f;
                var tcRange = new GaspTraversalController { Database = db };
                bool lowRejected = !tcRange.TryStart(ledgeLow, Vector3.Zero, Quaternion.Identity, 0f);
                bool highRejected = !tcRange.TryStart(ledgeHigh, Vector3.Zero, Quaternion.Identity, 0f);
                Check("traversal.rejectHeights", lowRejected && highRejected,
                    $"low={tcRange.LastReason}");

                bool started = tc.TryStart(ledge, Vector3.Zero, Quaternion.Identity, 0f);
                Check("traversal.start", started && tc.Active && tc.Plan != null,
                    tc.LastReason);
                float half = tc.Plan != null ? tc.Plan.Duration * 0.5f : 0.5f;
                tc.Tick(half);
                Vector3 mid = tc.CurrentPosition;
                float lineY = Mathf.Lerp(0f, 100f, 0.5f);
                Check("traversal.arc", tc.Active && mid.Y > lineY + 1f && mid.Z > 0f && mid.Z < 345f,
                    $"mid=({mid.X:F0},{mid.Y:F0},{mid.Z:F0})");
                tc.Tick(half + 0.1f);
                Check("traversal.finish", !tc.Active && tc.FinishCount == 1 && tc.Plan != null);
                Vector3 end = tc.Plan != null ? tc.Plan.EndPosition : Vector3.Zero;
                Check("traversal.end", Mathf.Abs(end.Y - 100f) < 0.1f && Mathf.Abs(end.Z - 345f) < 0.5f,
                    $"end=({end.X:F0},{end.Y:F0},{end.Z:F0})");
                bool restartBlocked = !tc.TryStart(ledge, Vector3.Zero, Quaternion.Identity, 1f);
                Check("traversal.cooldown", restartBlocked);
                tc.Tick(0.5f);
                bool restartOk = tc.TryStart(ledge, Vector3.Zero, Quaternion.Identity, 2f);
                Check("traversal.restart", restartOk, tc.LastReason);

                // 取消后冷却必须能自然衰减：Driver 曾在非 Active 时直接 return，
                // 导致 Tick 不跑、cooldown 永远停在 0.4s —— 一次取消把翻越永久锁死（实机 30 次重试全拒）。
                tc.Cancel();
                bool afterCancelBlocked = !tc.TryStart(ledge, Vector3.Zero, Quaternion.Identity, 3f);
                tc.Tick(0.2f);
                bool afterHalfBlocked = !tc.TryStart(ledge, Vector3.Zero, Quaternion.Identity, 3.2f);
                tc.Tick(0.3f);
                bool afterDecayOk = tc.TryStart(ledge, Vector3.Zero, Quaternion.Identity, 3.5f);
                Check("traversal.cooldownDecay",
                    afterCancelBlocked && afterHalfBlocked && afterDecayOk,
                    $"blocked={afterCancelBlocked} half={afterHalfBlocked} ok={afterDecayOk} reason={tc.LastReason}");
                tc.Cancel();

                // UE5 GASP Traversal 全动作族：Mantle/Vault/Hurdle/Climb/Catch 自动分类与剪辑匹配。
                var lHurdle = ledge; lHurdle.Height = 70f; lHurdle.Side = 0;
                GaspTraversalClassifier.Classify(ref lHurdle, 400f, true, 200f, 400f, 600f);
                int cHurdle = GaspTraversalSelector.Select(db, lHurdle, out _);
                var lVault = ledge; lVault.Height = 100f; lVault.Side = 0;
                GaspTraversalClassifier.Classify(ref lVault, 400f, true, 200f, 400f, 600f);
                int cVault = GaspTraversalSelector.Select(db, lVault, out _);
                var lMantle = ledge; lMantle.Height = 100f; lMantle.Side = 0;
                GaspTraversalClassifier.Classify(ref lMantle, 0f, true);
                int cMantle = GaspTraversalSelector.Select(db, lMantle, out _);
                var lClimb = ledge; lClimb.Height = 230f;
                GaspTraversalClassifier.Classify(ref lClimb, 0f, true);
                int cClimb = GaspTraversalSelector.Select(db, lClimb, out _);
                var lCatch = ledge; lCatch.Height = 100f;
                GaspTraversalClassifier.Classify(ref lCatch, 0f, false);
                int cCatch = GaspTraversalSelector.Select(db, lCatch, out _);
                string nH = cHurdle >= 0 ? db.Clips[cHurdle].Name : "none";
                string nV = cVault >= 0 ? db.Clips[cVault].Name : "none";
                string nM = cMantle >= 0 ? db.Clips[cMantle].Name : "none";
                string nC = cClimb >= 0 ? db.Clips[cClimb].Name : "none";
                string nCh = cCatch >= 0 ? db.Clips[cCatch].Name : "none";
                bool actionsOk = lHurdle.Action == (byte)GaspTraversalAction.Hurdle && nH.Contains("Hurdle_1_0_run") &&
                                 lVault.Action == (byte)GaspTraversalAction.Vault && nV.Contains("Vault_1_0_run") &&
                                 lMantle.Action == (byte)GaspTraversalAction.Mantle && nM.Contains("Mantle_1m_LH") &&
                                 lClimb.Action == (byte)GaspTraversalAction.Climb && nC.Contains("Climb_Start_2_5") &&
                                 lCatch.Action == (byte)GaspTraversalAction.Catch && nCh.Contains("Catch_");
                Check("traversal.actions", actionsOk, $"hurdle={nH} vault={nV} mantle={nM} climb={nC} catch={nCh}");

                // distance_from_ledge 曲线做运动扭曲：25% 时间点的空间进度应偏离纯 smoothstep。
                var tcDetail = new GaspTraversalController { Database = db };
                tcDetail.Settings.MaxHeight = 250f;
                bool startedDetail = tcDetail.TryStart(lHurdle, Vector3.Zero, Quaternion.Identity, 10f);
                float warped = -1f, smooth = Mathf.SmoothStep(0f, 1f, 0.25f);
                if (startedDetail && tcDetail.Plan != null)
                {
                    tcDetail.Plan.Elapsed = tcDetail.Plan.Duration * 0.25f;
                    warped = tcDetail.Plan.EvaluateWarpedAlpha();
                }
                Check("traversal.distanceWarp",
                    startedDetail && tcDetail.Plan != null && tcDetail.Plan.DistanceCurve != null &&
                    tcDetail.Plan.DistanceCurve.Length > 2 && Mathf.Abs(warped - smooth) > 0.02f,
                    $"clip={tcDetail.Plan?.ClipName} curve={(tcDetail.Plan?.DistanceCurve?.Length ?? 0)} warped={warped:F3} smooth={smooth:F3}");

                // UE GASP Traversal 忠实复刻：CHT_TraversalAnims 通用 Chooser（嵌套 Hurdles/Mantles/Vaults）+ Montage 元数据。
                {
                    var chooser = db.FindTraversalChooser(null);
                    bool tablesOk = db.TraversalChoosers.Count == 4 && chooser != null && chooser.Name == "CHT_TraversalAnims" &&
                                    db.FindTraversalChooser("Hurdles") != null &&
                                    db.FindTraversalChooser("Mantles") != null &&
                                    db.FindTraversalChooser("Vaults") != null;
                    Check("traversalCht.loaded", tablesOk,
                        $"tables={db.TraversalChoosers.Count} root={chooser?.Name}");

                    GaspTraversalChooserContext ctx = new GaspTraversalChooserContext
                    {
                        HasFrontLedge = true, HasBackLedge = true, HasBackFloor = true,
                        ObstacleHeight = 80f, ObstacleDepth = 42f, BackLedgeHeight = 80f,
                        MovementMode = 1, Gait = 0, Speed = 0f,
                    };
                    var hurdlePick = new List<string>();
                    var hurdleCtx = GaspTraversalChooserEvaluator.EvaluateDetailed(db, chooser, ctx, hurdlePick);
                    Check("traversalCht.hurdle",
                        hurdleCtx.ActionType == 1 && hurdlePick.Exists(n => n.Contains("Hurdle_1_0_stand_F_V2_Rfoot")),
                        $"action={hurdleCtx.ActionType} montages=[{string.Join(",", hurdlePick)}]");

                    var mantleCtx = ctx;
                    mantleCtx.HasBackFloor = false; mantleCtx.HasBackLedge = false;
                    mantleCtx.ObstacleDepth = 120f; mantleCtx.ObstacleHeight = 100f; mantleCtx.Speed = 0f;
                    var mantlePick = new List<string>();
                    var mantleRes = GaspTraversalChooserEvaluator.EvaluateDetailed(db, chooser, mantleCtx, mantlePick);
                    Check("traversalCht.mantleDeep",
                        mantleRes.ActionType == 3 && mantlePick.Exists(n => n.Contains("Mantle_1_0_stand_F_")),
                        $"action={mantleRes.ActionType} montages=[{string.Join(",", mantlePick)}]");

                    var climbCtx = mantleCtx;
                    climbCtx.ObstacleHeight = 220f;
                    var climbPick = new List<string>();
                    var climbRes = GaspTraversalChooserEvaluator.EvaluateDetailed(db, chooser, climbCtx, climbPick);
                    Check("traversalCht.climb",
                        climbRes.ActionType == 3 && climbPick.Exists(n => n.Contains("Climb_Start_2_5_stand_F_")),
                        $"action={climbRes.ActionType} montages=[{string.Join(",", climbPick)}]");

                    var vaultCtx = ctx;
                    vaultCtx.HasBackFloor = false; vaultCtx.HasBackLedge = true;
                    vaultCtx.ObstacleDepth = 40f; vaultCtx.ObstacleHeight = 100f; vaultCtx.Speed = 0f;
                    var vaultPick = new List<string>();
                    var vaultRes = GaspTraversalChooserEvaluator.EvaluateDetailed(db, chooser, vaultCtx, vaultPick);
                    Check("traversalCht.vault",
                        vaultRes.ActionType == 2 && vaultPick.Exists(n => n.Contains("Vault_1_0_stand_F_Lfoot")),
                        $"action={vaultRes.ActionType} montages=[{string.Join(",", vaultPick)}]");

                    var hurdleMontage = db.FindMontage("AM_M_Neutral_Traversal_Hurdle_1_0_stand_F_V2_Rfoot");
                    var runHurdle = db.FindMontage("AM_M_Neutral_Traversal_Hurdle_1_0_run_F_Lfoot");
                    bool montageOk = hurdleMontage != null && hurdleMontage.HasWarpTarget("FrontLedge") &&
                                     hurdleMontage.HasWarpTarget("BackLedge") && hurdleMontage.HasWarpTarget("BackFloor") &&
                                     runHurdle != null && runHurdle.FindCurve("MovingTraversal") != null;
                    Check("traversalMontage.metadata", montageOk,
                        $"m={hurdleMontage?.Name} warps={hurdleMontage?.WarpWindows.Count} curves={(runHurdle?.Curves.Count ?? 0)}");

                    // Chooser 驱动完整计划：80cm 薄障碍 → Hurdle，落到障碍后方地面，弧高越过障碍。
                    var tcChooser = new GaspTraversalController { Database = db };
                    tcChooser.Settings.MaxHeight = 250f;
                    const float frontZ = 90f;
                    var thinLedge = new GaspLedgeInfo
                    {
                        Found = true,
                        WallPoint = new Vector3(0f, 40f, frontZ),
                        TopPoint = new Vector3(0f, 80f, frontZ + 12f),
                        WallNormal = new Vector3(0f, 0f, -1f),
                        Height = 80f,
                        Side = 1,
                        HasFrontLedge = true,
                        FrontLedgeLocation = new Vector3(0f, 80f, frontZ),
                        FrontLedgeNormal = new Vector3(0f, 0f, -1f),
                        HasBackLedge = true,
                        BackLedgeLocation = new Vector3(0f, 80f, frontZ + 42f),
                        BackLedgeNormal = new Vector3(0f, 0f, 1f),
                        HasBackFloor = true,
                        BackFloorLocation = new Vector3(0f, 0f, frontZ + 74f),
                        ObstacleDepth = 42f,
                        BackLedgeHeight = 80f,
                        MovementMode = 1,
                        PlanarSpeed = 0f,
                    };
                    bool startedChooser = tcChooser.TryStart(thinLedge, Vector3.Zero, Quaternion.Identity, 20f, -1f, 0f, true);
                    var cplan = tcChooser.Plan;
                    bool chooserPlanOk = startedChooser && cplan != null && cplan.FromChooser && cplan.ChooserAction == 1 &&
                                         cplan.Montage != null && cplan.Montage.Name.Contains("Hurdle_1_0_stand_F_V2") &&
                                         cplan.ArcHeight >= 90f && Mathf.Abs(cplan.EndPosition.Y) < 0.1f && cplan.EndPosition.Z > 200f &&
                                         cplan.HasWarpFrontLedge && cplan.HasWarpBackLedge && cplan.HasWarpBackFloor &&
                                         Mathf.Abs(cplan.WarpBackFloorPosition.Y) < 0.1f && cplan.WarpBackFloorTime > 0f;
                    Check("traversalChooser.plan", chooserPlanOk,
                        $"started={startedChooser} montage={cplan?.MontageName} action={cplan?.ChooserAction}/{cplan?.ActionName} "
                        + $"arc={cplan?.ArcHeight:F0} end=({cplan?.EndPosition.X:F0},{cplan?.EndPosition.Y:F0},{cplan?.EndPosition.Z:F0}) "
                        + $"warps={cplan?.HasWarpFrontLedge}/{cplan?.HasWarpBackLedge}/{cplan?.HasWarpBackFloor}@{cplan?.WarpBackFloorTime:F2} reason={tcChooser.LastReason}");

                    // Vault 无后方地面：参考 OnCompleted 进入 Falling，应越过薄障碍后缘落到起跳脚高附近（不吸附顶面）。
                    var vaultLedge = thinLedge;
                    vaultLedge.HasBackFloor = false;
                    vaultLedge.BackFloorLocation = Vector3.Zero;
                    vaultLedge.BackLedgeHeight = 0f;
                    var tcVault = new GaspTraversalController { Database = db };
                    tcVault.Settings.MaxHeight = 250f;
                    bool startedVault = tcVault.TryStart(vaultLedge, Vector3.Zero, Quaternion.Identity, 30f, -1f, 0f, true);
                    var vplan = tcVault.Plan;
                    bool vaultPlanOk = startedVault && vplan != null && vplan.FromChooser && vplan.ChooserAction == 2 &&
                                       vplan.ActionName == "Vault" && vplan.Montage != null && vplan.Montage.Name.Contains("Vault_1_0") &&
                                       Mathf.Abs(vplan.EndPosition.Y) < 0.1f &&
                                       vplan.EndPosition.Z > vaultLedge.BackLedgeLocation.Z &&
                                       vplan.HasWarpFrontLedge && vplan.HasWarpBackLedge && !vplan.HasWarpBackFloor;
                    Check("traversalChooser.vaultPlan", vaultPlanOk,
                        $"started={startedVault} montage={vplan?.MontageName} action={vplan?.ChooserAction}/{vplan?.ActionName} "
                        + $"arc={vplan?.ArcHeight:F0} end=({vplan?.EndPosition.X:F0},{vplan?.EndPosition.Y:F0},{vplan?.EndPosition.Z:F0}) "
                        + $"backLedgeZ={vaultLedge.BackLedgeLocation.Z:F0} reason={tcVault.LastReason}");

                    // 攀爬高窄墙（Climb_Start_2_5）：动作段必须播到 BlendOut 结束（含抬腿跨上），
                    // 起点不被根运动对齐裁掉（t0=0），弧高只做小弧（不出现高过顶面的“电梯”轨迹）。
                    var climbLedge = new GaspLedgeInfo
                    {
                        Found = true,
                        WallPoint = new Vector3(0f, 160f, 105f),
                        TopPoint = new Vector3(0f, 230f, 117f),
                        WallNormal = new Vector3(0f, 0f, -1f),
                        Height = 230f,
                        Side = 0,
                        HasFrontLedge = true,
                        FrontLedgeLocation = new Vector3(0f, 230f, 105f),
                        FrontLedgeNormal = new Vector3(0f, 0f, -1f),
                        HasBackLedge = true,
                        BackLedgeLocation = new Vector3(0f, 230f, 145f),
                        BackLedgeNormal = new Vector3(0f, 0f, 1f),
                        HasBackFloor = true,
                        BackFloorLocation = new Vector3(0f, 0f, 177f),
                        ObstacleDepth = 40f,
                        BackLedgeHeight = 230f,
                        MovementMode = 1,
                        PlanarSpeed = 0f,
                    };
                    var tcClimb = new GaspTraversalController { Database = db };
                    tcClimb.Settings.MaxHeight = 250f;
                    bool startedClimb = tcClimb.TryStart(climbLedge, Vector3.Zero, Quaternion.Identity, 50f, -1f, 0f, true);
                    var cp = tcClimb.Plan;
                    float climbBoStart = cp?.Montage != null && cp.Montage.BlendOutWindows.Count > 0
                        ? cp.Montage.BlendOutWindows[0].StartTime : -1f;
                    float climbBoEnd = cp?.Montage != null && cp.Montage.BlendOutWindows.Count > 0
                        ? cp.Montage.BlendOutWindows[0].EndTime : -1f;
                    float peakY = 0f;
                    if (cp != null)
                    {
                        float savedElapsed = cp.Elapsed;
                        for (int i = 0; i <= 100; i++)
                        {
                            cp.Elapsed = cp.Duration * i / 100f;
                            peakY = Mathf.Max(peakY, cp.EvaluatePosition().Y);
                        }
                        cp.Elapsed = savedElapsed;
                    }
                    // 攀爬节奏曲线守护：到顶锚点在收势窗口内启用，且曲线前段抓墙慢起（20% 时间抬升 <15%）。
                    float climbAlphaAt20 = 0f;
                    if (cp != null)
                    {
                        float savedElapsed2 = cp.Elapsed;
                        cp.Elapsed = cp.Duration * 0.2f;
                        climbAlphaAt20 = cp.EvaluateWarpedAlpha();
                        cp.Elapsed = savedElapsed2;
                    }
                    // 跨腿上台→站到台面 连贯 + 起身加速修复（v24/v30）+ 竖直轴修正（v36）：
                    // ①窗口/锚点改用根运动“竖直分量”（源空间 Z）：旧实现误用 Y（前向），walk/run 变体的
                    //   前向位移从 0 秒起就在增长 → 窗口把跑近段 + 落地后跑开段全卷进来，再被 1.15s 上限压缩，
                    //   PlayRate 高达 2.97~3.30x；且到顶锚点被推到 1.0（动画早到顶、身体还在爬）。
                    // ②动作窗口终点 = Montage BlendOut 通知起点（动作真正结束处）+ 0.12s 站定收势，
                    //   起点 = 竖直根运动开始抬升前 0.15s（删掉起手前的静止/走近拖时）；
                    // ③总时长收敛到 TopLandingMaxDuration=1.15s，PlayRate≈1.38（接近原速，不再被压成一团）；
                    // ④到顶锚点≈0.69 = 动画到顶时刻在窗口内的归一化位置，身体与动画同一时刻到顶，前 20% 仍慢起。
                    bool climbPlanOk = startedClimb && cp != null && cp.FromChooser && cp.ChooserAction == 3 &&
                                       cp.ActionName == "Climb" && cp.MontageName.Contains("Climb_Start_2_5_stand_F_Lfoot") &&
                                       cp.MontageStartTime > 0.1f && cp.MontageStartTime < 0.5f && climbBoEnd > 2.0f &&
                                       cp.CurveEndTime > climbBoStart + 0.05f && cp.CurveEndTime < climbBoEnd - 0.1f &&
                                       cp.Duration > 1.1f && cp.Duration < 1.2f &&
                                       cp.PlayRate > 1.25f && cp.PlayRate < 1.5f &&
                                       cp.ArcHeight <= 24f &&
                                       Mathf.Abs(cp.EndPosition.Y - 230f) < 0.1f && cp.EndPosition.Z > 105f && cp.EndPosition.Z < 145f &&
                                       peakY <= cp.EndPosition.Y + 6f &&
                                       cp.RaisedTopOutT > 0.6f && cp.RaisedTopOutT < 0.78f &&
                                       climbAlphaAt20 < 0.15f;
                    Check("traversalChooser.climbPlan", climbPlanOk,
                        $"started={startedClimb} montage={cp?.MontageName} action={cp?.ChooserAction}/{cp?.ActionName} "
                        + $"t0={cp?.MontageStartTime:F2} clipEnd={cp?.CurveEndTime:F2} bo=[{climbBoStart:F2},{climbBoEnd:F2}] dur={cp?.Duration:F2} rate={cp?.PlayRate:F2} "
                        + $"topOut={cp?.RaisedTopOutT:F2} arc={cp?.ArcHeight:F1} peakY={peakY:F0} end=({cp?.EndPosition.X:F0},{cp?.EndPosition.Y:F0},{cp?.EndPosition.Z:F0}) reason={tcClimb.LastReason}");

                    // 竖直根运动剖面（v37）：计划携带的 8 点剖面必须与剪辑窗口内竖直根运动归一化进度一致，
                    // 且本地预测 EvaluatePosition 的 Y 走同一张表（本地 == 权威）。
                    {
                        bool profileOk = cp != null && cp.VerticalProfile != 0UL;
                        float profileMaxErr = 1f;
                        float evalMidY = 0f, expectMidY = 0f;
                        if (profileOk)
                        {
                            var cc = db.Clips[cp.Clip];
                            float spanP = cp.CurveEndTime - cp.MontageStartTime;
                            float zBase = cc.SampleRootMotionSourcePosition(cp.MontageStartTime).Z;
                            float zEnd = cc.SampleRootMotionSourcePosition(cp.CurveEndTime).Z;
                            float zRise = zEnd - zBase;
                            profileOk = zRise > 5f
                                     && Mathf.Abs(GaspTraversalPlan.SampleProfile(cp.VerticalProfile, 0f)) < 1e-4f
                                     && Mathf.Abs(GaspTraversalPlan.SampleProfile(cp.VerticalProfile, 1f) - 1f) < 1e-4f;
                            float lastV = -1f;
                            profileMaxErr = 0f;
                            for (int i = 0; i < 8; i++)
                            {
                                float t = i / 7f;
                                float v = GaspTraversalPlan.SampleProfile(cp.VerticalProfile, t);
                                float ct = cp.MontageStartTime + spanP * t;
                                float expectV = Mathf.Clamp((cc.SampleRootMotionSourcePosition(ct).Z - zBase) / zRise, 0f, 1f);
                                profileMaxErr = Mathf.Max(profileMaxErr, Mathf.Abs(v - expectV));
                                if (v < lastV - 1e-4f) profileOk = false;
                                lastV = v;
                            }
                            profileOk = profileOk && profileMaxErr < 0.02f;
                            float savedE = cp.Elapsed;
                            cp.Elapsed = cp.Duration * 0.5f;
                            evalMidY = cp.EvaluatePosition().Y;
                            cp.Elapsed = savedE;
                            float vMid = GaspTraversalPlan.SampleProfile(cp.VerticalProfile, 0.5f);
                            float arcMid = cp.ArcProfile != 0UL
                                ? cp.ArcHeight * GaspTraversalPlan.SampleProfile(cp.ArcProfile, 0.5f)
                                : cp.ArcHeight * Mathf.Sin(0.5f * Mathf.Pi);
                            expectMidY = cp.StartPosition.Y + (cp.EndPosition.Y - cp.StartPosition.Y) * vMid + arcMid;
                            profileOk = profileOk && Mathf.Abs(evalMidY - expectMidY) < 0.05f;
                        }
                        Check("traversal.climbVerticalProfile", profileOk,
                            $"profile=0x{cp?.VerticalProfile:X16} maxErr={profileMaxErr:F3} evalMidY={evalMidY:F1} expect={expectMidY:F1}");
                    }

                    // 平地越障弧剖面（v37）：端点 0、峰 1，且与剪辑窗口内竖直根运动去掉线性基线后的残差形状一致。
                    {
                        bool arcOk = cplan != null;
                        float arcMaxErr = 1f;
                        float residualPeak = 0f;
                        if (cplan != null && cplan.Clip >= 0)
                        {
                            var cc = db.Clips[cplan.Clip];
                            float fwd0 = cc.SampleRootMotionSourcePosition(cplan.MontageStartTime).Y;
                            float fwd1 = cc.SampleRootMotionSourcePosition(cplan.CurveEndTime).Y;
                            float fwdSpan = fwd1 - fwd0;
                            float z0 = cc.SampleRootMotionSourcePosition(cplan.MontageStartTime).Z;
                            float z1 = cc.SampleRootMotionSourcePosition(cplan.CurveEndTime).Z;
                            var res = new float[8];
                            for (int i = 0; i < 8; i++)
                            {
                                float t = i / 7f;
                                float s = GaspTraversalPlan.EaseProgress(t, false);
                                // 与客户端同算法：按前向根运动进度反解剪辑时刻，再取竖直残差。
                                float lo = cplan.MontageStartTime, hi = cplan.CurveEndTime;
                                if (fwdSpan > 5f)
                                {
                                    for (int it = 0; it < 24; it++)
                                    {
                                        float midT = (lo + hi) * 0.5f;
                                        float f = (cc.SampleRootMotionSourcePosition(midT).Y - fwd0) / fwdSpan;
                                        if (f < s) lo = midT; else hi = midT;
                                    }
                                }
                                float ct = (lo + hi) * 0.5f;
                                float lin = z0 + (z1 - z0) * s;
                                res[i] = cc.SampleRootMotionSourcePosition(ct).Z - lin;
                                residualPeak = Mathf.Max(residualPeak, res[i]);
                            }
                            if (residualPeak > 5f)
                            {
                                arcOk = cplan.ArcProfile != 0UL
                                     && Mathf.Abs(GaspTraversalPlan.SampleProfile(cplan.ArcProfile, 0f)) < 1e-4f
                                     && Mathf.Abs(GaspTraversalPlan.SampleProfile(cplan.ArcProfile, 1f)) < 1e-4f;
                                arcMaxErr = 0f;
                                for (int i = 0; i < 8; i++)
                                {
                                    float t = i / 7f;
                                    float expectA = Mathf.Clamp(res[i] / residualPeak, 0f, 1f);
                                    arcMaxErr = Mathf.Max(arcMaxErr, Mathf.Abs(GaspTraversalPlan.SampleProfile(cplan.ArcProfile, t) - expectA));
                                }
                                arcOk = arcOk && arcMaxErr < 0.02f;
                            }
                            else
                            {
                                arcOk = cplan.ArcProfile == 0UL;
                                arcMaxErr = 0f;
                            }
                        }
                        Check("traversal.hurdleArcProfile", arcOk,
                            $"profile=0x{cplan?.ArcProfile:X16} peakResidual={residualPeak:F1}cm maxErr={arcMaxErr:F3} clip={cplan?.ClipName}");
                    }

                    // 翻越外部驱动时间轴（v38）：翻越期间 GaspAnimator 用 SetTraversalClipTime 逐帧写主层时间，
                    // 但必须同时推进权重/惯性衰减（UpdateBlendState）；否则切换瞬间捕获的逐骨偏差永不衰减
                    // （_elapsed 停在 0 → decay 恒 1），整段攀爬被上一帧（站立/行走）偏移扭曲 → 腿脚错位像被拖上去。
                    {
                        int climbClipIdx = FindClip(db, "M_Neutral_Traversal_Climb_Start_2_5_walk_F_Lfoot");
                        int fromClipIdx = FindClip(db, "M_Neutral_Walk_Loop_F");
                        if (climbClipIdx >= 0 && fromClipIdx >= 0)
                        {
                            var stack = new GaspBlendStack();
                            stack.Init(skel, Math.Max(db.MaxStride, 1));
                            stack.InertializationEnabled = true;
                            var outPose = new GaspPoseBuffer(skel.Count);
                            var refPose = new GaspPoseBuffer(skel.Count);
                            var sc = new float[Math.Max(db.MaxStride, 1)];
                            stack.Play(fromClipIdx, 0.2f, true, 0.1f, 0.1f);
                            stack.Update(0.4f, db);
                            stack.Evaluate(db, null, outPose);

                            float t0 = 1.23f, span = 1.86f, dur = 1.15f;
                            stack.Play(climbClipIdx, t0, false, 0.1f, 0.2f);
                            stack.Evaluate(db, null, outPose);
                            bool captured = stack.InertializationActive && stack.InertializedBoneCount > 20;
                            const float dt = 1f / 60f;
                            float elapsed = 0f;
                            for (int f = 0; f < 24; f++) // 0.4s > 0.2s 惯性时长
                            {
                                elapsed += dt;
                                stack.SetMainTime(t0 + span * (elapsed / dur));
                                stack.UpdateBlendState(dt);
                                stack.Evaluate(db, null, outPose);
                            }
                            float curTime = t0 + span * (elapsed / dur);
                            GaspPoseUtil.SampleClip(db.Clips[climbClipIdx], curTime, skel, refPose, sc);
                            float maxErr = 0f, minRot = 1f;
                            for (int bi = 0; bi < skel.Count; bi++)
                            {
                                if (!outPose.Covered[bi] || !refPose.Covered[bi])
                                    continue;
                                float d = (outPose.Local[bi].Translation - refPose.Local[bi].Translation).Length;
                                if (d > maxErr) maxErr = d;
                                float qd = Math.Abs(Quaternion.Dot(Quaternion.Normalize(outPose.Local[bi].Orientation),
                                    Quaternion.Normalize(refPose.Local[bi].Orientation)));
                                if (qd < minRot) minRot = qd;
                            }
                            Check("traversal.blendInertialDecay",
                                captured && !stack.InertializationActive && maxErr < 1e-3f && minRot > 0.9999f
                                && Mathf.Abs(stack.MainTime - curTime) < 1e-5f,
                                $"captured={captured} active={stack.InertializationActive} dT={maxErr:F4}cm rotDot={minRot:F5} mainTime={stack.MainTime:F3}");
                        }
                    }

                    // 跨越空隙（Across，v22）：两段高墙间空隙跳越的运动匹配——
                    // 探测→分类→选库→计划（剪辑根运动轨迹扭曲：水平按落点距离缩放、竖直取剪辑弧剖面）。
                    {
                        var gapLedge = new GaspLedgeInfo
                        {
                            Found = true,
                            Action = (byte)GaspTraversalAction.Across,
                            IsGapCrossing = true,
                            WallPoint = new Vector3(0f, 0f, 300f),
                            TopPoint = new Vector3(0f, 0f, 300f),
                            WallNormal = new Vector3(0f, 0f, -1f),
                            Height = 0f,
                            Side = 0,
                            GapWidth = 160f,
                            GapLandingLocation = new Vector3(0f, 0f, 300f),
                        };
                        GaspTraversalClassifier.Classify(ref gapLedge, 300f, true, 200f, 400f, 600f);
                        byte classified = gapLedge.Action;
                        int acrossL = GaspTraversalSelector.SelectAcross(db, gapLedge, out _);
                        gapLedge.Side = 1;
                        int acrossR = GaspTraversalSelector.SelectAcross(db, gapLedge, out _);
                        string aL = acrossL >= 0 ? db.Clips[acrossL].Name : "none";
                        string aR = acrossR >= 0 ? db.Clips[acrossR].Name : "none";
                        Check("traversal.acrossSelect",
                            classified == (byte)GaspTraversalAction.Across
                            && aL.Contains("Start_Across_Lfoot") && aR.Contains("Start_Across_Rfoot"),
                            $"action={(GaspTraversalAction)classified} left={aL} right={aR}");

                        // 计划：落点 300cm 外同高台面（Side=0），速度 300cm/s。
                        gapLedge.Side = 0;
                        var tcGap = new GaspTraversalController { Database = db };
                        bool startedGap = tcGap.TryStart(gapLedge, Vector3.Zero, Quaternion.Identity, 0f, -1f, 300f, true);
                        var gp = tcGap.Plan;
                        bool gapPlanOk = startedGap && gp != null;
                        float gapProfileErr = 1f;
                        float gapMidFwd = 0f, gapMidUp = 0f, gapExpectUp = 0f;
                        if (gapPlanOk)
                        {
                            var gc = db.Clips[gp.Clip];
                            bool hasRm = GaspTraversalController.FindJumpLandWindow(gc, out float landTime, out float maxUp, out float clipFwd);
                            float travel = 300f;
                            float warpK = Mathf.Clamp(travel / Mathf.Max(clipFwd, 1f), 0.45f, 2.6f);
                            float expectDur = Mathf.Clamp(landTime * warpK, 0.25f, 2.0f);
                            float expectArc = Mathf.Clamp(maxUp * warpK, 0f, 240f);
                            gapPlanOk = hasRm && gp.ActionName == "Across" && gp.ClipName.Contains("Start_Across")
                                && gp.LandOnSupport && Mathf.Abs(gp.EndPosition.Z - 300f) < 0.01f
                                && Mathf.Abs(gp.EndPosition.Y) < 0.01f
                                && Mathf.Abs(gp.Duration - expectDur) < 0.02f
                                && Mathf.Abs(gp.ArcHeight - expectArc) < 0.5f
                                && gp.ArcProfile != 0UL && gp.PlayRate > 0.4f && gp.PlayRate < 2.5f
                                && gp.CurveEndTime > 0.3f && gp.CurveEndTime < 1.2f;
                            float z0 = gc.SampleRootMotionSourcePosition(0f).Z;
                            gapProfileErr = 0f;
                            for (int i = 0; i < 8; i++)
                            {
                                float t = i / 7f;
                                float expect = maxUp > 1f
                                    ? Mathf.Clamp((gc.SampleRootMotionSourcePosition(landTime * t).Z - z0) / maxUp, 0f, 1f)
                                    : Mathf.Sin(Mathf.Pi * t);
                                if (i == 0 || i == 7) expect = 0f;
                                gapProfileErr = Mathf.Max(gapProfileErr, Mathf.Abs(GaspTraversalPlan.SampleProfile(gp.ArcProfile, t) - expect));
                            }
                            gapPlanOk = gapPlanOk && gapProfileErr < 0.02f;

                            // 本地预测中点：水平按 Hermite(1.15/0.75) 走 55%（165cm），竖直为弧剖面中点。
                            gp.Elapsed = gp.Duration * 0.5f;
                            var midPos = gp.EvaluatePosition();
                            gapMidFwd = midPos.Z;
                            gapMidUp = midPos.Y;
                            gapExpectUp = gp.ArcHeight * GaspTraversalPlan.SampleProfile(gp.ArcProfile, 0.5f);
                            gapPlanOk = gapPlanOk && Mathf.Abs(gapMidFwd - 165f) < 1f && Mathf.Abs(gapMidUp - gapExpectUp) < 0.5f;
                        }
                        Check("traversal.acrossPlan", gapPlanOk,
                            $"started={startedGap} clip={gp?.ClipName} dur={gp?.Duration:F2} rate={gp?.PlayRate:F2} arc={gp?.ArcHeight:F0} "
                            + $"curveEnd={gp?.CurveEndTime:F2} midFwd={gapMidFwd:F0} midUp={gapMidUp:F1} expectUp={gapExpectUp:F1} profErr={gapProfileErr:F3} reason={tcGap.LastReason}");

                        // 更远距离 + 高差：600cm 空隙，对岸更低 -150cm / 更高 +150cm，均须生成 Across 计划且中点曲线一致。
                        bool farHeightOk = true;
                        string farHeightDetail = "";
                        foreach (float farY in new[] { -150f, 150f })
                        {
                            var farLedge = new GaspLedgeInfo
                            {
                                Found = true,
                                Action = (byte)GaspTraversalAction.Across,
                                IsGapCrossing = true,
                                WallPoint = new Vector3(0f, farY, 600f),
                                TopPoint = new Vector3(0f, farY, 600f),
                                WallNormal = new Vector3(0f, 0f, -1f),
                                Height = farY,
                                Side = 0,
                                GapWidth = 520f,
                                GapLandingLocation = new Vector3(0f, farY, 600f),
                            };
                            var tcFar = new GaspTraversalController { Database = db };
                            bool startedFar = tcFar.TryStart(farLedge, Vector3.Zero, Quaternion.Identity, 0f, -1f, 300f, true);
                            var fp = tcFar.Plan;
                            bool ok = startedFar && fp != null && fp.ActionName == "Across" && fp.LandOnSupport;
                            float expectDur = 0f, expectArc = 0f, expectFwd = 0f, expectUp = 0f;
                            float actFwd = 0f, actUp = 0f;
                            if (ok)
                            {
                                var fc = db.Clips[fp.Clip];
                                bool hasRm = GaspTraversalController.FindJumpLandWindow(fc, out float landTime, out float maxUp, out float clipFwd);
                                float warpK = Mathf.Clamp(600f / Mathf.Max(clipFwd, 1f), 0.45f, 2.6f);
                                expectDur = Mathf.Clamp(landTime * warpK, 0.25f, 2.0f);
                                expectArc = Mathf.Clamp(maxUp * warpK, 0f, 240f);
                                bool raised = farY - 0f > 10f;
                                float s = GaspTraversalPlan.EaseProgress(0.5f, raised);
                                expectFwd = 600f * s;
                                expectUp = farY * s + fp.ArcHeight * GaspTraversalPlan.SampleProfile(fp.ArcProfile, 0.5f);
                                fp.Elapsed = fp.Duration * 0.5f;
                                var pos = fp.EvaluatePosition();
                                actFwd = pos.Z;
                                actUp = pos.Y;
                                ok = hasRm && fp.ClipName.Contains("Start_Across")
                                    && Mathf.Abs(fp.EndPosition.Z - 600f) < 0.01f
                                    && Mathf.Abs(fp.EndPosition.Y - farY) < 0.01f
                                    && Mathf.Abs(fp.Duration - expectDur) < 0.02f
                                    && Mathf.Abs(fp.ArcHeight - expectArc) < 0.5f
                                    && Mathf.Abs(actFwd - expectFwd) < 1f
                                    && Mathf.Abs(actUp - expectUp) < 0.5f;
                            }
                            farHeightOk = farHeightOk && ok;
                            farHeightDetail += $"[farY={farY:F0} started={startedFar} dur={fp?.Duration:F2}/{expectDur:F2} arc={fp?.ArcHeight:F0}/{expectArc:F0} "
                                + $"midFwd={actFwd:F0}/{expectFwd:F0} midUp={actUp:F1}/{expectUp:F1} reason={tcFar.LastReason}] ";
                        }
                        Check("traversal.acrossPlanFarHeight", farHeightOk, farHeightDetail);
                    }

                    // 翻越节奏（滞涩/滑步修复）：计划时长取 Montage 的 BlendOut 通知起点（动作真正结束处），
                    // 而不是整段 Montage/Length 压到 2s；跑动变体还要把剪辑起点后移到根运动与计划位移匹配处。
                    {
                        var mStand = db.FindMontage("AM_M_Neutral_Traversal_Hurdle_1_0_stand_F_V2_Rfoot");
                        float standEnd = mStand != null && mStand.BlendOutWindows.Count > 0
                            ? mStand.BlendOutWindows[0].StartTime : -1f;
                        Check("traversal.motionEndStand",
                            cplan != null && standEnd > 0.5f && cplan.MontageStartTime < 0.05f
                            && cplan.Duration > standEnd - 0.05f && cplan.Duration < standEnd + 0.35f
                            && cplan.PlayRate > 0.9f && cplan.PlayRate < 1.3f,
                            $"dur={cplan?.Duration:F2} blendOutStart={standEnd:F2} rate={cplan?.PlayRate:F2} start={cplan?.MontageStartTime:F2}");

                        var tcRun = new GaspTraversalController { Database = db };
                        tcRun.Settings.MaxHeight = 250f;
                        bool startedRun = tcRun.TryStart(thinLedge, Vector3.Zero, Quaternion.Identity, 40f, -1f, 500f, true);
                        var rplan = tcRun.Plan;
                        float planTravel = rplan != null
                            ? Mathf.Sqrt((rplan.EndPosition.X - rplan.StartPosition.X) * (rplan.EndPosition.X - rplan.StartPosition.X)
                                       + (rplan.EndPosition.Z - rplan.StartPosition.Z) * (rplan.EndPosition.Z - rplan.StartPosition.Z))
                            : 0f;
                        float rootSpeed = 0f, bodySpeed = 0f;
                        if (startedRun && rplan != null && rplan.Clip >= 0 && rplan.Duration > 0.01f)
                        {
                            var rc = db.Clips[rplan.Clip];
                            if (rc.HasRootMotionTranslation)
                            {
                                float rm0 = rc.SampleRootMotionSourcePosition(rplan.MontageStartTime).Y;
                                float rm1 = rc.SampleRootMotionSourcePosition(rplan.MontageStartTime + rplan.Duration * rplan.PlayRate).Y;
                                rootSpeed = (rm1 - rm0) / rplan.Duration;
                            }
                            bodySpeed = planTravel / rplan.Duration;
                        }
                        float mismatch = rootSpeed > 1f ? Mathf.Abs(rootSpeed - bodySpeed) / rootSpeed : 1f;
                        Check("traversal.rootMotionSync",
                            startedRun && rplan != null && rplan.FromChooser && rplan.MontageStartTime > 0.05f
                            && rplan.Duration >= 0.25f && rplan.Duration < 1.3f
                            && rplan.PlayRate > 0.5f && rplan.PlayRate < 1.6f && mismatch < 0.15f,
                            $"clip={rplan?.ClipName} dur={rplan?.Duration:F2} rate={rplan?.PlayRate:F2} t0={rplan?.MontageStartTime:F2} "
                            + $"travel={planTravel:F0} rootV={rootSpeed:F0} bodyV={bodySpeed:F0} mismatch={mismatch:P0}");

                        // 平地越障速度匹配（v36）：翻越期间位移速度 = 角色真实平面速度。
                        // 旧实现固定 PlayRate=1：位移恒等于剪辑标称根运动速度（run 500 / walk 273cm/s），
                        // 与本作实际速度（奔跑 300 / 走 150 / 冲刺 600）脱节——翻 80cm 栏被甩出 240cm（1.67×），
                        // 落地后又骤降回 300，观感是翻墙瞬间加速前冲 + 落地打滑。现在按 实际/标称 缩放倍率，
                        // 位移与动画同比例缩放，根运动与位移仍严格同步。
                        foreach (float sp in new[] { 300f, 150f, 600f })
                        {
                            var tcSp = new GaspTraversalController { Database = db };
                            tcSp.Settings.MaxHeight = 250f;
                            bool startedSp = tcSp.TryStart(thinLedge, Vector3.Zero, Quaternion.Identity, 60f, -1f, sp, true);
                            var splan = tcSp.Plan;
                            float spTravel = splan != null
                                ? Mathf.Sqrt((splan.EndPosition.X - splan.StartPosition.X) * (splan.EndPosition.X - splan.StartPosition.X)
                                           + (splan.EndPosition.Z - splan.StartPosition.Z) * (splan.EndPosition.Z - splan.StartPosition.Z))
                                : 0f;
                            float spBody = splan != null && splan.Duration > 0.01f ? spTravel / splan.Duration : 0f;
                            float spRoot = 0f;
                            if (startedSp && splan != null && splan.Clip >= 0 && splan.Duration > 0.01f)
                            {
                                var sc = db.Clips[splan.Clip];
                                if (sc.HasRootMotionTranslation)
                                {
                                    float rm0 = sc.SampleRootMotionSourcePosition(splan.MontageStartTime).Y;
                                    float rm1 = sc.SampleRootMotionSourcePosition(splan.MontageStartTime + splan.Duration * splan.PlayRate).Y;
                                    spRoot = (rm1 - rm0) / splan.Duration;
                                }
                            }
                            float spMis = spRoot > 1f ? Mathf.Abs(spRoot - spBody) / spRoot : 1f;
                            Check($"traversal.speedMatch.{sp:F0}",
                                startedSp && splan != null && splan.FromChooser
                                && splan.Duration >= 0.25f && splan.Duration <= 2.0f
                                && splan.PlayRate >= 0.5f && splan.PlayRate <= 1.6f
                                && Mathf.Abs(spBody - sp) / sp < 0.08f && spMis < 0.15f,
                                $"clip={splan?.ClipName} dur={splan?.Duration:F2} rate={splan?.PlayRate:F2} "
                                + $"bodyV={spBody:F0} expect={sp:F0} rootV={spRoot:F0} mismatch={spMis:P0}");
                        }

                        // 高障碍弧高余量（v36）：越障弧高按障碍跨距内最低弧因子反算，
                        // 118cm 高、28cm 深、行程 240cm 时前缘余量不再只有 ~2cm（固定 height+15 的老问题）。
                        {
                            var tallLedge = thinLedge;
                            tallLedge.Height = 118f;
                            tallLedge.ObstacleDepth = 28f;
                            tallLedge.TopPoint = new Vector3(0f, 118f, frontZ + 12f);
                            tallLedge.FrontLedgeLocation = new Vector3(0f, 118f, frontZ);
                            tallLedge.BackLedgeLocation = new Vector3(0f, 118f, frontZ + 28f);
                            tallLedge.BackFloorLocation = new Vector3(0f, 0f, frontZ + 60f);
                            tallLedge.BackLedgeHeight = 118f;
                            var tcTall = new GaspTraversalController { Database = db };
                            tcTall.Settings.MaxHeight = 250f;
                            bool startedTall = tcTall.TryStart(tallLedge, Vector3.Zero, Quaternion.Identity, 80f, -1f, 300f, true);
                            var tplan = tcTall.Plan;
                            float tallClearance = -999f;
                            if (tplan != null && tplan.Duration > 0.01f)
                            {
                                float travel = tplan.EndPosition.Z - tplan.StartPosition.Z;
                                tallClearance = 999f;
                                for (int i = 0; i <= 200; i++)
                                {
                                    float t = i / 200f;
                                    float tt2 = t * t, tt3 = tt2 * t;
                                    float s = 1.15f * (tt3 - 2f * tt2 + t) + (-2f * tt3 + 3f * tt2) + 0.75f * (tt3 - tt2);
                                    float arcFactor = tplan.ArcProfile != 0UL
                                        ? GaspTraversalPlan.SampleProfile(tplan.ArcProfile, t)
                                        : 4f * t * (1f - t);
                                    float z = tplan.StartPosition.Y + (tplan.EndPosition.Y - tplan.StartPosition.Y) * s
                                            + tplan.ArcHeight * arcFactor;
                                    float along = travel * s;
                                    if (along >= frontZ && along <= frontZ + 28f)
                                        tallClearance = Mathf.Min(tallClearance, z - 118f);
                                }
                            }
                            Check("traversal.hurdleClearance",
                                startedTall && tplan != null && tplan.FromChooser && tallClearance >= 7f,
                                $"clip={tplan?.ClipName} arc={tplan?.ArcHeight:F1} travel={tplan?.EndPosition.Z:F0} "
                                + $"minClearance={tallClearance:F1}cm (障碍 118cm 高/28cm 深)");
                        }

                        // 上顶类 walk/run 变体窗口（v36）：窗口按“竖直根运动”相位取，
                        // 不再把跑近/走近段与落地后跑开段卷进来（旧：Climb walk 窗口 3.41s 压到 1.15s → rate 2.97x）。
                        var walkClimbLedge = climbLedge;
                        walkClimbLedge.PlanarSpeed = 150f;
                        var tcWalkClimb = new GaspTraversalController { Database = db };
                        tcWalkClimb.Settings.MaxHeight = 250f;
                        bool startedWalkClimb = tcWalkClimb.TryStart(walkClimbLedge, Vector3.Zero, Quaternion.Identity, 70f, -1f, 150f, true);
                        var wcplan = tcWalkClimb.Plan;
                        Check("traversal.topLandingWalk",
                            startedWalkClimb && wcplan != null && wcplan.FromChooser
                            && wcplan.MontageName.Contains("Climb_Start_2_5_walk_F_Lfoot")
                            && wcplan.MontageStartTime > 0.8f && wcplan.MontageStartTime < 1.5f
                            && wcplan.Duration > 1.0f && wcplan.Duration < 1.25f
                            && wcplan.PlayRate > 1.0f && wcplan.PlayRate < 1.85f
                            && wcplan.RaisedTopOutT > 0.3f && wcplan.RaisedTopOutT < 0.9f,
                            $"clip={wcplan?.ClipName} montage={wcplan?.MontageName} t0={wcplan?.MontageStartTime:F2} "
                            + $"end={wcplan?.CurveEndTime:F2} dur={wcplan?.Duration:F2} rate={wcplan?.PlayRate:F2} topOut={wcplan?.RaisedTopOutT:F2}");
                    }
                }
            }

            // 6b) Orientation Warping：转向角按上半身/下半身分流，strafeScale=0 退化为刚性旋转。
            {
                float total = 0.5f;
                GaspPoseWarp.SplitOrientationWarp(total, 0.35f, 1f, out float upper, out float lower);
                GaspPoseWarp.SplitOrientationWarp(total, 0.35f, 0f, out float upperRigid, out float lowerRigid);
                bool ok = Mathf.Abs(upper - total * 0.35f) < 1e-4f &&
                          Mathf.Abs(upper + lower - total) < 1e-4f &&
                          lower > 0f && Mathf.Abs(upperRigid - total) < 1e-4f &&
                          Mathf.Abs(lowerRigid) < 1e-4f;
                Check("warp.orientationSplit", ok,
                    $"upper={upper:F3} lower={lower:F3} rigid=({upperRigid:F3},{lowerRigid:F3})");
            }

            // 7) PoseSearch Chooser 路由 + 状态机层。
            {
                var sm = new GaspStateMachine();
                var s0 = sm.Tick(new GaspStateInput { Grounded = true });
                var s1 = sm.Tick(new GaspStateInput { Grounded = true, Sliding = true });
                var s2 = sm.Tick(new GaspStateInput { Grounded = true, Crouching = true });
                var s3 = sm.Tick(new GaspStateInput { Grounded = true, Crouching = true, Interaction = true });
                var s4 = sm.Tick(new GaspStateInput { Grounded = true, Ragdoll = true });
                var s5 = sm.Tick(new GaspStateInput { Grounded = false, Ragdoll = true });
                var s6 = sm.Tick(new GaspStateInput { Grounded = false });
                var router = new GaspPoseSearchRouter();
                router.RegisterDatabase(GaspState.Ground, mdb);
                router.RegisterDatabase(GaspState.Crouch, mdb);
                int airClip = router.ChooseFirstClip(db, GaspState.Air, "Fall");
                int ragClip = router.ChooseFirstClip(db, GaspState.Ragdoll, "flail");
                bool ok = s0 == GaspState.Ground && s1 == GaspState.Slide && s2 == GaspState.Crouch &&
                          s3 == GaspState.Interaction && s4 == GaspState.Ragdoll && s5 == GaspState.Ragdoll &&
                          s6 == GaspState.Air && sm.TransitionCount >= 5 &&
                          router.UseMotionMatching(GaspState.Ground) && router.UseMotionMatching(GaspState.Crouch) &&
                          !router.UseMotionMatching(GaspState.Air) && !router.UseMotionMatching(GaspState.Slide) &&
                          router.GetClipTag(GaspState.Air) == GaspClipTag.Air &&
                          router.GetDatabase(GaspState.Crouch) == mdb &&
                          airClip >= 0 && ragClip >= 0;
                Check("chooser.route", ok,
                    $"transitions={sm.TransitionCount} air={airClip} rag={ragClip} current={sm.Current}");
            }

            // 8) Inertialization BlendStack 曲线。
            {
                float i0 = GaspBlendCurves.EvaluateInertial(0f);
                float i1 = GaspBlendCurves.EvaluateInertial(1f);
                float iq = GaspBlendCurves.EvaluateInertial(0.25f);
                float ih = GaspBlendCurves.EvaluateInertial(0.5f);
                float dec = GaspBlendCurves.DecayPoseOffset(0.1f, 0.4f);
                bool ok = Mathf.Abs(i0) < 1e-5f && Mathf.Abs(i1 - 1f) < 1e-5f &&
                          iq > 0.25f && ih > iq && ih < 1f &&
                          dec > 0f && dec < 1f &&
                          Mathf.Abs(GaspBlendCurves.DecayPoseOffset(0f, 0.3f) - 1f) < 1e-5f &&
                          Mathf.Abs(GaspBlendCurves.DecayPoseOffset(0.3f, 0.3f)) < 1e-5f;
                Check("blend.inertial", ok, $"w(0.25)={(iq):F3} w(0.5)={ih:F3} decay={dec:F3}");
            }

            // 9) SmartObject 注册/占用 + 交互 Montage 分段 Chooser。
            {
                var reg = new GaspSmartObjectRegistry();
                var a = new GaspSmartObject { Name = "BenchA", Type = GaspInteractionType.BenchSit, Position = new Vector3(100, 0, 0) };
                var b = new GaspSmartObject { Name = "BenchB", Type = GaspInteractionType.BenchSit, Position = new Vector3(1000, 0, 0) };
                reg.Register(a);
                reg.Register(b);
                var found = reg.FindBest(new Vector3(90, 0, 0), GaspInteractionType.BenchSit, 600f);
                bool reserve1 = reg.TryReserve(a, 1);
                bool reserve2 = reg.TryReserve(a, 2);
                var foundOther = reg.FindBest(new Vector3(90, 0, 0), GaspInteractionType.BenchSit, 600f, 2);
                reg.Release(a, 1);
                var foundAfter = reg.FindBest(new Vector3(90, 0, 0), GaspInteractionType.BenchSit, 600f);
                int into = GaspInteractionChooser.Select(db, GaspInteractionType.BenchSit, GaspInteractionSection.Into, 0, 0);
                int idle = GaspInteractionChooser.Select(db, GaspInteractionType.BenchSit, GaspInteractionSection.IdleLoop);
                int outStand = GaspInteractionChooser.Select(db, GaspInteractionType.BenchSit, GaspInteractionSection.OutStand);
                int outWalk = GaspInteractionChooser.Select(db, GaspInteractionType.BenchSit, GaspInteractionSection.OutWalk);
                int outRun = GaspInteractionChooser.Select(db, GaspInteractionType.BenchSit, GaspInteractionSection.OutRun);
                string nInto = into >= 0 ? db.Clips[into].Name : "none";
                string nIdle = idle >= 0 ? db.Clips[idle].Name : "none";
                bool ok = found == a && reserve1 && !reserve2 && foundOther == null && foundAfter == a &&
                          into >= 0 && nInto.Contains("bench_into") &&
                          idle >= 0 && nIdle.Contains("bench_idle_loop") &&
                          outStand >= 0 && db.Clips[outStand].Name.Contains("bench_out_to_stand") &&
                          outWalk >= 0 && db.Clips[outWalk].Name.Contains("bench_out_to_walk") &&
                          outRun >= 0 && db.Clips[outRun].Name.Contains("bench_out_to_run");
                Check("smartobject.interaction", ok,
                    $"into={nInto} idle={nIdle} out={outStand}/{outWalk}/{outRun}");
            }

            // 9.5) 真实交互资产（Shove/Tackle/Takedown）+ AnimMontage 元数据（GASPMNT1）。
            {
                int shoveClips = 0, tackleClips = 0, takedownClips = 0;
                foreach (var c in db.Clips)
                {
                    if (c.Tag != GaspClipTag.Interaction) continue;
                    if (c.Name.IndexOf("ragdoll_shove_stand_", StringComparison.OrdinalIgnoreCase) >= 0) shoveClips++;
                    else if (c.Name.IndexOf("ragdoll_tackle_run_", StringComparison.OrdinalIgnoreCase) >= 0) tackleClips++;
                    else if (c.Name.IndexOf("takedown_", StringComparison.OrdinalIgnoreCase) >= 0) takedownClips++;
                }
                int atkShove = GaspInteractionChooser.Select(db, GaspInteractionType.Shove, GaspInteractionSection.Into, 0, 0, GaspInteractionRole.Attacker, 0);
                int vicShoveB = GaspInteractionChooser.Select(db, GaspInteractionType.Shove, GaspInteractionSection.Into, 0, 1, GaspInteractionRole.Victim, 0);
                int tackle = GaspInteractionChooser.Select(db, GaspInteractionType.Tackle, GaspInteractionSection.Into, 1, 0, GaspInteractionRole.Attacker, 0);
                int takedownRun = GaspInteractionChooser.Select(db, GaspInteractionType.Takedown, GaspInteractionSection.Into, 0, 0, GaspInteractionRole.Attacker, 2);
                int takedownVic = GaspInteractionChooser.Select(db, GaspInteractionType.Takedown, GaspInteractionSection.Into, 0, 3, GaspInteractionRole.Victim, 0);
                int attackOut = GaspInteractionChooser.Select(db, GaspInteractionType.Shove, GaspInteractionSection.OutStand, 0, 0, GaspInteractionRole.Attacker, 0);
                string nAtkShove = atkShove >= 0 ? db.Clips[atkShove].Name : "none";
                string nVicShoveB = vicShoveB >= 0 ? db.Clips[vicShoveB].Name : "none";
                string nTackle = tackle >= 0 ? db.Clips[tackle].Name : "none";
                string nTakedownRun = takedownRun >= 0 ? db.Clips[takedownRun].Name : "none";
                string nTakedownVic = takedownVic >= 0 ? db.Clips[takedownVic].Name : "none";
                var shoveMontage = GaspInteractionChooser.FindMontage(db, atkShove);
                bool ok = shoveClips >= 8 && tackleClips >= 16 && takedownClips >= 24 &&
                          atkShove >= 0 && nAtkShove.Contains("ragdoll_shove_stand_F_A") &&
                          vicShoveB >= 0 && nVicShoveB.Contains("ragdoll_shove_stand_B_V") &&
                          tackle >= 0 && nTackle.Contains("ragdoll_tackle_run_F_Rfoot_A") &&
                          takedownRun >= 0 && nTakedownRun.IndexOf("takedown_run_F_A", StringComparison.OrdinalIgnoreCase) >= 0 &&
                          takedownVic >= 0 && nTakedownVic.Contains("takedown_stand_R_V") &&
                          attackOut < 0 &&
                          shoveMontage != null && shoveMontage.Name == "AM_M_relaxed_ragdoll_shove_stand_F_A";
                Check("interaction.attackChooser", ok,
                    $"clips(shove={shoveClips} tackle={tackleClips} takedown={takedownClips}) "
                    + $"shove={nAtkShove}/{nVicShoveB} tackle={nTackle} takedown={nTakedownRun}/{nTakedownVic} "
                    + $"montage={shoveMontage?.Name ?? "none"}");
            }
            {
                var shoveM = db.FindMontage("AM_M_relaxed_ragdoll_shove_stand_F_A");
                var tackleM = db.FindMontage("AM_M_relaxed_ragdoll_tackle_run_F_Lfoot_V");
                var benchM = db.FindMontage("M_interaction_bench_into_F_Lfoot_Montage");
                var tdM = db.FindMontage("AM_M_relaxed_takedown_stand_B_A");
                bool shoveOk = shoveM != null && Mathf.Abs(shoveM.Length - 3.3333f) < 0.05f &&
                               shoveM.Sections.Count == 1 && shoveM.Sections[0].Name == "Default" &&
                               shoveM.PrimarySegment != null &&
                               shoveM.PrimarySegment.AnimReference == "M_relaxed_ragdoll_shove_stand_F_A" &&
                               shoveM.TryGetNotifyWindow("MotionWarping", out float mwStart, out float mwDur) &&
                               mwDur > 0.3f && shoveM.IsNotifyActive("MotionWarping", mwStart + mwDur * 0.5f) &&
                               !shoveM.IsNotifyActive("MotionWarping", mwStart + mwDur + 0.5f) &&
                               shoveM.HasNotify("Foley") && shoveM.HasNotify("MontageBlendOut");
                bool tackleOk = tackleM != null && tackleM.HasNotify("TriggerRagdoll") &&
                                tackleM.TryGetNotifyWindow("TriggerRagdoll", out float rgStart, out _) &&
                                rgStart > 1f && rgStart < tackleM.Length &&
                                tackleM.IsNotifyActive("OverrideMovementMode", rgStart - 0.1f);
                bool benchOk = benchM != null && Mathf.Abs(benchM.Length - 10.8667f) < 0.05f &&
                               Mathf.Abs(benchM.BlendOutTime - 0.35f) < 0.01f &&
                               benchM.TryGetNotifyWindow("PoseSearchBlockTransition", out _, out float blockDur) &&
                               blockDur > 8f;
                bool tdOk = tdM != null && Mathf.Abs(tdM.RateScale - 1.2f) < 0.01f &&
                            Mathf.Abs(tdM.Length - 5.7333f) < 0.05f &&
                            tdM.FindSection("Default") != null && tdM.Sections[0].LinkedSequence.EndsWith("_") &&
                            tdM.HasNotify("Punch") && tdM.HasNotify("CameraShake");
                Check("montage.data", db.Montages.Count >= 55 && shoveOk && tackleOk && benchOk && tdOk,
                    $"montages={db.Montages.Count} shove={shoveOk} tackle={tackleOk} bench={benchOk} takedown={tdOk}");

                // 全量导入验收：UE5 GASP 全部动画序列（Neutral+Relaxed+Other，1878 条）与全部 Montage（132 条）已入库。
                int relaxedClips = 0, ragdollClips = 0, traversalClips = 0, poseClips = 0;
                for (int ci = 0; ci < db.Clips.Count; ci++)
                {
                    var c = db.Clips[ci];
                    if (c.Name.IndexOf("Relaxed", StringComparison.OrdinalIgnoreCase) >= 0) relaxedClips++;
                    if (c.Tag == GaspClipTag.Ragdoll) ragdollClips++;
                    if (c.Tag == GaspClipTag.Traversal) traversalClips++;
                    if (c.Tag == GaspClipTag.Pose) poseClips++;
                }
                int relaxedTraversalMontages = 0, ragdollMontages = 0;
                for (int mi = 0; mi < db.Montages.Count; mi++)
                {
                    var m = db.Montages[mi];
                    if (m.Name.IndexOf("Relaxed", StringComparison.OrdinalIgnoreCase) >= 0 && m.Name.IndexOf("Traversal", StringComparison.OrdinalIgnoreCase) >= 0)
                        relaxedTraversalMontages++;
                    if (m.Name.IndexOf("ragdoll_getup", StringComparison.OrdinalIgnoreCase) >= 0)
                        ragdollMontages++;
                }
                bool fullCoverage = db.Clips.Count >= 1870 && db.Montages.Count >= 132 &&
                                    relaxedClips >= 850 && ragdollClips >= 29 && traversalClips >= 78 && poseClips >= 34 &&
                                    relaxedTraversalMontages >= 28 && ragdollMontages >= 8 &&
                                    db.FindMontage("AM_M_ragdoll_getup_stand_F") != null &&
                                    db.FindMontage("AM_M_ragdoll_getup_Run_F") != null;
                Check("gasp.fullImportCoverage", fullCoverage,
                    $"clips={db.Clips.Count} relaxed={relaxedClips} ragdoll={ragdollClips} traversal={traversalClips} pose={poseClips} "
                    + $"montages={db.Montages.Count} relaxedTraversal={relaxedTraversalMontages} ragdollGetup={ragdollMontages}");
            }

            // 9.6) CHT/PSD/PSIA 烘焙数据（GASPPSD1）、根运动（GASPROOT1）、多段分支跳转、MotionWarping 修正。
            {
                // --- UE 源空间 → Flax 角色局部换算约定 ---
                var ueLocal = GaspUeSpace.ToFlaxLocal(new Vector3(1f, 2f, 3f));
                float ueYaw = GaspUeSpace.UeQuatYawDegrees(new Quaternion(0f, 0f, 0.7071068f, 0.7071068f));
                bool spaceOk = (ueLocal - new Vector3(-1f, 3f, 2f)).Length < 1e-4f &&
                               Mathf.Abs(ueYaw - 90f) < 0.05f &&
                               Mathf.Abs(GaspUeSpace.FlaxYawDegrees(GaspUeSpace.FlaxYawQuaternion(35f)) - 35f) < 0.05f;
                Check("gasp.ueSpace", spaceOk, $"local=({ueLocal.X},{ueLocal.Y},{ueLocal.Z}) yaw90={ueYaw:F2}");

                // --- CHT：真实 ChooserTable 规则（InteractionType + Speed 区间）---
                var cht = db.FindChooser("CHT_CharacterInteractionPSDs");
                bool chtOk = db.Choosers.Count == 1 && cht != null && cht.Results.Count == 5 &&
                             cht.Results.Contains("PSD_Interaction_Shove") &&
                             cht.Results.Contains("PSD_Interaction_Tackle") &&
                             cht.Results.Contains("PSD_Interaction_takedown_stand") &&
                             cht.Results.Contains("PSD_Interaction_takedown_Walk") &&
                             cht.Results.Contains("PSD_Interaction_takedown_Run") &&
                             cht.EvaluateResult("Shove", 0f) == "PSD_Interaction_Shove" &&
                             cht.EvaluateResult("Shove", 199.9f) == "PSD_Interaction_Shove" &&
                             // 区间闭区间且按行序首个匹配：恰好 200 仍命中 Shove 行，>200 才落 Tackle 行；
                             // Takedown 同理（150 命中 stand、200 命中 Walk）。
                             cht.EvaluateResult("Shove", 200f) == "PSD_Interaction_Shove" &&
                             cht.EvaluateResult("Shove", 200.1f) == "PSD_Interaction_Tackle" &&
                             cht.EvaluateResult("Shove", 350f) == "PSD_Interaction_Tackle" &&
                             cht.EvaluateResult("Takedown", 100f) == "PSD_Interaction_takedown_stand" &&
                             cht.EvaluateResult("Takedown", 149.9f) == "PSD_Interaction_takedown_stand" &&
                             cht.EvaluateResult("Takedown", 150f) == "PSD_Interaction_takedown_stand" &&
                             cht.EvaluateResult("Takedown", 150.1f) == "PSD_Interaction_takedown_Walk" &&
                             cht.EvaluateResult("Takedown", 175f) == "PSD_Interaction_takedown_Walk" &&
                             cht.EvaluateResult("Takedown", 200f) == "PSD_Interaction_takedown_Walk" &&
                             cht.EvaluateResult("Takedown", 200.1f) == "PSD_Interaction_takedown_Run" &&
                             cht.EvaluateResult("Takedown", 400f) == "PSD_Interaction_takedown_Run";
                Check("interaction.chtRules", chtOk,
                    cht == null ? "no cht"
                        : $"results={cht.Results.Count} cols={cht.Columns.Count} "
                          + $"shove0={cht.EvaluateResult("Shove", 0f)} shove250={cht.EvaluateResult("Shove", 250f)} "
                          + $"td={cht.EvaluateResult("Takedown", 100f)}/{cht.EvaluateResult("Takedown", 175f)}/{cht.EvaluateResult("Takedown", 300f)}");

                // --- PSD：PoseSearchDatabase 采样表 ---
                var psdShove = db.FindPoseSearchDatabase("PSD_Interaction_Shove");
                var psdTackle = db.FindPoseSearchDatabase("PSD_Interaction_Tackle");
                var psdTdRun = db.FindPoseSearchDatabase("PSD_Interaction_takedown_Run");
                bool psdOk = db.PoseSearchDatabases.Count == 6 &&
                             psdShove != null && psdShove.Assets.Count == 4 &&
                             psdTackle != null && psdTackle.Assets.Count == 8 &&
                             psdTdRun != null && psdTdRun.Assets.Count == 4 &&
                             psdShove.Schema == "PSS_CharacterInteraction" && psdShove.PoseSearchMode == "BruteForce" &&
                             psdShove.Assets[0].NumberOfHorizontalSamples == 9 &&
                             psdShove.Assets[0].NumberOfVerticalSamples == 2 &&
                             psdShove.Assets[0].Enabled && !psdShove.Assets[0].DisableReselection &&
                             psdShove.Assets[0].MirrorOption == "UnmirroredOnly" && psdShove.Assets[0].BranchInId == 0 &&
                             Mathf.Abs(psdShove.Assets[0].BlendParamX) < 1e-4f &&
                             Mathf.Abs(psdShove.Assets[0].BlendParamY) < 1e-4f &&
                             Mathf.Abs(psdShove.Assets[0].SamplingRangeMin) < 1e-4f &&
                             Mathf.Abs(psdShove.Assets[0].SamplingRangeMax) < 1e-4f;
                Check("interaction.psdSampling", psdOk,
                    $"psd={db.PoseSearchDatabases.Count} shove={(psdShove?.Assets.Count ?? 0)} tackle={(psdTackle?.Assets.Count ?? 0)} "
                    + $"tdRun={(psdTdRun?.Assets.Count ?? 0)} schema={psdShove?.Schema} mode={psdShove?.PoseSearchMode} "
                    + $"samples={(psdShove != null && psdShove.Assets.Count > 0 ? psdShove.Assets[0].NumberOfHorizontalSamples : 0)}x{(psdShove != null && psdShove.Assets.Count > 0 ? psdShove.Assets[0].NumberOfVerticalSamples : 0)}");

                // --- PSIA：角色 Warping 权重与 Origin 相对摆放 ---
                var psiaShoveF = db.FindInteractionAsset("PSIA_M_relaxed_ragdoll_shove_stand_F");
                var psiaTackleF = db.FindInteractionAsset("PSIA_M_relaxed_ragdoll_tackle_stand_F_Lfoot");
                var psiaTdRunF = db.FindInteractionAsset("PSIA_M_relaxed_takedown_Run_F");
                var psiaTdRunL = db.FindInteractionAsset("PSIA_M_relaxed_takedown_Run_L");
                bool psiaOk = db.InteractionAssets.Count == 24 &&
                              psiaShoveF != null && psiaShoveF.Items.Count == 2 &&
                              psiaShoveF.Attacker != null && psiaShoveF.Victim != null &&
                              psiaShoveF.Attacker.Animation == "AM_M_relaxed_ragdoll_shove_stand_F_A" &&
                              psiaShoveF.Victim.Animation == "AM_M_relaxed_ragdoll_shove_stand_F_V" &&
                              Mathf.Abs(psiaShoveF.Attacker.WarpingWeightTranslation) < 1e-4f &&
                              Mathf.Abs(psiaShoveF.Victim.WarpingWeightTranslation - 1f) < 1e-4f &&
                              Mathf.Abs(psiaShoveF.Victim.WarpingWeightRotation) < 1e-4f &&
                              Mathf.Abs(psiaShoveF.MinimalTranslationWeight - 1f) < 1e-4f &&
                              Mathf.Abs(psiaShoveF.Victim.OriginTranslation.Y - 85.64f) < 0.1f &&
                              (psiaShoveF.Victim.LocalOriginTranslation - new Vector3(0f, 0f, 85.64f)).Length < 0.1f &&
                              Mathf.Abs(Mathf.Abs(psiaShoveF.Victim.LocalOriginYawDegrees) - 180f) < 0.1f &&
                              psiaTackleF != null && psiaTackleF.Attacker != null &&
                              Mathf.Abs(psiaTackleF.Attacker.OriginTranslation.Y + 469.53f) < 1f &&
                              psiaTdRunF != null && psiaTdRunF.Victim != null &&
                              (psiaTdRunF.Victim.LocalOriginTranslation - new Vector3(0f, 0f, 600f)).Length < 0.1f &&
                              psiaTdRunL != null && Mathf.Abs(psiaTdRunL.MinimalTranslationWeight) < 1e-4f &&
                              Mathf.Abs(psiaTdRunL.Victim.WarpingWeightTranslation - 1f) < 1e-4f &&
                              (psiaTdRunL.Victim.LocalOriginTranslation - new Vector3(6.79f, 0f, 324.01f)).Length < 0.1f;
                Check("interaction.psiaWeights", psiaOk,
                    $"psia={db.InteractionAssets.Count} shoveAtk={(psiaShoveF?.Attacker?.Animation)} "
                    + $"vicOrigin={(psiaShoveF?.Victim?.LocalOriginTranslation)} vicYaw={(psiaShoveF?.Victim?.LocalOriginYawDegrees ?? 0f):F1} "
                    + $"tackleAtkY={(psiaTackleF?.Attacker?.OriginTranslation.Y ?? 0f):F1} tdRunF={(psiaTdRunF?.Victim?.LocalOriginTranslation.Z ?? 0f):F1}");

                // --- CHT→PSD→PSIA 真实路由（Resolve / SelectFromChooser）---
                var bShoveF = GaspInteractionChooser.Resolve(db, GaspInteractionType.Shove, GaspInteractionSection.Into, 0, 0, GaspInteractionRole.Attacker, 0);
                var bShoveV = GaspInteractionChooser.Resolve(db, GaspInteractionType.Shove, GaspInteractionSection.Into, 0, 0, GaspInteractionRole.Victim, 0);
                var bTackle = GaspInteractionChooser.Resolve(db, GaspInteractionType.Tackle, GaspInteractionSection.Into, 1, 0, GaspInteractionRole.Attacker, 0);
                var bTdWalk = GaspInteractionChooser.Resolve(db, GaspInteractionType.Takedown, GaspInteractionSection.Into, 0, 0, GaspInteractionRole.Attacker, 1);
                var bTdRun = GaspInteractionChooser.Resolve(db, GaspInteractionType.Takedown, GaspInteractionSection.Into, 0, 1, GaspInteractionRole.Attacker, 2);
                var bTdVicR = GaspInteractionChooser.Resolve(db, GaspInteractionType.Takedown, GaspInteractionSection.Into, 0, 3, GaspInteractionRole.Victim, 0);
                string Rn(GaspInteractionBinding b) => b != null && b.ClipIndex >= 0 ? db.Clips[b.ClipIndex].Name : "none";
                bool routeOk =
                    bShoveF != null && bShoveF.FromChooser && Rn(bShoveF).Contains("ragdoll_shove_stand_F_A") &&
                    bShoveF.PsdName == "PSD_Interaction_Shove" && bShoveF.MontageName == "AM_M_relaxed_ragdoll_shove_stand_F_A" &&
                    bShoveF.InteractionAsset != null && bShoveF.InteractionAsset.Name == "PSIA_M_relaxed_ragdoll_shove_stand_F" &&
                    bShoveF.Item != null && Mathf.Abs(bShoveF.Item.WarpingWeightTranslation) < 1e-4f &&
                    bShoveV != null && bShoveV.FromChooser && Rn(bShoveV).Contains("ragdoll_shove_stand_F_V") &&
                    bShoveV.PsdName == "PSD_Interaction_Shove" &&
                    bShoveV.Item != null && Mathf.Abs(bShoveV.Item.WarpingWeightTranslation - 1f) < 1e-4f &&
                    bTackle != null && bTackle.FromChooser && bTackle.PsdName == "PSD_Interaction_Tackle" &&
                    Rn(bTackle).Contains("ragdoll_tackle_run_F_Rfoot_A") &&
                    bTdWalk != null && bTdWalk.FromChooser && bTdWalk.PsdName == "PSD_Interaction_takedown_Walk" &&
                    Rn(bTdWalk).IndexOf("takedown_walk_F_A", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    bTdRun != null && bTdRun.FromChooser && bTdRun.PsdName == "PSD_Interaction_takedown_Run" &&
                    Rn(bTdRun).IndexOf("takedown_run_B_A", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    bTdVicR != null && bTdVicR.FromChooser && bTdVicR.PsdName == "PSD_Interaction_takedown_stand" &&
                    Rn(bTdVicR).Contains("takedown_stand_R_V") &&
                    bTdVicR.Item != null && Mathf.Abs(bTdVicR.Item.WarpingWeightTranslation - 1f) < 1e-4f;
                int benchChooser = GaspInteractionChooser.SelectFromChooser(db, GaspInteractionType.BenchSit, 0, 0, GaspInteractionRole.Attacker, 0);
                bool benchFallback = benchChooser < 0 &&
                                     GaspInteractionChooser.Select(db, GaspInteractionType.BenchSit, GaspInteractionSection.Into, 0, 0) >= 0;
                Check("interaction.chooserRoute", routeOk && benchFallback,
                    $"shove={Rn(bShoveF)}/{Rn(bShoveV)} tackle={Rn(bTackle)} tdWalk={Rn(bTdWalk)} tdRun={Rn(bTdRun)} tdVic={Rn(bTdVicR)} "
                    + $"psd={bShoveF?.PsdName}/{bTackle?.PsdName}/{bTdWalk?.PsdName} wT={bShoveF?.Item?.WarpingWeightTranslation}/{bShoveV?.Item?.WarpingWeightTranslation}");

                // --- GASPROOT1 根运动烘焙（源控制空间：X=左、Y=前、Z=上）---
                int walkIdx = db.FindClipIndex("M_Neutral_Walk_Loop_F");
                int runIdx = db.FindClipIndex("M_Neutral_Run_Loop_F");
                int mantleIdx = db.FindClipIndex("GASP_Mantle_1m_LH");
                int tackleIdx = db.FindClipIndex("M_relaxed_ragdoll_tackle_run_F_Lfoot_A");
                int shoveAIdx = db.FindClipIndex("M_relaxed_ragdoll_shove_stand_F_A");
                int shoveVIdx = db.FindClipIndex("M_relaxed_ragdoll_shove_stand_F_V");
                Vector3 walkRoot = walkIdx >= 0 ? db.Clips[walkIdx].SampleRootMotionSourcePosition(db.Clips[walkIdx].Length) : Vector3.Zero;
                Vector3 runRoot = runIdx >= 0 ? db.Clips[runIdx].SampleRootMotionSourcePosition(db.Clips[runIdx].Length) : Vector3.Zero;
                Vector3 mantleRoot = mantleIdx >= 0 ? db.Clips[mantleIdx].SampleRootMotionSourcePosition(db.Clips[mantleIdx].Length) : Vector3.Zero;
                Vector3 tackleRoot = tackleIdx >= 0 ? db.Clips[tackleIdx].SampleRootMotionSourcePosition(db.Clips[tackleIdx].Length) : Vector3.Zero;
                Vector3 shoveVRoot = shoveVIdx >= 0 ? db.Clips[shoveVIdx].SampleRootMotionSourcePosition(db.Clips[shoveVIdx].Length) : Vector3.Zero;
                Vector3 shoveVLocal = GaspUeSpace.ToFlaxLocal(shoveVRoot);
                int tackleVIdx = db.FindClipIndex("M_relaxed_ragdoll_tackle_run_F_Lfoot_V");
                Vector3 tackleVRoot = tackleVIdx >= 0 ? db.Clips[tackleVIdx].SampleRootMotionSourcePosition(db.Clips[tackleVIdx].Length) : Vector3.Zero;
                Vector3 tackleVLocal = GaspUeSpace.ToFlaxLocal(tackleVRoot);
                Vector3 tackleLocal = GaspUeSpace.ToFlaxLocal(tackleRoot);
                int rotClips = 0;
                float maxYaw = 0f;
                foreach (var c in db.Clips)
                {
                    if (!c.HasRootMotionRotation) continue;
                    rotClips++;
                    float yw = Mathf.Abs(c.SampleRootMotionSourceYaw(c.Length));
                    if (yw > maxYaw) maxYaw = yw;
                }
                bool rootOk = walkIdx >= 0 && db.Clips[walkIdx].HasRootMotionTranslation &&
                              Mathf.Abs(walkRoot.Y - 793.34f) < 8f && Mathf.Abs(walkRoot.X) < 3f && Mathf.Abs(walkRoot.Z) < 3f &&
                              runIdx >= 0 && db.Clips[runIdx].HasRootMotionTranslation &&
                              Mathf.Abs(runRoot.Y - 1233.33f) < 15f &&
                              mantleIdx >= 0 && db.Clips[mantleIdx].HasRootMotionTranslation &&
                              Mathf.Abs(mantleRoot.Y - 116f) < 5f && Mathf.Abs(mantleRoot.Z - 98.3f) < 5f &&
                              tackleIdx >= 0 && tackleLocal.Z > 600f && Mathf.Abs(tackleLocal.Y) < 5f &&
                              shoveAIdx >= 0 && !db.Clips[shoveAIdx].HasRootMotionTranslation &&
                              // 交互受害者根运动按 PSIA Victim Origin 偏航逆旋转到角色局部空间（F 变体 180°：击退为局部后向）
                              shoveVIdx >= 0 && Mathf.Abs(shoveVLocal.Z + 110.42f) < 3f &&
                              tackleVIdx >= 0 && Mathf.Abs(tackleVLocal.Z + 123.27f) < 3f &&
                              rotClips >= 100 && maxYaw > 150f;
                Check("rootmotion.baked", rootOk,
                    $"walk=({walkRoot.X:F1},{walkRoot.Y:F1},{walkRoot.Z:F1}) run=({runRoot.X:F1},{runRoot.Y:F1},{runRoot.Z:F1}) "
                    + $"mantle=({mantleRoot.X:F1},{mantleRoot.Y:F1},{mantleRoot.Z:F1}) tackleLocal=({tackleLocal.X:F1},{tackleLocal.Y:F1},{tackleLocal.Z:F1}) "
                    + $"shoveVLocal=({shoveVLocal.X:F1},{shoveVLocal.Y:F1},{shoveVLocal.Z:F1}) tackleVLocal.Z={tackleVLocal.Z:F1} "
                    + $"rotClips={rotClips} maxYaw={maxYaw:F1}");

                // --- MotionWarping SkewWarp 求解器（真实 Tackle 根运动）---
                bool warpOk = false;
                string warpDetail = "no tackle clip";
                if (tackleIdx >= 0 && db.Clips[tackleIdx].HasRootMotionTranslation)
                {
                    var tackleData = db.Clips[tackleIdx];
                    Vector3 target = new Vector3(0f, 0f, 250f);
                    const float dt = 1f / 60f;
                    float wStart = 0.1f, wEnd = 1.1f;

                    var s1 = new GaspMotionWarping();
                    bool b1 = s1.Begin(tackleData, wStart, wEnd, Vector3.Zero, 0f, target, 35f, 1f, 1f, false);
                    Vector3 sum1 = Vector3.Zero, rawSum1 = Vector3.Zero;
                    float yawSum1 = 0f;
                    float t = wStart;
                    for (int i = 0; i < 60; i++)
                    {
                        var o = s1.Step(t, t + dt);
                        sum1 += o.LocalTranslationDelta;
                        rawSum1 += o.RawLocalTranslationDelta;
                        yawSum1 += o.YawDeltaDegrees;
                        t += dt;
                    }
                    var oAfter = s1.Step(wEnd, wEnd + 0.1f);
                    var oBefore = new GaspMotionWarping();
                    bool bPre = oBefore.Begin(tackleData, wStart, wEnd, Vector3.Zero, 0f, target, 35f, 1f, 1f, false);
                    var oPre = oBefore.Step(0f, 0.05f); // 窗口前：只输出原始根运动

                    var s0 = new GaspMotionWarping();
                    bool b0 = s0.Begin(tackleData, wStart, wEnd, Vector3.Zero, 0f, target, 35f, 0f, 0f, false);
                    Vector3 sum0 = Vector3.Zero;
                    t = wStart;
                    for (int i = 0; i < 60; i++)
                    {
                        var o = s0.Step(t, t + dt);
                        sum0 += o.LocalTranslationDelta;
                        t += dt;
                    }

                    var sZ = new GaspMotionWarping();
                    bool bZ = sZ.Begin(tackleData, wStart, wEnd, Vector3.Zero, 0f, new Vector3(0f, 150f, 300f), 0f, 1f, 0f, true);
                    Vector3 sumZ = Vector3.Zero;
                    t = wStart;
                    for (int i = 0; i < 60; i++)
                    {
                        var o = sZ.Step(t, t + dt);
                        sumZ += o.LocalTranslationDelta;
                        t += dt;
                    }

                    // 世界空间目标：Actor 起点 (100,0,0) 偏航 90°（面向 +X），目标 (300,0,0) 在正前方 200cm → 局部前向 200。
                    var sW = new GaspMotionWarping();
                    bool bW = sW.Begin(tackleData, wStart, wEnd, new Vector3(100f, 0f, 0f), 90f,
                        new Vector3(300f, 0f, 0f), 90f, 1f, 0f, false);
                    Vector3 sumW = Vector3.Zero;
                    t = wStart;
                    for (int i = 0; i < 60; i++)
                    {
                        var o = sW.Step(t, t + dt);
                        sumW += o.LocalTranslationDelta;
                        t += dt;
                    }

                    bool okT = b1 && b0 && bZ && bPre && bW &&
                               (sum1 - target).Length < 0.5f &&
                               (sum0 - rawSum1).Length < 0.01f &&
                               Mathf.Abs(sum1.Y) < 0.01f &&
                               yawSum1 > 34.5f && yawSum1 < 35.5f &&
                               (oAfter.LocalTranslationDelta - oAfter.RawLocalTranslationDelta).Length < 0.01f &&
                               oAfter.TargetReached &&
                               (oPre.LocalTranslationDelta - oPre.RawLocalTranslationDelta).Length < 1e-4f && !oPre.InWindow &&
                               Mathf.Abs(sumZ.Z - 300f) < 0.5f && Mathf.Abs(sumZ.Y) < 0.01f &&
                               (sumW - new Vector3(0f, 0f, 200f)).Length < 0.5f;
                    warpOk = okT;
                    warpDetail = $"warp=({sum1.X:F1},{sum1.Y:F1},{sum1.Z:F1}) raw=({rawSum1.X:F1},{rawSum1.Y:F1},{rawSum1.Z:F1}) "
                                 + $"yaw={yawSum1:F2} w0err={(sum0 - rawSum1).Length:F4} ignoreZ=({sumZ.X:F1},{sumZ.Y:F1},{sumZ.Z:F1}) "
                                 + $"world90=({sumW.X:F1},{sumW.Y:F1},{sumW.Z:F1}) afterRawErr={(oAfter.LocalTranslationDelta - oAfter.RawLocalTranslationDelta).Length:F4}";
                }
                Check("motionwarp.skewSolver", warpOk, warpDetail);

                // --- 多段分支跳转：MontagePlayer（合成三段 + 真实单段 Montage）---
                bool multiOk = false;
                string multiDetail = "missing clips";
                if (walkIdx >= 0 && runIdx >= 0 && shoveVIdx >= 0)
                {
                    var clipA = db.Clips[walkIdx];
                    var clipB = db.Clips[runIdx];
                    var clipC = db.Clips[shoveVIdx];
                    float aLen = clipA.Length, bLen = clipB.Length, cLen = clipC.Length;
                    var syn = new GaspMontage
                    {
                        Name = "SYN_MultiSection",
                        Length = aLen + bLen + cLen,
                        RateScale = 1f,
                        BlendInTime = 0.1f,
                        BlendOutTime = 0.2f,
                    };
                    syn.Sections.Add(new GaspMontageSection { Name = "A", BeginTime = 0f, Length = aLen, NextSection = "B", LinkedSequence = clipA.Name });
                    syn.Sections.Add(new GaspMontageSection { Name = "B", BeginTime = aLen, Length = bLen, NextSection = "", LinkedSequence = clipB.Name });
                    syn.Sections.Add(new GaspMontageSection { Name = "C", BeginTime = aLen + bLen, Length = cLen, NextSection = "", LinkedSequence = clipC.Name });
                    syn.Segments.Add(new GaspMontageSegment { SlotName = "DefaultSlot", AnimReference = clipA.Name, AnimStartTime = 0f, AnimEndTime = aLen, StartPos = 0f, LoopingCount = 1 });
                    syn.Segments.Add(new GaspMontageSegment { SlotName = "DefaultSlot", AnimReference = clipB.Name, AnimStartTime = 0f, AnimEndTime = bLen, StartPos = aLen, LoopingCount = 1 });
                    syn.Segments.Add(new GaspMontageSegment { SlotName = "DefaultSlot", AnimReference = clipC.Name, AnimStartTime = 0f, AnimEndTime = cLen, StartPos = aLen + bLen, LoopingCount = 1 });
                    syn.Notifies.Add(new GaspMontageNotify { Name = "SynNotifyB", TriggerTime = aLen + 0.25f, Duration = 0.2f, IsState = true });

                    var player = new GaspMontagePlayer();
                    var transitions = new List<string>();
                    bool completed = false;
                    player.SectionChanged += (from, to) => transitions.Add((from != null ? from.Name : "-") + ">" + (to != null ? to.Name : "-"));
                    player.Completed += _ => completed = true;
                    bool started = player.Play(syn, db, "Default", -1f);
                    bool curA = player.TryGetCurrentClip(out int cA, out float tA) && cA == walkIdx && Mathf.Abs(tA) < 1e-3f;
                    player.Update(1.0f);
                    bool midA = player.Section != null && player.Section.Name == "A" &&
                                player.TryGetCurrentClip(out int cA2, out float tA2) && cA2 == walkIdx && Mathf.Abs(tA2 - 1.0f) < 0.02f;
                    // 推进到 A 结束 → 沿 NextSection 自动进 B
                    int guard = 0;
                    while (player.SectionIndex == 0 && guard++ < 200)
                        player.Update(0.05f);
                    bool autoB = player.SectionIndex == 1 && player.Section != null && player.Section.Name == "B" &&
                                 player.TryGetCurrentClip(out int cB, out float tB) && cB == runIdx && tB < 0.1f &&
                                 transitions.Contains("A>B");
                    // 动态改分支：B 播完改跳 C（覆盖 NextSection=""）
                    player.SetNextSection("C");
                    guard = 0;
                    while (player.SectionIndex == 1 && guard++ < 200)
                        player.Update(0.05f);
                    bool branchC = player.SectionIndex == 2 && player.Section != null && player.Section.Name == "C" &&
                                   player.TryGetCurrentClip(out int cC, out _) && cC == shoveVIdx &&
                                   transitions.Contains("B>C") &&
                                   syn.IsNotifyActive("SynNotifyB", player.Time) == false;
                    // JumpToSection 回 A：时间归零、剪辑回到 walk
                    bool jumpedA = player.JumpToSection("A") && player.SectionIndex == 0 && Mathf.Abs(player.Time) < 1e-4f &&
                                   player.TryGetCurrentClip(out int cJ, out float tJ) && cJ == walkIdx && Mathf.Abs(tJ) < 1e-4f;
                    bool badJump = !player.JumpToSection("NoSuchSection");
                    // 跳到 C 播到末尾（NextSection 为空）→ Finished
                    bool jumpedC = player.JumpToSection("C");
                    guard = 0;
                    while (!player.Finished && guard++ < 200)
                        player.Update(0.05f);
                    bool finishedC = player.Finished && completed && Mathf.Abs(player.Time - (aLen + bLen + cLen)) < 0.1f;

                    // 真实单段 Montage：Play 后映射到对应剪辑，JumpToSection("Default") 回到 0，非法段拒绝。
                    var shoveM = db.FindMontage("AM_M_relaxed_ragdoll_shove_stand_F_A");
                    var player2 = new GaspMontagePlayer();
                    bool playedReal = shoveM != null && player2.Play(shoveM, db, "Default", -1f) &&
                                      player2.Section != null && player2.Section.Name == "Default" &&
                                      player2.TryGetCurrentClip(out int rc, out float rt) && rc == shoveAIdx && Mathf.Abs(rt) < 1e-3f;
                    player2.Update(shoveM != null ? shoveM.Length * 0.5f : 0f);
                    bool realMid = shoveM != null && player2.TryGetCurrentClip(out int rc2, out float rt2) &&
                                   rc2 == shoveAIdx && Mathf.Abs(rt2 - shoveM.Length * 0.5f) < 0.05f;
                    bool realJump = player2.JumpToSection("Default") && Mathf.Abs(player2.Time) < 1e-4f && !player2.Finished;

                    multiOk = started && curA && midA && autoB && branchC && jumpedA && badJump && jumpedC && finishedC &&
                              playedReal && realMid && realJump;
                    multiDetail = $"transitions={string.Join(",", transitions)} autoB={autoB} branchC={branchC} jumpA={jumpedA} "
                                  + $"finishC={finishedC} real={playedReal}/{realMid}/{realJump}";
                }
                Check("montage.multiSectionBranch", multiOk, multiDetail);

                // BlendStack.SetMainTime：同剪辑跳时（不触发 Play 的 0.12s 忽略逻辑）。
                if (walkIdx >= 0)
                {
                    var bs = new GaspBlendStack();
                    bs.Play(walkIdx, 0.5f, true, 0.05f, 0.1f);
                    bs.Update(0.016f, db);
                    bs.SetMainTime(2.0f);
                    bs.Update(0.016f, db);
                    Check("blend.setMainTime", Mathf.Abs(bs.MainTime - 2.016f) < 0.02f, $"mainTime={bs.MainTime:F3}");
                }
            }

            // 10) Ragdoll Verlet 求解器 + flail/getup Chooser。
            {
                var solver = new GaspRagdollSolver();
                solver.Begin(Vector3.Zero, 0f);
                solver.AddImpulse(new Vector3(260f, 300f, 0f));
                float restLen = Vector3.Distance(solver.GetPoint(GaspRagdollSolver.Pelvis), solver.GetPoint(GaspRagdollSolver.Head));
                float startPelvisY = solver.GetPoint(GaspRagdollSolver.Pelvis).Y;
                for (int i = 0; i < 240; i++)
                    solver.Step(1f / 60f);
                var pelvis = solver.GetPoint(GaspRagdollSolver.Pelvis);
                var head = solver.GetPoint(GaspRagdollSolver.Head);
                var footL = solver.GetPoint(GaspRagdollSolver.FootL);
                float endJoint = Vector3.Distance(pelvis, head);
                float dbgMaxY = 0f, dbgMaxSpeed = 0f;
                for (int i = 0; i < GaspRagdollSolver.PointCount; i++)
                {
                    dbgMaxY = Mathf.Max(dbgMaxY, solver.GetPoint(i).Y);
                    dbgMaxSpeed = Mathf.Max(dbgMaxSpeed, solver.GetSpeed(i));
                }
                int flail = GaspRagdollChooser.SelectFlail(db, new Vector3(0f, 300f, 0f), -200f);
                int getup = GaspRagdollChooser.SelectGetUp(db, Vector3.Forward, Vector3.Forward, 0);
                string nFlail = flail >= 0 ? db.Clips[flail].Name : "none";
                string nGetUp = getup >= 0 ? db.Clips[getup].Name : "none";
                bool ok = startPelvisY > 80f && pelvis.Y >= 0f && footL.Y >= 0f &&
                          Mathf.Abs(endJoint - restLen) < 12f &&
                          nFlail.Contains("flail_armsFirst") && nGetUp.Contains("getup_stand_F") &&
                          solver.IsSettled;
                Check("ragdoll.physics", ok,
                    $"pelvisY={pelvis.Y:F1} maxY={dbgMaxY:F1} maxSpd={dbgMaxSpeed:F1} joint={endJoint:F1}/{restLen:F1} settled={solver.IsSettled} flail={nFlail} getup={nGetUp}");

                // Flax 刚体+球形关节逐骨布娃娃计划（真实运行时由 RigidBody/SphereCollider/SphericalJoint 执行）。
                var plan = GaspFlaxRagdoll.BuildPlan(skel);
                bool hasPelvis = false, hasHead = false, hasLimb = false, parentOk = true;
                for (int i = 0; i < plan.Count; i++)
                {
                    if (plan[i].Name == "pelvis") hasPelvis = true;
                    if (plan[i].Name == "head") hasHead = true;
                    if (plan[i].Name == "upperarm_l" || plan[i].Name == "thigh_r" || plan[i].Name == "foot_r") hasLimb = true;
                    if (plan[i].ParentBody < -1 || plan[i].ParentBody >= i) parentOk = false;
                }
                Check("ragdoll.flaxPlan", plan.Count >= 12 && hasPelvis && hasHead && hasLimb && parentOk,
                    $"bodies={plan.Count} joints={Mathf.Max(0, plan.Count - 1)} pelvis={hasPelvis} head={hasHead} limbs={hasLimb} parentOk={parentOk}");
            }

            // 11) GAS 核心增强：层级标签 / GameplayEffect / 能力定义与动态授予 / 意图与 Chooser 覆盖。
            {
                var sprintTag = GameplayTag.FromName("State.Sprinting");
                var leafTag = GameplayTag.FromName("State.Sprinting.Sprint");
                bool tagOk = leafTag.Parent == sprintTag
                    && leafTag.Parent.Parent == GameplayTag.FromName("State")
                    && GameplayTag.FromName("State").Parent == GameplayTag.None
                    && leafTag.IsChildOf(sprintTag) && sprintTag.IsChildOf(GameplayTag.FromName("State"))
                    && !sprintTag.IsChildOf(leafTag)
                    && leafTag.Matches(sprintTag) && sprintTag.Matches(sprintTag)
                    && !GameplayTag.MatchesName("State.SprintingX", "State.Sprinting")
                    && GameplayTag.MatchesName("State.Sprinting", "State");
                var tags = new GameplayTagContainer(new[] { "State", "State.Sprinting.Sprint", "Input.Crouch" });
                bool containerOk = tags.Has("State") && tags.Has("State.Sprinting")
                    && tags.HasExact("State") && tags.HasExact("State.Sprinting.Sprint")
                    && !tags.HasExact("State.Sprinting")
                    && tags.GetMatchingChildTags(GameplayTag.FromName("State")).Count == 2
                    && tags.GetMatchingChildTags(GameplayTag.FromName("State"), false).Count == 1
                    && tags.HasAny(new GameplayTagContainer(new[] { "Other", "Input.Crouch" }))
                    && !tags.HasAny(new GameplayTagContainer(new[] { "Other.Missing" }))
                    && tags.HasAll(new GameplayTagContainer(new[] { "State.Sprinting", "Input.Crouch" }))
                    && !new GameplayTagContainer().HasAny(tags);
                Check("gas.tagHierarchy", tagOk && containerOk,
                    $"parent={leafTag.Parent}/{leafTag.Parent.Parent} childMatches={tags.GetMatchingChildTags(GameplayTag.FromName("State")).Count}");

                var attrs = new[]
                {
                    new AttributeDefinition { name = "Stamina", defaultValue = 100f, maxValue = 100f },
                    new AttributeDefinition { name = "Power", defaultValue = 10f, maxValue = 100f },
                };
                var set = new GaspAttributeSet(attrs);
                bool initOk = Mathf.Abs(set.GetValue("Stamina") - 100f) < 1e-4f
                    && Mathf.Abs(set.GetMaxValue("Power") - 100f) < 1e-4f;
                var instant = new GameplayEffectDefinition
                {
                    name = "GE_HarnessInstant",
                    duration = 0f,
                    modifiers = new[]
                    {
                        new GameplayEffectModifierDefinition { attribute = "Stamina", operation = "add", magnitude = -30f },
                        new GameplayEffectModifierDefinition { attribute = "Power", operation = "multiply", magnitude = 2f },
                        new GameplayEffectModifierDefinition { attribute = "Power", operation = "override", magnitude = 42f },
                    },
                };
                bool instantOk = set.ApplyEffect(instant, 0f, out bool instantApplied) && instantApplied
                    && Mathf.Abs(set.GetValue("Stamina") - 70f) < 1e-4f
                    && Mathf.Abs(set.GetValue("Power") - 42f) < 1e-4f;

                var timed = new GameplayEffectDefinition
                {
                    name = "GE_HarnessTimed",
                    duration = 2f,
                    tag = "State.Buff.Focus",
                    modifiers = new[]
                    {
                        new GameplayEffectModifierDefinition { attribute = "Stamina", operation = "add", magnitude = 10f },
                        new GameplayEffectModifierDefinition { attribute = "Power", operation = "multiply", magnitude = 1.5f },
                    },
                };
                bool timedOk = set.ApplyEffect(timed, 1f, out bool timedApplied) && timedApplied
                    && Mathf.Abs(set.GetValue("Stamina") - 80f) < 1e-4f
                    && Mathf.Abs(set.GetValue("Power") - 63f) < 1e-4f
                    && set.HasActiveEffectTag("State.Buff") && set.HasActiveEffectTag("State")
                    && !set.HasActiveEffectTag("State.Buff.Other")
                    && Mathf.Abs(set.GetEffectRemaining("GE_HarnessTimed", 1.5f) - 1.5f) < 1e-4f;
                set.Tick(2.9f, 0.1f);
                bool stillActive = set.HasActiveEffect("GE_HarnessTimed");
                set.Tick(3.05f, 0.15f);
                bool timedExpired = !set.HasActiveEffect("GE_HarnessTimed")
                    && Mathf.Abs(set.GetValue("Stamina") - 70f) < 1e-4f
                    && Mathf.Abs(set.GetValue("Power") - 42f) < 1e-4f;
                set.ApplyEffect(timed, 4f, out _);
                bool removeOk = set.RemoveEffect("GE_HarnessTimed", 4f)
                    && Mathf.Abs(set.GetValue("Stamina") - 70f) < 1e-4f
                    && Mathf.Abs(set.GetValue("Power") - 42f) < 1e-4f;

                var pset = new GaspAttributeSet(new[] { new AttributeDefinition { name = "Health", defaultValue = 100f, maxValue = 100f } });
                var poison = new GameplayEffectDefinition
                {
                    name = "GE_HarnessPoison",
                    duration = 2f,
                    tag = "State.Debuff.Poison",
                    period = 0.5f,
                    modifiers = new[] { new GameplayEffectModifierDefinition { attribute = "Health", operation = "add", magnitude = -5f, periodic = true } },
                };
                bool pOk = pset.ApplyEffect(poison, 0f);
                pset.Tick(0.49f, 0.49f);
                float hp0 = pset.GetValue("Health");
                pset.Tick(0.5f, 0.01f);
                float hp1 = pset.GetValue("Health");
                pset.Tick(1.1f, 0.6f);
                float hp2 = pset.GetValue("Health");
                pset.Tick(2.01f, 0.91f);
                float hp3 = pset.GetValue("Health");
                bool periodicOk = pOk
                    && Mathf.Abs(hp0 - 100f) < 1e-4f
                    && Mathf.Abs(hp1 - 95f) < 1e-4f
                    && Mathf.Abs(hp2 - 90f) < 1e-4f
                    && Mathf.Abs(hp3 - 80f) < 1e-4f
                    && !pset.HasActiveEffect("GE_HarnessPoison")
                    && !pset.HasActiveEffectTag("State.Debuff");
                Check("gas.effects", initOk && instantOk && timedOk && stillActive && timedExpired && removeOk && periodicOk,
                    $"instant={instantOk} timed={timedOk} hold={stillActive} expired={timedExpired} rm={removeOk} periodic={periodicOk} hp=[{hp0:F0},{hp1:F0},{hp2:F0},{hp3:F0}]");

                string contentRoot = FindContentRoot();
                var cfg = GASRuntimeConfig.Load(contentRoot);
                var sprintDef = cfg.FindAbility("GA_Sprint");
                var sprintFx = cfg.FindEffect("GE_SprintActive");
                bool cfgOk = cfg.Attributes.Count >= 1
                    && cfg.Attributes[0].name == "Stamina"
                    && Mathf.Abs(cfg.Attributes[0].regenPerSecond - 15f) < 1e-3f
                    && cfg.Effects.Count >= 3 && sprintFx != null && sprintFx.duration < 0f
                    && cfg.Abilities.Count >= 8
                    && sprintDef != null && sprintDef.effectsOnActivate != null && Array.IndexOf(sprintDef.effectsOnActivate, "GE_SprintActive") >= 0
                    && sprintDef.effectsToRemoveOnEnd != null && Array.IndexOf(sprintDef.effectsToRemoveOnEnd, "GE_SprintActive") >= 0
                    && sprintDef.motion != null && sprintDef.motion.gaitOverride.HasValue
                    && Mathf.Abs(sprintDef.motion.gaitOverride.Value - 3f) < 1e-3f
                    && cfg.ResolveInputTag("Crouch", "") == "Input.Crouch";
                Check("gas.configData", cfgOk,
                    $"root={contentRoot} abilities={cfg.Abilities.Count} effects={cfg.Effects.Count} attrs={cfg.Attributes.Count}");

                var rt = new GASAbilityRuntime();
                float fakeNow = 10f;
                rt.Clock = () => fakeNow;
                rt.Initialize(cfg, null);
                rt.GrantConfiguredAbilities();

                int before = rt.GrantedAbilityCount;
                var def = new AbilityDefinition
                {
                    ability = "GA_HarnessTest",
                    type = "HarnessTest",
                    priority = 50,
                    level = 2,
                    effectsOnActivate = new[] { "GE_SprintActive" },
                    effectsToRemoveOnEnd = new[] { "GE_SprintActive" },
                    motion = new MotionDefinition
                    {
                        mode = "Locomotion",
                        matcher = "Crouch",
                        gaitOverride = 2f,
                        continuationBias = 222f,
                        playRateScale = 0.5f,
                        trajectoryScale = 1.5f,
                        facingScale = 0.25f,
                        recentSelectionPenalty = 777f,
                        recentSelectionWindow = 0.4f,
                        continuationWindow = 0.5f,
                    },
                };
                var handle = rt.GrantAbility(def, 2, true);
                bool granted = handle.IsValid && rt.GetAbility(handle) != null && rt.IsAbilityActive(handle)
                    && rt.GetAbilityByName("GA_Move") != null;
                bool effectOn = rt.HasGameplayEffect("GE_SprintActive")
                    && rt.HasMatchingGameplayTag("State.Effect.Sprinting")
                    && rt.HasMatchingGameplayTag("State.Effect");
                bool levelOk = rt.SetAbilityLevel(handle, 4) && rt.GetAbilityLevel(handle) == 4 && rt.GetAbility(handle).Level == 4;
                // 配置里的 GA_Move 为 activateOnGranted：启动意图应至少带 Move 模式。
                var baseIntent = rt.BuildMotionIntent();
                bool baseIntentOk = !string.IsNullOrEmpty(baseIntent.ActiveSignature) && baseIntent.ActiveSignature.Contains("GA_Move");
                var intent = rt.BuildMotionIntent();
                bool intentOk = intent.Mode == "Locomotion" && intent.Matcher == "Crouch"
                    && intent.HasGaitOverride && Mathf.Abs(intent.GaitOverride - 2f) < 1e-3f
                    && intent.HasContinuationBias && Mathf.Abs(intent.ContinuationBias - 222f) < 1e-3f
                    && Mathf.Abs(intent.PlayRateScale - 0.5f) < 1e-3f
                    && Mathf.Abs(intent.TrajectoryScale - 1.5f) < 1e-3f
                    && Mathf.Abs(intent.FacingScale - 0.25f) < 1e-3f
                    && intent.RecentSelectionPenalty.HasValue && Mathf.Abs(intent.RecentSelectionPenalty.Value - 777f) < 1e-3f
                    && intent.RecentSelectionWindow.HasValue && Mathf.Abs(intent.RecentSelectionWindow.Value - 0.4f) < 1e-3f
                    && intent.ContinuationWindow.HasValue && Mathf.Abs(intent.ContinuationWindow.Value - 0.5f) < 1e-3f
                    && intent.ActiveSignature.Contains("GA_HarnessTest");
                rt.SetLooseTag("State.Sprinting.Sprint", true);
                bool looseOk = rt.HasMatchingGameplayTag("State") && rt.HasMatchingGameplayTag("State.Sprinting")
                    && !rt.HasMatchingGameplayTag("State.Crouching");
                rt.SetLooseTag("State.Sprinting.Sprint", false);
                looseOk = looseOk && !rt.HasMatchingGameplayTag("State.Sprinting");
                bool removed = rt.RemoveAbility(handle) && !rt.IsAbilityActive(handle)
                    && rt.GetAbility(handle) == null && rt.GrantedAbilityCount == before;
                bool effectOff = !rt.HasGameplayEffect("GE_SprintActive")
                    && !rt.HasMatchingGameplayTag("State.Effect.Sprinting");
                bool dynOk = granted && levelOk && looseOk && removed && effectOn && effectOff && baseIntentOk;
                bool intentAllOk = intentOk;
                string ascDetail = $"before={before} granted={granted} level={levelOk} loose={looseOk} removed={removed} fxOn={effectOn} fxOff={effectOff} baseIntent={baseIntentOk}";

                var altDb = new GaspMotionDatabase();
                var router = new GaspPoseSearchRouter();
                router.RegisterDatabase(GaspState.Ground, mdb);
                router.RegisterNamedDatabase("CrouchOverride", altDb);
                router.RegisterTagOverride("State.Crouch", "CrouchOverride");
                bool namedHit = router.Resolve("CrouchOverride", GaspState.Ground) == altDb;
                bool tagHit = router.Resolve("", GaspState.Ground, new List<string> { "State.Crouch.Idle" }) == altDb;
                bool fallbackHit = router.Resolve("Missing", GaspState.Ground, new List<string> { "State.Grounded" }) == mdb;
                bool routeOk = namedHit && tagHit && fallbackHit;
                Check("gas.dynamicAbilityIntent", dynOk && intentAllOk,
                    ascDetail + $" intent={intentAllOk}");
                Check("poseSearch.chooserOverride", routeOk, "named/tag override + state fallback");

                bool recentOk = false;

                if (runClip >= 0 && mdb.ClipFirstPose != null)
                {
                    int probeFrame = db.Clips[runClip].FrameCount / 2;
                    int probeIndex = mdb.ClipFirstPose[runClip] + probeFrame;
                    var probe = mdb.Poses[probeIndex];
                    mdb.Search(probe.Features, -1, 0f, 0f, 0f, null, 0f, 0, out var first, out _, 0, 0f);
                    var recentMap = new Dictionary<long, float>();
                    if (first.Valid)
                        recentMap[((long)first.Clip << 32) | (uint)first.Frame] = 0f;
                    mdb.Search(probe.Features, -1, 0f, 0f, 0f, recentMap, 0.1f, 0, out var second, out _, 0, 0f,
                        recentPenalty: 1000000f, recentWindow: 0.3f);
                    recentOk = first.Valid && second.Valid
                        && (second.Clip != first.Clip || second.Frame != first.Frame)
                        && second.Cost >= first.Cost - 1e-3f;
                    Check("poseSearch.recentPenalty", recentOk,
                        $"first={first.Clip}:{first.Frame} cost={first.Cost:F1} second={second.Clip}:{second.Frame} cost={second.Cost:F1}");
                }
                else
                {
                    Check("poseSearch.recentPenalty", false, "runClip missing");
                }

                // PoseSearch 动作事件（UE 5.5 Pose Search Database Events 口径）：
                // 落脚点烘焙成标签事件、与落脚数组逐项对齐且全库下标一致；事件经 GAS Gameplay 事件触发能力。
                int walkEvt = FindClip(db, "M_Neutral_Walk_Loop_F");
                bool evtAllClips = mdb.ClipEventTimes.Count == db.Clips.Count && mdb.ClipEventTags.Count == db.Clips.Count;
                for (int ci = 0; evtAllClips && ci < db.Clips.Count; ci++)
                {
                    evtAllClips = mdb.ClipEventTimes[ci].Length == mdb.ClipPlantTimes[ci].Length
                        && mdb.ClipEventTags[ci].Length == mdb.ClipEventTimes[ci].Length;
                }
                bool evtBaked = false;
                string evtDetail = "walk clip missing";
                if (walkEvt >= 0 && mdb.ClipEventTags.Count > walkEvt)
                {
                    var eTimes = mdb.ClipEventTimes[walkEvt];
                    var eTags = mdb.ClipEventTags[walkEvt];
                    var plants = mdb.ClipPlantTimes[walkEvt];
                    var sides = mdb.ClipPlantSides[walkEvt];
                    evtBaked = eTimes.Length >= 2 && eTags.Length == eTimes.Length && plants.Length == eTimes.Length;
                    int alternations = 0;
                    for (int i = 0; evtBaked && i < eTimes.Length; i++)
                    {
                        evtBaked &= Math.Abs(eTimes[i] - plants[i]) < 1e-4f;
                        string expect = sides[i] == 1 ? GaspMotionDatabase.FootstepRightTag : GaspMotionDatabase.FootstepLeftTag;
                        evtBaked &= eTags[i] == expect && mdb.GetPoseEventTag(walkEvt, i) == expect;
                        if (i > 0 && eTags[i] != eTags[i - 1]) alternations++;
                    }
                    evtBaked &= alternations >= 1;
                    evtDetail = $"n={eTimes.Length} alt={alternations} tags=[{string.Join(",", eTags)}]";
                }
                Check("poseSearch.poseEvents", evtAllClips && evtBaked, evtDetail + $" allClips={evtAllClips}");

                var footDef = new AbilityDefinition
                {
                    ability = "GA_HarnessFootstep",
                    type = "HarnessFootstep",
                    priority = 1,
                    triggerOnGameplayEventTags = new[] { GaspMotionDatabase.FootstepLeftTag },
                    motion = new MotionDefinition(),
                };
                var footHandle = rt.GrantAbility(footDef, 1, false);
                bool footIdle = footHandle.IsValid && !rt.IsAbilityActive(footHandle);
                rt.SendGameplayEvent(GaspMotionDatabase.FootstepRightTag);
                bool footIgnored = !rt.IsAbilityActive(footHandle);
                rt.SendGameplayEvent(GaspMotionDatabase.FootstepLeftTag);
                bool footFired = rt.IsAbilityActive(footHandle);
                Check("gas.poseEventAbility", footIdle && footIgnored && footFired,
                    $"granted={footIdle} ignored={footIgnored} fired={footFired}");

                // per-schema 特征模式接通：motion.featureProfile → GaspMotionIntent.FeatureProfile → 模式权重可解析。
                var profDef = new AbilityDefinition
                {
                    ability = "GA_HarnessProfile",
                    type = "HarnessProfile",
                    priority = 60,
                    motion = new MotionDefinition { featureProfile = "Trajectory" },
                };
                var profHandle = rt.GrantAbility(profDef, 1, true);
                var profIntent = rt.BuildMotionIntent();
                bool profIntentOk = profHandle.IsValid && profIntent.FeatureProfile == "Trajectory"
                    && GaspFeatureProfiles.Resolve(profIntent.FeatureProfile) != null;
                rt.RemoveAbility(profHandle);
                Check("poseSearch.featureProfileIntent", profIntentOk,
                    $"profile={profIntent.FeatureProfile} known={GaspFeatureProfiles.IsKnown(profIntent.FeatureProfile)}");

                // 非落脚类事件（落地/起跳）同样可经 Gameplay 事件触发能力。
                var landDef = new AbilityDefinition
                {
                    ability = "GA_HarnessLandEvent",
                    type = "HarnessLand",
                    priority = 1,
                    triggerOnGameplayEventTags = new[] { GaspMotionDatabase.LandLightTag },
                    motion = new MotionDefinition(),
                };
                var landHandle = rt.GrantAbility(landDef, 1, false);
                bool landIdle = landHandle.IsValid && !rt.IsAbilityActive(landHandle);
                rt.SendGameplayEvent(GaspMotionDatabase.TakeoffTag);
                bool landIgnored = !rt.IsAbilityActive(landHandle);
                rt.SendGameplayEvent(GaspMotionDatabase.LandLightTag);
                bool landFired = rt.IsAbilityActive(landHandle);
                rt.RemoveAbility(landHandle);
                Check("gas.landEventAbility", landIdle && landIgnored && landFired,
                    $"granted={landIdle} ignored={landIgnored} fired={landFired}");
            }

            // 12) UE5 Motion Matching 深化：per-schema 权重 / 扩展事件 / 多库协同混合 / 数据库镜像。
            {
                // 12.A) per-schema 特征权重：默认 = null（逐位兼容），模式权重归一化且加权 KD 检索与暴力加权一致。
                var wDefault = GaspFeatureSchema.BuildProfileWeights(1f, 1f, 1f);
                bool profileBasic = wDefault == null
                    && GaspFeatureProfiles.Resolve("") == null
                    && GaspFeatureProfiles.Resolve("Default") == null
                    && GaspFeatureProfiles.Resolve("NoSuchProfile") == null
                    && GaspFeatureProfiles.IsKnown("Trajectory")
                    && GaspFeatureProfiles.Resolve("Trajectory") != null
                    && GaspFeatureProfiles.Resolve("Pose") != null;
                var wTraj = GaspFeatureProfiles.Resolve("Trajectory");
                var wPose = GaspFeatureProfiles.Resolve("Pose");
                bool profileNorm = false, distOk = false;
                if (wTraj != null && wPose != null)
                {
                    float sumTraj = 0f, trajWeight = 0f, poseWeight = 0f;
                    float poseProfileTraj = 0f, poseProfilePose = 0f;
                    for (int d = 0; d < GaspFeatureSchema.Dimension; d++)
                        sumTraj += wTraj[d];
                    for (int d = 0; d < GaspFeatureSchema.TrajectoryDim; d++)
                    {
                        trajWeight += wTraj[d];
                        poseProfileTraj += wPose[d];
                    }
                    for (int d = GaspFeatureSchema.PoseOffset; d < GaspFeatureSchema.Dimension; d++)
                    {
                        poseWeight += wTraj[d];
                        poseProfilePose += wPose[d];
                    }
                    profileNorm = Mathf.Abs(sumTraj - GaspFeatureSchema.Dimension) < 1e-3f
                        && trajWeight > poseWeight && poseProfilePose > poseProfileTraj;
                    var fa = new float[GaspFeatureSchema.Dimension];
                    var fb = new float[GaspFeatureSchema.Dimension];
                    for (int d = 0; d < fa.Length; d++)
                    {
                        fa[d] = d * 0.1f;
                        fb[d] = (d % 5) * 0.3f - 0.2f;
                    }
                    float manual = 0f;
                    for (int d = 0; d < fa.Length; d++)
                    {
                        float x = fa[d] - fb[d];
                        manual += x * x * wTraj[d];
                    }
                    distOk = Mathf.Abs(GaspFeatureSchema.Distance(fa, fb, wTraj) - manual) < 1e-3f
                        && Mathf.Abs(GaspFeatureSchema.Distance(fa, fb, null) - GaspFeatureSchema.Distance(fa, fb)) < 1e-6f;
                }
                Check("poseSearch.featureProfileWeights", profileBasic && profileNorm && distOk,
                    $"basic={profileBasic} norm={profileNorm} dist={distOk}");

                if (runClip >= 0 && mdb.ClipFirstPose != null)
                {
                    int probeFrameA = db.Clips[runClip].FrameCount / 2;
                    var probeA = mdb.Poses[mdb.ClipFirstPose[runClip] + probeFrameA];
                    mdb.Search(probeA.Features, -1, 0f, 0f, 0f, null, 0f, 0, out var bruteBest, out _, 0, 0f, featureWeights: wTraj);
                    mdb.Search(probeA.Features, -1, 0f, 0f, 0f, null, 0f, 0, out var kdWeightsBest, out _, 128, 0f, featureWeights: wTraj);
                    bool kdOk = bruteBest.Valid && kdWeightsBest.Valid
                        && bruteBest.Clip == kdWeightsBest.Clip && bruteBest.Frame == kdWeightsBest.Frame
                        && Mathf.Abs(bruteBest.Cost - kdWeightsBest.Cost) < 1e-2f;
                    Check("poseSearch.weightedKdMatchesBrute", kdOk,
                        $"brute={bruteBest.Clip}:{bruteBest.Frame} cost={bruteBest.Cost:F1} kd={kdWeightsBest.Clip}:{kdWeightsBest.Frame} cost={kdWeightsBest.Cost:F1}");
                }

                // 12.B) 非落脚类 PoseSearch 事件（起跳/落地）：列表与剪辑一一对应、时刻合法且与命名一致。
                bool extraAligned = mdb.ClipExtraEventTimes.Count == db.Clips.Count
                    && mdb.ClipExtraEventTags.Count == db.Clips.Count;
                int landLight = 0, landHeavy = 0, takeoffEv = 0, extraBad = 0;
                for (int ci = 0; extraAligned && ci < db.Clips.Count; ci++)
                {
                    var ts = mdb.ClipExtraEventTimes[ci];
                    var tg = mdb.ClipExtraEventTags[ci];
                    if (ts == null || tg == null || ts.Length != tg.Length)
                    {
                        extraBad++;
                        continue;
                    }
                    var c = db.Clips[ci];
                    for (int k = 0; k < ts.Length; k++)
                    {
                        if (ts[k] < 0f || ts[k] > c.Length + 1e-3f)
                            extraBad++;
                        if (k > 0 && ts[k] < ts[k - 1])
                            extraBad++;
                        string tag = tg[k];
                        if (tag == GaspMotionDatabase.LandLightTag)
                        {
                            landLight++;
                            if (c.Name.IndexOf("Land", StringComparison.OrdinalIgnoreCase) < 0) extraBad++;
                        }
                        else if (tag == GaspMotionDatabase.LandHeavyTag)
                        {
                            landHeavy++;
                            if (c.Name.IndexOf("Heavy", StringComparison.OrdinalIgnoreCase) < 0) extraBad++;
                        }
                        else if (tag == GaspMotionDatabase.TakeoffTag)
                        {
                            takeoffEv++;
                            if (c.Name.IndexOf("Jump", StringComparison.OrdinalIgnoreCase) < 0
                                && c.Name.IndexOf("Start_", StringComparison.OrdinalIgnoreCase) < 0)
                                extraBad++;
                        }
                        else
                        {
                            extraBad++;
                        }
                        if (mdb.GetExtraPoseEventTag(ci, k) != tag)
                            extraBad++;
                    }
                }
                Check("poseSearch.extraEvents",
                    extraAligned && extraBad == 0 && landLight >= 1 && landHeavy >= 1 && takeoffEv >= 1,
                    $"landLight={landLight} landHeavy={landHeavy} takeoff={takeoffEv} bad={extraBad} aligned={extraAligned}");

                // 12.C) 多库协同检索 + 跨库姿态混合（路由器次级库 → 匹配器次级检索 → 混合栈伙伴层）。
                var router2 = new GaspPoseSearchRouter();
                router2.RegisterDatabase(GaspState.Ground, mdb);
                if (harnessCrouchDb != null && harnessCrouchDb.IsBuilt && runClip >= 0)
                {
                    router2.RegisterSecondaryDatabase(GaspState.Ground, harnessCrouchDb, "CrouchAux", 1f, 0f, 1e6f);
                    var secList = router2.GetSecondaryDatabases(GaspState.Ground);
                    bool regOk = secList.Count == 1 && ReferenceEquals(secList[0].Database, harnessCrouchDb)
                        && secList[0].Label == "CrouchAux" && Mathf.Abs(secList[0].CostScale - 1f) < 1e-4f;

                    int probeFrameC = db.Clips[runClip].FrameCount / 2;
                    var probeC = mdb.Poses[mdb.ClipFirstPose[runClip] + probeFrameC];
                    var matcherC = new GaspMotionMatcher
                    {
                        Database = mdb,
                        CandidateLimit = 64,
                        Secondaries = secList,
                        SecondaryMaxBlendWeight = 0.5f,
                    };
                    matcherC.Update(probeC.Features, 0.016f, 1f, 0f, 150f, 0, 0f, 1f);
                    matcherC.Update(probeC.Features, 0.016f, 1.016f, 0f, 150f, 0, 0f, 1f);
                    bool secSearchOk = matcherC.HasCurrent && matcherC.HasSecondary
                        && matcherC.SecondaryLabel == "CrouchAux"
                        && matcherC.SecondaryBlendWeight > 0f && matcherC.SecondaryBlendWeight <= 0.5f + 1e-4f
                        && matcherC.Secondary.Clip != matcherC.Current.Clip
                        && matcherC.Secondary.Clip >= 0 && matcherC.Secondary.Clip < db.Clips.Count;

                    // 同库作为次级：ReferenceEquals 跳过，不产生跨库混合（避免同剪辑双份融合）。
                    var sameMatcher = new GaspMotionMatcher
                    {
                        Database = mdb,
                        CandidateLimit = 64,
                        Secondaries = new List<GaspSecondaryDatabase>
                        {
                            new GaspSecondaryDatabase { Database = mdb, Label = "Self", CostScale = 1f, Bias = 0f, BlendBand = 1e6f },
                        },
                    };
                    sameMatcher.Update(probeC.Features, 0.016f, 1f, 0f, 150f, 0, 0f, 1f);
                    bool selfSkipOk = sameMatcher.HasCurrent && !sameMatcher.HasSecondary && sameMatcher.SecondaryBlendWeight <= 0f;

                    // 代价差远大于 BlendBand → 混合权重归零。
                    var biasMatcher = new GaspMotionMatcher
                    {
                        Database = mdb,
                        CandidateLimit = 64,
                        Secondaries = new List<GaspSecondaryDatabase>
                        {
                            new GaspSecondaryDatabase { Database = harnessCrouchDb, Label = "Far", CostScale = 1f, Bias = 1e9f, BlendBand = 10f },
                        },
                    };
                    biasMatcher.Update(probeC.Features, 0.016f, 1f, 0f, 150f, 0, 0f, 1f);
                    bool biasOk = biasMatcher.HasCurrent && !biasMatcher.HasSecondary && biasMatcher.SecondaryBlendWeight <= 0f;
                    Check("poseSearch.multiDatabaseSearch", regOk && secSearchOk && selfSkipOk && biasOk,
                        $"reg={regOk} sec={secSearchOk} w={matcherC.SecondaryBlendWeight:F3} secCost={matcherC.SecondaryCost:F1} primCost={matcherC.LastCost:F1} selfSkip={selfSkipOk} biasOff={biasOk}");
                }
                else
                {
                    Check("poseSearch.multiDatabaseSearch", false, "crouchDb/runClip missing");
                }

                int pIdle = FindClip(db, "M_Neutral_Stand_Idle_Loop");
                int pWalk = FindClip(db, "M_Neutral_Walk_Loop_F");
                if (pIdle >= 0 && pWalk >= 0)
                {
                    var pb = new GaspBlendStack();
                    pb.Init(skel, Math.Max(db.MaxStride, 1));
                    var oA = new GaspPoseBuffer(skel.Count);
                    var oB = new GaspPoseBuffer(skel.Count);
                    var refIdle = new GaspPoseBuffer(skel.Count);
                    var refWalk = new GaspPoseBuffer(skel.Count);
                    var scP = new float[Math.Max(db.MaxStride, 1)];
                    pb.Play(pIdle, 0.2f, true, 0.02f, 0.02f);
                    pb.Update(0.1f, db);
                    pb.Evaluate(db, null, oA);
                    pb.Update(0.5f, db);
                    pb.Evaluate(db, null, oA);           // idle 稳定输出
                    pb.SetBlendPartner(pWalk, 0.3f, true, 0.5f, 1f);
                    pb.Update(0.1f, db);                  // 伙伴层推进到 0.4s
                    pb.Evaluate(db, null, oB);
                    GaspPoseUtil.SampleClip(db.Clips[pIdle], pb.MainTime, skel, refIdle, scP);
                    GaspPoseUtil.SampleClip(db.Clips[pWalk], pb.BlendPartnerTime, skel, refWalk, scP);
                    float err = 0f;
                    int coveredP = 0;
                    for (int bi = 0; bi < skel.Count; bi++)
                    {
                        if (!refIdle.Covered[bi] || !refWalk.Covered[bi] || !oB.Covered[bi])
                            continue;
                        coveredP++;
                        var expT = Vector3.Lerp(refIdle.Local[bi].Translation, refWalk.Local[bi].Translation, 0.5f);
                        var expQ = Quaternion.Normalize(Quaternion.Slerp(
                            Quaternion.Normalize(refIdle.Local[bi].Orientation),
                            Quaternion.Normalize(refWalk.Local[bi].Orientation), 0.5f));
                        float dtE = (oB.Local[bi].Translation - expT).Length;
                        float dqE = 1f - Math.Abs(Quaternion.Dot(Quaternion.Normalize(oB.Local[bi].Orientation), expQ));
                        if (dtE > err) err = dtE;
                        if (dqE > err) err = dqE;
                    }
                    bool partnerTimeOk = Mathf.Abs(pb.BlendPartnerTime - 0.4f) < 0.01f;
                    float partnerT = pb.BlendPartnerTime;
                    pb.SetBlendPartner(pWalk, 0.4f, true, 1f, 1f);
                    pb.Evaluate(db, null, oB);
                    float errFull = 0f;
                    for (int bi = 0; bi < skel.Count; bi++)
                    {
                        if (refWalk.Covered[bi] && oB.Covered[bi])
                            errFull = Mathf.Max(errFull, (oB.Local[bi].Translation - refWalk.Local[bi].Translation).Length);
                    }
                    pb.ClearBlendPartner();
                    pb.Evaluate(db, null, oB);
                    GaspPoseUtil.SampleClip(db.Clips[pIdle], pb.MainTime, skel, refIdle, scP);
                    float errClear = 0f;
                    for (int bi = 0; bi < skel.Count; bi++)
                    {
                        if (refIdle.Covered[bi] && oB.Covered[bi])
                            errClear = Mathf.Max(errClear, (oB.Local[bi].Translation - refIdle.Local[bi].Translation).Length);
                    }
                    Check("blend.partnerLayer",
                        coveredP > 20 && err < 2e-2f && partnerTimeOk && errFull < 1e-3f && errClear < 1e-3f,
                        $"bones={coveredP} err={err:F4} t={partnerT:F3} full={errFull:F4} clear={errClear:F4}");

                    int pTurn = FindClip(db, "M_Neutral_Stand_Turn_090_L");
                    if (pTurn >= 0)
                    {
                        pb.ClearBlendPartner();
                        pb.Evaluate(db, null, oB);
                        float cancel0 = pb.GetTurnYawCancel(mdb);
                        float turnT = db.Clips[pTurn].Length * 0.5f;
                        pb.SetBlendPartner(pTurn, turnT, false, 0.5f, 1f);
                        float cancelPart = pb.GetTurnYawCancel(mdb);
                        float expectPart = mdb.SampleTurnYaw(pTurn, turnT) * 0.5f;
                        bool cancelOk = Mathf.Abs(cancel0) < 1e-3f && Mathf.Abs(expectPart) > 0.1f
                            && Mathf.Abs(cancelPart - expectPart) < 1e-3f;
                        Check("blend.partnerTurnYawCancel", cancelOk,
                            $"zero={cancel0:F3} part={cancelPart:F3} expect={expectPart:F3}");
                    }
                }

                // 12.D) 数据库镜像（opt-in）：名 token 交换、局部 TRS/曲线/落脚侧/根运动翻转、世界矩阵 W'=S·W·S。
                string mNameA = GaspAnimationDatabase.MirrorClipName("M_Neutral_Traversal_Vault_1_0_stand_F_Lfoot");
                string mNameB = GaspAnimationDatabase.MirrorClipName("M_Neutral_Stand_Turn_090_L");
                string mNameC = GaspAnimationDatabase.MirrorClipName("M_Neutral_Walk_Loop_F");
                bool mirrorNameOk = mNameA.EndsWith("_Rfoot", StringComparison.Ordinal)
                    && mNameB.EndsWith("_R", StringComparison.Ordinal)
                    && mNameC == "M_Neutral_Walk_Loop_F";
                var mirrorDb = GaspAnimationDatabase.Load(bin);
                int origCount = mirrorDb.Clips.Count;
                Predicate<GaspClip> mirrorFilter = c => c.Tag == GaspClipTag.Ground
                    && GaspAnimationDatabase.MirrorClipName(c.Name) != c.Name
                    && c.BakedPlantSides != null && c.BakedPlantSides.Length >= 2
                    && c.ContactL != null;
                int addedMirror = mirrorDb.AppendMirroredClips(mirrorFilter, onlyMissingCounterpart: false);
                bool mirrorAppendOk = mirrorDb.IsLoaded && addedMirror >= 1
                    && mirrorDb.Clips.Count == origCount + addedMirror
                    && mirrorDb.MirroredClipCount == addedMirror;
                var srcList = new List<GaspClip>();
                for (int i = 0; mirrorAppendOk && i < origCount; i++)
                {
                    if (mirrorFilter(mirrorDb.Clips[i]))
                        srcList.Add(mirrorDb.Clips[i]);
                }
                bool mirrorMapOk = srcList.Count == addedMirror;
                int sideBad = 0, curveBad = 0, rootBad = 0;
                for (int k = 0; mirrorMapOk && k < addedMirror; k++)
                {
                    var o = srcList[k];
                    var m = mirrorDb.Clips[origCount + k];
                    if (GaspAnimationDatabase.MirrorClipName(o.Name) != m.Name || m.Name == o.Name)
                        sideBad++;
                    if (m.BakedPlantTimes == null || m.BakedPlantTimes.Length != o.BakedPlantTimes.Length)
                        sideBad++;
                    else
                    {
                        for (int p = 0; p < o.BakedPlantSides.Length; p++)
                        {
                            if (p >= m.BakedPlantSides.Length || m.BakedPlantSides[p] != (byte)(o.BakedPlantSides[p] ^ 1))
                            {
                                sideBad++;
                                break;
                            }
                        }
                    }
                    if (!ReferenceEquals(m.ContactL, o.ContactR) || !ReferenceEquals(m.ContactR, o.ContactL)
                        || !ReferenceEquals(m.DisableFootIkL, o.DisableFootIkR)
                        || !ReferenceEquals(m.FootSpeedL, o.FootSpeedR))
                        curveBad++;
                    if (o.HasRootMotionRotation && o.RootMotionSourceYawDegrees != null)
                    {
                        if (m.RootMotionSourceYawDegrees == null
                            || m.RootMotionSourceYawDegrees.Length != o.RootMotionSourceYawDegrees.Length)
                            rootBad++;
                        else
                        {
                            for (int f = 0; f < o.RootMotionSourceYawDegrees.Length; f++)
                            {
                                if (Mathf.Abs(m.RootMotionSourceYawDegrees[f] + o.RootMotionSourceYawDegrees[f]) > 1e-4f)
                                {
                                    rootBad++;
                                    break;
                                }
                            }
                        }
                    }
                    if (o.HasRootMotionTranslation && o.RootMotionSourcePositions != null)
                    {
                        if (m.RootMotionSourcePositions == null
                            || m.RootMotionSourcePositions.Length != o.RootMotionSourcePositions.Length)
                            rootBad++;
                        else
                        {
                            for (int f = 0; f < o.RootMotionSourcePositions.Length; f++)
                            {
                                if (Mathf.Abs(m.RootMotionSourcePositions[f].X + o.RootMotionSourcePositions[f].X) > 1e-3f)
                                {
                                    rootBad++;
                                    break;
                                }
                            }
                        }
                    }
                }
                Check("mirror.metadata", mirrorNameOk && mirrorAppendOk && mirrorMapOk && sideBad == 0 && curveBad == 0 && rootBad == 0,
                    $"name={mirrorNameOk} added={addedMirror} append={mirrorAppendOk} map={mirrorMapOk} sideBad={sideBad} curveBad={curveBad} rootBad={rootBad}");

                // 局部 TRS 镜像 + 世界矩阵镜像数值对拍（Raw 局部矩阵 → 层级世界矩阵）。
                bool mirrorLocalOk = false, mirrorWorldOk = false;
                float localErr = 0f, worldErr = 0f;
                if (mirrorMapOk && addedMirror >= 1)
                {
                    var o = srcList[0];
                    var m = mirrorDb.Clips[origCount];
                    float t = o.Length * 0.3f;
                    var sO = new float[Math.Max(o.Stride, 1)];
                    var sM = new float[Math.Max(m.Stride, 1)];
                    o.Sample(t, sO);
                    m.Sample(t, sM);
                    for (int c = 0; c < o.Channels.Length; c++)
                    {
                        var ch = o.Channels[c];
                        int off = ch.Offset;
                        if ((ch.Flags & GaspClip.FlagPosition) != 0)
                        {
                            localErr = Mathf.Max(localErr, Mathf.Abs(sM[off] + sO[off]));
                            localErr = Mathf.Max(localErr, Mathf.Abs(sM[off + 1] - sO[off + 1]));
                            localErr = Mathf.Max(localErr, Mathf.Abs(sM[off + 2] - sO[off + 2]));
                        }
                        int r = off + (((ch.Flags & GaspClip.FlagPosition) != 0) ? 3 : 0);
                        if ((ch.Flags & GaspClip.FlagRotation) != 0)
                        {
                            localErr = Mathf.Max(localErr, Mathf.Abs(sM[r] - sO[r]));
                            localErr = Mathf.Max(localErr, Mathf.Abs(sM[r + 1] + sO[r + 1]));
                            localErr = Mathf.Max(localErr, Mathf.Abs(sM[r + 2] + sO[r + 2]));
                            localErr = Mathf.Max(localErr, Mathf.Abs(sM[r + 3] - sO[r + 3]));
                        }
                    }
                    mirrorLocalOk = localErr < 1e-4f;

                    var lO = new Matrix[skel.Count];
                    var wO = new Matrix[skel.Count];
                    var lM = new Matrix[skel.Count];
                    var wM = new Matrix[skel.Count];
                    for (int bi = 0; bi < skel.Count; bi++)
                    {
                        lO[bi] = Matrix.Identity;
                        lM[bi] = Matrix.Identity;
                    }
                    for (int c = 0; c < o.Channels.Length; c++)
                    {
                        var ch = o.Channels[c];
                        int node = skel.Find(ch.Name);
                        if (node < 0)
                            continue;
                        int oo = ch.Offset;
                        int om = ch.Offset;
                        Vector3 posO = Vector3.Zero, posM = Vector3.Zero;
                        Quaternion rotO = Quaternion.Identity, rotM = Quaternion.Identity;
                        Float3 sclO = Float3.One, sclM = Float3.One;
                        if ((ch.Flags & GaspClip.FlagPosition) != 0)
                        {
                            posO = new Vector3(sO[oo], sO[oo + 1], sO[oo + 2]);
                            posM = new Vector3(sM[om], sM[om + 1], sM[om + 2]);
                            oo += 3;
                            om += 3;
                        }
                        if ((ch.Flags & GaspClip.FlagRotation) != 0)
                        {
                            rotO = Quaternion.Normalize(new Quaternion(sO[oo], sO[oo + 1], sO[oo + 2], sO[oo + 3]));
                            rotM = Quaternion.Normalize(new Quaternion(sM[om], sM[om + 1], sM[om + 2], sM[om + 3]));
                            oo += 4;
                            om += 4;
                        }
                        if ((ch.Flags & GaspClip.FlagScale) != 0)
                        {
                            sclO = new Float3(sO[oo], sO[oo + 1], sO[oo + 2]);
                            sclM = new Float3(sM[om], sM[om + 1], sM[om + 2]);
                        }
                        lO[node] = Matrix.Transformation(sclO, rotO, posO);
                        lM[node] = Matrix.Transformation(sclM, rotM, posM);
                    }
                    skel.BuildWorld(lO, wO);
                    skel.BuildWorld(lM, wM);
                    for (int bi = 0; bi < skel.Count; bi++)
                    {
                        var expect = MirrorMatrixX(wO[bi]);
                        float d = MatrixDistance(wM[bi], expect);
                        if (d > worldErr) worldErr = d;
                    }
                    mirrorWorldOk = worldErr < 1e-2f;
                }
                Check("mirror.dataAndWorld", mirrorLocalOk && mirrorWorldOk,
                    $"localErr={localErr:F6} worldErr={worldErr:F4} clip={(mirrorMapOk && addedMirror >= 1 ? srcList[0].Name : "-")}");
            }

            // 13) 环境感知运动匹配（Environment-aware Motion Matching）：
            //     逐姿态环境特征（轮廓椭圆 + 高度区间）、log-barrier 障碍罚分、高度门控、evasion 方向权重、模型空间换算。
            {
                // 13.A) 环境特征烘焙：全库逐姿态 15 float（3 horizon × [主轴X, 主轴Z, 副半轴, 最低高, 最高高]）。
                bool envBaked = mdb.HasEnvironmentFeatures
                    && mdb.PoseEnvFeatures.Length == mdb.Poses.Count * GaspFeatureSchema.EnvDim;
                bool envFinite = envBaked;
                if (envBaked)
                {
                    for (int i = 0; i < mdb.PoseEnvFeatures.Length && envFinite; i++)
                    {
                        float v = mdb.PoseEnvFeatures[i];
                        if (float.IsNaN(v) || float.IsInfinity(v))
                            envFinite = false;
                    }
                }
                int walkMid = walkClip >= 0 ? FindClip(db, "M_Neutral_Walk_Loop_F") : -1;
                float walkMaxH = 0f, walkMinH = 0f, walkPrimary = 0f, walkSecondary = 0f;
                if (envBaked && walkMid >= 0)
                {
                    int poseIdx = mdb.ClipFirstPose[walkMid] + db.Clips[walkMid].FrameCount / 2;
                    int o = poseIdx * GaspFeatureSchema.EnvDim;
                    walkPrimary = Mathf.Sqrt(mdb.PoseEnvFeatures[o] * mdb.PoseEnvFeatures[o]
                        + mdb.PoseEnvFeatures[o + 1] * mdb.PoseEnvFeatures[o + 1]);
                    walkSecondary = mdb.PoseEnvFeatures[o + 2];
                    walkMinH = mdb.PoseEnvFeatures[o + 3];
                    walkMaxH = mdb.PoseEnvFeatures[o + 4];
                }
                bool walkEnvSane = envBaked && walkMaxH > 130f && walkMaxH < 205f
                    && walkMinH > -10f && walkMinH < 40f
                    && walkPrimary > 15f && walkPrimary < 110f
                    && walkSecondary > 10f && walkSecondary < 80f;
                // 蹲伏库的全身最高高度应显著低于站立行走（高度门控能区分下蹲/站立）。
                int crouchLoop = FindClip(db, "M_Neutral_Crouch_Loop_F");
                float crouchMaxH = 0f, crouchMinH = 0f;
                bool crouchLower = false;
                if (envBaked && harnessCrouchDb != null && harnessCrouchDb.HasEnvironmentFeatures && crouchLoop >= 0)
                {
                    int poseIdx = harnessCrouchDb.ClipFirstPose[crouchLoop] + db.Clips[crouchLoop].FrameCount / 2;
                    int o = poseIdx * GaspFeatureSchema.EnvDim;
                    crouchMinH = harnessCrouchDb.PoseEnvFeatures[o + 3];
                    crouchMaxH = harnessCrouchDb.PoseEnvFeatures[o + 4];
                    crouchLower = crouchMaxH < walkMaxH - 20f;
                }
                Check("env.featuresBaked", envBaked && envFinite && walkEnvSane && crouchLower,
                    $"poses={mdb.Poses.Count} dim={GaspFeatureSchema.EnvDim} finite={envFinite} walkMaxH={walkMaxH:F0} walkMinH={walkMinH:F0} primary={walkPrimary:F0} secondary={walkSecondary:F0} crouchMaxH={crouchMaxH:F0} crouchMinH={crouchMinH:F0}");

                // 13.B) 纯数学：log-barrier 单调性、点到椭圆距离、高度重叠判据。
                float pen0 = GaspEnvironmentMath.BarrierPenalty(0f, 60f);
                float pen10 = GaspEnvironmentMath.BarrierPenalty(10f, 60f);
                float pen40 = GaspEnvironmentMath.BarrierPenalty(40f, 60f);
                float pen60 = GaspEnvironmentMath.BarrierPenalty(60f, 60f);
                bool barrierOk = pen0 > pen10 && pen10 > pen40 && pen40 > 0f && pen60 == 0f
                    && !float.IsNaN(pen0) && !float.IsInfinity(pen0);
                // 椭圆：中心原点、主轴 +Z、半轴 40 / 20
                float eAhead = GaspEnvironmentMath.DistancePointToEllipse(0f, 0f, 0f, 1f, 40f, 20f, 0f, 60f);
                float eSide = GaspEnvironmentMath.DistancePointToEllipse(0f, 0f, 0f, 1f, 40f, 20f, 50f, 0f);
                float eInside = GaspEnvironmentMath.DistancePointToEllipse(0f, 0f, 0f, 1f, 40f, 20f, 0f, 10f);
                bool ellipseOk = Mathf.Abs(eAhead - 20f) < 1.5f && Mathf.Abs(eSide - 30f) < 1.5f && eInside == 0f;
                bool heightGateOk = GaspEnvironmentMath.HeightOverlap(0f, 170f, 0f, 60f)
                    && !GaspEnvironmentMath.HeightOverlap(80f, 170f, 0f, 60f)
                    && GaspEnvironmentMath.HeightOverlap(0f, 170f, 110f, 400f)
                    && !GaspEnvironmentMath.HeightOverlap(0f, 100f, 110f, 400f);
                Check("env.math", barrierOk && ellipseOk && heightGateOk,
                    $"pen(0/10/40/60)={pen0:F3}/{pen10:F3}/{pen40:F3}/{pen60:F3} ellipseAhead={eAhead:F1} ellipseSide={eSide:F1} inside={eInside:F1} heightGate={heightGateOk}");

                // 13.C) 高度门控：低檐只罚站立、不罚蹲伏；矮障碍只罚贴地姿态、不罚越过它的高度区间。
                float mfx = -Mathf.Sin(mdb.ForwardYaw);
                float mfz = Mathf.Cos(mdb.ForwardYaw);
                if (envBaked && harnessCrouchDb != null && harnessCrouchDb.HasEnvironmentFeatures && walkMid >= 0 && crouchLoop >= 0)
                {
                    int standPose = mdb.ClipFirstPose[walkMid] + db.Clips[walkMid].FrameCount / 2;
                    int crouchPose = harnessCrouchDb.ClipFirstPose[crouchLoop] + db.Clips[crouchLoop].FrameCount / 2;
                    float ceilingH = (walkMaxH + crouchMaxH) * 0.5f;
                    var ceilingEnv = new GaspEnvironmentContext { ObstacleThreshold = 60f, PenaltyScale = 300f, Anticipation = 1f, TargetSpeed = 0f, HeightAware = true };
                    // 低檐：位于模型前方 80cm，占用高度 [ceilingH, 400]
                    ceilingEnv.AddObstacle(mfx * 80f, mfz * 80f, 25f, ceilingH, 400f);
                    float standCeilPen = GaspEnvironmentMath.PosePenalty(mdb, standPose, ceilingEnv, out _);
                    float crouchCeilPen = GaspEnvironmentMath.PosePenalty(harnessCrouchDb, crouchPose, ceilingEnv, out _);
                    // 矮障碍：占用高度 [0, 40]（贴地），站立/蹲伏姿态高度区间都与之重叠 → 均被罚；
                    // 关闭高度门控时罚分一致（验证门控只在高度不重叠时放行）。
                    var lowEnv = new GaspEnvironmentContext { ObstacleThreshold = 60f, PenaltyScale = 300f, Anticipation = 1f, TargetSpeed = 0f, HeightAware = true };
                    lowEnv.AddObstacle(mfx * 30f, mfz * 30f, 20f, 0f, 40f);
                    float lowPenStand = GaspEnvironmentMath.PosePenalty(mdb, standPose, lowEnv, out _);
                    lowEnv.HeightAware = false;
                    float lowPenStandNoGate = GaspEnvironmentMath.PosePenalty(mdb, standPose, lowEnv, out _);
                    bool heightOk = standCeilPen > 0f && crouchCeilPen < standCeilPen * 0.25f
                        && lowPenStand > 0f && Mathf.Abs(lowPenStandNoGate - lowPenStand) < 1e-3f;
                    Check("env.heightGate", heightOk,
                        $"ceilH={ceilingH:F0} standCeilPen={standCeilPen:F1} crouchCeilPen={crouchCeilPen:F1} lowPen={lowPenStand:F1} lowPenNoGate={lowPenStandNoGate:F1}");
                }
                else
                {
                    Check("env.heightGate", false, "env features / crouch db missing");
                }

                // 13.D) 障碍罚分改变检索结果：正前方立柱挡住默认步态路径 → 选中候选的碰撞罚分必须更低。
                var envQuery = new float[GaspFeatureSchema.Dimension];
                var envMatcher = new GaspMotionMatcher { Database = mdb };
                if (walkClip >= 0)
                {
                    var envInitial = new GaspPoseBuffer(skel.Count);
                    var envScratch = new float[Math.Max(db.MaxStride, 1)];
                    GaspPoseUtil.SampleClip(db.Clips[walkClip], 0.3f, skel, envInitial, envScratch);
                    var envLocal = new Matrix[skel.Count];
                    var envComp = new Matrix[skel.Count];
                    GaspPoseUtil.ComposeComponent(envInitial, skel, envLocal, envComp, true);
                    var envQb = new GaspQueryBuilder(skel, envComp, mdb.ForwardYaw);
                    float walkSpeed = mdb.ClipNominalSpeed[walkClip];
                    var envWalkInput = new GaspMotionInput
                    {
                        Position = Vector3.Zero,
                        Yaw = 0f,
                        Velocity = new Vector3(0f, 0f, walkSpeed),
                        DesiredVelocityLocal = RotY(new Vector3(0f, 0f, walkSpeed), -mdb.ForwardYaw),
                        HasInput = true,
                        Grounded = true,
                    };
                    envQb.Build(envWalkInput, 1f / 60f, envQuery);

                    var emptyEnv = new GaspEnvironmentContext();
                    mdb.Search(envQuery, -1, 0f, 0f, 0f, recent, -10f, 1, out var noEnvBest, out _);
                    mdb.Search(envQuery, -1, 0f, 0f, 0f, recent, -10f, 1, out var emptyEnvBest, out _, environment: emptyEnv);
                    bool emptySame = noEnvBest.PoseIndex == emptyEnvBest.PoseIndex
                        && noEnvBest.Cost == emptyEnvBest.Cost && emptyEnvBest.EnvPenalty == 0f;

                    var pillarEnv = new GaspEnvironmentContext { ObstacleThreshold = 60f, PenaltyScale = 300f, Anticipation = 2f, TargetSpeed = walkSpeed, HeightAware = true };
                    pillarEnv.AddObstacle(mfx * 90f, mfz * 90f, 25f, 0f, 200f);
                    mdb.Search(envQuery, -1, 0f, 0f, 0f, recent, -10f, 1, out var envBest, out _, environment: pillarEnv);
                    float penNoEnv = GaspEnvironmentMath.PosePenalty(mdb, noEnvBest.PoseIndex, pillarEnv, out float nearestNoEnv);
                    float penEnv = GaspEnvironmentMath.PosePenalty(mdb, envBest.PoseIndex, pillarEnv, out float nearestEnv);
                    bool envSearchOk = envBest.Valid && penNoEnv > 1f
                        && penEnv <= penNoEnv + 1e-3f
                        && Mathf.Abs(envBest.EnvPenalty - penEnv) <= 1e-2f * Mathf.Max(1f, penEnv)
                        && envBest.Cost > 0f;
                    Check("env.obstaclePenalty", emptySame && envSearchOk,
                        $"emptySame={emptySame} noEnv={db.Clips[noEnvBest.Clip].Name}:{noEnvBest.Frame} pen0={penNoEnv:F1} nearest0={nearestNoEnv:F1} env={db.Clips[envBest.Clip].Name}:{envBest.Frame} pen1={penEnv:F1} nearest1={nearestEnv:F1} applied={envBest.EnvPenalty:F1} cost={envBest.Cost:F1}");

                    // 13.D1) 窄通道（参考实现 Narrow Corridor）：两侧贴墙时环境检索应改选更窄/更慢的候选（收缩轮廓/降速）。
                    {
                        float rx = mfz, rz = -mfx; // 模型空间右向
                        var corridorEnv = new GaspEnvironmentContext { ObstacleThreshold = 60f, PenaltyScale = 300f, Anticipation = 2f, TargetSpeed = walkSpeed, HeightAware = true };
                        for (int c = 0; c < 3; c++)
                        {
                            float ahead = 30f + c * 60f;
                            corridorEnv.AddObstacle(mfx * ahead + rx * 45f, mfz * ahead + rz * 45f, 18f, 0f, 200f);
                            corridorEnv.AddObstacle(mfx * ahead - rx * 45f, mfz * ahead - rz * 45f, 18f, 0f, 200f);
                        }
                        mdb.Search(envQuery, -1, 0f, 0f, 0f, recent, -10f, 1, out var corridorBest, out _, environment: corridorEnv);
                        float corridorPenNoEnv = GaspEnvironmentMath.PosePenalty(mdb, noEnvBest.PoseIndex, corridorEnv, out _);
                        float corridorPenBest = GaspEnvironmentMath.PosePenalty(mdb, corridorBest.PoseIndex, corridorEnv, out _);
                        int cOff = noEnvBest.PoseIndex * GaspFeatureSchema.EnvDim;
                        int eOff = corridorBest.PoseIndex * GaspFeatureSchema.EnvDim;
                        float noEnvSecondary = mdb.PoseEnvFeatures[cOff + 2];
                        float envSecondary = mdb.PoseEnvFeatures[eOff + 2];
                        bool corridorOk = corridorBest.Valid && corridorPenNoEnv > 1f
                            && corridorPenBest <= corridorPenNoEnv + 1e-3f
                            && corridorBest.EnvPenalty < corridorPenNoEnv
                            && (envSecondary < noEnvSecondary || mdb.ClipNominalSpeed[corridorBest.Clip] < mdb.ClipNominalSpeed[noEnvBest.Clip]);
                        Check("env.narrowCorridor", corridorOk,
                            $"noEnv={db.Clips[noEnvBest.Clip].Name} v={mdb.ClipNominalSpeed[noEnvBest.Clip]:F0} sec={noEnvSecondary:F0} pen0={corridorPenNoEnv:F1} | env={db.Clips[corridorBest.Clip].Name} v={mdb.ClipNominalSpeed[corridorBest.Clip]:F0} sec={envSecondary:F0} pen1={corridorPenBest:F1}");

                        // 窄通道侧身横移：KD128 运行时也必须选到窄轮廓侧身剪辑（旧实现选到宽轮廓 Circle_Strafe_L，
                        // 环境罚分 >1400、姿态副半轴 34）。新增窄轮廓候选补充后应与全库最优相当。
                        {
                            var latQuery = new float[GaspFeatureSchema.Dimension];
                            var latInput = new GaspMotionInput
                            {
                                Position = Vector3.Zero,
                                Yaw = 0f,
                                Velocity = RotY(new Vector3(walkSpeed, 0f, 0f), mdb.ForwardYaw),
                                DesiredVelocityLocal = new Vector3(walkSpeed, 0f, 0f),
                                HasInput = true,
                                Grounded = true,
                            };
                            envQb.Build(latInput, 1f / 60f, latQuery);
                            // 窄缝沿运动方向（模型 +X 左）延伸、两侧贴墙（模型前后 ±45cm，净宽 54cm）：
                            // 角色横移侧身穿过窄缝，这才是“狭窄处侧身”的真实几何。
                            var strafeEnv = new GaspEnvironmentContext { ObstacleThreshold = 60f, PenaltyScale = 300f, Anticipation = 2f, TargetSpeed = walkSpeed, HeightAware = true };
                            for (int c = 0; c < 3; c++)
                            {
                                float ahead = 30f + c * 60f;
                                strafeEnv.AddObstacle(ahead, 45f, 18f, 0f, 200f);
                                strafeEnv.AddObstacle(ahead, -45f, 18f, 0f, 200f);
                            }
                            mdb.Search(latQuery, -1, 0f, 0f, 0f, recent, -10f, 1, out var latKd, out _,
                                candidateLimit: 128, environment: strafeEnv, groundSlopeDegrees: 0f, steadyLocomotion: true);
                            mdb.Search(latQuery, -1, 0f, 0f, 0f, recent, -10f, 1, out var latFull, out _,
                                environment: strafeEnv, groundSlopeDegrees: 0f, steadyLocomotion: true);
                            float latSec = mdb.PoseEnvFeatures[latKd.PoseIndex * GaspFeatureSchema.EnvDim + 2];
                            float latFullSec = mdb.PoseEnvFeatures[latFull.PoseIndex * GaspFeatureSchema.EnvDim + 2];
                            // 窄缝侧身验收：KD128 运行时选片必须与全库最优同量级，且是“循环侧移”剪辑
                            //（Loop=true、名义方向贴合横移 ±20°、速度贴合输入 70%~130%、轮廓副半轴 ≤21），
                            // 避免选到非循环斜行/转向剪辑（播到尾部回切 → 无侧身效果/卡住）。
                            var lv = latKd.Clip >= 0 ? mdb.ClipNominalVelocity[latKd.Clip] : Vector3.Zero;
                            float latAng = Mathf.Atan2(lv.X, lv.Z) * 57.29578f;
                            float latSpd = Mathf.Sqrt(lv.X * lv.X + lv.Z * lv.Z);
                            bool latLoop = latKd.Clip >= 0 && db.Clips[latKd.Clip].Loop;
                            bool latOk = latKd.PoseIndex >= 0 && latLoop
                                         && Mathf.Abs(latAng - 90f) <= 20f
                                         && latSpd >= walkSpeed * 0.7f && latSpd <= walkSpeed * 1.3f
                                         && latSec <= 21f && latKd.Cost <= latFull.Cost + 30f;
                            Check("env.narrowStrafe", latOk,
                                $"kd={db.Clips[latKd.Clip].Name}:{latKd.Frame} loop={latLoop} ang={latAng:F0} spd={latSpd:F0} pen={latKd.EnvPenalty:F0} cost={latKd.Cost:F0} sec={latSec:F0} | "
                                + $"full={db.Clips[latFull.Clip].Name} cost={latFull.Cost:F0} sec={latFullSec:F0}");

                            // 13.E) 侧身横移循环（窄通道）：同剪辑续播掉出 KD 候选时不应每 8~10 帧回切同一历史帧
                            //（v24 修复前 switches≈14/120f、CurrentTime 反复回跳→原地踏步/动画滞涩）。
                            // 用真实 Matcher 逐帧跑 120 帧，要求换剪辑（同剪辑软驻留回切）≤8 次。
                            {
                                var loopMatcher = new GaspMotionMatcher
                                {
                                    Database = mdb,
                                    CandidateLimit = 128,
                                    Environment = strafeEnv,
                                    GroundSlopeDegrees = 0f,
                                    SteadyLocomotion = true,
                                };
                                int loopSwitches = 0;
                                float lt = 0f;
                                for (int f = 0; f < 120; f++)
                                {
                                    lt += 1f / 60f;
                                    loopMatcher.Update(latQuery, 1f / 60f, lt, 150f, 150f, 1, 0f, 1f);
                                    if (loopMatcher.LastSwitched)
                                        loopSwitches++;
                                }
                                bool loopOk = loopSwitches <= 4 && loopMatcher.Current.Clip >= 0 && db.Clips[loopMatcher.Current.Clip].Loop;
                                Check("env.narrowStrafeLoop", loopOk,
                                    $"switches={loopSwitches}/120f clip={db.Clips[loopMatcher.Current.Clip].Name} "
                                    + $"finalT={loopMatcher.CurrentTime:F2} cost={loopMatcher.LastCost:F0} pen={loopMatcher.LastEnvironmentPenalty:F0}");
                            }


                        }
                    }

                    // 13.D2) 运行时默认走 KD 候选路径（CandidateLimit=128）：绕行候选由"环境候选补充"纳入，
                    //        选中候选的障碍罚分必须显著低于"无环境时 KD 选出的候选"，且与全库暴力检索同量级。
                    int denseLimit = 128;
                    mdb.Search(envQuery, -1, 0f, 0f, 0f, recent, -10f, 1, out var kdNoEnv, out _, candidateLimit: denseLimit);
                    mdb.Search(envQuery, -1, 0f, 0f, 0f, recent, -10f, 1, out var kdEnvBest, out _, candidateLimit: denseLimit, environment: pillarEnv);
                    float kdPenNoEnv = GaspEnvironmentMath.PosePenalty(mdb, kdNoEnv.PoseIndex, pillarEnv, out _);
                    float kdPenEnv = GaspEnvironmentMath.PosePenalty(mdb, kdEnvBest.PoseIndex, pillarEnv, out _);
                    bool kdOk = kdEnvBest.Valid && kdPenNoEnv > 1f && kdPenEnv < kdPenNoEnv * 0.5f
                        && kdPenEnv <= penEnv * 1.5f + 50f
                        && Mathf.Abs(kdEnvBest.EnvPenalty - kdPenEnv) <= 1e-2f * Mathf.Max(1f, kdPenEnv);
                    Check("env.kdCandidatePath", kdOk,
                        $"kdNoEnv={db.Clips[kdNoEnv.Clip].Name}:{kdNoEnv.Frame} pen0={kdPenNoEnv:F1} kdEnv={db.Clips[kdEnvBest.Clip].Name}:{kdEnvBest.Frame} pen1={kdPenEnv:F1} brute={db.Clips[envBest.Clip].Name}:{envBest.Frame} brutePen={penEnv:F1}");
                }
                else
                {
                    Check("env.obstaclePenalty", false, "walkClip missing");
                    Check("env.kdCandidatePath", false, "walkClip missing");
                }

                // 13.D3) 高度门控"起跳越过矮障碍"：Air 库的腾空姿态（GASP_JumpLoop）高度区间抬到矮障碍之上 → 不罚分；
                //        关闭高度门控时同一姿态被水平罚分（证明是门控放行而非没有碰撞）；站立行走姿态在矮障碍下仍被罚。
                {
                    var airDb = new GaspMotionDatabase();
                    airDb.Build(db, skel, GaspClipTag.Air);
                    int jumpLoop = FindClip(db, "GASP_JumpLoop");
                    int jumpPose = -1;
                    float jumpMinH = 0f, jumpMaxH = 0f;
                    if (airDb.IsBuilt && airDb.HasEnvironmentFeatures && jumpLoop >= 0 && airDb.ClipFirstPose[jumpLoop] >= 0)
                    {
                        int firstP = airDb.ClipFirstPose[jumpLoop];
                        int jumpFrames = db.Clips[jumpLoop].FrameCount;
                        for (int f = 0; f < jumpFrames; f++)
                        {
                            int pose = firstP + f;
                            // 取 3 个 horizon 里“最低点”的最小值，保证整个预测区间都腾空在障碍之上
                            float minAll = float.MaxValue, maxAll = 0f;
                            for (int h = 0; h < GaspFeatureSchema.EnvHorizonCount; h++)
                            {
                                int o = pose * GaspFeatureSchema.EnvDim + h * GaspFeatureSchema.EnvPerHorizonDim;
                                minAll = Mathf.Min(minAll, airDb.PoseEnvFeatures[o + 3]);
                                maxAll = Mathf.Max(maxAll, airDb.PoseEnvFeatures[o + 4]);
                            }
                            if (minAll > jumpMinH)
                            {
                                jumpMinH = minAll;
                                jumpMaxH = maxAll;
                                jumpPose = pose;
                            }
                        }
                    }
                    bool jumpOk = false;
                    string jumpDetail = "air db / GASP_JumpLoop missing";
                    if (jumpPose >= 0 && walkMid >= 0)
                    {
                        float topH = Mathf.Max(4f, jumpMinH * 0.6f);
                        var lowObstacle = new GaspEnvironmentContext { ObstacleThreshold = 60f, PenaltyScale = 300f, Anticipation = 1f, TargetSpeed = 0f, HeightAware = true };
                        lowObstacle.AddObstacle(mfx * 40f, mfz * 40f, 20f, 0f, topH);
                        float jumpPen = GaspEnvironmentMath.PosePenalty(airDb, jumpPose, lowObstacle, out _);
                        lowObstacle.HeightAware = false;
                        float jumpPenNoGate = GaspEnvironmentMath.PosePenalty(airDb, jumpPose, lowObstacle, out _);
                        lowObstacle.HeightAware = true;
                        int standPose = mdb.ClipFirstPose[walkMid] + db.Clips[walkMid].FrameCount / 2;
                        float standPen = GaspEnvironmentMath.PosePenalty(mdb, standPose, lowObstacle, out _);
                        jumpOk = jumpPen < 1e-3f && jumpPenNoGate > 1f && standPen > 1f
                            && jumpMinH > 15f && jumpMaxH > jumpMinH;
                        jumpDetail = $"jumpMinH={jumpMinH:F0} jumpMaxH={jumpMaxH:F0} obstacleTop={topH:F0} jumpPen={jumpPen:F2} jumpPenNoGate={jumpPenNoGate:F1} standPen={standPen:F1} airPoses={airDb.Poses.Count}";
                    }
                    Check("env.heightGateJump", jumpOk, jumpDetail);
                }

                // 13.E) evasion 方向权重自适应：两侧贴近障碍（窄通道）→ 方向通道权重下降；障碍移开 → 恢复 1。
                if (walkClip >= 0)
                {
                    float sideX = mfz, sideZ = -mfx; // 模型空间右向
                    var evasionEnv = new GaspEnvironmentContext { ObstacleThreshold = 60f, PenaltyScale = 300f, Anticipation = 2f, TargetSpeed = mdb.ClipNominalSpeed[walkClip], Evasion = 0.01f, HeightAware = true };
                    evasionEnv.AddObstacle(sideX * 55f, sideZ * 55f, 20f, 0f, 200f);
                    evasionEnv.AddObstacle(-sideX * 55f, -sideZ * 55f, 20f, 0f, 200f);
                    envMatcher.Environment = evasionEnv;
                    float now = 0f;
                    for (int i = 0; i < 20; i++)
                    {
                        envMatcher.Update(envQuery, 1f / 60f, now, 150f, 150f, 1);
                        now += 1f / 60f;
                    }
                    float nearScale = envMatcher.DirectionWeightScale;
                    float nearDist = envMatcher.LastObstacleDistance;
                    evasionEnv.Clear();
                    for (int i = 0; i < 6; i++)
                    {
                        envMatcher.Update(envQuery, 1f / 60f, now, 150f, 150f, 1);
                        now += 1f / 60f;
                    }
                    float farScale = envMatcher.DirectionWeightScale;
                    bool evasionOk = envMatcher.HasCurrent && nearScale < 0.95f && nearDist < 60f
                        && farScale > 0.999f && envMatcher.LastEnvironmentPenalty >= 0f;
                    Check("env.evasionWeight", evasionOk,
                        $"nearScale={nearScale:F3} nearDist={nearDist:F1} farScale={farScale:F3} clip={(envMatcher.HasCurrent ? db.Clips[envMatcher.Current.Clip].Name : "-")}");
                }
                else
                {
                    Check("env.evasionWeight", false, "walkClip missing");
                }

                // 13.F) 探测器世界→模型空间换算：与 GaspQueryBuilder 轨迹换算同口径（local = RotY(world - pos, -yaw - forwardYaw)），高度相对脚下。
                {
                    var sensor = new GaspEnvironmentSensor();
                    var actorPos = new Vector3(100f, 50f, 200f);
                    float yaw = 0.3f;
                    float forwardYaw = mdb.ForwardYaw;
                    sensor.WorldObstacles.Add(new GaspWorldObstacle
                    {
                        Point = new Vector3(150f, 50f, 260f),
                        Radius = 20f,
                        MinY = 50f,
                        MaxY = 170f,
                    });
                    var ctx = new GaspEnvironmentContext();
                    sensor.FillModelSpace(actorPos, yaw, forwardYaw, ctx);
                    var delta = new Vector3(150f - actorPos.X, 0f, 260f - actorPos.Z);
                    var expect = RotY(delta, -yaw - forwardYaw);
                    bool sensorOk = ctx.Obstacles.Count == 1
                        && Mathf.Abs(ctx.Obstacles[0].Center.X - expect.X) < 1e-3f
                        && Mathf.Abs(ctx.Obstacles[0].Center.Y - expect.Z) < 1e-3f
                        && Mathf.Abs(ctx.Obstacles[0].Radius - 20f) < 1e-4f
                        && Mathf.Abs(ctx.Obstacles[0].MinHeight - 0f) < 1e-3f
                        && Mathf.Abs(ctx.Obstacles[0].MaxHeight - 120f) < 1e-3f;
                    float gotX = ctx.Obstacles.Count > 0 ? ctx.Obstacles[0].Center.X : 0f;
                    float gotZ = ctx.Obstacles.Count > 0 ? ctx.Obstacles[0].Center.Y : 0f;
                    float gotH = ctx.Obstacles.Count > 0 ? ctx.Obstacles[0].MaxHeight : 0f;
                    Check("env.sensorModelSpace", sensorOk,
                        $"center=({gotX:F1},{gotZ:F1}) expect=({expect.X:F1},{expect.Z:F1}) height={gotH:F0}");
                }

                // 13.G) 能力 motion 配置 → 运动意图 → 环境参数覆盖（environmentAware / environmentEvasion / environmentAnticipation）。
                {
                    var envRt = new GASAbilityRuntime();
                    envRt.Clock = () => 1f;
                    envRt.Initialize(null, null);
                    var envDef = new AbilityDefinition
                    {
                        ability = "GA_HarnessEnv",
                        type = "HarnessEnv",
                        priority = 70,
                        motion = new MotionDefinition
                        {
                            environmentAware = false,
                            environmentEvasion = 0.25f,
                            environmentAnticipation = 3.5f,
                        },
                    };
                    var envHandle = envRt.GrantAbility(envDef, 1, true);
                    var envIntent = envRt.BuildMotionIntent();
                    bool envIntentOk = envHandle.IsValid && envIntent.EnvironmentAware == false
                        && envIntent.EnvironmentEvasion.HasValue && Mathf.Abs(envIntent.EnvironmentEvasion.Value - 0.25f) < 1e-4f
                        && envIntent.EnvironmentAnticipation.HasValue && Mathf.Abs(envIntent.EnvironmentAnticipation.Value - 3.5f) < 1e-4f;
                    envRt.RemoveAbility(envHandle);
                    var clearedIntent = envRt.BuildMotionIntent();
                    bool envClearedOk = clearedIntent.EnvironmentAware == null && clearedIntent.EnvironmentEvasion == null
                        && clearedIntent.EnvironmentAnticipation == null;
                    Check("env.abilityIntent", envIntentOk && envClearedOk,
                        $"aware={envIntent.EnvironmentAware} evasion={envIntent.EnvironmentEvasion} anticipation={envIntent.EnvironmentAnticipation} cleared={envClearedOk}");
                }
            }

            Console.WriteLine($"summary pass={_pass} fail={_fail}");
            return _fail == 0 ? 0 : 2;
        }

        private static string FindContentRoot()
        {
            var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "HundunWorld", "Content", "GAS");
                if (File.Exists(Path.Combine(candidate, "Attributes.json")))
                    return candidate;
                candidate = Path.Combine(dir.FullName, "Content", "GAS");
                if (File.Exists(Path.Combine(candidate, "Attributes.json")))
                    return candidate;
            }
            return Path.Combine(Directory.GetCurrentDirectory(), "HundunWorld", "Content", "GAS");
        }

        private static void SetBind(string[] names, Transform[] bind, string name, Vector3 pos)
        {
            for (int i = 0; i < names.Length; i++)
            {
                if (string.Equals(names[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    bind[i] = new Transform(pos);
                    return;
                }
            }
        }

        private static int FindClip(GaspAnimationDatabase db, string token)
        {
            for (int i = 0; i < db.Clips.Count; i++)
            {
                if (db.Clips[i].Name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                    return i;
            }
            return -1;
        }

        private static string Family(string name)
        {
            if (name.IndexOf("Walk", StringComparison.OrdinalIgnoreCase) >= 0) return "walk";
            if (name.IndexOf("Run", StringComparison.OrdinalIgnoreCase) >= 0) return "run";
            if (name.IndexOf("Sprint", StringComparison.OrdinalIgnoreCase) >= 0) return "sprint";
            if (name.IndexOf("Turn", StringComparison.OrdinalIgnoreCase) >= 0) return "turn";
            if (name.IndexOf("Stop", StringComparison.OrdinalIgnoreCase) >= 0) return "stop";
            if (name.IndexOf("Transition", StringComparison.OrdinalIgnoreCase) >= 0) return "transition";
            if (name.IndexOf("Secondary", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Idle", StringComparison.OrdinalIgnoreCase) >= 0) return "idle";
            return "other";
        }
    }
}
