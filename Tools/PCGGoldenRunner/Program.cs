// PCG golden-value probe - runs the real plugin noise/RNG sources with no engine present.
// See PCGGoldenRunner.csproj for why this exists.
//
// The EXPECTED table below is copied verbatim from
// HundunWorld/Plugins/PCG/Source/PCG/Tests/PCGNoiseGoldenTests.cs so that this probe answers exactly
// one question: do the constants committed as "golden" match what the shipped code computes?

using System;
using System.Globalization;
using FlaxEngine;
using PCG;
using PCG.Graph;
using PCG.Runtime;

internal static class Program
{
    private const float Tolerance = 1e-6f;
    private static int _fail;
    private static int _pass;

    private static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;

        // 命令行入口：`PCGGoldenRunner <描述文件.pcgspec>` 只把描述编译成图并打印摘要、不跑断言。
        // 有了它，"描述 → 图"这条链路不必开编辑器就能被验证——仓库里那份示例描述就是拿它核对的。
        //
        // `--emit <描述文件> <输出图.json>`：把编译结果写成体积能直接读的图文件。
        // 场景里的体积读的是 Content/PCG/Graphs 下的 JSON，而"描述"只是人写的源；
        // 没有这条出口，改一次描述就得开编辑器点一次「生成」。
        if (args != null && args.Length >= 3 &&
            string.Equals(args[0], "--emit", StringComparison.OrdinalIgnoreCase))
        {
            var emit = PCGSpecFile.TryLoad(args[1], null);

            if (!emit.Ok)
            {
                Console.WriteLine($"FAIL {emit.Error}");
                return 1;
            }

            try
            {
                string json = PCGGraphJson.ToJson(emit.Graph);
                System.IO.File.WriteAllText(args[2], json, new System.Text.UTF8Encoding(false));
                Console.WriteLine($"OK {emit.Graph.Name}: {emit.Graph.NodeCount} node(s) -> {args[2]}" +
                                  (emit.Warnings.Count > 0
                                      ? $" | warnings: {string.Join(" / ", emit.Warnings)}"
                                      : string.Empty));
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"FAIL 写出图失败：{ex.Message}");
                return 1;
            }
        }

        if (args != null && args.Length > 0 &&
            string.Equals(args[0], "--pack", StringComparison.OrdinalIgnoreCase))
        {
            return RunPackBuild(args);
        }

        if (args != null && args.Length > 0 && System.IO.File.Exists(args[0]))
        {
            // `.pcgscene`：只校验、不落地。这是"推之前先看一眼"的那一步——
            // 一份文档在现场被拒时，最想知道的正是"它到底哪里不合法"，而这一步不需要开编辑器。
            if (args[0].EndsWith(".pcgscene", StringComparison.OrdinalIgnoreCase))
            {
                string text = System.IO.File.ReadAllText(args[0]);
                bool ok = PCGSceneDocJson.TryParse(text, out var scene, out string sceneError);

                Console.WriteLine(ok
                    ? $"OK #{scene.Revision} {scene.Name}: {scene.Areas.Length} 个区域, " +
                      $"{scene.Graphs.Length} 张随文档的图, 校验和 {(string.IsNullOrEmpty(scene.Checksum) ? "未带" : scene.Checksum.Substring(0, Math.Min(16, scene.Checksum.Length)))}"
                    : $"FAIL {sceneError}");

                if (ok)
                {
                    var plan = PCGScenePlan.Build(null, scene, out string planError);
                    Console.WriteLine(plan != null
                        ? $"首次落地将：{plan.Summary()}"
                        : $"算不出计划：{planError}");
                }

                return ok ? 0 : 1;
            }

            var cli = PCGSpecFile.TryLoad(args[0], null);

            Console.WriteLine(cli.Ok
                ? $"OK {cli.Graph.Name}: {cli.Graph.NodeCount} node(s), {cli.Graph.EdgeCount} edge(s)" +
                  (cli.Warnings.Count > 0 ? $" | warnings: {string.Join(" / ", cli.Warnings)}" : string.Empty)
                : $"FAIL {cli.Error}");

            return cli.Ok ? 0 : 1;
        }

        Console.WriteLine("== PCG golden-value probe ==");
        Console.WriteLine();

        // ---- Noise golden values (mirror of PCGNoiseGoldenTests.RunAll) ----
        Golden("Value2D(1.5,2.5,7)", PCGSeededNoise.Value2D(1.5f, 2.5f, 7), 0.37029177f);
        Golden("Value2D(-3.25,8.125,1234)", PCGSeededNoise.Value2D(-3.25f, 8.125f, 1234), 0.34668994f);
        Golden("Value3D(0.5,1.5,2.5,99)", PCGSeededNoise.Value3D(0.5f, 1.5f, 2.5f, 99), 0.5949658f);
        Golden("Perlin2D(3.25,-1.75,42)", PCGSeededNoise.Perlin2D(3.25f, -1.75f, 42), 0.46203953f);
        Golden("Perlin2D(0.1,0.2,0)", PCGSeededNoise.Perlin2D(0.1f, 0.2f, 0), 0.5752725f);
        Golden("Worley2D(2.3,4.7,11)", PCGSeededNoise.Worley2D(2.3f, 4.7f, 11), 0.5300377f);
        Golden("Worley3D(0.3,0.7,1.1,9)", PCGSeededNoise.Worley3D(0.3f, 0.7f, 1.1f, 9), 0.5604521f);
        Golden("Fbm2D(1.5,2.5,7,4)", PCGSeededNoise.Fbm2D(1.5f, 2.5f, 7, 4), 0.6414214f);
        Golden("Fbm3D(1.5,2.5,0.5,7,4)", PCGSeededNoise.Fbm3D(1.5f, 2.5f, 0.5f, 7, 4), 0.49215692f);
        Golden("HashToUnit(3,5,1)", PCGSeededNoise.HashToUnit(3, 5, 1), 0.34370285f);

        var rng = new PCGDeterministicRng(1234, 5, 42);
        Golden("RNG(1234,5,42) f1", rng.NextFloat(), 0.35229284f);
        Golden("RNG(1234,5,42) f2", rng.NextFloat(), 0.5995875f);
        Golden("RNG(1234,5,42) f3", rng.NextFloat(), 0.35996407f);

        var rngZero = new PCGDeterministicRng(0, 0, 0);
        Golden("RNG(0,0,0) f1", rngZero.NextFloat(), 0.67721117f);
        Golden("RNG(0,0,0) f2", rngZero.NextFloat(), 0.7455286f);
        Golden("RNG(0,0,0) f3", rngZero.NextFloat(), 0.039548874f);

        Console.WriteLine();
        Console.WriteLine("-- invariants --");

        var kinds = new[]
        {
            PCGNoiseKind.Value2D, PCGNoiseKind.Perlin2D, PCGNoiseKind.Worley2D, PCGNoiseKind.Fbm2D,
            PCGNoiseKind.Value3D, PCGNoiseKind.Worley3D, PCGNoiseKind.Fbm3D,
        };

        bool rangeOk = true;
        float lo = float.MaxValue, hi = float.MinValue;
        for (int i = 0; i < 4000; i++)
        {
            float x = (i % 97) * 0.137f - 6.0f;
            float y = (i / 97) * 0.211f - 4.0f;
            for (int k = 0; k < kinds.Length; k++)
            {
                float v2 = PCGSeededNoise.Sample2D(kinds[k], x, y, i * 7 + k);
                float v3 = PCGSeededNoise.Sample3D(kinds[k], x, y, x * 0.5f, i * 7 + k);
                if (!IsUnit(v2) || !IsUnit(v3))
                    rangeOk = false;
                if (v2 < lo) lo = v2;
                if (v2 > hi) hi = v2;
            }
        }
        Check("kinds stay finite and within [0,1]", rangeOk);
        Check("kinds span most of [0,1]", hi > 0.9f && lo < 0.1f, $"min={lo:F6} max={hi:F6}");

        Check(
            "lattice hash is seed-sensitive",
            PCGSeededNoise.HashToUnit(3, 5, 1) != PCGSeededNoise.HashToUnit(3, 5, 2));

        float maxJump = 0f;
        for (int i = 0; i < 4000; i++)
        {
            float x = i * 0.01f;
            float jump = Math.Abs(
                PCGSeededNoise.Perlin2D(x, 0.37f, 5) - PCGSeededNoise.Perlin2D(x + 0.001f, 0.37f, 5));
            if (jump > maxJump) maxJump = jump;
        }
        Check("Perlin2D is continuous across lattice cells", maxJump < 0.02f, $"maxJump={maxJump:F6}");

        // The invariant that makes incremental execution sound.
        const int Count = 512;
        var full = new float[Count];
        for (int i = 0; i < Count; i++)
            full[i] = new PCGDeterministicRng(777, 3, i).NextRange(-5.0f, 5.0f);

        int mismatches = 0;
        for (int i = 0; i < Count; i++)
        {
            if (new PCGDeterministicRng(777, 3, i).NextRange(-5.0f, 5.0f) != full[i])
                mismatches++;
        }
        Check("isolated per-point recompute equals full-run value", mismatches == 0, $"mismatches={mismatches}");

        Check(
            "distinct streams per node id",
            new PCGDeterministicRng(1234, 5, 0).NextFloat() != new PCGDeterministicRng(1234, 6, 0).NextFloat());

        const int Samples = 100000;
        double mean = 0.0;
        for (int i = 0; i < Samples; i++)
            mean += new PCGDeterministicRng(99, 1, i).NextFloat();
        mean /= Samples;
        Check("RNG mean is near 0.5", Math.Abs((float)mean - 0.5f) < 0.01f, $"mean={mean:F6}");

        Console.WriteLine();
        Console.WriteLine("-- phase 2 node behaviour --");
        PCGGoldenRunner.NodeBehaviourTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- graph json codec --");
        PCGGoldenRunner.GraphJsonTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- sub-graphs and cross-asset cycles --");
        PCGGoldenRunner.SubgraphTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- partitioned generation --");
        PCGGoldenRunner.PartitionTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- node timing report --");
        PCGGoldenRunner.TimingReportTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- mesh surface sampling --");
        PCGGoldenRunner.MeshSamplingTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- parallel sampling --");
        PCGGoldenRunner.ParallelTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- partition cell reuse --");
        PCGGoldenRunner.PartitionCacheTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- self-pruning grid vs brute force --");
        PCGGoldenRunner.PrunerEquivalenceTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- graph clipboard and batch edit --");
        PCGGoldenRunner.ClipboardTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- streaming cell selection --");
        PCGGoldenRunner.StreamingTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- graph effect classification --");
        PCGGoldenRunner.GraphEffectTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- point ops (difference / intersection) --");
        PCGGoldenRunner.PointOpsTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- spline data type --");
        PCGGoldenRunner.SplineTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- texture sampling core --");
        PCGGoldenRunner.TextureSamplingTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- surface alignment --");
        PCGGoldenRunner.SurfaceAlignTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- canvas box ids vs saved pin indices --");
        PCGGoldenRunner.PinSlotTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- split grammar (structured generation) --");
        PCGGoldenRunner.GrammarTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- symbol grammar (production rewriting) --");
        PCGGoldenRunner.SymbolGrammarTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- ray cast projection --");
        PCGGoldenRunner.RayCastProjectTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- scene actors as graph input --");
        PCGGoldenRunner.ActorSamplerTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- procedural geometry core --");
        PCGGoldenRunner.GeometryTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- pipeline level (compile / run / file / effects) --");
        PCGGoldenRunner.PipelineTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- canvas node identities across sessions --");
        PCGGoldenRunner.NodeIdTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- path planning over terrain --");
        PCGGoldenRunner.PathPlannerTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- hydrology over terrain --");
        PCGGoldenRunner.HydrologyTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- biome classification --");
        PCGGoldenRunner.BiomeTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- cave tunnel networks --");
        PCGGoldenRunner.CaveTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- world spec (description -> graph) --");
        // ---- 地形合成纯核 ----
        PCGGoldenRunner.TerrainTests.Run(Check);

        PCGGoldenRunner.SpecTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- 多边形（Polygon2D）与多边形筛选器 --");
        PCGGoldenRunner.PolygonTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- UE5.8 纯核：标签 / 多边形布尔与偏移 / 样条切分 --");
        PCGGoldenRunner.Ue58CoreTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- UE5.8 节点：多边形布尔/偏移、样条切分、地表遮罩 --");
        PCGGoldenRunner.Ue58NodeTestsA.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- UE5.8 节点（B 组）：数据标签、加权生成、群系规则表、手工印章 --");
        PCGGoldenRunner.Ue58NodeTestsB.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- 网格平面切割（布尔差的第一块） --");
        PCGGoldenRunner.MeshCutTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- 洞穴输出的下游消费（几何通道） --");
        PCGGoldenRunner.CavePipelineTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- 布尔交：裁进一个凸体 --");
        PCGGoldenRunner.ClipToConvexTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- literal point source --");
        PCGGoldenRunner.PointListTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- 场景文档（开发期 / 线上 GM 共用的一份描述） --");
        PCGGoldenRunner.SceneDocTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- 图表体检（暴露参数 / 分支是否接入生成器） --");
        PCGGoldenRunner.HealthTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- 线上内容（气候派生 / 分块增量 / 落地账本） --");
        PCGGoldenRunner.LiveContentTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- 线上内容包协议（规范文本 / 签名 / 授权 / AOI 裁剪） --");
        PCGGoldenRunner.LivePackTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- 线上内容 M4（密钥轮换 / 增量请求 / 内容缓存 / fanout） --");
        PCGGoldenRunner.LiveM4Tests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- 线上内容 M5（账本重置 / 缓存字节预算 / 请求边界） --");
        PCGGoldenRunner.LiveM5Tests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- 线上内容 M5.5（生产端按生成键复用） --");
        PCGGoldenRunner.LiveProducerTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- 线上内容 M5.6（内容源：文档 → 分块 → 签名包） --");
        PCGGoldenRunner.LivePackBuildTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- 线上内容 M5.7（气候规划：时刻 + 天气 → 结论） --");
        PCGGoldenRunner.LiveClimateTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- 线上内容 M5.8（客户端信任锚与签名钥匙） --");
        PCGGoldenRunner.LiveTrustTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine("-- 线上内容 M5.9（气候快照：游戏天气 → 出包） --");
        PCGGoldenRunner.LiveClimateSnapshotTests.Run(Check);

        Console.WriteLine();
        Console.WriteLine($"== {_pass} passed, {_fail} failed ==");
        return _fail == 0 ? 0 : 1;
    }

    /// <summary>
    /// `--pack`：把一份场景文档出成一版内容包（写进 <c>PcgLive:PackDirectory</c> 那种目录）。
    /// </summary>
    /// <remarks>
    /// 这是内容源在命令行上的那一端：文档 → 世界分块 → 分块内容 → 签名的包。
    /// 没有<b>来</b>自客户端的任何东西，也没有私钥之外的秘密：它就是一个离线构建步骤。
    /// </remarks>
    private static int RunPackBuild(string[] args)
    {
        string scenePath = null;
        string outputDirectory = null;
        string keyPath = null;
        string climateKey = string.Empty;
        string packId = string.Empty;
        long worldId = 0L;
        float chunkSize = 0.0f;
        int revision = 0;
        bool snapshot = true;
        int climateDay = 0;
        int climateMinutes = -1;
        int weatherPhase = -1;
        float temperatureBias = 0.0f;
        bool planClimate = true;
        string climateSnapshotPath = null;

        for (int i = 1; i < args.Length; i++)
        {
            switch ((args[i] ?? string.Empty).ToLowerInvariant())
            {
            case "--world":
                if (!NextArgument(args, ref i, out string worldText) ||
                    !long.TryParse(worldText, NumberStyles.Integer, CultureInfo.InvariantCulture, out worldId))
                {
                    Console.WriteLine("FAIL --world 需要一个正整数世界 id。");
                    return 1;
                }

                break;

            case "--chunk":
                if (!NextArgument(args, ref i, out string chunkText) ||
                    !float.TryParse(chunkText, NumberStyles.Float, CultureInfo.InvariantCulture, out chunkSize))
                {
                    Console.WriteLine("FAIL --chunk 需要一个正的浮点分块边长。");
                    return 1;
                }

                break;

            case "--out":
                if (!NextArgument(args, ref i, out outputDirectory))
                {
                    Console.WriteLine("FAIL --out 需要一个目录。");
                    return 1;
                }

                break;

            case "--revision":
                if (!NextArgument(args, ref i, out string revisionText) ||
                    !int.TryParse(revisionText, NumberStyles.Integer, CultureInfo.InvariantCulture, out revision))
                {
                    Console.WriteLine("FAIL --revision 需要一个整数修订号。");
                    return 1;
                }

                break;

            case "--climate-key":
                if (!NextArgument(args, ref i, out climateKey))
                {
                    Console.WriteLine("FAIL --climate-key 需要一个值。");
                    return 1;
                }

                break;

            case "--pack-id":
                if (!NextArgument(args, ref i, out packId))
                {
                    Console.WriteLine("FAIL --pack-id 需要一个值。");
                    return 1;
                }

                break;

            case "--key":
                if (!NextArgument(args, ref i, out keyPath))
                {
                    Console.WriteLine("FAIL --key 需要一个私钥 PEM 文件路径。");
                    return 1;
                }

                break;

            case "--day":
                if (!NextArgument(args, ref i, out string dayText) ||
                    !int.TryParse(dayText, NumberStyles.Integer, CultureInfo.InvariantCulture, out climateDay))
                {
                    Console.WriteLine("FAIL --day 需要一个 1..360 的整数（第几天）。");
                    return 1;
                }

                break;

            case "--time":
                if (!NextArgument(args, ref i, out string timeText) || !TryParseClock(timeText, out climateMinutes))
                {
                    Console.WriteLine("FAIL --time 需要 HH:mm（例 14:30）。");
                    return 1;
                }

                break;

            case "--minute":
                if (!NextArgument(args, ref i, out string minuteText) ||
                    !int.TryParse(minuteText, NumberStyles.Integer, CultureInfo.InvariantCulture, out climateMinutes))
                {
                    Console.WriteLine("FAIL --minute 需要一个 0..1439 的整数。");
                    return 1;
                }

                break;

            case "--weather":
                if (!NextArgument(args, ref i, out string weatherText) || !TryParseWeather(weatherText, out weatherPhase))
                {
                    Console.WriteLine("FAIL --weather 只能是 sunny / rain / snow / storm。");
                    return 1;
                }

                break;

            case "--temp-bias":
                if (!NextArgument(args, ref i, out string biasText) ||
                    !float.TryParse(biasText, NumberStyles.Float, CultureInfo.InvariantCulture, out temperatureBias))
                {
                    Console.WriteLine("FAIL --temp-bias 需要一个浮点温度偏移（°C）。");
                    return 1;
                }

                break;

            case "--climate-from":
                if (!NextArgument(args, ref i, out climateSnapshotPath))
                {
                    Console.WriteLine("FAIL --climate-from 需要一个气候快照 JSON 路径（游戏里 /pcg climate export 产出）。");
                    return 1;
                }

                break;

            case "--no-climate":
                planClimate = false;
                break;

            case "--no-snapshot":
                snapshot = false;
                break;

            default:
                if (scenePath == null)
                {
                    scenePath = args[i];
                    break;
                }

                Console.WriteLine($"FAIL 多余的参数：{args[i]}");
                PrintPackUsage();
                return 1;
            }
        }

        if (scenePath == null || outputDirectory == null || worldId <= 0 || chunkSize <= 0.0f)
        {
            PrintPackUsage();
            return 1;
        }

        PCGSceneDoc doc;

        try
        {
            string root = System.IO.File.Exists(scenePath)
                ? scenePath
                : System.IO.Path.Combine(FindRepositoryRoot(), scenePath);

            if (!System.IO.File.Exists(root))
            {
                Console.WriteLine($"FAIL 找不到场景文档：{scenePath}");
                return 1;
            }

            if (!PCGSceneDocJson.TryParse(System.IO.File.ReadAllText(root), out doc, out string docError))
            {
                Console.WriteLine($"FAIL 场景文档不合法：{docError}");
                return 1;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL 读场景文档失败：{ex.GetType().Name}: {ex.Message}");
            return 1;
        }

        string privateKey = string.Empty;
        string keySource = "未配置（不签名）";

        if (!string.IsNullOrEmpty(keyPath))
        {
            try
            {
                privateKey = System.IO.File.ReadAllText(keyPath);
                keySource = $"命令行 --key（{keyPath}）";
            }
            catch (Exception ex)
            {
                Console.WriteLine($"FAIL 读私钥失败：{ex.GetType().Name}: {ex.Message}");
                return 1;
            }
        }
        else
        {
            // 与 Silo 同一口径：优先"只给路径"的环境变量，其次才是整段 PEM。
            string keyFileFromEnvironment = Environment.GetEnvironmentVariable("HUNDUN_PCG_SIGNING_KEY_FILE");

            if (!string.IsNullOrWhiteSpace(keyFileFromEnvironment) &&
                System.IO.File.Exists(keyFileFromEnvironment))
            {
                try
                {
                    privateKey = System.IO.File.ReadAllText(keyFileFromEnvironment);
                    keySource = $"环境变量 HUNDUN_PCG_SIGNING_KEY_FILE（{keyFileFromEnvironment}）";
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"FAIL 读私钥文件失败（{keyFileFromEnvironment}）：{ex.GetType().Name}: {ex.Message}");
                    return 1;
                }
            }
            else
            {
                privateKey = Environment.GetEnvironmentVariable("HUNDUN_PCG_SIGNING_KEY_PEM") ?? string.Empty;

                if (!string.IsNullOrWhiteSpace(privateKey))
                    keySource = "环境变量 HUNDUN_PCG_SIGNING_KEY_PEM";
            }
        }

        PCG.Live.PCGLiveClimateMoment? climateMoment = null;
        PCG.Live.PCGLiveClimateSnapshot climateSnapshot = null;

        if (!string.IsNullOrEmpty(climateSnapshotPath))
        {
            // 快照优先于 --day/--time/--weather：它带着游戏实测的连续值，手填的参数只会推翻它。
            try
            {
                string full = System.IO.File.Exists(climateSnapshotPath)
                    ? climateSnapshotPath
                    : System.IO.Path.Combine(FindRepositoryRoot(), climateSnapshotPath);

                if (!System.IO.File.Exists(full))
                {
                    Console.WriteLine($"FAIL 找不到气候快照：{climateSnapshotPath}");
                    return 1;
                }

                if (!PCG.Live.PCGLiveClimateSnapshot.TryParse(
                        System.IO.File.ReadAllText(full), out climateSnapshot, out string snapshotError))
                {
                    Console.WriteLine($"FAIL 气候快照不合法：{snapshotError}");
                    return 1;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"FAIL 读气候快照失败：{ex.GetType().Name}: {ex.Message}");
                return 1;
            }
        }
        else if (planClimate)
        {
            // 缺省取"春中正午晴"：不给气候就等于让包里写"春 0°C、无雪无风"，
            // 那是一个能过协议、但没人能解释的声明。
            int day = climateDay > 0 ? climateDay : 90;
            int minutes = climateMinutes >= 0 ? climateMinutes : 12 * 60;
            int weather = weatherPhase >= 0 ? weatherPhase : PCG.Live.PCGClimateWeather.Clear;

            climateMoment = PCG.Live.PCGLiveClimateMoment.FromDay(day, minutes, weather, temperatureBias);
        }

        var request = new PCGGoldenRunner.PcgLivePackRequest
        {
            Doc = doc,
            WorldId = worldId,
            ChunkSize = chunkSize,
            Revision = revision,
            ClimateKey = climateKey,
            ClimateMoment = climateMoment,
            ClimateSnapshot = climateSnapshot,
            Snapshot = snapshot,
            PackId = packId,
            PrivateKeyPem = privateKey,
        };

        var cache = new PCG.Live.PCGLiveGenerationCache(4096, 64L * 1024 * 1024);
        var result = PCGGoldenRunner.PcgLivePackBuild.Build(request, cache, out string buildError);

        if (result == null)
        {
            Console.WriteLine($"FAIL {buildError}");
            return 1;
        }

        try
        {
            System.IO.Directory.CreateDirectory(outputDirectory);

            string fileName = SanitizeFileName(result.Pack.PackId) + ".json";
            string path = System.IO.Path.Combine(outputDirectory, fileName);

            System.IO.File.WriteAllText(path, result.WireJson, new System.Text.UTF8Encoding(false));

            Console.WriteLine($"OK {result.Summary()}");
            Console.WriteLine($"  文档：{doc.Name} 修订 {doc.Revision}，{doc.Areas?.Length ?? 0} 个区域；{result.Expansion.Summary()}");

            if (climateSnapshot != null)
            {
                string captured = climateSnapshot.CapturedAtUnix > 0
                    ? DateTimeOffset.FromUnixTimeSeconds(climateSnapshot.CapturedAtUnix)
                        .ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    : "未知（快照没带抓取时刻）";

                Console.WriteLine($"  气候快照：{climateSnapshot.Describe()}；抓取于 {captured}");
            }

            if (result.PlannedClimate.HasValue)
            {
                Console.WriteLine(
                    $"  气候：{result.PlannedClimate.Value.Describe()}；内容键 {result.Pack.ClimateKey}");
            }
            Console.WriteLine($"  生成键缓存：{cache.Describe()}");
            Console.WriteLine($"  写入：{path}");

            foreach (string warning in result.Expansion.Warnings)
                Console.WriteLine($"  警告：{warning}");

            if (!result.Signed)
            {
                Console.WriteLine("  注意：未签名。客户端 PcgLivePackPolicy 一定会拒收这一版" +
                                  "（见 docs/PCG_LIVE_WORLD_M5_2026-12-10.md §16.3）。");
            }
            else if (!result.TrustMatched)
            {
                Console.WriteLine($"  注意：{result.TrustNote}");
                Console.WriteLine($"  密钥来源：{keySource}");
            }
            else
            {
                Console.WriteLine($"  信任锚：与客户端一致（KeyId {result.Pack.KeyId}，密钥来源 {keySource}）");
            }

            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL 写文件失败：{ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static void PrintPackUsage()
    {
        Console.WriteLine("用法：PCGGoldenRunner --pack <场景文档.pcgscene> --world <id> --chunk <边长> --out <目录>");
        Console.WriteLine("        [--revision <N>] [--climate-key <键>] [--pack-id <id>] [--key <私钥.pem>] [--no-snapshot]");
        Console.WriteLine("        [--day <1..360>] [--time <HH:mm>] [--weather <sunny|rain|snow|storm>] [--temp-bias <°C>] [--no-climate]");
        Console.WriteLine("        [--climate-from <气候快照.json>]（游戏里 /pcg climate export 产出；优先于上面的手填参数）");
        Console.WriteLine("  例：PCGGoldenRunner --pack HundunWorld/Content/PCG/Scenes/valley_north.pcgscene \\");
        Console.WriteLine("        --world 720001 --chunk 500 --out Content/PCG/Live --key %HUNDUN_PCG_SIGNING_KEY_FILE% \\");
        Console.WriteLine("        --day 90 --time 14:30 --weather sunny");
    }

    private static bool NextArgument(string[] args, ref int index, out string value)
    {
        if (index + 1 >= args.Length)
        {
            value = null;
            return false;
        }

        value = args[++index];
        return true;
    }

    /// <summary>把 <c>HH:mm</c> 折成一天中的第几分钟。</summary>
    private static bool TryParseClock(string text, out int minutes)
    {
        minutes = 0;

        if (string.IsNullOrWhiteSpace(text))
            return false;

        string[] parts = text.Trim().Split(':');

        if (parts.Length != 2 ||
            !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hour) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int minute))
        {
            return false;
        }

        if (hour < 0 || hour > 23 || minute < 0 || minute > 59)
            return false;

        minutes = hour * 60 + minute;
        return true;
    }

    /// <summary>天气期名字（英文与中文都认）。</summary>
    private static bool TryParseWeather(string text, out int phase)
    {
        phase = PCG.Live.PCGClimateWeather.Clear;

        switch ((text ?? string.Empty).Trim().ToLowerInvariant())
        {
        case "sunny":
        case "clear":
        case "晴":
            phase = PCG.Live.PCGClimateWeather.Clear;
            return true;
        case "rain":
        case "rainy":
        case "雨":
            phase = PCG.Live.PCGClimateWeather.Rain;
            return true;
        case "snow":
        case "snowy":
        case "雪":
            phase = PCG.Live.PCGClimateWeather.Snow;
            return true;
        case "storm":
        case "blizzard":
        case "暴风雪":
            phase = PCG.Live.PCGClimateWeather.Storm;
            return true;
        default:
            return false;
        }
    }

    private static string SanitizeFileName(string name)
    {
        string text = string.IsNullOrWhiteSpace(name) ? "pack" : name;
        var builder = new System.Text.StringBuilder(text.Length);

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            builder.Append(Array.IndexOf(System.IO.Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
        }

        return builder.ToString();
    }

    private static string FindRepositoryRoot()
    {
        var directory = new System.IO.DirectoryInfo(AppContext.BaseDirectory);

        while (directory != null)
        {
            if (System.IO.Directory.Exists(System.IO.Path.Combine(directory.FullName, "docs")))
                return directory.FullName;

            directory = directory.Parent;
        }

        return AppContext.BaseDirectory;
    }

    private static bool IsUnit(float v)
    {
        return !float.IsNaN(v) && !float.IsInfinity(v) && v >= 0.0f && v <= 1.0f;
    }

    private static void Golden(string what, float actual, float expected)
    {
        float delta = Math.Abs(actual - expected);
        if (delta <= Tolerance)
        {
            _pass++;
            Console.WriteLine($"  PASS {what} = {actual:R}");
        }
        else
        {
            _fail++;
            Console.WriteLine($"  FAIL {what}: got {actual:R}, expected {expected:R} (delta {delta:R})");
        }
    }

    private static void Check(string what, bool ok, string detail = null)
    {
        if (ok)
        {
            _pass++;
            Console.WriteLine($"  PASS {what}{(detail != null ? "   " + detail : string.Empty)}");
        }
        else
        {
            _fail++;
            Console.WriteLine($"  FAIL {what}{(detail != null ? "   " + detail : string.Empty)}");
        }
    }
}
