// PCG 插件 - 场景文档（开发期与发布后 GM 共用的一份描述）
// 属于 FlaxEngine PCG 插件。见 docs/PCG_DUAL_MODE_AUDIT_2026-12-02.md §3。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlaxEngine;
using PCG.Graph;

namespace PCG.Runtime
{
    /// <summary>一条暴露参数覆盖，带自己的类型标记。</summary>
    /// <remarks>
    /// 不复用 <see cref="PCGParameterValue"/> 直接序列化：那个结构体有五个并排的载荷字段，
    /// 序列化出来是"哪个有值算哪个"，读的人（和写的人）都得靠猜。
    /// 文档是要被运营手改、被服务端审计的，所以类型必须写在明面上。
    /// </remarks>
    public sealed class PCGSceneParam
    {
        /// <summary>图里暴露出来的参数名。</summary>
        public string Name = string.Empty;

        /// <summary>取值种类：<c>Float</c> / <c>Int</c> / <c>Bool</c> / <c>Vector</c>。</summary>
        public string Kind = "Float";

        /// <summary>数值载荷（Float / Int / Bool 使用；Bool 非零为真）。</summary>
        public float Number;

        /// <summary>向量载荷（Kind = Vector 时使用）。</summary>
        public Vector3 Vector;

        /// <summary>
        /// 文本载荷（Kind = Text / Polygon / Spline 时使用）。
        /// <para>Polygon/Spline 的格式是 <c>"x z; x z; …"</c>（与 <c>PCGPolygon</c> 同一口径），
        /// 由节点侧解析；场景文档只负责把它原样送到暴露参数上。</para>
        /// </summary>
        public string Text = string.Empty;

        /// <summary>把种类与载荷折成 <see cref="PCGParameterValue"/>。</summary>
        public bool TryToValue(out PCGParameterValue value, out string error)
        {
            value = default;
            error = null;

            switch ((Kind ?? string.Empty).Trim().ToLowerInvariant())
            {
            case "float":
                value = PCGParameterValue.FromFloat(Number);
                return true;
            case "int":
                value = PCGParameterValue.FromInt((int)Math.Round(Number));
                return true;
            case "bool":
                value = PCGParameterValue.FromBool(Number != 0.0f);
                return true;
            case "vector":
                value = PCGParameterValue.FromVector(Vector);
                return true;
            case "text":
            case "string":
            case "polygon":
            case "spline":
                value = PCGParameterValue.FromString(Text ?? string.Empty);
                return true;
            default:
                error = $"参数覆盖 '{Name}' 的种类 '{Kind}' 不在支持列表里" +
                        "（Float/Int/Bool/Vector/Text/Polygon/Spline）。";
                return false;
            }
        }
    }

    /// <summary>分区设置；<see cref="Enabled"/> 为假时其余字段一律忽略。</summary>
    public sealed class PCGScenePartition
    {
        /// <summary>是否逐格生成。</summary>
        public bool Enabled;

        /// <summary>格子边长（世界单位）。</summary>
        public float CellSize = 500.0f;

        /// <summary>每格外扩多少；-1 = 按图的自剪枝间距推。</summary>
        public float Padding = -1.0f;

        /// <summary>宿主声明的世界版本号：调大它强制每格重算。</summary>
        public int WorldVersion = 1;

        /// <summary>是否级联生成（粗层只判定）。</summary>
        public bool Hierarchical;

        /// <summary>最粗一层边长；-1 = 分区格子尺寸的四倍。</summary>
        public float CoarseSize = -1.0f;

        /// <summary>级联层数（含真正生成的那层）。</summary>
        public int Levels = 2;

        /// <summary>判定格至少产出几个点，下一层才值得生成。</summary>
        public int MinCoarsePoints = 1;
    }

    /// <summary>流式窗口设置；<see cref="Enabled"/> 为假时其余字段一律忽略。</summary>
    public sealed class PCGSceneStreaming
    {
        /// <summary>是否只生成窗口内的格子（需要分区）。</summary>
        public bool Enabled;

        /// <summary>窗口中心（世界坐标，只读 X/Z）。</summary>
        public Vector3 Center;

        /// <summary>半径内的格子会被生成。</summary>
        public float Radius = 1000.0f;

        /// <summary>超出多远收走；-1 = 半径另加两格。</summary>
        public float KeepRadius = -1.0f;

        /// <summary>世界分块边长；大于零时窗口按块对齐。</summary>
        public float ChunkSize;

        /// <summary>可见集合之外多留几圈块。</summary>
        public int Border;

        /// <summary>一次请求生成几格；0 = 整个窗口一次做完。</summary>
        public int CellsPerRequest;

        /// <summary>一次请求覆盖几个视角；0 = 不设上限。</summary>
        public int MaxViewers = PCG.Execution.PCGStreamViewers.DefaultMaxViewers;
    }

    /// <summary>一条额外生成层：一图一格。</summary>
    public sealed class PCGSceneLayer
    {
        /// <summary>层名，只用于日志与诊断。</summary>
        public string Name = "layer";

        /// <summary>这一层用的图名（先查文档图谱，再回落同名文件）。</summary>
        public string Graph = string.Empty;

        /// <summary>相对文档种子的偏移。</summary>
        public int SeedOffset;

        /// <summary>这一层的格子边长。</summary>
        public float CellSize = 500.0f;

        /// <summary>这一层的 padding；-1 = 按图推。</summary>
        public float Padding = -1.0f;
    }

    /// <summary>随文档一起走的图：名字 → 图 JSON 全文。</summary>
    /// <remarks>
    /// 发布后的客户端没有工程目录，而 GM 要更新的恰恰可能是图本身。把图放进文档，
    /// 一次推送就是自足的：不依赖目标机器上恰好存在某个 .json 文件。
    /// 名字相同则覆盖同名文件——这是**推送优先**，不是"有就用"。
    /// </remarks>
    public sealed class PCGSceneGraph
    {
        /// <summary>图名（<see cref="PCGSceneArea.Graph"/> 引用的就是它）。</summary>
        public string Name = string.Empty;

        /// <summary>图 JSON 全文，格式与 Content/PCG/Graphs 里的 .json 完全一致。</summary>
        public string Json = string.Empty;
    }

    /// <summary>文档里的一个生成区域，落地时对应一个 <see cref="PCGVolume"/>。</summary>
    public sealed class PCGSceneArea
    {
        /// <summary>稳定 id：同一块内容跨修订必须用同一个 id，改动只改字段。</summary>
        public string Id = string.Empty;

        /// <summary>关掉等于从这个文档里删掉（产出会被清走）。</summary>
        public bool Enabled = true;

        /// <summary>图名，先查文档图谱、再回落 Content/PCG/Graphs 里的同名文件。</summary>
        public string Graph = string.Empty;

        /// <summary>区域原点（父坐标系，即场景世界）。</summary>
        public Vector3 Position;

        /// <summary>旋转，**欧拉角（度）**——设计者按度数想事情。</summary>
        public Vector3 Rotation;

        /// <summary>缩放。</summary>
        public Vector3 Scale = Vector3.One;

        /// <summary>体积下界，局部空间。</summary>
        public Vector3 VolumeMin = new Vector3(-500.0f);

        /// <summary>体积上界，局部空间。</summary>
        public Vector3 VolumeMax = new Vector3(500.0f);

        /// <summary>图级随机种子。</summary>
        public int Seed;

        /// <summary>产出方式：<c>Bake</c> / <c>Runtime</c> / <c>Preview</c>。</summary>
        public string Mode = "Runtime";

        /// <summary>分区设置。</summary>
        public PCGScenePartition Partition = new PCGScenePartition();

        /// <summary>流式设置。</summary>
        public PCGSceneStreaming Streaming = new PCGSceneStreaming();

        /// <summary>额外生成层（为空表示只用 <see cref="Graph"/> 这一张）。</summary>
        public PCGSceneLayer[] Layers = Array.Empty<PCGSceneLayer>();

        /// <summary>暴露参数覆盖。</summary>
        public PCGSceneParam[] Parameters = Array.Empty<PCGSceneParam>();

        /// <summary>把 <see cref="Mode"/> 换成引擎枚举。</summary>
        public bool TryGetMode(out PCGGenerationMode mode, out string error)
        {
            error = null;
            mode = PCGGenerationMode.Runtime;

            switch ((Mode ?? string.Empty).Trim().ToLowerInvariant())
            {
            case "":
            case "runtime":
                mode = PCGGenerationMode.Runtime;
                return true;
            case "bake":
                mode = PCGGenerationMode.Bake;
                return true;
            case "preview":
                mode = PCGGenerationMode.Preview;
                return true;
            default:
                error = $"区域 '{Id}' 的 Mode '{Mode}' 不是 Bake/Runtime/Preview 之一。";
                return false;
            }
        }

        /// <summary>
        /// 只描述"生成出来的东西长什么样"的那部分内容，折成一行规范文本。
        /// </summary>
        /// <remarks>
        /// 用它做修订之间的比较，而不是逐字段写 if：字段一多，漏掉一个的表现是
        /// "GM 改了它，场景没变"——最难查的一类。新增字段时**必须**在这里挂上一行，
        /// 否则那次改动会被当成 no-op 静默吞掉（离屏断言会盯住这一点）。
        /// </remarks>
        public string ContentSignature()
        {
            var text = new StringBuilder(256);

            text.Append("graph=").Append(Graph ?? string.Empty).Append(';');
            text.Append("pos=").Append(V(Keep(Position))).Append(';');
            text.Append("rot=").Append(V(Keep(Rotation))).Append(';');
            text.Append("scale=").Append(V(Keep(Scale))).Append(';');
            text.Append("min=").Append(V(Keep(VolumeMin))).Append(';');
            text.Append("max=").Append(V(Keep(VolumeMax))).Append(';');
            text.Append("seed=").Append(Seed.ToString(CultureInfo.InvariantCulture)).Append(';');
            text.Append("mode=").Append((Mode ?? string.Empty).Trim().ToLowerInvariant()).Append(';');

            var partition = Partition ?? new PCGScenePartition();
            text.Append("part=").Append(partition.Enabled ? 1 : 0)
                .Append(',').Append(F(partition.CellSize))
                .Append(',').Append(F(partition.Padding))
                .Append(',').Append(partition.WorldVersion.ToString(CultureInfo.InvariantCulture))
                .Append(',').Append(partition.Hierarchical ? 1 : 0)
                .Append(',').Append(F(partition.CoarseSize))
                .Append(',').Append(partition.Levels.ToString(CultureInfo.InvariantCulture))
                .Append(',').Append(partition.MinCoarsePoints.ToString(CultureInfo.InvariantCulture))
                .Append(';');

            var streaming = Streaming ?? new PCGSceneStreaming();
            text.Append("stream=").Append(streaming.Enabled ? 1 : 0)
                .Append(',').Append(V(Keep(streaming.Center)))
                .Append(',').Append(F(streaming.Radius))
                .Append(',').Append(F(streaming.KeepRadius))
                .Append(',').Append(F(streaming.ChunkSize))
                .Append(',').Append(streaming.Border.ToString(CultureInfo.InvariantCulture))
                .Append(',').Append(streaming.CellsPerRequest.ToString(CultureInfo.InvariantCulture))
                .Append(',').Append(streaming.MaxViewers.ToString(CultureInfo.InvariantCulture))
                .Append(';');

            // 参数与层都按名字排序：设计者调换数组顺序不该被当成一次内容变更
            // （那会让整块区域重算，而"我只是把两行挪了个位置"是最常见的无意义改动）。
            var parameters = Parameters ?? Array.Empty<PCGSceneParam>();
            var names = new string[parameters.Length];

            for (int i = 0; i < parameters.Length; i++)
                names[i] = parameters[i]?.Name ?? string.Empty;

            Array.Sort(names, StringComparer.Ordinal);

            for (int i = 0; i < names.Length; i++)
            {
                var parameter = FindParameter(names[i]);
                if (parameter == null)
                    continue;

                text.Append("p:").Append(names[i]).Append('=')
                    .Append((parameter.Kind ?? string.Empty).Trim().ToLowerInvariant())
                    .Append('/').Append(F(parameter.Number))
                    .Append('/').Append(V(Keep(parameter.Vector)))
                    .Append(';');
            }

            var layers = Layers ?? Array.Empty<PCGSceneLayer>();
            for (int i = 0; i < layers.Length; i++)
            {
                var layer = layers[i];
                if (layer == null)
                    continue;

                text.Append("l:").Append(i).Append('=')
                    .Append(layer.Name ?? string.Empty).Append('/')
                    .Append(layer.Graph ?? string.Empty).Append('/')
                    .Append(layer.SeedOffset.ToString(CultureInfo.InvariantCulture)).Append('/')
                    .Append(F(layer.CellSize)).Append('/')
                    .Append(F(layer.Padding)).Append(';');
            }

            return text.ToString();
        }

        /// <summary>按名字找一条参数覆盖；重名时后者胜出（与体积的既有口径一致）。</summary>
        public PCGSceneParam FindParameter(string name)
        {
            var parameters = Parameters;
            if (parameters == null)
                return null;

            PCGSceneParam found = null;

            for (int i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                if (parameter != null && string.Equals(parameter.Name, name, StringComparison.Ordinal))
                    found = parameter;
            }

            return found;
        }

        private static Vector3 Keep(Vector3 value) => value;

        private static string V(Vector3 value) =>
            F(value.X) + "|" + F(value.Y) + "|" + F(value.Z);

        private static string F(float value) => value.ToString("R", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 一份场景文档：它描述"这片世界里应当有哪几块 PCG 内容"，而不是"上一次生成留下了哪些 Actor"。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么要有这一层。</b>开发期是一个体积一个体积手摆，发布后 GM 要改一片林子就只能改代码重发版。
    /// 两者之间差的不是"生成能力"（生成早就能跑），而是一份**可传输、可比较、可审计**的描述：
    /// 有了它，开发期读工程里的文件、发布后读 GM 推来的字节，走的是同一条落地路径——
    /// 于是"编辑器里看到的样子"和"线上将会变成的样子"不会分裂成两套规则。
    /// </para>
    /// <para>
    /// <b>修订号是文档的一部分。</b><see cref="Revision"/> 由签发方单调递增，接收方拒绝
    /// 陈旧与重复修订（见 <see cref="PCGSceneRevisionGate"/>）。没有这一条，网络重排或重推
    /// 会把世界改回上一版，而现场表现只是"GM 说改了、有人看不到"。
    /// </para>
    /// <para>
    /// <b>校验和防的是传输损坏，不是篡改。</b>它是无密钥的 SHA-256，任何人改一个字节都能重算；
    /// 防篡改必须靠服务端签名（与 <c>ScriptGrantTokenSigner</c> 同一套思路）。
    /// 文档里写这一句，是因为把校验和当成签名是这类设计最容易被误读的地方。
    /// </para>
    /// </remarks>
    public sealed class PCGSceneDoc
    {
        /// <summary>本构建能读的最高格式版本。</summary>
        public const int CurrentFormat = 1;

        /// <summary>一份文档最多几个区域（既是带宽上限，也是"一次推送别把客户端冻住"的预算）。</summary>
        public const int MaxAreas = 256;

        /// <summary>一份文档最多带几张图。</summary>
        public const int MaxGraphs = 64;

        /// <summary>一份文档的最大字节数（推送侧应当在发包前就拒绝，而不是让对方解析到 OOM）。</summary>
        public const int MaxBytes = 8 * 1024 * 1024;

        /// <summary>格式版本；读侧的兼容判据。</summary>
        public int Format = CurrentFormat;

        /// <summary>文档名，只用于日志与审计（也进体积名，便于现场认领）。</summary>
        public string Name = "PCG Scene";

        /// <summary>修订号，签发方单调递增。</summary>
        public int Revision = 1;

        /// <summary>签发时刻（UTC ticks），只用于审计。</summary>
        public long IssuedAtUtcTicks;

        /// <summary>签发者（角色 id 或运营账号），只用于审计。</summary>
        public string Operator = string.Empty;

        /// <summary>这次改动的说明，进审计。</summary>
        public string Note = string.Empty;

        /// <summary>内容校验和（十六进制）。空表示签发方没算，接收方按"未校验"处理。</summary>
        public string Checksum = string.Empty;

        /// <summary>随文档一起走的图。</summary>
        public PCGSceneGraph[] Graphs = Array.Empty<PCGSceneGraph>();

        /// <summary>区域清单。空数组合法（= 清空这份文档名下的全部产出）。</summary>
        public PCGSceneArea[] Areas = Array.Empty<PCGSceneArea>();

        /// <summary>按名字找一张随文档走的图。</summary>
        public PCGSceneGraph FindGraph(string name)
        {
            var graphs = Graphs;
            if (graphs == null || string.IsNullOrEmpty(name))
                return null;

            for (int i = 0; i < graphs.Length; i++)
            {
                var graph = graphs[i];
                if (graph != null && string.Equals(graph.Name, name, StringComparison.Ordinal))
                    return graph;
            }

            return null;
        }

        /// <summary>按 id 找区域。</summary>
        public PCGSceneArea FindArea(string id)
        {
            var areas = Areas;
            if (areas == null || string.IsNullOrEmpty(id))
                return null;

            for (int i = 0; i < areas.Length; i++)
            {
                var area = areas[i];
                if (area != null && string.Equals(area.Id, id, StringComparison.Ordinal))
                    return area;
            }

            return null;
        }

        /// <summary>算一遍内容校验和并写回 <see cref="Checksum"/>。</summary>
        public string Seal()
        {
            Checksum = ComputeChecksum();
            return Checksum;
        }

        /// <summary>按当前内容算校验和（不改字段）。</summary>
        public string ComputeChecksum()
        {
            // 对"去掉 Checksum 字段"的同一份模型做规范序列化：两端都从**解析后的模型**
            // 算，于是格式空白、字段顺序、注释都不影响结果，只有真正的值影响。
            var copy = new PCGSceneDoc
            {
                Format = Format,
                Name = Name,
                Revision = Revision,
                IssuedAtUtcTicks = IssuedAtUtcTicks,
                Operator = Operator,
                Note = Note,
                Checksum = string.Empty,
                Graphs = Graphs,
                Areas = Areas,
            };

            byte[] bytes = Encoding.UTF8.GetBytes(PCGSceneDocJson.ToJson(copy));
            byte[] hash = SHA256.HashData(bytes);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        /// <summary>校验和是否与内容一致；<see cref="Checksum"/> 为空时返回 true 并给出"未校验"。</summary>
        public bool VerifyChecksum(out string error)
        {
            error = null;

            if (string.IsNullOrEmpty(Checksum))
            {
                error = "未带校验和，按未校验处理。";
                return true;
            }

            string actual = ComputeChecksum();
            if (string.Equals(actual, Checksum.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;

            error = $"校验和不符：文档写着 {Checksum}，按内容算出 {actual}。";
            return false;
        }

        /// <summary>
        /// 结构校验。返回空列表表示可以落地。
        /// </summary>
        /// <remarks>
        /// 这里只做**不需要磁盘、不需要引擎**的那部分判断：字段在不在、数目是否离谱、
        /// 数字是否有限、id 是否唯一。图能不能编译、文件在不在，属于落地阶段的事——
        /// 把它们混进来会让"文档写错了"和"这台机器缺文件"报成同一种错。
        /// </remarks>
        public List<string> Validate()
        {
            var errors = new List<string>();

            if (Format <= 0)
                errors.Add("文档没有格式版本（Format），不是这份编解码写出来的。");

            if (Format > CurrentFormat)
            {
                errors.Add($"文档格式是 v{Format}，本构建只读到 v{CurrentFormat}；先升级再打开。");
                return errors; // 高版本的结构不可知，再往下校验只会报一堆假错。
            }

            if (Revision < 1)
                errors.Add($"修订号 {Revision} 非法：必须从 1 起单调递增。");

            var graphs = Graphs ?? Array.Empty<PCGSceneGraph>();
            if (graphs.Length > MaxGraphs)
                errors.Add($"随文档的图有 {graphs.Length} 张，超过上限 {MaxGraphs}。");

            var graphNames = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < graphs.Length; i++)
            {
                var graph = graphs[i];
                if (graph == null)
                {
                    errors.Add($"第 {i} 张图是空的。");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(graph.Name))
                {
                    errors.Add($"第 {i} 张图没有名字。");
                    continue;
                }

                if (!graphNames.Add(graph.Name))
                    errors.Add($"图名 '{graph.Name}' 重复。");

                if (string.IsNullOrWhiteSpace(graph.Json))
                {
                    errors.Add($"图 '{graph.Name}' 的 Json 是空的。");
                }
                else if (!PCGGraphJson.TryParse(graph.Json, out _, out string graphError))
                {
                    errors.Add($"图 '{graph.Name}' 解析失败：{graphError}");
                }
            }

            var areas = Areas;
            if (areas == null)
            {
                errors.Add("缺少 Areas 数组。要清空这份文档名下的产出，请显式写空数组。");
                return errors;
            }

            if (areas.Length > MaxAreas)
                errors.Add($"区域有 {areas.Length} 个，超过上限 {MaxAreas}。");

            var ids = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < areas.Length; i++)
            {
                var area = areas[i];
                if (area == null)
                {
                    errors.Add($"第 {i} 个区域是空的。");
                    continue;
                }

                ValidateArea(area, i, ids, errors);
            }

            return errors;
        }

        private static void ValidateArea(PCGSceneArea area, int index, HashSet<string> ids, List<string> errors)
        {
            if (string.IsNullOrWhiteSpace(area.Id))
            {
                errors.Add($"第 {index} 个区域没有 id。");
            }
            else
            {
                if (!IsValidId(area.Id))
                    errors.Add($"区域 id '{area.Id}' 含有非法字符；只允许字母、数字、下划线与短横线，长度 1~48。");

                if (!ids.Add(area.Id))
                    errors.Add($"区域 id '{area.Id}' 重复；同一份文档里 id 必须唯一（它是跨修订的身份）。");
            }

            string where = string.IsNullOrWhiteSpace(area.Id) ? $"第 {index} 个区域" : $"区域 '{area.Id}'";

            if (string.IsNullOrWhiteSpace(area.Graph))
                errors.Add($"{where} 没有写 Graph。");

            if (!area.TryGetMode(out _, out string modeError))
                errors.Add(modeError);

            if (!IsFinite(area.Position) || !IsFinite(area.Rotation) || !IsFinite(area.Scale))
                errors.Add($"{where} 的 Position/Rotation/Scale 里有非有限数（NaN 或无穷）。");

            if (!IsFinite(area.VolumeMin) || !IsFinite(area.VolumeMax))
                errors.Add($"{where} 的体积上下界里有非有限数。");

            if (area.VolumeMax.X <= area.VolumeMin.X ||
                area.VolumeMax.Y <= area.VolumeMin.Y ||
                area.VolumeMax.Z <= area.VolumeMin.Z)
            {
                errors.Add($"{where} 的体积上界必须每一轴都大于下界。");
            }

            if (area.Scale.X == 0.0f || area.Scale.Y == 0.0f || area.Scale.Z == 0.0f)
                errors.Add($"{where} 的 Scale 不能有 0（那会把体积压成一个面，生成出来的东西全是退化包围盒）。");

            var partition = area.Partition;
            if (partition != null)
            {
                if (!float.IsFinite(partition.CellSize) || !float.IsFinite(partition.Padding) ||
                    !float.IsFinite(partition.CoarseSize))
                {
                    errors.Add($"{where} 的分区参数里有非有限数。");
                }

                if (partition.Enabled && partition.CellSize <= 0.0f)
                    errors.Add($"{where} 开了分区但 CellSize = {partition.CellSize}；必须大于 0。");

                if (partition.Levels < 1)
                    errors.Add($"{where} 的级联层数 {partition.Levels} 必须至少 1。");

                if (partition.Hierarchical && partition.Levels < 2)
                    errors.Add($"{where} 开了级联但层数只有 {partition.Levels}；级联至少要 2 层才有意义。");
            }

            var streaming = area.Streaming;
            if (streaming != null)
            {
                if (!float.IsFinite(streaming.Radius) || !float.IsFinite(streaming.KeepRadius) ||
                    !float.IsFinite(streaming.ChunkSize) || !IsFinite(streaming.Center))
                {
                    errors.Add($"{where} 的流式参数里有非有限数。");
                }

                if (streaming.Enabled && streaming.Radius <= 0.0f)
                    errors.Add($"{where} 开了流式但 Radius = {streaming.Radius}；必须大于 0。");

                if (streaming.Enabled && !(area.Partition?.Enabled ?? false))
                    errors.Add($"{where} 开了流式但没开分区；流式是按格切的，没有格子就无从切窗口。");

                if (streaming.KeepRadius >= 0.0f && streaming.KeepRadius <= streaming.Radius)
                    errors.Add($"{where} 的 KeepRadius ({streaming.KeepRadius}) 必须大于 Radius ({streaming.Radius})，否则没有滞回。");

                if (streaming.CellsPerRequest < 0 || streaming.MaxViewers < 0 || streaming.Border < 0)
                    errors.Add($"{where} 的流式计数里有负数。");
            }

            var parameters = area.Parameters;
            if (parameters != null)
            {
                for (int i = 0; i < parameters.Length; i++)
                {
                    var parameter = parameters[i];
                    if (parameter == null)
                    {
                        errors.Add($"{where} 第 {i} 条参数覆盖是空的。");
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(parameter.Name))
                        errors.Add($"{where} 第 {i} 条参数覆盖没有名字。");

                    if (!float.IsFinite(parameter.Number) || !IsFinite(parameter.Vector))
                        errors.Add($"{where} 参数 '{parameter.Name}' 的值里有非有限数。");

                    if (!parameter.TryToValue(out _, out string parameterError))
                        errors.Add($"{where} {parameterError}");
                }
            }

            var layers = area.Layers;
            if (layers != null)
            {
                for (int i = 0; i < layers.Length; i++)
                {
                    var layer = layers[i];
                    if (layer == null)
                    {
                        errors.Add($"{where} 第 {i} 层是空的。");
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(layer.Graph))
                        errors.Add($"{where} 第 {i} 层没有写 Graph。");

                    if (!float.IsFinite(layer.CellSize) || layer.CellSize <= 0.0f)
                        errors.Add($"{where} 第 {i} 层的 CellSize 必须大于 0。");
                }
            }
        }

        /// <summary>id 是否可用：它同时进 Actor 名与日志，所以收紧到这几类字符。</summary>
        public static bool IsValidId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 48)
                return false;

            for (int i = 0; i < id.Length; i++)
            {
                char c = id[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                          (c >= '0' && c <= '9') || c == '_' || c == '-';

                if (!ok)
                    return false;
            }

            return true;
        }

        private static bool IsFinite(Vector3 value) =>
            float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    /// <summary>把 <see cref="Vector3"/> 写成 <c>[x, y, z]</c>。</summary>
    /// <remarks>
    /// <para>
    /// 必须显式给它一个转换器。Flax 的 <see cref="Vector3"/> 不只有三个字段，还有
    /// <c>Normalized</c>、<c>IsNormalized</c> 之类的公开属性——直接交给 System.Text.Json，
    /// 它会顺着 <c>Normalized.Normalized.Normalized…</c> 一路写下去，直到深度上限抛
    /// "possible object cycle"。这不是理论风险：第一次跑离屏断言就是在这里炸的。
    /// </para>
    /// <para>
    /// 写成数组而不是 <c>{"X":…,"Y":…,"Z":…}</c>：文档要被人手改，三个数一行读起来就是坐标。
    /// 读侧两种都认（老文档与手写文件常见对象形状），写侧只写数组——一个方向一个形状。
    /// </para>
    /// </remarks>
    internal sealed class Vector3JsonConverter : JsonConverter<Vector3>
    {
        /// <inheritdoc />
        public override Vector3 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.StartArray)
            {
                var values = new float[3];

                for (int i = 0; i < 3 && reader.Read(); i++)
                    values[i] = reader.TokenType == JsonTokenType.Number ? reader.GetSingle() : 0.0f;

                while (reader.TokenType != JsonTokenType.EndArray && reader.Read())
                {
                    // 多出来的分量直接跳过：手写的四元数数组不该让整份文档解析失败。
                }

                return new Vector3(values[0], values[1], values[2]);
            }

            if (reader.TokenType == JsonTokenType.StartObject)
            {
                float x = 0.0f, y = 0.0f, z = 0.0f;

                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    if (reader.TokenType != JsonTokenType.PropertyName)
                        continue;

                    string name = reader.GetString();
                    reader.Read();
                    float value = reader.TokenType == JsonTokenType.Number ? reader.GetSingle() : 0.0f;

                    if (string.Equals(name, "X", StringComparison.OrdinalIgnoreCase))
                        x = value;
                    else if (string.Equals(name, "Y", StringComparison.OrdinalIgnoreCase))
                        y = value;
                    else if (string.Equals(name, "Z", StringComparison.OrdinalIgnoreCase))
                        z = value;
                }

                return new Vector3(x, y, z);
            }

            throw new JsonException("向量必须写成 [x, y, z] 或 {\"X\":..,\"Y\":..,\"Z\":..}。");
        }

        /// <inheritdoc />
        public override void Write(Utf8JsonWriter writer, Vector3 value, JsonSerializerOptions options)
        {
            string text = "[" +
                          value.X.ToString("R", CultureInfo.InvariantCulture) + ", " +
                          value.Y.ToString("R", CultureInfo.InvariantCulture) + ", " +
                          value.Z.ToString("R", CultureInfo.InvariantCulture) + "]";

            writer.WriteRawValue(text);
        }
    }

    /// <summary>场景文档的 JSON 编解码。</summary>
    /// <remarks>
    /// 与 <see cref="PCGGraphJson"/> 同一套取舍：字段型模型 + 显式格式版本 + 读侧拒绝更高版本。
    /// 单独一个类而不是塞进 <see cref="PCGSceneDoc"/>，是为了让"文档内容"不变地成为一个纯数据对象。
    /// </remarks>
    public static class PCGSceneDocJson
    {
        private static readonly JsonSerializerOptions WriteOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            IncludeFields = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            Converters = { new Vector3JsonConverter() },
        };

        private static readonly JsonSerializerOptions ReadOptions = new JsonSerializerOptions
        {
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            IncludeFields = true,
            PropertyNameCaseInsensitive = true,
            Converters = { new Vector3JsonConverter() },
        };

        /// <summary>序列化成可进版本控制、也可直接推给客户端的 JSON。</summary>
        public static string ToJson(PCGSceneDoc doc)
        {
            if (doc == null)
                throw new ArgumentNullException(nameof(doc));

            return JsonSerializer.Serialize(doc, WriteOptions);
        }

        /// <summary>解析一份文档并做结构校验。</summary>
        public static bool TryParse(string json, out PCGSceneDoc doc, out string error)
        {
            doc = null;
            error = null;

            if (string.IsNullOrWhiteSpace(json))
            {
                error = "场景文档是空的。";
                return false;
            }

            if (json.Length > PCGSceneDoc.MaxBytes)
            {
                error = $"场景文档有 {json.Length} 字节，超过上限 {PCGSceneDoc.MaxBytes}。";
                return false;
            }

            PCGSceneDoc parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<PCGSceneDoc>(json, ReadOptions);
            }
            catch (Exception ex)
            {
                error = $"场景文档不是合法 JSON：{ex.Message}";
                return false;
            }

            if (parsed == null)
            {
                error = "场景文档解析成了空对象。";
                return false;
            }

            var errors = parsed.Validate();
            if (errors.Count > 0)
            {
                var text = new StringBuilder();
                text.Append("场景文档有 ").Append(errors.Count).Append(" 处问题：");

                for (int i = 0; i < errors.Count; i++)
                    text.Append("\n  - ").Append(errors[i]);

                error = text.ToString();
                return false;
            }

            doc = parsed;
            return true;
        }
    }
}
