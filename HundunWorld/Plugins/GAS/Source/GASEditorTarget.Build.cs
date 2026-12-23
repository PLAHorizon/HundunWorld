using Flax.Build;

public class GASEditorTarget : GameProjectEditorTarget
{
    public override void Init()
    {
        base.Init();
        Modules.Add("GAS");
    }
}
