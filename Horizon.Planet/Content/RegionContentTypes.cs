using System;

namespace Horizon.Planet.Content;

/// <summary>
/// 区域切平面上的二维点（米）：X=东、Z=南，与 <see cref="RegionFrame"/> 的局部轴一致。
/// <para>刻意不用 Flax 的 <c>Vector2</c>：这份模型要同时被无引擎依赖的服务端读到，
/// 一旦沾上引擎类型，服务端就只能再抄一份结构，而两份结构的第一天就开始分叉。</para>
/// </summary>
public readonly struct RegionVec2
{
    public RegionVec2(float x, float z)
    {
        X = x;
        Z = z;
    }

    public float X { get; }
    public float Z { get; }

    public bool IsFinite => float.IsFinite(X) && float.IsFinite(Z);

    public override string ToString() =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, "({0:0.##}, {1:0.##})", X, Z);
}

/// <summary>区域切平面上的三维点（米）：X=东、Y=上、Z=南。</summary>
public readonly struct RegionVec3
{
    public RegionVec3(float x, float y, float z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public float X { get; }
    public float Y { get; }
    public float Z { get; }

    public bool IsFinite => float.IsFinite(X) && float.IsFinite(Y) && float.IsFinite(Z);

    public override string ToString() =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, "({0:0.##}, {1:0.##}, {2:0.##})", X, Y, Z);
}

/// <summary>
/// 一个暴露给编辑器的参数。形状与 <c>PCGSceneParam</c> 对齐，但不依赖插件类型。
/// </summary>
public sealed class RegionParam
{
    /// <summary>参数名（图里按名字取）。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Float / Int / Bool / Vector / Text / Polygon / Spline 之一。</summary>
    public string Kind { get; set; } = "Float";

    /// <summary>标量值（Float/Int/Bool 用；Bool 以 0/1 表示）。</summary>
    public float Number { get; set; }

    /// <summary>向量值（Vector 用）。</summary>
    public RegionVec3 Vector { get; set; }

    /// <summary>
    /// 文本载荷。<c>Text</c> 是自由文本；<c>Polygon</c>/<c>Spline</c> 用
    /// <c>"x z; x z; …"</c>（米，区域局部）表示顶点。
    /// </summary>
    public string Text { get; set; } = string.Empty;

    public bool IsKnownKind =>
        Kind is "Float" or "Int" or "Bool" or "Vector" or "Text" or "Polygon" or "Spline";
}

/// <summary>多边形几何的公共判据：面积、包含、包围盒、有限性。</summary>
public static class RegionPolygonMath
{
    /// <summary>有符号面积（鞋带公式），东-南平面。</summary>
    public static double SignedArea(RegionVec2[] vertices)
    {
        if (vertices is null || vertices.Length < 3)
            return 0;

        double sum = 0;
        for (int i = 0, j = vertices.Length - 1; i < vertices.Length; j = i++)
            sum += (double)vertices[j].X * vertices[i].Z - (double)vertices[i].X * vertices[j].Z;

        return sum * 0.5;
    }

    /// <summary>点是否在多边形内（射线法；边界按"内"处理，避免编辑时点在边上闪烁）。</summary>
    public static bool Contains(RegionVec2[] vertices, double x, double z)
    {
        if (vertices is null || vertices.Length < 3)
            return false;

        bool inside = false;
        for (int i = 0, j = vertices.Length - 1; i < vertices.Length; j = i++)
        {
            double xi = vertices[i].X, zi = vertices[i].Z;
            double xj = vertices[j].X, zj = vertices[j].Z;

            // 先判"线上"：GM 把点放在边界上时，算内比算外更符合预期。
            if (OnSegment(x, z, xj, zj, xi, zi))
                return true;

            bool crosses = (zi > z) != (zj > z);
            if (!crosses)
                continue;

            double t = (z - zi) / (zj - zi);
            if (x < xi + t * (xj - xi))
                inside = !inside;
        }

        return inside;
    }

    /// <summary>多边形是否所有顶点都有限。</summary>
    public static bool IsFinite(RegionVec2[] vertices)
    {
        if (vertices is null)
            return false;

        for (int i = 0; i < vertices.Length; i++)
            if (!vertices[i].IsFinite)
                return false;

        return true;
    }

    /// <summary>包围盒（米）。空多边形返回全零。</summary>
    public static (double MinX, double MinZ, double MaxX, double MaxZ) Bounds(RegionVec2[] vertices)
    {
        if (vertices is null || vertices.Length == 0)
            return (0, 0, 0, 0);

        double minX = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxZ = double.MinValue;

        for (int i = 0; i < vertices.Length; i++)
        {
            minX = Math.Min(minX, vertices[i].X);
            minZ = Math.Min(minZ, vertices[i].Z);
            maxX = Math.Max(maxX, vertices[i].X);
            maxZ = Math.Max(maxZ, vertices[i].Z);
        }

        return (minX, minZ, maxX, maxZ);
    }

    private static bool OnSegment(double px, double pz, double ax, double az, double bx, double bz)
    {
        double cross = (bx - ax) * (pz - az) - (bz - az) * (px - ax);
        if (Math.Abs(cross) > 1e-6)
            return false;

        double dot = (px - ax) * (bx - ax) + (pz - az) * (bz - az);
        if (dot < -1e-6)
            return false;

        double lenSq = (bx - ax) * (bx - ax) + (bz - az) * (bz - az);
        return dot <= lenSq + 1e-6;
    }
}
