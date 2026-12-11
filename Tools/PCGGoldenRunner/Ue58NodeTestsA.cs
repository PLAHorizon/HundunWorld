// PCG Plugin - UE5.8 对齐批次的节点级断言（A 组）。
//
// 覆盖多边形布尔、多边形偏移、样条切分与地表遮罩采样四个节点。它们全部是纯托管算术
// （遮罩那一个只走"缺资产"分支，不碰引擎），所以能在离屏门里逐条跑。

using System;
using FlaxEngine;
using PCG;
using PCG.Data;
using PCG.Execution;
using PCG.Nodes;

using CheckDelegate = PCGGoldenRunner.NodeBehaviourTests.CheckDelegate;

namespace PCGGoldenRunner
{
    internal static class Ue58NodeTestsA
    {
        internal static void Run(CheckDelegate check)
        {
            PolygonBooleanNodeTests(check);
            PolygonOffsetNodeTests(check);
            SplineSplitNodeTests(check);
            TerrainLayerSamplerNodeTests(check);
        }

        // ---- 多边形布尔节点 -----------------------------------------------

        private static void PolygonBooleanNodeTests(CheckDelegate check)
        {
            var points = Points(new[]
            {
                new Vector3(25, 0, 25),   // 只在 A 里
                new Vector3(75, 0, 75),   // A 与 B 重叠区
                new Vector3(125, 0, 125), // 只在 B 里
            });

            var union = Run(BooleanNode(0, false), points);
            check("布尔节点：并集保留两个矩形覆盖的全部三个点",
                union != null && union.Count == 3, Describe(union));

            var intersection = Run(BooleanNode(1, false), points);
            check("布尔节点：交集只保留重叠区里的那个点",
                intersection != null && intersection.Count == 1 &&
                Math.Abs(intersection.Points[0].Position.X - 75.0f) < 0.01f,
                Describe(intersection));

            var difference = Run(BooleanNode(2, false), points);
            check("布尔节点：A − B 只保留只在 A 里的点",
                difference != null && difference.Count == 1 &&
                Math.Abs(difference.Points[0].Position.X - 25.0f) < 0.01f,
                Describe(difference));

            var inverted = Run(BooleanNode(2, true), points);
            check("布尔节点：Invert 取补集（重叠区与 B 区的点留下）",
                inverted != null && inverted.Count == 2,
                Describe(inverted));

            // 自交的多边形不能算，必须报错且一个点都不产出——不能原样透传。
            var bowtie = new PCGPolygonBooleanNode(Data(PCGPolygonBooleanNode.Id,
                "0 0; 100 100; 100 0; 0 100", PCGPolygonBooleanNode.DefaultPolygonB, 0, false));
            var failed = Run(bowtie, points);
            check("布尔节点：自交输入报一次可读错误并返回空层（不透传）",
                failed != null && failed.Count == 0 && !string.IsNullOrEmpty(bowtie.LastError),
                bowtie.LastError ?? Describe(failed));

            var malformed = new PCGPolygonBooleanNode(Data(PCGPolygonBooleanNode.Id,
                "1 2 3", PCGPolygonBooleanNode.DefaultPolygonB, 0, false));
            var unparsed = Run(malformed, points);
            check("布尔节点：顶点串写坏时返回空层并给可读错误",
                unparsed != null && unparsed.Count == 0 && !string.IsNullOrEmpty(malformed.LastError),
                malformed.LastError ?? Describe(unparsed));

            var unionNode = BooleanNode(0, false);
            var empty = Run(unionNode, PCGData.Empty);
            check("布尔节点：空输入给空层，不报错",
                empty != null && empty.Count == 0 && unionNode.LastError == null);
        }

        private static PCGPolygonBooleanNode BooleanNode(int op, bool invert)
        {
            return new PCGPolygonBooleanNode(Data(PCGPolygonBooleanNode.Id,
                "0 0; 100 0; 100 100; 0 100",
                "50 50; 150 50; 150 150; 50 150",
                op, invert));
        }

        // ---- 多边形偏移节点 -----------------------------------------------

        private static void PolygonOffsetNodeTests(CheckDelegate check)
        {
            var square = "0 0; 100 0; 100 100; 0 100";

            var edgeAndCentre = Points(new[]
            {
                new Vector3(5, 0, 50),   // 靠边 40 m 内
                new Vector3(50, 0, 50),  // 中心
            });

            var inset = Run(OffsetNode(square, -40.0f, false), edgeAndCentre);
            check("偏移节点：内缩 40 m 后靠边点出局、中心点留下",
                inset != null && inset.Count == 1 &&
                Math.Abs(inset.Points[0].Position.X - 50.0f) < 0.01f,
                Describe(inset));

            var expandedPoints = Points(new[]
            {
                new Vector3(5, 0, 50),
                new Vector3(-30, 0, 50),
                new Vector3(200, 0, 50),
            });

            var expanded = Run(OffsetNode(square, 40.0f, false), expandedPoints);
            check("偏移节点：外扩 40 m 后 -40..140 范围内的点都留下",
                expanded != null && expanded.Count == 2,
                Describe(expanded));

            var over = OffsetNode(square, -60.0f, false);
            var empty = Run(over, edgeAndCentre);
            check("偏移节点：内缩超过内切半径时输出空层并给出一次可读错误",
                empty != null && empty.Count == 0 && !string.IsNullOrEmpty(over.LastError),
                over.LastError ?? Describe(empty));

            var identity = Run(OffsetNode(square, 0.0f, false), edgeAndCentre);
            check("偏移节点：距离为 0 时相当于原多边形，点全部留下",
                identity != null && identity.Count == 2, Describe(identity));

            var bowtie = OffsetNode("0 0; 100 100; 100 0; 0 100", 5.0f, false);
            var invalid = Run(bowtie, edgeAndCentre);
            check("偏移节点：自交输入返回空层并给可读错误",
                invalid != null && invalid.Count == 0 && !string.IsNullOrEmpty(bowtie.LastError),
                bowtie.LastError ?? Describe(invalid));
        }

        private static PCGPolygonOffsetNode OffsetNode(string vertices, float distance, bool invert)
        {
            return new PCGPolygonOffsetNode(Data(PCGPolygonOffsetNode.Id, vertices, distance, invert));
        }

        // ---- 样条切分节点 -------------------------------------------------

        private static void SplineSplitNodeTests(CheckDelegate check)
        {
            var line = SplineNode("0 0; 100 0", 0, 10.0f, 11, true);
            var cuts = Run(line, PCGData.Empty);

            check("样条切分节点：100 m 按 10 m 切得到 11 个点",
                cuts != null && cuts.Count == 11, Describe(cuts));

            // 多顶点折线：每个切分点应落在自己那一段上，$SegmentIndex 覆盖 0..9。
            var polylineCuts = Run(SplineNode(LinePoints(11), 0, 10.0f, 11, true), PCGData.Empty);

            bool attrsOk = polylineCuts != null && polylineCuts.Count == 11 &&
                           polylineCuts.SharedAttributes != null;

            if (attrsOk)
            {
                attrsOk = polylineCuts.SharedAttributes.GetInt(PCGAttributeSet.SegmentIndexName, 0) == 0 &&
                          polylineCuts.SharedAttributes.GetInt(PCGAttributeSet.SegmentIndexName, 10) == 9 &&
                          Math.Abs(polylineCuts.SharedAttributes.GetFloat(PCGAttributeSet.DistanceName, 10) - 100.0f) < 0.01f;
            }

            check("样条切分节点：$SegmentIndex 覆盖 0..9、$Distance 到 100",
                attrsOk,
                polylineCuts?.SharedAttributes == null ? "no attributes" :
                    $"seg0={polylineCuts.SharedAttributes.GetInt(PCGAttributeSet.SegmentIndexName, 0)}, " +
                    $"seg10={polylineCuts.SharedAttributes.GetInt(PCGAttributeSet.SegmentIndexName, 10)}");

            // 25 m 间距让切分点落在段中间，段内参数应正好是 0.5。
            var midSegment = Run(SplineNode(LinePoints(11), 0, 25.0f, 11, true), PCGData.Empty);
            bool midOk = midSegment != null && midSegment.Count == 5 &&
                         midSegment.SharedAttributes != null &&
                         midSegment.SharedAttributes.GetInt(PCGAttributeSet.SegmentIndexName, 1) == 2 &&
                         Math.Abs(midSegment.SharedAttributes.GetFloat(PCGAttributeSet.SegmentTName, 1) - 0.5f) < 0.01f;

            check("样条切分节点：$SegmentT 在段中点处为 0.5",
                midOk,
                midSegment?.SharedAttributes == null ? "no attributes" :
                    $"seg={midSegment.SharedAttributes.GetInt(PCGAttributeSet.SegmentIndexName, 1)}, " +
                    $"t={midSegment.SharedAttributes.GetFloat(PCGAttributeSet.SegmentTName, 1):F3}");

            var byCount = Run(SplineNode("0 0; 100 0", 1, 10.0f, 3, true), PCGData.Empty);
            check("样条切分节点：按 3 个点切得 0 / 50 / 100 三个点",
                byCount != null && byCount.Count == 3 &&
                Math.Abs(byCount.Points[1].Position.X - 50.0f) < 0.01f &&
                Math.Abs(byCount.Points[2].Position.X - 100.0f) < 0.01f,
                Describe(byCount));

            var longSpacing = Run(SplineNode("0 0; 100 0", 0, 1000.0f, 11, true), PCGData.Empty);
            check("样条切分节点：间距大于全长时只给起点与终点",
                longSpacing != null && longSpacing.Count == 2, Describe(longSpacing));

            var withoutEnds = Run(SplineNode("0 0; 100 0", 0, 10.0f, 11, false), PCGData.Empty);
            check("样条切分节点：不含两端时只剩中间的切分点",
                withoutEnds != null && withoutEnds.Count == 9, Describe(withoutEnds));

            var malformed = SplineNode("1 2 3", 0, 10.0f, 11, true);
            var unparsed = Run(malformed, PCGData.Empty);
            check("样条切分节点：控制点串写坏时返回空层并给可读错误",
                unparsed != null && unparsed.Count == 0 && !string.IsNullOrEmpty(malformed.LastError),
                malformed.LastError ?? Describe(unparsed));

            var zeroCountNode = SplineNode("0 0; 100 0", 1, 10.0f, 0, true);
            var zeroCount = Run(zeroCountNode, PCGData.Empty);
            check("样条切分节点：个数为 0 时返回空层并给可读错误",
                zeroCount != null && zeroCount.Count == 0 && !string.IsNullOrEmpty(zeroCountNode.LastError),
                zeroCountNode.LastError ?? Describe(zeroCount));

            check("样条切分节点：参数槽位表长度与 P* 常量数一致",
                PCGSplineSplitNode.Parameters.Length == PCGSplineSplitNode.ParameterCount &&
                PCGSplineSplitNode.ParameterCount == 5,
                $"{PCGSplineSplitNode.Parameters.Length}/{PCGSplineSplitNode.ParameterCount}");
        }

        private static string LinePoints(int count)
        {
            var builder = new System.Text.StringBuilder();

            for (int i = 0; i < count; i++)
            {
                if (i > 0)
                    builder.Append("; ");

                builder.Append(i * 10).Append(" 0");
            }

            return builder.ToString();
        }

        private static PCGSplineSplitNode SplineNode(
            string spline, int mode, float spacing, int count, bool includeEnds)
        {
            return new PCGSplineSplitNode(Data(
                PCGSplineSplitNode.Id, spline, mode, spacing, count, includeEnds));
        }

        // ---- 地表遮罩采样节点 ---------------------------------------------

        private static void TerrainLayerSamplerNodeTests(CheckDelegate check)
        {
            var points = Points(new[]
            {
                new Vector3(-100, 0, -100),
                new Vector3(0, 0, 0),
                new Vector3(100, 0, 100),
            });

            var missing = new PCGTerrainLayerSamplerNode(Data(PCGTerrainLayerSamplerNode.Id));
            var passed = Run(missing, points);

            check("地表遮罩节点：缺资产时原样透传并报一次可读错误",
                passed != null && passed.Count == points.Count &&
                !string.IsNullOrEmpty(missing.LastError) &&
                passed.Points[1].Position == points.Points[1].Position,
                missing.LastError ?? Describe(passed));

            var emptyInput = new PCGTerrainLayerSamplerNode(Data(PCGTerrainLayerSamplerNode.Id));
            var empty = Run(emptyInput, PCGData.Empty);
            check("地表遮罩节点：空输入给空层且不报错",
                empty != null && empty.Count == 0 && emptyInput.LastError == null,
                emptyInput.LastError ?? Describe(empty));

            var table = PCGTerrainLayerSamplerNode.Parameters;
            bool tableOk = table.Length == PCGTerrainLayerSamplerNode.ParameterCount &&
                           PCGTerrainLayerSamplerNode.ParameterCount == 8 &&
                           table[0].Name == "Mask Texture" && table[1].Name == "UV Mode" &&
                           table[2].Name == "UV Scale" && table[3].Name == "UV Offset" &&
                           table[4].Name == "Weight Min" && table[5].Name == "Weight Max" &&
                           table[6].Name == "Invert" && table[7].Name == "Output Mode" &&
                           table[0].Default is string s && s.Length == 0 &&
                           table[1].Default is int uv && uv == 0 &&
                           table[2].Default is float scale && Math.Abs(scale - 1000.0f) < 1e-6f &&
                           table[3].Default is float offset && Math.Abs(offset) < 1e-6f &&
                           table[4].Default is float min && Math.Abs(min) < 1e-6f &&
                           table[5].Default is float max && Math.Abs(max - 1.0f) < 1e-6f &&
                           table[6].Default is bool invertFlag && !invertFlag &&
                           table[7].Default is int output && output == 0;

            check("地表遮罩节点：参数槽位表按 P* 顺序排列（长度 / 名称 / 默认值）",
                tableOk, $"{table.Length} slot(s)");

            var ordered = new PCGTerrainLayerSamplerNode(Data(PCGTerrainLayerSamplerNode.Id,
                "Content/PCG/Mask.flax", 1, 500.0f, 0.25f, 0.2f, 0.8f, true, 1));

            check("地表遮罩节点：序列化数组按 P* 顺序落到对应字段",
                ordered.MaskTexture == "Content/PCG/Mask.flax" &&
                ordered.Mode == PCGTerrainLayerSamplerNode.UvMode.LocalXZ &&
                Math.Abs(ordered.UvScale - 500.0f) < 1e-6f &&
                Math.Abs(ordered.UvOffset - 0.25f) < 1e-6f &&
                Math.Abs(ordered.WeightMin - 0.2f) < 1e-6f &&
                Math.Abs(ordered.WeightMax - 0.8f) < 1e-6f &&
                ordered.Invert && ordered.Output == PCGTerrainLayerSamplerNode.OutputMode.Write,
                ordered.DescribeParameters());
        }

        // ---- helpers ------------------------------------------------------

        private static PCGNodeRegistry.PCGNodeSerializationData Data(string typeId, params object[] values)
        {
            return new PCGNodeRegistry.PCGNodeSerializationData(typeId, values, 1);
        }

        private static PCGExecutionContext Context()
        {
            return new PCGExecutionContext
            {
                Seed = 12345,
                CurrentNodeId = 7,
                GenerationBounds = new BoundingBox(
                    new Vector3(-1000, 0, -1000), new Vector3(1000, 200, 1000)),
            };
        }

        private static PCGData Run(PCGNodeBase node, PCGData input)
        {
            return node.OnExecute(Context(), new[] { input });
        }

        private static PCGData Points(Vector3[] positions)
        {
            var data = PCGData.Create(positions.Length);

            for (int i = 0; i < positions.Length; i++)
            {
                var point = PCGPoint.Create(positions[i], 1.0f, i);
                point.UpdateBounds(new Vector3(1.0f, 1.0f, 1.0f));
                data.Points[i] = point;
            }

            return data;
        }

        private static string Describe(PCGData data) =>
            data == null ? "null" : $"{data.Count} point(s)";
    }
}
