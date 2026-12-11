// PCG Plugin - Executable tests for the live-content core (climate, chunk delta, apply ledger).
//
// The delivery path - server signature, AOI fan-out, staging - introduces three failure modes that never
// show up as exceptions at authoring time: two machines disagree on the climate because a float rounded
// differently, a delta re-sends (or hides) a chunk that did not change, and a half-received revision gets
// applied so the world shows two seasons at once. Each assertion below pins one of those down.

using System;
using System.Collections.Generic;
using FlaxEngine;
using PCG.Live;
using PCG.Runtime;

using CheckDelegate = PCGGoldenRunner.NodeBehaviourTests.CheckDelegate;

namespace PCGGoldenRunner
{
    internal static class LiveContentTests
    {
        private static CheckDelegate _check;

        private static void check(bool ok, string what, string detail = null) => _check(what, ok, detail);

        internal static void Run(CheckDelegate callback)
        {
            _check = callback;

            Quantization();
            Keys();
            SeasonBlend();
            Parameters();
            ChunkHashes();
            DeltaPlan();
            Ledger();
        }

        // ---- climate --------------------------------------------------------

        private static void Quantization()
        {
            var state = PCGClimateState.Quantize(
                2, 0.5f, 7, 1, 12.34f, 0.68f, 0.25f, 3.2f, 0.4f, 840);

            check(state.TemperatureDeciC == 123, "量化把 12.34°C 折成 123（0.1°C）", $"got {state.TemperatureDeciC}");
            check(state.HumidityPct == 68 && state.SnowPct == 25, "湿度/积雪折成百分比",
                $"H={state.HumidityPct} S={state.SnowPct}");
            check(state.WindDeciMps == 32, "风速折成 0.1 m/s", $"got {state.WindDeciMps}");
            check(state.YearPhaseQ == 32768, "0.5 相位折成 32768", $"got {state.YearPhaseQ}");
            check(state.TimeOfDayMinutes == 840 && state.Season == 2 && state.SolarTerm == 7,
                "季节/节气/时刻原样保留");
            check(state.IsValid, "量化结果在合法范围内");

            var clamped = PCGClimateState.Quantize(
                -5, -1.0f, 99, -3, -999.0f, 5.0f, 5.0f, -2.0f, -1.0f, 99999);

            check(clamped.Season == 0 && clamped.YearPhaseQ == 0 && clamped.SolarTerm == 23 && clamped.EcologyPhase == 0,
                "越界的季节/相位/节气被夹紧",
                $"s={clamped.Season} p={clamped.YearPhaseQ} t={clamped.SolarTerm} e={clamped.EcologyPhase}");
            check(clamped.TemperatureDeciC == -600 && clamped.HumidityPct == 100 && clamped.SnowPct == 100,
                "越界的温度/湿度/积雪被夹紧",
                $"T={clamped.TemperatureDeciC} H={clamped.HumidityPct} S={clamped.SnowPct}");
            check(clamped.WindDeciMps == 0 && clamped.WetnessPct == 0 && clamped.TimeOfDayMinutes == 1439,
                "越界的风速/湿润/时刻被夹紧");

            var invalid = new PCGClimateState { Season = 9 };
            check(!invalid.IsValid, "季节越界的裸结构体被判为非法");

            var nan = PCGClimateState.Quantize(
                0, float.NaN, 0, 0, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, 0);
            check(nan.IsValid && nan.TemperatureDeciC == 0 && nan.YearPhaseQ == 0,
                "NaN 输入折成 0 而不是传播成垃圾值");
        }

        private static void Keys()
        {
            var a = PCGClimateState.Quantize(1, 0.3f, 4, 0, 20.0f, 0.5f, 0.0f, 2.0f, 0.2f, 720);
            var b = PCGClimateState.Quantize(1, 0.3f, 4, 0, 20.0f, 0.5f, 0.0f, 2.0f, 0.2f, 720);
            var warmer = PCGClimateState.Quantize(1, 0.3f, 4, 0, 21.0f, 0.5f, 0.0f, 2.0f, 0.2f, 720);
            var winter = PCGClimateState.Quantize(3, 0.3f, 4, 0, 20.0f, 0.5f, 0.0f, 2.0f, 0.2f, 72);

            check(a.CanonicalKey == b.CanonicalKey, "同样的输入产出同样的规范键");
            check(a.ContentKey == b.ContentKey, "同样的输入产出同样的内容键");
            check(a.CanonicalKey != warmer.CanonicalKey, "温度变化改变规范键");
            check(a.ContentKey == warmer.ContentKey, "温度变化不改变内容键（不该重掷整片林子）");
            check(a.ContentKey != winter.ContentKey, "季节变化改变内容键");
            check(a.CanonicalKey.Contains("T=200", StringComparison.Ordinal),
                "规范键把定点温度写在明面上", a.CanonicalKey);
        }

        private static void SeasonBlend()
        {
            var spring = PCGSeasonBlend.FromPhase(0.0f);
            check(spring.PrimarySeason == 0 && Math.Abs(spring.PrimaryWeight - 1.0f) < 1e-6f,
                "相位 0 是纯春天");

            var summer = PCGSeasonBlend.FromPhase(0.25f);
            check(summer.PrimarySeason == 1 && Math.Abs(summer.PrimaryWeight - 1.0f) < 1e-6f,
                "相位 0.25 是纯夏天");

            var almostWinter = PCGSeasonBlend.FromPhase(0.999f);
            check(almostWinter.PrimarySeason == 3 && almostWinter.SecondarySeason == 0,
                "冬末的次季绕回春");
            check(Math.Abs(almostWinter.PrimaryWeight + almostWinter.SecondaryWeight - 1.0f) < 1e-5f,
                "两季权重始终相加为 1",
                $"{almostWinter.PrimaryWeight}+{almostWinter.SecondaryWeight}");

            var mid = PCGSeasonBlend.FromPhase(0.375f);
            check(mid.PrimarySeason == 1 && mid.SecondarySeason == 2 && mid.PrimaryWeight > 0.4f && mid.PrimaryWeight < 0.6f,
                "跨季点的权重落在两季之间", $"{mid.PrimaryWeight}/{mid.SecondaryWeight}");
        }

        private static void Parameters()
        {
            var summer = PCGClimateState.Quantize(1, 0.25f, 10, 0, 28.0f, 0.5f, 0.0f, 2.0f, 0.3f, 720);
            var winter = PCGClimateState.Quantize(3, 0.75f, 20, 3, -12.0f, 0.8f, 0.8f, 12.0f, 0.9f, 300);

            var first = new List<PCGClimateEntry>();
            var second = new List<PCGClimateEntry>();
            check(summer.WriteParameters(first) == first.Count, "WriteParameters 返回写入条数");
            winter.WriteParameters(second);

            check(first.Count == 14, "一份气候结论写出 14 个参数", $"got {first.Count}");

            var names = new HashSet<string>(StringComparer.Ordinal);
            bool unique = true;
            for (int i = 0; i < first.Count; i++)
                if (!names.Add(first[i].Name))
                    unique = false;
            check(unique, "参数名互不重复");

            float Density(List<PCGClimateEntry> list) => Value(list, "DensityScale");
            float Value(List<PCGClimateEntry> list, string name)
            {
                for (int i = 0; i < list.Count; i++)
                    if (string.Equals(list[i].Name, name, StringComparison.Ordinal))
                        return list[i].Value;
                return float.NaN;
            }

            check(Density(first) > Density(second), "夏天比冬天密",
                $"{Density(first):0.###} vs {Density(second):0.###}");
            check(Math.Abs(Value(second, "SnowCover") - 0.8f) < 1e-6f, "积雪参数等于输入");
            check(Math.Abs(Value(second, "WindStrength") - 12.0f) < 1e-6f, "风速参数等于输入");
            var spring = PCGClimateState.Quantize(0, 0.0f, 2, 0, 18.0f, 0.5f, 0.0f, 2.0f, 0.3f, 600);
            var springParams = new List<PCGClimateEntry>();
            spring.WriteParameters(springParams);

            check(Value(springParams, "Bloom") > 0.0f && Value(second, "Bloom") == 0.0f,
                "只有春季有花期");
            check(Value(second, "LitterDensity") < 0.05f, "雪地里没有落叶层", $"{Value(second, "LitterDensity")}");

            bool ranges = true;
            for (int i = 0; i < second.Count; i++)
            {
                var entry = second[i];
                if (entry.Name == "DensityScale" && (entry.Value < 0.30f || entry.Value > 1.20f)) ranges = false;
                if (entry.Name == "PlantHeight" && (entry.Value < 0.20f || entry.Value > 1.50f)) ranges = false;
                if ((entry.Name == "Bloom" || entry.Name == "LitterDensity" || entry.Name == "WindBend") &&
                    (entry.Value < 0.0f || entry.Value > 1.0f)) ranges = false;
                if (float.IsNaN(entry.Value) || float.IsInfinity(entry.Value)) ranges = false;
            }
            check(ranges, "派生参数都落在文档写明的范围内");

            var repeat = new List<PCGClimateEntry>();
            summer.WriteParameters(repeat);
            bool identical = repeat.Count == first.Count;
            for (int i = 0; identical && i < repeat.Count; i++)
                identical = repeat[i].Name == first[i].Name && repeat[i].Value == first[i].Value;
            check(identical, "同一份气候两次映射逐位相同（服务端/客户端能对上）");
        }

        // ---- chunk content --------------------------------------------------

        private static PCGChunkContent Chunk(int x, int z, int seed, params (string Name, float Value)[] values)
        {
            var parameters = new PCGSceneParam[values.Length];
            for (int i = 0; i < values.Length; i++)
                parameters[i] = new PCGSceneParam
                {
                    Name = values[i].Name,
                    Kind = "Float",
                    Number = values[i].Value,
                };

            var chunk = new PCGChunkContent
            {
                ChunkX = x,
                ChunkZ = z,
                Graph = "forest_summer",
                Seed = seed,
                ClimateKey = "v1;s=1;t=10;e=0",
                Params = parameters,
                RemovedLayers = new[] { "understory", "snowbank" },
            };

            chunk.EnsureHash();
            return chunk;
        }

        private static void ChunkHashes()
        {
            var a = Chunk(3, -2, 7, ("DensityScale", 0.8f), ("Bloom", 0.2f));
            var b = Chunk(3, -2, 7, ("Bloom", 0.2f), ("DensityScale", 0.8f));

            check(a.ContentHash == b.ContentHash, "参数顺序不影响内容哈希");
            check(a.ContentEquals(b), "同样的内容被判为相同");

            var reseeded = Chunk(3, -2, 8, ("DensityScale", 0.8f), ("Bloom", 0.2f));
            check(a.ContentHash != reseeded.ContentHash, "换种子改变内容哈希");

            var redescribed = Chunk(3, -2, 7, ("DensityScale", 0.81f), ("Bloom", 0.2f));
            check(a.ContentHash != redescribed.ContentHash, "改参数改变内容哈希");

            var embedded = Chunk(3, -2, 7);
            embedded.GraphJson = "{\"Name\":\"forest_summer\"}";
            embedded.EnsureHash();
            check(embedded.ContentHash != a.ContentHash, "内嵌图参与内容哈希");

            var reorderedLayers = Chunk(3, -2, 7, ("DensityScale", 0.8f), ("Bloom", 0.2f));
            reorderedLayers.RemovedLayers = new[] { "snowbank", "understory" };
            reorderedLayers.EnsureHash();
            check(reorderedLayers.ContentHash == a.ContentHash, "图层顺序不影响内容哈希");

            check(PCGChunkKey.XOf(PCGChunkKey.Of(-7, 12)) == -7 &&
                  PCGChunkKey.ZOf(PCGChunkKey.Of(-7, 12)) == 12,
                "负坐标也能从块键还原");

            string once = a.EnsureHash();
            string twice = a.EnsureHash();
            check(once == twice && once.Length == 64, "内容哈希是稳定的 64 位十六进制", once.Substring(0, 12));
        }

        // ---- delta plan -----------------------------------------------------

        private static List<PCGChunkContent> Grid(int from, int to, int seedBase)
        {
            var list = new List<PCGChunkContent>();

            for (int z = from; z <= to; z++)
                for (int x = from; x <= to; x++)
                    list.Add(Chunk(x, z, seedBase + x * 31 + z));

            return list;
        }

        private static void DeltaPlan()
        {
            var next = Grid(-5, 5, 100);
            var viewers = new[] { new Vector3(0, 0, 0) };

            // 7x7 chunks are inside radius 250 with a 100-unit chunk grid.
            var client = new List<PCGChunkContent>();
            foreach (var chunk in next)
                if (Math.Abs(chunk.ChunkX) <= 3 && Math.Abs(chunk.ChunkZ) <= 3)
                    client.Add(chunk);

            var plan = PCGChunkDistribution.Build(
                next, client, viewers, 250.0f, 250.0f, 100.0f, 0, 5, 4);

            check(plan.InArea == 49, "AOI 是 7x7 块", $"got {plan.InArea}");
            check(plan.Upserts.Count == 0 && plan.Deferred.Count == 0, "客户端已持有时不发任何块");
            check(plan.Removals.Count == 0, "没出窗口的块不会被删");
            check(plan.Unchanged == 49, "AOI 内全部记为未变", $"got {plan.Unchanged}");

            // One changed chunk inside the window.
            var edited = Grid(-5, 5, 100);
            for (int i = 0; i < edited.Count; i++)
                if (edited[i].ChunkX == 1 && edited[i].ChunkZ == 1)
                    edited[i] = Chunk(1, 1, 999);

            var plan2 = PCGChunkDistribution.Build(
                edited, client, viewers, 250.0f, 250.0f, 100.0f, 0, 6, 5);

            check(plan2.Upserts.Count == 1 && plan2.Upserts[0].ChunkX == 1 && plan2.Upserts[0].ChunkZ == 1,
                "只发真正变了的那一块", plan2.Summary());

            // A chunk the client holds inside the window, but the target revision no longer contains.
            var nextMissing = new List<PCGChunkContent>();
            foreach (var chunk in next)
                if (chunk.ChunkX != 2 || chunk.ChunkZ != 2)
                    nextMissing.Add(chunk);

            var plan3 = PCGChunkDistribution.Build(
                nextMissing, client, viewers, 250.0f, 250.0f, 100.0f, 0, 6, 5);
            check(plan3.Removals.Count == 1 && plan3.Removals[0] == PCGChunkKey.Of(2, 2),
                "目标版本里不存在的块被删除", plan3.Summary());

            // A far chunk the client still holds: outside the keep radius.
            var farClient = new List<PCGChunkContent>(client) { Chunk(40, 40, 7) };
            var plan4 = PCGChunkDistribution.Build(
                next, farClient, viewers, 250.0f, 250.0f, 100.0f, 0, 6, 5);
            check(plan4.Removals.Count == 1 && plan4.Removals[0] == PCGChunkKey.Of(40, 40),
                "出了保持窗口的块被删除");

            // Budget: every in-window chunk changes, only 10 may go out.
            var allChanged = new List<PCGChunkContent>();
            foreach (var chunk in next)
                allChanged.Add(Math.Abs(chunk.ChunkX) <= 3 && Math.Abs(chunk.ChunkZ) <= 3
                    ? Chunk(chunk.ChunkX, chunk.ChunkZ, 7000 + chunk.ChunkX * 17 + chunk.ChunkZ)
                    : chunk);

            var plan5 = PCGChunkDistribution.Build(
                allChanged, client, viewers, 250.0f, 250.0f, 100.0f, 10, 7, 6);

            check(plan5.Upserts.Count == 10 && plan5.Deferred.Count == 39,
                "预算把 49 块裁成 10 发 + 39 延后", plan5.Summary());
            check(plan5.Removals.Count == 0, "被预算延后的块不会被删除");
            check(NearestFirst(plan5), "预算优先保留离观察者最近的块");

            var again = PCGChunkDistribution.Build(
                allChanged, client, viewers, 250.0f, 250.0f, 100.0f, 10, 7, 6);
            bool sameOrder = again.Upserts.Count == plan5.Upserts.Count;
            for (int i = 0; sameOrder && i < again.Upserts.Count; i++)
                sameOrder = again.Upserts[i].Key == plan5.Upserts[i].Key;
            check(sameOrder, "同样的输入产出同样的发送顺序（对称网格的平手也确定）");

            // Nobody watching: the window is empty, so everything the client holds is taken back.
            var nobody = PCGChunkDistribution.Build(
                next, client, Array.Empty<Vector3>(), 250.0f, 250.0f, 100.0f, 0, 8, 7);
            check(nobody.InArea == 0 && nobody.Upserts.Count == 0, "没有观察者时不发块");
            check(nobody.Removals.Count == client.Count, "没有观察者时全部收回", $"{nobody.Removals.Count}");

            check(PCGChunkDistribution.NeedsFullSnapshot(3, 4), "基线不一致要求整包");
            check(!PCGChunkDistribution.NeedsFullSnapshot(4, 4), "基线一致可以走增量");

            check(PCGChunkDistribution.IsInWindow(0, 0, viewers, 250.0f, 100.0f) &&
                  !PCGChunkDistribution.IsInWindow(9, 0, viewers, 250.0f, 100.0f),
                "单块窗口查询与计划口径一致");
        }

        private static bool NearestFirst(PCGChunkDeltaPlan plan)
        {
            float worstSent = 0.0f;
            float bestDeferred = float.MaxValue;

            for (int i = 0; i < plan.Upserts.Count; i++)
                worstSent = Math.Max(worstSent, DistanceToOrigin(plan.Upserts[i]));

            for (int i = 0; i < plan.Deferred.Count; i++)
                bestDeferred = Math.Min(bestDeferred, DistanceToOrigin(plan.Deferred[i]));

            return worstSent <= bestDeferred + 1e-3f;
        }

        private static float DistanceToOrigin(PCGChunkContent chunk)
        {
            float x = (chunk.ChunkX + 0.5f) * 100.0f;
            float z = (chunk.ChunkZ + 0.5f) * 100.0f;
            return x * x + z * z;
        }

        // ---- apply ledger ---------------------------------------------------

        private static void Ledger()
        {
            var ledger = new PCGLiveApplyLedger();
            var chunk = Chunk(0, 0, 11, ("DensityScale", 0.9f));

            check(ledger.Begin(1, "pack-1", 0, true, "v1;s=1;t=4;e=0", out string beginError), "首版从修订 0 开始", beginError);
            check(ledger.Accept(chunk, out string acceptError), "合法的块进入暂存", acceptError);
            check(ledger.StagedChunkCount == 1, "暂存计数为 1");

            check(!ledger.TryCommit(out _, out _, out string earlyError), "没收齐时拒绝落地");
            check(!string.IsNullOrEmpty(earlyError), "拒绝时给出原因");

            ledger.MarkComplete(Array.Empty<long>());
            check(ledger.TryCommit(out var applied, out var removed, out string commitError), "收齐后落地成功", commitError);
            check(ledger.AppliedRevision == 1 && applied.Count == 1 && removed.Count == 0, "账本前进到修订 1");
            check(ledger.Holds(PCGChunkKey.Of(0, 0), chunk.ContentHash), "已应用块可被对账");

            check(!ledger.Begin(1, "replay", 0, true, "k", out _), "同一修订重放被拒");
            // 非零基线必须严格连续：base=0 是"不基于某个客户端版本"的另一个语义，不能用它来测断裂。
            check(!ledger.Begin(2, "pack-2", 3, false, "k", out string baseError), "基线不连续被拒");
            check(!string.IsNullOrEmpty(baseError), "基线错误给出可读原因");

            check(ledger.Begin(2, "pack-2", 1, false, "v1;s=2;t=8;e=0", out string secondError), "连续的增量被接受", secondError);

            var tampered = Chunk(1, 0, 12);
            tampered.ContentHash = new string('0', 64);
            check(!ledger.Accept(tampered, out _), "声明哈希与字段不符的块被拒");
            check(ledger.StagedChunkCount == 0, "被拒的块没有留在暂存里");

            ledger.Abandon();
            check(ledger.State == PCGLiveApplyState.Idle && ledger.StagedChunkCount == 0, "放弃后回到空闲");
            check(ledger.AppliedRevision == 1, "放弃不影响已应用版本");

            check(ledger.Begin(2, "pack-2", 1, false, "v1;s=2;t=8;e=0", out _), "放弃后可以重开同一版");
            ledger.Accept(Chunk(1, 0, 12), out _);
            ledger.MarkComplete(new[] { PCGChunkKey.Of(0, 0) });
            check(ledger.TryCommit(out applied, out removed, out string commit2), "带删除的版本落地成功", commit2);
            check(ledger.AppliedRevision == 2, "账本前进到修订 2");
            check(applied.Count == 1 && applied[0].ChunkX == 1, "只应用收到的块");
            check(removed.Count == 1 && removed[0] == PCGChunkKey.Of(0, 0), "删除项被兑现");
            check(ledger.AppliedChunkCount == 1 && !ledger.TryGetApplied(PCGChunkKey.Of(0, 0), out _),
                "旧块确实从账本移除了");

            check(ledger.SnapshotApplied().Count == 1, "快照返回当前持有的块");

            var half = new PCGLiveApplyLedger();
            half.Begin(1, "p", 0, true, "k", out _);
            half.Accept(Chunk(0, 0, 1), out _);
            check(half.AppliedChunkCount == 0 && half.AppliedRevision == 0,
                "只收到一半的版本从未落地");

            check(ledger.Describe().Contains("rev=2", StringComparison.Ordinal), "诊断摘要带修订号");
        }
    }
}
