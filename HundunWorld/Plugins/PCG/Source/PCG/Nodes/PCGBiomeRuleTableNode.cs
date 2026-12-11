// PCG 插件 - 群系规则表节点
// 属于 FlaxEngine PCG 插件。见 docs/PCG_PLUGIN_DESIGN.md §5.1.50。

using System;
using System.Collections.Generic;
using FlaxEngine;
using PCG.Execution;
using PCG.Graph;

namespace PCG.Nodes
{
    /// <summary>
    /// 把每个点所在位置的群系、密度倍率与物种权重写成属性列。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 数据来自宿主注入的 <see cref="PCGWorldContext.BiomeSource"/>（游戏侧按区域文档里的
    /// <c>PlanetBiome</c> 判定与 <c>BiomeRules</c> 提供）。本节点只负责逐点提问并落列：
    /// <c>$Biome</c>（Int）、<c>$DensityScale</c>（Float），以及每个物种一列
    /// <c>$SpeciesWeight&lt;id&gt;</c>（Float）。
    /// </para>
    /// <para>
    /// 物种列有**上限**（默认 16）：一个来源若报出上百个物种，按上限截断而不是把属性集撑爆。
    /// 被截掉的物种在下游读不到列，这是"上限"这个词的应有之义，不是静默错误。
    /// </para>
    /// <para>
    /// 没有来源时（离屏运行、场景还没接线）每个点写参数里的 <c>Fallback Biome</c>、密度 1，
    /// 并且**只报一次**可读的 <see cref="PCGNodeBase.LastError"/>——一层点因为没接宿主就整层消失，
    /// 是最难查的那种症状。
    /// </para>
    /// </remarks>
    public sealed class PCGBiomeRuleTableNode : PCGNodeBase
    {
        /// <summary>稳定的类型 id。</summary>
        public const string Id = "BiomeRuleTable";

        // 参数下标。顺序是存档格式的一部分，只能往后追加。
        private const int PFallbackBiome = 0;
        private const int PMaxSpeciesColumns = 1;

        /// <summary>本节点读取的参数个数。</summary>
        public const int ParameterCount = 2;

        /// <summary>物种权重列的默认上限。</summary>
        public const int DefaultMaxSpeciesColumns = 16;

        private readonly string _typeId;
        private readonly PCGNodeParameters _params;

        /// <summary>没有来源时写进 <c>$Biome</c> 的群系编号。</summary>
        public int FallbackBiome;

        /// <summary>最多声明多少个物种权重列。</summary>
        public int MaxSpeciesColumns = DefaultMaxSpeciesColumns;

        /// <summary>
        /// 参数槽位表。顺序与上面的 <c>P*</c> 常量一致。
        /// </summary>
        public static PCGNodeParameterInfo[] Parameters => new[]
        {
            new PCGNodeParameterInfo("Fallback Biome", PCGParameterType.Enum, 0,
                new[] { "Water", "Beach", "Farmland", "Grassland", "Forest", "Hill", "Rock", "Mountain", "Snow" },
                "没有群系来源时写进 $Biome 的默认群系"),
            new PCGNodeParameterInfo("Max Species Columns", PCGParameterType.Int, DefaultMaxSpeciesColumns, null,
                "最多写多少个物种权重列（按来源报出的顺序截断）"),
        };

        /// <summary>按序列化参数创建节点。</summary>
        public PCGBiomeRuleTableNode(PCGNodeRegistry.PCGNodeSerializationData data)
        {
            _typeId = Id;
            _params = new PCGNodeParameters(data.Values, data.TypeId);

            FallbackBiome = Math.Clamp(_params.Get(PFallbackBiome, 0), 0, 8);
            MaxSpeciesColumns = Math.Max(0, _params.Get(PMaxSpeciesColumns, DefaultMaxSpeciesColumns));
        }

        /// <inheritdoc />
        public override string TypeId => _typeId;

        /// <inheritdoc />
        public override string DisplayName => "Biome Rule Table";

        /// <inheritdoc />
        public override bool IsThreadSafe => false;

        /// <inheritdoc />
        public override PCGPinDefinition[] InputPins => new[]
        {
            new PCGPinDefinition("In", PCGPinDirection.Input, isRequired: true,
                tooltip: "Points to annotate with biome / density / species weights."),
        };

        /// <inheritdoc />
        public override PCGPinDefinition[] OutputPins => new[]
        {
            new PCGPinDefinition("Out", PCGPinDirection.Output,
                tooltip: "The same points carrying $Biome / $DensityScale / $SpeciesWeight<id> columns."),
        };

        /// <inheritdoc />
        public override string DescribeParameters() =>
            $"fallback={FallbackBiome}, maxSpeciesColumns={MaxSpeciesColumns}";

        /// <inheritdoc />
        public override PCGData OnExecute(PCGExecutionContext context, PCGData[] inputs)
        {
            LastError = null;

            var input = inputs != null && inputs.Length > 0 ? inputs[0] : null;
            if (input == null || input.Count == 0)
                return PCGData.Empty;

            var result = input.Clone();
            var attributes = EnsureAttributes(result);
            int count = result.Count;

            if (!attributes.Contains(PCGAttributeSet.BiomeName))
                attributes.DeclareAttributeUnsafe(PCGAttributeSet.BiomeName, PCGAttributeType.Int);

            if (!attributes.Contains(PCGAttributeSet.DensityScaleName))
                attributes.DeclareAttributeUnsafe(PCGAttributeSet.DensityScaleName, PCGAttributeType.Float);

            var biomes = attributes.GetWritableIntArray(PCGAttributeSet.BiomeName);
            var densities = attributes.GetWritableFloatArray(PCGAttributeSet.DensityScaleName);

            var samples = new PCGBiomeSample[count];
            var source = context.World?.BiomeSource;

            if (source == null)
            {
                // 没有宿主来源：写默认群系，并只报这一次。
                var fallback = new PCGBiomeSample
                {
                    Biome = FallbackBiome,
                    DensityScale = 1.0f,
                    SpeciesIds = Array.Empty<int>(),
                    SpeciesWeights = Array.Empty<float>(),
                };

                for (int i = 0; i < count; i++)
                    samples[i] = fallback;

                LastError = $"Biome Rule Table found no biome source. Every point got Fallback Biome " +
                            $"{FallbackBiome} and density 1; wire a host source for real biome data.";
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    context.ThrowIfCancelled(i);

                    try
                    {
                        samples[i] = source(result.Points[i].Position);
                    }
                    catch (Exception)
                    {
                        // 宿主来源坏了不该让整张图失败：这一格退回默认值，其余照常。
                        samples[i] = new PCGBiomeSample
                        {
                            Biome = FallbackBiome,
                            DensityScale = 1.0f,
                            SpeciesIds = Array.Empty<int>(),
                            SpeciesWeights = Array.Empty<float>(),
                        };
                    }
                }
            }

            // 先把物种 id 按首次出现的顺序收集到上限，再一次性声明列——
            // 逐点声明会让同一列反复脱开/重分配。
            var speciesIds = new List<int>();
            var speciesIndex = new Dictionary<int, int>();
            int limit = MaxSpeciesColumns;

            for (int i = 0; i < count && speciesIds.Count < limit; i++)
            {
                var ids = samples[i].SpeciesIds;

                if (ids == null)
                    continue;

                for (int k = 0; k < ids.Length && speciesIds.Count < limit; k++)
                {
                    int id = ids[k];

                    if (speciesIndex.ContainsKey(id))
                        continue;

                    speciesIndex.Add(id, speciesIds.Count);
                    speciesIds.Add(id);
                }
            }

            var speciesColumns = new float[speciesIds.Count][];

            for (int i = 0; i < speciesIds.Count; i++)
            {
                string name = PCGAttributeSet.SpeciesWeightName(speciesIds[i]);

                if (!attributes.Contains(name))
                    attributes.DeclareAttributeUnsafe(name, PCGAttributeType.Float);

                speciesColumns[i] = attributes.GetWritableFloatArray(name);
            }

            for (int i = 0; i < count; i++)
            {
                context.ThrowIfCancelled(i);

                var sample = samples[i];

                biomes[i] = Math.Clamp(sample.Biome, 0, 8);
                densities[i] = float.IsFinite(sample.DensityScale) ? Math.Clamp(sample.DensityScale, 0.0f, 4.0f) : 1.0f;

                var ids = sample.SpeciesIds;
                var weights = sample.SpeciesWeights;

                if (ids == null || weights == null)
                    continue;

                int n = Math.Min(ids.Length, weights.Length);

                for (int k = 0; k < n; k++)
                {
                    if (!speciesIndex.TryGetValue(ids[k], out int column))
                        continue;

                    speciesColumns[column][i] = float.IsFinite(weights[k]) ? Math.Max(0.0f, weights[k]) : 0.0f;
                }
            }

            return result;
        }

        /// <summary>数据集里的属性存储；缺失时创建并盖到它的点上。</summary>
        private static PCGAttributeSet EnsureAttributes(PCGData data)
        {
            var attributes = data.SharedAttributes;

            if (attributes == null)
            {
                attributes = new PCGAttributeSet(data.Count);
                data.SharedAttributes = attributes;

                for (int i = 0; i < data.Points.Length; i++)
                    data.Points[i].Attributes = attributes;
            }

            return attributes;
        }
    }
}
