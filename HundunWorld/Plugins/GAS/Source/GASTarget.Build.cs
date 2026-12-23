using Flax.Build;

public class GASTarget : GameProjectTarget
{
    public override void Init()
    {
        base.Init();
        Modules.Add("GAS");
    }
}
