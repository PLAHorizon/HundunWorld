using Flax.Build;
using Flax.Build.NativeCpp;

public class Weather : GameModule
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

        string projectDir = Globals.Project != null ? Globals.Project.ProjectFolderPath : string.Empty;
        string repoDir = System.IO.Path.GetDirectoryName(projectDir.TrimEnd(System.IO.Path.DirectorySeparatorChar));
        if (!string.IsNullOrEmpty(repoDir))
        {
            foreach (string configuration in new[] { "Debug", "Release" })
            {
                string contracts = System.IO.Path.Combine(repoDir, "Horizon.Game.Weather.Contracts", "bin", configuration, "net10.0", "Horizon.Game.Weather.Contracts.dll");
                if (System.IO.File.Exists(contracts))
                {
                    options.ScriptingAPI.FileReferences.Add(contracts);
                    break;
                }
            }
        }
    }
}
