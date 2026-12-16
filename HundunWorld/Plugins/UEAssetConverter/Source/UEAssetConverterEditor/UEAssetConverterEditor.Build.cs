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

        BuildNativeCode = false;

        UEAssetConverterBuildSupport.AddVendoredReferences(options);
    }
}
