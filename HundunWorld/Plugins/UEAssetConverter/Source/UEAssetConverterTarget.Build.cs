using Flax.Build;

public class UEAssetConverterTarget : GameProjectTarget
{
    public override void Init()
    {
        base.Init();

        Modules.Add("UEAssetConverter");
    }
}
