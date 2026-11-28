using System;
using Horizon.Planet;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Planet.Tests;

/// <summary>
/// 诊断：为"把原点那簇刷怪/NPC 点挪到别处"算目标点该填的高度 z。
/// <para>口径：DB 的 z 是 Flax 世界 Y（cm）；世界形态下地表锚点 = 世界原点，所以
/// <c>z = -centerElev + SampleGroundLocalY(局部X=东, 局部Z=南)</c>，其中 centerElev 是区域中心的地面局部 Y。</para>
/// </summary>
public class SpawnRelocateCalc
{
    private readonly ITestOutputHelper _out;
    public SpawnRelocateCalc(ITestOutputHelper output) => _out = output;

    private const string DemRoot = @"C:/Works/GitHubProjects/HundunWorld/Data/GEBCO_2026/derived";
    private const double Lat = 30.83, Lon = 104.11;     // 斑竹园镇
    private const double ShiftCm = 15000.0;             // 目标：整体挪到 (150 m, 150 m)

    [Fact]
    public void 算挪走后的目标高度z()
    {
        if (!PlanetHeightField.TryCreateFromDirectory(DemRoot, out var field, out string why))
        {
            _out.WriteLine("SKIP: " + why);
            return;
        }
        var dir = Geodetic.DirectionFromLatLon(Lat * Math.PI / 180.0, Lon * Math.PI / 180.0);
        var frame = RegionFrame.Build(RegionKey.FromDirection(dir, PlanetConstants.DefaultRegionLevel),
                                      PlanetConstants.PlanetRadiusCm);
        double R = PlanetConstants.PlanetRadiusCm;

        double LocalY(double lx, double lz)
        {
            var g = frame.GlobalFromLocalCm(new PlanetVector3(lx, 0, lz));
            double len = g.Length;
            var d = g / len;
            double h = field.SampleElevationCm(d);
            return (R + h) * PlanetVector3.Dot(d, frame.Up) - R;
        }

        double centerElev = LocalY(0, 0);
        _out.WriteLine($"centerElev_cm={centerElev:0.0}");

        // 当前 DB 行（id, x, y），整体 +15000cm；逐个算 z 并打印可直接执行的 UPDATE。
        (int Id, double X, double Y)[] monsters =
        {
            (1, 20, 0), (2, 80, 0), (3, 140, 0), (4, 200, 0), (5, 260, 0), (6, 320, 0),
        };
        (int Id, double X, double Y)[] npcs =
        {
            (7, 4, 0), (8, 12, 10), (9, 8, -6), (10, 20, 8), (11, 26, -10), (12, 0, 10),
        };
        void Emit(string table, (int Id, double X, double Y)[] rows)
        {
            foreach (var r in rows)
            {
                double nx = r.X + ShiftCm, ny = r.Y + ShiftCm;
                double z = -centerElev + LocalY(nx, ny);
                _out.WriteLine(
                    $"UPDATE {table} SET x={nx}, y={ny}, z={z:0.0} WHERE spawn_point_id={r.Id};");
            }
        }
        Emit("Game_HunduShijie_MonsterSpawnPoint", monsters);
        Emit("Game_HunduShijie_NpcSpawnPoint", npcs);
    }
}