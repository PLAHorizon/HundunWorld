// PCG 插件 - 磁盘上的图文件
// FlaxEngine PCG 插件的一部分。见 docs/PCG_PLUGIN_DESIGN.md §3.3 注 4。

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FlaxEngine;
using PCG.Graph;

namespace PCG.Runtime
{
    /// <summary>
    /// 把图读写成插件自己拥有的普通 JSON 文件。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 托管插件无法注册资产类型，所以图不能活在一个定制的 <c>.pcg</c> 资产里，
    /// 而经引擎的资产管线写回也没有暴露给脚本。于是
    /// 本项目选定的形状是"文件归插件所有"：它自己写这个文件，
    /// 用 <see cref="System.IO"/> 按 <see cref="PCGGraphJson"/> 的格式写，而设计者编辑的是同一个文件，
    /// 通过插件的图工具来编辑。刻意只留一条真值通道——引擎资产里不存在第二份副本，
    /// 不会有它和画布存下的那个文件互相不一致的情况。
    /// </para>
    /// <para>
    /// 文件放在 <c>&lt;project content&gt;/PCG/Graphs</c> 下，这样它们就在 Content 树里，
    /// 会进版本控制、也能按文本 diff。打包后的构建没有项目目录，
    /// 所以随构建发布图就意味着把这些文件放到构建产物旁边；<see cref="ResolvePath"/> 会去常见的几处找，
    /// 并把它试过哪些地方一起报出来，而不是只丢一句"文件找不到"。
    /// </para>
    /// </remarks>
    public static class PCGGraphFile
    {
        /// <summary>图文件在项目 Content 树里所在的子目录。</summary>
        public const string GraphsFolder = "PCG/Graphs";

        /// <summary>图文件使用的扩展名。</summary>
        public const string Extension = ".json";

        /// <summary>
        /// 载入一个图文件。
        /// </summary>
        /// <param name="path">绝对路径，或由 <see cref="ResolvePath"/> 解析的名字/相对路径。</param>
        /// <param name="graph">解析出的图，或 null。</param>
        /// <param name="error">图为什么没能载入，并列出搜索过的位置。</param>
        public static bool TryLoad(string path, out PCGGraph graph, out string error)
        {
            graph = null;
            error = null;

            if (string.IsNullOrWhiteSpace(path))
            {
                error = "No graph file path is set.";
                return false;
            }

            if (!TryResolveExisting(path, out string fullPath, out string findError))
            {
                error = findError;
                return false;
            }

            string text;
            try
            {
                text = File.ReadAllText(fullPath, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                error = $"Could not read '{fullPath}': {ex.GetType().Name}: {ex.Message}";
                return false;
            }

            if (!PCGGraphJson.TryParse(text, out graph, out error))
            {
                error = $"'{fullPath}': {error}";
                graph = null;
                return false;
            }

            return true;
        }

        /// <summary>
        /// 写出一个图文件，必要时创建所在目录。
        /// </summary>
        /// <remarks>
        /// 写入先落到一个临时名字，再移动覆盖目标。写了一半的图文件
        /// 下次载入会解析失败，看上去就像设计者的图丢了，所以这一步
        /// 刻意不是就地覆写。
        /// </remarks>
        public static bool TrySave(string path, PCGGraph graph, out string error)
        {
            error = null;

            if (graph == null)
            {
                error = "Refusing to write a null graph.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                error = "No graph file path given.";
                return false;
            }

            string fullPath = ResolvePath(path);

            try
            {
                string folder = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(folder))
                    Directory.CreateDirectory(folder);

                string temp = fullPath + ".tmp";
                File.WriteAllText(temp, PCGGraphJson.ToJson(graph), Encoding.UTF8);

                if (File.Exists(fullPath))
                    File.Delete(fullPath);

                File.Move(temp, fullPath);
            }
            catch (Exception ex)
            {
                error = $"Could not write '{fullPath}': {ex.GetType().Name}: {ex.Message}";
                return false;
            }

            return true;
        }

        /// <summary>解析出的路径上确实有图文件时为真。</summary>
        public static bool Exists(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            // 不能只看 ResolvePath：打包后的客户端没有工程 Content，图可能落在构建产物旁的
            // Data/PCG/Graphs 或可执行文件目录；不看这些位置会把"图在包里"误判成"图不存在"。
            return TryResolveExisting(path, out _, out _);
        }

        /// <summary>图文件搜索过的全部位置（排障用；打包后图找不到时直接看这一行）。</summary>
        public static string DescribeSearch(string path)
        {
            var candidates = PCGContentSearch.Candidates(path, Extension, GraphsFolder);
            return candidates.Count == 0 ? "<路径为空>" : string.Join(", ", candidates);
        }

        /// <summary>列出图目录里的图名，不带扩展名（多内容根合并去重；打包后图在 Data 镜像里也数得到）。</summary>
        public static string[] ListGraphs()
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string folder in PCGContentSearch.Folders(GraphsFolder))
            {
                try
                {
                    if (!Directory.Exists(folder))
                        continue;

                    foreach (string file in Directory.GetFiles(folder, "*" + Extension, SearchOption.TopDirectoryOnly))
                    {
                        string name = Path.GetFileNameWithoutExtension(file);

                        if (seen.Add(name))
                            names.Add(name);
                    }
                }
                catch (Exception)
                {
                    // 单个目录不可读不影响其余根。
                }
            }

            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names.ToArray();
        }

        /// <summary>新图写进的那个目录。</summary>
        public static string DefaultFolder()
        {
            string content = ProjectContentFolder();
            return string.IsNullOrEmpty(content)
                ? GraphsFolder
                : Path.Combine(content, GraphsFolder);
        }

        /// <summary>
        /// 把图名或相对路径变成完整路径。裸名字解析进图目录。
        /// </summary>
        /// <remarks>
        /// 结果要过一道 <see cref="Path.GetFullPath"/>，因为 <c>GraphsFolder</c> 为了可移植
        /// 写成斜杠，而 <see cref="Path.Combine"/> 用平台分隔符：混着写的形式
        /// （"PCG/Graphs\name.json"）能用，但在列出搜索过的路径的错误信息里读起来很难看，
        /// 设计者分不清自己是不是打错了什么。
        /// </remarks>
        public static string ResolvePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return string.Empty;

            string trimmed = path.Trim();
            string resolved;

            if (Path.IsPathRooted(trimmed))
            {
                resolved = trimmed;
            }
            else if (trimmed.IndexOf('/') >= 0 || trimmed.IndexOf('\\') >= 0)
            {
                string content = ProjectContentFolder();
                resolved = string.IsNullOrEmpty(content) ? trimmed : Path.Combine(content, trimmed);
            }
            else
            {
                resolved = Path.Combine(DefaultFolder(), trimmed);
            }

            try
            {
                return EnsureExtension(Path.GetFullPath(resolved));
            }
            catch (Exception)
            {
                // 不可用的路径（比如含非法字符）在使用它的地方报告，不在这里报告。
                return EnsureExtension(resolved);
            }
        }

        private static bool TryResolveExisting(string path, out string fullPath, out string error)
        {
            var candidates = PCGContentSearch.Candidates(path, Extension, GraphsFolder);

            for (int i = 0; i < candidates.Count; i++)
            {
                if (File.Exists(candidates[i]))
                {
                    fullPath = candidates[i];
                    error = null;
                    return true;
                }
            }

            fullPath = null;
            var builder = new StringBuilder();
            builder.Append("No graph file found for '").Append(path).Append("'. Looked in:");

            for (int i = 0; i < candidates.Count; i++)
                builder.Append(i == 0 ? " " : ", ").Append('<').Append(candidates[i]).Append('>');

            builder.Append(". New graphs go into ").Append(DefaultFolder()).Append('.');
            error = builder.ToString();
            return false;
        }

        private static string EnsureExtension(string path)
        {
            if (string.IsNullOrEmpty(path))
                return path;

            return path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? path : path + Extension;
        }

        /// <summary>项目的 Content 目录；读不到时为空字符串。</summary>
        private static string ProjectContentFolder()
        {
            try
            {
                return Globals.ProjectContentFolder;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static string ProjectFolder()
        {
            try
            {
                return Globals.ProjectFolder;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }
    }

    /// <summary>
    /// 运行期内容文件（图 / 场景文档 / 描述文件）的定位。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么不能只认工程 Content。</b>编辑器里这些是 <c>Content/PCG/…</c> 下的普通 JSON/文本文件，
    /// 而 Flax 打包只带烤过的资产：裸文本文件不会被写进包体。于是"开发机上好好的、
    /// 打包后其它客户端一律读不到图"——表现就是区域图层/散布整份文档被预检拒掉，
    /// 玩家看到的是**没被 PCG 改过的世界**，而日志里只有一句"图找不到"。
    /// </para>
    /// <para>
    /// 所以定位器按固定优先级铺开候选：先是引擎给的内容根（编辑器 Content / 包体 Content），
    /// 再是工程（或游戏）根，最后是可执行文件目录与当前工作目录；每一层都同时尝试
    /// <c>&lt;root&gt;/PCG/Graphs</c> 与 <c>&lt;root&gt;/Data/PCG/Graphs</c>。
    /// 后者是本仓打包时把裸文件镜像出来的约定（与 <c>Data/UI/Seasons</c> 同一套做法），
    /// 于是打包脚本只要把 <c>Content/PCG</c> 拷到 <c>Data/PCG</c> 就能被认出来。
    /// </para>
    /// </remarks>
    public static class PCGContentSearch
    {
        /// <summary>候选内容根的优先级顺序（去重后的绝对路径）。</summary>
        public static IReadOnlyList<string> Roots()
        {
            var roots = new List<string>(4);

            AddRoot(roots, SafeGet(() => Globals.ProjectContentFolder));
            AddRoot(roots, SafeGet(() => Globals.ProjectFolder));
            AddRoot(roots, SafeGet(() => AppDomain.CurrentDomain.BaseDirectory));
            AddRoot(roots, SafeGet(() => Environment.CurrentDirectory));

            return roots;
        }

        /// <summary>
        /// 把（裸名或相对路径）展开成一组候选绝对路径；顺序即优先级，重复项已去掉。
        /// </summary>
        /// <param name="path">裸名（<c>forest_spring</c>）或相对路径（<c>PCG/Graphs/forest_spring</c>）。</param>
        /// <param name="extension">期望的扩展名；缺了就补。</param>
        /// <param name="folder">裸名默认所在的子目录，例如 <c>PCG/Graphs</c>。</param>
        public static List<string> Candidates(string path, string extension, string folder)
        {
            var candidates = new List<string>(16);

            string trimmed = (path ?? string.Empty).Trim();

            if (trimmed.Length == 0)
                return candidates;

            if (Path.IsPathRooted(trimmed))
            {
                // 绝对路径只有一个候选：调用方明确指定了要去哪儿。
                AddCandidate(candidates, trimmed, extension);
                return candidates;
            }

            bool hasDirectory = trimmed.IndexOf('/') >= 0 || trimmed.IndexOf('\\') >= 0;
            var roots = Roots();

            for (int i = 0; i < roots.Count; i++)
            {
                string root = roots[i];

                if (hasDirectory)
                {
                    AddCandidate(candidates, Path.Combine(root, trimmed), extension);
                    continue;
                }

                AddCandidate(candidates, Path.Combine(root, folder, trimmed), extension);
                AddCandidate(candidates, Path.Combine(root, "Data", folder, trimmed), extension);
                AddCandidate(candidates, Path.Combine(root, trimmed), extension);
            }

            return candidates;
        }

        /// <summary>
        /// 某个内容子目录在所有内容根下的候选位置（用于"列出有哪些图/文档"这类枚举）。
        /// </summary>
        /// <param name="folder">相对子目录，例如 <c>PCG/Graphs</c>。</param>
        public static List<string> Folders(string folder)
        {
            var folders = new List<string>(8);
            var roots = Roots();

            for (int i = 0; i < roots.Count; i++)
            {
                AddFolder(folders, Path.Combine(roots[i], folder));
                AddFolder(folders, Path.Combine(roots[i], "Data", folder));
            }

            return folders;
        }

        private static void AddFolder(List<string> folders, string folder)
        {
            if (string.IsNullOrEmpty(folder))
                return;

            for (int i = 0; i < folders.Count; i++)
            {
                if (string.Equals(folders[i], folder, StringComparison.OrdinalIgnoreCase))
                    return;
            }

            folders.Add(folder);
        }

        private static void AddCandidate(List<string> candidates, string candidate, string extension)
        {
            if (string.IsNullOrEmpty(candidate))
                return;

            string full = candidate.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
                ? candidate
                : candidate + extension;

            try
            {
                full = Path.GetFullPath(full);
            }
            catch (Exception)
            {
                // 非法路径留在候选里，让调用方在"找不到"的报错中把它一起打出来。
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                if (string.Equals(candidates[i], full, StringComparison.OrdinalIgnoreCase))
                    return;
            }

            candidates.Add(full);
        }

        private static void AddRoot(List<string> roots, string root)
        {
            if (string.IsNullOrWhiteSpace(root))
                return;

            try
            {
                root = Path.GetFullPath(root);
            }
            catch (Exception)
            {
                return;
            }

            for (int i = 0; i < roots.Count; i++)
            {
                if (string.Equals(roots[i], root, StringComparison.OrdinalIgnoreCase))
                    return;
            }

            roots.Add(root);
        }

        private static string SafeGet(Func<string> getter)
        {
            try
            {
                return getter();
            }
            catch (Exception)
            {
                // 打包/无引擎上下文的场合（工具、单元测试）取不到就是空，不影响其余候选。
                return string.Empty;
            }
        }
    }
}
