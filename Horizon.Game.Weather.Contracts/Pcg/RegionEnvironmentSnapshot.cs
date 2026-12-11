using Horizon.Game.Weather.Contracts.Calendar;
using Horizon.Game.Weather.Contracts.Weather;

namespace Horizon.Game.Weather.Contracts.Pcg;

/// <summary>发给区域 PCG 适配器的不可变环境值。</summary>
public sealed record RegionEnvironmentSnapshot
{
    public long RegionId { get; init; }
    public long Revision { get; init; }
    public GameDateTime DateTime { get; init; }
    public WeatherSeason Season { get; init; }
    public SolarTerm SolarTerm { get; init; }
    public int SolarTermIndex => (int)SolarTerm;
    public int DayOfSolarTerm { get; init; }
    public double SolarTermProgress { get; init; }
    public WeatherKind Weather { get; init; }
    public WeatherEcologyPhase EcologyPhase { get; init; }
    public double Intensity { get; init; }
    public double TemperatureCelsius { get; init; }
    public double Humidity { get; init; }
    public double SnowAmount { get; init; }
    public double WindSpeed { get; init; }
    public double WindDirectionDegrees { get; init; }

    /// <summary>
    /// 这份结论是否来自服务端权威时钟（区域快照外推，且未超出离线外推上限）。
    /// </summary>
    /// <remarks>
    /// 为 false 表示时辰来自本地预览/离线调试/超时冻结的钟：它能驱动镜头表现，
    /// 但不能代表"世界时间"。PCG 群落、特殊事件这类要求处处幂等的结论必须只认 true，
    /// 否则每台客户端会按各自的本地钟算出不同的时辰，同一片林子在两台机器上长得不一样。
    /// </remarks>
    public bool IsAuthoritative { get; init; }

    /// <summary>材质参数使用的连续值；变化本身不会改变生成指纹。</summary>
    public IReadOnlyDictionary<string, double> ToMaterialParameters() => new Dictionary<string, double>(StringComparer.Ordinal)
    {
        ["Temperature"] = TemperatureCelsius,
        ["Humidity"] = Humidity,
        ["SnowCover"] = SnowAmount,
        ["WindStrength"] = WindSpeed,
        ["WindDirection"] = WindDirectionDegrees,
        ["WeatherIntensity"] = Intensity,
    };
}

/// <summary>
/// 只有进入该指纹的字段变化才允许重建 PCG。连续天气值刻意不包含在内。
/// </summary>
public readonly record struct PcgGenerationFingerprint(
    long RegionId,
    int Season,
    SolarTerm GrowthTerm,
    WeatherEcologyPhase WeatherPhase,
    string GraphPath,
    int Seed,
    string GenerationParametersCanonical)
{
    public string ToStableString() =>
        $"{RegionId}|{(int)Season}|{(int)GrowthTerm}|{(int)WeatherPhase}|{GraphPath}|{Seed}|{GenerationParametersCanonical}";
}

/// <summary>生成参数与表现参数分离的映射定义。</summary>
public sealed class PcgWeatherMapping
{
    public string[] SeasonGraphs { get; set; } = new string[4];
    public Dictionary<SolarTerm, string> SolarTermGraphs { get; set; } = new();
    public Dictionary<WeatherEcologyPhase, string> WeatherPhaseGraphs { get; set; } = new();
    public int Seed { get; set; }
    public Dictionary<string, string> GenerationFloatParameters { get; set; } = new(StringComparer.Ordinal);
    public HashSet<SolarTerm> GrowthStageTerms { get; set; } = new();

    public enum GraphSource { Season, SolarTerm, WeatherPhase }

    public readonly record struct ResolvedGraph(string Path, GraphSource Source, SolarTerm? Term, WeatherEcologyPhase? Phase);

    public string ResolveGraphPath(RegionEnvironmentSnapshot environment) => ResolveGraph(environment).Path;

    public ResolvedGraph ResolveGraph(RegionEnvironmentSnapshot environment)
    {
        if (WeatherPhaseGraphs.TryGetValue(environment.EcologyPhase, out string? weatherGraph) && !string.IsNullOrWhiteSpace(weatherGraph))
            return new ResolvedGraph(weatherGraph, GraphSource.WeatherPhase, null, environment.EcologyPhase);
        if (SolarTermGraphs.TryGetValue(environment.SolarTerm, out string? termGraph) && !string.IsNullOrWhiteSpace(termGraph))
            return new ResolvedGraph(termGraph, GraphSource.SolarTerm, environment.SolarTerm, null);
        int season = (int)environment.Season;
        if (SeasonGraphs.Length == 4 && !string.IsNullOrWhiteSpace(SeasonGraphs[season]))
            return new ResolvedGraph(SeasonGraphs[season], GraphSource.Season, null, null);
        throw new InvalidOperationException($"区域 {environment.RegionId} 缺少季节 {environment.Season} 的 PCG 图映射。");
    }

    public PcgGenerationFingerprint CreateFingerprint(RegionEnvironmentSnapshot environment, string? resolvedGraph = null)
    {
        var resolved = ResolveGraph(environment);
        string graph = resolvedGraph ?? resolved.Path;

        // 只有真正参与当前图选择的生长/天气阶段才进入身份。仅季节图时，
        // 普通天气变化和未配置覆盖的节气都不会触发重建。
        SolarTerm growth = SolarTerm.BeginningOfSpring;
        if (resolved.Source == GraphSource.SolarTerm ||
            (GrowthStageTerms.Count > 0 && GrowthStageTerms.Contains(environment.SolarTerm)))
            growth = environment.SolarTerm;

        var weatherPhase = resolved.Source == GraphSource.WeatherPhase
            ? environment.EcologyPhase
            : WeatherEcologyPhase.Normal;

        var canonical = GenerationFloatParameters
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => $"{x.Key}={x.Value}")
            .Aggregate(string.Empty, (a, b) => a.Length == 0 ? b : a + ";" + b);

        // 天气图/节气图已覆盖季节基础图时，季节身份不再参与生成；
        // GrowthStageTerms 只有在实际解析图需要它时才进入指纹。
        int season = resolved.Source == GraphSource.Season ? (int)environment.Season : -1;
        if (resolved.Source == GraphSource.WeatherPhase)
            growth = SolarTerm.BeginningOfSpring;
        else if (resolved.Source == GraphSource.Season &&
                 !(GrowthStageTerms.Count > 0 && GrowthStageTerms.Contains(environment.SolarTerm)))
            growth = SolarTerm.BeginningOfSpring;

        return new PcgGenerationFingerprint(
            environment.RegionId, season, growth, weatherPhase,
            graph, Seed, canonical);
    }
}
