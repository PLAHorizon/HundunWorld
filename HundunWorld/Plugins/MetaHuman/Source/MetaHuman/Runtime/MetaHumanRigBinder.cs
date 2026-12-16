using System;
using System.Collections.Generic;
using FlaxEngine;
using MetaHuman;

namespace MetaHuman.Runtime
{
    /// <summary>
    /// 模板与真实 SkinnedModel 之间的对照器：这一层只负责向引擎要名字
    /// （骨骼清单、blendshape 清单、回填用的资产清单），判定全在纯核的 <see cref="MetaHumanBinding"/>。
    ///
    /// 拆成两层是因为「改了数值没反应」这类缺陷都出在名字对不上，
    /// 而名字核对本身不需要引擎——放纯核里才能拿真实 .dna 的名字清单离线跑断言，
    /// 而不是只有一句「它编译过了」。
    /// </summary>
    public static class MetaHumanRigBinder
    {
        /// <summary>列出资产的真实骨骼名。</summary>
        public static List<string> AssetBoneNames(SkinnedModel asset)
        {
            List<string> names = new List<string>();
            if (asset == null)
            {
                return names;
            }

            SkeletonNode[] nodes = asset.Nodes;
            for (int i = 0; i < nodes.Length; i++)
            {
                names.Add(nodes[i].Name);
            }

            return names;
        }

        public static HashSet<string> AssetMorphNames(SkinnedModel asset)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.Ordinal);
            if (asset == null)
            {
                return set;
            }

            string[] blendShapes = asset.BlendShapes;
            for (int i = 0; i < blendShapes.Length; i++)
            {
                set.Add(blendShapes[i]);
            }

            return set;
        }

        /// <summary>把若干资产的骨骼名与 morph 名并成两份清单（一个角色由多个网格共同组成）。</summary>
        public static void CollectNames(SkinnedModel[] assets, out HashSet<string> bones, out HashSet<string> morphs, out int usableAssets)
        {
            bones = new HashSet<string>(StringComparer.Ordinal);
            morphs = new HashSet<string>(StringComparer.Ordinal);
            usableAssets = 0;
            if (assets == null)
            {
                return;
            }

            for (int i = 0; i < assets.Length; i++)
            {
                if (assets[i] == null)
                {
                    continue;
                }

                usableAssets++;
                foreach (string bone in AssetBoneNames(assets[i]))
                {
                    bones.Add(bone);
                }

                foreach (string morph in AssetMorphNames(assets[i]))
                {
                    morphs.Add(morph);
                }
            }
        }

        /// <summary>用一个（或多个）模型资产核对模板。</summary>
        public static MetaHumanBindingReport Bind(MetaHumanTemplate template, SkinnedModel[] assets)
        {
            HashSet<string> bones;
            HashSet<string> morphs;
            int usable;
            CollectNames(assets, out bones, out morphs, out usable);

            MetaHumanBindingReport report = MetaHumanBinding.Bind(template, bones, morphs, usable,
                                                                  MorphResolver(morphs));

            // 具体是哪份资产缺 blendshape 只有这一层知道，点名到资产名才有用
            if (assets != null && template != null && template.RequiresBlendShapeImport && morphs.Count == 0)
            {
                for (int i = 0; i < assets.Length; i++)
                {
                    if (assets[i] != null)
                    {
                        report.Notes.Add(MetaHumanAssetUtil.DisplayName(assets[i]) + " 无 blendshape（导入未开 ImportBlendShapes？）");
                    }
                }
            }

            return report;
        }

        /// <summary>
        /// 核账用的**跨族形状解析器**：与写回端共用 <see cref="MetaHumanMorphBridge"/> 与三张表
        /// （.dna 族 morph→GUI、UE 网格族 morph→GUI、warp→形状）。
        /// <para>
        /// 为什么必须在核账这一侧也接上：模板的 morph 名录写的是 .dna 形变族名
        /// （<c>head_wm1_blink_L</c>），资产里是 UE 网格族名（<c>head_lod0_mesh__eye_blink_L</c>），
        /// 按字面比命中的是 0。写回端本来就走桥，所以"画面上能动"与"核账说命中 0"同时成立——
        /// 那种假阴性最容易让人误判成"数据没接入"（2026-12-12 复核即此）。
        /// </para>
        /// <para>表装载在 <see cref="MetaHumanTemplateStore"/>，所以这个委托只能由 Runtime 这一层造。</para>
        /// </summary>
        public static System.Func<string, string> MorphResolver(ICollection<string> assetMorphs)
        {
            if (assetMorphs == null || assetMorphs.Count == 0)
            {
                return null;
            }

            return wanted => MetaHumanMorphBridge.ResolveAssetMorph(wanted, assetMorphs,
                                                                    MetaHuman.Core.MetaHumanTemplateStore.MorphGui,
                                                                    MetaHuman.Core.MetaHumanTemplateStore.UeMorphGui,
                                                                    MetaHuman.Core.MetaHumanTemplateStore.WarpShapes);
        }

        /// <summary>
        /// 把资产里真实存在的 morph 名录回填进模板，并为每个新出现的 morph 生成一根形状滑杆。
        /// 编辑器「扫描资产」用的就是它：模板因此始终描述手上这份资产，而不是一份想象中的资产。
        /// </summary>
        public static int ImportMissingMorphs(MetaHumanTemplate template, SkinnedModel[] assets)
        {
            HashSet<string> bones;
            HashSet<string> morphs;
            int usable;
            CollectNames(assets, out bones, out morphs, out usable);
            return MetaHumanBinding.ImportMissingMorphs(template, morphs);
        }

        /// <summary>把报告写成可读文本，编辑器窗口与日志共用一份格式。</summary>
        public static string Format(string title, MetaHumanBindingReport report)
        {
            return MetaHumanBinding.Format(title, report);
        }
    }
}
