using Flax.Build;
using Flax.Build.NativeCpp;

public class PlanetRegionEditorEditor : GameEditorModule
{
    public override void Init()
    {
        base.Init();

        BuildNativeCode = false;
    }

    public override void Setup(BuildOptions options)
    {
        base.Setup(options);

        options.PublicDependencies.Add("PlanetRegionEditor");

        BuildNativeCode = false;
        options.ScriptingAPI.IgnoreMissingDocumentationWarnings = true;

        // 编辑器窗口要用 Horizon.Planet 里的 DEM 采样 / 六面底图生成 / 球面投影 / 分区算法。
        PlanetRegionEditor.AddHorizonPlanetReference(options);

        options.ScriptingAPI.SystemReferences.Add("System.Text.Json");
        options.ScriptingAPI.SystemReferences.Add("System.Linq");
        options.ScriptingAPI.SystemReferences.Add("System.Collections");
        options.ScriptingAPI.SystemReferences.Add("System.Runtime");
        options.ScriptingAPI.SystemReferences.Add("System.Threading");
        options.ScriptingAPI.SystemReferences.Add("System.Threading.Tasks");
    }
}
