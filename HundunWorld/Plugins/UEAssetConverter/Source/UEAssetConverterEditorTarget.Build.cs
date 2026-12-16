using Flax.Build;

public class UEAssetConverterEditorTarget : GameProjectEditorTarget
{
    public override void Init()
    {
        base.Init();

        Modules.Add("UEAssetConverter");
        Modules.Add("UEAssetConverterEditor");
    }
}
