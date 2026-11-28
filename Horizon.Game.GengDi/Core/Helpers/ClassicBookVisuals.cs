using System;
using System.Linq;
using Avalonia.Media;

namespace Horizon.Game.GengDi.Core.Helpers
{
    /// <summary>
    /// 典籍模块视觉解析：把 GdTheme 的 token 转成画刷，并提供无图书封的竖排书名。
    /// 与 FlowerSpeciesDetailViewModel.ResolveThemeBrush 保持同一解析约定。
    /// </summary>
    public static class ClassicBookVisuals
    {
        public static IBrush ResolveThemeBrush(string resourceKey, IBrush fallback = null)
        {
            if (Avalonia.Application.Current?.TryGetResource(resourceKey, null, out var resource) == true
                && resource is IBrush brush)
            {
                return brush;
            }

            return fallback ?? Brushes.SlateGray;
        }

        public static Color ResolveThemeColor(string resourceKey, Color fallback)
        {
            if (Avalonia.Application.Current?.TryGetResource(resourceKey, null, out var resource) == true
                && resource is Color color)
            {
                return color;
            }

            return fallback;
        }

        /// <summary>按配色名解析书封渐变（如 ochre → GdBookOchreBrush）。</summary>
        public static IBrush CoverBrush(string palette)
        {
            var suffix = NormalizePalette(palette);
            return ResolveThemeBrush($"GdBook{suffix}Brush", Brushes.Indigo);
        }

        /// <summary>按配色名解析类目圆点色（取渐变起始色）。</summary>
        public static IBrush AccentBrush(string palette)
        {
            var suffix = NormalizePalette(palette);
            var color = ResolveThemeColor($"GdBook{suffix}A", Colors.Indigo);
            return new SolidColorBrush(color);
        }

        /// <summary>把「齐民要术」转成逐字换行，供书封竖排书名使用。</summary>
        public static string VerticalTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return string.Empty;
            }

            var chars = title.Where(c => !char.IsWhiteSpace(c)).ToArray();
            return string.Join("\n", chars);
        }

        public static string NormalizePalette(string palette)
        {
            if (string.IsNullOrWhiteSpace(palette))
            {
                return "Indigo";
            }

            var value = palette.Trim();
            var first = char.ToUpperInvariant(value[0]);
            var rest = value.Length > 1 ? value.Substring(1).ToLowerInvariant() : string.Empty;
            var suffix = first + rest;

            return suffix switch
            {
                "Indigo" or "Jade" or "Cinnabar" or "Ochre" or "Slate" or "Plum" => suffix,
                _ => "Indigo"
            };
        }

        /// <summary>类目 → 默认书封配色（与设计稿「经蓝 / 史朱 / 子青 / 集紫 / 农赭 / 医墨 / 兵朱」一致）。</summary>
        public static string PaletteForCategory(string category)
        {
            return category switch
            {
                "经部" => "indigo",
                "史部" => "cinnabar",
                "子部" => "jade",
                "集部" => "plum",
                "诗词" => "plum",
                "农书" => "ochre",
                "医典" => "slate",
                "兵书" => "cinnabar",
                _ => "indigo"
            };
        }
    }
}
