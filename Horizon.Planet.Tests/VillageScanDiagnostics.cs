using System;
using System.Collections.Generic;
using System.Linq;
using Horizon.Planet;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Planet.Tests;

/// <summary>
/// 选点诊断（不是判据，是量尺）：在成都平原的一组"具体村庄/场镇"坐标上量出生点附近的起伏，
/// 挑最平的那个村庄网格当出生点。起伏 = 半径 <see cref="RadiusCm"/> 窗口内地面海拔的 max−min。
/// <para>为什么用村庄而不是随机格点：用户要的是"某个相对平坦的村庄内"，所以只在这批真实地名里选。</para>
/// </summary>
public class VillageScanDiagnostics
{
    private readonly ITestOutputHelper _out;
    public VillageScanDiagnostics(ITestOutputHelper output) => _out = output;

    private const string DemRoot = @"C:/Works/GitHubProjects/HundunWorld/Data/GEBCO_2026/derived";
    private const double RadiusCm = 15000.0;   // ±150 m：出生点近旁（角色活动尺度）

    // 成都平原的村庄/场镇（近似坐标，±0.02°；只需落在同一个 DEM 网格里用于比较）。
    private static readonly (string Name, double Lat, double Lon)[] Villages =
    {
        ("新都·新繁镇",   30.87, 104.02),
        ("新都·斑竹园镇", 30.83, 104.11),
        ("新都·木兰镇",   30.86, 104.18),
        ("新都·三河场",   30.75, 104.13),
        ("郫都·红光镇",   30.78, 103.95),
        ("郫都·团结镇",   30.82, 103.99),
        ("温江·万春镇",   30.71, 103.85),
        ("温江·和盛镇",   30.68, 103.80),
        ("双流·彭镇",     30.55, 103.90),
        ("双流·黄水镇",   30.53, 103.94),
        ("龙泉驿·洛带镇", 30.65, 104.33),
        ("青白江·城厢镇", 30.84, 104.28),
        ("广汉·三水镇",   30.93, 104.28),
        ("彭州·九尺镇",   31.02, 103.98),
        ("崇州·隆兴镇",   30.60, 103.63),
        ("大邑·安仁镇",   30.51, 103.62),
        ("邛崃·固驿镇",   30.38, 103.52),
        ("新津·兴义镇",   30.38, 103.79),
        ("都江堰·崇义镇", 30.93, 103.70),
    };

    [Fact]
    public void 扫描成都平原村庄的出生点起伏并排序()
    {
        if (!PlanetHeightField.TryCreateFromDirectory(DemRoot, out var field, out string why))
        {
            _out.WriteLine("SKIP: 基场读不出来 " + why + "（本机没有 DEM 时这条只报跳过）");
            return;
        }

        var rows = new List<(string Name, double Lat, double Lon, double ReliefCm, double ElevCm, double Slope)>();
        foreach (var v in Villages)
        {
            var dir = Geodetic.DirectionFromLatLon(v.Lat * Math.PI / 180.0, v.Lon * Math.PI / 180.0);
            var frame = RegionFrame.Build(RegionKey.FromDirection(dir, PlanetConstants.DefaultRegionLevel),
                                          PlanetConstants.PlanetRadiusCm);
            double min = double.MaxValue, max = double.MinValue, center = 0;
            int n = 0;
            // 7×7 采样覆盖 ±150 m 窗口。
            for (int iz = -3; iz <= 3; iz++)
                for (int ix = -3; ix <= 3; ix++)
                {
                    double lx = ix * (RadiusCm / 3.0);
                    double lz = iz * (RadiusCm / 3.0);
                    var g = frame.GlobalFromLocalCm(new PlanetVector3(lx, 0, lz));
                    double glen = g.Length;
                    if (glen <= 1e-300) throw new InvalidOperationException("退化点");
                    double e = field.SampleElevationCm(g / glen);        // 采样器要单位方向，不是 ECEF 点
                    if (e < min) min = e;
                    if (e > max) max = e;
                    if (ix == 0 && iz == 0) center = e;
                    n++;
                }
            double relief = max - min;
            double slope = relief / (2 * RadiusCm);
            rows.Add((v.Name, v.Lat, v.Lon, relief, center, slope));
        }

        _out.WriteLine($"窗口=±{RadiusCm / 100.0:0} m，采样点/村={7 * 7}；按起伏升序：");
        foreach (var r in rows.OrderBy(x => x.ReliefCm))
            _out.WriteLine(
                $"{r.ReliefCm,9:0.0} cm | {r.Slope,6:0.000} | 中心海拔={r.ElevCm / 100.0,8:0.0} m | " +
                $"{r.Name}  ({r.Lat:0.00},{r.Lon:0.00})");
    }
}