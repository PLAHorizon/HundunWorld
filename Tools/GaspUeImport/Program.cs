using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.Objects.UObject;

namespace GaspUeImport
{
    /// <summary>
    /// 把 UE5.9 GameAnimationSample（GASP）的 UEFN Mannequin 动画（ControlRig 轨道曲线）
    /// 离线烘焙成本工程 GASP 运行时使用的 gasp_anims.bin v1 + JSON 元数据。
    /// </summary>
    internal static class Program
    {
        private const float SampleRate = 30f;
        private const float Hz = 30f;

        /// <summary>与运行时 GaspClipTag 一一对应（byte 值写入 bin 的 flags 高 7 位）。</summary>
        private enum ClipTag : byte
        {
            Ground = 0,
            Air = 1,
            Traversal = 2,
            Crouch = 3,
            Slide = 4,
            Ragdoll = 5,
            AimOffset = 6,
            Interaction = 7,
            LookAt = 8,
            Avoidance = 9,
            Pose = 10,
        }

        private sealed class ClipSpec
        {
            public string RelPath;      // 相对 Content 的资产路径（含 .uasset）
            public ClipTag Tag;
            public string NameOverride; // 运行时要匹配的规范名（为空则用资产名）
            public bool? LoopOverride;
        }

        private static bool Verbose;

        private static int Main(string[] args)
        {
            string source = @"C:\Works\UE_GASP\GameAnimationSample\Content";
            string outPath = Path.Combine("HundunWorld", "Content", "Gasp", "gasp_anims_gasp.bin");
            string jsonPath = null;
            string only = null;
            string groups = null;
            string styles = "all";
            bool batch = true;
            bool listOnly = false;
            int limit = 0;
            string dumpRel = null;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--source": source = args[++i]; break;
                    case "--out": outPath = args[++i]; break;
                    case "--json": jsonPath = args[++i]; break;
                    case "--only": only = args[++i]; break;
                    case "--groups": groups = args[++i]; break;
                    case "--styles": styles = args[++i]; break;
                    case "--limit": limit = int.Parse(args[++i]); break;
                    case "--skip-batch": batch = false; break;
                    case "--list": listOnly = true; break;
                    case "--verbose": Verbose = true; break;
                    case "--dump": dumpRel = args[++i]; break;
                    default: Console.Error.WriteLine("未知参数: " + args[i]); return 2;
                }
            }
            if (!string.IsNullOrEmpty(dumpRel))
            {
                var dumpVersions = new VersionContainer(EGame.GAME_UE5_LATEST);
                var dumpProvider = new DefaultFileProvider(new DirectoryInfo(source), SearchOption.AllDirectories, dumpVersions, StringComparer.OrdinalIgnoreCase);
                dumpProvider.Initialize();
                foreach (var rel in dumpRel.Split(';', StringSplitOptions.RemoveEmptyEntries))
                    DumpAsset(dumpProvider, rel.Trim().Replace('\\', '/'));
                dumpProvider.Dispose();
                return 0;
            }
            if (string.IsNullOrEmpty(jsonPath))
                jsonPath = outPath + ".json";

            // 先放入手工规范剪辑（保留 GASP_* 等运行时约定名），再按目录批量发现其余可烘焙动画。
            var specs = BuildSpecs();
            var groupFilter = string.IsNullOrEmpty(groups)
                ? null
                : new HashSet<string>(groups.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()),
                    StringComparer.OrdinalIgnoreCase);
            if (groupFilter != null)
                specs = ApplyGroupFilter(specs, groupFilter);
            if (batch)
            {
                var explicitRel = new HashSet<string>(specs.Select(s => s.RelPath.Replace('\\', '/')), StringComparer.OrdinalIgnoreCase);
                // 手工规范清单里的 40 个路径也要加入去重集合，避免批量发现时重复烘焙。
                explicitRel.UnionWith(BuildSpecs().Select(s => s.RelPath.Replace('\\', '/')));
                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var s in specs)
                {
                    string nm = !string.IsNullOrEmpty(s.NameOverride)
                        ? s.NameOverride
                        : Path.GetFileNameWithoutExtension(s.RelPath);
                    usedNames.Add(nm);
                }
                var discovered = DiscoverSpecs(source, explicitRel, groupFilter, styles, usedNames);
                specs.AddRange(discovered);
                Console.WriteLine($"[discover] explicit={specs.Count - discovered.Count} batch={discovered.Count} total={specs.Count} groups={(groups ?? "all")} styles={styles}");
            }
            if (limit > 0 && specs.Count > limit)
                specs = specs.Take(limit).ToList();
            if (!string.IsNullOrEmpty(only))
            {
                var filter = new HashSet<string>(only.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase);
                specs = specs.Where(s => filter.Any(f => s.RelPath.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            }
            if (listOnly)
            {
                foreach (var s in specs)
                    Console.WriteLine($"{s.Tag,-11} {s.RelPath}" + (string.IsNullOrEmpty(s.NameOverride) ? "" : $" -> {s.NameOverride}"));
                Console.WriteLine($"[list] total={specs.Count}");
                return 0;
            }

            var versions = new VersionContainer(EGame.GAME_UE5_LATEST);
            var provider = new DefaultFileProvider(new DirectoryInfo(source), SearchOption.AllDirectories, versions, StringComparer.OrdinalIgnoreCase);
            provider.Initialize();

            // 源骨架绑定姿态（用于运行时把剪辑的“绝对局部旋转”还原成相对源绑定姿态的变化量）。
            var sourceBind = ReadSourceBind(provider, out float sourcePelvisBindZ);

            var baked = new List<BakedClip>();
            var missing = new List<string>();
            int totalFrames = 0;
            foreach (var spec in specs)
            {
                try
                {
                    string rel = spec.RelPath.Replace('\\', '/');
                    if (!File.Exists(Path.Combine(source, spec.RelPath)))
                    {
                        missing.Add(spec.RelPath);
                        continue;
                    }
                    var clip = BakeClip(provider, spec, out bool skipped);
                    if (clip == null)
                    {
                        // ObjectRedirector / 纯 Montage 包装包不是动画序列，静默跳过，不当作缺失告警。
                        if (!skipped)
                            missing.Add(spec.RelPath + " (解析失败)");
                        continue;
                    }
                    baked.Add(clip);
                    totalFrames += clip.FrameCount;
                    if (Verbose)
                    {
                        Console.WriteLine($"[clip] {clip.Name,-42} frames={clip.FrameCount,3} len={clip.Length,5:F2}s ch={clip.Channels.Count,2} "
                                          + $"loop={(clip.Loop ? 1 : 0)} tag={clip.Tag} gait={clip.Gait} ({clip.OriginalName})");
                    }
                    else if (baked.Count % 100 == 0)
                    {
                        Console.WriteLine($"[progress] baked={baked.Count}/{specs.Count} frames={totalFrames} last={clip.Name}");
                    }
                }
                catch (Exception ex)
                {
                    missing.Add(spec.RelPath + " -> " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            // 解析参考工程的 AnimMontage（Interaction 目录）：真实分段（CompositeSections）、Slot 段引用、
            // BlendIn/BlendOut/RateScale 与 Notify（MotionWarping / PoseSearchBlockTransition / TriggerRagdoll / Foley）。
            var montages = new List<BakedMontage>();
            foreach (var mspec in DiscoverMontageSpecs(source))
            {
                try
                {
                    var montage = BakeMontage(provider, mspec);
                    if (montage != null)
                    {
                        montages.Add(montage);
                        if (Verbose)
                        {
                            Console.WriteLine($"[montage] {montage.Name,-48} len={montage.SequenceLength,5:F2}s sections={montage.Sections.Count} "
                                              + $"segments={montage.Segments.Count} notifies={montage.Notifies.Count} rate={montage.RateScale:F2}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[warn] montage {mspec.RelPath} -> {ex.GetType().Name}: {ex.Message}");
                }
            }
            Console.WriteLine($"[montage] baked={montages.Count}");

            // 解析 CHT/PSD/PSIA：真实 Chooser 路由规则、PoseSearchDatabase 采样表与 PSIA 角色权重/Origin 摆放。
            var chts = new List<BakedCht>();
            var psds = new List<BakedPsd>();
            var psias = new List<BakedPsia>();
            var trvChts = new List<BakedTrvChooserTable>();
            foreach (var ispec in DiscoverInteractionSpecs(source))
            {
                try
                {
                    if (ispec.Kind == 0)
                    {
                        var c = BakeCht(provider, ispec.RelPath);
                        if (c != null) chts.Add(c);
                    }
                    else if (ispec.Kind == 1)
                    {
                        var p = BakePsd(provider, ispec.RelPath);
                        if (p != null) psds.Add(p);
                    }
                    else if (ispec.Kind == 2)
                    {
                        var a = BakePsia(provider, ispec.RelPath);
                        if (a != null) psias.Add(a);
                    }
                    else if (ispec.Kind == 3)
                    {
                        trvChts.AddRange(BakeTraversalCht(provider, ispec.RelPath));
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[warn] interaction asset {ispec.RelPath} -> {ex.GetType().Name}: {ex.Message}");
                }
            }
            Console.WriteLine($"[interaction-assets] cht={chts.Count} psd={psds.Count} psia={psias.Count} trvCht={trvChts.Count}");
            if (Verbose)
            {
                foreach (var c in chts)
                    Console.WriteLine($"[cht] {c.Name} results=[{string.Join(",", c.Results)}] columns={c.Columns.Count}");
                foreach (var p in psds)
                    Console.WriteLine($"[psd] {p.Name} schema={p.Schema} mode={p.PoseSearchMode} assets={p.Assets.Count}");
                foreach (var a in psias)
                    Console.WriteLine($"[psia] {a.Name} items={a.Items.Count} minT={a.MinimalTranslationWeight:F2} minR={a.MinimalRotationWeight:F2}");
                foreach (var c in trvChts)
                    Console.WriteLine($"[trvCht] {c.Name} results={c.Results.Count} columns={c.Columns.Count} [" +
                                      string.Join(",", c.Columns.Select(col => col.DisplayName + ":" + col.Kind)) + "]");
            }
            provider.Dispose();

            // UE 实测（PIE）发现：交互受害者的根运动控制曲线写在交互根空间（攻击者朝向）里，
            // F/B/L/R 变体的 Victim Origin 偏航分别为 180/0/-90/+90；需按 Victim Origin 偏航的逆旋转回角色局部空间。
            int fixedRoot = CorrectVictimRootMotionByPsia(baked, montages, psias);
            if (fixedRoot > 0)
                Console.WriteLine($"[interaction-root] 按 PSIA Victim Origin 偏航修正交互受害者根运动朝向 {fixedRoot} 条");

            if (missing.Count > 0)
            {
                Console.WriteLine($"[warn] 缺失/失败的剪辑 {missing.Count} 条:");
                foreach (var m in missing.Take(30)) Console.WriteLine("   " + m);
                if (missing.Count > 30) Console.WriteLine($"   ... 其余 {missing.Count - 30} 条省略");
            }
            if (baked.Count == 0)
            {
                Console.Error.WriteLine("没有任何剪辑被烘焙，退出。");
                return 1;
            }

            string outDir = Path.GetDirectoryName(Path.GetFullPath(outPath));
            if (!string.IsNullOrEmpty(outDir))
                Directory.CreateDirectory(outDir);
            WriteBin(outPath, baked, sourceBind, sourcePelvisBindZ, montages, chts, psds, psias, trvChts);
            WriteJson(jsonPath, baked, montages, chts, psds, psias, trvChts);
            var tagCounts = string.Join(",", baked.GroupBy(c => c.Tag).OrderBy(g => g.Key).Select(g => $"{g.Key}={g.Count()}"));
            int rmTrans = baked.Count(c => c.HasRootMotionTranslation);
            int rmRot = baked.Count(c => c.HasRootMotionRotation);
            Console.WriteLine($"[done] clips={baked.Count} frames={totalFrames} tags=[{tagCounts}] rootMotion=(trans={rmTrans},rot={rmRot}) bin={outPath} ({new FileInfo(outPath).Length} bytes) json={jsonPath}");
            return 0;
        }

        private static void DumpAsset(DefaultFileProvider provider, string rel)
        {
            Console.WriteLine($"===== DUMP {rel} =====");
            try
            {
                var pkg = provider.LoadPackage(rel);
                for (int i = 1; i <= pkg.ExportMapLength; i++)
                {
                    var ro = pkg.ResolvePackageIndex(new FPackageIndex(pkg, i));
                    if (ro == null) continue;
                    string cls = ro.Class?.Name.Text ?? "";
                    Console.WriteLine($"--- export {i} {ro.Name.Text} class={cls}");
                    if (cls == "ObjectRedirector" || cls == "Package" || cls == "AnimSequence") continue;
                    var obj = ro.Load();
                    if (cls == "UserDefinedEnum" || cls == "Enum")
                    {
                        for (var t = obj.GetType(); t != null && t != typeof(object); t = t.BaseType)
                        {
                            foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                            {
                                object fv = null;
                                try { fv = f.GetValue(obj); } catch { }
                                string s = fv?.ToString() ?? "<null>";
                                if (fv is IEnumerable en && !(fv is string))
                                {
                                    var parts = new List<string>();
                                    foreach (var it in en) parts.Add(it?.ToString() ?? "null");
                                    s = "[" + string.Join(", ", parts) + "]";
                                }
                                Console.WriteLine($"  field {t.Name}.{f.Name} = {s}");
                            }
                        }
                    }
                    DumpValue(pkg, ReadProps(obj), 1);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("dump error: " + ex);
            }
        }

        private static void DumpValue(IPackage pkg, object v, int depth)
        {
            string pad = new string(' ', depth * 2);
            if (v == null) { Console.WriteLine(pad + "<null>"); return; }
            if (depth > 8) { Console.WriteLine(pad + "<maxdepth>"); return; }
            if (v is System.Collections.IDictionary dict)
            {
                foreach (System.Collections.DictionaryEntry e in dict)
                {
                    Console.Write(pad + e.Key + " = ");
                    DumpInline(pkg, e.Value, depth);
                }
                return;
            }
            DumpInline(pkg, v, depth);
        }

        private static void DumpInline(IPackage pkg, object v, int depth)
        {
            if (v == null) { Console.WriteLine("<null>"); return; }
            if (v is string s) { Console.WriteLine("\"" + s + "\""); return; }
            if (v is bool b) { Console.WriteLine(b ? "true" : "false"); return; }
            if (v is int || v is long || v is uint || v is ulong || v is short || v is byte || v is sbyte) { Console.WriteLine(v); return; }
            if (v is float f) { Console.WriteLine(f.ToString("R")); return; }
            if (v is double d) { Console.WriteLine(d.ToString("R")); return; }
            if (v is FScriptStruct fs)
            {
                Console.WriteLine($"FScriptStruct({fs.StructType?.GetType().Name})");
                DumpValue(pkg, DumpStructValue(fs.StructType), depth + 1);
                return;
            }
            if (v is FPackageIndex pi)
            {
                var r = ResolveRefName(pkg, pi);
                Console.WriteLine($"Ref({r.className}, {r.assetName})");
                return;
            }
            if (v is UScriptArray arr)
            {
                Console.WriteLine($"Array[{arr.Properties?.Count ?? 0}]");
                if (arr.Properties == null) return;
                int idx = 0;
                foreach (var item in arr.Properties)
                {
                    Console.Write(new string(' ', (depth + 1) * 2) + $"[{idx++}] ");
                    DumpInline(pkg, item.GenericValue, depth + 1);
                }
                return;
            }
            if (v is FStructFallback sf)
            {
                var dict = new Dictionary<string, object>();
                if (sf.Properties != null)
                    foreach (var p in sf.Properties)
                        dict[p.Name.Text] = p.Tag?.GenericValue;
                Console.WriteLine("Struct");
                DumpValue(pkg, dict, depth + 1);
                return;
            }
            if (v is FName fn) { Console.WriteLine("Name:" + fn.Text); return; }
            if (v is Enum e) { Console.WriteLine("Enum:" + e); return; }
            Console.WriteLine($"{v.GetType().Name}: {v}");
        }

        private static object DumpStructValue(object st)
        {
            if (st == null) return null;
            var dict = new Dictionary<string, object>();
            if (st is FStructFallback sf && sf.Properties != null)
            {
                foreach (var p in sf.Properties)
                    dict[p.Name.Text] = p.Tag?.GenericValue;
                return dict;
            }
            if (st is UObject uo)
            {
                foreach (var kv in ReadProps(uo)) dict[kv.Key] = kv.Value;
                return dict;
            }
            foreach (var f in st.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                dict[f.Name] = f.GetValue(st);
            return dict;
        }

        private static string GroupOf(string relPath)
        {
            const string marker = "/Animations/";
            string p = relPath.Replace('\\', '/');
            int i = p.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return "";
            string rest = p.Substring(i + marker.Length);
            int slash = rest.IndexOf('/');
            return slash >= 0 ? rest.Substring(0, slash) : rest;
        }

        private static List<ClipSpec> ApplyGroupFilter(List<ClipSpec> specs, HashSet<string> groups)
            => specs.Where(s => groups.Contains(GroupOf(s.RelPath))).ToList();

        /// <summary>
        /// 按 Animations 目录批量发现可烘焙的 UEFN 动画资产（默认 Neutral 风格；Relaxed 为同一动作的备用风格，避免重复灌库）。
        /// 只接受 M_ 前缀（含 LookAtPOI_test_）的候选；Montage/BlendSpace/Chooser/PoseSearch 数据资产会在 BakeClip 里自然跳过。
        /// </summary>
        private static List<ClipSpec> DiscoverSpecs(string source, HashSet<string> explicitRel,
            HashSet<string> groupFilter, string styles, HashSet<string> usedNames)
        {
            const string RootRel = "Characters/UEFN_Mannequin/Animations";
            string rootAbs = Path.Combine(source, RootRel.Replace('/', Path.DirectorySeparatorChar));
            var list = new List<ClipSpec>();
            if (!Directory.Exists(rootAbs))
                return list;

            bool includeNeutral = true, includeRelaxed = false;
            if (!string.IsNullOrEmpty(styles))
            {
                var toks = styles.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim().ToLowerInvariant()).ToHashSet();
                if (toks.Contains("all")) { includeNeutral = true; includeRelaxed = true; }
                else
                {
                    includeNeutral = toks.Contains("neutral");
                    includeRelaxed = toks.Contains("relaxed");
                }
            }

            foreach (var file in Directory.EnumerateFiles(rootAbs, "*.uasset", SearchOption.AllDirectories))
            {
                string relFromRoot = Path.GetRelativePath(rootAbs, file).Replace('\\', '/');
                string top = relFromRoot.Split('/')[0];
                if (top.Equals("MotionMatchingData", StringComparison.OrdinalIgnoreCase) ||
                    top.Equals("ExperimentalStateMachineData", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (groupFilter != null && !groupFilter.Contains(top))
                    continue;

                string name = Path.GetFileNameWithoutExtension(file);
                if (!name.StartsWith("M_", StringComparison.OrdinalIgnoreCase) &&
                    !name.StartsWith("LookAtPOI_test", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (name.IndexOf("Montage", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.StartsWith("AM_", StringComparison.OrdinalIgnoreCase))
                    continue;
                bool relaxed = name.IndexOf("Relaxed", StringComparison.OrdinalIgnoreCase) >= 0
                    || relFromRoot.IndexOf("Relaxed", StringComparison.OrdinalIgnoreCase) >= 0;
                // Shove/Tackle/Takedown 交互资产只提供 Relaxed 风格序列，Interactions 组必须放行 Relaxed，否则交互库为空。
                bool isInteractionGroup = top.Equals("Interactions", StringComparison.OrdinalIgnoreCase);
                if (relaxed && !includeRelaxed && !isInteractionGroup) continue;
                if (!relaxed && !includeNeutral) continue;

                var tag = ClassifyClip(top, name);
                if (!tag.HasValue) continue;

                string rel = RootRel + "/" + relFromRoot;
                if (explicitRel.Contains(rel)) continue;

                string nameOverride = null;
                if (!usedNames.Add(name))
                {
                    int k = 2;
                    while (!usedNames.Add(name + "_" + k)) k++;
                    nameOverride = name + "_" + k;
                }
                list.Add(new ClipSpec { RelPath = rel, Tag = tag.Value, NameOverride = nameOverride });
            }
            list.Sort((a, b) => string.CompareOrdinal(a.RelPath, b.RelPath));
            return list;
        }

        private static ClipTag? ClassifyClip(string top, string name)
        {
            string n = name.ToLowerInvariant();
            if (n.Contains("additive")) return ClipTag.Pose;
            // 目录级分类优先于名字里的 crouch：LookAtPOI 目录里的 `M_LookAtPOI_test_crouch_loop` 属于 LookAt，
            // AimOffset 目录里有 `M_Neutral_AO_Crouch_*`，都不能因为名字带 crouch 就归进 Crouch。
            if (top.Equals("LookAtPOI", StringComparison.OrdinalIgnoreCase)) return ClipTag.LookAt;
            if (top.Equals("AimOffset", StringComparison.OrdinalIgnoreCase) || n.Contains("_ao_")) return ClipTag.AimOffset;
            bool isCrouch = top.Equals("Crouch", StringComparison.OrdinalIgnoreCase) || n.Contains("_crouch_");
            if (top.Equals("Idle", StringComparison.OrdinalIgnoreCase) && !isCrouch)
                return ClipTag.Ground;
            if (isCrouch) return ClipTag.Crouch;
            if (top.Equals("Walk", StringComparison.OrdinalIgnoreCase) ||
                top.Equals("Run", StringComparison.OrdinalIgnoreCase) ||
                top.Equals("Sprint", StringComparison.OrdinalIgnoreCase))
                return ClipTag.Ground;
            if (top.Equals("Jump", StringComparison.OrdinalIgnoreCase)) return ClipTag.Air;
            if (top.Equals("Traversal", StringComparison.OrdinalIgnoreCase)) return ClipTag.Traversal;
            if (top.Equals("Slide", StringComparison.OrdinalIgnoreCase)) return ClipTag.Slide;
            if (top.Equals("Ragdoll", StringComparison.OrdinalIgnoreCase)) return ClipTag.Ragdoll;
            if (top.Equals("Avoidance", StringComparison.OrdinalIgnoreCase) || n.Contains("avoid")) return ClipTag.Avoidance;
            if (top.Equals("Interactions", StringComparison.OrdinalIgnoreCase) || n.Contains("interaction")) return ClipTag.Interaction;
            if (top.Equals("LookAtPOI", StringComparison.OrdinalIgnoreCase)) return ClipTag.LookAt;
            if (top.Equals("Poses", StringComparison.OrdinalIgnoreCase)) return ClipTag.Pose;
            return null;
        }

        private static List<ClipSpec> BuildSpecs()
        {
            const string Root = @"Characters/UEFN_Mannequin/Animations/";
            var list = new List<ClipSpec>();
            void Add(string rel, ClipTag tag, string nameOverride = null, bool? loopOverride = null)
                => list.Add(new ClipSpec { RelPath = Root + rel, Tag = tag, NameOverride = nameOverride, LoopOverride = loopOverride });

            // ---------- 地面循环：走/跑/冲刺 8 向 ----------
            foreach (var d in new[] { "F", "B", "FL", "FR", "BL", "BR" })
                Add($"Walk/M_Neutral_Walk_Loop_{d}.uasset", ClipTag.Ground);
            foreach (var d in new[] { "F", "B", "FL", "FR", "BL", "BR" })
                Add($"Run/M_Neutral_Run_Loop_{d}.uasset", ClipTag.Ground);
            foreach (var d in new[] { "F", "FL", "FR" })
                Add($"Sprint/M_Neutral_Sprint_Loop_{d}.uasset", ClipTag.Ground);

            // ---------- 待机（原地转身 Turn 剪辑带 root 旋转且运行时无转身状态，未收录） ----------
            Add("Idle/M_Neutral_Stand_Idle_Loop.uasset", ClipTag.Ground);

            // ---------- 起步 / 停步 / 步态过渡 ----------
            Add("Walk/M_Neutral_Walk_Start_F_Lfoot.uasset", ClipTag.Ground);
            Add("Walk/M_Neutral_Walk_Start_F_Rfoot.uasset", ClipTag.Ground);
            Add("Walk/M_Neutral_Walk_Stop_F_Lfoot.uasset", ClipTag.Ground);
            Add("Walk/M_Neutral_Walk_Stop_F_Rfoot.uasset", ClipTag.Ground);
            Add("Run/M_Neutral_Run_Start_F_Lfoot.uasset", ClipTag.Ground);
            Add("Run/M_Neutral_Run_Start_F_Rfoot.uasset", ClipTag.Ground);
            Add("Run/M_Neutral_Run_Stop_F_Lfoot.uasset", ClipTag.Ground);
            Add("Run/M_Neutral_Run_Stop_F_Rfoot.uasset", ClipTag.Ground);
            Add("Sprint/M_Neutral_Sprint_Start_F_Lfoot.uasset", ClipTag.Ground);
            Add("Sprint/M_Neutral_Sprint_Start_F_Rfoot.uasset", ClipTag.Ground);
            Add("Sprint/M_Neutral_Sprint_Stop_F_Lfoot.uasset", ClipTag.Ground);
            Add("Sprint/M_Neutral_Sprint_Stop_F_Rfoot.uasset", ClipTag.Ground);
            Add("Walk/M_Neutral_Transition_Run_to_Walk_Lfoot.uasset", ClipTag.Ground);
            Add("Run/M_Neutral_Transition_Walk_to_Run_Lfoot.uasset", ClipTag.Ground);

            // ---------- 空中：起跳 / 下落循环 / 落地（运行时按名字找 JumpLoop/FallLoop/Land_*） ----------
            Add("Jump/M_Neutral_Jump_Loop_Fall.uasset", ClipTag.Air, "GASP_FallLoop");
            Add("Jump/M_Neutral_Jump_F_Start_Stand_Lfoot.uasset", ClipTag.Air, "GASP_JumpLoop");
            Add("Jump/M_Neutral_Jump_F_Land_Stand_Light_Lfoot.uasset", ClipTag.Air, "GASP_Land_Light");
            Add("Jump/M_Neutral_Jump_F_Land_Stand_Heavy_Lfoot.uasset", ClipTag.Air, "GASP_Land_Heavy");

            // ---------- 翻越（按运行时选库 token 规范化：Mantle_1m_LH/RH、Mantle_2m） ----------
            Add("Traversal/Mantle/M_Neutral_Traversal_Mantle_1_0_stand_F_Lfoot.uasset", ClipTag.Traversal, "GASP_Mantle_1m_LH");
            Add("Traversal/Mantle/M_Neutral_Traversal_Mantle_1_0_stand_F_Rfoot.uasset", ClipTag.Traversal, "GASP_Mantle_1m_RH");
            Add("Traversal/Climb/M_Neutral_Traversal_Climb_Start_2_5_stand_F_Lfoot.uasset", ClipTag.Traversal, "GASP_Mantle_2m_LH");
            Add("Traversal/Vault/M_Neutral_Traversal_Vault_1_0_stand_F_Lfoot.uasset", ClipTag.Traversal);
            Add("Traversal/Hurdle/M_Neutral_Traversal_Hurdle_1_0_stand_F_V2_Lfoot.uasset", ClipTag.Traversal);
            Add("Traversal/Hurdle/M_Neutral_Traversal_Hurdle_1_0_stand_F_V2_Rfoot.uasset", ClipTag.Traversal);
            return list;
        }

        // ============================ 数据模型 ============================

        private sealed class BakedChannel
        {
            public string Name;
            public int Flags; // 1=pos 2=rot
        }

        private sealed class BakedClip
        {
            public string Name;
            public string OriginalName;
            public string Path;
            public byte[] Guid = new byte[16];
            public float Length;
            public bool Loop;
            public ClipTag Tag;
            public byte Gait;
            public int FrameCount;
            public List<BakedChannel> Channels = new List<BakedChannel>();
            public float[] Data;
            public int Stride;
            public Dictionary<string, float[]> ScalarCurves = new Dictionary<string, float[]>();
            public float MovedataSpeed;
            public float[] PlantTimes = Array.Empty<float>();
            public byte[] PlantSides = Array.Empty<byte>();

            // 根运动（来自 root 控制曲线，源控制空间：X=左、Y=前、Z=上，厘米与度，均相对首帧）：
            // RootMotionPos 为累计平移（frameCount*3），RootMotionYaw 为累计绕 Z 偏航（frameCount）。
            public float[] RootMotionPos;
            public float[] RootMotionYaw;
            public bool HasRootMotionTranslation;
            public bool HasRootMotionRotation;
        }

        private sealed class MontageSpec
        {
            public string RelPath;
        }

        private sealed class BakedMontageSection
        {
            public string Name;
            public string NextSection;
            public float BeginTime;
            public float Length;
            public string LinkedSequence;
        }

        private sealed class BakedMontageSegment
        {
            public string SlotName;
            public string AnimReference;
            public float AnimStartTime;
            public float AnimEndTime;
            public float StartPos;
            public int LoopingCount;
        }

        private sealed class BakedMontageNotify
        {
            public string Name;
            public string ClassName;
            public string AssetName;
            public float TriggerTime;
            public float Duration;
            public bool IsState;
        }

        private sealed class BakedMontageCurve
        {
            public string Name = "";
            public List<float> Times = new List<float>();
            public List<float> Values = new List<float>();
        }

        private sealed class BakedWarpWindow
        {
            public string TargetName = "";
            public float StartTime;
            public float EndTime;
            public bool IgnoreZ;
            public bool WarpRotation = true;
            public bool WarpTranslation = true;
            public float RotationWeight = 1f;
            public float TranslationWeight = 1f;
            public string BoneName = "";
        }

        private sealed class BakedBlendOutWindow
        {
            public float StartTime;
            public float EndTime;
            public float BlendOutTime;
            public string Profile = "";
            public string Condition = "";
        }

        private sealed class BakedMontage
        {
            public string Name;
            public string Path;
            public float SequenceLength;
            public float BlendInTime;
            public float BlendOutTime;
            public float RateScale = 1f;
            public float BlendOutTriggerTime = -1f;
            public bool AutoBlendOut = true;
            public List<BakedMontageSection> Sections = new List<BakedMontageSection>();
            public List<BakedMontageSegment> Segments = new List<BakedMontageSegment>();
            public List<BakedMontageNotify> Notifies = new List<BakedMontageNotify>();
            public List<BakedMontageCurve> Curves = new List<BakedMontageCurve>();
            public List<BakedWarpWindow> WarpWindows = new List<BakedWarpWindow>();
            public List<BakedBlendOutWindow> BlendOutWindows = new List<BakedBlendOutWindow>();
        }

        // ---------- Traversal 通用 Chooser（CHT_TraversalAnims：Bool/FloatRange/Enum/OutputEnum + 嵌套表） ----------

        private sealed class BakedTrvChooserResult
        {
            public byte Kind; // 0=Asset，1=Nested
            public string Value = "";
        }

        private sealed class BakedTrvChooserCell
        {
            public byte BoolCell; // 0=Any，1=True，2=False
            public float Min, Max;
            public bool NoMin, NoMax;
            public int EnumValue;
            public string EnumName = "";
        }

        private sealed class BakedTrvChooserColumn
        {
            public string DisplayName = "";
            public byte Kind; // 0=Bool，1=FloatRange，2=Enum，3=OutputEnum
            public int ContextIndex;
            public List<BakedTrvChooserCell> Rows = new List<BakedTrvChooserCell>();
        }

        private sealed class BakedTrvChooserTable
        {
            public string Name = "";
            public string Path = "";
            public List<BakedTrvChooserResult> Results = new List<BakedTrvChooserResult>();
            public List<bool> Disabled = new List<bool>();
            public List<BakedTrvChooserColumn> Columns = new List<BakedTrvChooserColumn>();
        }

        // ---------- CHT / PSD / PSIA（UE5 PoseSearch 交互路由与权重数据） ----------

        private sealed class InteractionAssetSpec
        {
            public string RelPath;
            public int Kind; // 0=CHT ChooserTable，1=PSD PoseSearchDatabase，2=PSIA PoseSearchInteractionAsset
        }

        private sealed class BakedChtRow
        {
            public string NameValue = "";
            public float Min;
            public float Max;
            public bool NoMin;
            public bool NoMax;
        }

        private sealed class BakedChtColumn
        {
            public string DisplayName = "";
            public byte Kind; // 0=名称等值（MatchEqual），1=数值区间（Min/Max/NoMin/NoMax）
            public List<BakedChtRow> Rows = new List<BakedChtRow>();
        }

        private sealed class BakedCht
        {
            public string Name = "";
            public string Path = "";
            public List<string> Results = new List<string>();
            public List<BakedChtColumn> Columns = new List<BakedChtColumn>();
        }

        private sealed class BakedPsdAsset
        {
            public string AnimAsset = "";
            public bool UseSingleSample;
            public bool UseGridForSampling;
            public int NumberOfHorizontalSamples;
            public int NumberOfVerticalSamples;
            public float BlendParamX;
            public float BlendParamY;
            public float SamplingRangeMin;
            public float SamplingRangeMax;
            public bool Enabled = true;
            public bool DisableReselection;
            public string MirrorOption = "";
            public uint BranchInId;
        }

        private sealed class BakedPsd
        {
            public string Name = "";
            public string Path = "";
            public string Schema = "";
            public string PoseSearchMode = "";
            public List<BakedPsdAsset> Assets = new List<BakedPsdAsset>();
        }

        private sealed class BakedPsiaItem
        {
            public string Role = "";
            public string Animation = "";
            public float WarpingWeightTranslation;
            public float WarpingWeightRotation;
            public float OriginX, OriginY, OriginZ;
            public float OriginQx, OriginQy, OriginQz, OriginQw = 1f;
        }

        private sealed class BakedPsia
        {
            public string Name = "";
            public string Path = "";
            public float MinimalTranslationWeight;
            public float MinimalRotationWeight;
            public List<BakedPsiaItem> Items = new List<BakedPsiaItem>();
        }

        /// <summary>
        /// 发现 Interaction 目录下的真实 AnimMontage 资产：Bench 的 `*_Montage` 与 Shove/Tackle/Takedown 的 `AM_*`。
        /// 其中 `*__Montage` 是 ObjectRedirector（分镜包装重定向），BakeMontage 会无告警跳过。
        /// </summary>
        private static List<MontageSpec> DiscoverMontageSpecs(string source)
        {
            var list = new List<MontageSpec>();
            // 扫描整个 UEFN_Mannequin/Animations：Interactions（AM_* + Bench *_Montage）、Traversal（Neutral+Relaxed）、Ragdoll 等。
            const string RootRel = "Characters/UEFN_Mannequin/Animations";
            string rootAbs = Path.Combine(source, RootRel.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(rootAbs))
            {
                foreach (var file in Directory.EnumerateFiles(rootAbs, "*.uasset", SearchOption.AllDirectories))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    bool isMontage = name.StartsWith("AM_", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith("_Montage", StringComparison.OrdinalIgnoreCase);
                    if (!isMontage)
                        continue;
                    if (name.StartsWith("M_", StringComparison.OrdinalIgnoreCase) && !name.EndsWith("_Montage", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string relFromRoot = Path.GetRelativePath(rootAbs, file).Replace('\\', '/');
                    list.Add(new MontageSpec { RelPath = RootRel + "/" + relFromRoot });
                }
            }
            list.Sort((a, b) => string.CompareOrdinal(a.RelPath, b.RelPath));
            return list;
        }

        private static object GetStructField(FStructFallback sf, string name)
        {
            if (sf == null || sf.Properties == null)
                return null;
            foreach (var p in sf.Properties)
            {
                if (p.Name.Text == name)
                    return Unwrap(p.Tag?.GenericValue);
            }
            return null;
        }

        private static float GetStructFloat(FStructFallback sf, string name, float fallback)
        {
            var v = GetStructField(sf, name);
            return v == null ? fallback : ToFloat(v);
        }

        private static string GetStructString(FStructFallback sf, string name)
        {
            var v = GetStructField(sf, name);
            return v == null ? null : NameToString(v);
        }

        private static List<FStructFallback> ReadStructArray(object v)
        {
            var list = new List<FStructFallback>();
            var arr = v as UScriptArray;
            if (arr?.Properties == null)
                return list;
            foreach (var item in arr.Properties)
            {
                var entry = UnwrapStruct(item.GenericValue);
                if (entry != null)
                    list.Add(entry);
            }
            return list;
        }

        private static (string className, string assetName) ResolveRefName(IPackage pkg, object v)
        {
            if (v is FScriptStruct fs)
                v = fs.StructType;
            if (v is FPackageIndex pi)
            {
                try
                {
                    var ro = pkg.ResolvePackageIndex(pi);
                    if (ro != null)
                        return (ro.Class?.Name.Text ?? "", NameToString(ro.Name) ?? "");
                }
                catch { }
            }
            return ("", "");
        }

        /// <summary>
        /// 烘焙单个 AnimMontage：提取 SequenceLength / BlendIn / BlendOut / RateScale、
        /// CompositeSections（分段名、下一段、起止时间、链接序列）、SlotAnimTracks（段引用序列、起止/循环）
        /// 以及 Notifies（名称、类名、触发时间 = LinkValue + TriggerTimeOffset、持续时长）。
        /// </summary>
        private static BakedMontage BakeMontage(DefaultFileProvider provider, MontageSpec spec)
        {
            string rel = spec.RelPath.Replace('\\', '/');
            var pkg = provider.LoadPackage(rel);
            UObject montageObj = null;
            for (int i = 1; i <= pkg.ExportMapLength; i++)
            {
                var ro = pkg.ResolvePackageIndex(new FPackageIndex(pkg, i));
                if (ro == null) continue;
                string cls = ro.Class?.Name.Text ?? "";
                if (cls == "AnimMontage")
                {
                    montageObj = ro.Load();
                    break;
                }
            }
            if (montageObj == null)
                return null; // ObjectRedirector / 无 Montage 导出

            var props = ReadProps(montageObj);
            var montage = new BakedMontage
            {
                Name = Path.GetFileNameWithoutExtension(spec.RelPath),
                Path = rel,
                SequenceLength = props.TryGetValue("SequenceLength", out var lenObj) ? ToFloat(lenObj) : 0f,
                RateScale = props.TryGetValue("RateScale", out var rateObj) ? ToFloat(rateObj) : 1f,
            };
            if (montage.RateScale <= 0f)
                montage.RateScale = 1f;
            if (props.TryGetValue("BlendIn", out var blendInObj))
                montage.BlendInTime = GetStructFloat(UnwrapStruct(blendInObj), "BlendTime", 0f);
            if (props.TryGetValue("BlendOut", out var blendOutObj))
                montage.BlendOutTime = GetStructFloat(UnwrapStruct(blendOutObj), "BlendTime", 0f);

            if (props.TryGetValue("CompositeSections", out var sectionsObj))
            {
                foreach (var sf in ReadStructArray(sectionsObj))
                {
                    var linked = ResolveRefName(pkg, GetStructField(sf, "LinkedSequence"));
                    string next = GetStructString(sf, "NextSectionName");
                    if (string.Equals(next, "None", StringComparison.OrdinalIgnoreCase))
                        next = "";
                    montage.Sections.Add(new BakedMontageSection
                    {
                        Name = GetStructString(sf, "SectionName") ?? "",
                        NextSection = next ?? "",
                        BeginTime = GetStructFloat(sf, "SegmentBeginTime", 0f),
                        Length = GetStructFloat(sf, "SegmentLength", 0f),
                        LinkedSequence = linked.assetName,
                    });
                }
            }

            if (props.TryGetValue("SlotAnimTracks", out var tracksObj))
            {
                foreach (var track in ReadStructArray(tracksObj))
                {
                    string slot = GetStructString(track, "SlotName") ?? "";
                    var animTrack = UnwrapStruct(GetStructField(track, "AnimTrack"));
                    if (animTrack == null)
                        continue;
                    foreach (var seg in ReadStructArray(GetStructField(animTrack, "AnimSegments")))
                    {
                        var animRef = ResolveRefName(pkg, GetStructField(seg, "AnimReference"));
                        montage.Segments.Add(new BakedMontageSegment
                        {
                            SlotName = slot,
                            AnimReference = animRef.assetName,
                            AnimStartTime = GetStructFloat(seg, "AnimStartTime", 0f),
                            AnimEndTime = GetStructFloat(seg, "AnimEndTime", 0f),
                            StartPos = GetStructFloat(seg, "StartPos", 0f),
                            LoopingCount = (int)GetStructFloat(seg, "LoopingCount", 1f),
                        });
                    }
                }
            }

            if (props.TryGetValue("Notifies", out var notifiesObj))
            {
                foreach (var nf in ReadStructArray(notifiesObj))
                {
                    string notifyName = GetStructString(nf, "NotifyName") ?? "";
                    float linkValue = GetStructFloat(nf, "LinkValue", 0f);
                    float triggerOffset = GetStructFloat(nf, "TriggerTimeOffset", 0f);
                    float duration = GetStructFloat(nf, "Duration", 0f);
                    var notifyRef = ResolveRefName(pkg, GetStructField(nf, "Notify"));
                    var stateRef = ResolveRefName(pkg, GetStructField(nf, "NotifyStateClass"));
                    bool hasState = !string.IsNullOrEmpty(stateRef.className) || !string.IsNullOrEmpty(stateRef.assetName);
                    string className = hasState ? stateRef.className : notifyRef.className;
                    string assetName = hasState ? stateRef.assetName : notifyRef.assetName;
                    if (string.IsNullOrEmpty(notifyName))
                        notifyName = className;
                    float triggerTime = Math.Max(0f, linkValue + triggerOffset);
                    montage.Notifies.Add(new BakedMontageNotify
                    {
                        Name = notifyName ?? "",
                        ClassName = className ?? "",
                        AssetName = assetName ?? "",
                        TriggerTime = triggerTime,
                        Duration = Math.Max(0f, duration),
                        IsState = hasState,
                    });

                    // AnimNotifyState_MotionWarping → RootMotionModifier_SkewWarp（WarpTargetName / 骨骼 / 轴向 / 旋转）。
                    var stateObj = ResolveRefObject(pkg, GetStructField(nf, "NotifyStateClass"));
                    if (stateObj != null)
                    {
                        string stateClass = className ?? "";
                        var stateProps = ReadProps(stateObj);
                        if (stateClass.IndexOf("MotionWarping", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            stateProps.ContainsKey("RootMotionModifier"))
                        {
                            UObject modObj = null;
                            if (stateProps.TryGetValue("RootMotionModifier", out var modRef))
                                modObj = ResolveRefObject(pkg, modRef);
                            var modProps = modObj != null ? ReadProps(modObj) : stateProps;
                            string targetName = NameToString(Unwrap(GetPropValue(modProps, "WarpTargetName"))) ?? "";
                            targetName = targetName.Replace("Name:", "").Trim();
                            string boneName = NameToString(Unwrap(GetPropValue(modProps, "WarpPointAnimBoneName"))) ?? "";
                            var ww = new BakedWarpWindow
                            {
                                TargetName = targetName,
                                StartTime = triggerTime,
                                EndTime = triggerTime + Math.Max(0f, duration),
                                IgnoreZ = ToBool(Unwrap(GetPropValue(modProps, "bIgnoreZAxis"))),
                                WarpRotation = !modProps.ContainsKey("bWarpRotation") || ToBool(Unwrap(GetPropValue(modProps, "bWarpRotation"))),
                                WarpTranslation = !modProps.ContainsKey("bWarpTranslation") || ToBool(Unwrap(GetPropValue(modProps, "bWarpTranslation"))),
                                RotationWeight = modProps.ContainsKey("RotationWeight") ? ToFloat(Unwrap(GetPropValue(modProps, "RotationWeight"))) : 1f,
                                TranslationWeight = modProps.ContainsKey("TranslationWeight") ? ToFloat(Unwrap(GetPropValue(modProps, "TranslationWeight"))) : 1f,
                                BoneName = boneName,
                            };
                            if (!string.IsNullOrEmpty(targetName))
                                montage.WarpWindows.Add(ww);
                        }
                        if (stateProps.ContainsKey("BlendOutCondition") || stateProps.ContainsKey("BlendOutTime") ||
                            stateClass.IndexOf("MontageBlendOut", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            var bow = new BakedBlendOutWindow
                            {
                                StartTime = triggerTime,
                                EndTime = triggerTime + Math.Max(0f, duration),
                                BlendOutTime = stateProps.ContainsKey("BlendOutTime") ? ToFloat(Unwrap(GetPropValue(stateProps, "BlendOutTime"))) : 0.2f,
                                Profile = NameToString(Unwrap(GetPropValue(stateProps, "BlendProfile"))) ?? "",
                                Condition = NameToString(Unwrap(GetPropValue(stateProps, "BlendOutCondition"))) ?? "",
                            };
                            montage.BlendOutWindows.Add(bow);
                        }
                    }
                }
            }
            if (props.TryGetValue("BlendOutTriggerTime", out var botObj))
                montage.BlendOutTriggerTime = ToFloat(Unwrap(botObj));
            if (props.TryGetValue("bEnableAutoBlendOut", out var aboObj))
                montage.AutoBlendOut = ToBool(Unwrap(aboObj));

            // Montage 自身 RawCurveData（MovingTraversal 等）：只统计 Montage 资产曲线，供 JustTraversed 状态/速度判定。
            if (props.TryGetValue("RawCurveData", out var rawCurveObj))
            {
                var rawCurve = UnwrapDeep(rawCurveObj);
                foreach (var entry in ReadObjectArray(GetFieldAny(rawCurve, "FloatCurves")))
                {
                    var curve = new BakedMontageCurve
                    {
                        Name = (NameToString(GetFieldAny(entry, "CurveName")) ?? "").Replace("Name:", "").Trim(),
                    };
                    object fc = GetFieldAny(entry, "FloatCurve");
                    foreach (var k in ReadObjectArray(GetFieldAny(fc, "Keys")))
                    {
                        curve.Times.Add(ReadFieldFloat(UnwrapDeep(k), "Time", 0f));
                        curve.Values.Add(ReadFieldFloat(UnwrapDeep(k), "Value", 0f));
                    }
                    if (curve.Name.Length > 0 && curve.Times.Count > 0)
                        montage.Curves.Add(curve);
                }
            }
            return montage;
        }

        private static object GetPropValue(Dictionary<string, object> props, string key)
        {
            if (props == null || !props.TryGetValue(key, out var v))
                return null;
            return Unwrap(v);
        }

        private static UObject ResolveRefObject(IPackage pkg, object v)
        {
            v = Unwrap(v);
            if (v is FPackageIndex pi)
            {
                try
                {
                    var ro = pkg.ResolvePackageIndex(pi);
                    return ro?.Load();
                }
                catch { }
            }
            return null;
        }

        private static object UnwrapDeep(object v)
        {
            for (int i = 0; i < 4 && v != null; i++)
            {
                if (v is FScriptStruct fs)
                {
                    v = fs.StructType;
                    continue;
                }
                if (v.GetType().Name == "FInstancedStruct")
                {
                    v = GetMember(v, "NonConstIUSturct") ?? GetMember(v, "NonConstStruct");
                    continue;
                }
                break;
            }
            return v;
        }

        /// <summary>通用字段读取：兼容 FStructFallback 与 CUE4Parse 强类型结构体（FRichCurveKey 等）。</summary>
        private static object GetFieldAny(object obj, string name)
        {
            obj = UnwrapDeep(obj);
            if (obj == null)
                return null;
            if (obj is FStructFallback sf)
                return GetStructField(sf, name);
            if (obj is UScriptArray)
                return null;
            var t = obj.GetType();
            var f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f != null)
            {
                try { return Unwrap(f.GetValue(obj)); } catch { }
            }
            var p = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p != null)
            {
                try { return Unwrap(p.GetValue(obj)); } catch { }
            }
            return null;
        }

        private static List<object> ReadObjectArray(object v)
        {
            var list = new List<object>();
            v = UnwrapDeep(v);
            if (v is UScriptArray arr && arr.Properties != null)
            {
                foreach (var item in arr.Properties)
                    list.Add(UnwrapDeep(item.GenericValue));
            }
            return list;
        }

        // ============================ CHT / PSD / PSIA 解析 ============================

        /// <summary>发现 Interactions 目录下真实的 ChooserTable（CHT_）、PoseSearchDatabase（PSD_）与 PSIA 资产，
        /// 外加 Traversal 的 CHT_TraversalAnims（kind=3）与 PSD_Traversal。</summary>
        private static List<InteractionAssetSpec> DiscoverInteractionSpecs(string source)
        {
            const string RootRel = "Characters/UEFN_Mannequin/Animations/Interactions";
            string rootAbs = Path.Combine(source, RootRel.Replace('/', Path.DirectorySeparatorChar));
            var list = new List<InteractionAssetSpec>();
            if (Directory.Exists(rootAbs))
            {
                foreach (var file in Directory.EnumerateFiles(rootAbs, "*.uasset", SearchOption.AllDirectories))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    int kind;
                    if (name.StartsWith("CHT_", StringComparison.OrdinalIgnoreCase)) kind = 0;
                    else if (name.StartsWith("PSD_", StringComparison.OrdinalIgnoreCase)) kind = 1;
                    else if (name.StartsWith("PSIA_", StringComparison.OrdinalIgnoreCase)) kind = 2;
                    else continue;
                    string relFromRoot = Path.GetRelativePath(rootAbs, file).Replace('\\', '/');
                    list.Add(new InteractionAssetSpec { RelPath = RootRel + "/" + relFromRoot, Kind = kind });
                }
            }
            string[] extra =
            {
                "Characters/UEFN_Mannequin/Animations/Traversal/CHT_TraversalAnims.uasset",
                "Characters/UEFN_Mannequin/Animations/MotionMatchingData/Databases/PSD_Traversal.uasset",
            };
            foreach (var rel in extra)
            {
                if (!File.Exists(Path.Combine(source, rel.Replace('/', Path.DirectorySeparatorChar))))
                    continue;
                int kind = rel.IndexOf("CHT_", StringComparison.OrdinalIgnoreCase) >= 0 ? 3 : 1;
                list.Add(new InteractionAssetSpec { RelPath = rel, Kind = kind });
            }
            list.Sort((a, b) => string.CompareOrdinal(a.RelPath, b.RelPath));
            return list;
        }

        /// <summary>
        /// 烘焙 CHT_TraversalAnims（ChooserTable 包，含 Root + 嵌套 Hurdles/Mantles/Vaults）：
        /// 结果表（Asset 或 Nested Chooser 引用）、DisabledRows 与 Bool/FloatRange/Enum/OutputEnum 列。
        /// </summary>
        private static List<BakedTrvChooserTable> BakeTraversalCht(DefaultFileProvider provider, string rel)
        {
            var list = new List<BakedTrvChooserTable>();
            var pkg = provider.LoadPackage(rel);
            for (int i = 1; i <= pkg.ExportMapLength; i++)
            {
                var ro = pkg.ResolvePackageIndex(new FPackageIndex(pkg, i));
                if (ro == null || (ro.Class?.Name.Text ?? "") != "ChooserTable")
                    continue;
                var obj = ro.Load();
                var props = ReadProps(obj);
                var t = new BakedTrvChooserTable
                {
                    Name = NameToString(ro.Name) ?? Path.GetFileNameWithoutExtension(rel),
                    Path = rel,
                };
                object resultsObj = null;
                if (props.TryGetValue("ResultsStructs", out var rsObj)) resultsObj = rsObj;
                else if (props.TryGetValue("CookedResults", out var crObj)) resultsObj = crObj;
                foreach (var item in ReadObjectArray(resultsObj))
                {
                    var entry = UnwrapInst(item) as FStructFallback;
                    if (entry == null) continue;
                    var assetRef = ResolveRefName(pkg, GetStructField(entry, "Asset"));
                    var chooserRef = ResolveRefName(pkg, GetStructField(entry, "Chooser"));
                    if (!string.IsNullOrEmpty(assetRef.assetName))
                        t.Results.Add(new BakedTrvChooserResult { Kind = 0, Value = assetRef.assetName });
                    else if (!string.IsNullOrEmpty(chooserRef.assetName))
                        t.Results.Add(new BakedTrvChooserResult { Kind = 1, Value = chooserRef.assetName });
                    else
                        t.Results.Add(new BakedTrvChooserResult { Kind = 0, Value = "" });
                }
                if (props.TryGetValue("DisabledRows", out var disabledObj))
                {
                    foreach (var d in ReadObjectArray(disabledObj))
                        t.Disabled.Add(ToBool(d));
                }
                foreach (var colItem in ReadObjectArray(props.ContainsKey("ColumnsStructs") ? props["ColumnsStructs"] : null))
                {
                    var colSf = UnwrapInst(colItem) as FStructFallback;
                    if (colSf == null) continue;
                    var inputSf = UnwrapInst(GetStructField(colSf, "InputValue")) as FStructFallback;
                    var bindingSf = inputSf != null ? UnwrapInst(GetStructField(inputSf, "Binding")) as FStructFallback : null;
                    var col = new BakedTrvChooserColumn
                    {
                        DisplayName = bindingSf != null ? (GetStructString(bindingSf, "DisplayName") ?? "") : "",
                        ContextIndex = bindingSf != null ? (int)Math.Round(GetStructFloat(bindingSf, "ContextIndex", 0f)) : 0,
                    };
                    object rowValuesObj = null;
                    if (HasStructField(colSf, "FallbackValue") || col.ContextIndex == 1)
                    {
                        col.Kind = 3;
                        rowValuesObj = GetStructField(colSf, "RowValues");
                        foreach (var rv in ReadObjectArray(rowValuesObj))
                        {
                            var rsf = rv as FStructFallback;
                            col.Rows.Add(new BakedTrvChooserCell
                            {
                                EnumValue = rsf != null ? (int)Math.Round(GetStructFloat(rsf, "Value", 0f)) : 0,
                                EnumName = rsf != null ? (GetStructString(rsf, "ValueName") ?? "") : "",
                            });
                        }
                    }
                    else if (HasStructField(colSf, "RowValuesWithAny"))
                    {
                        col.Kind = 0;
                        foreach (var bv in ReadObjectArray(GetStructField(colSf, "RowValuesWithAny")))
                        {
                            string s = NameToString(bv) ?? "";
                            byte cell = 0;
                            if (s.IndexOf("MatchTrue", StringComparison.OrdinalIgnoreCase) >= 0) cell = 1;
                            else if (s.IndexOf("MatchFalse", StringComparison.OrdinalIgnoreCase) >= 0) cell = 2;
                            col.Rows.Add(new BakedTrvChooserCell { BoolCell = cell });
                        }
                    }
                    else
                    {
                        rowValuesObj = GetStructField(colSf, "RowValues");
                        var rows = ReadObjectArray(rowValuesObj);
                        bool isFloat = false;
                        for (int r = 0; r < rows.Count; r++)
                        {
                            if (rows[r] is FStructFallback rsf && (HasStructField(rsf, "Min") || HasStructField(rsf, "Max")))
                            {
                                isFloat = true;
                                break;
                            }
                        }
                        col.Kind = (byte)(isFloat ? 1 : 2);
                        foreach (var rv in rows)
                        {
                            var rsf = rv as FStructFallback;
                            if (rsf == null) continue;
                            if (isFloat)
                            {
                                col.Rows.Add(new BakedTrvChooserCell
                                {
                                    Min = GetStructFloat(rsf, "Min", 0f),
                                    Max = GetStructFloat(rsf, "Max", 0f),
                                    NoMin = ToBool(GetStructField(rsf, "bNoMin")),
                                    NoMax = ToBool(GetStructField(rsf, "bNoMax")),
                                });
                            }
                            else
                            {
                                col.Rows.Add(new BakedTrvChooserCell
                                {
                                    EnumValue = (int)Math.Round(GetStructFloat(rsf, "Value", 0f)),
                                    EnumName = GetStructString(rsf, "ValueName") ?? "",
                                });
                            }
                        }
                    }
                    t.Columns.Add(col);
                }
                if (t.Results.Count > 0 || t.Columns.Count > 0)
                    list.Add(t);
            }
            return list;
        }

        /// <summary>解包 FInstancedStruct（字段名在 CUE4Parse 里拼作 NonConstIUSturct）并剥离 FScriptStruct 外壳。</summary>
        private static object UnwrapInst(object v)
        {
            for (int i = 0; i < 4 && v != null; i++)
            {
                if (v is FScriptStruct fs)
                {
                    v = fs.StructType;
                    continue;
                }
                if (v.GetType().Name == "FInstancedStruct")
                {
                    v = GetMember(v, "NonConstIUSturct") ?? GetMember(v, "NonConstStruct");
                    continue;
                }
                break;
            }
            return v;
        }

        private static bool HasStructField(FStructFallback sf, string name)
        {
            if (sf == null || sf.Properties == null)
                return false;
            foreach (var p in sf.Properties)
            {
                if (p.Name.Text == name)
                    return true;
            }
            return false;
        }

        /// <summary>枚举文本统一为短名（"EPoseSearchMode::BruteForce" → "BruteForce"）。</summary>
        private static string ShortEnumName(object v)
        {
            string s = NameToString(v) ?? "";
            int i = s.LastIndexOf("::", StringComparison.Ordinal);
            if (i >= 0)
                s = s.Substring(i + 2);
            return s.Trim();
        }

        private static string ResolveRefAssetName(IPackage pkg, object v)
        {
            var r = ResolveRefName(pkg, UnwrapInst(v));
            return r.assetName ?? "";
        }

        private static (float x, float y, float z) ReadVector(object v)
        {
            v = UnwrapInst(v);
            if (v == null)
                return (0f, 0f, 0f);
            if (v is FStructFallback sf)
                return (GetStructFloat(sf, "X", 0f), GetStructFloat(sf, "Y", 0f), GetStructFloat(sf, "Z", 0f));
            return (ReadFieldFloat(v, "X", 0f), ReadFieldFloat(v, "Y", 0f), ReadFieldFloat(v, "Z", 0f));
        }

        private static (float x, float y, float z, float w) ReadQuat(object v)
        {
            v = UnwrapInst(v);
            if (v == null)
                return (0f, 0f, 0f, 1f);
            if (v is FStructFallback sf)
                return (GetStructFloat(sf, "X", 0f), GetStructFloat(sf, "Y", 0f),
                    GetStructFloat(sf, "Z", 0f), GetStructFloat(sf, "W", 1f));
            return (ReadFieldFloat(v, "X", 0f), ReadFieldFloat(v, "Y", 0f),
                ReadFieldFloat(v, "Z", 0f), ReadFieldFloat(v, "W", 1f));
        }

        private static UObject FindExportOfClass(IPackage pkg, string className)
        {
            for (int i = 1; i <= pkg.ExportMapLength; i++)
            {
                var ro = pkg.ResolvePackageIndex(new FPackageIndex(pkg, i));
                if (ro == null) continue;
                if ((ro.Class?.Name.Text ?? "") == className)
                    return ro.Load();
            }
            return null;
        }

        /// <summary>
        /// 烘焙 CHT_CharacterInteractionPSDs（ChooserTable）：结果表（PoseSearchDatabase 引用）+
        /// 判定列（InputValue.Binding.DisplayName + 每行的名称等值/数值区间条件）。
        /// </summary>
        private static BakedCht BakeCht(DefaultFileProvider provider, string rel)
        {
            var pkg = provider.LoadPackage(rel);
            var obj = FindExportOfClass(pkg, "ChooserTable");
            if (obj == null)
                return null;
            var props = ReadProps(obj);
            var cht = new BakedCht
            {
                Name = Path.GetFileNameWithoutExtension(rel),
                Path = rel,
            };
            object resultsObj = null;
            if (props.TryGetValue("ResultsStructs", out var rsObj)) resultsObj = rsObj;
            else if (props.TryGetValue("CookedResults", out var crObj)) resultsObj = crObj;
            if (resultsObj is UScriptArray rarr && rarr.Properties != null)
            {
                foreach (var item in rarr.Properties)
                {
                    var sf = UnwrapInst(item.GenericValue) as FStructFallback;
                    if (sf == null) continue;
                    cht.Results.Add(ResolveRefAssetName(pkg, GetStructField(sf, "Asset")));
                }
            }
            if (props.TryGetValue("ColumnsStructs", out var colsObj) && colsObj is UScriptArray carr && carr.Properties != null)
            {
                foreach (var colItem in carr.Properties)
                {
                    var colSf = UnwrapInst(colItem.GenericValue) as FStructFallback;
                    if (colSf == null) continue;
                    string display = "";
                    var inputSf = UnwrapInst(GetStructField(colSf, "InputValue")) as FStructFallback;
                    var bindingSf = inputSf != null ? UnwrapInst(GetStructField(inputSf, "Binding")) as FStructFallback : null;
                    if (bindingSf != null)
                        display = GetStructString(bindingSf, "DisplayName") ?? "";
                    var col = new BakedChtColumn { DisplayName = display };
                    if (GetStructField(colSf, "RowValues") is UScriptArray rows && rows.Properties != null)
                    {
                        foreach (var rowItem in rows.Properties)
                        {
                            var rowSf = UnwrapInst(rowItem.GenericValue) as FStructFallback;
                            var row = new BakedChtRow();
                            if (rowSf != null)
                            {
                                if (HasStructField(rowSf, "Min") || HasStructField(rowSf, "Max") ||
                                    HasStructField(rowSf, "bNoMin") || HasStructField(rowSf, "bNoMax"))
                                {
                                    col.Kind = 1;
                                    row.Min = GetStructFloat(rowSf, "Min", 0f);
                                    row.Max = GetStructFloat(rowSf, "Max", 0f);
                                    row.NoMin = ToBool(GetStructField(rowSf, "bNoMin"));
                                    row.NoMax = ToBool(GetStructField(rowSf, "bNoMax"));
                                }
                                else
                                {
                                    var val = UnwrapInst(GetStructField(rowSf, "Value"));
                                    row.NameValue = val != null ? (NameToString(val) ?? "") : "";
                                }
                            }
                            col.Rows.Add(row);
                        }
                    }
                    cht.Columns.Add(col);
                }
            }
            return cht;
        }

        /// <summary>烘焙 PoseSearchDatabase（PSD）：Schema、模式与 DatabaseAnimationAssets 采样配置表。</summary>
        private static BakedPsd BakePsd(DefaultFileProvider provider, string rel)
        {
            var pkg = provider.LoadPackage(rel);
            var obj = FindExportOfClass(pkg, "PoseSearchDatabase");
            if (obj == null)
                return null;
            var props = ReadProps(obj);
            var psd = new BakedPsd
            {
                Name = Path.GetFileNameWithoutExtension(rel),
                Path = rel,
            };
            if (props.TryGetValue("Schema", out var schemaObj))
                psd.Schema = ResolveRefAssetName(pkg, schemaObj);
            if (props.TryGetValue("PoseSearchMode", out var modeObj))
                psd.PoseSearchMode = ShortEnumName(UnwrapInst(modeObj));
            if (props.TryGetValue("DatabaseAnimationAssets", out var daObj) && daObj is UScriptArray arr && arr.Properties != null)
            {
                foreach (var item in arr.Properties)
                {
                    var sf = UnwrapInst(item.GenericValue) as FStructFallback;
                    if (sf == null) continue;
                    var a = new BakedPsdAsset
                    {
                        AnimAsset = ResolveRefAssetName(pkg, GetStructField(sf, "AnimAsset")),
                        UseSingleSample = ToBool(GetStructField(sf, "bUseSingleSample")),
                        UseGridForSampling = ToBool(GetStructField(sf, "bUseGridForSampling")),
                        NumberOfHorizontalSamples = (int)Math.Round(GetStructFloat(sf, "NumberOfHorizontalSamples", 0f)),
                        NumberOfVerticalSamples = (int)Math.Round(GetStructFloat(sf, "NumberOfVerticalSamples", 0f)),
                        BlendParamX = GetStructFloat(sf, "BlendParamX", 0f),
                        BlendParamY = GetStructFloat(sf, "BlendParamY", 0f),
                        Enabled = ToBool(GetStructField(sf, "bEnabled")),
                        DisableReselection = ToBool(GetStructField(sf, "bDisableReselection")),
                        MirrorOption = ShortEnumName(UnwrapInst(GetStructField(sf, "MirrorOption"))),
                        BranchInId = (uint)Math.Max(0, Math.Round(GetStructFloat(sf, "BranchInId", 0f))),
                    };
                    var rangeSf = UnwrapInst(GetStructField(sf, "SamplingRange")) as FStructFallback;
                    if (rangeSf != null)
                    {
                        a.SamplingRangeMin = GetStructFloat(rangeSf, "Min", 0f);
                        a.SamplingRangeMax = GetStructFloat(rangeSf, "Max", 0f);
                    }
                    psd.Assets.Add(a);
                }
            }
            return psd;
        }

        /// <summary>
        /// 烘焙 PoseSearchInteractionAsset（PSIA）：双角色（Attacker/Victim）的 Montage 引用、
        /// WarpingWeightTranslation/Rotation 权重与 Origin 相对摆放（平移+朝向，源空间）。
        /// </summary>
        private static BakedPsia BakePsia(DefaultFileProvider provider, string rel)
        {
            var pkg = provider.LoadPackage(rel);
            var obj = FindExportOfClass(pkg, "PoseSearchInteractionAsset");
            if (obj == null)
                return null;
            var props = ReadProps(obj);
            var psia = new BakedPsia
            {
                Name = Path.GetFileNameWithoutExtension(rel),
                Path = rel,
                MinimalTranslationWeight = props.TryGetValue("MinimalTranslationWeight", out var mt) ? ToFloat(UnwrapInst(mt)) : 0f,
                MinimalRotationWeight = props.TryGetValue("MinimalRotationWeight", out var mr) ? ToFloat(UnwrapInst(mr)) : 0f,
            };
            if (props.TryGetValue("Items", out var itemsObj) && itemsObj is UScriptArray arr && arr.Properties != null)
            {
                foreach (var item in arr.Properties)
                {
                    var sf = UnwrapInst(item.GenericValue) as FStructFallback;
                    if (sf == null) continue;
                    var it = new BakedPsiaItem
                    {
                        Role = ShortEnumName(UnwrapInst(GetStructField(sf, "Role"))),
                        Animation = ResolveRefAssetName(pkg, GetStructField(sf, "Animation")),
                        WarpingWeightTranslation = GetStructFloat(sf, "WarpingWeightTranslation", 0f),
                        WarpingWeightRotation = GetStructFloat(sf, "WarpingWeightRotation", 0f),
                    };
                    var originSf = UnwrapInst(GetStructField(sf, "Origin")) as FStructFallback;
                    if (originSf != null)
                    {
                        var t = ReadVector(GetStructField(originSf, "Translation"));
                        var q = ReadQuat(GetStructField(originSf, "Rotation"));
                        it.OriginX = t.x; it.OriginY = t.y; it.OriginZ = t.z;
                        it.OriginQx = q.x; it.OriginQy = q.y; it.OriginQz = q.z; it.OriginQw = q.w;
                    }
                    psia.Items.Add(it);
                }
            }
            return psia;
        }

        /// <summary>
        /// 提取 root 控制的根运动：空间平移逐帧相对首帧累计（源控制空间 X=左/Y=前/Z=上，厘米），
        /// 绕 Z 偏航由 root 旋转欧拉曲线转四元数后取偏航并解卷绕（度，相对首帧）。
        /// 原地交互 Montage（如 Shove）没有任何 root 键，结果为空（Has*=false）。
        /// </summary>
        private static void ExtractRootMotion(BakedClip clip, List<ControlCurves> controls)
        {
            ControlCurves root = null;
            for (int i = 0; i < controls.Count; i++)
            {
                if (string.Equals(controls[i].BoneName, "root", StringComparison.OrdinalIgnoreCase))
                {
                    root = controls[i];
                    break;
                }
            }
            if (root == null)
                return;
            int n = clip.FrameCount;
            bool hasTrans = root.Trans0.HasKeys || root.Trans1.HasKeys || root.Trans2.HasKeys;
            if (hasTrans)
            {
                var pos = new float[n * 3];
                float bx = root.Trans0.Sample(0f), by = root.Trans1.Sample(0f), bz = root.Trans2.Sample(0f);
                float maxAbs = 0f;
                for (int f = 0; f < n; f++)
                {
                    float t = f / SampleRate;
                    float x = root.Trans0.Sample(t) - bx;
                    float y = root.Trans1.Sample(t) - by;
                    float z = root.Trans2.Sample(t) - bz;
                    pos[f * 3] = x;
                    pos[f * 3 + 1] = y;
                    pos[f * 3 + 2] = z;
                    maxAbs = Math.Max(maxAbs, Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))));
                }
                if (maxAbs > 0.05f)
                {
                    clip.RootMotionPos = pos;
                    clip.HasRootMotionTranslation = true;
                }
            }
            bool hasRot = root.Rot0.HasKeys || root.Rot1.HasKeys || root.Rot2.HasKeys;
            if (hasRot)
            {
                var qs = SampleRotationQuats(root, n);
                var yaw = new float[n];
                float prevYaw = 0f, unwrapped = 0f, maxAbs = 0f;
                for (int f = 0; f < n; f++)
                {
                    float qx = qs[f].x, qy = qs[f].y, qz = qs[f].z, qw = qs[f].w;
                    float y = (float)(Math.Atan2(2.0 * (qw * qz + qx * qy), 1.0 - 2.0 * (qy * qy + qz * qz)) * 180.0 / Math.PI);
                    if (f == 0)
                    {
                        prevYaw = y;
                        unwrapped = 0f;
                    }
                    else
                    {
                        float d = y - prevYaw;
                        while (d > 180f) d -= 360f;
                        while (d < -180f) d += 360f;
                        unwrapped += d;
                        prevYaw = y;
                    }
                    yaw[f] = unwrapped;
                    maxAbs = Math.Max(maxAbs, Math.Abs(unwrapped));
                }
                if (maxAbs > 0.05f)
                {
                    clip.RootMotionYaw = yaw;
                    clip.HasRootMotionRotation = true;
                }
            }
        }

        // ============================ 烘焙单剪辑 ============================

        private static BakedClip BakeClip(DefaultFileProvider provider, ClipSpec spec, out bool skipped)
        {
            skipped = false;
            string rel = spec.RelPath.Replace('\\', '/');
            var pkg = provider.LoadPackage(rel);

            UObject seqObj = null;
            UObject sectionObj = null;
            bool hasRedirector = false;
            bool hasMontage = false;
            for (int i = 1; i <= pkg.ExportMapLength; i++)
            {
                var ro = pkg.ResolvePackageIndex(new FPackageIndex(pkg, i));
                if (ro == null) continue;
                string cls = ro.Class?.Name.Text ?? "";
                if (cls == "AnimSequence" && seqObj == null) seqObj = ro.Load();
                else if (cls == "MovieSceneControlRigParameterSection" && sectionObj == null) sectionObj = ro.Load();
                else if (cls == "ObjectRedirector") hasRedirector = true;
                else if (cls == "AnimMontage") hasMontage = true;
            }
            if (seqObj == null || sectionObj == null)
            {
                // 参考工程里存在大量 `*_.uasset` 重定向包与纯 Montage 包装包，它们不是可烘焙序列。
                if (hasRedirector || (seqObj == null && hasMontage))
                {
                    skipped = true;
                    return null;
                }
                Console.WriteLine($"[skip] {rel}: 缺少 AnimSequence 或 ControlRig Section");
                return null;
            }

            var seqProps = ReadProps(seqObj);
            seqProps.TryGetValue("SequenceLength", out var lenObj);
            float seqLen = ToFloat(lenObj);
            bool loop = seqProps.TryGetValue("bLoop", out var loopObj) && ToBool(loopObj);
            if (spec.LoopOverride.HasValue)
                loop = spec.LoopOverride.Value;
            if (seqLen <= 0.01f)
            {
                Console.WriteLine($"[skip] {rel}: SequenceLength={seqLen}");
                return null;
            }
            int frameCount = Math.Max(1, (int)Math.Round(seqLen * SampleRate));
            float length = frameCount / SampleRate;

            var secProps = ReadProps(sectionObj);
            secProps.TryGetValue("TransformParameterNamesAndCurves", out var tpcObj);
            secProps.TryGetValue("ScalarParameterNamesAndCurves", out var spcObj);
            var tpc = tpcObj as UScriptArray;
            if (tpc == null || tpc.Properties == null || tpc.Properties.Count == 0)
            {
                Console.WriteLine($"[skip] {rel}: 没有 TransformParameterNamesAndCurves");
                return null;
            }

            // 时间轴换算：TickResolution（默认 30/1，即曲线 key 时间就是 30fps 帧号）
            float tickNumerator = 30f;
            float tickDenominator = 1f;
            if (TryFindMovieSceneTickResolution(sectionObj, out float tn, out float td))
            {
                tickNumerator = tn;
                tickDenominator = td;
            }
            float keyTimeToSeconds = tickDenominator / Math.Max(1e-6f, tickNumerator);

            // 解析全部控制通道
            var controls = new List<ControlCurves>();
            foreach (var item in tpc.Properties)
            {
                var entry = UnwrapStruct(item.GenericValue);
                if (entry == null) continue;
                var cc = ParseControlEntry(entry, keyTimeToSeconds);
                if (cc != null) controls.Add(cc);
            }

            // 生成输出通道：只保留旋转；骨盆额外带平移（转换为旧库约定：up = -Z）
            string assetName = System.IO.Path.GetFileNameWithoutExtension(spec.RelPath);
            var clip = new BakedClip
            {
                Name = string.IsNullOrEmpty(spec.NameOverride) ? assetName : spec.NameOverride,
                OriginalName = assetName,
                Path = rel,
                Guid = Md5(rel),
                Length = length,
                Loop = loop,
                Tag = spec.Tag,
                Gait = assetName.IndexOf("Sprint", StringComparison.OrdinalIgnoreCase) >= 0 ? (byte)3
                     : assetName.IndexOf("Run", StringComparison.OrdinalIgnoreCase) >= 0 ? (byte)2
                     : assetName.IndexOf("Walk", StringComparison.OrdinalIgnoreCase) >= 0 ? (byte)1 : (byte)0,
                FrameCount = frameCount,
            };

            // 计算每个通道的逐帧数据
            var channelFrames = new List<float[]>();
            foreach (var cc in controls)
            {
                string bone = cc.BoneName;
                if (IsHelperControl(bone))
                    continue; // 控制绑定专用辅助骨（武器/挂点/IK），目标骨架没有对应节点
                bool hasRot = cc.Rot0.HasKeys || cc.Rot1.HasKeys || cc.Rot2.HasKeys;
                bool hasTrans = cc.Trans0.HasKeys || cc.Trans1.HasKeys || cc.Trans2.HasKeys;
                bool isPelvis = string.Equals(bone, "pelvis", StringComparison.OrdinalIgnoreCase);
                bool isRoot = string.Equals(bone, "root", StringComparison.OrdinalIgnoreCase);
                // 根位移由 ECS/服务端权威推进，不写入姿态库；根旋转（原地转身剪辑）保留。
                if (!hasRot && !(hasTrans && !isRoot) && !isPelvis)
                    continue;

                int flags = 0;
                if (!isRoot && (hasTrans || isPelvis)) flags |= 1; // position
                if (hasRot) flags |= 2;   // rotation
                if (flags == 0) continue;

                int perFrame = (flags & 1) != 0 ? 3 : 0;
                perFrame += (flags & 2) != 0 ? 4 : 0;
                var values = new float[frameCount * perFrame];

                if ((flags & 1) != 0)
                {
                    // 骨盆平移：GASP 曲线是 Z-up 厘米；旧库约定"上 = -Z"，只改 Z 符号即可被现有重定向消费。
                    for (int f = 0; f < frameCount; f++)
                    {
                        float t = f / SampleRate;
                        int o = f * perFrame;
                        values[o] = cc.Trans0.Sample(t);
                        values[o + 1] = cc.Trans1.Sample(t);
                        values[o + 2] = -cc.Trans2.Sample(t);
                    }
                }
                if ((flags & 2) != 0)
                {
                    int rotOffset = (flags & 1) != 0 ? 3 : 0;
                    var qs = SampleRotationQuats(cc, frameCount);
                    for (int f = 0; f < frameCount; f++)
                    {
                        int o = f * perFrame + rotOffset;
                        var q = qs[f];
                        values[o] = q.x; values[o + 1] = q.y; values[o + 2] = q.z; values[o + 3] = q.w;
                    }
                }
                channelFrames.Add(values);
                clip.Channels.Add(new BakedChannel { Name = bone, Flags = flags });
            }

            if (clip.Channels.Count == 0)
                return null;

            clip.Stride = clip.Channels.Sum(c => ((c.Flags & 1) != 0 ? 3 : 0) + ((c.Flags & 2) != 0 ? 4 : 0));
            clip.Data = new float[frameCount * clip.Stride];
            for (int f = 0; f < frameCount; f++)
            {
                int dst = f * clip.Stride;
                for (int c = 0; c < channelFrames.Count; c++)
                {
                    var src = channelFrames[c];
                    var ch = clip.Channels[c];
                    int cnt = ((ch.Flags & 1) != 0 ? 3 : 0) + ((ch.Flags & 2) != 0 ? 4 : 0);
                    Array.Copy(src, f * cnt, clip.Data, dst, cnt);
                    dst += cnt;
                }
            }

            // 标量曲线（contact_l/r、movedata_speed、enable_warping、phase）：存 JSON 供脚步/速度校验。
            var spc = spcObj as UScriptArray;
            if (spc != null && spc.Properties != null)
            {
                foreach (var item in spc.Properties)
                {
                    var entry = UnwrapStruct(item.GenericValue);
                    if (entry == null) continue;
                    string param = null;
                    object curveObj = null;
                    foreach (var p in entry.Properties)
                    {
                        if (p.Name.Text == "ParameterName") param = NameToString(p.Tag?.GenericValue);
                        else if (p.Name.Text == "ParameterCurve") curveObj = Unwrap(p.Tag?.GenericValue);
                    }
                    if (string.IsNullOrEmpty(param) || curveObj == null) continue;
                    ReadChannel(curveObj, out var times, out var vals);
                    if (times.Count == 0 || vals.Count == 0) continue;
                    // 曲线名统一小写归一（MoveData_Speed / Distance_From_Ledge / DisableLeftFootIK 等都能稳定映射）。
                    string shortName = param.Replace("_CURVE_CONTROL", "").Replace("_CONTROL", "").Trim().ToLowerInvariant();
                    // 标量曲线的时间轴是 240000 ticks/s（实测）：按最大值/时长自适应换算秒。
                    float maxT = times[times.Count - 1];
                    float scale = maxT > 0 ? length / maxT : 0f;
                    if (scale <= 0f) continue;
                    var arr = new float[frameCount];
                    for (int f = 0; f < frameCount; f++)
                        arr[f] = SampleLinear(times, vals, f / SampleRate / scale);
                    clip.ScalarCurves[shortName] = arr;
                    if (shortName == "movedata_speed")
                    {
                        double sum = 0; int cnt = 0;
                        foreach (var v in arr) { if (!float.IsNaN(v) && !float.IsInfinity(v)) { sum += v; cnt++; } }
                        clip.MovedataSpeed = cnt > 0 ? (float)(sum / cnt) : 0f;
                    }
                }
            }
            // 所有类别都提取落脚时刻（contact 曲线普遍存在），供未来 Foley/非地面状态复用。
            ExtractPlants(clip);
            // 根运动（root 控制的空间平移与绕 Z 偏航）单独存入 GASPROOT1，不写入姿态通道。
            ExtractRootMotion(clip, controls);
            return clip;
        }

        private static bool IsHelperControl(string bone)
        {
            if (string.IsNullOrEmpty(bone)) return true;
            if (bone.StartsWith("ik_", StringComparison.OrdinalIgnoreCase)) return true;
            switch (bone.ToLowerInvariant())
            {
                case "weapon_l":
                case "weapon_r":
                case "attach":
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 从 GASP 的 contact_l/contact_r 曲线提取落脚时刻（0→1 上升沿，秒）与左右脚。
        /// GASP 的接触曲线本身就是权威数据，比自己按脚高/速度做启发式检测干净（无抖动、天然左右交替）。
        /// </summary>
        private static void ExtractPlants(BakedClip clip)
        {
            var pairs = new List<(float t, byte side)>();
            for (int side = 0; side < 2; side++)
            {
                if (!clip.ScalarCurves.TryGetValue(side == 0 ? "contact_l" : "contact_r", out var arr) || arr == null || arr.Length == 0)
                    continue;
                int n = arr.Length;
                for (int i = 0; i < n; i++)
                {
                    float cur = arr[i];
                    float prev;
                    if (i > 0) prev = arr[i - 1];
                    else if (clip.Loop) prev = arr[n - 1];
                    else prev = cur; // 非循环剪辑首帧不算一次新的落脚
                    if (prev < 0.5f && cur >= 0.5f)
                        pairs.Add((i / SampleRate, (byte)side));
                }
            }
            pairs.Sort((a, b) => a.t.CompareTo(b.t));
            clip.PlantTimes = pairs.Select(p => p.t).ToArray();
            clip.PlantSides = pairs.Select(p => p.side).ToArray();
        }

        // ============================ 曲线解析 ============================

        private sealed class SimpleCurve
        {
            public List<float> Times = new List<float>();
            public List<float> Values = new List<float>();
            public bool HasKeys => Times.Count > 0 && Values.Count > 0;

            public float Sample(float t)
            {
                if (!HasKeys) return 0f;
                return SampleLinear(Times, Values, t);
            }
        }

        private sealed class ControlCurves
        {
            public string BoneName;
            public SimpleCurve Trans0 = new SimpleCurve(), Trans1 = new SimpleCurve(), Trans2 = new SimpleCurve();
            public SimpleCurve Rot0 = new SimpleCurve(), Rot1 = new SimpleCurve(), Rot2 = new SimpleCurve();
        }

        private static ControlCurves ParseControlEntry(FStructFallback entry, float keyTimeToSeconds)
        {
            string paramName = null;
            var trans = new List<SimpleCurve>();
            var rot = new List<SimpleCurve>();
            foreach (var p in entry.Properties)
            {
                string name = p.Name.Text;
                if (name == "ParameterName")
                {
                    paramName = NameToString(p.Tag?.GenericValue);
                    continue;
                }
                if (name != "Translation" && name != "Rotation") continue;
                var chObj = Unwrap(p.Tag?.GenericValue);
                ReadChannel(chObj, out var times, out var vals);
                var curve = new SimpleCurve();
                for (int i = 0; i < Math.Min(times.Count, vals.Count); i++)
                {
                    // 统一成秒
                    curve.Times.Add(times[i] * keyTimeToSeconds);
                    curve.Values.Add(vals[i]);
                }
                if (name == "Translation") trans.Add(curve); else rot.Add(curve);
            }
            if (string.IsNullOrEmpty(paramName)) return null;
            string bone = paramName;
            if (bone.EndsWith("_CONTROL", StringComparison.OrdinalIgnoreCase))
                bone = bone.Substring(0, bone.Length - "_CONTROL".Length);
            var cc = new ControlCurves { BoneName = bone };
            if (trans.Count > 0) cc.Trans0 = trans[0];
            if (trans.Count > 1) cc.Trans1 = trans[1];
            if (trans.Count > 2) cc.Trans2 = trans[2];
            if (rot.Count > 0) cc.Rot0 = rot[0];
            if (rot.Count > 1) cc.Rot1 = rot[1];
            if (rot.Count > 2) cc.Rot2 = rot[2];
            return cc;
        }

        /// <summary>
        /// GASP ControlRig 的旋转通道是欧拉角（度），实测与旧 ALS 烘焙库同一四元数空间的对应关系：
        ///   q = Rz(-Z) * Ry(Y) * Rx(-X)（X/Z 取反、Y 不变）。
        /// 先逐关键帧转四元数并做半球对齐，再按 30Hz slerp 采样，避免欧拉角在万向锁附近翻支导致插值抽搐。
        /// </summary>
        private static (float x, float y, float z, float w)[] SampleRotationQuats(ControlCurves cc, int frameCount)
        {
            // 合并三条欧拉通道的关键帧时间
            var timeSet = new SortedSet<float>();
            foreach (var sr in new[] { cc.Rot0, cc.Rot1, cc.Rot2 })
                foreach (var t in sr.Times) timeSet.Add(t);
            var unionTimes = new List<float>(timeSet);
            if (unionTimes.Count == 0)
                return Enumerable.Repeat((0f, 0f, 0f, 1f), frameCount).ToArray();

            // 逐关键帧 -> 四元数，保持连续性
            var keyQs = new List<(float t, float x, float y, float z, float w)>(unionTimes.Count);
            (float x, float y, float z, float w)? prev = null;
            foreach (var t in unionTimes)
            {
                float ex = cc.Rot0.HasKeys ? SampleLinear(cc.Rot0.Times, cc.Rot0.Values, t) : 0f;
                float ey = cc.Rot1.HasKeys ? SampleLinear(cc.Rot1.Times, cc.Rot1.Values, t) : 0f;
                float ez = cc.Rot2.HasKeys ? SampleLinear(cc.Rot2.Times, cc.Rot2.Values, t) : 0f;
                var q = EulerToQuat(ex, ey, ez);
                if (prev.HasValue && Dot(prev.Value, q) < 0f)
                    q = (-q.x, -q.y, -q.z, -q.w);
                prev = q;
                keyQs.Add((t, q.x, q.y, q.z, q.w));
            }

            var frames = new (float x, float y, float z, float w)[frameCount];
            int cursor = 0;
            for (int f = 0; f < frameCount; f++)
            {
                float t = f / SampleRate;
                while (cursor + 1 < keyQs.Count && keyQs[cursor + 1].t < t) cursor++;
                if (t <= keyQs[0].t)
                {
                    frames[f] = (keyQs[0].x, keyQs[0].y, keyQs[0].z, keyQs[0].w);
                    continue;
                }
                if (cursor >= keyQs.Count - 1)
                {
                    var last = keyQs[keyQs.Count - 1];
                    frames[f] = (last.x, last.y, last.z, last.w);
                    continue;
                }
                var a = keyQs[cursor];
                var b = keyQs[cursor + 1];
                float span = b.t - a.t;
                float alpha = span > 1e-6f ? Math.Clamp((t - a.t) / span, 0f, 1f) : 0f;
                frames[f] = Slerp((a.x, a.y, a.z, a.w), (b.x, b.y, b.z, b.w), alpha);
            }
            // 帧间半球连续（便于线性平均参考与四元数插值）
            for (int f = 1; f < frameCount; f++)
            {
                if (Dot(frames[f - 1], frames[f]) < 0f)
                    frames[f] = (-frames[f].x, -frames[f].y, -frames[f].z, -frames[f].w);
            }
            return frames;
        }

        private static (float x, float y, float z, float w) EulerToQuat(float xDeg, float yDeg, float zDeg)
        {
            // 实测与 ControlRig 骨骼绑定姿态一致的转换（Z-up 源骨架）：
            // q = Rz(Z) · Ry(-Y) · Rx(-X)。旧版把 Y/Z 符号写反，导致重定向后肢体绕错轴
            //（前进步态变成横向划腿、站立时骨盆与腿部高度关系错位而浮空）。
            var qx = AxisQuat(1f, 0f, 0f, -xDeg);
            var qy = AxisQuat(0f, 1f, 0f, -yDeg);
            var qz = AxisQuat(0f, 0f, 1f, zDeg);
            var q = Mul(qz, Mul(qy, qx));
            float len = (float)Math.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            if (len < 1e-8f) return (0f, 0f, 0f, 1f);
            return (q.x / len, q.y / len, q.z / len, q.w / len);
        }

        private static (float x, float y, float z, float w) AxisQuat(float ax, float ay, float az, float deg)
        {
            double half = deg * Math.PI / 180.0 * 0.5;
            float s = (float)Math.Sin(half);
            return (ax * s, ay * s, az * s, (float)Math.Cos(half));
        }

        private static (float x, float y, float z, float w) Mul((float x, float y, float z, float w) a,
            (float x, float y, float z, float w) b)
        {
            return (
                a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
                a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
                a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
                a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);
        }

        private static float Dot((float x, float y, float z, float w) a, (float x, float y, float z, float w) b)
            => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;

        private static (float x, float y, float z, float w) Slerp((float x, float y, float z, float w) a,
            (float x, float y, float z, float w) b, float t)
        {
            float d = Dot(a, b);
            if (d < 0f) { b = (-b.x, -b.y, -b.z, -b.w); d = -d; }
            if (d > 0.9995f)
            {
                var q = (a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t);
                float len = (float)Math.Sqrt(q.Item1 * q.Item1 + q.Item2 * q.Item2 + q.Item3 * q.Item3 + q.Item4 * q.Item4);
                return (q.Item1 / len, q.Item2 / len, q.Item3 / len, q.Item4 / len);
            }
            float theta = (float)Math.Acos(d);
            float sinTheta = (float)Math.Sin(theta);
            float wa = (float)Math.Sin((1f - t) * theta) / sinTheta;
            float wb = (float)Math.Sin(t * theta) / sinTheta;
            return (a.x * wa + b.x * wb, a.y * wa + b.y * wb, a.z * wa + b.z * wb, a.w * wa + b.w * wb);
        }

        private static float SampleLinear(List<float> times, List<float> vals, float t)
        {
            int n = Math.Min(times.Count, vals.Count);
            if (n == 0) return 0f;
            if (n == 1) return vals[0];
            if (t <= times[0]) return vals[0];
            if (t >= times[n - 1]) return vals[n - 1];
            int lo = 0, hi = n - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (times[mid] <= t) lo = mid; else hi = mid;
            }
            float span = times[hi] - times[lo];
            if (span <= 1e-8f) return vals[lo];
            float a = (t - times[lo]) / span;
            return vals[lo] + (vals[hi] - vals[lo]) * a;
        }

        // ============================ 反射读取 CUE4Parse 对象 ============================

        private static Dictionary<string, object> ReadProps(UObject obj)
        {
            var dict = new Dictionary<string, object>();
            if (obj == null) return dict;
            var props = obj.GetType().GetProperty("Properties", BindingFlags.Public | BindingFlags.Instance)?.GetValue(obj) as IEnumerable;
            if (props == null) return dict;
            foreach (var item in props)
            {
                try
                {
                    var it = item.GetType();
                    object nameObj = it.GetField("Name")?.GetValue(item) ?? it.GetProperty("Name")?.GetValue(item);
                    string name = NameToString(nameObj);
                    if (string.IsNullOrEmpty(name)) continue;
                    object tag = it.GetProperty("Tag")?.GetValue(item) ?? it.GetField("Tag")?.GetValue(item);
                    object gv = tag?.GetType().GetProperty("GenericValue")?.GetValue(tag)
                                ?? tag?.GetType().GetField("GenericValue")?.GetValue(tag);
                    dict[name] = gv;
                }
                catch { }
            }
            return dict;
        }

        private static bool TryFindMovieSceneTickResolution(UObject sectionObj, out float numerator, out float denominator)
        {
            numerator = 30f; denominator = 1f;
            try
            {
                // MovieScene 是 section 的外层导出：顺 Outer 链找带 TickResolution 的对象
                UObject cur = sectionObj;
                for (int depth = 0; depth < 6 && cur != null; depth++)
                {
                    var cp = cur.GetType().GetProperty("Properties", BindingFlags.Public | BindingFlags.Instance)?.GetValue(cur) as IEnumerable;
                    if (cp != null)
                    {
                        foreach (var item in cp)
                        {
                            string n = NameToString(item.GetType().GetField("Name")?.GetValue(item) ?? item.GetType().GetProperty("Name")?.GetValue(item));
                            if (n != "TickResolution") continue;
                            var tag = item.GetType().GetProperty("Tag")?.GetValue(item) ?? item.GetType().GetField("Tag")?.GetValue(item);
                            var gv = tag?.GetType().GetProperty("GenericValue")?.GetValue(tag);
                            gv = Unwrap(gv);
                            float num = ReadFieldFloat(gv, "Numerator", 30f);
                            float den = ReadFieldFloat(gv, "Denominator", 1f);
                            if (num > 0f) { numerator = num; denominator = den > 0f ? den : 1f; return true; }
                        }
                    }
                    UObject outer = null;
                    try { outer = cur.Outer?.Load(); } catch { }
                    if (outer == null || outer == cur) break;
                    cur = outer;
                }
            }
            catch { }
            return false;
        }

        private static float ReadFieldFloat(object obj, string fieldName, float fallback)
        {
            if (obj == null) return fallback;
            var t = obj.GetType();
            var f = t.GetField(fieldName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
            if (f != null) return ToFloat(f.GetValue(obj));
            var p = t.GetProperty(fieldName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
            if (p != null) return ToFloat(p.GetValue(obj));
            return fallback;
        }

        private static object Unwrap(object v)
        {
            if (v == null) return null;
            if (v is FScriptStruct fs) return fs.StructType;
            return v;
        }

        private static FStructFallback UnwrapStruct(object v)
        {
            v = Unwrap(v);
            if (v is FStructFallback sf) return sf;
            if (v is FScriptStruct fs2) return fs2.StructType as FStructFallback;
            return null;
        }

        private static string NameToString(object v)
        {
            if (v == null) return null;
            if (v is string s) return s;
            if (v is FName fn)
            {
                try { return fn.Text; } catch { return fn.ToString(); }
            }
            // FName 可能是结构体包装
            var t = v.GetType();
            var textProp = t.GetProperty("Text") ?? t.GetProperty("Name");
            if (textProp != null)
            {
                try { return textProp.GetValue(v)?.ToString(); } catch { }
            }
            return v.ToString();
        }

        private static void ReadChannel(object chObj, out List<float> times, out List<float> vals)
        {
            times = new List<float>();
            vals = new List<float>();
            if (chObj == null) return;
            var t = chObj.GetType();
            object timesObj = null, valsObj = null;
            var fTimes = t.GetField("Times", BindingFlags.Public | BindingFlags.Instance);
            var fVals = t.GetField("Values", BindingFlags.Public | BindingFlags.Instance);
            if (fTimes != null) timesObj = fTimes.GetValue(chObj);
            if (fVals != null) valsObj = fVals.GetValue(chObj);
            if (timesObj == null || valsObj == null)
            {
                foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
                {
                    object fv = null; try { fv = f.GetValue(chObj); } catch { }
                    if (fv == null || fv is string || !(fv is IEnumerable)) continue;
                    string fn = f.Name.ToLowerInvariant();
                    if (timesObj == null && fn.Contains("time")) timesObj = fv;
                    else if (valsObj == null && (fn.Contains("value"))) valsObj = fv;
                }
            }
            if (timesObj is IEnumerable te)
                foreach (var item in te)
                    times.Add(ExtractNumber(item));
            if (valsObj is IEnumerable ve)
                foreach (var item in ve)
                    vals.Add(ExtractNumber(item));
        }

        private static float ExtractNumber(object item)
        {
            if (item == null) return 0f;
            if (item is float f) return f;
            if (item is double d) return (float)d;
            if (item is int i) return i;
            if (item is long l) return l;
            if (item is uint u) return u;
            var t = item.GetType();
            // 优先 Value
            var valueP = t.GetProperty("Value");
            if (valueP != null && valueP.PropertyType != typeof(object))
            {
                try { return ToFloat(valueP.GetValue(item)); } catch { }
            }
            var valueF = t.GetField("Value", BindingFlags.Public | BindingFlags.Instance);
            if (valueF != null) return ToFloat(valueF.GetValue(item));
            foreach (var pf in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!pf.CanRead || pf.GetIndexParameters().Length != 0) continue;
                if (pf.PropertyType == typeof(float) || pf.PropertyType == typeof(int) || pf.PropertyType == typeof(double))
                {
                    try { return ToFloat(pf.GetValue(item)); } catch { }
                }
            }
            foreach (var ff in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (ff.FieldType == typeof(float) || ff.FieldType == typeof(int) || ff.FieldType == typeof(double))
                {
                    try { return ToFloat(ff.GetValue(item)); } catch { }
                }
            }
            return 0f;
        }

        private static float ToFloat(object v)
        {
            if (v == null) return 0f;
            if (v is float f) return f;
            if (v is double d) return (float)d;
            if (v is int i) return i;
            if (v is long l) return l;
            if (v is uint u) return u;
            if (v is bool b) return b ? 1f : 0f;
            try { return Convert.ToSingle(v); } catch { return 0f; }
        }

        private static bool ToBool(object v)
        {
            if (v == null) return false;
            if (v is bool b) return b;
            try { return Convert.ToBoolean(v); } catch { return false; }
        }

        private static byte[] Md5(string s)
        {
            using var md5 = MD5.Create();
            return md5.ComputeHash(Encoding.UTF8.GetBytes(s));
        }

        // ============================ 写出 bin v1 / json ============================

        private sealed class SourceBindBone
        {
            public string Name;
            public string Parent;
            public float Qx, Qy, Qz, Qw;
            public float Tx, Ty, Tz;
        }

        private static object GetMember(object obj, string name)
        {
            if (obj == null) return null;
            var t = obj.GetType();
            var f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f != null) return f.GetValue(obj);
            var p = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return p != null ? p.GetValue(obj) : null;
        }

        private static string ReadMemberName(object obj)
        {
            var n = GetMember(obj, "Name");
            return NameToString(n) ?? "";
        }

        /// <summary>
        /// 从 UEFN ControlRig 的 RigHierarchy 读出源骨架绑定姿态（局部旋转 + pelvic 高度）。
        /// 轨道曲线记录的是“带源绑定朝向的绝对局部旋转”，重定向必须用同一份绑定姿态当参考，
        /// 否则不同剪辑/全库平均会把参考拉偏（旧实现正是因此导致站立脚踝浮空）。
        /// </summary>
        private static List<SourceBindBone> ReadSourceBind(DefaultFileProvider provider, out float pelvisBindZ)
        {
            pelvisBindZ = 0f;
            const string rel = @"Characters/UEFN_Mannequin/Rigs/CR_UEFN_Mannequin_FullBodyIK.uasset";
            var result = new List<SourceBindBone>();
            try
            {
                var pkg = provider.LoadPackage(rel);
                for (int i = 1; i <= pkg.ExportMapLength; i++)
                {
                    var ro = pkg.ResolvePackageIndex(new FPackageIndex(pkg, i));
                    if (ro == null) continue;
                    string cls = ro.Class?.Name.Text ?? "";
                    if (cls != "RigHierarchy") continue;
                    var obj = ro.Load();
                    var elems = GetMember(obj, "Elements") as IList;
                    if (elems == null) continue;
                    foreach (var e in elems)
                    {
                        if (e == null || e.GetType().Name != "FRigBoneElement") continue;
                        string name = ReadMemberName(GetMember(e, "LoadedKey"));
                        if (string.IsNullOrEmpty(name)) continue;
                        string parent = ReadMemberName(GetMember(e, "ParentKey"));
                        var ps = GetMember(e, "PoseStorage");
                        var tr = GetMember(GetMember(GetMember(ps, "Initial"), "Local"), "Transform");
                        if (tr == null) continue;
                        var rot = GetMember(tr, "Rotation");
                        var trans = GetMember(tr, "Translation");
                        if (rot == null) continue;
                        var bone = new SourceBindBone
                        {
                            Name = name,
                            Parent = parent,
                            Qx = ToFloat(GetMember(rot, "X")),
                            Qy = ToFloat(GetMember(rot, "Y")),
                            Qz = ToFloat(GetMember(rot, "Z")),
                            Qw = ToFloat(GetMember(rot, "W")),
                            Tx = trans != null ? ToFloat(GetMember(trans, "X")) : 0f,
                            Ty = trans != null ? ToFloat(GetMember(trans, "Y")) : 0f,
                            Tz = trans != null ? ToFloat(GetMember(trans, "Z")) : 0f,
                        };
                        result.Add(bone);
                        if (string.Equals(name, "pelvis", StringComparison.OrdinalIgnoreCase) && trans != null)
                            pelvisBindZ = ToFloat(GetMember(trans, "Z"));
                    }
                    break;
                }
                Console.WriteLine($"[bind] source bones={result.Count} pelvisBindZ={pelvisBindZ:F2}");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[warn] 读取源骨架绑定姿态失败: " + ex.GetType().Name + ": " + ex.Message);
                result.Clear();
            }
            return result;
        }

        /// <summary>
        /// 交互受害者剪辑的根运动平移是在交互根空间（攻击者朝向）中记录的，PSIA 的 Victim Origin 偏航给出受害者相对该空间的朝向
        /// （F=180°、B=0°、L=-90°、R=+90°）。UE 用 RootMotionRootLock=RefPose 将其还原到角色局部空间；
        /// 这里对累计平移做同样的逆旋转（源控制空间 X=左、Y=前，正偏航=向右转）：x' = x*cos(-yaw) + y*sin(-yaw)，y' = y*cos(-yaw) - x*sin(-yaw)。
        /// </summary>
        private static int CorrectVictimRootMotionByPsia(List<BakedClip> clips, List<BakedMontage> montages, List<BakedPsia> psias)
        {
            if (clips == null || montages == null || psias == null || psias.Count == 0) return 0;
            var clipByName = new Dictionary<string, BakedClip>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in clips)
            {
                if (!c.HasRootMotionTranslation || c.RootMotionPos == null || c.RootMotionPos.Length < 3) continue;
                if (!string.IsNullOrEmpty(c.Name)) clipByName[c.Name] = c;
                if (!string.IsNullOrEmpty(c.OriginalName) && !clipByName.ContainsKey(c.OriginalName)) clipByName[c.OriginalName] = c;
            }
            var montageByName = new Dictionary<string, BakedMontage>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in montages)
                if (!string.IsNullOrEmpty(m.Name)) montageByName[m.Name] = m;
            var fixedClips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var psia in psias)
            {
                if (psia?.Items == null) continue;
                foreach (var it in psia.Items)
                {
                    if (!string.Equals(it.Role, "Victim", StringComparison.OrdinalIgnoreCase)) continue;
                    double yawDeg = Math.Atan2(2.0 * (it.OriginQw * it.OriginQz + it.OriginQx * it.OriginQy),
                        1.0 - 2.0 * (it.OriginQy * it.OriginQy + it.OriginQz * it.OriginQz)) * 180.0 / Math.PI;
                    if (Math.Abs(yawDeg) < 0.5) continue;
                    BakedClip clip = null;
                    if (!string.IsNullOrEmpty(it.Animation) && montageByName.TryGetValue(it.Animation, out var montage))
                    {
                        foreach (var seg in montage.Segments)
                        {
                            if (string.IsNullOrEmpty(seg.AnimReference)) continue;
                            string refName = seg.AnimReference;
                            int slash = refName.LastIndexOf('/');
                            if (slash >= 0) refName = refName.Substring(slash + 1);
                            if (clipByName.TryGetValue(refName, out clip)) break;
                        }
                    }
                    if (clip == null || !fixedClips.Add(clip.Name)) continue;
                    double theta = -yawDeg * Math.PI / 180.0;
                    float cs = (float)Math.Cos(theta), sn = (float)Math.Sin(theta);
                    for (int i = 0; i + 2 < clip.RootMotionPos.Length; i += 3)
                    {
                        float x = clip.RootMotionPos[i];
                        float y = clip.RootMotionPos[i + 1];
                        clip.RootMotionPos[i] = x * cs + y * sn;
                        clip.RootMotionPos[i + 1] = y * cs - x * sn;
                    }
                    if (Verbose)
                        Console.WriteLine($"[interaction-root] {clip.Name,-48} victimOriginYaw={yawDeg,6:F1}");
                }
            }
            return fixedClips.Count;
        }

        private static void WriteBin(string path, List<BakedClip> clips, List<SourceBindBone> sourceBind, float pelvisBindZ,
            List<BakedMontage> montages, List<BakedCht> chts, List<BakedPsd> psds, List<BakedPsia> psias,
            List<BakedTrvChooserTable> trvChts)
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            using var bw = new BinaryWriter(fs, Encoding.UTF8);
            bw.Write(new byte[] { (byte)'G', (byte)'A', (byte)'S', (byte)'P', (byte)'D', (byte)'B', (byte)'1', 0 });
            bw.Write((uint)1);
            bw.Write(SampleRate);
            bw.Write((uint)clips.Count);
            foreach (var c in clips)
            {
                WriteString(bw, c.Name);
                WriteString(bw, c.Path);
                bw.Write(c.Guid, 0, 16);
                bw.Write(c.Length);
                bw.Write(SampleRate);
                byte flags = (byte)((c.Loop ? 1 : 0) | ((int)c.Tag << 1));
                bw.Write(flags);
                bw.Write((uint)c.Channels.Count);
                foreach (var ch in c.Channels)
                {
                    WriteString(bw, ch.Name);
                    bw.Write((byte)ch.Flags);
                }
                bw.Write((uint)c.FrameCount);
                for (int i = 0; i < c.Data.Length; i++)
                    bw.Write(c.Data[i]);
            }

            // 可选元数据尾块（旧运行时读完剪辑即停，会自然忽略；新运行时据此使用 GASP movedata_speed 与接触曲线）。
            bw.Write(Encoding.ASCII.GetBytes("GASPMET1"));
            bw.Write((uint)clips.Count);
            foreach (var c in clips)
            {
                bw.Write(c.MovedataSpeed);
                bw.Write((uint)c.PlantTimes.Length);
                foreach (var t in c.PlantTimes) bw.Write(t);
                foreach (var s in c.PlantSides) bw.Write(s);
            }

            // 源骨架绑定姿态块：重定向参考、逐骨坐标轴对齐与世界轴系推导（GASP 库专有，旧库没有此块则回退旧启发式）。
            // GASPBND2 在 GASPBND1 基础上追加每骨绑定局部平移（x,y,z，源 Z-up 厘米），
            // 运行时用左右髋/头-骨盆/脚尖方向自动推导源→目标世界轴系转换 P，适配任意朝向的目标身体模型。
            if (sourceBind != null && sourceBind.Count > 0)
            {
                bw.Write(Encoding.ASCII.GetBytes("GASPBND2"));
                bw.Write((uint)sourceBind.Count);
                bw.Write(pelvisBindZ);
                foreach (var b in sourceBind)
                {
                    WriteString(bw, b.Name);
                    WriteString(bw, b.Parent ?? "");
                    bw.Write(b.Qx);
                    bw.Write(b.Qy);
                    bw.Write(b.Qz);
                    bw.Write(b.Qw);
                    bw.Write(b.Tx);
                    bw.Write(b.Ty);
                    bw.Write(b.Tz);
                }
            }

            // GASP 接触/IK 开关曲线块（GASPCON1）：contact_l、contact_r、DisableLeftFootIK、DisableRightFootIK、
            // DisablePelvisAdjustment 逐帧标量（30Hz，0..1）。运行时用接触曲线驱动脚部贴地的 Plant/Unplant 权重，
            // 用 Disable*IK 曲线在跳跃/翻越等剪辑里自动放宽对应脚的贴地，避免摆动脚被硬拉到地面。
            string[] curveNames = { "contact_l", "contact_r", "disableleftfootik", "disablerightfootik", "disablepelvisadjustment" };
            bw.Write(Encoding.ASCII.GetBytes("GASPCON1"));
            bw.Write((uint)clips.Count);
            foreach (var c in clips)
            {
                for (int k = 0; k < curveNames.Length; k++)
                {
                    float[] arr = null;
                    c.ScalarCurves.TryGetValue(curveNames[k], out arr);
                    if (arr == null || arr.Length == 0)
                    {
                        bw.Write(0u);
                        continue;
                    }
                    int n = Math.Min(arr.Length, c.FrameCount > 0 ? c.FrameCount : arr.Length);
                    bw.Write((uint)n);
                    for (int i = 0; i < n; i++)
                        bw.Write(arr[i]);
                }
            }

            // 全量标量曲线块（GASPCRV1）：每剪辑写入全部 30Hz 曲线（phase / footspeed_l/r / enable_warping /
            // steeringtargettime / distance_from_ledge / disable_* / 未来新增曲线都能免改格式直接读取）。
            bw.Write(Encoding.ASCII.GetBytes("GASPCRV1"));
            bw.Write((uint)clips.Count);
            foreach (var c in clips)
            {
                var keys = c.ScalarCurves.Keys.Where(k => c.ScalarCurves[k] != null && c.ScalarCurves[k].Length > 0)
                    .OrderBy(k => k, StringComparer.Ordinal).ToList();
                bw.Write((uint)keys.Count);
                foreach (var key in keys)
                {
                    var arr = c.ScalarCurves[key];
                    int n = Math.Min(arr.Length, c.FrameCount > 0 ? c.FrameCount : arr.Length);
                    WriteString(bw, key);
                    bw.Write((uint)n);
                    for (int i = 0; i < n; i++)
                        bw.Write(arr[i]);
                }
            }

            // UE5 GASP 真实 AnimMontage 元数据块（GASPMNT1）：分段、Slot 段引用、混合时长、RateScale 与 Notify。
            // 运行时 GaspAnimationDatabase 解析到 Montages，GaspAnimator 据此做交互混合时长、MotionWarping 窗口、
            // PoseSearchBlockTransition 阻断与 TriggerRagdoll/Foley 等 Notify 派发。
            bw.Write(Encoding.ASCII.GetBytes("GASPMNT1"));
            bw.Write((uint)montages.Count);
            foreach (var m in montages)
            {
                WriteString(bw, m.Name ?? "");
                WriteString(bw, m.Path ?? "");
                bw.Write(m.SequenceLength);
                bw.Write(m.BlendInTime);
                bw.Write(m.BlendOutTime);
                bw.Write(m.RateScale);
                bw.Write((uint)m.Sections.Count);
                foreach (var s in m.Sections)
                {
                    WriteString(bw, s.Name ?? "");
                    WriteString(bw, s.NextSection ?? "");
                    bw.Write(s.BeginTime);
                    bw.Write(s.Length);
                    WriteString(bw, s.LinkedSequence ?? "");
                }
                bw.Write((uint)m.Segments.Count);
                foreach (var g in m.Segments)
                {
                    WriteString(bw, g.SlotName ?? "");
                    WriteString(bw, g.AnimReference ?? "");
                    bw.Write(g.AnimStartTime);
                    bw.Write(g.AnimEndTime);
                    bw.Write(g.StartPos);
                    bw.Write(g.LoopingCount);
                }
                bw.Write((uint)m.Notifies.Count);
                foreach (var nt in m.Notifies)
                {
                    WriteString(bw, nt.Name ?? "");
                    WriteString(bw, nt.ClassName ?? "");
                    WriteString(bw, nt.AssetName ?? "");
                    bw.Write(nt.TriggerTime);
                    bw.Write(nt.Duration);
                    bw.Write((byte)(nt.IsState ? 1 : 0));
                }
            }

            // 根运动块（GASPROOT1）：每剪辑 root 控制的累计平移（源控制空间厘米，相对首帧）与累计偏航（度，相对首帧）。
            // flags 位 0=有平移、位 1=有偏航；无根运动的原地剪辑不占数据空间。
            bw.Write(Encoding.ASCII.GetBytes("GASPROOT1"));
            bw.Write((uint)clips.Count);
            foreach (var c in clips)
            {
                byte rmFlags = 0;
                if (c.HasRootMotionTranslation) rmFlags |= 1;
                if (c.HasRootMotionRotation) rmFlags |= 2;
                bw.Write(rmFlags);
                if ((rmFlags & 1) != 0)
                {
                    for (int i = 0; i < c.FrameCount * 3; i++)
                        bw.Write(c.RootMotionPos[i]);
                }
                if ((rmFlags & 2) != 0)
                {
                    for (int i = 0; i < c.FrameCount; i++)
                        bw.Write(c.RootMotionYaw[i]);
                }
            }

            // 交互路由/权重块（GASPPSD1）：CHT 规则表 + PSD 采样表 + PSIA 角色权重与 Origin 偏移（均为源空间原始值）。
            bw.Write(Encoding.ASCII.GetBytes("GASPPSD1"));
            bw.Write((uint)chts.Count);
            foreach (var c in chts)
            {
                WriteString(bw, c.Name ?? "");
                WriteString(bw, c.Path ?? "");
                bw.Write((uint)c.Results.Count);
                foreach (var r in c.Results)
                    WriteString(bw, r ?? "");
                bw.Write((uint)c.Columns.Count);
                foreach (var col in c.Columns)
                {
                    WriteString(bw, col.DisplayName ?? "");
                    bw.Write(col.Kind);
                    bw.Write((uint)col.Rows.Count);
                    foreach (var row in col.Rows)
                    {
                        WriteString(bw, row.NameValue ?? "");
                        bw.Write(row.Min);
                        bw.Write(row.Max);
                        bw.Write((byte)((row.NoMin ? 1 : 0) | (row.NoMax ? 2 : 0)));
                    }
                }
            }
            bw.Write((uint)psds.Count);
            foreach (var p in psds)
            {
                WriteString(bw, p.Name ?? "");
                WriteString(bw, p.Path ?? "");
                WriteString(bw, p.Schema ?? "");
                WriteString(bw, p.PoseSearchMode ?? "");
                bw.Write((uint)p.Assets.Count);
                foreach (var a in p.Assets)
                {
                    WriteString(bw, a.AnimAsset ?? "");
                    byte af = 0;
                    if (a.UseSingleSample) af |= 1;
                    if (a.UseGridForSampling) af |= 2;
                    if (a.Enabled) af |= 4;
                    if (a.DisableReselection) af |= 8;
                    bw.Write(af);
                    bw.Write(a.NumberOfHorizontalSamples);
                    bw.Write(a.NumberOfVerticalSamples);
                    bw.Write(a.BlendParamX);
                    bw.Write(a.BlendParamY);
                    bw.Write(a.SamplingRangeMin);
                    bw.Write(a.SamplingRangeMax);
                    WriteString(bw, a.MirrorOption ?? "");
                    bw.Write(a.BranchInId);
                }
            }
            bw.Write((uint)psias.Count);
            foreach (var a in psias)
            {
                WriteString(bw, a.Name ?? "");
                WriteString(bw, a.Path ?? "");
                bw.Write(a.MinimalTranslationWeight);
                bw.Write(a.MinimalRotationWeight);
                bw.Write((uint)a.Items.Count);
                foreach (var it in a.Items)
                {
                    WriteString(bw, it.Role ?? "");
                    WriteString(bw, it.Animation ?? "");
                    bw.Write(it.WarpingWeightTranslation);
                    bw.Write(it.WarpingWeightRotation);
                    bw.Write(it.OriginX);
                    bw.Write(it.OriginY);
                    bw.Write(it.OriginZ);
                    bw.Write(it.OriginQx);
                    bw.Write(it.OriginQy);
                    bw.Write(it.OriginQz);
                    bw.Write(it.OriginQw);
                }
            }

            // Traversal 扩展块（GASPTR01）：Montage 曲线/Warp 窗口/BlendOut 窗口 + 通用 Chooser（嵌套表）。
            bw.Write(Encoding.ASCII.GetBytes("GASPTR01"));
            bw.Write((uint)montages.Count);
            foreach (var m in montages)
            {
                WriteString(bw, m.Name ?? "");
                bw.Write(m.BlendOutTriggerTime);
                bw.Write((byte)(m.AutoBlendOut ? 1 : 0));
                bw.Write((uint)m.Curves.Count);
                foreach (var cv in m.Curves)
                {
                    WriteString(bw, cv.Name ?? "");
                    int n = Math.Min(cv.Times.Count, cv.Values.Count);
                    bw.Write((uint)n);
                    for (int i = 0; i < n; i++)
                    {
                        bw.Write(cv.Times[i]);
                        bw.Write(cv.Values[i]);
                    }
                }
                bw.Write((uint)m.WarpWindows.Count);
                foreach (var w in m.WarpWindows)
                {
                    WriteString(bw, w.TargetName ?? "");
                    bw.Write(w.StartTime);
                    bw.Write(w.EndTime);
                    byte wf = 0;
                    if (w.IgnoreZ) wf |= 1;
                    if (w.WarpRotation) wf |= 2;
                    if (w.WarpTranslation) wf |= 4;
                    bw.Write(wf);
                    bw.Write(w.RotationWeight);
                    bw.Write(w.TranslationWeight);
                    WriteString(bw, w.BoneName ?? "");
                }
                bw.Write((uint)m.BlendOutWindows.Count);
                foreach (var bo in m.BlendOutWindows)
                {
                    bw.Write(bo.StartTime);
                    bw.Write(bo.EndTime);
                    bw.Write(bo.BlendOutTime);
                    WriteString(bw, bo.Profile ?? "");
                    WriteString(bw, bo.Condition ?? "");
                }
            }
            bw.Write((uint)trvChts.Count);
            foreach (var t in trvChts)
            {
                WriteString(bw, t.Name ?? "");
                WriteString(bw, t.Path ?? "");
                bw.Write((uint)t.Results.Count);
                foreach (var r in t.Results)
                {
                    bw.Write(r.Kind);
                    WriteString(bw, r.Value ?? "");
                }
                bw.Write((uint)t.Disabled.Count);
                foreach (var d in t.Disabled)
                    bw.Write((byte)(d ? 1 : 0));
                bw.Write((uint)t.Columns.Count);
                foreach (var col in t.Columns)
                {
                    WriteString(bw, col.DisplayName ?? "");
                    bw.Write(col.Kind);
                    bw.Write(col.ContextIndex);
                    bw.Write((uint)col.Rows.Count);
                    foreach (var row in col.Rows)
                    {
                        if (col.Kind == 0)
                        {
                            bw.Write(row.BoolCell);
                        }
                        else if (col.Kind == 1)
                        {
                            bw.Write(row.Min);
                            bw.Write(row.Max);
                            bw.Write((byte)((row.NoMin ? 1 : 0) | (row.NoMax ? 2 : 0)));
                        }
                        else
                        {
                            bw.Write(row.EnumValue);
                            WriteString(bw, row.EnumName ?? "");
                        }
                    }
                }
            }
        }

        private static void WriteString(BinaryWriter bw, string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s ?? "");
            bw.Write((ushort)bytes.Length);
            bw.Write(bytes);
        }

        private static void WriteJson(string path, List<BakedClip> clips, List<BakedMontage> montages,
            List<BakedCht> chts, List<BakedPsd> psds, List<BakedPsia> psias,
            List<BakedTrvChooserTable> trvChts)
        {
            var root = new Dictionary<string, object>
            {
                ["version"] = 1,
                ["sampleRate"] = SampleRate,
                ["source"] = "UE5.9 GameAnimationSample / UEFN_Mannequin (ControlRig curves)",
                ["clips"] = clips.Select(c => new Dictionary<string, object>
                {
                    ["name"] = c.Name,
                    ["original"] = c.OriginalName,
                    ["path"] = c.Path,
                    ["length"] = (double)c.Length,
                    ["frames"] = c.FrameCount,
                    ["channels"] = c.Channels.Count,
                    ["flags"] = (byte)((c.Loop ? 1 : 0) | ((int)c.Tag << 1)),
                    ["loop"] = c.Loop,
                    ["tag"] = (int)c.Tag,
                    ["gait"] = c.Gait,
                    ["movedataSpeed"] = Math.Round(c.MovedataSpeed, 2),
                    ["plantTimes"] = c.PlantTimes.Select(t => Math.Round(t, 3)).ToArray(),
                    ["plantSides"] = c.PlantSides,
                    ["scalars"] = c.ScalarCurves.ToDictionary(kv => kv.Key, kv => kv.Value.Select(v => Math.Round(v, 3)).ToArray()),
                    ["rootMotion"] = new Dictionary<string, object>
                    {
                        ["hasTranslation"] = c.HasRootMotionTranslation,
                        ["hasRotation"] = c.HasRootMotionRotation,
                        ["distance"] = c.HasRootMotionTranslation && c.RootMotionPos != null && c.RootMotionPos.Length >= 3
                            ? Math.Round(Math.Sqrt(
                                Math.Pow(c.RootMotionPos[c.RootMotionPos.Length - 3], 2) +
                                Math.Pow(c.RootMotionPos[c.RootMotionPos.Length - 2], 2) +
                                Math.Pow(c.RootMotionPos[c.RootMotionPos.Length - 1], 2)), 2)
                            : 0.0,
                        ["yaw"] = c.HasRootMotionRotation && c.RootMotionYaw != null && c.RootMotionYaw.Length > 0
                            ? Math.Round(c.RootMotionYaw[c.RootMotionYaw.Length - 1], 2)
                            : 0.0,
                    },
                }).ToList(),
                ["montages"] = montages.Select(m => new Dictionary<string, object>
                {
                    ["name"] = m.Name,
                    ["path"] = m.Path,
                    ["length"] = Math.Round(m.SequenceLength, 4),
                    ["blendIn"] = Math.Round(m.BlendInTime, 4),
                    ["blendOut"] = Math.Round(m.BlendOutTime, 4),
                    ["rateScale"] = Math.Round(m.RateScale, 4),
                    ["sections"] = m.Sections.Select(s => new Dictionary<string, object>
                    {
                        ["name"] = s.Name,
                        ["next"] = s.NextSection,
                        ["begin"] = Math.Round(s.BeginTime, 4),
                        ["length"] = Math.Round(s.Length, 4),
                        ["sequence"] = s.LinkedSequence,
                    }).ToList(),
                    ["segments"] = m.Segments.Select(g => new Dictionary<string, object>
                    {
                        ["slot"] = g.SlotName,
                        ["reference"] = g.AnimReference,
                        ["start"] = Math.Round(g.AnimStartTime, 4),
                        ["end"] = Math.Round(g.AnimEndTime, 4),
                        ["startPos"] = Math.Round(g.StartPos, 4),
                        ["loops"] = g.LoopingCount,
                    }).ToList(),
                    ["notifies"] = m.Notifies.Select(n => new Dictionary<string, object>
                    {
                        ["name"] = n.Name,
                        ["class"] = n.ClassName,
                        ["asset"] = n.AssetName,
                        ["time"] = Math.Round(n.TriggerTime, 4),
                        ["duration"] = Math.Round(n.Duration, 4),
                        ["state"] = n.IsState,
                    }).ToList(),
                    ["curves"] = m.Curves.Select(cv => new Dictionary<string, object>
                    {
                        ["name"] = cv.Name,
                        ["keys"] = cv.Times.Select((tm, i) => new[]
                        {
                            Math.Round(tm, 4),
                            Math.Round(i < cv.Values.Count ? cv.Values[i] : 0f, 4),
                        }).ToList(),
                    }).ToList(),
                    ["warps"] = m.WarpWindows.Select(w => new Dictionary<string, object>
                    {
                        ["target"] = w.TargetName,
                        ["start"] = Math.Round(w.StartTime, 4),
                        ["end"] = Math.Round(w.EndTime, 4),
                        ["ignoreZ"] = w.IgnoreZ,
                        ["warpRotation"] = w.WarpRotation,
                        ["warpTranslation"] = w.WarpTranslation,
                        ["rotationWeight"] = Math.Round(w.RotationWeight, 3),
                        ["translationWeight"] = Math.Round(w.TranslationWeight, 3),
                        ["bone"] = w.BoneName,
                    }).ToList(),
                    ["blendOuts"] = m.BlendOutWindows.Select(bo => new Dictionary<string, object>
                    {
                        ["start"] = Math.Round(bo.StartTime, 4),
                        ["end"] = Math.Round(bo.EndTime, 4),
                        ["time"] = Math.Round(bo.BlendOutTime, 4),
                        ["profile"] = bo.Profile,
                        ["condition"] = bo.Condition,
                    }).ToList(),
                    ["autoBlendOut"] = m.AutoBlendOut,
                    ["blendOutTrigger"] = Math.Round(m.BlendOutTriggerTime, 4),
                }).ToList(),
                ["interactions"] = new Dictionary<string, object>
                {
                    ["cht"] = chts.Select(c => new Dictionary<string, object>
                    {
                        ["name"] = c.Name,
                        ["path"] = c.Path,
                        ["results"] = c.Results,
                        ["columns"] = c.Columns.Select(col => new Dictionary<string, object>
                        {
                            ["display"] = col.DisplayName,
                            ["kind"] = col.Kind == 0 ? "NameEqual" : "Range",
                            ["rows"] = col.Rows.Select(r => col.Kind == 0
                                ? (object)new Dictionary<string, object> { ["value"] = r.NameValue }
                                : new Dictionary<string, object>
                                {
                                    ["min"] = Math.Round(r.Min, 2),
                                    ["max"] = Math.Round(r.Max, 2),
                                    ["noMin"] = r.NoMin,
                                    ["noMax"] = r.NoMax,
                                }).ToList(),
                        }).ToList(),
                    }).ToList(),
                    ["psd"] = psds.Select(p => new Dictionary<string, object>
                    {
                        ["name"] = p.Name,
                        ["schema"] = p.Schema,
                        ["mode"] = p.PoseSearchMode,
                        ["assets"] = p.Assets.Select(a => new Dictionary<string, object>
                        {
                            ["animAsset"] = a.AnimAsset,
                            ["singleSample"] = a.UseSingleSample,
                            ["grid"] = a.UseGridForSampling,
                            ["horizontalSamples"] = a.NumberOfHorizontalSamples,
                            ["verticalSamples"] = a.NumberOfVerticalSamples,
                            ["blendParamX"] = Math.Round(a.BlendParamX, 3),
                            ["blendParamY"] = Math.Round(a.BlendParamY, 3),
                            ["samplingRangeMin"] = Math.Round(a.SamplingRangeMin, 3),
                            ["samplingRangeMax"] = Math.Round(a.SamplingRangeMax, 3),
                            ["enabled"] = a.Enabled,
                            ["disableReselection"] = a.DisableReselection,
                            ["mirror"] = a.MirrorOption,
                            ["branchInId"] = a.BranchInId,
                        }).ToList(),
                    }).ToList(),
                    ["psia"] = psias.Select(a => new Dictionary<string, object>
                    {
                        ["name"] = a.Name,
                        ["minimalTranslationWeight"] = Math.Round(a.MinimalTranslationWeight, 3),
                        ["minimalRotationWeight"] = Math.Round(a.MinimalRotationWeight, 3),
                        ["items"] = a.Items.Select(it => new Dictionary<string, object>
                        {
                            ["role"] = it.Role,
                            ["animation"] = it.Animation,
                            ["warpWeightTranslation"] = Math.Round(it.WarpingWeightTranslation, 3),
                            ["warpWeightRotation"] = Math.Round(it.WarpingWeightRotation, 3),
                            ["originTranslation"] = new[] { Math.Round(it.OriginX, 2), Math.Round(it.OriginY, 2), Math.Round(it.OriginZ, 2) },
                            ["originRotation"] = new[] { Math.Round(it.OriginQx, 3), Math.Round(it.OriginQy, 3), Math.Round(it.OriginQz, 3), Math.Round(it.OriginQw, 3) },
                        }).ToList(),
                    }).ToList(),
                },
                ["traversal"] = new Dictionary<string, object>
                {
                    ["cht"] = trvChts.Select(t => new Dictionary<string, object>
                    {
                        ["name"] = t.Name,
                        ["path"] = t.Path,
                        ["results"] = t.Results.Select(r => new Dictionary<string, object>
                        {
                            ["kind"] = r.Kind == 1 ? "nested" : "asset",
                            ["value"] = r.Value,
                        }).ToList(),
                        ["disabled"] = t.Disabled,
                        ["columns"] = t.Columns.Select(col => new Dictionary<string, object>
                        {
                            ["display"] = col.DisplayName,
                            ["kind"] = col.Kind == 0 ? "Bool" : (col.Kind == 1 ? "FloatRange" : (col.Kind == 2 ? "Enum" : "OutputEnum")),
                            ["context"] = col.ContextIndex,
                            ["rows"] = col.Rows.Select(row => col.Kind == 0
                                ? (object)new Dictionary<string, object> { ["cell"] = row.BoolCell == 1 ? "True" : (row.BoolCell == 2 ? "False" : "Any") }
                                : (col.Kind == 1
                                    ? (object)new Dictionary<string, object>
                                    {
                                        ["min"] = Math.Round(row.Min, 2),
                                        ["max"] = Math.Round(row.Max, 2),
                                        ["noMin"] = row.NoMin,
                                        ["noMax"] = row.NoMax,
                                    }
                                    : new Dictionary<string, object> { ["value"] = row.EnumValue, ["name"] = row.EnumName })).ToList(),
                        }).ToList(),
                    }).ToList(),
                },
            };
            var opts = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            File.WriteAllText(path, JsonSerializer.Serialize(root, opts));
        }
    }
}
