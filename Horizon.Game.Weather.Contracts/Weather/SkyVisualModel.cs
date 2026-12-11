using Horizon.Game.Weather.Contracts.Calendar;

namespace Horizon.Game.Weather.Contracts.Weather;

/// <summary>
/// 天空盒/太阳圆盘的纯表现规则：昼夜色调、晨昏暖色、阴天去饱和与曝光。
/// 不依赖引擎，可直接离屏测试；客户端只负责把结果写进 Sky/Skybox。
/// </summary>
public static class SkyVisualModel
{
    /// <summary>夜/昼/晨昏与阴天的基础颜色（线性 0–1）。</summary>
    private static readonly (float R, float G, float B) Night = (.035f, .050f, .115f);
    private static readonly (float R, float G, float B) Day = (.660f, .790f, .960f);
    private static readonly (float R, float G, float B) Golden = (1.000f, .560f, .300f);
    private static readonly (float R, float G, float B) OvercastNight = (.055f, .065f, .085f);
    private static readonly (float R, float G, float B) OvercastDay = (.500f, .540f, .600f);

    /// <summary>季节造成的白昼半长（小时）；夏季 7.2h、冬季 4.8h、春秋 6h。</summary>
    public static double GetDayHalfLengthHours(WeatherSeason season) => season switch
    {
        WeatherSeason.Summer => 7.2,
        WeatherSeason.Winter => 4.8,
        _ => 6.0,
    };

    /// <summary>
    /// 计算某一时刻的天空表现。
    /// </summary>
    /// <param name="hourOfDay">0–24 的虚拟游戏小时，可跨日传入。</param>
    /// <param name="season">季节，用于白昼长度。</param>
    /// <param name="cloudCover">0–1 云量。</param>
    /// <param name="precipitation">0–1 降水强度。</param>
    public static SkyVisualSample Evaluate(double hourOfDay, WeatherSeason season, double cloudCover, double precipitation)
    {
        hourOfDay = NormalizeHour(hourOfDay);
        double cloud = Clamp01(cloudCover);
        double precip = Clamp01(precipitation);

        double halfDay = GetDayHalfLengthHours(season);
        // 以正午为 1、日出/日落为 0、深夜为 -1 的平滑太阳高度近似；
        // 相位夹在 ±2，避免深夜继续翻转成白天。
        double phase = Math.Clamp((hourOfDay - 12.0) / halfDay, -2.0, 2.0);
        double solar = Math.Cos(phase * Math.PI * 0.5);

        // 晨昏区间更宽，避免 18:00 后立刻全黑。
        double daylight = SmoothStep(-0.35, 0.45, solar);
        double golden = Clamp01(1.0 - Math.Abs(solar - .05) / .30) * (1.0 - cloud * .6);

        var clear = Mix(Night, Day, daylight);
        clear = Mix(clear, Golden, golden * .55);

        var overcast = Mix(OvercastNight, OvercastDay, daylight);
        var tint = Mix(clear, overcast, cloud * .85);

        // 降水再轻微压暗；阴天本身已由 overcast 颜色与曝光处理。
        double precipDarken = 1.0 - precip * .18;
        tint = (tint.R * (float)precipDarken, tint.G * (float)precipDarken, tint.B * (float)precipDarken);

        double exposure = Lerp(-3.0, 0.15, daylight) - cloud * .55 - precip * .35;
        double sunDisc = Math.Clamp(daylight * 2.4 - .25, 0, 2) * Math.Clamp(1 - cloud * 1.4, 0, 1);

        return new SkyVisualSample(
            tint.R, tint.G, tint.B,
            (float)exposure,
            (float)sunDisc,
            (float)daylight,
            (float)golden);
    }

    /// <summary>天空颜色亮度（Rec.709 近似），供诊断与测试使用。</summary>
    public static float Luminance(SkyVisualSample sample)
        => sample.TintR * .2126f + sample.TintG * .7152f + sample.TintB * .0722f;

    private static double NormalizeHour(double hour)
    {
        if (!double.IsFinite(hour)) return 0;
        hour %= 24.0;
        return hour < 0 ? hour + 24.0 : hour;
    }

    private static double Clamp01(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static (float R, float G, float B) Mix((float R, float G, float B) a, (float R, float G, float B) b, double t)
        => ((float)Lerp(a.R, b.R, t), (float)Lerp(a.G, b.G, t), (float)Lerp(a.B, b.B, t));
}

/// <summary>一帧天空表现：颜色、曝光、太阳圆盘与昼夜权重。</summary>
public readonly record struct SkyVisualSample(
    float TintR,
    float TintG,
    float TintB,
    float Exposure,
    float SunDiscScale,
    float Daylight,
    float GoldenWeight);
