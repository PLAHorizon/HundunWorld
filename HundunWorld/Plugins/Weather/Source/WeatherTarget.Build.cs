using Flax.Build;

public class WeatherTarget : GameProjectTarget
{
    public override void Init()
    {
        base.Init();
        Modules.Add("Weather");
    }
}
