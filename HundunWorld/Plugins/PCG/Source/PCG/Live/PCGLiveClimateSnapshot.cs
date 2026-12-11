// PCG 插件 - 气候快照：把游戏日历/天气系统的当前结论原样搬给内容生产端。
// 属于 FlaxEngine PCG 插件。见 docs/PCG_LIVE_WORLD_M5_2026-12-10.md §42。
//
// 在这之前，气候规划的两个来源（第几天/几点/什么天气）是命令行手喂的：那能出包，
// 但包里写的是"构建者以为的世界"。游戏其实已经把这几件事算清楚了——季节、节气、
// 生态期、温度、湿度、积雪、风速都在 RegionEnvironmentSnapshot 里——缺的只是一条
// 把那份结论搬到出包工具上的路。
//
// 两条口径：
//   1. **连续值以游戏为准，缺项才由模型补。** 游戏模拟了温度/湿度/积雪/风，
//      包里就该是它算出来的数；模型只补它没模拟的那几项（例如地表湿润）。
//      拿模型去覆盖实测，会让"玩家看到的天气"和"内容按什么长"分叉。
//   2. **身份与数值分开写。** 季节/节气/生态期决定内容键（哪一版内容），
//      连续值只决定参数；这也正是 PCGClimateState 本来就分的那两把钥匙。

using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PCG.Live
{
    /// <summary>
    /// 一份气候快照：游戏侧抓的当刻结论，进得了 JSON，也还原得成 <see cref="PCGClimateState"/>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么单独一个文件格式。</b>内容包是在仓库外、编辑器外构建的，工具读不到游戏内存；
    /// 而"世界现在是什么天气"又不该由构建者手填。这份 JSON 就是两者之间唯一的接口，
    /// 写它的人和读它的人都用同一个 <see cref="ToClimate"/>，所以不存在"两边各算一套"。
    /// </para>
    /// <para>
    /// <b>连续值可以是 NaN。</b><see cref="float.NaN"/> 表示"这一项没有实测"，
    /// 由 <see cref="PCGLiveClimatePlanner"/> 的模型补上。用 NaN 而不是 0，是因为 0 是
    /// 一个合法的实测值（0°C、无雪、无风），拿它表示"不知道"会让冬天变成夏天。
    /// </para>
    /// </remarks>
    public sealed class PCGLiveClimateSnapshot
    {
        /// <summary>区域 id（= 内容包里的世界 id）。</summary>
        public long RegionId;

        /// <summary>季节（0..3，与 <see cref="PCGClimateSeason"/> 一致）。</summary>
        public int Season;

        /// <summary>节气下标（0..23，宿主历法的编号）。</summary>
        public int SolarTerm;

        /// <summary>节气内进度（0..1），用于把年度相位还原得比"第几个节气"更细。</summary>
        public float SolarTermProgress;

        /// <summary>宿主生态/天气期（0 晴、1 湿、2 风暴、3 积雪、4 暴雪、5 雷风、6 冰雹）。</summary>
        public int EcologyPhase;

        /// <summary>规划模型用的天气期（0 晴 / 1 雨 / 2 雪 / 3 暴风雪），见 <see cref="WeatherModelPhaseOf"/>。</summary>
        public int WeatherModelPhase;

        /// <summary>一天中的第几分钟（0..1439）。</summary>
        public int TimeOfDayMinutes;

        /// <summary>实测温度（°C）；NaN = 没有实测。</summary>
        public float TemperatureCelsius = float.NaN;

        /// <summary>实测相对湿度（0..1）；NaN = 没有实测。</summary>
        public float Humidity01 = float.NaN;

        /// <summary>实测积雪（0..1）；NaN = 没有实测。</summary>
        public float Snow01 = float.NaN;

        /// <summary>实测风速（m/s）；NaN = 没有实测。</summary>
        public float WindSpeed = float.NaN;

        /// <summary>抓取时刻（Unix 秒），只用于审计。</summary>
        public long CapturedAtUnix;

        /// <summary>来源说明（例如 <c>WeatherDirector/region 720001</c>），只用于日志。</summary>
        public string Source = string.Empty;

        /// <summary>一份快照最多多少字节（它是几十个数字，超出只可能是拿错了文件）。</summary>
        public const int MaxBytes = 8 * 1024;

        /// <summary>
        /// 把宿主的生态期折成规划模型的四档。
        /// </summary>
        /// <remarks>
        /// 两个枚举不是一回事：宿主有七个生态期（区分风暴/雷风/冰雹），模型只区分
        /// "晴 / 雨 / 雪 / 暴风雪"四档，因为后者的用途只是给**缺测值**兜底。
        /// 数值与 <c>Horizon.Game.Weather.Contracts.Weather.WeatherEcologyPhase</c> 对齐；
        /// 那个枚举改了顺序，这里必须一起改（离屏断言逐个值盯着）。
        /// </remarks>
        public static int WeatherModelPhaseOf(int ecologyPhase)
        {
            switch (ecologyPhase)
            {
            case 1: return PCGClimateWeather.Rain;      // RainWet
            case 3: return PCGClimateWeather.Snow;      // SnowCover
            case 2:                                              // Storm
            case 4: return PCGClimateWeather.Storm;     // Blizzard
            case 5: return PCGClimateWeather.Storm;     // ThunderWind
            case 6: return PCGClimateWeather.Storm;     // Hail
            default: return PCGClimateWeather.Clear;    // Normal 与未知
            }
        }

        /// <summary>年度相位：节气下标加节气内进度，除以 24。</summary>
        public float YearPhase01
        {
            get
            {
                float progress = SolarTermProgress;

                if (float.IsNaN(progress) || float.IsInfinity(progress))
                    progress = 0.0f;

                progress = progress < 0.0f ? 0.0f : (progress > 0.9999f ? 0.9999f : progress);
                float phase = (SolarTerm + progress) / 24.0f;
                return phase < 0.0f ? 0.0f : (phase > 1.0f ? 1.0f : phase);
            }
        }

        /// <summary>还原成规划用的时刻（身份字段 + 模型天气期）。</summary>
        public PCGLiveClimateMoment ToMoment() => new PCGLiveClimateMoment
        {
            YearPhase01 = YearPhase01,
            TimeOfDayMinutes = TimeOfDayMinutes,
            WeatherPhase = WeatherModelPhase,
            TemperatureBiasC = 0.0f,
        };

        /// <summary>
        /// 还原成一份可签名的气候结论：身份取游戏、连续值优先取实测、缺项由模型补。
        /// </summary>
        /// <remarks>
        /// 实测的积雪**不再过**"温度高于 3°C 就化掉"那一步：那条规则是模型给自己算出的
        /// 雪兜底的，而游戏已经模拟过积雪了。再化一次等于用模型推翻实测。
        /// </remarks>
        public PCGClimateState ToClimate()
        {
            var moment = ToMoment();
            var model = PCGLiveClimatePlanner.Plan(moment);

            float temperature = Measured(TemperatureCelsius, model.TemperatureCelsius);
            float humidity = Measured(Humidity01, model.HumidityPct / 100.0f);
            float snow = Measured(Snow01, model.Snow01);
            float wind = Measured(WindSpeed, model.WindSpeed);

            return PCGClimateState.Quantize(
                Clamp(Season, 0, PCGClimateSeason.Count - 1),
                moment.YearPhase01,
                Clamp(SolarTerm, 0, 23),
                Math.Max(0, EcologyPhase),
                temperature,
                Clamp01(humidity),
                Clamp01(snow),
                Math.Max(0.0f, wind),
                model.WetnessPct / 100.0f,
                Clamp(TimeOfDayMinutes, 0, 1439));
        }

        /// <summary>一行摘要（日志与命令行用）。</summary>
        public string Describe()
        {
            var state = ToClimate();

            return $"区域 {RegionId}：{state.Describe()}；生态期 {EcologyPhase}（模型 {WeatherModelPhase}）；" +
                   $"内容键 {state.ContentKey}" +
                   (string.IsNullOrEmpty(Source) ? string.Empty : $"；来源 {Source}");
        }

        /// <summary>序列化成可落盘的 JSON。</summary>
        public string ToJson() => JsonSerializer.Serialize(this, WriteOptions);

        /// <summary>
        /// 解析一份快照并做范围校验。
        /// </summary>
        /// <param name="json">快照文本。</param>
        /// <param name="snapshot">解析结果；失败时为 null。</param>
        /// <param name="error">失败原因。</param>
        public static bool TryParse(string json, out PCGLiveClimateSnapshot snapshot, out string error)
        {
            snapshot = null;
            error = null;

            if (string.IsNullOrWhiteSpace(json))
            {
                error = "气候快照是空的。";
                return false;
            }

            if (json.Length > MaxBytes)
            {
                error = $"气候快照有 {json.Length} 字节，超过上限 {MaxBytes}；确认这个文件不是内容包。";
                return false;
            }

            PCGLiveClimateSnapshot parsed;

            try
            {
                parsed = JsonSerializer.Deserialize<PCGLiveClimateSnapshot>(json, ReadOptions);
            }
            catch (Exception ex)
            {
                error = $"气候快照解析失败：{ex.GetType().Name}: {ex.Message}";
                return false;
            }

            if (parsed == null)
            {
                error = "气候快照解析成了空对象。";
                return false;
            }

            if (parsed.RegionId < 0)
            {
                error = $"气候快照的区域 id {parsed.RegionId} 非法。";
                return false;
            }

            if (parsed.Season < 0 || parsed.Season >= PCGClimateSeason.Count)
            {
                error = $"气候快照的季节 {parsed.Season} 越界（0..{PCGClimateSeason.Count - 1}）。";
                return false;
            }

            if (parsed.SolarTerm < 0 || parsed.SolarTerm > 23)
            {
                error = $"气候快照的节气 {parsed.SolarTerm} 越界（0..23）。";
                return false;
            }

            if (parsed.TimeOfDayMinutes < 0 || parsed.TimeOfDayMinutes > 1439)
            {
                error = $"气候快照的时刻 {parsed.TimeOfDayMinutes} 越界（0..1439）。";
                return false;
            }

            if (parsed.EcologyPhase < 0)
            {
                error = $"气候快照的生态期 {parsed.EcologyPhase} 非法。";
                return false;
            }

            snapshot = parsed;
            return true;
        }

        private static readonly JsonSerializerOptions WriteOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            IncludeFields = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,

            // NaN 是"这一项没有实测"的合法表示，必须允许它出现在文本里；
            // 默认的 System.Text.Json 会为它抛异常，那会让一份缺项的快照根本写不出来。
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        };

        private static readonly JsonSerializerOptions ReadOptions = new JsonSerializerOptions
        {
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            IncludeFields = true,
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        };

        private static float Measured(float measured, float fallback) =>
            float.IsNaN(measured) || float.IsInfinity(measured) ? fallback : measured;

        private static float Clamp01(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
                return 0.0f;

            return value < 0.0f ? 0.0f : (value > 1.0f ? 1.0f : value);
        }

        private static int Clamp(int value, int minimum, int maximum) =>
            value < minimum ? minimum : (value > maximum ? maximum : value);
    }
}
