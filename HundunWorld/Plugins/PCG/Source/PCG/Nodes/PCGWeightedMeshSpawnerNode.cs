// PCG 插件 - 多模型加权生成节点
// 属于 FlaxEngine PCG 插件。见 docs/PCG_PLUGIN_DESIGN.md §5.1.49。

using System;
using System.Collections.Generic;
using System.Globalization;
using FlaxEngine;
using PCG.Execution;
using PCG.Graph;

namespace PCG.Nodes
{
    /// <summary>
    /// 按权重在多个模型之间做确定性选择，并在每个输入点上生成一个 StaticModel。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>选择由点的 <see cref="PCGPoint.Seed"/> 决定</b>：<see cref="PickWeightedIndex"/> 是纯函数，
    /// 同一个种子永远给出同一个模型，于是"同一张图、同一批点重跑一次"不会把树种换成石头。
    /// 权重来自参数里的多行 <c>模型|权重</c>；模型可以写资产 Guid，也可以写内容路径。
    /// </para>
    /// <para>
    /// <b>归属、预算与清理沿用静态模型生成器</b>：Actor 名字走 <see cref="PCGSpawnNaming"/> 的共享前缀与
    /// 格子记号，体积因此能按前缀与格子精确认领自己的产出；<c>Max Instances</c> 是每次运行的硬上限。
    /// 只在主线程执行（建 Actor 不是线程安全的）。
    /// </para>
    /// <para>
    /// 非法行、空表或权重全部非正时，节点在**构造期**就记下配置错误；运行期报一次并原样透传输入，
    /// 而不是静默地什么都不生成。
    /// </para>
    /// </remarks>
    public sealed class PCGWeightedMeshSpawnerNode : PCGNodeBase
    {
        /// <summary>稳定的类型 id。</summary>
        public const string Id = "WeightedMeshSpawner";

        // 参数下标。顺序是存档格式的一部分，只能往后追加。
        private const int PWeightedModels = 0;
        private const int PScaleMin = 1;
        private const int PScaleMax = 2;
        private const int PAlignToNormal = 3;
        private const int PRandomYaw = 4;
        private const int PMaxInstances = 5;
        private const int PParentToTerrain = 6;
        private const int PDensityThreshold = 7;

        /// <summary>本节点读取的参数个数。</summary>
        public const int ParameterCount = 8;

        /// <summary>一次运行默认最多生成多少件（每个都是完整的场景 Actor）。</summary>
        public const int DefaultMaxInstances = 5000;

        /// <summary>权重表里的一行：模型（Guid 或内容路径）与它的相对权重。</summary>
        public readonly struct WeightedModelSpec
        {
            /// <summary>模型写法的原文。</summary>
            public readonly string Model;

            /// <summary>相对权重（必须为正有限值）。</summary>
            public readonly float Weight;

            /// <summary>创建一行。</summary>
            public WeightedModelSpec(string model, float weight)
            {
                Model = model;
                Weight = weight;
            }
        }

        private readonly string _typeId;
        private readonly PCGNodeParameters _params;
        private readonly WeightedModelSpec[] _models;
        private readonly string _configError;

        /// <summary>多行 <c>模型|权重</c> 的原文。</summary>
        public string WeightedModels = string.Empty;

        /// <summary>单件缩放的下界。</summary>
        public float ScaleMin = 1.0f;

        /// <summary>单件缩放的上界。</summary>
        public float ScaleMax = 1.0f;

        /// <summary>是否沿用点自带的朝向（通常是表面法线对齐）。</summary>
        public bool AlignToNormal;

        /// <summary>是否给每件绕自身向上轴加一个随机偏航。</summary>
        public bool RandomYaw = true;

        /// <summary>一次运行最多生成多少件。</summary>
        public int MaxInstances = DefaultMaxInstances;

        /// <summary>生成物挂到点位所在地形之下，而不是体积之下。</summary>
        public bool ParentToTerrain;

        /// <summary>
        /// 点的密度低于 [0,1] 随机抽签时跳过（与静态模型 / 植被生成器同一条判据）；0 表示不看密度。
        /// </summary>
        public float DensityThreshold;

        /// <summary>最近一次运行生成了几件。</summary>
        public int SpawnedCount { get; private set; }

        /// <summary>最近一次运行是否在 <see cref="MaxInstances"/> 处停下。</summary>
        public bool LastRunWasCapped { get; private set; }

        /// <summary>
        /// 参数槽位表。顺序与上面的 <c>P*</c> 常量一致。
        /// </summary>
        public static PCGNodeParameterInfo[] Parameters => new[]
        {
            new PCGNodeParameterInfo("Weighted Models", PCGParameterType.String, string.Empty, null,
                "多行 `模型|权重`；模型可写资产 Guid 或内容路径，权重为正数"),
            new PCGNodeParameterInfo("Model Scale Min", PCGParameterType.Float, 1.0f, null,
                "单件缩放的下界（乘在点的缩放上）"),
            new PCGNodeParameterInfo("Model Scale Max", PCGParameterType.Float, 1.0f, null,
                "单件缩放的上界（乘在点的缩放上）"),
            new PCGNodeParameterInfo("Align To Normal", PCGParameterType.Bool, false, null,
                "沿用点自带的朝向（通常由表面采样给出）"),
            new PCGNodeParameterInfo("Random Yaw", PCGParameterType.Bool, true, null,
                "给每件绕自身向上轴加随机偏航"),
            new PCGNodeParameterInfo("Max Instances", PCGParameterType.Int, DefaultMaxInstances, null,
                "一次运行最多生成多少件"),
            new PCGNodeParameterInfo("Parent To Terrain", PCGParameterType.Bool, false, null,
                "挂到点位所在地形之下，而不是体积之下"),
            new PCGNodeParameterInfo("Density Threshold", PCGParameterType.Float, 0.0f, null,
                "点的密度低于随机抽签时跳过（0 表示每个点都摆）"),
        };

        /// <summary>按序列化参数创建节点。</summary>
        public PCGWeightedMeshSpawnerNode(PCGNodeRegistry.PCGNodeSerializationData data)
        {
            _typeId = Id;
            _params = new PCGNodeParameters(data.Values, data.TypeId);

            WeightedModels = _params.Get(PWeightedModels, string.Empty) ?? string.Empty;

            ScaleMin = _params.Get(PScaleMin, 1.0f);
            ScaleMax = _params.Get(PScaleMax, 1.0f);

            if (ScaleMax < ScaleMin)
            {
                float swap = ScaleMin;
                ScaleMin = ScaleMax;
                ScaleMax = swap;
            }

            ScaleMin = Math.Max(0.0001f, ScaleMin);
            ScaleMax = Math.Max(ScaleMin, ScaleMax);

            AlignToNormal = _params.Get(PAlignToNormal, false);
            RandomYaw = _params.Get(PRandomYaw, true);
            MaxInstances = Math.Max(0, _params.Get(PMaxInstances, DefaultMaxInstances));
            ParentToTerrain = _params.Get(PParentToTerrain, false);
            DensityThreshold = Mathf.Clamp(_params.Get(PDensityThreshold, 0.0f), 0.0f, 1.0f);

            if (TryParseWeightedModels(WeightedModels, out var parsed, out string parseError))
            {
                _models = parsed;
                _configError = null;
            }
            else
            {
                _models = Array.Empty<WeightedModelSpec>();
                _configError = parseError;
            }
        }

        /// <inheritdoc />
        public override string TypeId => _typeId;

        /// <inheritdoc />
        public override string DisplayName => "Weighted Mesh Spawner";

        /// <inheritdoc />
        public override bool IsThreadSafe => false;

        /// <inheritdoc />
        public override PCGPinDefinition[] InputPins => new[]
        {
            new PCGPinDefinition("In", PCGPinDirection.Input, isRequired: true,
                tooltip: "Points at which a weighted model is spawned."),
        };

        /// <inheritdoc />
        public override PCGPinDefinition[] OutputPins => new[]
        {
            new PCGPinDefinition("Out", PCGPinDirection.Output,
                tooltip: "Points that actually produced an instance."),
        };

        /// <inheritdoc />
        public override string DescribeParameters() =>
            $"{_models.Length} model(s), scale=[{ScaleMin:F2},{ScaleMax:F2}], " +
            $"align={AlignToNormal}, yaw={RandomYaw}, max={MaxInstances}, parentTerrain={ParentToTerrain}, " +
            $"densityThreshold={DensityThreshold:F2}";

        /// <inheritdoc />
        public override PCGData OnExecute(PCGExecutionContext context, PCGData[] inputs)
        {
            SpawnedCount = 0;
            LastRunWasCapped = false;
            LastError = null;

            var input = inputs != null && inputs.Length > 0 ? inputs[0] : null;
            if (input == null || input.Count == 0)
                return PCGData.Empty;

            if (_configError != null)
            {
                LastError = "Weighted Mesh Spawner cannot run: " + _configError;
                return input;
            }

            if (MaxInstances <= 0)
            {
                LastError = "Max Instances is zero, so nothing can be spawned.";
                return input;
            }

            // 预览/判定运行把输入原样交回：不解析资产、也不建 Actor。
            if (context.DryRun)
                return input;

            var models = new Model[_models.Length];
            var labels = new string[_models.Length];
            var weights = new float[_models.Length];
            int valid = 0;

            for (int i = 0; i < _models.Length; i++)
            {
                var spec = _models[i];
                var model = ResolveModel(spec.Model);

                if (model == null)
                {
                    // 取不到的模型退出抽签：否则每个抽到它的点都会白白被跳过。
                    Debug.LogWarning($"[PCG] {Id}: model '{spec.Model}' is not loaded or is not a Model; skipped.");
                    continue;
                }

                models[i] = model;
                labels[i] = string.IsNullOrEmpty(model.Path)
                    ? "Model"
                    : System.IO.Path.GetFileNameWithoutExtension(model.Path);
                weights[i] = spec.Weight;
                valid++;
            }

            if (valid == 0)
            {
                LastError = "None of the weighted models could be loaded.";
                Debug.LogWarning($"[PCG] {Id}: {LastError}");
                return input;
            }

            var points = input.Points;
            var spawned = new List<int>(Mathf.Min(points.Length, MaxInstances));

            for (int i = 0; i < points.Length; i++)
            {
                context.ThrowIfCancelled(i);

                if (spawned.Count >= MaxInstances)
                {
                    LastRunWasCapped = true;
                    break;
                }

                var point = points[i];

                // 分区运行在带 padding 的区域上跑；padding 里的点在这里生成会在邻格重复。
                if (!context.IsInsideClip(point.Position))
                    continue;

                if (DensityThreshold > 0.0f)
                {
                    // 逐点确定性抽签：同种子重跑得到同一组选择。
                    var densityRng = context.GetRng(i);
                    if (point.Density < densityRng.NextFloat())
                        continue;
                }

                int pick = PickWeightedIndex(point.Seed, weights);
                if (pick < 0 || models[pick] == null)
                    continue;

                // 缩放抽签是逐点的：同种子重跑得到同一组缩放与朝向。
                var scaleRng = context.GetRng(i + 104729);
                float scale = scaleRng.NextRange(ScaleMin, ScaleMax);

                var rotation = AlignToNormal ? point.Rotation : Quaternion.Identity;

                if (RandomYaw)
                {
                    var yawRng = context.GetRng(i + 153649);
                    rotation = PCGPointTransform.YawAboutLocalUp(rotation, yawRng.NextRange(0.0f, Mathf.TwoPi));
                }

                var actor = new StaticModel
                {
                    Model = models[pick],
                    Name = PCGSpawnNaming.ActorName(labels[pick], i, context.LayerIndex,
                        context.ClipCell.HasValue ? context.ClipCell.Value.IndexX : 0,
                        context.ClipCell.HasValue ? context.ClipCell.Value.IndexZ : 0),
                    Transform = new Transform(
                        point.Position,
                        rotation,
                        new Float3(point.Scale.X * scale, point.Scale.Y * scale, point.Scale.Z * scale)),
                };

                var parent = ParentToTerrain
                    ? (Actor)context.World?.FindTerrainAt(point.Position) ?? (context.Source as Actor)
                    : context.Source as Actor;

                if (!PCGActors.TrySpawn(actor, parent))
                {
                    Debug.LogWarning($"[PCG] {Id}: failed to spawn actor for point {i}.");
                    continue;
                }

                spawned.Add(i);
                SpawnedCount++;
            }

            if (LastRunWasCapped)
            {
                Debug.LogWarning($"[PCG] {Id}: stopped at Max Instances ({MaxInstances}) of {points.Length} point(s).");
            }

            if (spawned.Count == 0)
                return PCGData.Empty;

            if (spawned.Count == points.Length)
                return input;

            return PCGData.Gather(input, spawned.ToArray(), spawned.Count);
        }

        /// <summary>
        /// 按种子在权重之间做一次确定性抽取；全零/空表返回 -1。
        /// </summary>
        /// <remarks>
        /// 纯函数、不依赖图或引擎，所以"同种子同模型"与权重分布都能离屏断言。
        /// 抽样值是种子经 SplitMix64 打散后落在 [0,1) 的那一位。
        /// </remarks>
        public static int PickWeightedIndex(long seed, float[] weights)
        {
            if (weights == null || weights.Length == 0)
                return -1;

            float total = 0.0f;

            for (int i = 0; i < weights.Length; i++)
            {
                float weight = weights[i];
                if (float.IsFinite(weight) && weight > 0.0f)
                    total += weight;
            }

            if (!(total > 0.0f))
                return -1;

            double target = UnitFromSeed(seed) * total;
            double running = 0.0;

            for (int i = 0; i < weights.Length; i++)
            {
                float weight = weights[i];
                if (!float.IsFinite(weight) || weight <= 0.0f)
                    continue;

                running += weight;

                if (target < running)
                    return i;
            }

            // 浮点累加的最后一点误差：落回最后一个正权重。
            for (int i = weights.Length - 1; i >= 0; i--)
            {
                if (float.IsFinite(weights[i]) && weights[i] > 0.0f)
                    return i;
            }

            return -1;
        }

        /// <summary>把种子打散成 [0,1) 的确定性单位值。</summary>
        public static double UnitFromSeed(long seed)
        {
            ulong x = unchecked((ulong)seed + 0x9E3779B97F4A7C15UL);
            x = unchecked((x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL);
            x = unchecked((x ^ (x >> 27)) * 0x94D049BB133111EBUL);
            x ^= x >> 31;

            return (x >> 11) * (1.0 / 9007199254740992.0);
        }

        /// <summary>解析多行 <c>模型|权重</c>；空表、坏行与非正权重都给出可读原因。</summary>
        public static bool TryParseWeightedModels(
            string text, out WeightedModelSpec[] models, out string error)
        {
            models = Array.Empty<WeightedModelSpec>();
            error = null;

            if (string.IsNullOrWhiteSpace(text))
            {
                error = "Weighted Models is empty; add at least one 'model|weight' line.";
                return false;
            }

            var list = new List<WeightedModelSpec>();
            var lines = text.Split('\n');

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i]?.Trim();
                if (string.IsNullOrEmpty(line))
                    continue;

                int bar = line.IndexOf('|');

                if (bar <= 0 || bar >= line.Length - 1)
                {
                    error = $"line '{line}' must be written as 'model|weight'.";
                    models = Array.Empty<WeightedModelSpec>();
                    return false;
                }

                string model = line.Substring(0, bar).Trim();
                string weightText = line.Substring(bar + 1).Trim();

                if (model.Length == 0)
                {
                    error = $"line '{line}' has no model before '|'.";
                    models = Array.Empty<WeightedModelSpec>();
                    return false;
                }

                if (!float.TryParse(weightText, NumberStyles.Float, CultureInfo.InvariantCulture,
                        out float weight) || !float.IsFinite(weight) || weight <= 0.0f)
                {
                    error = $"line '{line}' has an invalid weight '{weightText}' (expected a positive number).";
                    models = Array.Empty<WeightedModelSpec>();
                    return false;
                }

                list.Add(new WeightedModelSpec(model, weight));
            }

            if (list.Count == 0)
            {
                error = "Weighted Models contains no usable 'model|weight' line.";
                return false;
            }

            models = list.ToArray();
            return true;
        }

        /// <summary>把一行模型写法解析成资产：先按 Guid，再按内容路径。</summary>
        private static Model ResolveModel(string value)
        {
            if (string.IsNullOrEmpty(value))
                return null;

            if (Guid.TryParse(value, out var id))
                return PCGAssetLoading.Resolve<Model>(id);

            return Content.Load<Model>(value);
        }
    }
}
