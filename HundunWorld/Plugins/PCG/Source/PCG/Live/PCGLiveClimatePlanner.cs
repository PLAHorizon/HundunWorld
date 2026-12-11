// PCG 插件 - 气候规划：把"现在是一年中的哪一刻、什么天气"折成一份可签名的气候结论。
// 属于 FlaxEngine PCG 插件。见 docs/PCG_LIVE_WORLD_M5_2026-12-10.md §30。
//
// 在此之前，内容包的气候结论是**调用方手填**的（CLI 默认全零）：那等于在包里写
// "春 0°C、积雪 0%、风 0 m/s"，一份合法但没意义的声明，还进得了内容哈希。
// 这一层补的是缺的那一步——由时刻与天气**推出**结论，而不是让人替世界编造一个。
//
// 模型的三条取舍：
//   1. **只有两个来源：时刻与天气。** 不用随机数、不读全局时钟：同一组输入永远得到同一份
//      结论，所以"服务端出的包"与"内容侧再算一遍"能逐字对上（内容键会进内容哈希）。
//   2. **连续值不进口袋里的身份。** 温度/积雪/风速由 <see cref="PCGClimateState.ContentKey"/>
//      之外的字段承载（那里只有季节、节气、天气期），于是"风大了一点"不会让整片世界重掷。
//   3. **越界夹紧，不抛异常。** 天气是自然量，偶尔抖出范围是常态；为此让整包内容被拒更糟。
//      这与 <see cref="PCGClimateState.Quantize"/> 的口径一致。

using System;

namespace PCG.Live
{
    /// <summary>天气期（生态期）：写进 <see cref="PCGClimateState.EcologyPhase"/> 的那一位。</summary>
    public static class PCGClimateWeather
    {
        /// <summary>晴。</summary>
        public const int Clear = 0;

        /// <summary>雨。</summary>
        public const int Rain = 1;

        /// <summary>雪。</summary>
        public const int Snow = 2;

        /// <summary>暴风雪。</summary>
        public const int Storm = 3;

        /// <summary>天气期数量。</summary>
        public const int Count = 4;

        /// <summary>名字（日志与诊断用）。</summary>
        public static string NameOf(int phase)
        {
            switch (phase)
            {
            case Rain: return "雨";
            case Snow: return "雪";
            case Storm: return "暴风雪";
            default: return "晴";
            }
        }
    }

    /// <summary>规划所需的两个来源：一年中的哪一刻、什么天气。</summary>
    /// <remarks>
    /// 年度相位用 0..1 而不是"第几天"：宿主历法一年多少天由游戏定，插件不该假设 365。
    /// <see cref="FromDay"/> 提供一个按 360 天折算的入口，供工具与调试使用。
    /// </remarks>
    public struct PCGLiveClimateMoment
    {
        /// <summary>年度相位（0..1）；0 = 春的起点，0.25/0.5/0.75 分别为夏/秋/冬。</summary>
        public float YearPhase01;

        /// <summary>一天中的第几分钟（0..1439）。</summary>
        public int TimeOfDayMinutes;

        /// <summary>天气期（见 <see cref="PCGClimateWeather"/>）。</summary>
        public int WeatherPhase;

        /// <summary>整体温度偏移（°C）：高海拔、寒潮这类"与季节无关"的修正。</summary>
        public float TemperatureBiasC;

        /// <summary>按"第几天（1..360）+ 时刻 + 天气"组一份时刻。</summary>
        public static PCGLiveClimateMoment FromDay(
            int dayOfYear, int timeOfDayMinutes, int weatherPhase, float temperatureBiasC = 0.0f)
        {
            int day = dayOfYear < 1 ? 1 : (dayOfYear > 360 ? 360 : dayOfYear);

            return new PCGLiveClimateMoment
            {
                YearPhase01 = (day - 1) / 360.0f,
                TimeOfDayMinutes = timeOfDayMinutes,
                WeatherPhase = weatherPhase,
                TemperatureBiasC = temperatureBiasC,
            };
        }
    }

    /// <summary>
    /// 由时刻与天气推出一份气候结论。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 先把四个季节各自的基准值（温度/湿度/积雪/风速/湿润）按 <see cref="PCGSeasonBlend"/>
    /// 混出来，这样换季是渐变而不是一跳；再叠加昼夜温差与天气偏差，最后交给
    /// <see cref="PCGClimateState.Quantize"/> 定点化——单位与客户端读的那份完全一致。
    /// </para>
    /// <para>
    /// 积雪有一条简单的物理：温度高于 3°C 时按比例化掉。没有它，"夏天的雪"会出现在包里，
    /// 而客户端据此压低的植被密度就成了没人能解释的现象。
    /// </para>
    /// </remarks>
    public static class PCGLiveClimatePlanner
    {
        /// <summary>
        /// 四季基准温度（°C）。
        /// </summary>
        /// <remarks>
        /// 冬天取 -8 而不是"比秋天低一点"的 -3：晴天正午还会被昼夜曲线抬高约 4°C，
        /// 基准太暖会让"冬天晴天"算出 3°C 以上，积雪随即被判成"已化掉"——
        /// 于是整季都没有雪，而这正是玩家第一眼会注意到的错。
        /// </remarks>
        private static readonly float[] BaseTemperature = { 12.0f, 26.0f, 13.0f, -8.0f };

        /// <summary>四季基准相对湿度（0..1）。</summary>
        private static readonly float[] BaseHumidity = { 0.55f, 0.70f, 0.60f, 0.45f };

        /// <summary>四季基准积雪（0..1）。</summary>
        private static readonly float[] BaseSnow = { 0.05f, 0.00f, 0.00f, 0.60f };

        /// <summary>四季基准风速（m/s）。</summary>
        private static readonly float[] BaseWind = { 3.5f, 2.5f, 4.0f, 5.0f };

        /// <summary>四季基准地表湿润（0..1）。</summary>
        private static readonly float[] BaseWetness = { 0.50f, 0.45f, 0.55f, 0.35f };

        /// <summary>昼夜温差幅度（°C）：14:00 最高、02:00 最低。</summary>
        public const float DiurnalSwingC = 4.5f;

        /// <summary>
        /// 规划一份气候结论。
        /// </summary>
        /// <param name="moment">时刻与天气。</param>
        /// <returns>定点化的气候结论；字段一定在合法范围内。</returns>
        public static PCGClimateState Plan(in PCGLiveClimateMoment moment)
        {
            float phase = Clamp01(moment.YearPhase01);
            var blend = PCGSeasonBlend.FromPhase(phase);

            int primary = Clamp(blend.PrimarySeason, 0, PCGClimateSeason.Count - 1);
            int secondary = Clamp(blend.SecondarySeason, 0, PCGClimateSeason.Count - 1);

            float temperature = blend.Mix(BaseTemperature[primary], BaseTemperature[secondary]);
            float humidity = blend.Mix(BaseHumidity[primary], BaseHumidity[secondary]);
            float snow = blend.Mix(BaseSnow[primary], BaseSnow[secondary]);
            float wind = blend.Mix(BaseWind[primary], BaseWind[secondary]);
            float wetness = blend.Mix(BaseWetness[primary], BaseWetness[secondary]);

            int weather = Clamp(moment.WeatherPhase, 0, PCGClimateWeather.Count - 1);
            ApplyWeather(weather, ref temperature, ref humidity, ref snow, ref wind, ref wetness);

            temperature += DiurnalOffsetC(moment.TimeOfDayMinutes);
            temperature += Safe(moment.TemperatureBiasC);

            // 温度高于 3°C 时积雪按比例化掉：夏天的雪不是"另一个季节"，是没有物理的雪。
            snow *= Clamp01((3.0f - temperature) / 6.0f);

            int minutes = ClampTimeOfDay(moment.TimeOfDayMinutes);
            int season = (int)Math.Floor(phase * PCGClimateSeason.Count);

            if (season >= PCGClimateSeason.Count)
                season = PCGClimateSeason.Count - 1;

            int solarTerm = (int)Math.Floor(phase * 24.0f);

            if (solarTerm > 23)
                solarTerm = 23;

            return PCGClimateState.Quantize(
                season, phase, solarTerm, weather,
                temperature, Clamp01(humidity), Clamp01(snow), Math.Max(0.0f, wind),
                Clamp01(wetness), minutes);
        }

        /// <summary>昼夜温度偏移：14:00（840 分）最高，02:00（120 分）最低。</summary>
        public static float DiurnalOffsetC(int timeOfDayMinutes)
        {
            float minutes = ClampTimeOfDay(timeOfDayMinutes);
            float radians = (minutes - 840.0f) / 1440.0f * MathF.PI * 2.0f;
            return MathF.Cos(radians) * DiurnalSwingC;
        }

        /// <summary>按天气期叠加偏差（温度/湿度/积雪/风/湿润）。</summary>
        private static void ApplyWeather(
            int weather, ref float temperature, ref float humidity, ref float snow,
            ref float wind, ref float wetness)
        {
            switch (weather)
            {
            case PCGClimateWeather.Rain:
                temperature -= 2.0f;
                humidity += 0.25f;
                snow -= 0.20f;
                wind += 1.6f;
                wetness += 0.38f;
                break;

            case PCGClimateWeather.Snow:
                temperature -= 6.0f;
                humidity += 0.10f;
                snow += 0.45f;
                wind += 1.2f;
                wetness -= 0.08f;
                break;

            case PCGClimateWeather.Storm:
                temperature -= 9.5f;
                humidity += 0.15f;
                snow += 0.70f;
                wind += 9.0f;
                wetness -= 0.15f;
                break;

            default:
                // 晴：温度略高、空气更干；风只比基准多一点。
                temperature += 2.5f;
                humidity -= 0.12f;
                wind += 0.4f;
                wetness -= 0.12f;
                break;
            }
        }

        private static int ClampTimeOfDay(int minutes) =>
            minutes < 0 ? 0 : (minutes > 1439 ? 1439 : minutes);
        private static float Safe(float value) =>
            float.IsNaN(value) || float.IsInfinity(value) ? 0.0f : value;

        private static float Clamp01(float value)
        {
            value = Safe(value);
            return value < 0.0f ? 0.0f : (value > 1.0f ? 1.0f : value);
        }

        private static int Clamp(int value, int minimum, int maximum) =>
            value < minimum ? minimum : (value > maximum ? maximum : value);
    }
}
