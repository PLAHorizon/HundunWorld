using System;
using System.Globalization;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network.MessageHandlers;
using HundunWorld.Game.Planet;
using HundunWorld.Game.UI;
using Weather.Runtime;

namespace HundunWorld.Game.Social;

/// <summary>/weather 开发与 GM 入口；所有修改仍由服务端鉴权和裁决。</summary>
public static class WeatherCommandClient
{
    public static bool Handle(string[] p, string raw)
    {
        long region = PlanetRegionWatches.OwnerRegionId;
        if (p.Length >= 2 && long.TryParse(p[^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long explicitRegion) && explicitRegion > 0)
            region = explicitRegion;

        if (p.Length < 2 || p[1] == "status")
        {
            UIHelper.ShowToast(WeatherDirector.Instance?.Describe() ?? "天气导演未就绪", ToastType.Info);
            return true;
        }

        if (p[1] == "sync" || p[1] == "query")
        {
            _ = WeatherClientBridge.QueryAsync(region);
            return true;
        }

        if (p[1] == "diag" || p[1] == "diagnostics")
        {
            if (MainUIManager.Instance?.OpenWeatherDiagnostics() != true)
                UIHelper.ShowToast("运行时诊断页暂不可用", ToastType.Info);
            return true;
        }

        if (region <= 0)
        {
            UIHelper.ShowToast("无法确定 RegionId，可在命令末尾附加区域 Id", ToastType.Error);
            return true;
        }

        var msg = new WorldWeatherControlMessage { RegionId = region };
        switch (p[1])
        {
            case "advance" when p.Length >= 3 && double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double minutes):
                msg.Op = WorldWeatherControlOp.AdvanceMinutes;
                msg.GameMinutes = minutes;
                break;
            case "wait" when p.Length >= 3:
                msg.Op = p[2] switch
                {
                    "shichen" or "1" => WorldWeatherControlOp.WaitOneShichen,
                    "dusk" => WorldWeatherControlOp.WaitUntilDusk,
                    "dawn" => WorldWeatherControlOp.WaitUntilDawn,
                    _ => WorldWeatherControlOp.WaitOneShichen,
                };
                break;
            case "daylength" when p.Length >= 3 && double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds):
                msg.Op = WorldWeatherControlOp.SetDayDuration;
                msg.DayDurationSeconds = seconds;
                break;
            case "pause": msg.Op = WorldWeatherControlOp.Pause; break;
            case "resume": msg.Op = WorldWeatherControlOp.Resume; break;
            case "clear": msg.Op = WorldWeatherControlOp.ClearForcedWeather; break;
            case "force" when p.Length >= 3 && Enum.TryParse<Horizon.Game.Weather.Contracts.Weather.WeatherKind>(p[2], true, out var kind):
                msg.Op = WorldWeatherControlOp.ForceWeather;
                msg.WeatherKind = (int)kind;
                msg.Intensity = p.Length >= 4 && double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double intensity) ? intensity : .7;
                msg.DurationGameMinutes = p.Length >= 5 && double.TryParse(p[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double duration) ? duration : 240;
                break;
            case "set" when p.Length >= 7:
                msg.Op = WorldWeatherControlOp.SetDateTime;
                int.TryParse(p[2], out int year); int.TryParse(p[3], out int month); int.TryParse(p[4], out int day);
                int.TryParse(p[5], out int hour); int.TryParse(p[6], out int minute);
                msg.Year = year; msg.Month = month; msg.Day = day; msg.Hour = hour; msg.Minute = minute;
                break;
            default:
                UIHelper.ShowToast("用法：/weather status|sync|advance 分钟|wait shichen|dusk|dawn|daylength 秒|pause|resume|force 类型 [强度] [分钟]|clear|set 年 月 日 时 分 [区域Id]", ToastType.Info);
                return true;
        }

        _ = WeatherClientBridge.ControlAsync(msg);
        return true;
    }
}
