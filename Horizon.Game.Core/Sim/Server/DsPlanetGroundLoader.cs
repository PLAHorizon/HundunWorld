using System;
using System.Collections.Generic;
using System.IO;
using Horizon.Planet;

namespace Horizon.Game.Core.Sim.Server;

/// <summary>
/// DS 侧星球地面来源（DEM）的目录定位与装配。
/// <para>
/// 与客户端 <c>PlanetMapAtlasSource.TryResolveDemDirectory</c> 同一套候选路径与回溯深度：
/// 服务端进程（Horizon.DsHost / Flax DS 宿主）的工作目录各不相同，必须从程序目录与当前目录
/// 逐级向上找回仓库根的 <c>Data/GEBCO_2026/derived</c>（含 <c>manifest.json</c>）。
/// 显式配置（环境变量 <c>PLANET_DEM_ROOT</c> 或传入项）优先，不做静默回退以免掩盖配置错误。
/// </para>
/// </summary>
public static class DsPlanetGroundLoader
{
    /// <summary>显式指定 DEM 派生目录的环境变量名（与 Silo 口径一致）。</summary>
    public const string DemRootEnvVar = "PLANET_DEM_ROOT";

    private static readonly string[] CandidateRelativePaths =
    {
        "Data/GEBCO_2026/derived",
        "../Data/GEBCO_2026/derived",
        "Saved/dem",
        "Saved/GEBCO_2026/derived",
        "GEBCO_2026/derived",
        "dem",
    };

    private const int MaxParentSearchDepth = 5;

    /// <summary>
    /// 定位并创建星球地面来源。
    /// <para>找不到目录时返回 null，并通过 <paramref name="searched"/> 返回搜索过的路径，
    /// 便于启动日志说清"为什么 DS 没有地形"。</para>
    /// </summary>
    /// <param name="configuredRoot">显式配置的 DEM 目录（可空；环境变量 <c>PLANET_DEM_ROOT</c> 也会生效）。</param>
    /// <param name="searched">解析结果/搜索路径说明（日志用）。</param>
    public static IPlanetGroundSource? TryCreate(string? configuredRoot, out string searched)
    {
        var root = ResolveRoot(configuredRoot, out searched);
        return root is null ? null : new DemPlanetGroundSource(root);
    }

    /// <summary>解析 DEM 派生目录；找不到返回 null。</summary>
    public static string? ResolveRoot(string? configuredRoot, out string searched)
    {
        var explicitRoot = string.IsNullOrWhiteSpace(configuredRoot)
            ? Environment.GetEnvironmentVariable(DemRootEnvVar)
            : configuredRoot;

        if (!string.IsNullOrWhiteSpace(explicitRoot))
        {
            // 显式配置就是权威：即使目录无效也原样返回，让 DemPlanetGroundSource.Describe()
            // 把"配置的目录读不到"暴露出来，而不是悄悄换用别的目录。
            searched = "显式配置：" + explicitRoot!.Trim();
            return explicitRoot.Trim();
        }

        var tried = new System.Text.StringBuilder();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in EnumerateSearchRoots())
        {
            var level = root;
            for (var depth = 0; depth <= MaxParentSearchDepth && !string.IsNullOrEmpty(level); depth++)
            {
                foreach (var relative in CandidateRelativePaths)
                {
                    string path;
                    try
                    {
                        path = Path.GetFullPath(Path.Combine(level, relative));
                    }
                    catch (Exception)
                    {
                        continue;
                    }

                    if (!seen.Add(path)) continue;
                    tried.Append(path).Append("; ");
                    if (File.Exists(Path.Combine(path, "manifest.json")))
                    {
                        searched = tried.ToString();
                        return path;
                    }
                }

                level = Path.GetDirectoryName(level);
            }
        }

        // 兜底：用户目录下的按机器安装路径（与客户端地图解析同一约定）。
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var appPath = Path.Combine(appData, "HundunWorld", "dem");
        if (seen.Add(appPath))
        {
            tried.Append(appPath).Append("; ");
            if (File.Exists(Path.Combine(appPath, "manifest.json")))
            {
                searched = tried.ToString();
                return appPath;
            }
        }

        searched = tried.ToString();
        return null;
    }

    private static IEnumerable<string> EnumerateSearchRoots()
    {
        var roots = new List<string>(2);
        AddRoot(roots, AppContext.BaseDirectory);
        AddRoot(roots, Environment.CurrentDirectory);
        return roots;
    }

    private static void AddRoot(List<string> roots, string? root)
    {
        if (string.IsNullOrEmpty(root)) return;
        foreach (var existing in roots)
            if (string.Equals(existing, root, StringComparison.OrdinalIgnoreCase)) return;
        roots.Add(root);
    }
}
