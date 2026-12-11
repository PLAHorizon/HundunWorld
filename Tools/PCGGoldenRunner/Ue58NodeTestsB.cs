// PCG Plugin - UE5.8 对齐批次的节点级断言（B 组）。
//
// 覆盖数据标签、加权多模型生成、群系规则表与手工印章四个节点。全部是纯托管逻辑
// （加权生成只走"配置错误"分支，不碰引擎资产），所以能在离屏门里逐条跑。

using System;
using System.Collections.Generic;
using System.Reflection;
using FlaxEngine;
using PCG;
using PCG.Data;
using PCG.Execution;
using PCG.Nodes;
using PCG.Runtime;

using CheckDelegate = PCGGoldenRunner.NodeBehaviourTests.CheckDelegate;

namespace PCGGoldenRunner
{
    internal static class Ue58NodeTestsB
    {
        internal static void Run(CheckDelegate check)
        {
            DataTagsNodeTests(check);
            WeightedMeshSpawnerTests(check);
            BiomeRuleTableTests(check);
            PointStampTests(check);
            VolumeStampFieldTests(check);
        }

        // ---- 数据标签 -----------------------------------------------------

        private static void DataTagsNodeTests(CheckDelegate check)
        {
            var points = Points(new[]
            {
                new Vector3(0, 0, 0),
                new Vector3(10, 0, 0),
                new Vector3(20, 0, 0),
            });

            var added = Run(TagNode(0, "road, Forest"), points);
            check("数据标签：Add 把逗号分隔的标签并入整层",
                added != null && added.Tags != null && added.Tags.Length == 2 &&
                PCGFilterDataByTagNode.HasTag(added.Tags, "road") &&
                PCGFilterDataByTagNode.HasTag(added.Tags, "forest"),
                DescribeTags(added));

            // 大小写不同、重复项都算同一个标签；保留第一次出现的写法。
            var dirty = points.Clone();
            dirty.Tags = new[] { "Road", "road", "forest" };

            var deduped = Run(TagNode(0, "road, alpine"), dirty);
            check("数据标签：Add 对重复/大小写不同项去重且不丢原有标签",
                deduped != null && deduped.Tags.Length == 3 &&
                deduped.Tags[0] == "Road" && deduped.Tags[1] == "forest" &&
                deduped.Tags[2] == "alpine",
                DescribeTags(deduped));

            var removed = Run(TagNode(1, "ROAD"), dirty);
            check("数据标签：Remove 大小写不敏感地去掉匹配项",
                removed != null && removed.Tags.Length == 1 && removed.Tags[0] == "forest",
                DescribeTags(removed));

            var replaced = Run(TagNode(2, "trail, Road, trail"), dirty);
            check("数据标签：Replace 整体替换并去重",
                replaced != null && replaced.Tags.Length == 2 &&
                replaced.Tags[0] == "trail" && replaced.Tags[1] == "Road",
                DescribeTags(replaced));

            var cleared = Run(TagNode(2, string.Empty), dirty);
            check("数据标签：Replace 空串清空整层标签（不报错）",
                cleared != null && cleared.Tags.Length == 0 && cleared.Count == points.Count);

            var noop = Run(TagNode(0, string.Empty), dirty);
            check("数据标签：Add 空串是安全输入（标签保留并去重，不报错）",
                noop != null && noop.Tags.Length == 2 &&
                PCGFilterDataByTagNode.HasTag(noop.Tags, "Road") &&
                PCGFilterDataByTagNode.HasTag(noop.Tags, "forest"),
                DescribeTags(noop));

            // 克隆 / 子图靠的就是 Clone 与 Merge 的标签传播；这里用 Clone 走一遍跨层路径。
            var tagged = Run(TagNode(0, "road"), points);
            var cloned = tagged.Clone();
            var included = Run(FilterNode("road", 0), cloned);
            var excluded = Run(FilterNode("road", 1), cloned);

            check("数据标签：经克隆传播后 Include 通过、Exclude 丢弃",
                included != null && included.Count == points.Count &&
                excluded != null && excluded.Count == 0,
                $"{Describe(included)} / {Describe(excluded)}");

            var caseInsensitive = Run(FilterNode("ROAD", 0), tagged);
            check("数据标签：过滤标签大小写不敏感",
                caseInsensitive != null && caseInsensitive.Count == points.Count,
                Describe(caseInsensitive));

            var emptyFilter = Run(FilterNode(string.Empty, 1), tagged);
            check("数据标签：过滤标签为空时不筛选（原样通过）",
                emptyFilter != null && emptyFilter.Count == points.Count,
                Describe(emptyFilter));

            var emptyLayer = Run(FilterNode("road", 0), PCGData.Empty);
            check("数据标签：空层经过滤器仍是空层", emptyLayer != null && emptyLayer.Count == 0);

            var wrongTag = Run(FilterNode("water", 0), tagged);
            check("数据标签：没有匹配标签时 Include 输出空层",
                wrongTag != null && wrongTag.Count == 0);
        }

        private static PCGDataTagsNode TagNode(int op, string tags)
        {
            return new PCGDataTagsNode(Data(PCGDataTagsNode.Id, op, tags));
        }

        private static PCGFilterDataByTagNode FilterNode(string tag, int mode)
        {
            return new PCGFilterDataByTagNode(Data(PCGFilterDataByTagNode.Id, tag, mode));
        }

        private static string DescribeTags(PCGData data) =>
            data?.Tags == null ? "null" : $"[{string.Join(",", data.Tags)}]";

        // ---- 加权多模型生成 -----------------------------------------------

        private static void WeightedMeshSpawnerTests(CheckDelegate check)
        {
            // A=1 / B=3：1000 个点的分布应接近 1:3（±10% 的相对容差）。
            var weights = new[] { 1.0f, 3.0f };
            int a = 0, b = 0;

            for (int i = 0; i < 1000; i++)
            {
                int pick = PCGWeightedMeshSpawnerNode.PickWeightedIndex(i, weights);

                if (pick == 0)
                    a++;
                else if (pick == 1)
                    b++;
            }

            float ratio = a > 0 ? b / (float)a : 0.0f;
            check("加权生成：A=1/B=3 的 1000 点分布接近 1:3（±10%）",
                a > 0 && ratio >= 2.7f && ratio <= 3.3f,
                $"A={a}, B={b}, ratio={ratio:F3}");

            bool stable = true;
            for (int i = 0; i < 200; i++)
            {
                if (PCGWeightedMeshSpawnerNode.PickWeightedIndex(i, weights) !=
                    PCGWeightedMeshSpawnerNode.PickWeightedIndex(i, weights))
                {
                    stable = false;
                    break;
                }
            }

            check("加权生成：同一种子永远得到同一个模型", stable);

            check("加权生成：空表与全零权重给出 -1",
                PCGWeightedMeshSpawnerNode.PickWeightedIndex(1, Array.Empty<float>()) == -1 &&
                PCGWeightedMeshSpawnerNode.PickWeightedIndex(1, new[] { 0.0f, 0.0f }) == -1 &&
                PCGWeightedMeshSpawnerNode.PickWeightedIndex(1, null) == -1);

            check("加权生成：权重表解析接受多行 `模型|权重`",
                PCGWeightedMeshSpawnerNode.TryParseWeightedModels("tree|1\nrock|3", out var parsed, out _) &&
                parsed.Length == 2 && parsed[0].Model == "tree" && Math.Abs(parsed[1].Weight - 3.0f) < 1e-6f);

            check("加权生成：空表解析失败并给出可读原因",
                !PCGWeightedMeshSpawnerNode.TryParseWeightedModels("   ", out _, out string emptyError) &&
                !string.IsNullOrEmpty(emptyError), emptyError);

            check("加权生成：非法行（缺分隔符/坏权重/非正权重）解析失败",
                !PCGWeightedMeshSpawnerNode.TryParseWeightedModels("tree", out _, out string missingBar) &&
                !string.IsNullOrEmpty(missingBar) &&
                !PCGWeightedMeshSpawnerNode.TryParseWeightedModels("tree|abc", out _, out string badNumber) &&
                !string.IsNullOrEmpty(badNumber) &&
                !PCGWeightedMeshSpawnerNode.TryParseWeightedModels("tree|0", out _, out string zeroWeight) &&
                !string.IsNullOrEmpty(zeroWeight));

            // 配置错误在运行期只报一次，并原样透传输入——绝不静默吞掉整层。
            var points = Points(new[] { new Vector3(0, 0, 0), new Vector3(10, 0, 0) });
            var emptyNode = SpawnerNode(string.Empty, 1.0f, 1.0f, true, 10);
            var passthrough = Run(emptyNode, points);

            check("加权生成：空权重表在运行期报错并原样透传输入",
                passthrough != null && passthrough.Count == points.Count &&
                !string.IsNullOrEmpty(emptyNode.LastError),
                emptyNode.LastError ?? Describe(passthrough));

            var badNode = SpawnerNode("tree|oops", 1.0f, 1.0f, true, 10);
            var badRun = Run(badNode, points);

            check("加权生成：非法行在运行期报错并原样透传输入",
                badRun != null && badRun.Count == points.Count &&
                !string.IsNullOrEmpty(badNode.LastError),
                badNode.LastError ?? Describe(badRun));

            check("加权生成：参数槽位表长度与 P* 常量一致",
                PCGWeightedMeshSpawnerNode.Parameters.Length == PCGWeightedMeshSpawnerNode.ParameterCount &&
                PCGWeightedMeshSpawnerNode.ParameterCount == 8);
        }

        private static PCGWeightedMeshSpawnerNode SpawnerNode(
            string models, float min, float max, bool yaw, int maxInstances)
        {
            return new PCGWeightedMeshSpawnerNode(Data(
                PCGWeightedMeshSpawnerNode.Id, models, min, max, false, yaw, maxInstances, false));
        }

        // ---- 群系规则表 ---------------------------------------------------

        private static void BiomeRuleTableTests(CheckDelegate check)
        {
            var points = Points(new[]
            {
                new Vector3(-100, 0, 0),  // 森林
                new Vector3(100, 0, 0),   // 雪原
            });

            var context = Context();
            context.World.BiomeSource = position => position.X < 0.0f
                ? new PCGBiomeSample
                {
                    Biome = 4,
                    DensityScale = 0.8f,
                    SpeciesIds = new[] { 7, 8 },
                    SpeciesWeights = new[] { 2.0f, 1.0f },
                }
                : new PCGBiomeSample
                {
                    Biome = 8,
                    DensityScale = 0.4f,
                    SpeciesIds = new[] { 9 },
                    SpeciesWeights = new[] { 0.5f },
                };

            var node = new PCGBiomeRuleTableNode(Data(PCGBiomeRuleTableNode.Id, 0, 16));
            var result = node.OnExecute(context, new[] { points });

            bool ok = result != null && result.Count == 2 && result.SharedAttributes != null;

            if (ok)
            {
                var attributes = result.SharedAttributes;

                ok = attributes.GetInt(PCGAttributeSet.BiomeName, 0) == 4 &&
                     attributes.GetInt(PCGAttributeSet.BiomeName, 1) == 8 &&
                     Math.Abs(attributes.GetFloat(PCGAttributeSet.DensityScaleName, 0) - 0.8f) < 1e-5f &&
                     Math.Abs(attributes.GetFloat(PCGAttributeSet.DensityScaleName, 1) - 0.4f) < 1e-5f &&
                     Math.Abs(attributes.GetFloat(PCGAttributeSet.SpeciesWeightName(7), 0) - 2.0f) < 1e-5f &&
                     Math.Abs(attributes.GetFloat(PCGAttributeSet.SpeciesWeightName(8), 0) - 1.0f) < 1e-5f &&
                     Math.Abs(attributes.GetFloat(PCGAttributeSet.SpeciesWeightName(9), 1) - 0.5f) < 1e-5f &&
                     attributes.GetFloat(PCGAttributeSet.SpeciesWeightName(9), 0) == 0.0f;
            }

            check("群系规则表：森林/雪原两点写出 $Biome、$DensityScale 与物种列",
                ok, Describe(result));

            // 物种列上限：来源报 20 个物种，上限 4 时只应声明前 4 列。
            var cappedContext = Context();
            var manyIds = new int[20];
            var manyWeights = new float[20];

            for (int i = 0; i < manyIds.Length; i++)
            {
                manyIds[i] = 100 + i;
                manyWeights[i] = 1.0f;
            }

            cappedContext.World.BiomeSource = _ => new PCGBiomeSample
            {
                Biome = 3,
                DensityScale = 1.0f,
                SpeciesIds = manyIds,
                SpeciesWeights = manyWeights,
            };

            var cappedNode = new PCGBiomeRuleTableNode(Data(PCGBiomeRuleTableNode.Id, 0, 4));
            var capped = cappedNode.OnExecute(cappedContext, new[] { Points(new[] { Vector3.Zero }) });

            bool capOk = capped?.SharedAttributes != null &&
                         capped.SharedAttributes.Contains(PCGAttributeSet.SpeciesWeightName(100)) &&
                         capped.SharedAttributes.Contains(PCGAttributeSet.SpeciesWeightName(103)) &&
                         !capped.SharedAttributes.Contains(PCGAttributeSet.SpeciesWeightName(104));

            check("群系规则表：物种列按上限截断（只声明前 N 个）", capOk);

            // 无来源：写回退群系、密度 1，并只报一次。
            var noSourceNodes = new PCGBiomeRuleTableNode(Data(PCGBiomeRuleTableNode.Id, 5, 16));
            var noSource = noSourceNodes.OnExecute(Context(), new[] { points });

            check("群系规则表：无来源时写 Fallback Biome 并报一次可读错误",
                noSource?.SharedAttributes != null &&
                noSource.SharedAttributes.GetInt(PCGAttributeSet.BiomeName, 0) == 5 &&
                noSource.SharedAttributes.GetInt(PCGAttributeSet.BiomeName, 1) == 5 &&
                Math.Abs(noSource.SharedAttributes.GetFloat(PCGAttributeSet.DensityScaleName, 0) - 1.0f) < 1e-6f &&
                !string.IsNullOrEmpty(noSourceNodes.LastError),
                noSourceNodes.LastError ?? Describe(noSource));
        }

        // ---- 手工印章 -----------------------------------------------------

        private static void PointStampTests(CheckDelegate check)
        {
            var stamps = new[]
            {
                Stamp("a", new Vector3(1, 2, 3), "tree"),
                Stamp("b", new Vector3(4, 5, 6), "rock"),
                Stamp("c", new Vector3(7, 8, 9), "TREE"),
            };

            var context = Context();
            context.World.PointStampSource = stamps;

            var node = StampNode(string.Empty, 1.0f, 0);
            var all = node.OnExecute(context, Array.Empty<PCGData>());

            bool ok = all != null && all.Count == 3 && all.SharedAttributes != null;

            if (ok)
            {
                ok = all.Points[0].Position == new Vector3(1, 2, 3) &&
                     all.Points[1].Position == new Vector3(4, 5, 6) &&
                     all.Points[2].Position == new Vector3(7, 8, 9) &&
                     all.SharedAttributes.GetString(PCGAttributeSet.StampIdName, 0) == "a" &&
                     all.SharedAttributes.GetString(PCGAttributeSet.StampIdName, 2) == "c";
            }

            check("手工印章：全部输出点的位置与 $StampId", ok, Describe(all));

            int firstSeedA = all != null && all.Count > 0 ? all.Points[0].Seed : 0;
            var again = node.OnExecute(context, Array.Empty<PCGData>());

            check("手工印章：同 Id 重跑得到同一种子（位置不变）",
                all != null && again != null && again.Count == 3 && all.Count == 3 &&
                again.Points[0].Seed == firstSeedA &&
                again.Points[0].Position == all.Points[0].Position,
                $"{firstSeedA} / {again?.Points[0].Seed}");

            check("手工印章：Seed 由 Id 稳定派生、不同 Id 不同种子",
                PCGPointStampNode.SeedFromId("a") == PCGPointStampNode.SeedFromId("a") &&
                PCGPointStampNode.SeedFromId("a") != PCGPointStampNode.SeedFromId("b") &&
                PCGPointStampNode.SeedFromId(string.Empty) == 0);

            var filtered = StampNode("tree", 1.0f, 0).OnExecute(context, Array.Empty<PCGData>());
            check("手工印章：Tag 过滤大小写不敏感（只留 tree/TREE 两笔）",
                filtered != null && filtered.Count == 2 && filtered.SharedAttributes != null &&
                filtered.SharedAttributes.GetString(PCGAttributeSet.StampIdName, 0) == "a" &&
                filtered.SharedAttributes.GetString(PCGAttributeSet.StampIdName, 1) == "c",
                Describe(filtered));

            var capped = StampNode(string.Empty, 2.0f, 2).OnExecute(context, Array.Empty<PCGData>());
            check("手工印章：Max Count 截断并应用统一缩放",
                capped != null && capped.Count == 2 &&
                Math.Abs(capped.Points[0].Scale.X - 2.0f) < 1e-5f,
                Describe(capped));

            var emptyNode = new PCGPointStampNode(Data(PCGPointStampNode.Id, string.Empty, 1.0f, 0));
            var emptyRun = emptyNode.OnExecute(Context(), Array.Empty<PCGData>());

            check("手工印章：没有来源时 LastError 非空且输出空层",
                emptyRun != null && emptyRun.Count == 0 && !string.IsNullOrEmpty(emptyNode.LastError),
                emptyNode.LastError ?? Describe(emptyRun));

            check("手工印章：参数槽位表长度与 P* 常量一致",
                PCGPointStampNode.Parameters.Length == PCGPointStampNode.ParameterCount &&
                PCGPointStampNode.ParameterCount == 3);
        }

        private static PCGPointStamp Stamp(string id, Vector3 position, string tag)
        {
            return new PCGPointStamp
            {
                Id = id,
                Position = position,
                Rotation = Quaternion.Identity,
                Scale = Float3.One,
                ModelPath = "Content/PCG/Tree.flax",
                Tag = tag,
            };
        }

        private static PCGPointStampNode StampNode(string tag, float scale, int maxCount)
        {
            return new PCGPointStampNode(Data(PCGPointStampNode.Id, tag, scale, maxCount));
        }

        // ---- 体积字段存在性（不建 Actor，只查契约） ------------------------

        private static void VolumeStampFieldTests(CheckDelegate check)
        {
            var stamps = typeof(PCGVolume).GetField("Stamps", BindingFlags.Public | BindingFlags.Instance);

            check("PCGVolume.Stamps 字段存在、类型为 PCGPointStamp[]、参与序列化",
                stamps != null && stamps.FieldType == typeof(PCGPointStamp[]) &&
                stamps.GetCustomAttributes(typeof(NoSerializeAttribute), true).Length == 0,
                stamps == null ? "field missing" : stamps.FieldType.Name);

            var biome = typeof(PCGVolume).GetField("BiomeSource", BindingFlags.Public | BindingFlags.Instance);

            check("PCGVolume.BiomeSource 字段存在且标了 [NoSerialize]",
                biome != null &&
                biome.GetCustomAttributes(typeof(NoSerializeAttribute), true).Length > 0,
                biome == null ? "field missing" : biome.FieldType.Name);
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
