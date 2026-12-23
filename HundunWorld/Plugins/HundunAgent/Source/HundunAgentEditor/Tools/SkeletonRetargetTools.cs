using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FlaxEngine;
using HundunAgent.Core;

namespace HundunAgent.Tools
{
    /// <summary>
    /// 把「目标骨架节点名 → 来源骨架节点名」映射写进目标 SkinnedModel 的引擎原生通道
    /// SkinnedModel.SkeletonRetargets 并落盘。
    /// <para>
    /// 与 <see cref="MetaHumanTools"/> 的 metahuman_bind 走的是同一个引擎字段（NodesMapping 方向也一致：
    /// key=目标节点名，value=来源骨架节点名），区别是映射不由 MetaHuman 模板算，而是外部给出——
    /// 典型来源是 <c>python Tools/humanoid_skeleton.py bind --target … --out …</c> 产出的映射 JSON
    /// （通用人形骨架 → 目标人形角色模型）。source 只用来取资产 ID 填进 SourceAsset / SkeletonAsset。
    /// </para>
    /// <para>
    /// 回执里的计数（retargetCountAfter / entryMappingCountAfter）都是从资产与条目上读回来的实际值，
    /// 不是请求里想要的值；默认 apply=false 只校验不写，不污染资产。
    /// </para>
    /// </summary>
    public static class SkeletonRetargetTools
    {
        public static void Register()
        {
            ToolRegistry.Register(new AgentToolDescriptor
            {
                Name = "skeleton_bind",
                Description = "把「目标骨架节点名 → 来源骨架节点名」映射写入目标 SkinnedModel 的 SkinnedModel.SkeletonRetargets 并落盘。" +
                              "映射可由 mapping 对象或 mappingFile（Tools/humanoid_skeleton.py bind 产出的 JSON，取 nodesMapping 字段）提供；" +
                              "source 用来取资产 ID 填 SourceAsset/SkeletonAsset（SkeletonRetargets 按来源资产覆盖同名条目，保留其它条目）。" +
                              "默认 apply=false 只做校验不写资产；apply=true 才写回并 Save。回执计数从资产/条目读回。",
                InputSchemaJson = "{\"type\":\"object\",\"properties\":{" +
                                  "\"target\":{\"type\":\"string\",\"description\":\"目标 SkinnedModel 路径或 Guid（映射写入它的 SkeletonRetargets）\"}," +
                                  "\"source\":{\"type\":\"string\",\"description\":\"来源骨架的 SkinnedModel 路径或 Guid（通用人形骨架来源，如 Content/Models/Characters/bodyShapeDof4_CombinedSkelMesh.flax）\"}," +
                                  "\"mapping\":{\"type\":\"object\",\"description\":\"直接给出 {目标节点名: 来源骨架节点名}\"}," +
                                  "\"mappingFile\":{\"type\":\"string\",\"description\":\"bind 产出的映射 JSON 路径（工程相对或绝对），读其 nodesMapping 字段；与 mapping 二选一，mapping 优先\"}," +
                                  "\"apply\":{\"type\":\"boolean\",\"description\":\"true 才写回资产并 Save，默认 false\"}}," +
                                  "\"required\":[\"target\",\"source\"]}",
                Dangerous = true,
                Execute = BindAsync
            });
        }

        private static Task<object> BindAsync(JsonElement args)
        {
            string targetArg = EditorUtils.GetString(args, "target", null);
            string sourceArg = EditorUtils.GetString(args, "source", null);
            if (string.IsNullOrWhiteSpace(targetArg))
                throw new ArgumentException("缺少 target 参数（目标 SkinnedModel 路径或 Guid）");
            if (string.IsNullOrWhiteSpace(sourceArg))
                throw new ArgumentException("缺少 source 参数（来源骨架 SkinnedModel 路径或 Guid）");
            string mappingFile = EditorUtils.GetString(args, "mappingFile", null);
            bool apply = EditorUtils.GetBool(args, "apply", false);

            // 1) 取映射：mapping 对象优先，否则读 mappingFile 的 nodesMapping 字段。
            var mapping = new Dictionary<string, string>(StringComparer.Ordinal);
            if (args.TryGetProperty("mapping", out var mappingEl) && mappingEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in mappingEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                        mapping[prop.Name] = prop.Value.GetString();
                }
            }
            else if (!string.IsNullOrWhiteSpace(mappingFile))
            {
                string full = mappingFile;
                if (!Path.IsPathRooted(full))
                    full = Path.Combine(Globals.ProjectFolder, full.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full))
                    throw new FileNotFoundException("映射文件不存在: " + full);
                using var doc = JsonDocument.Parse(File.ReadAllText(full));
                if (!doc.RootElement.TryGetProperty("nodesMapping", out var nodesMappingEl) ||
                    nodesMappingEl.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException("映射文件缺少 nodesMapping 对象: " + full);
                foreach (var prop in nodesMappingEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                        mapping[prop.Name] = prop.Value.GetString();
                }
            }
            else
            {
                throw new ArgumentException("缺少映射：请给 mapping 对象或 mappingFile（bind 产出的 JSON）");
            }
            if (mapping.Count == 0)
                throw new InvalidOperationException("映射为空（mapping 里没有字符串项）");

            return MainThread.InvokeAsync<object>(() =>
            {
                if (!Guid.TryParse(targetArg, out _))
                    targetArg = EditorUtils.ResolveAssetPath(targetArg);
                if (!Guid.TryParse(sourceArg, out _))
                    sourceArg = EditorUtils.ResolveAssetPath(sourceArg);

                var target = EditorUtils.LoadAsset(targetArg, 30000) as SkinnedModel;
                if (target == null)
                    throw new ArgumentException("目标资产加载失败或不是 SkinnedModel: " + targetArg);
                var source = EditorUtils.LoadAsset(sourceArg, 30000) as SkinnedModel;
                if (source == null)
                    throw new ArgumentException("来源骨架资产加载失败或不是 SkinnedModel: " + sourceArg);

                // 2) 校验映射：key 必须在目标骨架节点名里，value 必须在来源骨架节点名里（都是精确同名，与引擎按名匹配一致）。
                var targetNodeNames = new HashSet<string>(
                    (target.Nodes ?? Array.Empty<SkeletonNode>()).Select(n => n.Name).Where(n => !string.IsNullOrEmpty(n)),
                    StringComparer.Ordinal);
                var sourceNodeNames = new HashSet<string>(
                    (source.Nodes ?? Array.Empty<SkeletonNode>()).Select(n => n.Name).Where(n => !string.IsNullOrEmpty(n)),
                    StringComparer.Ordinal);

                var unknownTargetKeys = new List<string>();
                var unknownSourceValues = new List<string>();
                var valid = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var kv in mapping)
                {
                    bool keyOk = targetNodeNames.Contains(kv.Key);
                    bool valueOk = kv.Value != null && sourceNodeNames.Contains(kv.Value);
                    if (!keyOk)
                        unknownTargetKeys.Add(kv.Key);
                    if (!valueOk)
                        unknownSourceValues.Add(kv.Value ?? "<null>");
                    if (keyOk && valueOk)
                        valid[kv.Key] = kv.Value;
                }
                var invalidSourceDistinct = unknownSourceValues.Distinct().ToList();

                // 3) 合并条目：按来源资产 ID 覆盖同名条目，保留其它来源的条目。
                var existing = target.SkeletonRetargets ?? Array.Empty<SkinnedModel.SkeletonRetarget>();
                int retargetCountBefore = existing.Length;
                var merged = new List<SkinnedModel.SkeletonRetarget>();
                foreach (var e in existing)
                {
                    if (e.SourceAsset != source.ID)
                        merged.Add(e);
                }
                var entry = new SkinnedModel.SkeletonRetarget
                {
                    SourceAsset = source.ID,
                    SkeletonAsset = source.ID,
                    NodesMapping = new Dictionary<string, string>(valid, StringComparer.Ordinal),
                };
                merged.Add(entry);

                var notes = new List<string>();
                bool saved = false;
                bool entryFoundAfter;
                int entryMappingCountAfter;
                int retargetCountAfter;
                IReadOnlyList<SkinnedModel.SkeletonRetarget> readback;
                if (apply)
                {
                    target.SkeletonRetargets = merged.ToArray();
                    // Flax 这里返回值 true=存不了（与直觉相反），判错方向等于把失败写成成功。
                    bool saveFailed = target.Save(false, string.Empty);
                    saved = !saveFailed;
                    if (saveFailed)
                        notes.Add("条目已算出但资产落盘失败（Save 返回 true=存不了），关掉编辑器就会丢");
                    else
                        notes.Add("已保存到资产：" + (target.Path ?? targetArg));
                    readback = target.SkeletonRetargets ?? Array.Empty<SkinnedModel.SkeletonRetarget>();
                    retargetCountAfter = readback.Count;
                    var mine = readback.FirstOrDefault(e => e.SourceAsset == source.ID);
                    entryFoundAfter = mine.SourceAsset == source.ID;
                    entryMappingCountAfter = entryFoundAfter && mine.NodesMapping != null ? mine.NodesMapping.Count : 0;
                }
                else
                {
                    // 只算不写：目标资产保持原样，计数按"若 apply 会写成的结果"给出并明确标注。
                    retargetCountAfter = retargetCountBefore;
                    entryFoundAfter = false;
                    entryMappingCountAfter = 0;
                    readback = existing;
                    notes.Add("apply=false：仅校验与演算，未改动目标资产");
                }

                var entries = new List<object>();
                foreach (var e in readback.Take(20))
                {
                    entries.Add(new
                    {
                        sourceAsset = e.SourceAsset.ToString(),
                        skeletonAsset = e.SkeletonAsset.ToString(),
                        mappingCount = e.NodesMapping != null ? e.NodesMapping.Count : 0
                    });
                }

                return new
                {
                    target = target.Path ?? targetArg,
                    targetId = target.ID.ToString(),
                    source = source.Path ?? sourceArg,
                    sourceId = source.ID.ToString(),
                    targetNodeCount = targetNodeNames.Count,
                    sourceNodeCount = sourceNodeNames.Count,
                    apply,
                    saved,
                    mappingCount = mapping.Count,
                    validMappingCount = valid.Count,
                    invalidTargetKeyCount = unknownTargetKeys.Count,
                    invalidTargetKeys = unknownTargetKeys.Take(10).ToList(),
                    invalidSourceValueCount = invalidSourceDistinct.Count,
                    invalidSourceValues = invalidSourceDistinct.Take(10).ToList(),
                    wouldBeRetargetCount = merged.Count,
                    retargetCountBefore,
                    retargetCountAfter,
                    entryFoundAfter,
                    entryMappingCountAfter,
                    entries,
                    notes,
                };
            });
        }
    }
}
