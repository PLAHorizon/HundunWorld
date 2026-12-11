// PCG Plugin - UE5.8 对齐批次的数据级纯核断言。
//
// 这一批只覆盖不需要场景的部分：数据标签的传播、多边形布尔/偏移、样条切分。
// 它们全是托管算术，所以能在离屏门里逐条跑——这也是节点层能信任这些底座的前提。

using System;
using System.Collections.Generic;
using FlaxEngine;
using PCG;
using PCG.Data;
using PCG.Execution;
using PCG.Nodes;

using CheckDelegate = PCGGoldenRunner.NodeBehaviourTests.CheckDelegate;

namespace PCGGoldenRunner
{
    internal static class Ue58CoreTests
    {
        internal static void Run(CheckDelegate check)
        {
            TagTests(check);
            BooleanTests(check);
            OffsetTests(check);
            SplineSplitTests(check);
        }

        // ---- 数据标签 -------------------------------------------------------

        private static void TagTests(CheckDelegate check)
        {
            var source = Points(2);
            source.Tags = new[] { "road", "Forest" };

            var clone = source.Clone();

            check("标签：Clone 保留全部标签，且数组是独立的一份",
                clone.Tags != null && clone.Tags.Length == 2 &&
                HasTag(clone, "ROAD") && HasTag(clone, "forest") &&
                !ReferenceEquals(source.Tags, clone.Tags),
                DescribeTags(clone.Tags));

            var gathered = PCGData.Gather(source, new[] { 0 }, 1);

            check("标签：Gather 收拢点后仍留在这一层",
                gathered != null && gathered.Count == 1 &&
                HasTag(gathered, "road") && HasTag(gathered, "forest"),
                DescribeTags(gathered?.Tags));

            var other = Points(1);
            other.Tags = new[] { "ROAD", "wetland" };

            var merged = PCGData.Merge(new[] { source, other }, out string mergeError);

            check("标签：合并取并集且大小写不敏感去重（road/ROAD 只算一个）",
                merged != null && mergeError == null && merged.Tags != null && merged.Tags.Length == 3 &&
                HasTag(merged, "road") && HasTag(merged, "forest") && HasTag(merged, "wetland"),
                mergeError ?? DescribeTags(merged?.Tags));

            var copyNode = new PCGCopyPointsNode(new PCGNodeRegistry.PCGNodeSerializationData(
                PCGCopyPointsNode.Id,
                new object[] { 3, Vector3.Zero, false, Vector3.Zero, 1.0f, 1.0f, 0 }, 1));

            var copied = copyNode.OnExecute(
                new PCGExecutionContext { Seed = 12345, CurrentNodeId = 7 },
                new[] { source });

            check("标签：CopyPoints 复制出来的点集仍带着这一层的标签",
                copied != null && copied.Count == 6 && HasTag(copied, "road") && HasTag(copied, "forest"),
                $"count={copied?.Count ?? -1} tags={DescribeTags(copied?.Tags)}");
        }

        private static bool HasTag(PCGData data, string tag)
        {
            if (data?.Tags == null)
                return false;

            for (int i = 0; i < data.Tags.Length; i++)
            {
                if (string.Equals(data.Tags[i], tag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static string DescribeTags(string[] tags) =>
            tags == null ? "null" : string.Join(",", tags);

        // ---- 多边形布尔 -----------------------------------------------------

        private static void BooleanTests(CheckDelegate check)
        {
            var a = Rect(0.0f, 0.0f, 100.0f, 100.0f);
            var b = Rect(50.0f, 50.0f, 150.0f, 150.0f);

            bool unionOk = PCGPolygon.TryBoolean(a, b, PCGPolygonBooleanOp.Union, out var union, out var unionError);

            check("布尔并：两个部分重叠矩形的并集面积 = 17500",
                unionOk && unionError == null && Near(union.Area, 17500.0f),
                unionError ?? union?.Describe());

            bool intersectionOk = PCGPolygon.TryBoolean(
                a, b, PCGPolygonBooleanOp.Intersection, out var intersection, out var intersectionError);

            check("布尔交：两个部分重叠矩形的交集面积 = 2500，且只收重叠区里的点",
                intersectionOk && intersectionError == null &&
                Near(intersection.Area, 2500.0f) &&
                intersection.Contains(75.0f, 75.0f) &&
                !intersection.Contains(25.0f, 25.0f),
                intersectionError ?? intersection?.Describe());

            bool differenceOk = PCGPolygon.TryBoolean(
                a, b, PCGPolygonBooleanOp.Difference, out var difference, out var differenceError);

            check("布尔差：A − B 面积 = 7500，B 里的点被排除",
                differenceOk && differenceError == null &&
                Near(difference.Area, 7500.0f) &&
                difference.Contains(25.0f, 75.0f) &&
                !difference.Contains(75.0f, 75.0f),
                differenceError ?? difference?.Describe());

            // 一个完全在另一个内部：差集是"带洞"多边形，洞里的点必须被排除。
            var outer = Rect(0.0f, 0.0f, 100.0f, 100.0f);
            var inner = Rect(20.0f, 20.0f, 80.0f, 80.0f);

            bool holeOk = PCGPolygon.TryBoolean(
                outer, inner, PCGPolygonBooleanOp.Difference, out var holed, out var holeError);

            check("布尔差：内嵌矩形形成洞，洞内点出局、环上点留下",
                holeOk && holeError == null &&
                Near(holed.Area, 6400.0f) &&
                !holed.Contains(50.0f, 50.0f) &&
                holed.Contains(10.0f, 50.0f),
                holeError ?? $"area={holed?.Area:F1} holes={holed?.HoleCount}");

            var bowtie = PCGPolygon.FromVertices(new[]
            {
                new Vector2(0.0f, 0.0f), new Vector2(100.0f, 100.0f),
                new Vector2(100.0f, 0.0f), new Vector2(0.0f, 100.0f),
            });

            bool selfFail = !PCGPolygon.TryBoolean(
                a, bowtie, PCGPolygonBooleanOp.Union, out _, out var selfError);

            check("布尔：自交多边形必须失败并给出可读原因",
                selfFail && !string.IsNullOrEmpty(selfError) && selfError.Contains("自交"),
                selfError);

            var twoVertices = PCGPolygon.FromVertices(new[]
            {
                new Vector2(0.0f, 0.0f), new Vector2(10.0f, 10.0f),
            });

            bool fewFail = !PCGPolygon.TryBoolean(
                a, twoVertices, PCGPolygonBooleanOp.Union, out _, out var fewError);

            check("布尔：顶点不足 3 个必须失败",
                fewFail && !string.IsNullOrEmpty(fewError),
                fewError);

            var collinear = PCGPolygon.FromVertices(new[]
            {
                new Vector2(0.0f, 0.0f), new Vector2(50.0f, 0.0f), new Vector2(100.0f, 0.0f),
            });

            bool degenerateFail = !PCGPolygon.TryBoolean(
                a, collinear, PCGPolygonBooleanOp.Union, out _, out var degenerateError);

            check("布尔：面积退化为 0 的输入必须失败",
                degenerateFail && !string.IsNullOrEmpty(degenerateError),
                degenerateError);
        }

        // ---- 多边形偏移 -----------------------------------------------------

        private static void OffsetTests(CheckDelegate check)
        {
            var square = Rect(0.0f, 0.0f, 100.0f, 100.0f);

            bool insetOk = PCGPolygon.TryOffset(square, -40.0f, out var inset, out var insetError);

            check("偏移：内缩 40 后面积 = 400，靠边 40 m 内的点出局、中心点在局",
                insetOk && insetError == null &&
                Near(inset.Area, 400.0f) &&
                inset.Contains(50.0f, 50.0f) &&
                !inset.Contains(5.0f, 50.0f),
                insetError ?? inset?.Describe());

            bool expandOk = PCGPolygon.TryOffset(square, 40.0f, out var expanded, out var expandError);

            check("偏移：外扩 40 后面积 = 32400（大于原面积）",
                expandOk && expandError == null &&
                Near(expanded.Area, 32400.0f) && expanded.Area > square.Area,
                expandError ?? expanded?.Describe());

            bool overOk = PCGPolygon.TryOffset(square, -60.0f, out var over, out var overError);

            check("偏移：内缩超过内切半径时返回空多边形（且不是错误）",
                overOk && overError == null && over != null && over.Count == 0,
                overError ?? $"count={over?.Count ?? -1}");

            var bowtie = PCGPolygon.FromVertices(new[]
            {
                new Vector2(0.0f, 0.0f), new Vector2(100.0f, 100.0f),
                new Vector2(100.0f, 0.0f), new Vector2(0.0f, 100.0f),
            });

            bool invalidOk = !PCGPolygon.TryOffset(bowtie, 5.0f, out _, out var invalidError);

            check("偏移：自交输入必须失败并给出可读原因",
                invalidOk && !string.IsNullOrEmpty(invalidError),
                invalidError);
        }

        // ---- 样条切分 -------------------------------------------------------

        private static void SplineSplitTests(CheckDelegate check)
        {
            var line = new PCGSpline(new[]
            {
                new Vector3(0.0f, 0.0f, 0.0f),
                new Vector3(100.0f, 0.0f, 0.0f),
            }, false);

            bool distanceOk = line.TrySplitByDistance(10.0f, true, out var cuts, out var distanceError);

            check("样条切分：100 m 按 10 m 切得到 11 个点（含两端）",
                distanceOk && distanceError == null && cuts != null && cuts.Count == 11,
                distanceError ?? $"count={cuts?.Count ?? -1}");

            bool spacingOk = cuts != null && cuts.Count == 11;

            for (int i = 1; i < (cuts?.Count ?? 0); i++)
            {
                if (Math.Abs(cuts[i].Distance - cuts[i - 1].Distance - 10.0f) > 0.01f)
                    spacingOk = false;
            }

            check("样条切分：相邻切分点距离为 10 m（误差 ≤ 0.01 m），首尾为 0 与 100",
                spacingOk && cuts != null && cuts.Count > 10 &&
                Math.Abs(cuts[0].Distance) <= 0.01f &&
                Math.Abs(cuts[10].Distance - 100.0f) <= 0.01f,
                spacingOk ? "spacing ok" : "spacing drifted");

            check("样条切分：弧长参数 T 与段内参数在 50 m 处都是 0.5",
                cuts != null && cuts.Count > 5 &&
                Math.Abs(cuts[5].T - 0.5f) <= 0.01f &&
                Math.Abs(cuts[5].SegmentT - 0.5f) <= 0.01f,
                cuts == null || cuts.Count <= 5 ? "no cuts" : $"T={cuts[5].T:F3} segmentT={cuts[5].SegmentT:F3}");

            // 多顶点折线：每个切分点应落在自己的那一段上。
            var polyline = new Vector3[11];
            for (int i = 0; i < polyline.Length; i++)
                polyline[i] = new Vector3(i * 10.0f, 0.0f, 0.0f);

            bool segmentsOk = new PCGSpline(polyline, false)
                .TrySplitByDistance(10.0f, true, out var segmentCuts, out _) &&
                segmentCuts.Count == 11 &&
                segmentCuts[0].SegmentIndex == 0 &&
                segmentCuts[10].SegmentIndex == 9;

            check("样条切分：多顶点折线的段索引覆盖 0..9",
                segmentsOk,
                segmentsOk ? "0..9" : "segment indices wrong");

            bool countOk = line.TrySplitByCount(11, true, out var byCount, out var countError);

            bool countSpacingOk = countOk && byCount != null && byCount.Count == 11;

            for (int i = 1; i < (byCount?.Count ?? 0); i++)
            {
                if (Math.Abs(byCount[i].Distance - byCount[i - 1].Distance - 10.0f) > 0.01f)
                    countSpacingOk = false;
            }

            check("样条切分：按 11 个点切分等价于每段 10 m",
                countSpacingOk, countError ?? $"count={byCount?.Count ?? -1}");

            var zero = new PCGSpline(new[]
            {
                new Vector3(5.0f, 0.0f, 5.0f),
                new Vector3(5.0f, 0.0f, 5.0f),
            }, false);

            bool zeroOk = !zero.TrySplitByDistance(10.0f, true, out _, out var zeroError);

            check("样条切分：零长度样条失败并给出可读原因",
                zeroOk && !string.IsNullOrEmpty(zeroError),
                zeroError);

            bool longOk = line.TrySplitByDistance(1000.0f, true, out var longCuts, out var longError);

            check("样条切分：间距大于全长时只给起点与终点",
                longOk && longError == null && longCuts != null && longCuts.Count == 2,
                longError ?? $"count={longCuts?.Count ?? -1}");

            bool badSpacingOk = !line.TrySplitByDistance(0.0f, true, out _, out var badSpacingError);

            check("样条切分：间距为 0 必须失败",
                badSpacingOk && !string.IsNullOrEmpty(badSpacingError),
                badSpacingError);
        }

        // ---- helpers --------------------------------------------------------

        private static PCGData Points(int count)
        {
            var data = PCGData.Create(count);

            for (int i = 0; i < count; i++)
                data.Points[i] = PCGPoint.Create(new Vector3(i * 10.0f, 0.0f, 0.0f), 1.0f, i);

            return data;
        }

        private static PCGPolygon Rect(float x0, float z0, float x1, float z1) =>
            PCGPolygon.FromVertices(new[]
            {
                new Vector2(x0, z0),
                new Vector2(x1, z0),
                new Vector2(x1, z1),
                new Vector2(x0, z1),
            });

        private static bool Near(float actual, float expected, float tolerance = 0.01f) =>
            Math.Abs(actual - expected) <= tolerance;
    }
}
