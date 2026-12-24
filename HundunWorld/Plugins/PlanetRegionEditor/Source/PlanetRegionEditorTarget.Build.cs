using Flax.Build;

public class PlanetRegionEditorTarget : GameProjectTarget
{
    public override void Init()
    {
        base.Init();

        Modules.Add("PlanetRegionEditor");
    }
}
