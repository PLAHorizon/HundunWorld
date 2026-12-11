using System;

namespace Horizon.Planet.Content;

/// <summary>
/// 把 <see cref="TerrainOverlay"/> 变成可高频求值的"高度增量"函数。
/// <para><b>为什么不是高度图：</b>一次编辑是几十条算子，不是 1 MB 的 509² float。
/// 采样端每次重算，所以它天然与平台无关，也不会把某台机器的浮点误差写进世界。</para>
/// <para><b>线程模型：</b>patch 生成是并行的，求值必须只读。这里用不可变快照 + 原子换指针：
/// <see cref="Update"/> 建好新快照再整体替换，读侧永远看到完整的一版。</para>
/// </summary>
public sealed class HeightOverlay
{
    /// <summary>算子影响域的索引格边长（米）。</summary>
    private const double CellSizeM = 512.0;

    /// <summary>靠近区域边界时的强制羽化宽度（米）：保证两个区的接缝回到基础地形。</summary>
    private const double EdgeFeatherM = 150.0;

    private readonly RegionKey _key;
    private readonly long _radiusCm;
    private readonly double _halfExtentXM;
    private readonly double _halfExtentZM;

    private volatile Snapshot _snapshot;

    /// <summary>建一个空覆盖层（GM 尚未编辑时就是它）。</summary>
    public HeightOverlay(RegionKey key, long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        _key = key;
        _radiusCm = radiusCm;

        RegionBoundsM(key, radiusCm, out _halfExtentXM, out _halfExtentZM);
        _snapshot = Snapshot.Empty;
    }

    /// <summary>所属区域。</summary>
    public RegionKey Region => _key;

    /// <summary>当前是否没有任何算子。</summary>
    public bool IsEmpty => _snapshot.Ops.Length == 0;

    /// <summary>算子在区域切平面里的东向半跨度（米），供编辑工具做边界提示。</summary>
    public double HalfExtentXM => _halfExtentXM;

    /// <summary>算子在区域切平面里的南向半跨度（米）。</summary>
    public double HalfExtentZM => _halfExtentZM;

    /// <summary>整体替换算子集合（编辑提交 / 预览时调用）。</summary>
    public void Update(TerrainOverlay? overlay)
    {
        _snapshot = Build(overlay);
    }

    /// <summary>
    /// 求某点的地形增量（厘米）。<paramref name="baseElevationCm"/> 是叠加前的高程，
    /// Flatten/Plateau 需要它才知道"要压到哪儿"。
    /// </summary>
    public double DeltaCm(double eastM, double southM, double baseElevationCm)
    {
        var snapshot = _snapshot;
        if (snapshot.Ops.Length == 0)
            return 0.0;

        // 区域边界羽化：编辑到边的山必须回到零，否则邻区看不到它、接缝就是一道断崖。
        double edge = Math.Min(_halfExtentXM - Math.Abs(eastM), _halfExtentZM - Math.Abs(southM));
        if (edge <= 0)
            return 0.0;

        double edgeWeight = edge >= EdgeFeatherM ? 1.0 : SmoothStep(edge / EdgeFeatherM);

        var bucket = snapshot.BucketAt(eastM, southM);
        if (bucket is null || bucket.Count == 0)
            return 0.0;

        double accumulated = 0.0;

        for (int i = 0; i < bucket.Count; i++)
        {
            int index = bucket[i];
            var op = snapshot.Ops[index];

            double dx = eastM - op.X;
            double dz = southM - op.Z;
            double radius = op.Radius;
            double distanceSq = dx * dx + dz * dz;

            if (distanceSq > radius * radius)
                continue;

            double distance = Math.Sqrt(distanceSq);
            double falloff = op.Falloff;
            if (falloff < 0.02) falloff = 0.02;
            else if (falloff > 1.0) falloff = 1.0;

            double inner = radius * (1.0 - falloff);
            double weight;
            if (distance <= inner)
            {
                weight = 1.0;
            }
            else
            {
                double t = (distance - inner) / Math.Max(1e-6, radius - inner);
                weight = 1.0 - SmoothStep(t);
            }

            if (weight <= 0)
                continue;

            double strengthCm = (double)op.Strength * 100.0;
            double current = baseElevationCm + accumulated;

            switch (op.Kind)
            {
            case HeightOpKind.Raise:
                accumulated += strengthCm * weight;
                break;

            case HeightOpKind.Lower:
                accumulated -= strengthCm * weight;
                break;

            case HeightOpKind.Carve:
                accumulated -= strengthCm * weight * weight;
                break;

            case HeightOpKind.Ridge:
                // 径向三峰：比单峰更像山脊，且只依赖距离，跨平台逐位一致。
                accumulated += strengthCm * weight * (0.5 + 0.5 * Math.Cos(2.0 * Math.PI * 3.0 * distance / radius));
                break;

            case HeightOpKind.Flatten:
                accumulated += (strengthCm - current) * weight;
                break;

            case HeightOpKind.Plateau:
                if (current < strengthCm)
                    accumulated += (strengthCm - current) * weight;
                break;
            }
        }

        return accumulated * edgeWeight;
    }

    /// <summary>用单位方向求增量（服务端/单点查询走这条；patch 生成走局部坐标那条，省一次反投影）。</summary>
    public double DeltaCm(in PlanetVector3 unitDirection, double baseElevationCm)
    {
        if (_snapshot.Ops.Length == 0)
            return 0.0;

        var frame = RegionFrame.Build(_key, _radiusCm);
        PlanetVector3 global = unitDirection * _radiusCm;
        PlanetVector3 local = frame.LocalFromGlobalCm(global);
        return DeltaCm(local.X / 100.0, local.Z / 100.0, baseElevationCm);
    }

    /// <summary>某个矩形（米）是否被任何算子覆盖——脏 patch 判定用。</summary>
    public bool AffectsRect(double minXM, double minZM, double maxXM, double maxZM)
    {
        var snapshot = _snapshot;
        if (snapshot.Ops.Length == 0)
            return false;

        if (maxXM < snapshot.MinXM || minXM > snapshot.MaxXM ||
            maxZM < snapshot.MinZM || minZM > snapshot.MaxZM)
            return false;

        for (int i = 0; i < snapshot.Ops.Length; i++)
        {
            var op = snapshot.Ops[i];
            if (op.X + op.Radius < minXM || op.X - op.Radius > maxXM ||
                op.Z + op.Radius < minZM || op.Z - op.Radius > maxZM)
                continue;

            return true;
        }

        return false;
    }

    /// <summary>算子覆盖的粗略包围盒（米）；空覆盖层返回全零。</summary>
    public (double MinX, double MinZ, double MaxX, double MaxZ) BoundsM
    {
        get
        {
            var snapshot = _snapshot;
            return snapshot.Ops.Length == 0
                ? (0, 0, 0, 0)
                : (snapshot.MinXM, snapshot.MinZM, snapshot.MaxXM, snapshot.MaxZM);
        }
    }

    // ───────────────────────── 快照 ─────────────────────────

    private Snapshot Build(TerrainOverlay? overlay)
    {
        var ops = overlay?.Ops;
        if (ops is null || ops.Length == 0)
            return Snapshot.Empty;

        // 先数一遍有效算子，避免为无效项分配。
        int valid = 0;
        for (int i = 0; i < ops.Length; i++)
        {
            var op = ops[i];
            if (!op.IsFinite || op.Radius <= 0)
                continue;
            valid++;
        }

        if (valid == 0)
            return Snapshot.Empty;

        var kept = new HeightOp[valid];
        int cursor = 0;
        double minX = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxZ = double.MinValue;

        for (int i = 0; i < ops.Length; i++)
        {
            var op = ops[i];
            if (!op.IsFinite || op.Radius <= 0)
                continue;

            kept[cursor++] = op;
            minX = Math.Min(minX, op.X - op.Radius);
            minZ = Math.Min(minZ, op.Z - op.Radius);
            maxX = Math.Max(maxX, op.X + op.Radius);
            maxZ = Math.Max(maxZ, op.Z + op.Radius);
        }

        // 索引网格按算子包围盒开，不按整个区域：区域 8 km、格子 512 m 也就 16×16。
        double originX = Math.Floor(minX / CellSizeM) * CellSizeM;
        double originZ = Math.Floor(minZ / CellSizeM) * CellSizeM;
        int cellsX = Math.Max(1, (int)Math.Ceiling((maxX - originX) / CellSizeM));
        int cellsZ = Math.Max(1, (int)Math.Ceiling((maxZ - originZ) / CellSizeM));

        // 防御：异常数据不该把内存打爆（校验器另有上限，这里再兜一层）。
        if ((long)cellsX * cellsZ > 1 << 20)
            return Snapshot.Empty;

        var buckets = new System.Collections.Generic.List<int>?[cellsX * cellsZ];

        for (int i = 0; i < kept.Length; i++)
        {
            var op = kept[i];
            int x0 = ClampCell((int)Math.Floor((op.X - op.Radius - originX) / CellSizeM), cellsX);
            int x1 = ClampCell((int)Math.Floor((op.X + op.Radius - originX) / CellSizeM), cellsX);
            int z0 = ClampCell((int)Math.Floor((op.Z - op.Radius - originZ) / CellSizeM), cellsZ);
            int z1 = ClampCell((int)Math.Floor((op.Z + op.Radius - originZ) / CellSizeM), cellsZ);

            for (int z = z0; z <= z1; z++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    int cell = z * cellsX + x;
                    (buckets[cell] ??= new System.Collections.Generic.List<int>(4)).Add(i);
                }
            }
        }

        return new Snapshot(kept, buckets, cellsX, cellsZ, originX, originZ, minX, minZ, maxX, maxZ);
    }

    private static int ClampCell(int value, int count) => value < 0 ? 0 : (value >= count ? count - 1 : value);

    private static double SmoothStep(double t)
    {
        if (t <= 0) return 0.0;
        if (t >= 1) return 1.0;
        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>区域切平面的半跨度（米）：四角反投影后取最大绝对值。</summary>
    private static void RegionBoundsM(RegionKey key, long radiusCm, out double halfX, out double halfZ)
    {
        var frame = RegionFrame.Build(key, radiusCm);
        halfX = 0;
        halfZ = 0;

        for (int corner = 0; corner < 4; corner++)
        {
            PlanetVector3 surface = key.CornerDirection(corner) * radiusCm;
            PlanetVector3 local = frame.LocalFromGlobalCm(surface);
            halfX = Math.Max(halfX, Math.Abs(local.X) / 100.0);
            halfZ = Math.Max(halfZ, Math.Abs(local.Z) / 100.0);
        }
    }

    private sealed class Snapshot
    {
        public static readonly Snapshot Empty =
            new Snapshot(Array.Empty<HeightOp>(), Array.Empty<System.Collections.Generic.List<int>?>(),
                         0, 0, 0, 0, 0, 0, 0, 0);

        private readonly System.Collections.Generic.List<int>?[] _buckets;
        private readonly int _cellsX;
        private readonly int _cellsZ;
        private readonly double _originX;
        private readonly double _originZ;

        public Snapshot(HeightOp[] ops, System.Collections.Generic.List<int>?[] buckets,
                        int cellsX, int cellsZ, double originX, double originZ,
                        double minX, double minZ, double maxX, double maxZ)
        {
            Ops = ops;
            _buckets = buckets;
            _cellsX = cellsX;
            _cellsZ = cellsZ;
            _originX = originX;
            _originZ = originZ;
            MinXM = minX;
            MinZM = minZ;
            MaxXM = maxX;
            MaxZM = maxZ;
        }

        public HeightOp[] Ops { get; }
        public double MinXM { get; }
        public double MinZM { get; }
        public double MaxXM { get; }
        public double MaxZM { get; }

        public System.Collections.Generic.List<int>? BucketAt(double eastM, double southM)
        {
            if (_cellsX <= 0 || _cellsZ <= 0)
                return null;

            int x = (int)Math.Floor((eastM - _originX) / CellSizeM);
            int z = (int)Math.Floor((southM - _originZ) / CellSizeM);

            if (x < 0 || z < 0 || x >= _cellsX || z >= _cellsZ)
                return null;

            return _buckets[z * _cellsX + x];
        }
    }
}
