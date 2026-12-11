// PCG Plugin - Executable tests for the design-time graph health report.
//
// The compiler already proves a graph can run. This report answers a different question - "will it do what the
// author meant?" - and every assertion below is a case that would otherwise fail silently at generation time:
// a duplicated override name that rewrites two slots, an exposed parameter pointing at a slot that no longer
// exists, or a whole branch that never feeds a spawner.

using System;
using System.Collections.Generic;
using PCG.Execution;
using PCG.Graph;
using PCG.Nodes;

using CheckDelegate = PCGGoldenRunner.NodeBehaviourTests.CheckDelegate;

namespace PCGGoldenRunner
{
    internal static class HealthTests
    {
        private static CheckDelegate _check;

        private static void check(bool ok, string what, string detail = null) => _check(what, ok, detail);

        internal static void Run(CheckDelegate callback)
        {
            _check = callback;

            PCGNodeRegistry.Clear();
            PCG.Runtime.PCGNodeRegistration.RegisterAll();

            try
            {
                HealthyGraph();
                ExposedParameterProblems();
                ContributionAndSinks();
                EmptyAndUnknown();
                NameHelpers();
            }
            finally
            {
                PCGNodeRegistry.Clear();
            }
        }

        // ---- fixtures -------------------------------------------------------

        private static PCGNode Node(string typeId) => new PCGNode
        {
            TypeId = typeId,
            Values = Array.Empty<object>(),
            EditorPosition = new FlaxEngine.Vector2(),
        };

        /// <summary>Sampler -> density filter -> spawner: the smallest graph that actually puts something in the scene.</summary>
        private static PCGGraph Healthy()
        {
            return new PCGGraph
            {
                Name = "Healthy",
                Nodes = new[]
                {
                    Node(PCGVolumeSamplerNode.Id),
                    Node(PCGDensityFilterNode.Id),
                    Node(PCGSpawnStaticModelNode.Id),
                },
                Edges = new[]
                {
                    new PCGEdge { OutputNodeIndex = 0, InputNodeIndex = 1 },
                    new PCGEdge { OutputNodeIndex = 1, InputNodeIndex = 2 },
                },
            };
        }

        private static PCGNodeParameterInfo SlotOf(string typeId, int slot)
        {
            return PCGNodeRegistry.TryGet(typeId, out var info) && info.Parameters != null &&
                   slot >= 0 && slot < info.Parameters.Length
                ? info.Parameters[slot]
                : null;
        }

        // ---- a graph with nothing to report ---------------------------------

        private static void HealthyGraph()
        {
            var report = PCGGraphHealth.Inspect(Healthy());

            check(report.ErrorCount == 0 && report.WarningCount == 0,
                "a sampler -> filter -> spawner chain reports no errors or warnings",
                string.Join(" | ", Array.ConvertAll(report.Issues, issue => issue.ToString())));

            check(report.NodeCount == 3 && report.EdgeCount == 2,
                "counts come from the graph",
                $"{report.NodeCount} nodes / {report.EdgeCount} edges");

            check(report.SinkNodes.Length == 1 && report.SinkNodes[0] == 2,
                "the spawner is the only sink",
                string.Join(",", report.SinkNodes));

            check(report.NonContributingNodes.Length == 0,
                "every node feeds the spawner", string.Join(",", report.NonContributingNodes));

            string summary = report.Summary();
            check(summary.Contains("3 个节点") && summary.Contains("2 条连线") && summary.Contains("1 个汇"),
                "the summary states the counts the editor shows", summary);

            check(report.Format("Healthy").Contains("分类：") && report.Format("Healthy").Contains("没有发现问题"),
                "the formatted report names the categories and ends with a clean verdict");
        }

        // ---- exposed-parameter checks ----------------------------------------

        private static void ExposedParameterProblems()
        {
            var graph = Healthy();
            var slot = SlotOf(PCGVolumeSamplerNode.Id, 0);

            check(slot != null, "the sampler declares a first parameter to expose", slot?.ToString());

            graph.ExposedParameters = new[]
            {
                new PCGParameterDefinition
                {
                    Name = "count",
                    DisplayName = "count",
                    Type = slot.Kind,
                    NodeIndex = 0,
                    ValueIndex = 0,
                },
            };

            var clean = PCGGraphHealth.Inspect(graph);
            check(clean.ErrorCount == 0 && clean.ExposedNames.Length == 1 && clean.ExposedNames[0] == "count",
                "a well-formed exposed parameter is not flagged", clean.Format("Healthy"));

            // Duplicate names: one override would write two slots.
            graph.ExposedParameters = new[]
            {
                graph.ExposedParameters[0],
                new PCGParameterDefinition
                {
                    Name = "count",
                    DisplayName = "count 2",
                    Type = slot.Kind,
                    NodeIndex = 1,
                    ValueIndex = 0,
                },
            };

            var duplicate = PCGGraphHealth.Inspect(graph);
            check(duplicate.ErrorCount > 0 && duplicate.Format("Healthy").Contains("重名"),
                "two exposed parameters sharing a name are an error",
                duplicate.Format("Healthy"));

            // A definition whose node moved out of the graph.
            graph.ExposedParameters = new[]
            {
                new PCGParameterDefinition
                {
                    Name = "gone",
                    Type = slot.Kind,
                    NodeIndex = 40,
                    ValueIndex = 0,
                },
            };

            var outside = PCGGraphHealth.Inspect(graph);
            check(outside.ErrorCount > 0 && outside.Format("Healthy").Contains("超出"),
                "an exposed parameter pointing outside the graph is an error",
                outside.Format("Healthy"));

            // A definition whose slot moved past the schema.
            graph.ExposedParameters = new[]
            {
                new PCGParameterDefinition
                {
                    Name = "lost",
                    Type = slot.Kind,
                    NodeIndex = 0,
                    ValueIndex = 999,
                },
            };

            var lostSlot = PCGGraphHealth.Inspect(graph);
            check(lostSlot.ErrorCount > 0 && lostSlot.Format("Healthy").Contains("槽位"),
                "an exposed parameter pointing past the schema is an error",
                lostSlot.Format("Healthy"));

            // A declaration whose type cannot go into the slot's kind.
            graph.ExposedParameters = new[]
            {
                new PCGParameterDefinition
                {
                    Name = "wrongkind",
                    Type = PCGParameterType.Vector,
                    NodeIndex = 0,
                    ValueIndex = 0,
                },
            };

            var wrongKind = PCGGraphHealth.Inspect(graph);
            check(wrongKind.ErrorCount > 0 && wrongKind.Format("Healthy").Contains("类型不符"),
                "a Vector override on a numeric slot is an error",
                wrongKind.Format("Healthy"));

            // Numeric kinds are interchangeable, because node readers convert numbers.
            graph.ExposedParameters = new[]
            {
                new PCGParameterDefinition
                {
                    Name = "numeric",
                    Type = slot.Kind == PCGParameterType.Float ? PCGParameterType.Int : PCGParameterType.Float,
                    NodeIndex = 0,
                    ValueIndex = 0,
                },
            };

            var numeric = PCGGraphHealth.Inspect(graph);
            check(numeric.ErrorCount == 0,
                "a numeric override on another numeric slot is accepted",
                numeric.Format("Healthy"));

            // A map whose input span is degenerate does nothing; that is a warning, not a silent no-op.
            graph.ExposedParameters = new[]
            {
                new PCGParameterDefinition
                {
                    Name = "mapped",
                    Type = slot.Kind,
                    NodeIndex = 0,
                    ValueIndex = 0,
                    HasMap = true,
                    MapFromParameter = 3.0f,
                    MapToParameter = 3.0f,
                },
            };

            var flatMap = PCGGraphHealth.Inspect(graph);
            check(flatMap.WarningCount > 0 && flatMap.Format("Healthy").Contains("映射"),
                "a zero-width mapping is reported as a warning",
                flatMap.Format("Healthy"));

            // Empty names can never be overridden.
            graph.ExposedParameters = new[]
            {
                new PCGParameterDefinition { Name = "  ", Type = slot.Kind, NodeIndex = 0, ValueIndex = 0 },
            };

            var unnamed = PCGGraphHealth.Inspect(graph);
            check(unnamed.ErrorCount > 0 && unnamed.Format("Healthy").Contains("没有名字"),
                "an unnamed exposed parameter is an error",
                unnamed.Format("Healthy"));
        }

        // ---- sinks and contribution ------------------------------------------

        private static void ContributionAndSinks()
        {
            var graph = Healthy();

            // A second sampler that nobody consumes: it runs, produces points, and none of them reach the scene.
            var nodes = new List<PCGNode>(graph.Nodes)
            {
                Node(PCGPointListNode.Id),
            };

            graph.Nodes = nodes.ToArray();

            var report = PCGGraphHealth.Inspect(graph);

            check(report.SinkNodes.Length == 2 && report.SinkNodes[1] == 3,
                "an unconsumed node is itself a sink",
                string.Join(",", report.SinkNodes));

            check(report.NonContributingNodes.Length == 1 && report.NonContributingNodes[0] == 3,
                "a branch that never reaches a spawner is listed as non-contributing",
                string.Join(",", report.NonContributingNodes));

            check(report.WarningCount > 0 && report.Format("Broken").Contains("生成器"),
                "the non-contributing branch is a warning that names the cause",
                report.Format("Broken"));

            // Disabling a node is reported, but it is not an error.
            graph.Nodes[1].Disabled = true;

            var disabled = PCGGraphHealth.Inspect(graph);
            check(disabled.DisabledNodeCount == 1 && disabled.ErrorCount == 0 &&
                  disabled.Format("Disabled").Contains("禁用"),
                "a disabled node is counted and explained without being an error",
                disabled.Format("Disabled"));

            // With no spawner at all the graph is a preview graph; "not contributing" does not apply.
            var noSpawner = new PCGGraph
            {
                Name = "Preview",
                Nodes = new[] { Node(PCGVolumeSamplerNode.Id), Node(PCGDensityFilterNode.Id) },
                Edges = new[] { new PCGEdge { OutputNodeIndex = 0, InputNodeIndex = 1 } },
            };

            var preview = PCGGraphHealth.Inspect(noSpawner);
            check(preview.NonContributingNodes.Length == 0 && preview.ErrorCount == 0,
                "a graph without a spawner is not told it is doing nothing",
                preview.Format("Preview"));
        }

        // ---- degenerate graphs ------------------------------------------------

        private static void EmptyAndUnknown()
        {
            var empty = PCGGraphHealth.Inspect(new PCGGraph { Name = "Empty" });
            check(empty.NodeCount == 0 && empty.ErrorCount == 0 && empty.InfoCount > 0,
                "an empty graph is described, not treated as an error",
                empty.Format("Empty"));

            var nullGraph = PCGGraphHealth.Inspect(null);
            check(nullGraph.NodeCount == 0 && nullGraph.Issues.Length == 1,
                "a null graph still returns a report instead of throwing");

            var unknown = new PCGGraph
            {
                Name = "Unknown",
                Nodes = new[]
                {
                    Node("ThisTypeDoesNotExist"),
                    new PCGNode { TypeId = null },
                },
            };

            var report = PCGGraphHealth.Inspect(unknown);
            check(report.ErrorCount == 2,
                "unregistered and missing type ids are two errors, not a crash",
                report.Format("Unknown"));

            // Edges with out-of-range endpoints must not be trusted when computing sinks.
            var badEdge = new PCGGraph
            {
                Name = "BadEdge",
                Nodes = new[] { Node(PCGVolumeSamplerNode.Id) },
                Edges = new[]
                {
                    new PCGEdge { OutputNodeIndex = 0, InputNodeIndex = 7 },
                    new PCGEdge { OutputNodeIndex = -1, InputNodeIndex = 0 },
                },
            };

            var bad = PCGGraphHealth.Inspect(badEdge);
            check(bad.ErrorCount == 0 && bad.SinkNodes.Length == 1,
                "edges outside the graph are ignored rather than turning the only node into a non-sink",
                bad.Format("BadEdge"));
        }

        // ---- naming helpers used by the editor -------------------------------

        private static void NameHelpers()
        {
            check(PCGEditor.PCGParameterText.UniqueExposedName(null, "density") == "density",
                "a free auto name is used unchanged");
            check(PCGEditor.PCGParameterText.UniqueExposedName(new[] { "density" }, "density") == "density#2",
                "the second use of an auto name gets a suffix");
            check(PCGEditor.PCGParameterText.UniqueExposedName(
                      new[] { "density", "density#2" }, "density") == "density#3",
                "repeated collisions keep counting");
            check(PCGEditor.PCGParameterText.UniqueExposedName(new[] { "" }, "   ") == "Param",
                "an empty base name falls back to a usable one");

            check(PCGEditor.PCGParameterText.NormalizeExposedName("  block 0  ") == "block_0",
                "whitespace is trimmed and inner whitespace becomes underscores",
                PCGEditor.PCGParameterText.NormalizeExposedName("  block 0  "));

            var tracked = new List<PCGEditor.PCGParameterText.TrackedExposed>
            {
                new PCGEditor.PCGParameterText.TrackedExposed(
                    7u, 1, "density", "Density", PCGParameterType.Float, 0.5f,
                    true, 0.0f, 0.0f, 1.0f, 0.3f),
                new PCGEditor.PCGParameterText.TrackedExposed(8u, 2, "snow", "Snow", PCGParameterType.Float, 0.0f),
            };

            check(PCGEditor.PCGParameterText.FindNameCollision(tracked, 1, "density") == "density",
                "renaming onto another parameter's name is detected");
            check(PCGEditor.PCGParameterText.FindNameCollision(tracked, 0, "density") == null,
                "keeping one's own name is not a collision");

            var renamed = tracked[0].WithName("block0");
            check(renamed.Name == "block0" && renamed.NodeID == 7u && renamed.ValueIndex == 1 &&
                  renamed.Kind == PCGParameterType.Float && renamed.HasMap &&
                  Math.Abs(renamed.MapFromParameter - 0.0f) < 0.001f &&
                  Math.Abs(renamed.MapFromValue - 0.0f) < 0.001f &&
                  Math.Abs(renamed.MapToParameter - 1.0f) < 0.001f &&
                  Math.Abs(renamed.MapToValue - 0.3f) < 0.001f &&
                  Math.Abs((float)renamed.DefaultValue - 0.5f) < 0.001f,
                "renaming changes only the name and keeps the map, type, node and value");

            // The name row the editor adds under an exposed parameter must stay inside the panel at the
            // narrowest width the panel allows - the same invariant the other rows are held to.
            foreach (float panel in new[] { PCGEditor.PCGParameterLayout.MinPanelWidth, 340.0f, 520.0f })
            {
                var row = PCGEditor.PCGParameterLayout.NameRow(panel);

                check(row.Field.Right <= panel - PCGEditor.PCGParameterLayout.RightMargin + 0.01f &&
                      row.Label.Right <= row.Field.Left + 0.01f,
                    "the exposed-name row stays inside the panel",
                    $"panel={panel} labelRight={row.Label.Right} fieldRight={row.Field.Right}");
            }
        }
    }
}
