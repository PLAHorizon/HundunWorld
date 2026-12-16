using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace HundunWorld.Game.Naming
{
    /// <summary>赐名风格。</summary>
    public enum CcNamingStyle
    {
        Elegant = 0,
        Heroic = 1,
        Clear = 2,
    }

    /// <summary>名字字数偏好（不含姓氏）。</summary>
    public enum CcGivenNameLength
    {
        Any = 0,
        Single = 1,
        Double = 2,
    }

    /// <summary>一次赐名的偏好。性别只影响选词权重，不禁止中性或另一种气质的字。</summary>
    public sealed class CcNamingOptions
    {
        public int Gender;
        public CcNamingStyle Style = CcNamingStyle.Elegant;
        public CcGivenNameLength Length = CcGivenNameLength.Any;
        public bool AllowCompoundSurnames = true;
        public string FixedSurname;
    }

    public sealed class CcNameCandidate
    {
        public string FullName;
        public string Surname;
        public string GivenName;
        public string Pinyin;
        public string Meaning;
        public string Source;
    }

    public sealed class CcNameValidationResult
    {
        public bool IsValid;
        public bool ContainsOutsideCommonTable;
        public string NormalizedName;
        public string Message;
        public char FirstOutsideCharacter;
    }

    /// <summary>
    /// 天机赐名的纯 C# 规则核心：百家姓 + 7000 通用字为底座，精选适合人名的字音义数据用于随机组合。
    /// 这里不做“八字命理/五行吉凶”，也不把本地格式校验说成服务器查重。
    /// </summary>
    public static class ChineseNaming
    {
        public const int MinFullNameLength = 2;
        public const int MaxFullNameLength = 6;
        public const int CommonCharacterCount = 7000;

        private const int StyleElegant = 1;
        private const int StyleHeroic = 2;
        private const int StyleClear = 4;

        private static readonly Lazy<NameData> Data = new Lazy<NameData>(BuildData);

        // 宋版《百家姓》未收、但现代常见或姓氏用字需要兼容的姓。随机主池仍以宋版为主。
        private static readonly string[] SupplementarySurnames =
        {
            "肖|xiāo", "代|dài", "付|fù", "兰|lán", "栗|lì", "区|ōu", "朴|piáo",
            "覃|qín", "冼|xiǎn", "麦|mài", "苑|yuàn", "丛|cóng", "隋|suí",
        };

        // 现代常见姓氏顺序（约前百），只用于随机权重，不表示权威人口排名。
        private const string CommonSurnameOrder =
            "李王张刘陈杨赵黄周吴徐孙胡朱高林何郭马罗梁宋郑谢韩唐冯于董萧程曹袁邓许傅沈曾彭吕" +
            "苏卢蒋蔡贾丁魏薛叶阎余潘杜戴夏钟汪田任姜范方石姚谭廖邹熊金陆郝孔白崔康毛邱秦江史顾" +
            "侯邵孟龙万段雷钱汤尹黎易常武乔贺赖龚文";

        private static readonly HashSet<string> UnsuitableWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "王八蛋", "混蛋", "傻逼", "卧槽", "尼玛", "屌丝", "屎", "尿", "粪", "屁",
            "妓女", "嫖娼", "赌博", "小偷", "贼", "汉奸", "去死", "病死", "灾难", "贫穷",
        };

        // 少数完整姓名的常见谐音忌讳。规则只排除明确不适宜的组合，不做无限联想。
        private static readonly HashSet<string> UnsuitableFullNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "杜子腾", "史珍香", "沈京兵", "胡丽静", "朱逸群", "范统", "矫厚根", "杜子疼",
        };

        private sealed class SurnameEntry
        {
            public string Text;
            public string Pinyin;
            public int Weight;
        }

        private sealed class NameChar
        {
            public string Text;
            public string Pinyin;
            public string Meaning;
            public string Theme;
            public int Styles;
            public int Gender; // 0 偏男，1 偏女，2 中性
        }

        private sealed class PhraseEntry
        {
            public string Given;
            public string Pinyin;
            public string Meaning;
            public string Source;
            public int Styles;
            public int Gender;
        }

        private sealed class NameData
        {
            public HashSet<char> CommonCharacters;
            public List<SurnameEntry> Surnames;
            public Dictionary<string, string> SurnamePinyin;
            public List<NameChar> Chars;
            public List<PhraseEntry> Phrases;
            public int TotalSurnameWeight;
        }

        public static int SurnameCount => Data.Value.Surnames.Count;
        public static int LoadedCommonCharacterCount => Data.Value.CommonCharacters.Count;
        public static int NamingCharacterCount => Data.Value.Chars.Count;
        public static int CuratedPhraseCount => Data.Value.Phrases.Count;

        /// <summary>校验手工题名。表外但仍在基本汉字区的字只提示，不误拦最终提交。</summary>
        public static CcNameValidationResult Validate(string rawName)
        {
            var result = new CcNameValidationResult { NormalizedName = (rawName ?? string.Empty).Trim() };
            string name = result.NormalizedName;

            if (name.Length == 0)
            {
                result.Message = "请先题名，或请天机赐名";
                return result;
            }

            if (name.Length < MinFullNameLength || name.Length > MaxFullNameLength)
            {
                result.Message = $"姓名需为 {MinFullNameLength}–{MaxFullNameLength} 个字符";
                return result;
            }

            bool pureDigits = true;
            foreach (char c in name)
            {
                bool han = IsBasicHan(c);
                bool asciiLetter = c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z';
                bool digit = c >= '0' && c <= '9';
                if (!han && !asciiLetter && !digit)
                {
                    result.Message = "姓名不能含空格或符号；请使用汉字、英文字母或数字";
                    return result;
                }

                if (!digit)
                    pureDigits = false;

                if (han && !Data.Value.CommonCharacters.Contains(c))
                {
                    result.ContainsOutsideCommonTable = true;
                    if (result.FirstOutsideCharacter == '\0')
                        result.FirstOutsideCharacter = c;
                }
            }

            if (pureDigits)
            {
                result.Message = "姓名不能为纯数字";
                return result;
            }

            if (UnsuitableFullNames.Contains(name) || ContainsUnsuitableWord(name))
            {
                result.Message = "姓名含不适宜的字词或谐音，请另题一名";
                return result;
            }

            result.IsValid = true;
            result.Message = result.ContainsOutsideCommonTable
                ? $"格式可用；「{result.FirstOutsideCharacter}」不在 7000 通用字表中，请确认字形与生僻度"
                : "此名可用 · 尚未查重，最终以创建结果为准";
            return result;
        }

        /// <summary>识别复姓；未收录的姓氏仍按首字拆分，便于保留玩家手工输入的姓。</summary>
        public static bool TrySplitSurname(string fullName, out string surname, out string givenName)
        {
            string name = (fullName ?? string.Empty).Trim();
            if (name.Length >= 3)
            {
                string compound = name.Substring(0, 2);
                if (Data.Value.SurnamePinyin.ContainsKey(compound))
                {
                    surname = compound;
                    givenName = name.Substring(2);
                    return givenName.Length > 0;
                }
            }

            if (name.Length >= 2)
            {
                surname = name.Substring(0, 1);
                givenName = name.Substring(1);
                return true;
            }

            surname = name;
            givenName = string.Empty;
            return false;
        }

        public static bool IsKnownSurname(string surname)
        {
            return !string.IsNullOrEmpty(surname) && Data.Value.SurnamePinyin.ContainsKey(surname);
        }

        public static IReadOnlyList<CcNameCandidate> GenerateCandidates(
            CcNamingOptions options,
            int count = 3,
            Random random = null,
            IEnumerable<string> excludedFullNames = null)
        {
            options ??= new CcNamingOptions();
            random ??= Random.Shared;
            count = Math.Max(1, Math.Min(count, 12));

            var excluded = new HashSet<string>(excludedFullNames ?? Array.Empty<string>(), StringComparer.Ordinal);
            var usedGivenNames = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<CcNameCandidate>(count);
            var data = Data.Value;

            string fixedSurname = null;
            if (!string.IsNullOrWhiteSpace(options.FixedSurname))
            {
                string trimmed = options.FixedSurname.Trim();
                if (trimmed.Length is 1 or 2 && trimmed.All(c => IsBasicHan(c)))
                    fixedSurname = trimmed;
            }

            int attempts = 0;
            int maxAttempts = count * 500;
            while (result.Count < count && attempts++ < maxAttempts)
            {
                string surname = fixedSurname ?? PickSurname(data, options.AllowCompoundSurnames, random);
                bool single = options.Length switch
                {
                    CcGivenNameLength.Single => true,
                    CcGivenNameLength.Double => false,
                    _ => random.Next(100) < 30,
                };

                CcNameCandidate candidate = single
                    ? BuildSingleName(surname, options, random)
                    : BuildDoubleName(surname, options, random);

                if (candidate == null || !usedGivenNames.Add(candidate.GivenName))
                    continue;
                if (excluded.Contains(candidate.FullName) || result.Any(x => x.FullName == candidate.FullName))
                    continue;
                if (!ValidateGenerated(candidate.FullName, candidate.GivenName))
                    continue;

                result.Add(candidate);
            }

            // 极端情况下（例如固定生僻姓 + 排除过多）放宽“同批不重复名”，仍不返回重复全名。
            attempts = 0;
            while (result.Count < count && attempts++ < maxAttempts)
            {
                string surname = fixedSurname ?? PickSurname(data, options.AllowCompoundSurnames, random);
                var candidate = BuildDoubleName(surname, options, random) ?? BuildSingleName(surname, options, random);
                if (candidate == null || excluded.Contains(candidate.FullName) || result.Any(x => x.FullName == candidate.FullName))
                    continue;
                if (!ValidateGenerated(candidate.FullName, candidate.GivenName))
                    continue;
                result.Add(candidate);
            }

            return result;
        }

        private static CcNameCandidate BuildSingleName(string surname, CcNamingOptions options, Random random)
        {
            var pool = Data.Value.Chars.Where(c => MatchesStyle(c.Styles, options.Style)).ToList();
            var entry = PickWeighted(pool, c => GenderWeight(c.Gender, options.Gender), random);
            if (entry == null)
                return null;

            return new CcNameCandidate
            {
                Surname = surname,
                GivenName = entry.Text,
                FullName = surname + entry.Text,
                Pinyin = FormatPinyin(surname, entry.Pinyin),
                Meaning = entry.Meaning,
                Source = "单名 · 取一字之义",
            };
        }

        private static CcNameCandidate BuildDoubleName(string surname, CcNamingOptions options, Random random)
        {
            int styleBit = StyleBit(options.Style);
            var phrases = Data.Value.Phrases
                .Where(p => (p.Styles & styleBit) != 0)
                .ToList();

            // 七成优先使用经过审定的词组，三成按字义、主题与声调生成新组合。
            if (phrases.Count > 0 && random.Next(100) < 70)
            {
                var phrase = PickWeighted(phrases, p => GenderWeight(p.Gender, options.Gender), random);
                if (phrase != null)
                {
                    return new CcNameCandidate
                    {
                        Surname = surname,
                        GivenName = phrase.Given,
                        FullName = surname + phrase.Given,
                        Pinyin = FormatPinyin(surname, phrase.Pinyin),
                        Meaning = phrase.Meaning,
                        Source = phrase.Source,
                    };
                }
            }

            var pool = Data.Value.Chars.Where(c => (c.Styles & styleBit) != 0).ToList();
            if (pool.Count < 2)
                return null;

            // 随机取少量候选，再按主题、性别和声调评分，避免从全库完全无序地硬拼。
            NameChar bestFirst = null;
            NameChar bestSecond = null;
            double bestScore = double.NegativeInfinity;
            for (int i = 0; i < 18; i++)
            {
                var first = pool[random.Next(pool.Count)];
                var second = pool[random.Next(pool.Count)];
                if (first.Text == second.Text)
                    continue;

                double score = random.NextDouble() * 8.0;
                if (first.Theme == second.Theme)
                    score += 4.0;
                if (first.Gender == second.Gender)
                    score += 1.5;
                score += GenderWeight(first.Gender, options.Gender) * 0.7;
                score += GenderWeight(second.Gender, options.Gender) * 0.7;

                int firstTone = Tone(first.Pinyin);
                int secondTone = Tone(second.Pinyin);
                if (firstTone != secondTone)
                    score += 3.0;
                if (Initial(first.Pinyin) != Initial(second.Pinyin))
                    score += 0.8;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestFirst = first;
                    bestSecond = second;
                }
            }

            if (bestFirst == null || bestSecond == null)
                return null;

            string pinyin = bestFirst.Pinyin + " " + bestSecond.Pinyin;
            return new CcNameCandidate
            {
                Surname = surname,
                GivenName = bestFirst.Text + bestSecond.Text,
                FullName = surname + bestFirst.Text + bestSecond.Text,
                Pinyin = FormatPinyin(surname, pinyin),
                Meaning = bestFirst.Meaning + "；" + bestSecond.Meaning,
                Source = "合二字之义",
            };
        }

        private static bool ValidateGenerated(string fullName, string givenName)
        {
            if (string.IsNullOrEmpty(fullName) || fullName.Length is < MinFullNameLength or > MaxFullNameLength)
                return false;
            if (UnsuitableFullNames.Contains(fullName) || ContainsUnsuitableWord(fullName))
                return false;
            TrySplitSurname(fullName, out string surname, out _);
            // 姓与名不重字；双名允许“青青”这类传统叠字昵称，但不允许姓名所有字完全相同。
            if (surname.Length > 0 && givenName.Contains(surname, StringComparison.Ordinal))
                return false;
            bool repeatedGiven = givenName.Length >= 2 && givenName.Distinct().Count() == 1;
            if (!repeatedGiven && fullName.Distinct().Count() != fullName.Length)
                return false;

            foreach (char c in fullName)
            {
                if (!IsBasicHan(c) || !Data.Value.CommonCharacters.Contains(c))
                    return false;
            }

            // 只排除明确的不雅字词；不能按“shi/si”等音节整体封杀，否则会误伤“诗、思、世”等常用名字字。
            _ = givenName;
            return true;
        }

        private static bool ContainsUnsuitableWord(string name)
        {
            foreach (string word in UnsuitableWords)
            {
                if (name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static string PickSurname(NameData data, bool allowCompound, Random random)
        {
            int total = 0;
            foreach (var surname in data.Surnames)
            {
                if (allowCompound || surname.Text.Length == 1)
                    total += surname.Weight;
            }

            int roll = random.Next(Math.Max(1, total));
            foreach (var surname in data.Surnames)
            {
                if (!allowCompound && surname.Text.Length > 1)
                    continue;
                roll -= surname.Weight;
                if (roll < 0)
                    return surname.Text;
            }

            return data.Surnames.First(s => allowCompound || s.Text.Length == 1).Text;
        }

        private static T PickWeighted<T>(IReadOnlyList<T> items, Func<T, int> weight, Random random) where T : class
        {
            if (items.Count == 0)
                return null;
            int total = items.Sum(x => Math.Max(1, weight(x)));
            int roll = random.Next(total);
            foreach (var item in items)
            {
                roll -= Math.Max(1, weight(item));
                if (roll < 0)
                    return item;
            }
            return items[items.Count - 1];
        }

        private static int GenderWeight(int gender, int requested)
        {
            if (gender == 2)
                return 3;
            return gender == requested ? 5 : 1;
        }

        private static bool MatchesStyle(int styles, CcNamingStyle style)
        {
            return (styles & StyleBit(style)) != 0;
        }

        private static int StyleBit(CcNamingStyle style)
        {
            return style switch
            {
                CcNamingStyle.Heroic => StyleHeroic,
                CcNamingStyle.Clear => StyleClear,
                _ => StyleElegant,
            };
        }

        private static string FormatPinyin(string surname, string givenPinyin)
        {
            string surnamePinyin = Data.Value.SurnamePinyin.TryGetValue(surname, out string known)
                ? known
                : string.Empty;
            string surnamePart = JoinSyllables(surnamePinyin);
            string givenPart = JoinSyllables(givenPinyin);
            if (surnamePart.Length > 0)
                surnamePart = char.ToUpperInvariant(surnamePart[0]) + surnamePart.Substring(1);
            if (givenPart.Length > 0)
                givenPart = char.ToUpperInvariant(givenPart[0]) + givenPart.Substring(1);
            return surnamePart.Length > 0 ? surnamePart + " · " + givenPart : givenPart;
        }

        private static string JoinSyllables(string pinyin)
        {
            if (string.IsNullOrWhiteSpace(pinyin))
                return string.Empty;
            string[] parts = pinyin.Split(new[] { ' ', '　' }, StringSplitOptions.RemoveEmptyEntries);
            var builder = new StringBuilder();
            foreach (string part in parts)
                builder.Append(part);
            return builder.ToString();
        }

        private static int Tone(string pinyin)
        {
            foreach (char c in pinyin)
            {
                switch (c)
                {
                    case 'ā': case 'ē': case 'ī': case 'ō': case 'ū': case 'ǖ': return 1;
                    case 'á': case 'é': case 'í': case 'ó': case 'ú': case 'ǘ': return 2;
                    case 'ǎ': case 'ě': case 'ǐ': case 'ǒ': case 'ǔ': case 'ǚ': return 3;
                    case 'à': case 'è': case 'ì': case 'ò': case 'ù': case 'ǜ': return 4;
                }
            }
            return 0;
        }

        private static string Initial(string pinyin)
        {
            string plain = pinyin.Split(' ')[0].ToLowerInvariant();
            if (plain.StartsWith("zh", StringComparison.Ordinal) ||
                plain.StartsWith("ch", StringComparison.Ordinal) ||
                plain.StartsWith("sh", StringComparison.Ordinal))
                return plain.Substring(0, 2);
            return plain.Length > 0 ? plain.Substring(0, 1) : string.Empty;
        }

        private static string InitialWithoutTone(string pinyin)
        {
            if (string.IsNullOrWhiteSpace(pinyin))
                return string.Empty;
            string first = pinyin.Split(' ')[0].ToLowerInvariant();
            var builder = new StringBuilder(first.Length);
            foreach (char c in first)
            {
                switch (c)
                {
                    case 'ā': case 'á': case 'ǎ': case 'à': builder.Append('a'); break;
                    case 'ē': case 'é': case 'ě': case 'è': builder.Append('e'); break;
                    case 'ī': case 'í': case 'ǐ': case 'ì': builder.Append('i'); break;
                    case 'ō': case 'ó': case 'ǒ': case 'ò': builder.Append('o'); break;
                    case 'ū': case 'ú': case 'ǔ': case 'ù': builder.Append('u'); break;
                    case 'ǖ': case 'ǘ': case 'ǚ': case 'ǜ': case 'ü': builder.Append('v'); break;
                    default: builder.Append(c); break;
                }
            }
            return builder.ToString();
        }

        private static bool IsBasicHan(char c)
        {
            // 与既有账号校验器的 \u4e00-\u9fa5 口径保持一致。
            return c >= '\u4e00' && c <= '\u9fa5';
        }

        private static NameData BuildData()
        {
            var data = new NameData
            {
                CommonCharacters = new HashSet<char>(CcNameData.CommonCharacters.Where(IsBasicHan)),
                Surnames = new List<SurnameEntry>(),
                SurnamePinyin = new Dictionary<string, string>(StringComparer.Ordinal),
                Chars = new List<NameChar>(),
                Phrases = new List<PhraseEntry>(),
            };

            foreach (string row in CcNameData.SurnameRows.Concat(SupplementarySurnames))
            {
                string[] parts = row.Split('|');
                if (parts.Length != 2 || data.SurnamePinyin.ContainsKey(parts[0]))
                    continue;

                int order = parts[0].Length == 1 ? CommonSurnameOrder.IndexOf(parts[0][0]) : -1;
                int weight = order switch
                {
                    >= 0 and < 20 => 10,
                    >= 20 and < 50 => 5,
                    >= 50 => 2,
                    _ => 1,
                };

                data.SurnamePinyin.Add(parts[0], parts[1]);
                data.Surnames.Add(new SurnameEntry { Text = parts[0], Pinyin = parts[1], Weight = weight });
                data.TotalSurnameWeight += weight;
            }

            ParseChars(data);
            ParsePhrases(data);
            return data;
        }

        private static void ParseChars(NameData data)
        {
            // 字|拼音|释义|意象主题|风格位（1风雅 2英武 4清远，可相加）|性别倾向（0男 1女 2中性）
            const string rows =
                "瑾|jǐn|美玉，喻美德|玉|1|1\n" +
                "瑜|yú|美玉，喻光彩|玉|1|2\n" +
                "璟|jǐng|玉的光彩|玉|1|2\n" +
                "珩|héng|古代佩玉上部的横玉|玉|1|2\n" +
                "琛|chēn|珍宝|玉|1|2\n" +
                "琪|qí|美玉|玉|1|1\n" +
                "瑶|yáo|美玉，喻珍贵|玉|1|1\n" +
                "珂|kē|美玉般的马饰|玉|1|2\n" +
                "玮|wěi|珍奇，贵重|玉|1|0\n" +
                "珺|jùn|美玉|玉|1|1\n" +
                "怀|huái|胸怀，包容|德|1|0\n" +
                "知|zhī|明晓，通达|智|1|2\n" +
                "思|sī|思虑，才情|智|1|2\n" +
                "齐|qí|见贤思齐|德|1|0\n" +
                "贤|xián|德才兼备|德|1|0\n" +
                "文|wén|文采，文德|文|1|0\n" +
                "彬|bīn|文质彬彬|文|1|0\n" +
                "弘|hóng|宏大，宽广|德|3|0\n" +
                "毅|yì|坚毅，果敢|德|3|0\n" +
                "致|zhì|达到，致力|志|3|0\n" +
                "远|yuǎn|高远，长远|志|5|0\n" +
                "宁|níng|宁静，安宁|德|5|2\n" +
                "明|míng|光明，明达|光|5|2\n" +
                "哲|zhé|明智，贤哲|智|1|0\n" +
                "景|jǐng|光景，景仰|光|5|0\n" +
                "行|xíng|践行，品行|德|3|0\n" +
                "观|guān|观察，洞见|智|5|0\n" +
                "澜|lán|波澜，大气|水|6|0\n" +
                "浩|hào|浩大，浩然|水|3|0\n" +
                "然|rán|自然，坦然|虚|5|2\n" +
                "清|qīng|清澈，高洁|水|4|2\n" +
                "白|bái|清白，纯粹|光|5|2\n" +
                "守|shǒu|持守，不移|德|1|0\n" +
                "拙|zhuō|质朴守真|德|1|0\n" +
                "和|hé|平和，谐和|德|5|2\n" +
                "晏|yàn|天晴，安晏|光|5|2\n" +
                "书|shū|诗书，文墨|文|1|2\n" +
                "墨|mò|文墨，才思|文|1|0\n" +
                "砚|yàn|砚田，勤学|文|1|0\n" +
                "笔|bǐ|文笔，书写|文|1|0\n" +
                "简|jiǎn|简静，率真|竹|5|2\n" +
                "言|yán|言语，信诺|文|1|2\n" +
                "辞|cí|文辞，才情|文|1|2\n" +
                "赋|fù|诗赋，禀赋|文|1|0\n" +
                "诗|shī|诗意，风雅|文|1|1\n" +
                "琴|qín|琴心，雅意|艺|1|1\n" +
                "棋|qí|棋思，谋略|艺|1|0\n" +
                "画|huà|绘事，意境|艺|1|1\n" +
                "疏|shū|疏朗，清远|木|4|2\n" +
                "桐|tóng|梧桐，高洁|木|4|2\n" +
                "松|sōng|松柏，坚贞|木|5|0\n" +
                "竹|zhú|竹节，虚心|木|5|2\n" +
                "梅|méi|寒梅，傲骨|木|5|1\n" +
                "兰|lán|幽兰，高洁|草|1|1\n" +
                "芷|zhǐ|香草，喻美德|草|1|1\n" +
                "若|ruò|如香草般|草|1|1\n" +
                "蘅|héng|杜蘅，香草|草|1|1\n" +
                "芳|fāng|芬芳，美名|草|1|1\n" +
                "菲|fēi|花草芳菲|草|1|1\n" +
                "薇|wēi|采薇，野趣|草|5|1\n" +
                "葭|jiā|芦苇，苍茫诗意|草|4|1\n" +
                "溪|xī|山溪，清澈|水|4|1\n" +
                "泉|quán|清泉，不竭|水|4|2\n" +
                "沐|mù|沐风栉雨，润泽|水|5|2\n" +
                "涵|hán|涵养，包容|水|5|2\n" +
                "澄|chéng|澄澈，明净|水|4|2\n" +
                "湛|zhàn|深湛，清澈|水|5|0\n" +
                "渊|yuān|深厚，渊博|水|1|0\n" +
                "泽|zé|恩泽，润泽|水|3|0\n" +
                "润|rùn|温润，润泽|水|1|2\n" +
                "洲|zhōu|水中陆地|水|4|2\n" +
                "汀|tīng|水边平地|水|4|1\n" +
                "渡|dù|渡水，济人|水|3|0\n" +
                "舟|zhōu|孤舟，远行|水|5|2\n" +
                "帆|fān|云帆，远航|水|3|0\n" +
                "海|hǎi|江海，辽阔|水|3|0\n" +
                "沧|cāng|沧海，苍茫|水|3|0\n" +
                "雪|xuě|白雪，纯洁|雪|4|1\n" +
                "霜|shuāng|霜雪，高洁|雪|5|1\n" +
                "露|lù|晨露，清润|水|4|1\n" +
                "霞|xiá|云霞，光彩|天|1|1\n" +
                "霁|jì|雨雪初晴|天|5|2\n" +
                "晴|qíng|晴朗，明朗|天|5|1\n" +
                "月|yuè|明月，清辉|天|4|1\n" +
                "星|xīng|星辰，微光|天|5|2\n" +
                "辰|chén|星辰，时辰|天|5|0\n" +
                "汉|hàn|星汉，云霄|天|3|0\n" +
                "云|yún|云山，高远|天|5|2\n" +
                "霄|xiāo|云霄，高远|天|3|0\n" +
                "霆|tíng|雷霆，威势|天|2|0\n" +
                "震|zhèn|威震，奋发|天|2|0\n" +
                "霄|xiāo|云霄，高远|天|2|0\n" +
                "峰|fēng|山峰，绝顶|山|2|0\n" +
                "岳|yuè|山岳，稳重|山|2|0\n" +
                "川|chuān|山川，奔流|山|6|0\n" +
                "山|shān|山岳，沉静|山|5|0\n" +
                "崖|yá|山崖，峻拔|山|2|0\n" +
                "石|shí|磐石，坚定|山|2|0\n" +
                "磊|lěi|光明磊落|石|2|0\n" +
                "岩|yán|山岩，坚毅|山|2|0\n" +
                "松|sōng|苍松，不屈|木|2|0\n" +
                "风|fēng|长风，风度|天|5|2\n" +
                "长|cháng|长远，长风|志|3|0\n" +
                "凌|líng|凌云，超越|志|3|0\n" +
                "云|yún|青云，高远|天|3|2\n" +
                "鹏|péng|鲲鹏，远志|天|2|0\n" +
                "翼|yì|羽翼，辅佐|天|2|0\n" +
                "骋|chěng|驰骋，舒展|马|2|0\n" +
                "骏|jùn|骏马，良才|马|2|0\n" +
                "骁|xiāo|骁勇，矫健|马|2|0\n" +
                "剑|jiàn|剑心，侠义|金|2|0\n" +
                "锋|fēng|锋芒，锐气|金|2|0\n" +
                "铮|zhēng|铁骨铮铮|金|2|0\n" +
                "铭|míng|铭记，志节|金|1|0\n" +
                "钧|jūn|千钧，稳重|金|2|0\n" +
                "策|cè|谋略，鞭策|竹|2|0\n" +
                "谋|móu|谋略，远见|智|2|0\n" +
                "勇|yǒng|勇敢，担当|德|2|0\n" +
                "毅|yì|刚毅，果决|德|2|0\n" +
                "靖|jìng|安定，平定|德|2|0\n" +
                "安|ān|安宁，安稳|德|5|2\n" +
                "邦|bāng|家国，担当|德|2|0\n" +
                "国|guó|家国情怀|德|2|0\n" +
                "世|shì|当世，胸怀|志|2|0\n" +
                "豪|háo|豪迈，洒脱|志|2|0\n" +
                "杰|jié|人杰，出众|志|2|0\n" +
                "俊|jùn|俊秀，英才|志|1|0\n" +
                "彦|yàn|才俊，贤士|志|1|0\n" +
                "士|shì|义士，士人|德|2|0\n" +
                "卿|qīng|卿相，风雅|志|1|2\n" +
                "侯|hóu|王侯，气度|志|2|0\n" +
                "笑|xiào|笑颜，豁达|情|5|1\n" +
                "欢|huān|欢乐，欢愉|情|1|1\n" +
                "悦|yuè|喜悦，和悦|情|1|1\n" +
                "欣|xīn|欣欣，向荣|情|5|1\n" +
                "然|rán|怡然，自然|情|5|2\n" +
                "怡|yí|怡和，悦乐|情|1|1\n" +
                "婉|wǎn|温婉，美好|德|1|1\n" +
                "姝|shū|美好女子|貌|1|1\n" +
                "倩|qiàn|巧笑倩兮|貌|1|1\n" +
                "盼|pàn|美目盼兮|貌|1|1\n" +
                "洵|xún|诚然，实在|水|1|1\n" +
                "彤|tóng|红色，明丽|光|1|1\n" +
                "炜|wěi|光彩鲜明|光|1|0\n" +
                "琼|qióng|美玉，美好|玉|1|1\n" +
                "琚|jū|佩玉|玉|1|1\n" +
                "瑶|yáo|美玉|玉|1|1\n" +
                "琴|qín|古琴，雅韵|艺|1|1\n" +
                "瑟|sè|琴瑟，和鸣|艺|1|1\n" +
                "笙|shēng|笙歌，雅乐|艺|1|1\n" +
                "韵|yùn|风韵，韵味|艺|1|1\n" +
                "韶|sháo|韶华，美好|光|1|1\n" +
                "华|huá|芳华，光彩|光|1|2\n" +
                "清|qīng|清扬，明秀|水|1|1\n" +
                "扬|yáng|飞扬，扬名|志|3|0";

            foreach (string line in rows.Split('\n'))
            {
                string row = line.Trim();
                if (row.Length == 0)
                    continue;
                string[] p = row.Split('|');
                if (p.Length != 6 || p[0].Length != 1)
                    continue;
                data.Chars.Add(new NameChar
                {
                    Text = p[0], Pinyin = p[1], Meaning = p[2], Theme = p[3],
                    Styles = int.Parse(p[4], CultureInfo.InvariantCulture),
                    Gender = int.Parse(p[5], CultureInfo.InvariantCulture),
                });
            }

            // 同一字可能兼具多种风格；合并标注而不是保留重复候选。
            data.Chars = data.Chars
                .GroupBy(c => c.Text)
                .Select(g =>
                {
                    var first = g.First();
                    first.Styles = g.Aggregate(0, (mask, x) => mask | x.Styles);
                    return first;
                })
                .ToList();
        }

        private static void ParsePhrases(NameData data)
        {
            // 名|拼音|寓意|出处或意象|风格位|性别倾向。出处只写可核对的典籍；其余明确标为人文意象。
            const string rows =
                "怀瑾|huái jǐn|怀藏美玉，喻内有美德|《楚辞·九章·怀沙》|1|0\n" +
                "握瑜|wò yú|手握美玉，喻才德兼备|《楚辞·九章·怀沙》|1|0\n" +
                "知白|zhī bái|明辨是非，仍守谦和|《老子》|1|0\n" +
                "守拙|shǒu zhuō|不尚机巧，守住本真|陶渊明《归园田居》|1|0\n" +
                "思齐|sī qí|见贤思齐，向上修身|《论语·里仁》|1|0\n" +
                "弘毅|hóng yì|胸襟宽广，意志坚毅|《论语·泰伯》|3|0\n" +
                "文彬|wén bīn|文采与质朴相称|《论语·雍也》|1|0\n" +
                "致远|zhì yuǎn|宁静淡泊，志在长远|诸葛亮《诫子书》|3|0\n" +
                "明志|míng zhì|淡泊以明志|诸葛亮《诫子书》|1|0\n" +
                "宁静|níng jìng|宁静以致远|诸葛亮《诫子书》|5|2\n" +
                "观澜|guān lán|观水知术，见大识深|《孟子·尽心上》|1|0\n" +
                "浩然|hào rán|浩然之气，正大刚直|《孟子·公孙丑上》|3|0\n" +
                "景行|jǐng xíng|景行行止，仰慕高德|《诗经·小雅·车舝》|1|0\n" +
                "既明|jì míng|明达事理，保全自身|《诗经·大雅·烝民》|1|0\n" +
                "长庚|cháng gēng|启明长庚，星光长夜|《诗经·小雅·大东》|5|0\n" +
                "采薇|cǎi wēi|采薇而行，山野清思|《诗经·小雅·采薇》|5|1\n" +
                "清扬|qīng yáng|眉目清扬，明丽秀美|《诗经·郑风·野有蔓草》|1|1\n" +
                "静姝|jìng shū|文静而美好|《诗经·邶风·静女》|1|1\n" +
                "洵美|xún měi|诚然美好，质朴真挚|《诗经·邶风·静女》|1|1\n" +
                "炜彤|wěi tóng|彤管有炜，光彩明丽|《诗经·邶风·静女》|1|1\n" +
                "琼琚|qióng jū|报以琼琚，喻珍贵情谊|《诗经·卫风·木瓜》|1|1\n" +
                "淑慎|shū shèn|贤淑谨慎，举止有仪|《诗经·邶风·燕燕》|1|1\n" +
                "惠然|huì rán|惠然肯来，和顺可亲|《诗经·邶风·终风》|1|1\n" +
                "巧倩|qiǎo qiàn|巧笑倩兮，灵动明媚|《诗经·卫风·硕人》|1|1\n" +
                "其华|qí huá|桃之夭夭，灼灼其华|《诗经·周南·桃夭》|1|1\n" +
                "清欢|qīng huān|人间有味是清欢|苏轼《浣溪沙》|4|1\n" +
                "疏桐|shū tóng|缺月挂疏桐，清疏高洁|苏轼《卜算子》|4|1\n" +
                "清越|qīng yuè|声音清越，也喻品格高亮|苏轼《石钟山记》|4|2\n" +
                "云帆|yún fān|直挂云帆济沧海|李白《行路难》|3|0\n" +
                "长风|cháng fēng|长风破浪，志在远方|李白《行路难》|3|0\n" +
                "沧海|cāng hǎi|东临碣石，以观沧海|曹操《观沧海》|3|0\n" +
                "星汉|xīng hàn|星汉灿烂，气象开阔|曹操《观沧海》|3|0\n" +
                "明月|míng yuè|明月松间照，清辉皎洁|王维《山居秋暝》|4|1\n" +
                "清泉|qīng quán|清泉石上流，澄澈自然|王维《山居秋暝》|4|2\n" +
                "松风|sōng fēng|松风吹解带，山居闲适|王维《酬张少府》|4|0\n" +
                "临风|lín fēng|把酒临风，意气舒朗|范仲淹《岳阳楼记》|3|0\n" +
                "凌云|líng yún|青云之志，凌云而上|王勃《滕王阁序》|3|0\n" +
                "青云|qīng yún|不坠青云之志|王勃《滕王阁序》|3|0\n" +
                "霁月|jì yuè|光风霁月，胸怀澄澈|成语「光风霁月」|4|2\n" +
                "疏影|shū yǐng|疏影横斜水清浅|林逋《山园小梅》|4|1\n" +
                "暗香|àn xiāng|暗香浮动月黄昏|林逋《山园小梅》|4|1\n" +
                "清浅|qīng qiǎn|疏影横斜水清浅|林逋《山园小梅》|4|1\n" +
                "咏絮|yǒng xù|咏絮之才，喻文思敏捷|《世说新语》|1|1\n" +
                "映雪|yìng xuě|囊萤映雪，勤学不辍|典故「囊萤映雪」|1|1\n" +
                "听雪|tīng xuě|静听落雪，意趣清宁|人文意象|4|2\n" +
                "枕石|zhěn shí|枕石漱流，亲近自然|《世说新语》|4|0\n" +
                "漱流|shù liú|枕石漱流，远离尘嚣|《世说新语》|4|0\n" +
                "衔月|xián yuè|山间衔月，清朗有画意|人文意象|4|2\n" +
                "照野|zhào yě|月光照野，天地澄明|人文意象|4|0\n" +
                "听澜|tīng lán|静听波澜，胸有丘壑|人文意象|4|0\n" +
                "栖云|qī yún|栖于云山，自在高远|人文意象|4|0\n" +
                "沐风|mù fēng|如沐春风，温和舒展|人文意象|5|2\n" +
                "涵清|hán qīng|涵养清和，心性澄明|人文意象|4|2\n" +
                "澄心|chéng xīn|澄心涤虑，明静通透|人文意象|4|2\n" +
                "溪山|xī shān|溪山清远，江湖意趣|人文意象|4|0\n" +
                "雪舟|xuě zhōu|雪夜孤舟，清绝洒脱|人文意象|4|0\n" +
                "江月|jiāng yuè|江天一色，月明人静|人文意象|4|1\n" +
                "云舒|yún shū|云卷云舒，从容自在|人文意象|4|1\n" +
                "庭芳|tíng fāng|庭前芳草，四时清和|人文意象|1|1\n" +
                "书言|shū yán|读书立言，文质相兼|人文意象|1|0\n" +
                "墨白|mò bái|墨分五色，白守初心|人文意象|1|0\n" +
                "砚秋|yàn qiū|砚田春秋，勤学有恒|人文意象|1|0\n" +
                "兰舟|lán zhōu|兰舟远渡，清雅同行|人文意象|1|1\n" +
                "芷兰|zhǐ lán|芷草幽兰，喻高洁品德|人文意象|1|1\n" +
                "瑾瑜|jǐn yú|瑾瑜美玉，喻才德珍贵|人文意象|1|2\n" +
                "怀瑜|huái yú|怀瑾握瑜，内藏美质|人文意象|1|0\n" +
                "明轩|míng xuān|明窗轩敞，心境开朗|人文意象|1|0\n" +
                "俊彦|jùn yàn|俊彦之士，才德出众|人文意象|1|0\n" +
                "少棠|shào táng|海棠年少，清朗明丽|人文意象|1|0\n" +
                "长策|cháng cè|深谋长策，志在四方|人文意象|2|0\n" +
                "铁衣|tiě yī|铁衣如雪，守土担当|人文意象|2|0\n" +
                "惊蛰|jīng zhé|春雷惊蛰，万物奋发|节气意象|2|0\n" +
                "照胆|zhào dǎn|肝胆相照，侠义赤诚|人文意象|2|0\n" +
                "横戈|héng gē|横戈立马，勇武有担当|人文意象|2|0\n" +
                "破阵|pò zhèn|破阵直前，锐不可当|人文意象|2|0\n" +
                "云程|yún chéng|云程发轫，前程高远|人文意象|3|0\n" +
                "万里|wàn lǐ|万里长风，胸怀辽阔|人文意象|3|0\n" +
                "山河|shān hé|山河入怀，气象宏大|人文意象|3|0\n" +
                "北望|běi wàng|北望中原，志在家国|人文意象|2|0\n" +
                "临川|lín chuān|临川怀远，思接千载|人文意象|4|0\n" +
                "渡川|dù chuān|渡川而行，坚毅有为|人文意象|3|0\n" +
                "松涛|sōng tāo|松涛入耳，苍劲清远|人文意象|4|0\n" +
                "竹影|zhú yǐng|竹影扫阶，清风自来|人文意象|4|1\n" +
                "梅雪|méi xuě|梅雪相映，傲骨清芬|人文意象|4|1\n" +
                "霜晴|shuāng qíng|霜后初晴，明净高远|人文意象|4|2\n" +
                "霞举|xiá jǔ|云霞高举，神采飘逸|人文意象|1|0\n" +
                "星垂|xīng chuí|星垂平野，天地辽阔|杜甫《旅夜书怀》|5|0\n" +
                "月涌|yuè yǒng|月涌大江，气象雄浑|杜甫《旅夜书怀》|3|0\n" +
                "江流|jiāng liú|江流天地外，山色有无中|王维《汉江临眺》|4|0\n" +
                "山色|shān sè|山色有无中，远景空蒙|王维《汉江临眺》|4|2\n" +
                "清川|qīng chuān|清川带长薄，车马去闲闲|王维《归嵩山作》|4|0\n" +
                "暮云|mù yún|暮云合璧，落日熔金|李清照《永遇乐》|4|1\n" +
                "春晖|chūn huī|谁言寸草心，报得三春晖|孟郊《游子吟》|1|2\n" +
                "寸心|cùn xīn|寸心相知，诚挚不移|人文意象|1|2\n" +
                "知行|zhī xíng|知行相济，明理笃行|人文意象|1|0\n" +
                "守一|shǒu yī|抱元守一，专心致志|人文意象|1|0\n" +
                "清和|qīng hé|天气清和，心性平和|人文意象|4|2\n" +
                "景明|jǐng míng|春和景明，波澜不惊|范仲淹《岳阳楼记》|5|0\n" +
                "春和|chūn hé|春和景明，生机和煦|范仲淹《岳阳楼记》|5|2\n" +
                "岸芷|àn zhǐ|岸芷汀兰，郁郁青青|范仲淹《岳阳楼记》|1|1\n" +
                "汀兰|tīng lán|岸芷汀兰，清雅芬芳|范仲淹《岳阳楼记》|1|1";

            foreach (string line in rows.Split('\n'))
            {
                string row = line.Trim();
                if (row.Length == 0)
                    continue;
                string[] p = row.Split('|');
                if (p.Length != 6 || p[0].Length != 2)
                    continue;
                data.Phrases.Add(new PhraseEntry
                {
                    Given = p[0], Pinyin = p[1], Meaning = p[2], Source = p[3],
                    Styles = int.Parse(p[4], CultureInfo.InvariantCulture),
                    Gender = int.Parse(p[5], CultureInfo.InvariantCulture),
                });
            }
        }
    }
}
