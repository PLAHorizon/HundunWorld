using Flax.Build;

public class WeatherEditorTarget : GameProjectEditorTarget
{
    public override void Init()
    {
        base.Init();
        Modules.Add("Weather");
    }
}
