// PCG 插件 - 线上气候状态（服务端签发、客户端只读的一小份世界结论）
// 属于 FlaxEngine PCG 插件。见 docs/PCG_LIVE_WORLD_M3_2026-12-07.md §3。
//
// UE5 的 PCG 把"内容"拆成两半：图（Graph / Graph Instance）与喂给图的输入。季节、节气、
// 天气这类输入在 UE 里通常靠蓝图或 GameMode 往 Graph Parameter 上写，于是**同一片林子**
// 长什么样取决于客户端那份逻辑，服务端既算不出来也验不了。
//
// 这里换一个方向：把"现在是第几季、第几个节气、什么天气、多冷、积雪多厚"折成一份
// **整数定点**的结论，服务端算一次、签一次，客户端只负责把它映射成参数。定点是关键——
// 浮点在两台机器上比不相等，而"服务端说 t=125（12.5°C），客户端算成 12.499999"这种
// 差异会让两边对同一块内容得出不同的哈希，分发层就会一直以为客户端没收到。
//
// 气候本身**不决定生成什么**：图的身份（内容键）只由季节/节气/天气期决定，连续值
// （温度、积雪、风速）只调参数。这么分是因为连续值每秒都在变，如果它们进了身份，
// 整片世界每秒都要重掷一次；而它们又确实值得让林子"雪压得更低一点"，所以走参数。

using System;
using System.Collections.Generic;
using System.Text;

namespace PCG.Live
{
    /// <summary>四季；数值即季节下标，只允许在末尾追加。</summary>
    public static class PCGClimateSeason
    {
        /// <summary>春。</summary>
        public const int Spring = 0;

        /// <summary>夏。</summary>
        public const int Summer = 1;

        /// <summary>秋。</summary>
        public const int Autumn = 2;

        /// <summary>冬。</summary>
        public const int Winter = 3;

        /// <summary>季节数量。</summary>
        public const int Count = 4;

        /// <summary>季节名字（日志与诊断用）。</summary>
        public static string NameOf(int season)
        {
            switch (season)
            {
            case Summer: return "夏";
            case Autumn: return "秋";
            case Winter: return "冬";
            default: return "春";
            }
        }
    }

    /// <summary>相邻两季的权重；用于把"换季"做成渐变而不是一跳。</summary>
    /// <remarks>
    /// 只有两个非零权重是刻意的：一季一季地过渡能读出"现在是深秋、正要入冬"，而四季同时
    /// 加权会得到一团谁都像的平均色。权重和为 1（<see cref="SecondaryWeight"/> 由 1 减出来，
    /// 不是各算一遍），所以按权重混合任意两个量都不会改变整体量级。
    /// </remarks>
    public readonly struct PCGSeasonBlend
    {
        /// <summary>主季节下标。</summary>
        public readonly int PrimarySeason;

        /// <summary>主季节权重（0..1）。</summary>
        public readonly float PrimaryWeight;

        /// <summary>下一个季节下标（跨过冬末回到春）。</summary>
        public readonly int SecondarySeason;

        /// <summary>下一个季节权重（0..1）。</summary>
        public readonly float SecondaryWeight;

        /// <summary>建一份权重；只读结构的字段不能在对象初始化器里写。</summary>
        public PCGSeasonBlend(int primarySeason, float primaryWeight, int secondarySeason, float secondaryWeight)
        {
            PrimarySeason = primarySeason;
            PrimaryWeight = primaryWeight;
            SecondarySeason = secondarySeason;
            SecondaryWeight = secondaryWeight;
        }

        /// <summary>按年度相位（0..1，0 = 春的起点）算两季权重。</summary>
        public static PCGSeasonBlend FromPhase(float yearPhase01)
        {
            float phase = Clamp01(yearPhase01) * PCGClimateSeason.Count;
            int index = (int)Math.Floor(phase);

            if (index >= PCGClimateSeason.Count)
                index = PCGClimateSeason.Count - 1;

            float fraction = Clamp01(phase - index);
            float primary = (float)Math.Round(1.0 - fraction, 3, MidpointRounding.AwayFromZero);

            return new PCGSeasonBlend(
                index,
                primary,
                (index + 1) % PCGClimateSeason.Count,
                (float)Math.Round(1.0 - primary, 3, MidpointRounding.AwayFromZero));
        }

        /// <summary>按权重混合两季的标量。</summary>
        public float Mix(float primaryValue, float secondaryValue) =>
            primaryValue * PrimaryWeight + secondaryValue * SecondaryWeight;

        private static float Clamp01(float value) =>
            float.IsNaN(value) ? 0.0f : (value < 0.0f ? 0.0f : (value > 1.0f ? 1.0f : value));
    }

    /// <summary>写进图参数的一条气候派生值。</summary>
    public struct PCGClimateEntry
    {
        /// <summary>图里暴露的参数名。</summary>
        public string Name;

        /// <summary>参数值（已定点化，见类注释）。</summary>
        public float Value;
    }

    /// <summary>
    /// 一份**可签名**的气候结论：季节、节气、天气期，以及连续的温度/湿度/积雪/风/湿度/时刻。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 全部字段是整数定点，单位写进字段名（<c>DeciC</c> = 0.1°C，<c>Pct</c> = 1%，
    /// <c>WindDeciMps</c> = 0.1 m/s）。这不是洁癖：这份结论要被服务端签名、被不同机器比较、
    /// 被写进内容哈希，而浮点的最后一位在两次运行之间都可能不同。
    /// </para>
    /// <para>
    /// <see cref="CanonicalKey"/> 含全部字段，用于"服务端与客户端看到的是不是同一个世界"；
    /// <see cref="ContentKey"/> 只含**决定选哪张图**的三件事，用于"这一块内容要不要重算"。
    /// 两把钥匙刻意分开：把连续值并进内容键，等于让每一阵风都把整片林子重掷一次。
    /// </para>
    /// </remarks>
    public struct PCGClimateState
    {
        /// <summary>年度相位最大值；0 = 春的起点，65535 ≈ 回到春之前。</summary>
        public const int PhaseMax = 65535;

        /// <summary>季节（0..3）。</summary>
        public int Season;

        /// <summary>年度相位（0..<see cref="PhaseMax"/>），只驱动两季权重。</summary>
        public int YearPhaseQ;

        /// <summary>节气下标（0..23，与宿主日历对应）。</summary>
        public int SolarTerm;

        /// <summary>生态/天气期（宿主枚举，例如 0=晴、1=雨、2=雪压、3=暴风雪）。</summary>
        public int EcologyPhase;

        /// <summary>温度，0.1°C。</summary>
        public int TemperatureDeciC;

        /// <summary>相对湿度，百分比。</summary>
        public int HumidityPct;

        /// <summary>积雪覆盖，百分比。</summary>
        public int SnowPct;

        /// <summary>风速，0.1 m/s。</summary>
        public int WindDeciMps;

        /// <summary>地表湿润，百分比。</summary>
        public int WetnessPct;

        /// <summary>当地时刻，一天中的第几分钟（0..1439）。</summary>
        public int TimeOfDayMinutes;

        /// <summary>
        /// 把宿主算出的浮点结论折成定点。越界一律夹紧而不是报错：天气值偶尔抖出 1.0001
        /// 是常事，为此让整包内容被拒才是更糟的选择。
        /// </summary>
        /// <param name="season">季节（0..3）。</param>
        /// <param name="yearPhase01">年度相位（0..1）。</param>
        /// <param name="solarTerm">节气下标。</param>
        /// <param name="ecologyPhase">生态/天气期。</param>
        /// <param name="temperatureC">温度（°C）。</param>
        /// <param name="humidity01">湿度（0..1）。</param>
        /// <param name="snow01">积雪（0..1）。</param>
        /// <param name="windSpeed">风速（m/s）。</param>
        /// <param name="wetness01">湿润（0..1）。</param>
        /// <param name="timeOfDayMinutes">一天中的第几分钟。</param>
        public static PCGClimateState Quantize(
            int season, float yearPhase01, int solarTerm, int ecologyPhase,
            float temperatureC, float humidity01, float snow01, float windSpeed,
            float wetness01, int timeOfDayMinutes)
        {
            return new PCGClimateState
            {
                Season = Clamp(season, 0, PCGClimateSeason.Count - 1),
                YearPhaseQ = Quantize01(yearPhase01),
                SolarTerm = Clamp(solarTerm, 0, 23),
                EcologyPhase = Math.Max(0, ecologyPhase),
                TemperatureDeciC = Clamp((int)Math.Round(Safe(temperatureC) * 10.0, MidpointRounding.AwayFromZero), -600, 600),
                HumidityPct = Clamp((int)Math.Round(Safe(humidity01) * 100.0, MidpointRounding.AwayFromZero), 0, 100),
                SnowPct = Clamp((int)Math.Round(Safe(snow01) * 100.0, MidpointRounding.AwayFromZero), 0, 100),
                WindDeciMps = Clamp((int)Math.Round(Safe(windSpeed) * 10.0, MidpointRounding.AwayFromZero), 0, 600),
                WetnessPct = Clamp((int)Math.Round(Safe(wetness01) * 100.0, MidpointRounding.AwayFromZero), 0, 100),
                TimeOfDayMinutes = Clamp(timeOfDayMinutes, 0, 1439),
            };
        }

        /// <summary>字段是否都在合法范围内（来自网络的一手数据先过这一关）。</summary>
        public bool IsValid =>
            Season >= 0 && Season < PCGClimateSeason.Count &&
            YearPhaseQ >= 0 && YearPhaseQ <= PhaseMax &&
            SolarTerm >= 0 && SolarTerm <= 23 &&
            EcologyPhase >= 0 &&
            TemperatureDeciC >= -600 && TemperatureDeciC <= 600 &&
            HumidityPct >= 0 && HumidityPct <= 100 &&
            SnowPct >= 0 && SnowPct <= 100 &&
            WindDeciMps >= 0 && WindDeciMps <= 600 &&
            WetnessPct >= 0 && WetnessPct <= 100 &&
            TimeOfDayMinutes >= 0 && TimeOfDayMinutes <= 1439;

        /// <summary>温度（°C）。</summary>
        public float TemperatureCelsius => TemperatureDeciC / 10.0f;

        /// <summary>积雪（0..1）。</summary>
        public float Snow01 => SnowPct / 100.0f;

        /// <summary>风速（m/s）。</summary>
        public float WindSpeed => WindDeciMps / 10.0f;

        /// <summary>两季权重；年度相位是唯一来源。</summary>
        public PCGSeasonBlend Blend => PCGSeasonBlend.FromPhase(YearPhaseQ / (float)PhaseMax);

        /// <summary>
        /// 完整世界的钥匙：全部字段，格式固定、与区域设置无关，可跨机器逐字比较。
        /// </summary>
        public string CanonicalKey
        {
            get
            {
                var builder = new StringBuilder(64);
                builder.Append("v1;s=").Append(Season);
                builder.Append(";p=").Append(YearPhaseQ);
                builder.Append(";t=").Append(SolarTerm);
                builder.Append(";e=").Append(EcologyPhase);
                builder.Append(";T=").Append(TemperatureDeciC);
                builder.Append(";H=").Append(HumidityPct);
                builder.Append(";S=").Append(SnowPct);
                builder.Append(";W=").Append(WindDeciMps);
                builder.Append(";M=").Append(WetnessPct);
                builder.Append(";D=").Append(TimeOfDayMinutes);
                return builder.ToString();
            }
        }

        /// <summary>
        /// 内容身份：只含季节、节气、天气期——也就是"该选哪张图"。
        /// </summary>
        public string ContentKey => $"v1;s={Season};t={SolarTerm};e={EcologyPhase}";

        /// <summary>
        /// 把这份结论映射成图里可覆盖的参数。顺序固定、名字唯一、值已定点。
        /// </summary>
        /// <remarks>
        /// 前八个名字与 <c>RegionWeatherPcgBridge</c> 已经在用的名字一致（<c>Season</c>、
        /// <c>SolarTermIndex</c>、<c>GrowthStage</c>、<c>WeatherEcologyPhase</c>、
        /// <c>Temperature</c>、<c>Humidity</c>、<c>SnowCover</c>、<c>WindStrength</c>），
        /// 后五个是本轮新增的**派生几何量**：图里若没暴露它们，客户端桥会按既有规则跳过并只警告一次。
        /// 这样同一份气候结论既能驱动已经接好的旧图，也能驱动只暴露 <c>DensityScale</c> 的新图。
        /// </remarks>
        /// <returns>写进列表的条数。</returns>
        public int WriteParameters(List<PCGClimateEntry> into)
        {
            if (into == null)
                throw new ArgumentNullException(nameof(into));

            var blend = Blend;

            // 每季的"生长充分度"：冬最低不是为了好看，而是让同样的密度倍率在冬天明显变稀；
            // 雪再按比例压低它，于是"暴雪中的林子"比"冬季晴天"更空。
            float growth =
                blend.Mix(GrowthOf(blend.PrimarySeason), GrowthOf(blend.SecondarySeason));
            growth = Clamp01(growth * (1.0f - 0.5f * Snow01));

            float warmth = Clamp01((TemperatureCelsius - 4.0f) / 14.0f);
            float springWeight = SeasonWeight(blend, PCGClimateSeason.Spring);
            float autumnWeight = SeasonWeight(blend, PCGClimateSeason.Autumn);
            float wind01 = Clamp01(WindDeciMps / 60.0f);

            into.Add(Entry("Season", Season));
            into.Add(Entry("SolarTermIndex", SolarTerm));
            into.Add(Entry("GrowthStage", SolarTerm));
            into.Add(Entry("WeatherEcologyPhase", EcologyPhase));
            into.Add(Entry("Temperature", TemperatureCelsius));
            into.Add(Entry("Humidity", HumidityPct / 100.0f));
            into.Add(Entry("SnowCover", Snow01));
            into.Add(Entry("WindStrength", WindSpeed));
            into.Add(Entry("Wetness", WetnessPct / 100.0f));
            into.Add(Entry("DensityScale", Clamp(0.30f, 1.20f, 0.35f + 0.85f * growth)));
            into.Add(Entry("PlantHeight", Clamp(0.20f, 1.50f, 0.55f + 0.55f * growth - 0.25f * Snow01)));
            into.Add(Entry("Bloom", Clamp01(springWeight * warmth)));
            into.Add(Entry("LitterDensity", Clamp01(autumnWeight * (1.0f - Snow01))));
            into.Add(Entry("WindBend", Clamp01(wind01 * (0.5f + 0.5f * (1.0f - growth)))));

            return into.Count;
        }

        /// <summary>一句话摘要（日志与诊断页用）。</summary>
        public string Describe() =>
            $"{PCGClimateSeason.NameOf(Season)} 节气{SolarTerm} 期{EcologyPhase} " +
            $"{TemperatureCelsius:0.0}°C 雪{SnowPct}% 风{WindSpeed:0.0}m/s 湿{WetnessPct}% {TimeOfDayMinutes / 60:00}:{TimeOfDayMinutes % 60:00}";

        private static float GrowthOf(int season)
        {
            switch (season)
            {
            case PCGClimateSeason.Summer: return 1.00f;
            case PCGClimateSeason.Autumn: return 0.70f;
            case PCGClimateSeason.Winter: return 0.28f;
            default: return 0.85f;
            }
        }

        private static float SeasonWeight(in PCGSeasonBlend blend, int season)
        {
            float weight = 0.0f;

            if (blend.PrimarySeason == season)
                weight += blend.PrimaryWeight;

            if (blend.SecondarySeason == season)
                weight += blend.SecondaryWeight;

            return weight;
        }

        private static PCGClimateEntry Entry(string name, float value) =>
            new PCGClimateEntry { Name = name, Value = Round3(value) };

        private static float Round3(float value) =>
            float.IsNaN(value) || float.IsInfinity(value)
                ? 0.0f
                : (float)Math.Round(value, 3, MidpointRounding.AwayFromZero);

        private static int Quantize01(float value) =>
            (int)Math.Round(Clamp01(Safe(value)) * PhaseMax, MidpointRounding.AwayFromZero);

        private static float Safe(float value) =>
            float.IsNaN(value) || float.IsInfinity(value) ? 0.0f : value;

        private static float Clamp01(float value) =>
            value < 0.0f ? 0.0f : (value > 1.0f ? 1.0f : value);

        private static float Clamp(float minimum, float maximum, float value) =>
            value < minimum ? minimum : (value > maximum ? maximum : value);

        private static int Clamp(int value, int minimum, int maximum) =>
            value < minimum ? minimum : (value > maximum ? maximum : value);
    }
}
