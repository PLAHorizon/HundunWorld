using System;
using System.Collections.Generic;
using System.IO;

namespace UEAssetConverter
{
    /// <summary>一条「被蓝图/动画蓝图等引用的动画资产」记录。</summary>
    public sealed class UeAnimationReference
    {
        /// <summary>被引用的动画资产（AnimSequence / AnimMontage / BlendSpace / PoseAsset…）。</summary>
        public UeAssetEntry Entry;

        /// <summary>发现这条引用的上层包（蓝图、蒙太奇、ChooserTable…）。</summary>
        public string ReferencedByPackage;

        /// <summary>从根蓝图出发的跳数（1 = 蓝图直接引用）。</summary>
        public int Depth;

        /// <summary>是否可直接转换的关键帧动画（AnimSequence）。</summary>
        public bool IsAnimSequence
        {
            get { return Entry != null && string.Equals(Entry.ClassName, "AnimSequence", StringComparison.OrdinalIgnoreCase); }
        }
    }

    /// <summary>
    /// 「蓝图中的动画」展开器：从蓝图 / 动画蓝图 / 控制绑定 / ChooserTable 等宿主包出发，
    /// 按包内属性引用逐层找到被引用的动画资产。
    ///
    /// 典型的链：
    ///   ABP_Manny            → AnimSequence（状态机/序列播放器节点）
    ///   BP_FPSCharacter      → AnimBlueprint → AnimSequence
    ///   BPC_HitReaction      → ChooserTable  → AnimMontage → AnimSequence
    ///   AnimMontage / BlendSpace → AnimSequence
    ///
    /// 这些引用在 .uasset 里是普通对象属性/导入表，CUE4Parse 能读；展开后再交给转换执行器，
    /// 用户不需要知道动画实际被哪个蓝图节点引用、也不需要手工勾选被引用的序列包。
    /// </summary>
    public sealed class UeBlueprintAnimationResolver
    {
        private static readonly HashSet<string> HostClassNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Blueprint", "BlueprintGeneratedClass", "WidgetBlueprint", "WidgetBlueprintGeneratedClass",
            "AnimBlueprint", "AnimBlueprintGeneratedClass", "ControlRigBlueprint", "ControlRigBlueprintGeneratedClass",
            "AnimationGraph", "AnimMontage", "AnimComposite", "BlendSpace", "BlendSpace1D",
            "AimOffsetBlendSpace", "AimOffsetBlendSpace1D", "PoseAsset", "ChooserTable", "PoseSearchDatabase",
        };

        private readonly UeContentProvider _provider;
        private readonly Dictionary<string, List<UeAssetEntry>> _entriesByName;

        public UeBlueprintAnimationResolver(UeContentProvider provider, IEnumerable<UeAssetEntry> entries)
        {
            if (provider == null)
                throw new ArgumentNullException(nameof(provider));
            if (entries == null)
                throw new ArgumentNullException(nameof(entries));

            _provider = provider;
            _entriesByName = new Dictionary<string, List<UeAssetEntry>>(StringComparer.OrdinalIgnoreCase);
            foreach (UeAssetEntry entry in entries)
            {
                if (entry == null || string.IsNullOrEmpty(entry.Name))
                    continue;

                if (!_entriesByName.TryGetValue(entry.Name, out List<UeAssetEntry> list))
                {
                    list = new List<UeAssetEntry>();
                    _entriesByName[entry.Name] = list;
                }

                list.Add(entry);
            }
        }

        /// <summary>该资产是否可能引用动画（蓝图/动画蓝图/Chooser/蒙太奇/混合空间等）。</summary>
        public static bool CanHostAnimations(UeAssetEntry entry)
        {
            if (entry == null)
                return false;

            if (entry.Kind == UeAssetKind.Blueprint
                || entry.Kind == UeAssetKind.AnimationBlueprint
                || entry.Kind == UeAssetKind.ControlRigBlueprint)
                return true;

            return !string.IsNullOrEmpty(entry.ClassName) && HostClassNames.Contains(entry.ClassName);
        }

        /// <summary>是否是可以继续向下找 AnimSequence 的动画资产（蒙太奇/合成/混合空间等）。</summary>
        public static bool IsCompositeAnimation(UeAssetEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.ClassName))
                return false;

            switch (entry.ClassName)
            {
                case "AnimMontage":
                case "AnimComposite":
                case "BlendSpace":
                case "BlendSpace1D":
                case "AimOffsetBlendSpace":
                case "AimOffsetBlendSpace1D":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// 从 <paramref name="root"/> 出发按引用图展开，返回它引用到的全部动画资产（按发现顺序去重）。
        /// 只扫描同一内容库内能对应上已扫描条目的引用；库外引用忽略。
        /// </summary>
        public List<UeAnimationReference> Resolve(UeAssetEntry root, int maxDepth = 6)
        {
            var results = new List<UeAnimationReference>();
            if (root == null)
                return results;

            var resultPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visitedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<KeyValuePair<UeAssetEntry, int>>();

            visitedPackages.Add(root.PackagePath ?? string.Empty);
            queue.Enqueue(new KeyValuePair<UeAssetEntry, int>(root, 0));

            while (queue.Count > 0)
            {
                KeyValuePair<UeAssetEntry, int> item = queue.Dequeue();
                UeAssetEntry current = item.Key;
                int depth = item.Value;

                if (depth >= maxDepth || current == null)
                    continue;

                List<string> referencedNames;
                try
                {
                    referencedNames = _provider.CollectReferencedObjectNames(current.PackagePath);
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (string name in referencedNames)
                {
                    UeAssetEntry referenced = PickCandidate(name, current);
                    if (referenced == null)
                        continue;

                    if (referenced.Kind == UeAssetKind.Animation)
                    {
                        if (resultPaths.Add(referenced.PackagePath))
                        {
                            results.Add(new UeAnimationReference
                            {
                                Entry = referenced,
                                ReferencedByPackage = current.PackagePath,
                                Depth = depth + 1,
                            });
                        }

                        // 蒙太奇/混合空间/合成动画本身不含关键帧，继续钻到它们引用的 AnimSequence。
                        if (IsCompositeAnimation(referenced) && visitedPackages.Add(referenced.PackagePath))
                            queue.Enqueue(new KeyValuePair<UeAssetEntry, int>(referenced, depth + 1));
                    }
                    else if (CanHostAnimations(referenced) && visitedPackages.Add(referenced.PackagePath))
                    {
                        queue.Enqueue(new KeyValuePair<UeAssetEntry, int>(referenced, depth + 1));
                    }
                }
            }

            return results;
        }

        /// <summary>
        /// 同名资产可能在不同目录各有一份：优先取与当前宿主同目录/同前缀的那个，其次取更「可转换」的类别。
        /// </summary>
        private UeAssetEntry PickCandidate(string name, UeAssetEntry current)
        {
            if (string.IsNullOrEmpty(name))
                return null;

            if (!_entriesByName.TryGetValue(name, out List<UeAssetEntry> candidates) || candidates.Count == 0)
                return null;

            if (candidates.Count == 1)
                return candidates[0];

            UeAssetEntry best = null;
            int bestScore = int.MinValue;
            string currentFolder = GetFolder(current.PackagePath);

            foreach (UeAssetEntry candidate in candidates)
            {
                int score = 0;
                string folder = GetFolder(candidate.PackagePath);
                if (!string.IsNullOrEmpty(folder) && !string.IsNullOrEmpty(currentFolder))
                {
                    if (string.Equals(folder, currentFolder, StringComparison.OrdinalIgnoreCase))
                        score += 20;
                    else if (folder.StartsWith(currentFolder, StringComparison.OrdinalIgnoreCase))
                        score += 10;
                    else if (currentFolder.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                        score += 5;
                }

                // 同名时优先业务资产类型，避免误选到 Editor 辅助包。
                if (candidate.Kind == UeAssetKind.Animation)
                    score += 8;
                else if (candidate.Kind == UeAssetKind.AnimationBlueprint || candidate.Kind == UeAssetKind.Blueprint)
                    score += 4;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = candidate;
                }
            }

            return best;
        }

        private static string GetFolder(string packagePath)
        {
            if (string.IsNullOrEmpty(packagePath))
                return string.Empty;

            string normalized = packagePath.Replace('\\', '/');
            int slash = normalized.LastIndexOf('/');
            return slash > 0 ? normalized.Substring(0, slash) : string.Empty;
        }
    }
}
