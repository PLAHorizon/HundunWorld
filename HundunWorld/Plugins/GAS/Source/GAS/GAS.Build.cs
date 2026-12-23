using Flax.Build;
using Flax.Build.NativeCpp;
using System.IO;

public class GAS : GameModule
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
        options.ScriptingAPI.SystemReferences.Add("System.Collections");
        options.ScriptingAPI.SystemReferences.Add("System.Linq");
        options.ScriptingAPI.SystemReferences.Add("System.Runtime");
        options.ScriptingAPI.SystemReferences.Add("System.Numerics.Vectors");

        // 从插件目录向上回溯查找仓库根下的契约程序集（同时兼容项目工作区与插件单独工作区构建）。
        string projectDir = Globals.Project != null ? Globals.Project.ProjectFolderPath : string.Empty;
        string dir = projectDir;
        for (int depth = 0; depth < 6 && !string.IsNullOrEmpty(dir); depth++)
        {
            foreach (string configuration in new[] { "Debug", "Release" })
            {
                string contracts = Path.Combine(dir, "Horizon.Game.GAS.Contracts", "bin", configuration, "net10.0", "Horizon.Game.GAS.Contracts.dll");
                if (File.Exists(contracts))
                {
                    options.ScriptingAPI.FileReferences.Add(contracts);
                    dir = null;
                    break;
                }
            }
            if (string.IsNullOrEmpty(dir))
                break;
            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        // 动作定义 JSON 解析使用引擎内置 Newtonsoft.Json，与 Weather 插件同一份程序集。
        string newtonsoft = @"C:\Program Files (x86)\Flax\Flax_1.13\Source\Platforms\DotNet\Newtonsoft.Json.dll";
        if (File.Exists(newtonsoft))
            options.ScriptingAPI.FileReferences.Add(newtonsoft);
    }
}
