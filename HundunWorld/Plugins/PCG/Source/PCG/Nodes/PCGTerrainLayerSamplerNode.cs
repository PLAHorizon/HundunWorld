// PCG 插件 - 地表遮罩采样节点
// 属于 FlaxEngine PCG 插件。见 docs/PCG_PLUGIN_DESIGN.md §5.1.46。

using System;
using System.Collections.Generic;
using FlaxEngine;
using PCG.Execution;
using PCG.Graph;

namespace PCG.Nodes
{
    /// <summary>
    /// 按一张地表遮罩筛选点，或把遮罩值写成 <c>$LayerWeight</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// Flax 没有 UE 的地形层权重通道，所以这里以**遮罩资产**（Texture）作数据源：一张手绘的层分布图，
    /// 白色表示"这一层在这里"，黑色表示"不在这里"。采样走 <see cref="PCGTextureSampling"/> 的双线性灰度核，
    /// 不做压缩纹理或多平面的隐式解码。
    /// </para>
    /// <para>
    /// 两种输出：<c>Filter</c> 只留下权重落在 <c>Weight Min / Max</c> 之间的点；<c>Write</c> 保留全部点，
    /// 把权重写进 <c>$LayerWeight</c>，让下游可以继续重映射或再筛。<c>Invert</c> 翻转权重（白表示否）。
    /// </para>
    /// <para>
    /// <b>缺资产不静默清空</b>：遮罩路径为空、加载不到、或取不出 CPU 像素时，节点把输入**原样透传**
    /// 并设置一次可读的 <see cref="PCGNodeBase.LastError"/>——整层点被悄悄扔掉是最难查的症状，
    /// 而"没筛"至少是可解释的行为，错误也摆在面板与本次运行的告警里。
    /// </para>
    /// </remarks>
    public sealed class PCGTerrainLayerSamplerNode : PCGNodeBase
    {
        /// <summary>稳定的类型 id。</summary>
        public const string Id = "TerrainLayerSampler";

        // 参数下标。顺序是存档格式的一部分，只能往后追加。
        private const int PMaskTexture = 0;
        private const int PUvMode = 1;
        private const int PUvScale = 2;
        private const int PUvOffset = 3;
        private const int PWeightMin = 4;
        private const int PWeightMax = 5;
        private const int PInvert = 6;
        private const int POutputMode = 7;

        /// <summary>本节点读取的参数个数。</summary>
        public const int ParameterCount = 8;

        /// <summary>遮罩之外的坐标怎么映射到纹理。</summary>
        public enum UvMode
        {
            /// <summary>直接用世界 XZ 坐标。</summary>
            WorldXZ = 0,

            /// <summary>相对生成区域的最小角（局部 XZ）。</summary>
            LocalXZ = 1,
        }

        /// <summary>采样结果怎么交出去。</summary>
        public enum OutputMode
        {
            /// <summary>只保留权重落在区间里的点。</summary>
            Filter = 0,

            /// <summary>保留全部点，把权重写成 $LayerWeight。</summary>
            Write = 1,
        }

        private readonly string _typeId;
        private readonly PCGNodeParameters _params;

        /// <summary>遮罩纹理的内容路径。</summary>
        public string MaskTexture = string.Empty;

        /// <summary>用世界坐标还是区域局部坐标。</summary>
        public UvMode Mode = UvMode.WorldXZ;

        /// <summary>图像的一份完整拷贝占多少世界单位（UV 缩放）。</summary>
        public float UvScale = 1000.0f;

        /// <summary>在映射好的 UV 上再加的偏移（两个轴同一个值）。</summary>
        public float UvOffset;

        /// <summary>权重区间的下界。</summary>
        public float WeightMin;

        /// <summary>权重区间的上界。</summary>
        public float WeightMax = 1.0f;

        /// <summary>翻转权重：白表示不要。</summary>
        public bool Invert;

        /// <summary>过滤还是写权重。</summary>
        public OutputMode Output = OutputMode.Filter;

        /// <summary>
        /// 参数槽位表。顺序与上面的 <c>P*</c> 常量一致。
        /// </summary>
        public static PCGNodeParameterInfo[] Parameters => new[]
        {
            new PCGNodeParameterInfo("Mask Texture", PCGParameterType.String, string.Empty, null,
                "地表遮罩纹理的内容路径；留空表示不采样"),
            new PCGNodeParameterInfo("UV Mode", PCGParameterType.Enum, (int)UvMode.WorldXZ,
                new[] { "World XZ", "Local XZ" }, "用世界坐标还是生成区域的局部坐标"),
            new PCGNodeParameterInfo("UV Scale", PCGParameterType.Float, 1000.0f, null,
                "图像一份完整拷贝占多少世界单位"),
            new PCGNodeParameterInfo("UV Offset", PCGParameterType.Float, 0.0f, null,
                "映射好的 UV 上再加的偏移（两个轴同一个值）"),
            new PCGNodeParameterInfo("Weight Min", PCGParameterType.Float, 0.0f, null,
                "权重区间的下界（闭区间）"),
            new PCGNodeParameterInfo("Weight Max", PCGParameterType.Float, 1.0f, null,
                "权重区间的上界（闭区间）"),
            new PCGNodeParameterInfo("Invert", PCGParameterType.Bool, false, null,
                "翻转权重：白色表示不要"),
            new PCGNodeParameterInfo("Output Mode", PCGParameterType.Enum, (int)OutputMode.Filter,
                new[] { "Filter", "Write $LayerWeight" }, "过滤点，或保留全部并写 $LayerWeight"),
        };

        /// <summary>按序列化参数创建节点。</summary>
        public PCGTerrainLayerSamplerNode(PCGNodeRegistry.PCGNodeSerializationData data)
        {
            _typeId = Id;
            _params = new PCGNodeParameters(data.Values, data.TypeId);

            MaskTexture = _params.Get(PMaskTexture, string.Empty) ?? string.Empty;

            int mode = _params.Get(PUvMode, (int)UvMode.WorldXZ);
            Mode = (UvMode)Math.Min((int)UvMode.LocalXZ, Math.Max(0, mode));

            UvScale = Math.Max(1e-3f, _params.Get(PUvScale, 1000.0f));
            UvOffset = _params.Get(PUvOffset, 0.0f);
            WeightMin = _params.Get(PWeightMin, 0.0f);
            WeightMax = _params.Get(PWeightMax, 1.0f);
            Invert = _params.Get(PInvert, false);

            int output = _params.Get(POutputMode, (int)OutputMode.Filter);
            Output = (OutputMode)Math.Min((int)OutputMode.Write, Math.Max(0, output));
        }

        /// <inheritdoc />
        public override string TypeId => _typeId;

        /// <inheritdoc />
        public override string DisplayName => "Terrain Layer Sampler";

        /// <summary>只读纹理、纯算术判定，可以并行。</summary>
        public override bool IsThreadSafe => true;

        /// <inheritdoc />
        public override PCGPinDefinition[] InputPins => new[]
        {
            new PCGPinDefinition("In", PCGPinDirection.Input, isRequired: true,
                tooltip: "Points to filter by the mask, or to write the mask weight onto."),
        };

        /// <inheritdoc />
        public override PCGPinDefinition[] OutputPins => new[]
        {
            new PCGPinDefinition("Out", PCGPinDirection.Output,
                tooltip: "Filtered points, or the same points carrying $LayerWeight."),
        };

        /// <inheritdoc />
        public override string DescribeParameters()
        {
            string path = string.IsNullOrEmpty(MaskTexture) ? "(none)" : MaskTexture;

            return $"mask={path} ({Mode}, scale={UvScale:F1}, offset={UvOffset:F2}), " +
                   $"weight=[{WeightMin:F2},{WeightMax:F2}], invert={Invert}, output={Output}";
        }

        /// <inheritdoc />
        public override PCGData OnExecute(PCGExecutionContext context, PCGData[] inputs)
        {
            LastError = null;

            var input = inputs != null && inputs.Length > 0 ? inputs[0] : null;
            if (input == null || input.Count == 0)
                return PCGData.Empty;

            if (string.IsNullOrEmpty(MaskTexture))
            {
                LastError = "Terrain Layer Sampler has no mask texture assigned. The input passes through unchanged.";
                return input.Clone();
            }

            // 同步取、取不到给 null，与纹理采样器一致：一次图运行必须拿到答案才算完，
            // 而纹理没加载上是一个值得报出来的配置错误。
            var texture = Content.Load<Texture>(MaskTexture);
            if (texture == null)
            {
                LastError = $"Terrain Layer Sampler could not load '{MaskTexture}'. " +
                            "The input passes through unchanged.";
                return input.Clone();
            }

            // 引擎在这里失败时返回 true，读起来是反的；这个标志就是全部契约。
            if (!texture.GetPixels(out Color32[] pixels) || pixels == null)
            {
                LastError = $"Terrain Layer Sampler could not read '{MaskTexture}': only uncompressed, " +
                            "single-plane textures have CPU-accessible pixels. The input passes through unchanged.";
                return input.Clone();
            }

            int width = texture.Width;
            int height = texture.Height;

            if (width <= 0 || height <= 0 || pixels.Length < width * height)
            {
                LastError = $"Terrain Layer Sampler read {pixels.Length} pixel(s) for a {width}x{height} " +
                            "texture. The input passes through unchanged.";
                return input.Clone();
            }

            if ((long)width * height > PCGTextureSampling.MaxPixels)
            {
                LastError = $"Terrain Layer Sampler refuses a {width}x{height} texture (cap " +
                            $"{PCGTextureSampling.MaxPixels} pixel(s)). The input passes through unchanged.";
                return input.Clone();
            }

            var grid = PCGTextureSampling.ExtractChannel(pixels, PCGTextureChannel.Luminance);

            // 区间写反了按作者显然想要的那两个端点读，而不是一个点都不留。
            float low = Math.Min(WeightMin, WeightMax);
            float high = Math.Max(WeightMin, WeightMax);

            if (Output == OutputMode.Write)
                return WriteWeights(input, context, grid, width, height);

            var points = input.Points;
            var keep = new List<int>(points.Length);

            for (int i = 0; i < points.Length; i++)
            {
                context.ThrowIfCancelled(i);

                float weight = WeightAt(context, grid, width, height, points[i].Position);

                if (weight >= low && weight <= high)
                    keep.Add(i);
            }

            if (keep.Count == points.Length)
                return input.Clone();

            if (keep.Count == 0)
                return PCGData.Empty;

            return PCGData.Gather(input, keep.ToArray(), keep.Count);
        }

        /// <summary>写权重模式：保留全部点，只多一列 <c>$LayerWeight</c>。</summary>
        private PCGData WriteWeights(
            PCGData input, PCGExecutionContext context, float[] grid, int width, int height)
        {
            var result = input.Clone();
            var attributes = EnsureAttributes(result);

            if (!attributes.Contains(PCGAttributeSet.LayerWeightName))
                attributes.DeclareAttributeUnsafe(PCGAttributeSet.LayerWeightName, PCGAttributeType.Float);

            var column = attributes.GetWritableFloatArray(PCGAttributeSet.LayerWeightName);
            var points = result.Points;

            for (int i = 0; i < points.Length; i++)
            {
                context.ThrowIfCancelled(i);
                column[i] = WeightAt(context, grid, width, height, points[i].Position);
            }

            return result;
        }

        /// <summary>把一个世界位置映射到遮罩上并采样，返回翻转后的权重。</summary>
        private float WeightAt(
            PCGExecutionContext context, float[] grid, int width, int height, in Vector3 position)
        {
            var local = position;

            if (Mode == UvMode.LocalXZ)
            {
                var bounds = context.GenerationBounds;
                local = new Vector3(position.X - bounds.Minimum.X, 0.0f, position.Z - bounds.Minimum.Z);
            }

            var uv = PCGTextureSampling.UvFromWorld(local, UvScale);
            float value = PCGTextureSampling.Sample(
                grid, width, height, uv.X + UvOffset, uv.Y + UvOffset,
                PCGTextureAddress.Clamp, PCGTextureFilter.Bilinear);

            return Invert ? 1.0f - value : value;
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
