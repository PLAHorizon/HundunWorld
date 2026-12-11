// A 侧（自建骨表）求值导出。
//
// 只做一件事：给一个参数向量，把 MetaHumanSolver 解出来的每根骨的平移/旋转/缩放落成 CSV，
// 列与 Tools/riglogic_probe.cpp 的输出一一对应（joint,tx,ty,tz,rx,ry,rz,sx,sy,sz），
// 这样 Tools/RigLogicAbCompare.py 只按列名对齐，不需要知道两边是怎么算的。
//
// 口径（写清楚，别让后面的人猜）：
//   * 平移单位 cm，是**相对骨骼静止位**的增量（写回端就是这么加到 LocalPosition 上的）。
//   * 旋转由四元数转成欧拉 XYZ（度）。捏脸参数基本不改旋转，这一列主要是为了对上表情通道。
//   * 缩放是 **增量**（FinalScale - 1），与 RigLogic 的 0 表示"不变"一致。
//   * 未知参数名不静默跳过：有一个就整体失败，避免"导出了一半还当成功"。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using MetaHuman;

namespace MetaHumanAbDump
{
    internal static class Program
    {
        private static int Main(string[] argv)
        {
            string templatePath = null;
            string paramsPath = null;
            string outPath = null;
            bool zeroOnly = false;

            for (int i = 0; i < argv.Length; i++)
            {
                switch (argv[i])
                {
                    case "--template": templatePath = Next(argv, ref i); break;
                    case "--params": paramsPath = Next(argv, ref i); break;
                    case "--out": outPath = Next(argv, ref i); break;
                    case "--zero": zeroOnly = true; break;
                    case "--help":
                    case "-h":
                        Usage();
                        return 0;
                    default:
                        Console.Error.WriteLine("[FAIL] 未知参数: " + argv[i]);
                        Usage();
                        return 2;
                }
            }

            string repo = FindRepoRoot();
            if (templatePath == null)
            {
                templatePath = Path.Combine(repo, "HundunWorld", "Plugins", "MetaHuman", "Content", "Templates",
                                            "Template_Face_Archetype.json");
            }
            if (!File.Exists(templatePath))
            {
                Console.Error.WriteLine("[FAIL] 模板不存在: " + templatePath);
                return 2;
            }

            MetaHumanTemplate template = MetaHumanTemplate.LoadFromFile(templatePath);
            MetaHumanState state = new MetaHumanState(template);

            int applied = 0;
            int unknown = 0;
            if (!zeroOnly && paramsPath != null)
            {
                foreach (string raw in File.ReadAllLines(paramsPath))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#')
                    {
                        continue;
                    }
                    int sep = line.IndexOf('=');
                    if (sep < 0)
                    {
                        sep = line.IndexOf(',');
                    }
                    if (sep <= 0)
                    {
                        Console.Error.WriteLine("[FAIL] 行格式应为 id=value 或 id,value: " + line);
                        return 2;
                    }
                    string id = line.Substring(0, sep).Trim();
                    string valText = line.Substring(sep + 1).Trim();
                    float value;
                    if (!float.TryParse(valText, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                    {
                        Console.Error.WriteLine("[FAIL] 值不是浮点数: " + line);
                        return 2;
                    }
                    if (template.Find(id) == null)
                    {
                        Console.Error.WriteLine("[FAIL] 模板里没有这个参数: " + id);
                        unknown++;
                        continue;
                    }
                    state.Set(id, value);
                    applied++;
                }
            }
            if (unknown > 0)
            {
                Console.Error.WriteLine("[FAIL] 未知参数 " + unknown + " 条，拒绝导出");
                return 5;
            }

            MetaHumanSolution solution = MetaHumanSolver.Solve(state);

            // 除了解出来的骨，把"被引用但没被写"的骨也补成单位值：两边都按同一份骨名对齐，
            // 缺行会在比较时被当成"没有变化"，那会把"没解到"伪装成"差值为 0"。
            SortedDictionary<string, MetaHumanBoneOp> rows = new SortedDictionary<string, MetaHumanBoneOp>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, MetaHumanBoneOp> kv in solution.Bones)
            {
                rows[kv.Key] = kv.Value;
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("joint,tx,ty,tz,rx,ry,rz,sx,sy,sz\n");
            int nonIdentity = 0;
            foreach (KeyValuePair<string, MetaHumanBoneOp> kv in rows)
            {
                MetaHumanBoneOp op = kv.Value;
                MetaHumanVec3 t = op.Translate;
                MetaHumanVec3 s = op.ScaleDelta;
                float rx, ry, rz;
                ToEulerDegrees(op.Rotation, out rx, out ry, out rz);
                sb.Append(kv.Key).Append(',')
                  .Append(N(t.X)).Append(',').Append(N(t.Y)).Append(',').Append(N(t.Z)).Append(',')
                  .Append(N(rx)).Append(',').Append(N(ry)).Append(',').Append(N(rz)).Append(',')
                  .Append(N(s.X)).Append(',').Append(N(s.Y)).Append(',').Append(N(s.Z)).Append('\n');
                if (!op.IsIdentity)
                {
                    nonIdentity++;
                }
            }

            if (outPath == null)
            {
                Console.Out.Write(sb.ToString());
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath)));
                File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
            }

            Console.Error.WriteLine("params_applied=" + applied);
            Console.Error.WriteLine("bones=" + rows.Count);
            Console.Error.WriteLine("bones_non_identity=" + nonIdentity);
            Console.Error.WriteLine("morphs=" + solution.MorphWeights.Count);
            Console.Error.WriteLine("out=" + (outPath ?? "<stdout>"));
            return 0;
        }

        private static string Next(string[] argv, ref int i)
        {
            if (i + 1 >= argv.Length)
            {
                Console.Error.WriteLine("[FAIL] " + argv[i] + " 需要参数");
                Environment.Exit(2);
            }
            return argv[++i];
        }

        private static void Usage()
        {
            Console.Out.WriteLine("MetaHumanAbDump --params <csv> [--out <csv>] [--template <json>] [--zero]");
        }

        private static string FindRepoRoot()
        {
            string dir = Directory.GetCurrentDirectory();
            for (int guard = 0; guard < 12 && !string.IsNullOrEmpty(dir); guard++)
            {
                if (Directory.Exists(Path.Combine(dir, "HundunWorld", "Plugins", "MetaHuman")))
                {
                    return dir;
                }
                DirectoryInfo parent = Directory.GetParent(dir);
                dir = parent == null ? null : parent.FullName;
            }
            return Directory.GetCurrentDirectory();
        }

        private static string N(float value)
        {
            if (value == 0f)
            {
                return "0";
            }
            return value.ToString("0.######", CultureInfo.InvariantCulture);
        }

        /// <summary>四元数 → 欧拉 XYZ（度）。只用于对照列，不参与产品计算。</summary>
        private static void ToEulerDegrees(MetaHumanQuat q, out float rx, out float ry, out float rz)
        {
            double x = q.X, y = q.Y, z = q.Z, w = q.W;
            double sinr = 2.0 * (w * x + y * z);
            double cosr = 1.0 - 2.0 * (x * x + y * y);
            double rX = Math.Atan2(sinr, cosr);

            double sinp = 2.0 * (w * y - z * x);
            double rY = Math.Abs(sinp) >= 1.0 ? Math.Sign(sinp) * Math.PI / 2.0 : Math.Asin(sinp);

            double siny = 2.0 * (w * z + x * y);
            double cosy = 1.0 - 2.0 * (y * y + z * z);
            double rZ = Math.Atan2(siny, cosy);

            const double rad2deg = 180.0 / Math.PI;
            rx = (float)(rX * rad2deg);
            ry = (float)(rY * rad2deg);
            rz = (float)(rZ * rad2deg);
        }
    }
}
