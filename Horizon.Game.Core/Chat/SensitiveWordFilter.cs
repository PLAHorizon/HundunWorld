using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Horizon.Game.Core.Chat
{
    /// <summary>
    /// 游戏内聊天合规过滤器（Gateway 服务端唯一入口）。
    /// <para>
    /// 底层复用 <see cref="Horizon.Core.Security.SensitiveWordFilter"/> 的分类合规词库
    /// （政治 / 宗教极端 / 民族歧视 / 色情 / 暴力 / 犯罪 / 通用滥用），该合规底座<strong>始终生效、不可关闭</strong>；
    /// 运行目录下 <c>sensitive-words.txt</c> 或 <see cref="SetWords"/> 注入的词条只作为补充，不能覆盖合规底座。
    /// </para>
    /// <para>
    /// 抗绕过：匹配前剔除零宽字符与空白，使「傻 逼」「f\u200buck」等插空写法同样命中。
    /// 线程安全：首次访问或 <see cref="Reload"/> 后按需重建。
    /// </para>
    /// </summary>
    public static class SensitiveWordFilter
    {
        private static readonly object Gate = new object();
        private static Horizon.Core.Security.SensitiveWordFilter _filter;
        private static bool _loaded;

        /// <summary>零宽字符：常被用来把敏感词拆开绕过匹配。</summary>
        private static readonly HashSet<char> ZeroWidthChars = new HashSet<char>
        {
            '\u200B', '\u200C', '\u200D', '\uFEFF'
        };

        /// <summary>补充词库文件（运行目录，每行一个词，# 起头为注释）。</summary>
        private static string WordFile => Path.Combine(AppContext.BaseDirectory, "sensitive-words.txt");

        /// <summary>
        /// 注入补充词条（叠加到分类合规词库之上，不会移除任何法定合规词条）。
        /// </summary>
        public static void SetWords(IEnumerable<string> words)
        {
            var extras = CollectWords(words);
            lock (Gate)
            {
                _filter = BuildFilter(extras);
                _loaded = true;
            }
        }

        /// <summary>强制下次访问重新加载补充词库并重建过滤器。</summary>
        public static void Reload()
        {
            lock (Gate) _loaded = false;
        }

        private static Horizon.Core.Security.SensitiveWordFilter BuildFilter(IEnumerable<string> extras)
        {
            // 无参构造即加载全部分类合规词库，属于不可关闭的底线。
            var filter = new Horizon.Core.Security.SensitiveWordFilter();
            filter.LoadWords(Horizon.Core.Security.SensitiveWordCategory.General, extras);
            return filter;
        }

        private static IEnumerable<string> CollectWords(IEnumerable<string> words)
        {
            if (words == null) yield break;
            foreach (var w in words)
            {
                var t = w?.Trim();
                if (!string.IsNullOrEmpty(t)) yield return t;
            }
        }

        private static IEnumerable<string> LoadExtraWordsFromFile()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(WordFile))
                {
                    foreach (var line in File.ReadAllLines(WordFile))
                    {
                        var w = line.Trim();
                        if (w.Length > 0 && !w.StartsWith("#")) set.Add(w);
                    }
                }
            }
            catch
            {
                // 补充词库读取失败不影响主流程：分类合规词库仍然生效。
            }
            return set;
        }

        private static void Ensure()
        {
            if (_loaded) return;
            lock (Gate)
            {
                if (_loaded) return;
                _filter = BuildFilter(LoadExtraWordsFromFile());
                _loaded = true;
            }
        }

        /// <summary>是否命中违规内容（分类合规词库 + 补充词库，抗插空绕过）。</summary>
        public static bool Contains(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            lock (Gate)
            {
                Ensure();
                return _filter.ContainsSensitiveWord(Normalize(text));
            }
        }

        /// <summary>
        /// 把命中的敏感词替换为等长 <c>*</c>。
        /// <para>注意：主流程对违规发言是直接拒绝，不打码放行；本方法仅保留给需要脱敏展示的非聊天场景。</para>
        /// </summary>
        public static string Mask(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            lock (Gate)
            {
                Ensure();
                return _filter.FilterText(text) ?? text;
            }
        }

        /// <summary>剔除零宽字符与空白后再做子串匹配，堵住常见插空绕过。</summary>
        private static string Normalize(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (ZeroWidthChars.Contains(c) || char.IsWhiteSpace(c)) continue;
                sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
