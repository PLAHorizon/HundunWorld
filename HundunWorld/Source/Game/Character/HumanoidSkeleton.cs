using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using FlaxEngine;
using HundunWorld.GAS.Gasp;

namespace HundunWorld.Game.Character
{
    /// <summary>
    /// 通用人形角色骨骼定义（<see cref="DefaultAssetPath"/>）。
    /// <para>
    /// 由 <c>python Tools/humanoid_skeleton.py extract</c> 从
    /// <c>Content/Models/Characters/bodyShapeDof4_CombinedSkelMesh.flax</c> 提取：345 个节点层级 + 绑定姿态 +
    /// 288 根骨骼 + 语义骨位（pelvis/head/hand_l…）。全体人形角色共享 <see cref="Shared"/> 这一份定义：
    /// 需要骨架视图时用 <see cref="CreateSkeleton"/>，需要绑定到某个具体人形角色模型时用 <see cref="BindTo"/>。
    /// </para>
    /// </summary>
    public sealed class HumanoidSkeletonDefinition
    {
        public const string DefaultAssetPath = "Content/Models/Characters/HumanoidSkeleton.json";

        private static readonly object SharedLock = new object();
        private static HumanoidSkeletonDefinition _shared;
        private static bool _sharedTried;

        /// <summary>兜底必需骨名（定义资产缺失时与 <c>HundunWorldGame.IsHumanoidSkeleton</c> 的旧口径一致）。</summary>
        private static readonly string[] FallbackRequiredSlots =
        {
            "pelvis", "head", "hand_l", "hand_r", "foot_l", "foot_r", "thigh_l", "thigh_r", "calf_l", "calf_r",
        };

        private Dictionary<string, int> _byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public string Name { get; private set; } = string.Empty;
        public string SourceModel { get; private set; } = string.Empty;
        public int NodeCount => Names.Length;
        public int BoneCount => BoneNodes.Length;
        public string[] Names { get; private set; } = Array.Empty<string>();
        public int[] Parents { get; private set; } = Array.Empty<int>();
        public Transform[] Bind { get; private set; } = Array.Empty<Transform>();
        public int[] BoneNodes { get; private set; } = Array.Empty<int>();
        public string[] RequiredSlots { get; private set; } = Array.Empty<string>();
        public Dictionary<string, int> Slots { get; private set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>进程内共享的通用人形骨架定义（首次访问时从 <see cref="DefaultAssetPath"/> 加载）。</summary>
        public static HumanoidSkeletonDefinition Shared
        {
            get
            {
                if (_sharedTried)
                    return _shared;
                lock (SharedLock)
                {
                    if (_sharedTried)
                        return _shared;
                    _sharedTried = true;
                    try
                    {
                        _shared = Load(DefaultAssetPath);
                        if (_shared != null)
                            Debug.Log($"[HumanoidSkeleton] 通用人形骨架已加载: nodes={_shared.NodeCount} bones={_shared.BoneCount} source={_shared.SourceModel}");
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[HumanoidSkeleton] 通用人形骨架加载失败: " + ex.Message);
                        _shared = null;
                    }
                    return _shared;
                }
            }
        }

        /// <summary>从 JSON 读取骨架定义；文件缺失或格式非法返回 null。path 可为工程相对路径（如 <see cref="DefaultAssetPath"/>）或绝对路径。</summary>
        public static HumanoidSkeletonDefinition Load(string path)
        {
            string full = ResolvePath(path);
            if (string.IsNullOrEmpty(full) || !File.Exists(full))
                return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(full));
            var root = doc.RootElement;
            var def = new HumanoidSkeletonDefinition
            {
                Name = GetString(root, "name"),
                SourceModel = GetString(root, "sourceModel"),
            };

            if (!root.TryGetProperty("nodes", out var nodesElement) || nodesElement.ValueKind != JsonValueKind.Array)
                return null;
            int nodeCount = nodesElement.GetArrayLength();
            if (nodeCount <= 0)
                return null;

            var names = new string[nodeCount];
            var parents = new int[nodeCount];
            var bind = new Transform[nodeCount];
            int index = 0;
            foreach (var e in nodesElement.EnumerateArray())
            {
                names[index] = GetString(e, "name");
                parents[index] = e.TryGetProperty("parent", out var p) ? p.GetInt32() : -1;
                var t = ReadFloats(e, "translation", 3);
                var r = ReadFloats(e, "rotation", 4);
                var s = ReadFloats(e, "scale", 3);
                bind[index] = new Transform(
                    new Vector3(t[0], t[1], t[2]),
                    new Quaternion(r[0], r[1], r[2], r[3]))
                {
                    Scale = new Float3(s[0], s[1], s[2]),
                };
                index++;
            }
            def.Names = names;
            def.Parents = parents;
            def.Bind = bind;

            var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < names.Length; i++)
            {
                if (!string.IsNullOrEmpty(names[i]) && !byName.ContainsKey(names[i]))
                    byName.Add(names[i], i);
            }
            def._byName = byName;

            var boneNodes = new List<int>();
            if (root.TryGetProperty("bones", out var bonesElement) && bonesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var b in bonesElement.EnumerateArray())
                {
                    if (b.TryGetProperty("node", out var nodeElement) && nodeElement.TryGetInt32(out int nodeIndex))
                        boneNodes.Add(nodeIndex);
                }
            }
            def.BoneNodes = boneNodes.ToArray();

            var slots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("slots", out var slotsElement) && slotsElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var slot in slotsElement.EnumerateObject())
                {
                    if (slot.Value.ValueKind == JsonValueKind.Number && slot.Value.TryGetInt32(out int slotIndex))
                        slots[slot.Name] = slotIndex;
                }
            }
            def.Slots = slots;

            var required = new List<string>();
            if (root.TryGetProperty("requiredSlots", out var reqElement) && reqElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in reqElement.EnumerateArray())
                {
                    if (r.ValueKind == JsonValueKind.String)
                        required.Add(r.GetString());
                }
            }
            def.RequiredSlots = required.Count > 0 ? required.ToArray() : FallbackRequiredSlots;
            return def;
        }

        private static string ResolvePath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return null;
            if (Path.IsPathRooted(path))
                return path;

            string relative = path.Replace('/', Path.DirectorySeparatorChar);
            string project = null;
            try
            {
                project = Globals.ProjectFolder;
            }
            catch
            {
                // 编辑器外环境可能没有 Globals，由下面 cwd 回退。
            }
            if (!string.IsNullOrEmpty(project))
            {
                string p = Path.Combine(project, relative);
                if (File.Exists(p))
                    return p;
                string p2 = Path.GetFullPath(Path.Combine(project, "..", relative));
                if (File.Exists(p2))
                    return p2;
            }
            return Path.Combine(Directory.GetCurrentDirectory(), relative);
        }

        private static string GetString(JsonElement element, string key)
        {
            return element.TryGetProperty(key, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : string.Empty;
        }

        private static float[] ReadFloats(JsonElement element, string key, int count)
        {
            var result = new float[count];
            if (!element.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array)
                return result;
            int i = 0;
            foreach (var v in arr.EnumerateArray())
            {
                if (i >= count)
                    break;
                result[i++] = v.GetSingle();
            }
            return result;
        }

        /// <summary>按骨名查通用骨架的节点索引；找不到返回 -1。</summary>
        public int FindNode(string name)
        {
            if (string.IsNullOrEmpty(name))
                return -1;
            return _byName.TryGetValue(name, out int index) ? index : -1;
        }

        /// <summary>按语义骨位（pelvis/head/hand_l…）查通用骨架的节点索引；找不到返回 -1。</summary>
        public int FindSlot(string slot)
        {
            if (string.IsNullOrEmpty(slot))
                return -1;
            return Slots.TryGetValue(slot, out int index) ? index : -1;
        }

        /// <summary>用这份共享定义生成一具可直接喂给 GASP 的骨架视图（数组为副本，互不影响）。</summary>
        public GaspSkeleton CreateSkeleton()
        {
            return GaspSkeleton.Create((string[])Names.Clone(), (int[])Parents.Clone(), (Transform[])Bind.Clone());
        }

        /// <summary>把这套通用骨架按骨名绑定到指定的人形角色模型（共享 / 移植绑定入口）。</summary>
        public HumanoidSkeletonBinding BindTo(SkinnedModel model)
        {
            return new HumanoidSkeletonBinding(this, model);
        }

        /// <summary>
        /// 模型的骨架是否为通用人形骨架（必需骨位齐全才算人形；异形骨架如 guai 的 Rigify DEF-* 一律 false）。
        /// 供 GASP 接线与远端实体回退占位人形判定共用。
        /// </summary>
        public static bool IsHumanoidModel(SkinnedModel model)
        {
            var nodes = model != null ? model.Nodes : null;
            if (nodes == null || nodes.Length == 0)
                return false;

            var definition = Shared;
            if (definition != null)
                return definition.BindTo(model).HasRequiredSlots;

            // 定义资产缺失时退回旧口径（按骨名逐项检查），保证不误伤人形判定。
            bool pelvis = false, head = false;
            bool footL = false, footR = false, handL = false, handR = false;
            bool thighL = false, thighR = false, calfL = false, calfR = false;
            for (int i = 0; i < nodes.Length; i++)
            {
                var name = nodes[i].Name;
                if (string.IsNullOrEmpty(name))
                    continue;
                if (string.Equals(name, FallbackRequiredSlots[0], StringComparison.OrdinalIgnoreCase)) pelvis = true;
                else if (string.Equals(name, FallbackRequiredSlots[1], StringComparison.OrdinalIgnoreCase)) head = true;
                else if (string.Equals(name, FallbackRequiredSlots[2], StringComparison.OrdinalIgnoreCase)) handL = true;
                else if (string.Equals(name, FallbackRequiredSlots[3], StringComparison.OrdinalIgnoreCase)) handR = true;
                else if (string.Equals(name, FallbackRequiredSlots[4], StringComparison.OrdinalIgnoreCase)) footL = true;
                else if (string.Equals(name, FallbackRequiredSlots[5], StringComparison.OrdinalIgnoreCase)) footR = true;
                else if (string.Equals(name, FallbackRequiredSlots[6], StringComparison.OrdinalIgnoreCase)) thighL = true;
                else if (string.Equals(name, FallbackRequiredSlots[7], StringComparison.OrdinalIgnoreCase)) thighR = true;
                else if (string.Equals(name, FallbackRequiredSlots[8], StringComparison.OrdinalIgnoreCase)) calfL = true;
                else if (string.Equals(name, FallbackRequiredSlots[9], StringComparison.OrdinalIgnoreCase)) calfR = true;
            }
            return pelvis && head && footL && footR && handL && handR && thighL && thighR && calfL && calfR;
        }
    }

    /// <summary>
    /// 通用人形骨架绑定到某个具体人形角色模型后的结果：通用节点索引 → 模型节点索引的映射与覆盖率。
    /// 同源模型（bodyShapeA~D）为 <see cref="IsIsomorphic"/>；不同源模型可用 <see cref="NodeMap"/> /
    /// <see cref="ResolveNode"/> 把通用骨名落到目标骨架对应节点上（移植绑定）。
    /// </summary>
    public sealed class HumanoidSkeletonBinding
    {
        public HumanoidSkeletonDefinition Definition { get; private set; }
        public SkinnedModel Model { get; private set; }

        /// <summary>通用节点索引 → 模型节点索引；-1 表示目标模型没有同名骨。</summary>
        public int[] NodeMap { get; private set; } = Array.Empty<int>();

        /// <summary>按骨名命中的通用节点数。</summary>
        public int MatchedNodes { get; private set; }

        /// <summary>目标缺少的通用骨名（不含模型名占位节点）。</summary>
        public string[] MissingNodes { get; private set; } = Array.Empty<string>();

        /// <summary>目标多出的非占位节点数（如装备模型自带的挂件节点）。</summary>
        public int ExtraModelNodes { get; private set; }

        /// <summary>通用骨架的必需骨位是否都能在目标模型中找到。</summary>
        public bool HasRequiredSlots { get; private set; }

        /// <summary>是否与通用骨架同构：通用节点全能按名对上、父子层级一致、目标没有额外非占位节点。</summary>
        public bool IsIsomorphic { get; private set; }

        internal HumanoidSkeletonBinding(HumanoidSkeletonDefinition definition, SkinnedModel model)
        {
            Definition = definition;
            Model = model;

            var nodes = model != null ? model.Nodes : null;
            int modelNodeCount = nodes != null ? nodes.Length : 0;
            int genericNodeCount = definition != null ? definition.Names.Length : 0;

            string genericStem = Path.GetFileNameWithoutExtension(definition != null ? definition.SourceModel : string.Empty);
            string modelStem = model != null && !string.IsNullOrEmpty(model.Path) ? Path.GetFileNameWithoutExtension(model.Path) : string.Empty;

            // 模型各骨名的可用节点队列（按索引顺序出队，重名占位节点各占一格）
            var buckets = new Dictionary<string, Queue<int>>(StringComparer.OrdinalIgnoreCase);
            for (int j = 0; j < modelNodeCount; j++)
            {
                string mn = nodes[j].Name;
                if (string.IsNullOrEmpty(mn))
                    continue;
                if (!buckets.TryGetValue(mn, out var queue))
                {
                    queue = new Queue<int>();
                    buckets.Add(mn, queue);
                }
                queue.Enqueue(j);
            }

            var nodeMap = new int[genericNodeCount];
            var used = new bool[modelNodeCount];
            var missing = new List<string>();
            int matched = 0;
            for (int i = 0; i < genericNodeCount; i++)
            {
                nodeMap[i] = -1;
                string gn = definition.Names[i];
                if (string.IsNullOrEmpty(gn) || !buckets.TryGetValue(gn, out var queue) || queue.Count == 0)
                {
                    if (!string.IsNullOrEmpty(gn) && !IsPlaceholderName(gn, genericStem, modelStem))
                        missing.Add(gn);
                    continue;
                }
                int mi = queue.Dequeue();
                nodeMap[i] = mi;
                used[mi] = true;
                matched++;
            }

            bool parentOk = true;
            for (int i = 0; i < genericNodeCount; i++)
            {
                int mi = nodeMap[i];
                if (mi < 0)
                    continue;
                int gp = definition.Parents[i];
                int tp = nodes[mi].ParentIndex;
                if (gp < 0)
                {
                    if (tp >= 0 && !IsPlaceholderName(nodes[tp].Name, genericStem, modelStem))
                        parentOk = false;
                    continue;
                }
                int mappedParent = gp < genericNodeCount ? nodeMap[gp] : -1;
                if (mappedParent < 0)
                {
                    if (tp >= 0 && !IsPlaceholderName(nodes[tp].Name, genericStem, modelStem))
                        parentOk = false;
                    continue;
                }
                if (mappedParent != tp)
                {
                    parentOk = false;
                    continue;
                }
            }

            int extra = 0;
            for (int j = 0; j < modelNodeCount; j++)
            {
                if (used[j] || IsPlaceholderName(nodes[j].Name, genericStem, modelStem))
                    continue;
                extra++;
            }

            bool requiredOk = true;
            var required = definition.RequiredSlots;
            for (int i = 0; i < required.Length; i++)
            {
                int slot = definition.FindSlot(required[i]);
                if (slot < 0 || slot >= genericNodeCount || nodeMap[slot] < 0)
                {
                    requiredOk = false;
                    break;
                }
            }

            int structuralGeneric = 0;
            int structuralMatched = 0;
            for (int i = 0; i < genericNodeCount; i++)
            {
                if (IsPlaceholderName(definition.Names[i], genericStem, modelStem))
                    continue;
                structuralGeneric++;
                if (nodeMap[i] >= 0)
                    structuralMatched++;
            }

            NodeMap = nodeMap;
            MatchedNodes = matched;
            MissingNodes = missing.ToArray();
            ExtraModelNodes = extra;
            HasRequiredSlots = requiredOk;
            IsIsomorphic = missing.Count == 0 && extra == 0 && parentOk && structuralMatched == structuralGeneric;
        }

        private static bool IsPlaceholderName(string name, string genericStem, string modelStem)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            return (!string.IsNullOrEmpty(genericStem) && string.Equals(name, genericStem, StringComparison.OrdinalIgnoreCase))
                   || (!string.IsNullOrEmpty(modelStem) && string.Equals(name, modelStem, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>按通用骨名解析目标模型的节点索引；映射不到返回 -1。</summary>
        public int ResolveNode(string genericBoneName)
        {
            int index = Definition != null ? Definition.FindNode(genericBoneName) : -1;
            return index >= 0 && index < NodeMap.Length ? NodeMap[index] : -1;
        }

        /// <summary>按语义骨位解析目标模型的节点索引；映射不到返回 -1。</summary>
        public int ResolveSlot(string slot)
        {
            int index = Definition != null ? Definition.FindSlot(slot) : -1;
            return index >= 0 && index < NodeMap.Length ? NodeMap[index] : -1;
        }
    }
}
