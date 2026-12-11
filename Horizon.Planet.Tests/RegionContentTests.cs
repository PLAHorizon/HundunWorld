using System;
using System.Collections.Generic;
using System.Text;
using Horizon.Planet;
using Horizon.Planet.Content;
using Xunit;

namespace Horizon.Planet.Tests;

/// <summary>
/// 区域内容层（文档 / 地形算子 / 群落规则 / 校验）的判据。
/// <para>这组用例盯的是"编辑不能悄悄改变别的东西"：哈希只随内容变、算子只在圈内生效、
/// 城区排除不能动到城外的树。这几条一破，表现是"GM 改了一块、玩家看到另一块"，
/// 而那种症状在 PIE 里几乎无法用手眼复现。</para>
/// </summary>
public class RegionContentTests
{
    private static readonly RegionKey Key = new RegionKey(4, 13, 4096, 4096);

    private static PcgRegionDoc SampleDoc()
    {
        var doc = PcgRegionDoc.Empty(Key.ToId());
        doc.Terrain = new TerrainOverlay
        {
            Ops = new[]
            {
                new HeightOp
                {
                    Kind = HeightOpKind.Raise, X = 0, Z = 0, Radius = 200, Falloff = 0.5f, Strength = 40,
                },
                new HeightOp
                {
                    Kind = HeightOpKind.Carve, X = 300, Z = 120, Radius = 60, Falloff = 0.8f, Strength = 15,
                },
            },
        };
        doc.Biome = new BiomeRules
        {
            DensityScale = new[] { 1f, 1f, 1f, 2f, 1.5f, 1f, 1f, 1f, 1f },
            Species = new[]
            {
                new SpeciesRule { SpeciesId = 3, Weight = 0.5f, MaxSlope = 0.3f },
            },
            Polygons = new[]
            {
                new BiomeRegion
                {
                    Id = "grove",
                    BiomeId = (int)BiomeId.Forest,
                    Vertices = new[]
                    {
                        new RegionVec2(10, 10), new RegionVec2(80, 10),
                        new RegionVec2(80, 60), new RegionVec2(10, 60),
                    },
                },
            },
        };
        doc.Cities = new[]
        {
            new CityPlan
            {
                Id = "town",
                Center = new RegionVec2(120, -80),
                RadiusM = 90,
                Grammar = "city_default",
                GrammarVersion = 3,
                Blocks = new[]
                {
                    new[]
                    {
                        new RegionVec2(80, -120), new RegionVec2(160, -120),
                        new RegionVec2(160, -50), new RegionVec2(80, -50),
                    },
                },
                Roads = new[]
                {
                    new RoadSpline
                    {
                        Points = new[] { new RegionVec2(70, -90), new RegionVec2(170, -90) },
                        WidthM = 8,
                    },
                },
                Params = new[] { new RegionParam { Name = "density", Kind = "Float", Number = 1.2f } },
                Pois = new[]
                {
                    new PoiAnchor
                    {
                        Id = "gate",
                        Kind = "teleport",
                        Position = new RegionVec3(120, 30, -80),
                        RadiusM = 6,
                        TemplateKey = "town_gate",
                    },
                },
            },
        };
        doc.Layers = new[]
        {
            new ContentLayer
            {
                Id = "r" + Key.ToId() + "_forest",
                GraphId = "forest_mixed",
                GraphVersion = 2,
                BoundsMin = new RegionVec3(-400, -20, -400),
                BoundsMax = new RegionVec3(400, 260, 400),
                Seed = 77,
                Params = new[] { new RegionParam { Name = "density", Kind = "Float", Number = 1.0f } },
            },
        };

        doc.Seal();
        return doc;
    }

    // ── 文档与哈希 ───────────────────────────────────────────────────────

    [Fact]
    public void ContentHash_IgnoresMetadata_ButTracksContent()
    {
        var doc = SampleDoc();
        string original = doc.ContentHash;

        doc.Revision = 9;
        doc.OperatorCharacterId = 4242;
        doc.IssuedAtUnixMs = 123456;
        doc.Note = "只改元数据";

        Assert.Equal(original, doc.ComputeContentHash());

        doc.Terrain.Ops[0].Strength = 41;
        Assert.NotEqual(original, doc.ComputeContentHash());
    }

    [Fact]
    public void Json_RoundTrip_IsStable_AndSealedHashMatches()
    {
        var doc = SampleDoc();
        string json = doc.ToJson();

        Assert.True(PcgRegionDocJson.TryParse(json, out var parsed, out string error), error);
        Assert.Equal(doc.ContentHash, parsed.ComputeContentHash());
        Assert.True(parsed.VerifyContentHash(out error), error);

        // 再写一遍必须逐字相同：哈希才有意义。
        Assert.Equal(json, parsed.ToJson());

        Assert.Single(parsed.Cities);
        Assert.Equal(2, parsed.Terrain.Ops.Length);
        Assert.Equal(HeightOpKind.Carve, parsed.Terrain.Ops[1].Kind);
        Assert.Equal(3, parsed.Cities[0].GrammarVersion);
        Assert.Single(parsed.Cities[0].Pois);
        Assert.Equal("gate", parsed.Cities[0].Pois[0].Id);
        Assert.Single(parsed.Layers);
        Assert.Equal(77, parsed.Layers[0].Seed);
    }

    [Fact]
    public void VerifyContentHash_DetectsTampering()
    {
        var doc = SampleDoc();
        string json = doc.ToJson();

        // 改一个内容字段但不重算哈希（模拟"有人动过文档"）
        string tampered = json.Replace("\"Strength\":40", "\"Strength\":120");

        Assert.True(PcgRegionDocJson.TryParse(tampered, out var parsed, out _));
        Assert.False(parsed.VerifyContentHash(out string error));
        Assert.Contains("哈希不匹配", error);
    }

    // ── 校验器 ───────────────────────────────────────────────────────────

    [Fact]
    public void Validator_AcceptsSample_AndRejectsOutOfBoundsOp()
    {
        var doc = SampleDoc();
        Assert.Empty(doc.Validate());

        doc.Terrain.Ops[0].X = 100_000;          // 100 km：区域外
        doc.Seal();

        var errors = doc.Validate();
        Assert.Contains(errors, e => e.Contains("区域外"));
    }

    [Fact]
    public void Validator_RejectsNonFiniteAndBadRadius()
    {
        var doc = PcgRegionDoc.Empty(Key.ToId());
        doc.Terrain = new TerrainOverlay
        {
            Ops = new[]
            {
                new HeightOp { Kind = HeightOpKind.Raise, X = 0, Z = 0, Radius = float.NaN, Strength = 10 },
                new HeightOp { Kind = HeightOpKind.Lower, X = 10, Z = 10, Radius = 5000, Strength = 10 },
                new HeightOp { Kind = HeightOpKind.Raise, X = 20, Z = 20, Radius = 10, Strength = 999 },
            },
        };

        var errors = doc.Validate();
        Assert.Contains(errors, e => e.Contains("非有限"));
        Assert.Contains(errors, e => e.Contains("半径"));
        Assert.Contains(errors, e => e.Contains("强度"));
    }

    [Fact]
    public void Validator_RejectsDuplicateIds_AndUnknownParamKind()
    {
        var doc = PcgRegionDoc.Empty(Key.ToId());
        doc.Layers = new[]
        {
            new ContentLayer
            {
                Id = "dup", GraphId = "g", GraphVersion = 1,
                BoundsMin = new RegionVec3(0, 0, 0), BoundsMax = new RegionVec3(10, 10, 10),
                Params = new[] { new RegionParam { Name = "p", Kind = "Magic" } },
            },
            new ContentLayer
            {
                Id = "dup", GraphId = "g", GraphVersion = 1,
                BoundsMin = new RegionVec3(0, 0, 0), BoundsMax = new RegionVec3(10, 10, 10),
            },
        };

        var errors = doc.Validate();
        Assert.Contains(errors, e => e.Contains("重复"));
        Assert.Contains(errors, e => e.Contains("未知"));
    }

    // ── 地形算子 ─────────────────────────────────────────────────────────

    [Fact]
    public void Overlay_Raise_IsSmoothInside_AndZeroOutside()
    {
        var overlay = new HeightOverlay(Key);
        overlay.Update(new TerrainOverlay
        {
            Ops = new[]
            {
                new HeightOp
                {
                    Kind = HeightOpKind.Raise, X = 0, Z = 0, Radius = 100, Falloff = 0.5f, Strength = 50,
                },
            },
        });

        // 中心：满强度 50 m = 5000 cm
        Assert.Equal(5000.0, overlay.DeltaCm(0, 0, 0), 3);

        // 边缘外：一点不加
        Assert.Equal(0.0, overlay.DeltaCm(100.1, 0, 0), 6);
        Assert.Equal(0.0, overlay.DeltaCm(0, -150, 0), 6);

        // 羽化带内单调下降
        double at80 = overlay.DeltaCm(80, 0, 0);
        double at95 = overlay.DeltaCm(95, 0, 0);
        Assert.True(at80 > at95 && at95 > 0, $"羽化不单调：80m={at80}, 95m={at95}");
        Assert.True(at80 < 5000.0);
    }

    [Fact]
    public void Overlay_Flatten_MovesToTargetElevation()
    {
        var overlay = new HeightOverlay(Key);
        overlay.Update(new TerrainOverlay
        {
            Ops = new[]
            {
                new HeightOp
                {
                    Kind = HeightOpKind.Flatten, X = 0, Z = 0, Radius = 100, Falloff = 0.2f, Strength = 100,
                },
            },
        });

        // 基础 2000 cm → 目标 10000 cm，增量应为 8000
        Assert.Equal(8000.0, overlay.DeltaCm(0, 0, 2000), 3);

        // 已经高于目标时，压平会把它压下来（负增量）
        Assert.Equal(-8000.0, overlay.DeltaCm(0, 0, 18000), 3);
    }

    [Fact]
    public void Overlay_FeathersToZero_AtRegionBorder()
    {
        double half = HalfExtentM(Key);
        var overlay = new HeightOverlay(Key);

        overlay.Update(new TerrainOverlay
        {
            Ops = new[]
            {
                new HeightOp
                {
                    Kind = HeightOpKind.Raise, X = (float)(half - 20), Z = 0,
                    Radius = 200, Falloff = 0.2f, Strength = 50,
                },
            },
        });

        double atCenter = overlay.DeltaCm(half - 20, 0, 0);
        Assert.True(atCenter > 0);
        // 边界羽化把靠近边缘的那一圈压到远低于中心
        Assert.True(atCenter < 5000.0 * 0.6, $"边界羽化没生效：{atCenter}");

        // 边界外一点必须为 0（否则邻区看不到它，接缝就是断崖）
        Assert.Equal(0.0, overlay.DeltaCm(half + 5, 0, 0), 6);
    }

    [Fact]
    public void Overlay_SpatialIndex_MatchesBruteForce()
    {
        var random = new Random(2026);
        var ops = new HeightOp[24];

        for (int i = 0; i < ops.Length; i++)
        {
            ops[i] = new HeightOp
            {
                Kind = (HeightOpKind)(i % 6),
                X = (float)(random.NextDouble() * 1600 - 800),
                Z = (float)(random.NextDouble() * 1600 - 800),
                Radius = (float)(20 + random.NextDouble() * 180),
                Falloff = (float)(0.1 + random.NextDouble() * 0.8),
                Strength = (float)(random.NextDouble() * 60 - 10),
            };
        }

        var overlay = new HeightOverlay(Key);
        overlay.Update(new TerrainOverlay { Ops = ops });

        for (int s = 0; s < 300; s++)
        {
            double x = random.NextDouble() * 1800 - 900;
            double z = random.NextDouble() * 1800 - 900;
            const double baseCm = 3000.0;

            double indexed = overlay.DeltaCm(x, z, baseCm);
            double brute = BruteDelta(ops, x, z, baseCm, HalfExtentM(Key));

            Assert.Equal(brute, indexed, 6);
        }
    }

    [Fact]
    public void Overlay_AffectsRect_OnlyReportsTouchedArea()
    {
        var overlay = new HeightOverlay(Key);
        overlay.Update(new TerrainOverlay
        {
            Ops = new[]
            {
                new HeightOp { Kind = HeightOpKind.Raise, X = 100, Z = 100, Radius = 50, Strength = 10, Falloff = 0.5f },
            },
        });

        Assert.True(overlay.AffectsRect(60, 60, 140, 140));
        Assert.False(overlay.AffectsRect(300, 300, 400, 400));
        Assert.False(new HeightOverlay(Key).AffectsRect(-1000, -1000, 1000, 1000));
    }

    // ── 群落规则 ─────────────────────────────────────────────────────────

    [Fact]
    public void BiomeRules_ForcedPolygon_OverridesBaseClassification()
    {
        const double elevation = 50_000;   // 平原
        const double slope = 0.001;

        Assert.Equal(BiomeId.Grassland, PlanetBiome.Classify(elevation, slope, 0.2).Biome);

        var rules = new BiomeRules
        {
            Polygons = new[]
            {
                new BiomeRegion
                {
                    Id = "grove",
                    BiomeId = (int)BiomeId.Forest,
                    Vertices = new[]
                    {
                        new RegionVec2(0, 0), new RegionVec2(100, 0),
                        new RegionVec2(100, 100), new RegionVec2(0, 100),
                    },
                },
                new BiomeRegion
                {
                    Id = "plaza",
                    BiomeId = -1,
                    Vertices = new[]
                    {
                        new RegionVec2(200, 200), new RegionVec2(260, 200),
                        new RegionVec2(260, 260), new RegionVec2(200, 260),
                    },
                },
            },
        };

        Assert.Equal(BiomeId.Forest, PlanetBiome.Classify(elevation, slope, 0.2, rules, 50, 50).Biome);
        Assert.Equal(BiomeId.Grassland, PlanetBiome.Classify(elevation, slope, 0.2, rules, 150, 150).Biome);
        Assert.True(rules.IsExcluded(230, 230));
        Assert.False(rules.IsExcluded(10, 230));
    }

    [Fact]
    public void ScatterRules_ExclusionRemovesOnlyInside_AndKeepsOutsideIdentical()
    {
        var frame = RegionFrame.Build(Key);
        var heights = FlatHeights(50_000);
        var key = new PatchKey(0, 0);
        var species = new[] { TreeSpecies() };

        var baseline = new List<ScatterPoint>();
        PlanetScatter.BuildPatch(key, in frame, heights, species, baseline, 0x5EED_1234L);
        Assert.True(baseline.Count > 0);

        var rules = new BiomeRules
        {
            Polygons = new[]
            {
                new BiomeRegion
                {
                    Id = "city_block",
                    BiomeId = -1,
                    Vertices = new[]
                    {
                        new RegionVec2(-1, -1), new RegionVec2(200, -1),
                        new RegionVec2(200, 506), new RegionVec2(-1, 506),
                    },
                },
            },
        };

        var filtered = new List<ScatterPoint>();
        PlanetScatter.BuildPatch(key, in frame, heights, species, filtered, 0x5EED_1234L, rules);

        // 区内一个都不许剩（矩形覆盖 x<200 m 且 z<506 m；只判东向会把 z 超界的点误判成漏网）
        foreach (var point in filtered)
            Assert.False(InsideExclusion(point), $"排除区内仍有散布点：({point.EastCm}, {point.SouthCm})");

        // 区外必须与"没有规则"时逐点相同（顺序也相同）
        var expectedOutside = new List<ScatterPoint>();
        foreach (var point in baseline)
            if (!InsideExclusion(point))
                expectedOutside.Add(point);

        Assert.Equal(expectedOutside.Count, filtered.Count);
        for (int i = 0; i < expectedOutside.Count; i++)
        {
            Assert.Equal(expectedOutside[i].EastCm, filtered[i].EastCm, 6);
            Assert.Equal(expectedOutside[i].SouthCm, filtered[i].SouthCm, 6);
        }
    }

    [Fact]
    public void ScatterRules_ZeroDensity_RemovesEverything()
    {
        var frame = RegionFrame.Build(Key);
        var heights = FlatHeights(50_000);
        var species = new[] { TreeSpecies() };

        var baseline = new List<ScatterPoint>();
        PlanetScatter.BuildPatch(new PatchKey(0, 0), in frame, heights, species, baseline, 42);
        Assert.True(baseline.Count > 0);

        var rules = new BiomeRules { DensityScale = new float[9] };   // 全 0
        var filtered = new List<ScatterPoint>();
        PlanetScatter.BuildPatch(new PatchKey(0, 0), in frame, heights, species, filtered, 42, rules);

        Assert.Empty(filtered);
    }

    [Fact]
    public void ScatterRules_AreDeterministic()
    {
        var frame = RegionFrame.Build(Key);
        var heights = FlatHeights(50_000);
        var species = new[] { TreeSpecies() };
        var rules = new BiomeRules { DensityScale = new[] { 1f, 1f, 1f, 2f, 1f, 1f, 1f, 1f, 1f } };

        var a = new List<ScatterPoint>();
        var b = new List<ScatterPoint>();
        PlanetScatter.BuildPatch(new PatchKey(3, 4), in frame, heights, species, a, 7, rules);
        PlanetScatter.BuildPatch(new PatchKey(3, 4), in frame, heights, species, b, 7, rules);

        Assert.Equal(a.Count, b.Count);
        for (int i = 0; i < a.Count; i++)
        {
            Assert.Equal(a[i].SpeciesId, b[i].SpeciesId);
            Assert.Equal(a[i].EastCm, b[i].EastCm, 6);
            Assert.Equal(a[i].SouthCm, b[i].SouthCm, 6);
        }
    }

    // ── 工具 ─────────────────────────────────────────────────────────────

    private static bool InsideExclusion(ScatterPoint point) =>
        point.EastCm < 200 * 100 - 1 && point.SouthCm < 506 * 100 - 1;

    private static ScatterSpecies TreeSpecies() =>
        new ScatterSpecies(0, "tree", 1600, 0.6, 1.2, 6.0, 11.0)
            .WithDensity(BiomeId.Forest, 1.0)
            .WithDensity(BiomeId.Grassland, 1.0)
            .WithDensity(BiomeId.Farmland, 1.0);

    private static float[] FlatHeights(double localYCm)
    {
        var heights = new float[PlanetPatchSampler.HeightmapLength];
        for (int i = 0; i < heights.Length; i++)
            heights[i] = (float)localYCm;
        return heights;
    }

    private static double HalfExtentM(RegionKey key)
    {
        var frame = RegionFrame.Build(key);
        double half = 0;

        for (int corner = 0; corner < 4; corner++)
        {
            var surface = key.CornerDirection(corner) * frame.RadiusCm;
            var local = frame.LocalFromGlobalCm(surface);
            half = Math.Max(half, Math.Abs(local.X) / 100.0);
            half = Math.Max(half, Math.Abs(local.Z) / 100.0);
        }

        return half;
    }

    /// <summary>测试侧的朴素求值：与 <see cref="HeightOverlay"/> 同规则，但不用空间索引。</summary>
    private static double BruteDelta(HeightOp[] ops, double x, double z, double baseCm, double half)
    {
        double edge = Math.Min(half - Math.Abs(x), half - Math.Abs(z));
        if (edge <= 0) return 0;

        double edgeWeight = edge >= 150 ? 1.0 : Smooth(edge / 150.0);
        double accumulated = 0;

        foreach (var op in ops)
        {
            double dx = x - op.X;
            double dz = z - op.Z;
            double distance = Math.Sqrt(dx * dx + dz * dz);
            if (distance > op.Radius) continue;

            double falloff = Math.Clamp(op.Falloff, 0.02, 1.0);
            double inner = op.Radius * (1 - falloff);
            double weight = distance <= inner ? 1.0 : 1.0 - Smooth((distance - inner) / Math.Max(1e-6, op.Radius - inner));
            if (weight <= 0) continue;

            double strength = op.Strength * 100.0;
            double current = baseCm + accumulated;

            accumulated += op.Kind switch
            {
                HeightOpKind.Raise => strength * weight,
                HeightOpKind.Lower => -strength * weight,
                HeightOpKind.Carve => -strength * weight * weight,
                HeightOpKind.Ridge => strength * weight * (0.5 + 0.5 * Math.Cos(2 * Math.PI * 3 * distance / op.Radius)),
                HeightOpKind.Flatten => (strength - current) * weight,
                HeightOpKind.Plateau => current < strength ? (strength - current) * weight : 0,
                _ => 0,
            };
        }

        return accumulated * edgeWeight;
    }

    private static double Smooth(double t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        return t * t * (3 - 2 * t);
    }
}
