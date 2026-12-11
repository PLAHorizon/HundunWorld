// PCG 插件 - 多边形（2D，XZ 平面）纯核
// 属于 FlaxEngine PCG 插件。见 docs/PCG_PLUGIN_DESIGN.md §5.1.42。

using System;
using System.Collections.Generic;
using System.Globalization;
using FlaxEngine;

namespace PCG.Data
{
    /// <summary>两个简单多边形之间的布尔运算种类。</summary>
    public enum PCGPolygonBooleanOp
    {
        /// <summary>并集：落在任一多边形内的点。</summary>
        Union = 0,

        /// <summary>交集：同时落在两个多边形内的点。</summary>
        Intersection = 1,

        /// <summary>差集：落在 A 内且不在 B 内的点。</summary>
        Difference = 2,
    }

    /// <summary>
    /// XZ 平面上的一个**简单多边形**（一个环、顶点按顺序首尾相连），以及"点在不在这块地里"的判定。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 对标 UE5 PCG 的 **Polygon2D** 数据类型：插件此前只有矩形区域（<c>AreaFilter</c>），于是"这片地"必须是
    /// 轴对齐的。可写描述的人心里的形状往往不是矩形——弯的河谷、<b>L 形的院子</b>、斜着的一条地界。
    /// 这个类型把"任意的地块轮廓"变成一等数据，判定就是纯算术，所以它整条都进离屏门。
    /// </para>
    /// <para>
    /// <b>只看 X 与 Z</b>（与 <c>AreaFilter</c>、流式窗口同一个口径）：俯视图是作者表达区域的方式，
    /// 高度归地形与高度筛选器管。把 Y 混进来只会把"一块地"变成一个柱体，而描述里没人这么想。
    /// </para>
    /// <para>
    /// <b>判定用射线交叉（奇偶规则）而不是凸性/绕数</b>：奇偶规则对简单多边形永远正确、且与顶点绕向无关
    /// （顺时针、逆时针给同一个答案）。凸性判定（"所有叉积同号"）在凹多边形上会**把凹进去那部分判成外面**，
    /// 而凹多边形恰恰是这里唯一值得做的形状——矩形已经覆盖了凸的情形。绕数只在自交形状上与奇偶不同，
    /// 而自交形状本就没有"里面"的直观含义（本类型不禁止自交，但自交时的答案是奇偶规则的答案，是确定的）。
    /// </para>
    /// <para>
    /// <b>边界算"里面"</b>：正好落在边或顶点上的点算命中。这不是随手定的——"沿地块边界摆一圈东西"是很自然的
    /// 用法，而纯粹靠射线交叉的话，边界上的点会随浮点误差在里/外之间翻面，同一个多边形两次跑出不同的点集。
    /// 容差按边长缩放（叉积的量纲是面积），所以大多边形上的"贴边"与小块地一样能被认出。
    /// </para>
    /// <para>
    /// <b>带洞结果</b>：布尔差（以及少数内缩）会产出一个外环加若干内环的"带洞多边形"。为了不把洞悄悄丢掉，
    /// 这个类型可以携带多个**外环**与多个**内环**：点必须在任一外环内、且不在任何内环内部才命中；
    /// 内环边界仍算命中（它也是结果边界）。<see cref="Vertices"/> / <see cref="Bounds"/> / <see cref="SignedArea"/>
    /// 仍描述第一个外环，供只关心单环的旧调用方使用；<see cref="Area"/> 与 <see cref="Contains"/> 覆盖全部环。
    /// </para>
    /// </remarks>
    public sealed class PCGPolygon
    {
        /// <summary>顶点（<c>X</c> 是世界的 X，<c>Y</c> 是世界的 Z）。按给出的顺序排列，隐式首尾相连。</summary>
        private readonly Vector2[] _vertices;

        /// <summary>外环（至少一个；空多边形没有）。布尔并集可能给出多个互不相连的外环。</summary>
        private readonly Ring[] _shells;

        /// <summary>内环（洞）；点落在其中（不含边界）就不属于结果。</summary>
        private readonly Ring[] _holes;

        /// <summary>顶点的轴对齐范围，构造时算一次——判定要在每个点上问它，不能每个点都重扫顶点表。</summary>
        private readonly Vector2 _min;

        private readonly Vector2 _max;

        /// <summary>包围盒排除用的容差，与坐标量级相称（只决定"要不要继续逐边判"）。</summary>
        private readonly float _boxTolerance;

        /// <summary>顶点的只读视图（第一个外环）。</summary>
        public IReadOnlyList<Vector2> Vertices => _vertices;

        /// <summary>顶点个数。少于 3 个就围不出一块面积。</summary>
        public int Count => _vertices?.Length ?? 0;

        /// <summary>外环个数；普通多边形为 1，空多边形为 0。</summary>
        public int ShellCount => _shells?.Length ?? 0;

        /// <summary>内环（洞）个数。</summary>
        public int HoleCount => _holes?.Length ?? 0;

        /// <summary>这个环是否围出了一块面积（顶点至少 3 个）。</summary>
        public bool IsUsable => Count >= 3;

        private PCGPolygon(Vector2[] vertices)
            : this(new[] { vertices ?? Array.Empty<Vector2>() }, Array.Empty<Vector2[]>())
        {
        }

        private PCGPolygon(Vector2[][] shells, Vector2[][] holes)
        {
            shells ??= Array.Empty<Vector2[]>();
            holes ??= Array.Empty<Vector2[]>();

            _vertices = shells.Length > 0 && shells[0] != null ? shells[0] : Array.Empty<Vector2>();

            var shellRings = new List<Ring>(shells.Length);
            for (int i = 0; i < shells.Length; i++)
            {
                if (shells[i] != null && shells[i].Length > 0)
                    shellRings.Add(new Ring(shells[i]));
            }

            var holeRings = new List<Ring>(holes.Length);
            for (int i = 0; i < holes.Length; i++)
            {
                if (holes[i] != null && holes[i].Length > 0)
                    holeRings.Add(new Ring(holes[i]));
            }

            _shells = shellRings.ToArray();
            _holes = holeRings.ToArray();

            if (_shells.Length == 0)
            {
                _min = Vector2.Zero;
                _max = Vector2.Zero;
            }
            else
            {
                var min = _shells[0].Min;
                var max = _shells[0].Max;

                for (int i = 1; i < _shells.Length; i++)
                {
                    var shell = _shells[i];

                    if (shell.Min.X < min.X) min.X = shell.Min.X;
                    if (shell.Min.Y < min.Y) min.Y = shell.Min.Y;
                    if (shell.Max.X > max.X) max.X = shell.Max.X;
                    if (shell.Max.Y > max.Y) max.Y = shell.Max.Y;
                }

                _min = min;
                _max = max;
            }

            // 关键：这个容差只用在"要不要逐边判"这一步，所以取坐标量级的千分之一——它比任何一条边的
            // 容差都宽松，因此不会把"真在边上"的点提前排除掉，而真正算在不在里的判定仍然逐边做。
            _boxTolerance = 1e-4f * Math.Max(1.0f, Math.Max(Magnitude(_min), Magnitude(_max)));
        }

        private static float Magnitude(Vector2 v) => Math.Max(Math.Abs(v.X), Math.Abs(v.Y));

        /// <summary>用一串顶点造一个多边形。</summary>
        public static PCGPolygon FromVertices(IReadOnlyList<Vector2> vertices)
        {
            if (vertices == null || vertices.Count == 0)
                return new PCGPolygon(Array.Empty<Vector2>());

            var copy = new Vector2[vertices.Count];

            for (int i = 0; i < vertices.Count; i++)
                copy[i] = vertices[i];

            return new PCGPolygon(copy);
        }

        /// <summary>
        /// 解析形如 <c>"0 0; 100 0; 100 100; 0 100"</c> 的顶点串（分号分隔顶点、顶点内是 X Z 两个数）。
        /// </summary>
        /// <param name="text">顶点串；允许换行与多余空白。</param>
        /// <param name="polygon">解析结果（失败时为<b>空多边形</b>，而不是 null——调用方少一处判空）。</param>
        /// <param name="error">失败原因；成功时为 null。</param>
        /// <remarks>
        /// 错误信息带**第几个顶点**：一块地写错一个数，报"解析失败"等于让人把整串重读一遍。
        /// 顶点数少于 3 在这里**不**算错误——"还没写完"与"写错了"是两件事，判定那一侧按"围不出面积"处理
        /// （恒不命中），作者看到的是"什么都没长出来"，比一句来路不明的报错好查。
        /// </remarks>
        public static bool TryParse(string text, out PCGPolygon polygon, out string error)
        {
            polygon = new PCGPolygon(Array.Empty<Vector2>());
            error = null;

            if (string.IsNullOrWhiteSpace(text))
            {
                error = "顶点串是空的；至少要写三个顶点，例如 \"0 0; 100 0; 100 100\"";
                return false;
            }

            var parts = text.Split(';');
            var vertices = new List<Vector2>(parts.Length);

            for (int i = 0; i < parts.Length; i++)
            {
                var piece = parts[i].Trim();

                // 末尾那个分号（或连续分号）留下的空段直接跳过：它们不是"一个顶点"，报错指不到东西。
                if (piece.Length == 0)
                    continue;

                var numbers = piece.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

                if (numbers.Length != 2)
                {
                    error = $"第 {vertices.Count + 1} 个顶点写了 {numbers.Length} 个数（要正好两个：X 与 Z）";
                    return false;
                }

                if (!TryNumber(numbers[0], out float x) || !TryNumber(numbers[1], out float z))
                {
                    error = $"第 {vertices.Count + 1} 个顶点的 \"{piece}\" 里有不是数的东西";
                    return false;
                }

                vertices.Add(new Vector2(x, z));
            }

            polygon = new PCGPolygon(vertices.ToArray());
            return true;
        }

        /// <summary>把顶点串成一句人能读的话（给节点的 "参数描述" 用）。</summary>
        public string Describe()
        {
            if (!IsUsable)
                return $"{Count} vertex/vertices (needs at least 3)";

            return $"{Count} vertices, bounds x=[{_min.X:F1},{_max.X:F1}] " +
                   $"z=[{_min.Y:F1},{_max.Y:F1}], area {Area:F1}";
        }

        /// <summary>顶点在 X 方向的最小/最大值，以及 Z（存在 <c>Y</c> 里）的最小/最大值。构造时算好，取值不重扫。</summary>
        public (Vector2 Min, Vector2 Max) Bounds => (_min, _max);

        /// <summary>包的轴对齐范围（只看 XZ，Y 留 0）——用来快速排除掉整块地之外的点。</summary>
        public BoundingBox BoundsBox
        {
            get
            {
                var (min, max) = Bounds;
                return new BoundingBox(new Vector3(min.X, 0.0f, min.Y), new Vector3(max.X, 0.0f, max.Y));
            }
        }

        /// <summary>面积（绝对值，按鞋带公式算；带洞结果会减去洞的面积）。</summary>
        public float Area
        {
            get
            {
                float area = 0.0f;

                for (int i = 0; i < _shells.Length; i++)
                    area += Math.Abs(_shells[i].SignedArea());

                for (int i = 0; i < _holes.Length; i++)
                    area -= Math.Abs(_holes[i].SignedArea());

                return Math.Max(0.0f, area);
            }
        }

        /// <summary>
        /// 有向面积：正负号就是顶点绕向（与坐标轴手性有关，所以只把它当"绕向的符号"用，不承诺顺/逆时针的具体含义）。
        /// 带洞结果只返回第一个外环的有向面积。
        /// </summary>
        public float SignedArea
        {
            get
            {
                if (Count < 3)
                    return 0.0f;

                return Ring.SignedArea(_vertices);
            }
        }

        /// <summary>
        /// 点 <c>(x, z)</c> 在不在这块地里。边界（边与顶点）算在里面；洞的内部不算，洞的边界仍算。
        /// </summary>
        /// <remarks>
        /// 少于 3 个顶点时恒 false：围不出面积的东西不命中任何点，而不是"全都命中"——
        /// 后者会让一块写坏的地把整层点放过去，从视觉上完全看不出写错了。
        /// </remarks>
        public bool Contains(float x, float z)
        {
            if (!IsUsable)
                return false;

            bool insideAnyShell = false;

            for (int i = 0; i < _shells.Length; i++)
            {
                if (!_shells[i].Contains(x, z))
                    continue;

                insideAnyShell = true;
                break;
            }

            if (!insideAnyShell)
                return false;

            // 洞的内部不属于结果；洞的边界是结果边界的一部分，所以仍算命中。
            for (int i = 0; i < _holes.Length; i++)
            {
                if (_holes[i].Contains(x, z) && !_holes[i].IsOnBoundary(x, z))
                    return false;
            }

            return true;
        }

        /// <summary>点是否落在某条线段上（含端点），带按线段长度缩放的容差。</summary>
        private static bool IsOnSegment(float x, float z, float ax, float az, float bx, float bz)
        {
            float dx = bx - ax;
            float dz = bz - az;

            // 叉积的量纲是面积，所以容差要跟着长度走：固定阈值在大块地上会把"离边几十米"也当成贴边。
            float length = MathF.Sqrt(dx * dx + dz * dz);
            float tolerance = 1e-4f * Math.Max(1.0f, length);

            float cross = dx * (z - az) - dz * (x - ax);

            if (Math.Abs(cross) > tolerance)
                return false;

            // 叉积为零只说明共线，还要落在两端之间才算"在边上"。
            float dot = (x - ax) * dx + (z - az) * dz;

            if (dot < -tolerance || dot > length * length + tolerance)
                return false;

            return true;
        }

        /// <summary>按不变文化解析一个 float：小数点与负号不能随机器区域设置变。</summary>
        private static bool TryNumber(string text, out float value) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        // ---- 简单多边形校验 -------------------------------------------------

        /// <summary>
        /// 校验"布尔/偏移能吃的输入"：至少三个顶点、单一外环、无洞、面积不退化、没有自交。
        /// </summary>
        /// <remarks>
        /// 拒绝而不是"尽量修"：自交多边形没有唯一的内外含义，硬算出来的结果无法解释，
        /// 报一句能照着改的话比给半成品安全。
        /// </remarks>
        private bool TryValidateSimple(out string error)
        {
            error = null;

            if (Count < 3)
            {
                error = $"多边形至少需要 3 个顶点（当前 {Count} 个）";
                return false;
            }

            if (ShellCount != 1 || HoleCount > 0)
            {
                error = "布尔与偏移只接受单环、不带洞的简单多边形";
                return false;
            }

            float lengthEpsilon = LengthEpsilon();
            float areaEpsilon = lengthEpsilon * lengthEpsilon;
            int n = _vertices.Length;

            for (int i = 0; i < n; i++)
            {
                var current = _vertices[i];
                var next = _vertices[(i + 1) % n];

                if (VectorDistance(current, next) <= lengthEpsilon)
                {
                    error = $"第 {i + 1} 个顶点与下一个顶点重合";
                    return false;
                }
            }

            // 自交的检查必须排在"面积退化"之前：蝴蝶结形的有向面积正好是 0，
            // 先报"面积退化"会把人引到错的方向。
            float epsilon = 1e-6f * Math.Max(1.0f, Math.Max(Magnitude(_max), Magnitude(_min)));

            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    // 相邻边本来就共享端点，不算自交。
                    if (j == i + 1 || (i == 0 && j == n - 1))
                        continue;

                    if (SegmentsTouch(_vertices[i], _vertices[(i + 1) % n],
                            _vertices[j], _vertices[(j + 1) % n], epsilon))
                    {
                        error = $"多边形自交（边 {i + 1} 与边 {j + 1} 相交）";
                        return false;
                    }
                }
            }

            if (Math.Abs(SignedArea) <= areaEpsilon)
            {
                error = "多边形面积退化为 0，无法判定内外";
                return false;
            }

            return true;
        }

        private float LengthEpsilon() =>
            1e-5f * Math.Max(1.0f, Math.Max(Magnitude(_max), Magnitude(_min)));

        private static float VectorDistance(Vector2 a, Vector2 b)
        {
            float dx = b.X - a.X;
            float dz = b.Y - a.Y;

            return MathF.Sqrt(dx * dx + dz * dz);
        }

        private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

        private static int Orientation(Vector2 a, Vector2 b, Vector2 c, float epsilon)
        {
            float cross = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

            if (cross > epsilon) return 1;
            if (cross < -epsilon) return -1;

            return 0;
        }

        private static bool OnSegmentBounds(Vector2 p, Vector2 a, Vector2 b, float epsilon)
        {
            return p.X >= Math.Min(a.X, b.X) - epsilon && p.X <= Math.Max(a.X, b.X) + epsilon &&
                   p.Y >= Math.Min(a.Y, b.Y) - epsilon && p.Y <= Math.Max(a.Y, b.Y) + epsilon;
        }

        /// <summary>两条线段是否有公共点（含端点接触）；<paramref name="epsilon"/> 是叉积量纲的容差。</summary>
        private static bool SegmentsTouch(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float epsilon)
        {
            int o1 = Orientation(a, b, c, epsilon);
            int o2 = Orientation(a, b, d, epsilon);
            int o3 = Orientation(c, d, a, epsilon);
            int o4 = Orientation(c, d, b, epsilon);

            if (o1 != o2 && o3 != o4)
                return true;

            if (o1 == 0 && OnSegmentBounds(c, a, b, epsilon)) return true;
            if (o2 == 0 && OnSegmentBounds(d, a, b, epsilon)) return true;
            if (o3 == 0 && OnSegmentBounds(a, c, d, epsilon)) return true;
            if (o4 == 0 && OnSegmentBounds(b, c, d, epsilon)) return true;

            return false;
        }

        /// <summary>求两条线段的**严格内部**交点（端点接触不算），用于把两条环切成片段。</summary>
        private static bool TrySegmentCross(
            Vector2 a, Vector2 b, Vector2 c, Vector2 d, float epsilon,
            out float t, out float u)
        {
            t = 0.0f;
            u = 0.0f;

            float rx = b.X - a.X;
            float ry = b.Y - a.Y;
            float sx = d.X - c.X;
            float sy = d.Y - c.Y;

            float denominator = rx * sy - ry * sx;

            if (Math.Abs(denominator) <= epsilon)
                return false;

            float qx = c.X - a.X;
            float qy = c.Y - a.Y;

            t = (qx * sy - qy * sx) / denominator;
            u = (qx * ry - qy * rx) / denominator;

            const float InteriorEpsilon = 1e-6f;

            return t > InteriorEpsilon && t < 1.0f - InteriorEpsilon &&
                   u > InteriorEpsilon && u < 1.0f - InteriorEpsilon;
        }

        // ---- 布尔运算（Greiner–Hormann 的"切分 + 拼接"形式） -----------------

        /// <summary>一条边上的切分点：位置与沿边的参数。</summary>
        private readonly struct EdgeCut
        {
            internal readonly Vector2 Point;
            internal readonly float Alpha;

            internal EdgeCut(Vector2 point, float alpha)
            {
                Point = point;
                Alpha = alpha;
            }
        }

        /// <summary>拼环时用的一段有向边。</summary>
        private readonly struct OutputSegment
        {
            internal readonly Vector2 Start;
            internal readonly Vector2 End;

            internal OutputSegment(Vector2 start, Vector2 end)
            {
                Start = start;
                End = end;
            }
        }

        /// <summary>
        /// 两个简单多边形之间的并/交/差。
        /// </summary>
        /// <param name="a">第一个多边形（差集里的"被减数"）。</param>
        /// <param name="b">第二个多边形。</param>
        /// <param name="op">运算种类。</param>
        /// <param name="result">结果；失败时为空多边形而不是 null。</param>
        /// <param name="error">失败原因；成功时为 null。</param>
        /// <value>
        /// 只有自交、顶点不足 3 个、面积退化或带洞/多环输入返回 false。合法但结果为空（例如不相交的交集）
        /// 返回 true 与空多边形。
        /// </value>
        /// <remarks>
        /// <para>
        /// 做法不是教科书里那套带 entry/exit 标记的链表遍历，而是等价的"边界片段拼接"：
        /// 先用交点把两个环的每条边切成小段，再按"这一小段是否在另一个多边形内"决定留不留，
        /// 最后把首尾相接的片段接回环。它表达的是同一条 Greiner–Hormann 思路，但少了标记错一步就整环丢失的风险。
        /// </para>
        /// <para>
        /// 结果支持带洞：片段接出的每个环按"被多少个别的环包含"的奇偶分层——偶数层是外环、奇数层是洞。
        /// 多个互不相连的外环（不相交的并集）也会全部保留。
        /// </para>
        /// </remarks>
        public static bool TryBoolean(
            PCGPolygon a, PCGPolygon b, PCGPolygonBooleanOp op, out PCGPolygon result, out string error)
        {
            result = new PCGPolygon(Array.Empty<Vector2>());
            error = null;

            if (a == null || b == null)
            {
                error = "参与布尔运算的多边形不能为 null";
                return false;
            }

            if (!a.TryValidateSimple(out error))
                return false;

            if (!b.TryValidateSimple(out error))
                return false;

            if (SameShape(a, b))
            {
                if (op == PCGPolygonBooleanOp.Difference)
                {
                    result = new PCGPolygon(Array.Empty<Vector2>());
                }
                else
                {
                    result = new PCGPolygon(a.CloneShellVertices(), a.CloneHoleVertices());
                }

                return true;
            }

            var edgeCutsA = MakeEdgeCuts(a._vertices);
            var edgeCutsB = MakeEdgeCuts(b._vertices);

            float epsilon = 1e-6f * Math.Max(1.0f,
                Math.Max(Math.Max(Magnitude(a._max), Magnitude(b._max)),
                    Math.Max(Magnitude(a._min), Magnitude(b._min))));

            int crossings = 0;

            for (int i = 0; i < a._vertices.Length; i++)
            {
                var a0 = a._vertices[i];
                var a1 = a._vertices[(i + 1) % a._vertices.Length];

                for (int j = 0; j < b._vertices.Length; j++)
                {
                    var b0 = b._vertices[j];
                    var b1 = b._vertices[(j + 1) % b._vertices.Length];

                    if (!TrySegmentCross(a0, a1, b0, b1, epsilon, out float tA, out float tB))
                        continue;

                    // 用 A 侧算出的点作为共享交点，两个环的切分点因此逐位相同，拼接时能精确对上。
                    var point = new Vector2(a0.X + (a1.X - a0.X) * tA, a0.Y + (a1.Y - a0.Y) * tA);

                    edgeCutsA[i].Add(new EdgeCut(point, tA));
                    edgeCutsB[j].Add(new EdgeCut(point, tB));

                    crossings++;
                }
            }

            if (crossings == 0)
                return TryBooleanWithoutCrossings(a, b, op, out result);

            var segments = new List<OutputSegment>();

            AppendSegments(edgeCutsA, a._vertices, fromA: true, b, op, epsilon, segments);
            AppendSegments(edgeCutsB, b._vertices, fromA: false, a, op, epsilon, segments);

            var loops = ChainSegments(segments, epsilon);

            if (loops.Count == 0)
            {
                result = new PCGPolygon(Array.Empty<Vector2>());
                return true;
            }

            // 按"被多少个别的环包含"分层：偶数层外环、奇数层洞。
            var shells = new List<Vector2[]>();
            var holes = new List<Vector2[]>();
            float areaEpsilon = epsilon * epsilon;

            for (int i = 0; i < loops.Count; i++)
            {
                var loop = loops[i];

                if (Math.Abs(Ring.SignedArea(loop)) <= areaEpsilon)
                    continue;

                int depth = 0;

                for (int k = 0; k < loops.Count; k++)
                {
                    if (k == i)
                        continue;

                    if (RingContainsInteriorPoint(loops[k], loop[0]))
                        depth++;
                }

                if ((depth & 1) == 0)
                    shells.Add(loop);
                else
                    holes.Add(loop);
            }

            result = shells.Count > 0
                ? new PCGPolygon(shells.ToArray(), holes.ToArray())
                : new PCGPolygon(Array.Empty<Vector2>());

            return true;
        }

        private static List<EdgeCut>[] MakeEdgeCuts(Vector2[] ring)
        {
            var cuts = new List<EdgeCut>[ring.Length];

            for (int i = 0; i < ring.Length; i++)
                cuts[i] = new List<EdgeCut> { new EdgeCut(ring[i], 0.0f) };

            return cuts;
        }

        private static void AppendSegments(
            List<EdgeCut>[] cuts, Vector2[] ring, bool fromA, PCGPolygon other,
            PCGPolygonBooleanOp op, float epsilon, List<OutputSegment> segments)
        {
            for (int edge = 0; edge < ring.Length; edge++)
            {
                var list = cuts[edge];
                list.Sort((left, right) => left.Alpha.CompareTo(right.Alpha));

                for (int k = 0; k < list.Count; k++)
                {
                    var start = list[k].Point;
                    var end = k + 1 < list.Count ? list[k + 1].Point : ring[(edge + 1) % ring.Length];

                    if (VectorDistance(start, end) <= epsilon)
                        continue;

                    var midpoint = new Vector2((start.X + end.X) * 0.5f, (start.Y + end.Y) * 0.5f);
                    bool insideOther = other.Contains(midpoint.X, midpoint.Y);

                    bool keep;
                    bool reverse = false;

                    switch (op)
                    {
                    case PCGPolygonBooleanOp.Union:
                        // 并集：留在另一个多边形外面的边界。
                        keep = !insideOther;
                        break;

                    case PCGPolygonBooleanOp.Intersection:
                        // 交集：两边都"在另一个多边形里面"的边界。
                        keep = insideOther;
                        break;

                    case PCGPolygonBooleanOp.Difference:
                        if (fromA)
                        {
                            // A − B：A 在 B 外面的边界保留原方向。
                            keep = !insideOther;
                        }
                        else
                        {
                            // B 在 A 内部的边界要反向，才围成洞而不是外环。
                            keep = insideOther;
                            reverse = true;
                        }

                        break;

                    default:
                        keep = false;
                        break;
                    }

                    if (!keep)
                        continue;

                    segments.Add(reverse
                        ? new OutputSegment(end, start)
                        : new OutputSegment(start, end));
                }
            }
        }

        private static List<Vector2[]> ChainSegments(List<OutputSegment> segments, float epsilon)
        {
            var loops = new List<Vector2[]>();

            if (segments.Count == 0)
                return loops;

            var outgoing = new Dictionary<(float X, float Y), List<int>>(segments.Count);

            for (int i = 0; i < segments.Count; i++)
            {
                var key = (segments[i].Start.X, segments[i].Start.Y);

                if (!outgoing.TryGetValue(key, out var list))
                {
                    list = new List<int>(1);
                    outgoing.Add(key, list);
                }

                list.Add(i);
            }

            var used = new bool[segments.Count];

            for (int seed = 0; seed < segments.Count; seed++)
            {
                if (used[seed])
                    continue;

                var loop = new List<Vector2>();
                var startKey = (segments[seed].Start.X, segments[seed].Start.Y);
                int current = seed;
                bool closed = false;

                while (current >= 0 && !used[current])
                {
                    used[current] = true;
                    loop.Add(segments[current].Start);

                    var endKey = (segments[current].End.X, segments[current].End.Y);

                    if (endKey.Equals(startKey))
                    {
                        closed = true;
                        break;
                    }

                    current = FindUnusedOutgoing(outgoing, endKey, used);
                }

                // 少于 3 个点、或没接回起点的碎片没有面积，直接丢掉。
                if (closed && loop.Count >= 3)
                    loops.Add(loop.ToArray());
            }

            return loops;
        }

        private static int FindUnusedOutgoing(
            Dictionary<(float X, float Y), List<int>> outgoing,
            (float X, float Y) key, bool[] used)
        {
            if (!outgoing.TryGetValue(key, out var list))
                return -1;

            for (int i = 0; i < list.Count; i++)
            {
                if (!used[list[i]])
                    return list[i];
            }

            return -1;
        }

        /// <summary>没有交点时的三种情形：一个完全包含另一个，或两者不相交。</summary>
        private static bool TryBooleanWithoutCrossings(
            PCGPolygon a, PCGPolygon b, PCGPolygonBooleanOp op, out PCGPolygon result)
        {
            bool aContainsB = a.ContainsInteriorPointOf(b);
            bool bContainsA = b.ContainsInteriorPointOf(a);

            if (aContainsB && !bContainsA)
            {
                switch (op)
                {
                case PCGPolygonBooleanOp.Union:
                    result = new PCGPolygon(a.CloneShellVertices(), a.CloneHoleVertices());
                    break;

                case PCGPolygonBooleanOp.Intersection:
                    result = new PCGPolygon(b.CloneShellVertices(), b.CloneHoleVertices());
                    break;

                default:
                {
                    // A − B：B 完全在 A 里 ⇒ A 带一个洞。
                    var holes = new List<Vector2[]>(a.CloneHoleVertices());
                    holes.AddRange(b.CloneShellVertices());
                    result = new PCGPolygon(a.CloneShellVertices(), holes.ToArray());
                    break;
                }
                }

                return true;
            }

            if (bContainsA && !aContainsB)
            {
                switch (op)
                {
                case PCGPolygonBooleanOp.Union:
                    result = new PCGPolygon(b.CloneShellVertices(), b.CloneHoleVertices());
                    break;

                case PCGPolygonBooleanOp.Intersection:
                    result = new PCGPolygon(a.CloneShellVertices(), a.CloneHoleVertices());
                    break;

                default:
                    // B − A 里的 A 是减数：B 全在 A 内 ⇒ 差集为空。
                    result = new PCGPolygon(Array.Empty<Vector2>());
                    break;
                }

                return true;
            }

            // 不相交：并集保留两块，交集为空，差集就是 A 自己。
            switch (op)
            {
            case PCGPolygonBooleanOp.Union:
            {
                var shells = new List<Vector2[]>(a.CloneShellVertices());
                shells.AddRange(b.CloneShellVertices());

                var holes = new List<Vector2[]>(a.CloneHoleVertices());
                holes.AddRange(b.CloneHoleVertices());

                result = new PCGPolygon(shells.ToArray(), holes.ToArray());
                break;
            }

            case PCGPolygonBooleanOp.Intersection:
                result = new PCGPolygon(Array.Empty<Vector2>());
                break;

            default:
                result = new PCGPolygon(a.CloneShellVertices(), a.CloneHoleVertices());
                break;
            }

            return true;
        }

        private Vector2[][] CloneShellVertices()
        {
            var result = new Vector2[_shells.Length][];

            for (int i = 0; i < _shells.Length; i++)
                result[i] = (Vector2[])_shells[i].V.Clone();

            return result;
        }

        private Vector2[][] CloneHoleVertices()
        {
            var result = new Vector2[_holes.Length][];

            for (int i = 0; i < _holes.Length; i++)
                result[i] = (Vector2[])_holes[i].V.Clone();

            return result;
        }

        /// <summary>另一个多边形是否有一个顶点（或边中点）严格落在本多边形内部。</summary>
        private bool ContainsInteriorPointOf(PCGPolygon other)
        {
            for (int s = 0; s < other._shells.Length; s++)
            {
                var ring = other._shells[s].V;

                for (int i = 0; i < ring.Length; i++)
                {
                    if (Contains(ring[i].X, ring[i].Y) && !IsOnAnyBoundary(ring[i].X, ring[i].Y))
                        return true;

                    var next = ring[(i + 1) % ring.Length];
                    float midX = (ring[i].X + next.X) * 0.5f;
                    float midZ = (ring[i].Y + next.Y) * 0.5f;

                    if (Contains(midX, midZ) && !IsOnAnyBoundary(midX, midZ))
                        return true;
                }
            }

            return false;
        }

        private bool IsOnAnyBoundary(float x, float z)
        {
            for (int i = 0; i < _shells.Length; i++)
            {
                if (_shells[i].IsOnBoundary(x, z))
                    return true;
            }

            for (int i = 0; i < _holes.Length; i++)
            {
                if (_holes[i].IsOnBoundary(x, z))
                    return true;
            }

            return false;
        }

        private static bool RingContainsInteriorPoint(Vector2[] ring, Vector2 point)
        {
            var wrapper = new Ring(ring);

            return wrapper.Contains(point.X, point.Y) && !wrapper.IsOnBoundary(point.X, point.Y);
        }

        private static bool SameShape(PCGPolygon a, PCGPolygon b)
        {
            if (a._shells.Length != b._shells.Length || a._holes.Length != b._holes.Length)
                return false;

            float tolerance = 1e-4f * Math.Max(1.0f, Math.Abs(a.Area));

            if (Math.Abs(a.Area - b.Area) > tolerance)
                return false;

            for (int i = 0; i < a._vertices.Length; i++)
            {
                if (!b.IsOnAnyBoundary(a._vertices[i].X, a._vertices[i].Y))
                    return false;
            }

            for (int i = 0; i < a._holes.Length; i++)
            {
                var ring = a._holes[i].V;

                for (int k = 0; k < ring.Length; k++)
                {
                    if (!b.IsOnAnyBoundary(ring[k].X, ring[k].Y))
                        return false;
                }
            }

            return true;
        }

        // ---- 偏移 -----------------------------------------------------------

        /// <summary>miter 连接的长度上限（相对偏移距离）；超过就沿角平分线把尖刺收回来。</summary>
        private const float MiterLimit = 4.0f;

        /// <summary>
        /// 多边形的外扩/内缩：正值为外扩、负值为内缩，拐角用 miter 连接并限制尖刺长度。
        /// </summary>
        /// <param name="polygon">输入（必须是单环简单多边形；带洞/多环会被拒绝）。</param>
        /// <param name="distance">偏移距离；负值为内缩。</param>
        /// <param name="result">结果；失败或缩穿时为空多边形而不是 null。</param>
        /// <param name="error">输入非法时给出原因；成功时为 null。</param>
        /// <value>
        /// <para>
        /// 输入非法（顶点不足、自交、带洞等）返回 false 并给出 error。
        /// </para>
        /// <para>
        /// 合法输入**总是返回 true**：内缩超过内切半径、或偏移后环自交到无法用一个简单环表达时，
        /// <paramref name="result"/> 是空多边形（<see cref="Count"/> == 0），<paramref name="error"/> 仍为 null。
        /// 这与"解析失败"是两件事——过缩是合法的"这块地没了"，而不是写错了。
        /// </para>
        /// </value>
        public static bool TryOffset(
            PCGPolygon polygon, float distance, out PCGPolygon result, out string error)
        {
            result = new PCGPolygon(Array.Empty<Vector2>());
            error = null;

            if (polygon == null)
            {
                error = "多边形不能为 null";
                return false;
            }

            if (!polygon.IsUsable)
            {
                error = $"多边形至少需要 3 个顶点（当前 {polygon.Count} 个）";
                return false;
            }

            if (polygon.ShellCount != 1 || polygon.HoleCount > 0)
            {
                error = "偏移只接受单环、不带洞的简单多边形";
                return false;
            }

            if (!polygon.TryValidateSimple(out error))
                return false;

            if (Math.Abs(distance) <= 1e-6f)
            {
                result = polygon;
                return true;
            }

            // 统一成有向面积为正，于是"正距离 = 外扩"不再依赖输入绕向。
            var ring = (Vector2[])polygon._vertices.Clone();

            if (Ring.SignedArea(ring) < 0.0f)
                Array.Reverse(ring);

            int n = ring.Length;
            var output = new Vector2[n];
            float epsilon = 1e-6f * Math.Max(1.0f, Math.Max(Magnitude(polygon._max), Magnitude(polygon._min)));

            for (int i = 0; i < n; i++)
            {
                var previous = ring[(i - 1 + n) % n];
                var current = ring[i];
                var next = ring[(i + 1) % n];

                var incoming = new Vector2(current.X - previous.X, current.Y - previous.Y);
                var outgoing = new Vector2(next.X - current.X, next.Y - current.Y);

                float incomingLength = MathF.Sqrt(incoming.X * incoming.X + incoming.Y * incoming.Y);
                float outgoingLength = MathF.Sqrt(outgoing.X * outgoing.X + outgoing.Y * outgoing.Y);

                // 逆时针环的右手侧是外法线：(dy, -dx)。
                var normalIn = new Vector2(
                    incoming.Y / incomingLength, -incoming.X / incomingLength);
                var normalOut = new Vector2(
                    outgoing.Y / outgoingLength, -outgoing.X / outgoingLength);

                // 两条偏移后的边所在的直线。
                var offsetIn = new Vector2(
                    previous.X + normalIn.X * distance, previous.Y + normalIn.Y * distance);
                var offsetOut = new Vector2(
                    current.X + normalOut.X * distance, current.Y + normalOut.Y * distance);

                float denominator = Cross(incoming, outgoing);

                Vector2 miter;

                if (Math.Abs(denominator) <= epsilon * Math.Max(1.0f, incomingLength * outgoingLength))
                {
                    // 两边几乎共线：交点不稳定，取平均法线，不制造尖刺。
                    miter = new Vector2(
                        current.X + (normalIn.X + normalOut.X) * 0.5f * distance,
                        current.Y + (normalIn.Y + normalOut.Y) * 0.5f * distance);
                }
                else
                {
                    float t = Cross(
                        new Vector2(offsetOut.X - offsetIn.X, offsetOut.Y - offsetIn.Y),
                        outgoing) / denominator;

                    miter = new Vector2(
                        offsetIn.X + incoming.X * t,
                        offsetIn.Y + incoming.Y * t);

                    // miter 限制：把交点沿"原顶点 → 交点"方向收回到上限，避免细长尖角炸出一根刺。
                    float dx = miter.X - current.X;
                    float dz = miter.Y - current.Y;
                    float miterLength = MathF.Sqrt(dx * dx + dz * dz);
                    float limit = MiterLimit * Math.Abs(distance);

                    if (miterLength > limit && miterLength > 0.0f)
                    {
                        float scale = limit / miterLength;
                        miter = new Vector2(current.X + dx * scale, current.Y + dz * scale);
                    }
                }

                output[i] = miter;
            }

            if (!TryCleanOffsetRing(output, out var cleaned))
                return true;

            // 内缩超过内切半径时，naive 的 miter 环可能"翻到中心另一侧"仍是个合法小方框；
            // 用原多边形的每条边做内缩半平面检查，能识别这种"几何上已经缩穿"的结果。
            if (distance < 0.0f && !IsInwardOffsetValid(ring, cleaned, -distance))
                return true;

            result = FromVertices(cleaned);
            return true;
        }

        /// <summary>
        /// 内缩结果是否仍落在每条原边的内缩半平面里（每个顶点到各边的有向内距都不小于内缩量）。
        /// </summary>
        /// <remarks>
        /// 这是内缩有效的**必要**条件：满足它不一定够（凹多边形还可能有别的自交），
        /// 但不满足它一定说明已经缩穿——那正是"100 m 方块内缩 60 m"会翻出一个 20 m 小方块的情形。
        /// </remarks>
        private static bool IsInwardOffsetValid(Vector2[] original, Vector2[] offsetRing, float inset)
        {
            float tolerance = 1e-3f * Math.Max(1.0f, inset);

            for (int edge = 0; edge < original.Length; edge++)
            {
                var a = original[edge];
                var b = original[(edge + 1) % original.Length];

                float dx = b.X - a.X;
                float dz = b.Y - a.Y;
                float length = MathF.Sqrt(dx * dx + dz * dz);

                if (length <= 0.0f)
                    continue;

                for (int i = 0; i < offsetRing.Length; i++)
                {
                    // 逆时针环的左侧是内部，叉积 / 边长就是有向距离。
                    float signedDistance = (dx * (offsetRing[i].Y - a.Y) - dz * (offsetRing[i].X - a.X)) / length;

                    if (signedDistance < inset - tolerance)
                        return false;
                }
            }

            return true;
        }

        /// <summary>
        /// 清理偏移后的环：去重、消除自交小环、剔除缩穿/退化结果。
        /// </summary>
        /// <returns>false 表示结果应被视为空多边形（不是错误）。</returns>
        private static bool TryCleanOffsetRing(Vector2[] input, out Vector2[] cleaned)
        {
            cleaned = Array.Empty<Vector2>();

            var ring = new List<Vector2>(input);
            float epsilon = 1e-4f * Math.Max(1.0f, MaxAbs(ring));
            RemoveDuplicateVertices(ring, epsilon);

            if (ring.Count < 3)
                return false;

            // 自交环：把环在交点处拆成两段，保留面积大的那段，重复到不再自交。
            for (int guard = 0; guard < ring.Count; guard++)
            {
                if (!TryFindSelfIntersection(ring, epsilon, out int i, out int j, out var hit))
                    break;

                var first = new List<Vector2> { hit };
                for (int k = i + 1; k <= j; k++)
                    first.Add(ring[k]);

                var second = new List<Vector2> { hit };
                for (int k = j + 1; k < ring.Count; k++)
                    second.Add(ring[k]);
                for (int k = 0; k <= i; k++)
                    second.Add(ring[k]);

                ring = Math.Abs(Ring.SignedArea(first.ToArray())) >= Math.Abs(Ring.SignedArea(second.ToArray()))
                    ? first
                    : second;

                RemoveDuplicateVertices(ring, epsilon);

                if (ring.Count < 3)
                    return false;
            }

            float area = Ring.SignedArea(ring.ToArray());

            // 面积翻成负号说明内缩已经超过内切半径：环整体反向，按空多边形处理。
            if (area <= epsilon * epsilon)
                return false;

            if (TryFindSelfIntersection(ring, epsilon, out _, out _, out _))
                return false;

            cleaned = ring.ToArray();
            return true;
        }

        private static void RemoveDuplicateVertices(List<Vector2> ring, float epsilon)
        {
            for (int i = ring.Count - 1; i >= 0; i--)
            {
                int previous = (i - 1 + ring.Count) % ring.Count;

                if (i == previous)
                    continue;

                if (VectorDistance(ring[i], ring[previous]) <= epsilon)
                    ring.RemoveAt(i);
            }
        }

        private static float MaxAbs(List<Vector2> points)
        {
            float result = 0.0f;

            for (int i = 0; i < points.Count; i++)
                result = Math.Max(result, Math.Max(Math.Abs(points[i].X), Math.Abs(points[i].Y)));

            return result;
        }

        private static bool TryFindSelfIntersection(
            List<Vector2> ring, float epsilon, out int firstEdge, out int secondEdge, out Vector2 point)
        {
            firstEdge = -1;
            secondEdge = -1;
            point = Vector2.Zero;

            int n = ring.Count;

            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    if (j == i + 1 || (i == 0 && j == n - 1))
                        continue;

                    var a = ring[i];
                    var b = ring[(i + 1) % n];
                    var c = ring[j];
                    var d = ring[(j + 1) % n];

                    if (!SegmentsTouch(a, b, c, d, epsilon * epsilon))
                        continue;

                    firstEdge = i;
                    secondEdge = j;
                    point = new Vector2((a.X + b.X + c.X + d.X) * 0.25f, (a.Y + b.Y + c.Y + d.Y) * 0.25f);
                    return true;
                }
            }

            return false;
        }

        // ---- 环 -------------------------------------------------------------

        /// <summary>一个环的顶点表与预计算的包围盒；只读。</summary>
        private sealed class Ring
        {
            internal readonly Vector2[] V;
            internal readonly Vector2 Min;
            internal readonly Vector2 Max;

            private readonly float _boxTolerance;

            internal Ring(Vector2[] vertices)
            {
                V = vertices;

                var min = vertices[0];
                var max = vertices[0];

                for (int i = 1; i < vertices.Length; i++)
                {
                    var v = vertices[i];

                    if (v.X < min.X) min.X = v.X;
                    if (v.Y < min.Y) min.Y = v.Y;
                    if (v.X > max.X) max.X = v.X;
                    if (v.Y > max.Y) max.Y = v.Y;
                }

                Min = min;
                Max = max;

                _boxTolerance = 1e-4f * Math.Max(1.0f, Math.Max(Magnitude(min), Magnitude(max)));
            }

            internal static float SignedArea(Vector2[] ring)
            {
                if (ring == null || ring.Length < 3)
                    return 0.0f;

                float sum = 0.0f;

                for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
                    sum += (ring[j].X * ring[i].Y) - (ring[i].X * ring[j].Y);

                return sum * 0.5f;
            }

            internal float SignedArea() => SignedArea(V);

            internal bool Contains(float x, float z)
            {
                if (V.Length < 3)
                    return false;

                if (x < Min.X - _boxTolerance || x > Max.X + _boxTolerance ||
                    z < Min.Y - _boxTolerance || z > Max.Y + _boxTolerance)
                {
                    return false;
                }

                bool inside = false;

                for (int i = 0, j = V.Length - 1; i < V.Length; j = i++)
                {
                    float xi = V[i].X, zi = V[i].Y;
                    float xj = V[j].X, zj = V[j].Y;

                    if (IsOnSegment(x, z, xi, zi, xj, zj))
                        return true;

                    if ((zi > z) != (zj > z))
                    {
                        float crossX = (xj - xi) * (z - zi) / (zj - zi) + xi;

                        if (x < crossX)
                            inside = !inside;
                    }
                }

                return inside;
            }

            internal bool IsOnBoundary(float x, float z)
            {
                if (V.Length < 2)
                    return false;

                for (int i = 0, j = V.Length - 1; i < V.Length; j = i++)
                {
                    if (IsOnSegment(x, z, V[i].X, V[i].Y, V[j].X, V[j].Y))
                        return true;
                }

                return false;
            }
        }
    }
}
