using Flax.Build;
using Flax.Build.NativeCpp;

/// <summary>
/// 转换核心模块：CUE4Parse 读取 UE 包 + 导出中间文件（PNG / glTF），不触碰编辑器 API。
/// 三方 DLL 全部固化在插件 Libs 目录，避免污染工程的 LocalLib。
/// </summary>
public class UEAssetConverter : GameModule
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
        options.ScriptingAPI.SystemReferences.Add("System.Text.Json");

        UEAssetConverterBuildSupport.AddVendoredReferences(options);
    }
}

/// <summary>
/// 两个模块共用的依赖探测：把插件 Libs 目录下的托管 DLL 全部加进编译引用。
/// 这些引用的 CopyLocal 会把 DLL 一起带到 Binaries，编辑器加载插件时才能解析到 CUE4Parse。
/// </summary>
public static class UEAssetConverterBuildSupport
{
    /// <summary>Libs 目录的绝对路径；解析不出来时返回 null。</summary>
    public static string LibsFolder
    {
        get
        {
            string projectDir = Globals.Project != null ? Globals.Project.ProjectFolderPath : null;
            if (string.IsNullOrEmpty(projectDir))
                return null;

            return System.IO.Path.Combine(projectDir, "Plugins", "UEAssetConverter", "Libs");
        }
    }

    public static void AddVendoredReferences(BuildOptions options)
    {
        string libs = LibsFolder;
        if (string.IsNullOrEmpty(libs) || !System.IO.Directory.Exists(libs))
        {
            Log.Warning("UEAssetConverter: 找不到插件依赖目录 " + (libs ?? "<project>/Plugins/UEAssetConverter/Libs") + "，转换功能将无法运行。");
            return;
        }

        foreach (string dll in System.IO.Directory.GetFiles(libs, "*.dll"))
        {
            options.ScriptingAPI.FileReferences.Add(dll);
        }
    }
}
