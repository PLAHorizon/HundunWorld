using System.IO;
using Flax.Build;
using Flax.Build.NativeCpp;

public class PlanetRegionEditor : GameModule
{
    public override void Init()
    {
        base.Init();

        BuildNativeCode = false;
    }

    public override void Setup(BuildOptions options)
    {
        base.Setup(options);

        BuildNativeCode = false;
        options.ScriptingAPI.IgnoreMissingDocumentationWarnings = true;

        // 区域文档模型与分区算法在 Horizon.Planet（服务端/客户端/编辑器共用同一份）。
        AddHorizonPlanetReference(options);
    }

    /// <summary>从插件目录向上回溯查找仓库根下的 Horizon.Planet 程序集（兼容项目工作区与插件单独工作区）。</summary>
    internal static void AddHorizonPlanetReference(BuildOptions options)
    {
        string projectDir = Globals.Project != null ? Globals.Project.ProjectFolderPath : string.Empty;
        string dir = projectDir;
        for (int depth = 0; depth < 7 && !string.IsNullOrEmpty(dir); depth++)
        {
            foreach (string configuration in new[] { "Debug", "Release" })
            {
                string assembly = Path.Combine(dir, "Horizon.Planet", "bin", configuration, "net10.0", "Horizon.Planet.dll");
                if (!File.Exists(assembly)) continue;
                options.ScriptingAPI.FileReferences.Add(assembly);
                return;
            }
            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
    }
}
