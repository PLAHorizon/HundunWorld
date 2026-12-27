using Flax.Build;
using Flax.Build.NativeCpp;

/// <summary>
/// 编辑器模块：菜单入口、转换窗口与 <c>Editor.Import</c> 落盘。
/// </summary>
public class UEAssetConverterEditor : GameEditorModule
{
    public override void Setup(BuildOptions options)
    {
        base.Setup(options);

        options.PublicDependencies.Add("UEAssetConverter");

        options.ScriptingAPI.SystemReferences.Add("System.Text.Json");
        // UeEditorCmdResolver 用 Microsoft.Win32.RegistryKey 读 Epic 安装位置；
        // 该类型从 System.dll 转发到独立程序集，Flax 默认裁剪引用集不含它，漏加会报 CS1069。
        options.ScriptingAPI.SystemReferences.Add("Microsoft.Win32.Primitives");
        options.ScriptingAPI.SystemReferences.Add("Microsoft.Win32.Registry");

        BuildNativeCode = false;

        UEAssetConverterBuildSupport.AddVendoredReferences(options);
    }
}
