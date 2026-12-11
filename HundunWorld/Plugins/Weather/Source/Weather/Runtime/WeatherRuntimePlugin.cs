using System;
using FlaxEngine;

namespace Weather.Runtime;

/// <summary>Weather 插件运行时入口。</summary>
public sealed class WeatherRuntimePlugin : GamePlugin
{
    public static WeatherRuntimePlugin Instance { get; private set; }

    public WeatherRuntimePlugin()
    {
        _description = new PluginDescription
        {
            Name = "Weather",
            Category = "Environment",
            Author = "HundunWorld",
            Description = "Regional calendar, solar terms, deterministic weather and PCG ecology drivers.",
            Version = new Version(1, 0),
        };
    }

    public override void Initialize()
    {
        Instance = this;
        Debug.Log("[WorldWeather] Weather runtime initialized.");
        base.Initialize();
    }

    public override void Deinitialize()
    {
        Instance = null;
        base.Deinitialize();
    }
}
