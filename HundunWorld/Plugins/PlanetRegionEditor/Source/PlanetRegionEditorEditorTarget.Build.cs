using Flax.Build;

public class PlanetRegionEditorEditorTarget : GameProjectEditorTarget
{
    public override void Init()
    {
        base.Init();

        Modules.Add("PlanetRegionEditor");
        Modules.Add("PlanetRegionEditorEditor");
    }
}
