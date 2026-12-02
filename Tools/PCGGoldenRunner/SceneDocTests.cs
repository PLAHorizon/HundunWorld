// PCG 插件 - 场景文档 / 应用计划 / 修订裁决 / 审计 的离屏断言。
//
// 这一批测的是"一份文档该不该落地、落地要做哪几步"——全部是纯数据与纯比较，
// 不碰引擎、不建 Actor、不读文件，所以它们能在这里逐条跑。真正把体积建出来
// 那一半由场景导演负责，只能在活场景里看（PIE 走查清单见审计文档 §8）。

using System;
using System.Collections.Generic;
using FlaxEngine;
using PCG.Graph;
using PCG.Runtime;

using CheckDelegate = PCGGoldenRunner.NodeBehaviourTests.CheckDelegate;

namespace PCGGoldenRunner
{
    internal static class SceneDocTests
    {
        private static CheckDelegate _check;

        private static void check(bool ok, string what, string detail = null) => _check(what, ok, detail);

        internal static void Run(CheckDelegate callback)
        {
            _check = callback;

            RoundTripTests();
            ValidationTests();
            PlanTests();
            RevisionTests();
            AuditTests();
            SignatureCoverageTests();
        }

        // ---- 夹具 ------------------------------------------------------------

        private static string GraphJson(string name) => PCGGraphJson.ToJson(new PCGGraph { Name = name });

        private static PCGSceneArea Area(string id, string graph = "forest") => new PCGSceneArea
        {
            Id = id,
            Graph = graph,
        };

        private static PCGSceneDoc Doc(int revision, params PCGSceneArea[] areas) => new PCGSceneDoc
        {
            Name = "test",
            Revision = revision,
            Areas = areas,
        };

        private static PCGSceneDoc Sealed(PCGSceneDoc doc)
        {
            doc.Seal();
            return doc;
        }

        private static bool Contains(string text, string needle) =>
            text != null && text.IndexOf(needle, StringComparison.Ordinal) >= 0;

        private static string JoinErrors(PCGSceneDoc doc) => string.Join(" | ", doc.Validate());

        // ---- 1. 编解码 -------------------------------------------------------

        private static void RoundTripTests()
        {
            var area = new PCGSceneArea
            {
                Id = "forest_north",
                Graph = "forest",
                Position = new Vector3(100.5f, -2.0f, 30.25f),
                Rotation = new Vector3(0.0f, 45.0f, 0.0f),
                Scale = new Vector3(1.0f, 1.0f, 1.0f),
                VolumeMin = new Vector3(-500.0f, -10.0f, -500.0f),
                VolumeMax = new Vector3(500.0f, 200.0f, 500.0f),
                Seed = 20261202,
                Mode = "Runtime",
                Partition = new PCGScenePartition
                {
                    Enabled = true,
                    CellSize = 250.0f,
                    Padding = 12.0f,
                    WorldVersion = 7,
                    Hierarchical = true,
                    CoarseSize = 1000.0f,
                    Levels = 3,
                    MinCoarsePoints = 2,
                },
                Streaming = new PCGSceneStreaming
                {
                    Enabled = true,
                    Center = new Vector3(1.0f, 0.0f, 2.0f),
                    Radius = 900.0f,
                    KeepRadius = 1200.0f,
                    ChunkSize = 256.0f,
                    Border = 2,
                    CellsPerRequest = 3,
                    MaxViewers = 4,
                },
                Parameters = new[]
                {
                    new PCGSceneParam { Name = "Density", Kind = "Float", Number = 0.6f },
                    new PCGSceneParam { Name = "Sink", Kind = "Bool", Number = 0.0f },
                    new PCGSceneParam { Name = "Tint", Kind = "Vector", Vector = new Vector3(1.0f, 0.5f, 0.25f) },
                },
                Layers = new[]
                {
                    new PCGSceneLayer { Name = "trees", Graph = "trees_dense", SeedOffset = 11, CellSize = 120.0f, Padding = 4.0f },
                },
            };

            var doc = Doc(3, area);
            doc.Graphs = new[] { new PCGSceneGraph { Name = "forest", Json = GraphJson("forest") } };
            doc.Operator = "gm-测试";
            doc.Note = "北谷加厚";
            doc.IssuedAtUtcTicks = 638000000000000000L;
            Sealed(doc);

            string json = PCGSceneDocJson.ToJson(doc);

            check(PCGSceneDocJson.TryParse(json, out var parsed, out string parseError), "文档能往返解析", parseError);
            if (parsed == null)
                return;

            check(parsed.Revision == 3, "修订号往返", parsed.Revision.ToString());
            check(parsed.Operator == "gm-测试", "操作者往返（中文不丢）", parsed.Operator);
            check(parsed.Areas.Length == 1, "区域个数往返", parsed.Areas.Length.ToString());

            var back = parsed.Areas[0];
            check(back.Id == "forest_north", "区域 id 往返", back.Id);
            check(back.Seed == 20261202, "种子往返", back.Seed.ToString());
            check(back.Position.X == 100.5f && back.Position.Y == -2.0f && back.Position.Z == 30.25f,
                  "位置逐分量往返", back.Position.ToString());
            check(back.VolumeMin.Y == -10.0f && back.VolumeMax.Y == 200.0f, "体积上下界往返");
            check(back.Partition.Levels == 3 && back.Partition.MinCoarsePoints == 2, "分区参数往返");
            check(back.Streaming.KeepRadius == 1200.0f && back.Streaming.Border == 2, "流式参数往返");
            check(back.Parameters.Length == 3 && back.Parameters[2].Vector.Z == 0.25f, "带类型的参数往返");
            check(back.Layers.Length == 1 && back.Layers[0].Graph == "trees_dense", "分层往返");

            // 内容的指纹必须逐字相同：它是"要不要重生成"的唯一判据，
            // 一次往返之后判成"变了"会让每次推送都全量重建。
            check(back.ContentSignature() == area.ContentSignature(), "往返后内容指纹不变");

            check(parsed.VerifyChecksum(out string checksumNote), "往返后校验和仍然成立", checksumNote);

            string again = PCGSceneDocJson.ToJson(parsed);
            check(again == json, "同一模型两次序列化逐字相同（校验和才有意义）");
        }

        // ---- 2. 结构校验 -----------------------------------------------------

        private static void ValidationTests()
        {
            var ok = Doc(1, new PCGSceneArea { Id = "a", Graph = "forest" });
            check(ok.Validate().Count == 0, "最小的合法文档通过校验", JoinErrors(ok));

            var tooNew = Doc(1, Area("a"));
            tooNew.Format = PCGSceneDoc.CurrentFormat + 1;
            check(Contains(JoinErrors(tooNew), "只读到"), "更高格式版本被拒并说明上限", JoinErrors(tooNew));

            var noFormat = Doc(1, Area("a"));
            noFormat.Format = 0;
            check(Contains(JoinErrors(noFormat), "格式版本"), "缺格式版本被拒", JoinErrors(noFormat));

            var badRevision = Doc(0, Area("a"));
            check(Contains(JoinErrors(badRevision), "修订号"), "修订号 0 被拒", JoinErrors(badRevision));

            var duplicate = Doc(1, Area("a"), Area("a"));
            check(Contains(JoinErrors(duplicate), "'a'"), "重复 id 被拒并点名", JoinErrors(duplicate));

            var badId = Doc(1, Area("a b"));
            check(Contains(JoinErrors(badId), "非法字符"), "含空格的 id 被拒", JoinErrors(badId));

            var longId = Doc(1, Area(new string('x', 60)));
            check(Contains(JoinErrors(longId), "非法字符"), "过长 id 被拒");

            var inverted = Doc(1, Area("a"));
            inverted.Areas[0].VolumeMax = inverted.Areas[0].VolumeMin;
            check(Contains(JoinErrors(inverted), "上界"), "上界不大于下界被拒", JoinErrors(inverted));

            var flat = Doc(1, Area("a"));
            flat.Areas[0].Scale = new Vector3(1.0f, 0.0f, 1.0f);
            check(Contains(JoinErrors(flat), "Scale"), "零缩放被拒（体积会退化成面）", JoinErrors(flat));

            var nan = Doc(1, Area("a"));
            nan.Areas[0].Position = new Vector3(float.NaN, 0.0f, 0.0f);
            check(Contains(JoinErrors(nan), "非有限数"), "NaN 位置被拒", JoinErrors(nan));

            var zeroCell = Doc(1, Area("a"));
            zeroCell.Areas[0].Partition.Enabled = true;
            zeroCell.Areas[0].Partition.CellSize = 0.0f;
            check(Contains(JoinErrors(zeroCell), "CellSize"), "开了分区但格子为 0 被拒", JoinErrors(zeroCell));

            var streamNoPartition = Doc(1, Area("a"));
            streamNoPartition.Areas[0].Streaming.Enabled = true;
            check(Contains(JoinErrors(streamNoPartition), "分区"), "开流式但没开分区被拒", JoinErrors(streamNoPartition));

            var noHysteresis = Doc(1, Area("a"));
            noHysteresis.Areas[0].Partition.Enabled = true;
            noHysteresis.Areas[0].Streaming.Enabled = true;
            noHysteresis.Areas[0].Streaming.Radius = 1000.0f;
            noHysteresis.Areas[0].Streaming.KeepRadius = 900.0f;
            check(Contains(JoinErrors(noHysteresis), "滞回"), "KeepRadius 不大于 Radius 被拒", JoinErrors(noHysteresis));

            var hierarchy = Doc(1, Area("a"));
            hierarchy.Areas[0].Partition.Hierarchical = true;
            hierarchy.Areas[0].Partition.Levels = 1;
            check(Contains(JoinErrors(hierarchy), "级联"), "级联只有一层被拒", JoinErrors(hierarchy));

            var badMode = Doc(1, Area("a"));
            badMode.Areas[0].Mode = "Baked";
            check(Contains(JoinErrors(badMode), "Mode"), "未知 Mode 被拒", JoinErrors(badMode));

            var noGraph = Doc(1, new PCGSceneArea { Id = "a", Graph = string.Empty });
            check(Contains(JoinErrors(noGraph), "Graph"), "没写图被拒", JoinErrors(noGraph));

            var badParameter = Doc(1, Area("a"));
            badParameter.Areas[0].Parameters = new[] { new PCGSceneParam { Name = "Tint", Kind = "Color", Number = 1.0f } };
            check(Contains(JoinErrors(badParameter), "种类"), "不支持的参数种类被拒", JoinErrors(badParameter));

            var badLayer = Doc(1, Area("a"));
            badLayer.Areas[0].Layers = new[] { new PCGSceneLayer { Name = "l", Graph = "g", CellSize = 0.0f } };
            check(Contains(JoinErrors(badLayer), "CellSize"), "分层格子为 0 被拒", JoinErrors(badLayer));

            var brokenGraph = Doc(1, Area("a"));
            brokenGraph.Graphs = new[] { new PCGSceneGraph { Name = "forest", Json = "{ 这不是 JSON" } };
            check(Contains(JoinErrors(brokenGraph), "解析失败"), "随文档的坏图被拒", JoinErrors(brokenGraph));

            var duplicateGraph = Doc(1, Area("a"));
            duplicateGraph.Graphs = new[]
            {
                new PCGSceneGraph { Name = "forest", Json = GraphJson("a") },
                new PCGSceneGraph { Name = "forest", Json = GraphJson("b") },
            };
            check(Contains(JoinErrors(duplicateGraph), "重复"), "图名重复被拒", JoinErrors(duplicateGraph));

            var missingAreas = new PCGSceneDoc { Name = "x", Revision = 1, Areas = null };
            check(Contains(JoinErrors(missingAreas), "空数组"), "缺 Areas 被拒且说明清空要显式写空数组",
                  JoinErrors(missingAreas));

            var emptyAreas = new PCGSceneDoc { Name = "x", Revision = 1, Areas = Array.Empty<PCGSceneArea>() };
            check(emptyAreas.Validate().Count == 0, "空 Areas 是合法的（= 清空）", JoinErrors(emptyAreas));

            check(!PCGSceneDocJson.TryParse("{ 不是 JSON", out _, out string jsonError), "坏 JSON 在解析层被拒");
            check(Contains(jsonError, "不是合法 JSON"), "坏 JSON 的原因可读", jsonError);

            var withChecksum = Sealed(Doc(1, Area("a")));
            string tampered = PCGSceneDocJson.ToJson(withChecksum).Replace("\"Seed\": 0", "\"Seed\": 99");
            check(PCGSceneDocJson.TryParse(tampered, out var tamperedDoc, out _), "改过内容的文档仍能解析（校验和是另一道闸）");
            if (tamperedDoc != null)
            {
                check(!tamperedDoc.VerifyChecksum(out string mismatch), "改过内容后校验和不成立", mismatch);
                check(Contains(mismatch, "校验和不符"), "校验和不符的原因可读", mismatch);
            }
        }

        // ---- 3. 应用计划 -----------------------------------------------------

        private static void PlanTests()
        {
            var current = Sealed(Doc(1, Area("a"), Area("b")));
            var same = Sealed(Doc(2, Area("a"), Area("b")));

            var plan = PCGScenePlan.Build(current, same, out string error);
            check(plan != null, "一致的两版能算出计划", error);
            check(plan != null && plan.IsEmpty, "内容一致时一步都不做", plan?.Summary());
            check(plan != null && plan.Unchanged == 2, "一致的区域被计为未变", plan?.Unchanged.ToString());

            // 只改文档级字段（修订号/说明/操作者）：不是内容变更，不该重建任何东西。
            var noteOnly = Sealed(Doc(3, Area("a"), Area("b")));
            noteOnly.Note = "只是改了说明";
            noteOnly.Operator = "gm";
            var notePlan = PCGScenePlan.Build(current, noteOnly, out _);
            check(notePlan != null && notePlan.IsEmpty, "只改文档级字段不触发重建", notePlan?.Summary());

            // 区域字段一个字没改，但随文档带的那张图换了内容：这也是一次内容变更。
            // 漏了这条的表现是"GM 推了新图、日志说与当前一致"，两步都自称成功。
            var packSame = Doc(1, Area("a"));
            packSame.Graphs = new[] { new PCGSceneGraph { Name = "forest", Json = GraphJson("forest") } };
            Sealed(packSame);

            var packIdentical = Doc(2, Area("a"));
            packIdentical.Graphs = new[] { new PCGSceneGraph { Name = "forest", Json = GraphJson("forest") } };
            Sealed(packIdentical);

            var identicalPlan = PCGScenePlan.Build(packSame, packIdentical, out _);
            check(identicalPlan != null && identicalPlan.IsEmpty, "同一张图的重发不算变更", identicalPlan?.Summary());

            var packChanged = Doc(2, Area("a"));
            packChanged.Graphs = new[] { new PCGSceneGraph { Name = "forest", Json = GraphJson("forest_denser") } };
            Sealed(packChanged);

            var packPlan = PCGScenePlan.Build(packSame, packChanged, out _);
            check(packPlan != null && packPlan.Steps.Length == 1 &&
                  packPlan.Steps[0].Kind == PCGSceneStepKind.Update,
                  "只改随文档的图也要重生成", packPlan?.Summary());

            string packReasons = packPlan != null && packPlan.Steps.Length == 1
                ? string.Join(",", packPlan.Steps[0].Reasons)
                : "(没有动作)";

            check(packPlan != null && packPlan.Steps.Length == 1 &&
                  Array.IndexOf(packPlan.Steps[0].Reasons, "graph") >= 0,
                  "改图的理由归到 graph", packReasons);

            // 从"靠文件"切换成"随文档带"：内容可能不同，按变更处理（重生成是安全的）。
            var fileOnly = Sealed(Doc(1, Area("a")));
            var packed = Doc(2, Area("a"));
            packed.Graphs = new[] { new PCGSceneGraph { Name = "forest", Json = GraphJson("forest") } };
            Sealed(packed);

            var switchPlan = PCGScenePlan.Build(fileOnly, packed, out _);
            check(switchPlan != null && !switchPlan.IsEmpty, "从文件切到随文档带也算变更", switchPlan?.Summary());

            // 首次落地：全部是新增。
            var first = PCGScenePlan.Build(null, current, out _);
            check(first != null && first.Steps.Length == 2, "首次落地全部是新增", first?.Summary());
            check(first != null && first.Steps[0].Kind == PCGSceneStepKind.Add, "首次落地的动作类型是新增");

            // 增删同时发生：移除排在新增之前。
            var churned = Sealed(Doc(2, Area("b"), Area("c")));
            var churnPlan = PCGScenePlan.Build(current, churned, out _);
            check(churnPlan != null && churnPlan.Steps.Length == 2, "一增一删得到两步", churnPlan?.Summary());
            check(churnPlan != null && churnPlan.Steps[0].Kind == PCGSceneStepKind.Remove &&
                  churnPlan.Steps[0].AreaId == "a", "移除先做（且按 id 排序）", churnPlan?.Steps[0].ToString());
            check(churnPlan != null && churnPlan.Steps[1].Kind == PCGSceneStepKind.Add &&
                  churnPlan.Steps[1].AreaId == "c", "新增按文档顺序在后", churnPlan?.Steps[1].ToString());

            // Enabled = false 等价于移除，但配置留在文档里。
            var disabled = Sealed(Doc(2, new PCGSceneArea { Id = "a", Graph = "forest", Enabled = false }, Area("b")));
            var disabledPlan = PCGScenePlan.Build(current, disabled, out _);
            check(disabledPlan != null && disabledPlan.Steps.Length == 1 &&
                  disabledPlan.Steps[0].Kind == PCGSceneStepKind.Remove, "关掉的区域按移除处理", disabledPlan?.Summary());
            check(disabledPlan != null && disabledPlan.Disabled == 1, "关掉的区域被单独计数");

            // 参数顺序不是内容：调换两行不该重建。
            var withParams = Doc(1, Area("a"));
            withParams.Areas[0].Parameters = new[]
            {
                new PCGSceneParam { Name = "Density", Kind = "Float", Number = 0.5f },
                new PCGSceneParam { Name = "Size", Kind = "Float", Number = 2.0f },
            };

            var swapped = Doc(2, Area("a"));
            swapped.Areas[0].Parameters = new[]
            {
                new PCGSceneParam { Name = "Size", Kind = "Float", Number = 2.0f },
                new PCGSceneParam { Name = "Density", Kind = "Float", Number = 0.5f },
            };

            var swappedPlan = PCGScenePlan.Build(withParams, swapped, out _);
            check(swappedPlan != null && swappedPlan.IsEmpty, "参数顺序调换不算内容变更", swappedPlan?.Summary());

            // 图层顺序是内容（层序号进产出命名），所以调换要重建。
            var layersA = Doc(1, Area("a"));
            layersA.Areas[0].Layers = new[]
            {
                new PCGSceneLayer { Name = "one", Graph = "g1", CellSize = 100.0f },
                new PCGSceneLayer { Name = "two", Graph = "g2", CellSize = 200.0f },
            };

            var layersB = Doc(2, Area("a"));
            layersB.Areas[0].Layers = new[]
            {
                new PCGSceneLayer { Name = "two", Graph = "g2", CellSize = 200.0f },
                new PCGSceneLayer { Name = "one", Graph = "g1", CellSize = 100.0f },
            };

            var layerPlan = PCGScenePlan.Build(layersA, layersB, out _);
            check(layerPlan != null && !layerPlan.IsEmpty, "图层顺序调换要重建", layerPlan?.Summary());

            // 计划是确定的：同样的输入两次得到同样的描述。
            var planA = PCGScenePlan.Build(current, churned, out _);
            var planB = PCGScenePlan.Build(current, churned, out _);
            check(planA != null && planB != null && planA.Detail(99) == planB.Detail(99), "同样的输入得到同样的计划文本");

            // 清空：新文档 Areas 为空，旧的全部移除。
            var emptied = Sealed(new PCGSceneDoc { Name = "test", Revision = 9, Areas = Array.Empty<PCGSceneArea>() });
            var emptyPlan = PCGScenePlan.Build(current, emptied, out _);
            check(emptyPlan != null && emptyPlan.Steps.Length == 2, "空文档清掉全部区域", emptyPlan?.Summary());
            check(emptyPlan != null && emptyPlan.Steps[0].Kind == PCGSceneStepKind.Remove, "清空也是移除动作");

            // 新文档里 id 重复：算不出计划（不是猜一个顺序）。
            var broken = Doc(2, Area("x"), Area("x"));
            check(PCGScenePlan.Build(current, broken, out string brokenError) == null, "重复 id 算不出计划");
            check(Contains(brokenError, "重复"), "重复 id 的原因可读", brokenError);
        }

        // ---- 4. 修订裁决 -----------------------------------------------------

        private static void RevisionTests()
        {
            var v1 = Sealed(Doc(1, Area("a")));
            var v2 = Sealed(Doc(2, Area("a")));

            check(PCGSceneRevisionGate.Evaluate(null, v1, false, out _) == PCGSceneRevisionVerdict.Accept,
                  "首次落地一律接受");
            check(PCGSceneRevisionGate.Evaluate(v1, v2, false, out _) == PCGSceneRevisionVerdict.Accept,
                  "更高的修订被接受");

            var duplicate = Sealed(Doc(1, Area("a")));
            check(PCGSceneRevisionGate.Evaluate(v1, duplicate, false, out string duplicateNote) ==
                  PCGSceneRevisionVerdict.Duplicate, "同修订同内容被判重复");
            check(Contains(duplicateNote, "重复"), "重复推送的原因可读", duplicateNote);

            var sameNumberDifferentBody = Sealed(Doc(1, Area("b")));
            check(PCGSceneRevisionGate.Evaluate(v1, sameNumberDifferentBody, false, out string conflictNote) ==
                  PCGSceneRevisionVerdict.Duplicate, "同修订不同内容也被拒");
            check(Contains(conflictNote, "加一"), "同修订改内容时告诉对方要加一", conflictNote);

            check(PCGSceneRevisionGate.Evaluate(v2, v1, false, out string staleNote) ==
                  PCGSceneRevisionVerdict.Stale, "更旧的修订被拒（不回退）");
            check(Contains(staleNote, "旧"), "旧修订的原因可读", staleNote);

            check(PCGSceneRevisionGate.Evaluate(v2, v1, true, out _) == PCGSceneRevisionVerdict.Forced,
                  "强制时旧修订也放行（回滚要用）");
        }

        // ---- 5. 审计 ---------------------------------------------------------

        private static void AuditTests()
        {
            var log = new PCGSceneAuditLog();

            for (int i = 1; i <= PCGSceneAuditLog.MaxEntries + 5; i++)
            {
                log.Record(new PCGSceneAuditEntry
                {
                    Revision = i,
                    Outcome = i % 2 == 0 ? PCGSceneOutcome.Rejected : PCGSceneOutcome.Applied,
                    Origin = "Remote",
                    Operator = "gm",
                    Detail = "第 " + i + " 条",
                });
            }

            check(log.Count == PCGSceneAuditLog.MaxEntries, "审计有界：超过上限只保留最近的那些", log.Count.ToString());
            check(log.Last != null && log.Last.Revision == PCGSceneAuditLog.MaxEntries + 5,
                  "最新的一条是最后写入的那条", log.Last?.Revision.ToString());

            var entries = log.Entries();
            check(entries.Length == PCGSceneAuditLog.MaxEntries, "倒序列出的条数与保留数一致");
            check(entries[0].Revision == PCGSceneAuditLog.MaxEntries + 5, "倒序第一条是最新", entries[0].Revision.ToString());
            check(entries[entries.Length - 1].Revision == 6, "倒序最后一条是被保留下来的最旧那条",
                  entries[entries.Length - 1].Revision.ToString());

            check(log.RejectedCount > 0 && log.AppliedCount > 0, "两种结局都被计数",
                  $"applied={log.AppliedCount} rejected={log.RejectedCount}");

            var text = log.Format(3);
            check(Contains(text, "#" + (PCGSceneAuditLog.MaxEntries + 5)), "格式化的审计带修订号", text.Split('\n')[0]);
            check(Contains(text, "还有"), "截断时说明还有多少条", text);

            var empty = new PCGSceneAuditLog();
            check(Contains(empty.Format(), "没有"), "空审计给一句人话", empty.Format());

            var entry = new PCGSceneAuditEntry
            {
                Revision = 4,
                Outcome = PCGSceneOutcome.Rejected,
                Origin = "Live",
                Operator = "ops",
                Plan = "新增 1",
                Detail = "校验和不符",
            };

            var line = entry.ToString();
            check(Contains(line, "#4") && Contains(line, "已拒绝") && Contains(line, "ops"), "单条审计的行文能读懂", line);
            check(Contains(line, "校验和不符"), "拒绝原因进同一行", line);

            log.Clear();
            check(log.Count == 0 && log.AppliedCount == 0 && log.RejectedCount == 0, "清空同时清计数");
        }

        // ---- 6. 指纹覆盖：改任何一处内容都必须被判成"变了" --------------------

        /// <summary>
        /// 这一组是整批里最重要的一条：**内容指纹**是"要不要重生成"的唯一判据。
        /// 新增一个字段却忘了把它写进指纹，现场表现是"GM 改了它、世界没动"——
        /// 比报错难查一个数量级。所以这里逐个字段改一遍，要求每一改都：
        /// ① 指纹不同；② 计划里恰好一条 Update；③ 理由不是兜底的 content。
        /// </summary>
        private static void SignatureCoverageTests()
        {
            var baseline = new PCGSceneArea
            {
                Id = "a",
                Graph = "forest",
                Position = new Vector3(1.0f, 2.0f, 3.0f),
                Rotation = new Vector3(0.0f, 10.0f, 0.0f),
                Scale = new Vector3(1.0f, 1.0f, 1.0f),
                VolumeMin = new Vector3(-100.0f, -10.0f, -100.0f),
                VolumeMax = new Vector3(100.0f, 50.0f, 100.0f),
                Seed = 7,
                Mode = "Runtime",
                Partition = new PCGScenePartition
                {
                    Enabled = true,
                    CellSize = 200.0f,
                    Padding = 8.0f,
                    WorldVersion = 3,
                    Hierarchical = true,
                    CoarseSize = 800.0f,
                    Levels = 2,
                    MinCoarsePoints = 1,
                },
                Streaming = new PCGSceneStreaming
                {
                    Enabled = true,
                    Center = new Vector3(0.0f, 0.0f, 0.0f),
                    Radius = 600.0f,
                    KeepRadius = 1000.0f,
                    ChunkSize = 256.0f,
                    Border = 1,
                    CellsPerRequest = 2,
                    MaxViewers = 8,
                },
                Parameters = new[] { new PCGSceneParam { Name = "Density", Kind = "Float", Number = 0.5f } },
                Layers = new[] { new PCGSceneLayer { Name = "l", Graph = "g", SeedOffset = 0, CellSize = 100.0f, Padding = -1.0f } },
            };

            var mutations = new (string Name, Action<PCGSceneArea> Apply, string Reason)[]
            {
                ("graph", a => a.Graph = "forest_b", "graph"),
                ("seed", a => a.Seed = 8, "seed"),
                ("mode", a => a.Mode = "Bake", "mode"),
                ("position", a => a.Position = new Vector3(1.0f, 2.0f, 4.0f), "transform"),
                ("rotation", a => a.Rotation = new Vector3(0.0f, 11.0f, 0.0f), "transform"),
                ("scale", a => a.Scale = new Vector3(2.0f, 1.0f, 1.0f), "transform"),
                ("volumeMin", a => a.VolumeMin = new Vector3(-101.0f, -10.0f, -100.0f), "volume"),
                ("volumeMax", a => a.VolumeMax = new Vector3(100.0f, 51.0f, 100.0f), "volume"),
                ("partition.enabled", a => a.Partition.Enabled = false, "partition"),
                ("partition.cell", a => a.Partition.CellSize = 201.0f, "partition"),
                ("partition.padding", a => a.Partition.Padding = 9.0f, "partition"),
                ("partition.worldVersion", a => a.Partition.WorldVersion = 4, "partition"),
                ("partition.hierarchical", a => a.Partition.Hierarchical = false, "partition"),
                ("partition.coarse", a => a.Partition.CoarseSize = 801.0f, "partition"),
                ("partition.levels", a => a.Partition.Levels = 3, "partition"),
                ("partition.minCoarse", a => a.Partition.MinCoarsePoints = 2, "partition"),
                ("streaming.enabled", a => a.Streaming.Enabled = false, "streaming"),
                ("streaming.center", a => a.Streaming.Center = new Vector3(5.0f, 0.0f, 0.0f), "streaming"),
                ("streaming.radius", a => a.Streaming.Radius = 601.0f, "streaming"),
                ("streaming.keep", a => a.Streaming.KeepRadius = 1001.0f, "streaming"),
                ("streaming.chunk", a => a.Streaming.ChunkSize = 257.0f, "streaming"),
                ("streaming.border", a => a.Streaming.Border = 2, "streaming"),
                ("streaming.cells", a => a.Streaming.CellsPerRequest = 3, "streaming"),
                ("streaming.viewers", a => a.Streaming.MaxViewers = 9, "streaming"),
                ("parameters", a => a.Parameters[0].Number = 0.75f, "parameters"),
                ("parameterKind", a => a.Parameters[0].Kind = "Int", "parameters"),
                ("layers", a => a.Layers[0].CellSize = 101.0f, "layers"),
                ("layerSeed", a => a.Layers[0].SeedOffset = 3, "layers"),
            };

            for (int i = 0; i < mutations.Length; i++)
            {
                var mutation = mutations[i];

                var changed = (PCGSceneArea)Clone(baseline);
                mutation.Apply(changed);

                bool differ = !string.Equals(baseline.ContentSignature(), changed.ContentSignature(), StringComparison.Ordinal);
                check(differ, $"改 {mutation.Name} 会让内容指纹变化");

                var current = Sealed(Doc(1, (PCGSceneArea)Clone(baseline)));
                var next = Sealed(Doc(2, changed));

                var plan = PCGScenePlan.Build(current, next, out string error);
                check(plan != null && plan.Steps.Length == 1 && plan.Steps[0].Kind == PCGSceneStepKind.Update,
                      $"改 {mutation.Name} 得到恰好一条更新", plan?.Summary() ?? error);

                if (plan != null && plan.Steps.Length == 1)
                {
                    var reasons = plan.Steps[0].Reasons;
                    check(Array.IndexOf(reasons, mutation.Reason) >= 0,
                          $"改 {mutation.Name} 的理由归到 {mutation.Reason}", string.Join(",", reasons));
                    check(Array.IndexOf(reasons, "content") < 0,
                          $"改 {mutation.Name} 不该落到兜底理由 content", string.Join(",", reasons));
                }
            }
        }

        /// <summary>手写浅拷贝：这些类没有实现 ICloneable，而为测试引一个依赖不值得。</summary>
        private static object Clone(PCGSceneArea area)
        {
            return new PCGSceneArea
            {
                Id = area.Id,
                Enabled = area.Enabled,
                Graph = area.Graph,
                Position = area.Position,
                Rotation = area.Rotation,
                Scale = area.Scale,
                VolumeMin = area.VolumeMin,
                VolumeMax = area.VolumeMax,
                Seed = area.Seed,
                Mode = area.Mode,
                Partition = new PCGScenePartition
                {
                    Enabled = area.Partition.Enabled,
                    CellSize = area.Partition.CellSize,
                    Padding = area.Partition.Padding,
                    WorldVersion = area.Partition.WorldVersion,
                    Hierarchical = area.Partition.Hierarchical,
                    CoarseSize = area.Partition.CoarseSize,
                    Levels = area.Partition.Levels,
                    MinCoarsePoints = area.Partition.MinCoarsePoints,
                },
                Streaming = new PCGSceneStreaming
                {
                    Enabled = area.Streaming.Enabled,
                    Center = area.Streaming.Center,
                    Radius = area.Streaming.Radius,
                    KeepRadius = area.Streaming.KeepRadius,
                    ChunkSize = area.Streaming.ChunkSize,
                    Border = area.Streaming.Border,
                    CellsPerRequest = area.Streaming.CellsPerRequest,
                    MaxViewers = area.Streaming.MaxViewers,
                },
                Parameters = CloneParameters(area.Parameters),
                Layers = CloneLayers(area.Layers),
            };
        }

        private static PCGSceneParam[] CloneParameters(PCGSceneParam[] parameters)
        {
            if (parameters == null)
                return null;

            var copy = new PCGSceneParam[parameters.Length];

            for (int i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                copy[i] = parameter == null ? null : new PCGSceneParam
                {
                    Name = parameter.Name,
                    Kind = parameter.Kind,
                    Number = parameter.Number,
                    Vector = parameter.Vector,
                };
            }

            return copy;
        }

        private static PCGSceneLayer[] CloneLayers(PCGSceneLayer[] layers)
        {
            if (layers == null)
                return null;

            var copy = new PCGSceneLayer[layers.Length];

            for (int i = 0; i < layers.Length; i++)
            {
                var layer = layers[i];
                copy[i] = layer == null ? null : new PCGSceneLayer
                {
                    Name = layer.Name,
                    Graph = layer.Graph,
                    SeedOffset = layer.SeedOffset,
                    CellSize = layer.CellSize,
                    Padding = layer.Padding,
                };
            }

            return copy;
        }
    }
}
