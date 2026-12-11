using System;
using System.IO;
using System.Text;
using FlaxEngine;
using Horizon.Game.Weather.Contracts.Pcg;
using PCG.Live;
using Weather.Runtime;

namespace HundunWorld.Game.PCG;

/// <summary>
/// 把游戏日历/天气系统的当刻结论导出成**气候快照**，供离线出包工具（<c>--climate-from</c>）使用。
/// </summary>
/// <remarks>
/// <para>
/// 为什么要有这一步：内容包在编辑器外构建，工具读不到游戏内存；而"这片世界现在是什么天气"
/// 又不该让构建者手填。快照就是两者之间唯一的接口——写它的和读它的都走
/// <see cref="PCGLiveClimateSnapshot"/> 的同一份 <c>ToClimate</c>，不会各算一套。
/// </para>
/// <para>
/// 取的是 <c>WeatherDirector.CurrentEnvironment</c>：那是客户端已经收到的**区域权威结论**
/// （季节、节气、生态期、温度、湿度、积雪、风速），不是本地预览值。没有它时如实失败，
/// 而不是导出一份"零度无风"的假快照。
/// </para>
/// </remarks>
public static class PcgLiveClimateExport
{
    /// <summary>快照落盘目录（相对工程根）。放 <c>Saved</c> 是因为它是构建产物，不是随包发布的资产。</summary>
    public const string RelativeDirectory = "Saved/PCG/Climate";

    /// <summary>最近一次失败原因；成功时为空。</summary>
    public static string LastError { get; private set; } = string.Empty;

    /// <summary>
    /// 抓一份快照（不落盘）。
    /// </summary>
    /// <param name="snapshot">抓到的快照。</param>
    /// <param name="error">失败原因（例如天气还没同步）。</param>
    public static bool TryCapture(out PCGLiveClimateSnapshot snapshot, out string error)
    {
        snapshot = null;
        error = null;

        var environment = WeatherDirector.Instance?.CurrentEnvironment;

        if (environment == null)
        {
            error = "天气还没有当前区域环境：先 /weather sync，或等首个区域快照到达再试。";
            LastError = error;
            return false;
        }

        if (!environment.IsAuthoritative)
        {
            // 预览/本地调试/超时冻结的钟只代表这台机器的表现，不服务端世界时间。
            // 拿它导出气候，等于把"本地杜撰的时辰"写进内容包并计入内容哈希：
            // 不同客户端 / 不同构建机会得到不同群落，幂等性就此丢失。
            string authority = WeatherDirector.DescribeAuthority(
                WeatherDirector.Instance?.ClockAuthority ?? WeatherClockAuthority.Unavailable);
            error = $"当前时辰来自{authority}，未与服务端对齐：不能据此导出气候快照。" +
                    "请联网让区域快照到达（/weather sync）后再试。";
            LastError = error;
            return false;
        }

        snapshot = FromEnvironment(environment);
        LastError = string.Empty;
        return true;
    }

    /// <summary>把一份区域环境快照搬成气候快照（字段一一对应，单位已统一）。</summary>
    public static PCGLiveClimateSnapshot FromEnvironment(RegionEnvironmentSnapshot environment) =>
        new PCGLiveClimateSnapshot
        {
            RegionId = environment.RegionId,
            Season = (int)environment.Season,
            SolarTerm = (int)environment.SolarTerm,
            SolarTermProgress = (float)environment.SolarTermProgress,
            EcologyPhase = (int)environment.EcologyPhase,
            WeatherModelPhase = PCGLiveClimateSnapshot.WeatherModelPhaseOf((int)environment.EcologyPhase),
            TimeOfDayMinutes = environment.DateTime.MinuteOfDay,
            TemperatureCelsius = (float)environment.TemperatureCelsius,
            Humidity01 = (float)environment.Humidity,
            Snow01 = (float)environment.SnowAmount,
            WindSpeed = (float)environment.WindSpeed,
            CapturedAtUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Source = $"WeatherDirector/region {environment.RegionId}",
        };

    /// <summary>抓一份快照并写进 <c>Saved/PCG/Climate</c>；返回写出的绝对路径。</summary>
    /// <param name="path">写出的文件路径。</param>
    /// <param name="error">失败原因。</param>
    public static bool TryWrite(out string path, out string error)
    {
        path = string.Empty;
        error = null;

        if (!TryCapture(out var snapshot, out error))
            return false;

        try
        {
            string directory = Path.Combine(Globals.ProjectFolder, RelativeDirectory);
            Directory.CreateDirectory(directory);
            path = Path.Combine(directory, $"climate-{snapshot.RegionId}.json");
            File.WriteAllText(path, snapshot.ToJson(), new UTF8Encoding(false));
            Debug.Log($"[PCGLive] 气候快照已写出：{path}（{snapshot.Describe()}）");
            return true;
        }
        catch (Exception ex)
        {
            error = $"写气候快照失败：{ex.GetType().Name}: {ex.Message}";
            LastError = error;
            return false;
        }
    }

    /// <summary>一行摘要（<c>/pcg climate</c> 与 <c>/pcg status</c> 用）。</summary>
    public static string Describe()
    {
        if (!TryCapture(out var snapshot, out string error))
            return error;

        return snapshot.Describe();
    }
}
