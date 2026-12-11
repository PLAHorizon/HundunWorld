using System;
using System.Collections.Generic;
using Horizon.Planet;
using Horizon.Planet.Map;
using Xunit;

namespace Horizon.Planet.Tests;

/// <summary>
/// P3 球面三角网的验收。三条判据各自对应一类会真实发生的错误：
/// <list type="number">
/// <item><b>顶点与视图一致</b>：网格自己算一套投影、标记又走 <see cref="GlobeMapView"/> 算一套，
/// 两边差半个像素就会出现"标记飘在地形外面"。</item>
/// <item><b>球缘没有缺口</b>：跨球缘的三角形若整块丢弃，球缘会出现 1/24 半径的锯齿。</item>
/// <item><b>球面没有洞</b>：剔除规则写错会漏掉整片区域，而这种错误在静态截图里
/// 很容易被当成"那里是海"。</item>
/// </list>
/// </summary>
public class PlanetMapGlobeMeshTests
{
    private static readonly MapViewport Square = new(0, 0, 1000, 1000);

    private static GlobeMapView View() => new(PlanetVector3.AxisX, 450, Square);

    [Fact]
    public void FrontVertices_MatchViewProjection()
    {
        var mesh = new PlanetMapGlobeMesh();
        var view = View();
        var screen = new PlanetVector2[mesh.VerticesPerFace];
        var indices = new ushort[mesh.MaxIndicesPerFace];

        double worst = 0.0;
        int compared = 0;

        for (int face = 0; face < CubeSphere.FaceCount; face++)
        {
            mesh.ProjectFace(face, view, screen, indices);
            var dirs = mesh.FaceDirections(face);

            for (int i = 0; i < dirs.Length; i++)
            {
                if (PlanetVector3.Dot(dirs[i], view.Center) <= 0.0) continue;
                Assert.True(view.TryProject(dirs[i], out double x, out double y));

                double d = Math.Max(Math.Abs(screen[i].X - x), Math.Abs(screen[i].Y - y));
                if (d > worst) worst = d;
                compared++;
            }
        }

        // 中心对着 +X 面：该面 625 点全可见，四个侧面约各一半，−X 面全不可见
        Assert.True(compared > 1500, $"只比了 {compared} 个顶点");
        Assert.True(worst < 1e-9, $"网格投影与视图投影差 {worst} px：两套公式已经漂了");
    }

    [Fact]
    public void BackFacingVertices_LandOnLimbCircle()
    {
        // 背面顶点必须被钳在球缘圆上，否则跨球缘的三角形会把球画成多边形
        var mesh = new PlanetMapGlobeMesh();
        var view = View();
        var screen = new PlanetVector2[mesh.VerticesPerFace];
        var indices = new ushort[mesh.MaxIndicesPerFace];

        double worst = 0.0;
        int clamped = 0;

        for (int face = 0; face < CubeSphere.FaceCount; face++)
        {
            mesh.ProjectFace(face, view, screen, indices);
            var dirs = mesh.FaceDirections(face);

            for (int i = 0; i < dirs.Length; i++)
            {
                if (PlanetVector3.Dot(dirs[i], view.Center) > 0.0) continue;
                double dx = screen[i].X - view.Viewport.CenterX;
                double dy = screen[i].Y - view.Viewport.CenterY;
                double r = Math.Sqrt(dx * dx + dy * dy);
                worst = Math.Max(worst, Math.Abs(r - view.RadiusPx));
                clamped++;
            }
        }

        Assert.True(clamped > 1000, $"只有 {clamped} 个背面顶点，视图没覆盖到半球？");
        Assert.True(worst < 1e-6, $"背面顶点到球心距离与半径差 {worst} px");
    }

    [Fact]
    public void EveryDiscPoint_IsCoveredByAVisibleTriangle()
    {
        var mesh = new PlanetMapGlobeMesh();
        var view = View();

        var screen = new PlanetVector2[mesh.VerticesPerFace];
        var indices = new ushort[mesh.MaxIndicesPerFace];
        var triangles = new List<(PlanetVector2 A, PlanetVector2 B, PlanetVector2 C)>();

        for (int face = 0; face < CubeSphere.FaceCount; face++)
        {
            int n = mesh.ProjectFace(face, view, screen, indices);
            Assert.True(n % 3 == 0, $"面 {face} 的索引数 {n} 不是 3 的倍数");
            for (int i = 0; i < n; i += 3)
                triangles.Add((screen[indices[i]], screen[indices[i + 1]], screen[indices[i + 2]]));
        }

        Assert.True(triangles.Count > 3000, $"只画了 {triangles.Count} 个三角形，细分不够");

        // 只测球圆内 99.5% 的半径：球缘那一圈本来就是弦近似的误差区
        const int grid = 48;
        int holes = 0;
        double radius = view.RadiusPx * 0.995;

        for (int gy = 0; gy <= grid; gy++)
        {
            for (int gx = 0; gx <= grid; gx++)
            {
                double x = view.Viewport.CenterX + (gx / (double)grid * 2.0 - 1.0) * radius;
                double y = view.Viewport.CenterY + (gy / (double)grid * 2.0 - 1.0) * radius;
                double dx = x - view.Viewport.CenterX;
                double dy = y - view.Viewport.CenterY;
                if (dx * dx + dy * dy > radius * radius) continue;

                bool covered = false;
                for (int t = 0; t < triangles.Count && !covered; t++)
                    covered = Contains(triangles[t], x, y);

                if (!covered) holes++;
            }
        }

        Assert.True(holes == 0, $"球面上有 {holes} 个采样点没被任何三角形覆盖：剔除规则漏了整片区域");
    }

    [Fact]
    public void TextureUv_FollowsAtlasRowOrder()
    {
        // 行序只有一处约定（PlanetMapAtlasLayout）：第 0 行在 v=+1。
        // 这里用第 0 行第 0 列的顶点钉住它，任何一处把 v 翻过来都会被抓到。
        var mesh = new PlanetMapGlobeMesh();
        var uvs = mesh.FaceUvs(0);
        int stride = mesh.Subdivisions + 1;

        Assert.Equal(0.0, uvs[0].X, 12);
        Assert.Equal(0.0, uvs[0].Y, 12);                       // 左上角 = (u=−1, v=+1)

        Assert.Equal(1.0, uvs[stride - 1].X, 12);               // 右上角 u=+1
        Assert.Equal(0.0, uvs[stride - 1].Y, 12);

        Assert.Equal(0.0, uvs[(stride - 1) * stride].X, 12);
        Assert.Equal(1.0, uvs[(stride - 1) * stride].Y, 12);    // 左下角 t=1（v=−1）

        // 面中心（顶点落在 texel 角上，偶数细分时正中心就是一个顶点）
        int mid = (stride - 1) / 2;
        int midIndex = mid * stride + mid;
        Assert.Equal(0.5, uvs[midIndex].X, 12);
        Assert.Equal(0.5, uvs[midIndex].Y, 12);
    }

    [Fact]
    public void Seams_ShareIdenticalDirections()
    {
        // 相邻面沿棱的顶点方向必须逐位相同，否则贴图在棱上会错开半个 texel，
        // 表现为球上一道极细但连续的错位线——正是最容易归因错的那类缺陷。
        var mesh = new PlanetMapGlobeMesh(8);
        int stride = mesh.Subdivisions + 1;

        // 面 0 的四条棱，逐个顶点在其余五面里找完全相同的方向
        for (int edge = 0; edge < 4; edge++)
        {
            var dirs = mesh.FaceDirections(0);
            for (int row = 0; row < stride; row++)
            {
                int index = edge switch
                {
                    0 => row * stride + (stride - 1),          // u = +1
                    1 => row * stride,                          // u = −1
                    2 => row,                                   // v = +1 → 第 0 行
                    _ => (stride - 1) * stride + row,           // v = −1 → 最后一行
                };

                var dir = dirs[index];
                bool found = false;
                for (int other = 1; other < CubeSphere.FaceCount && !found; other++)
                {
                    var od = mesh.FaceDirections(other);
                    for (int k = 0; k < od.Length; k++)
                    {
                        if (MaxAbs(dir, od[k]) == 0.0) { found = true; break; }
                    }
                }

                // 角点由三个面共用，棱中点是两面共用；两者都必须能找到对端
                Assert.True(found, $"面 0 第 {edge} 条棱的第 {row} 个顶点在其它面里找不到完全相同的方向");
            }
        }
    }

    [Fact]
    public void SubdivisionLimits_AreEnforced()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlanetMapGlobeMesh(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlanetMapGlobeMesh(PlanetMapGlobeMesh.MaxSubdivisions + 1));

        var mesh = new PlanetMapGlobeMesh(PlanetMapGlobeMesh.DefaultSubdivisions);
        Assert.Equal(625, mesh.VerticesPerFace);
        Assert.Equal(24 * 24 * 6, mesh.MaxIndicesPerFace);
    }

    private static bool Contains((PlanetVector2 A, PlanetVector2 B, PlanetVector2 C) t, double x, double y)
    {
        double d1 = Cross(t.B.X - t.A.X, t.B.Y - t.A.Y, x - t.A.X, y - t.A.Y);
        double d2 = Cross(t.C.X - t.B.X, t.C.Y - t.B.Y, x - t.B.X, y - t.B.Y);
        double d3 = Cross(t.A.X - t.C.X, t.A.Y - t.C.Y, x - t.C.X, y - t.C.Y);

        bool anyNeg = d1 < 0 || d2 < 0 || d3 < 0;
        bool anyPos = d1 > 0 || d2 > 0 || d3 > 0;
        return !(anyNeg && anyPos);
    }

    private static double Cross(double ax, double ay, double bx, double by) => ax * by - ay * bx;

    private static double MaxAbs(in PlanetVector3 a, in PlanetVector3 b) =>
        Math.Max(Math.Abs(a.X - b.X), Math.Max(Math.Abs(a.Y - b.Y), Math.Abs(a.Z - b.Z)));
}
