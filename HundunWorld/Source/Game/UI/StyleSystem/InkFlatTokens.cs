using FlaxEngine;

namespace HundunWorld.Game.UI.StyleSystem
{
    /// <summary>
    /// 「墨域 Flat」设计令牌 v2。
    /// <para>
    /// 与 <see cref="UIStyleTokens"/> / <see cref="InkWashTheme"/> 并存：旧令牌描述“质感”（渐变、辉光、内阴影），
    /// 本类描述“层级”（表面明度阶梯 + 单层细线）。过渡期由页面与基元自行选择，Flat 皮肤验收后再整体切换。
    /// </para>
    /// <para>
    /// 使用约束（评审口径）：
    /// <list type="bullet">
    ///   <item>表面只用纯色：禁止再叠纵向玻璃渐变、顶部 1px 高光、内阴影。</item>
    ///   <item>层级只用 <c>Surface1..4</c> 表达；阴影仅限弹层（<see cref="Elevation1"/>）。</item>
    ///   <item>交互色统一用 <see cref="Accent"/>；鎏金只保留给货币数字、品质「传世/金」、印章。</item>
    ///   <item>圆角与时长只取本类常量，避免页面各写一套。</item>
    /// </list>
    /// </para>
    /// </summary>
    public static class InkFlatTokens
    {
        #region 表面（替代所有渐变）

        /// <summary>页面底 #0C0F14。</summary>
        public static readonly Color SurfaceBase = new Color(12f / 255f, 15f / 255f, 20f / 255f, 1f);

        /// <summary>分区 / 侧栏 #11151C。</summary>
        public static readonly Color Surface1 = new Color(17f / 255f, 21f / 255f, 28f / 255f, 1f);

        /// <summary>面板 / 卡片（默认）#171C24。</summary>
        public static readonly Color Surface2 = new Color(23f / 255f, 28f / 255f, 36f / 255f, 1f);

        /// <summary>输入 / 抬升卡 / 子卡片 #1E242E。</summary>
        public static readonly Color Surface3 = new Color(30f / 255f, 36f / 255f, 46f / 255f, 1f);

        /// <summary>悬停 / 按下 / 选中底 #262D39。</summary>
        public static readonly Color Surface4 = new Color(38f / 255f, 45f / 255f, 57f / 255f, 1f);

        /// <summary>细线描边 rgba(255,255,255,0.07)。</summary>
        public static readonly Color Hairline = new Color(1f, 1f, 1f, 0.07f);

        /// <summary>强细线 rgba(255,255,255,0.13)，悬停/聚焦前一刻的边界。</summary>
        public static readonly Color HairlineStrong = new Color(1f, 1f, 1f, 0.13f);

        /// <summary>唯一允许的投影（弹层 / 拖拽），表面不用。</summary>
        public static readonly Color Elevation1 = new Color(0f, 0f, 0f, 0.28f);

        #endregion

        #region 强调与文本

        /// <summary>主交互色 青玉 #7EAB9E。</summary>
        public static readonly Color Accent = new Color(126f / 255f, 171f / 255f, 158f / 255f, 1f);

        /// <summary>强调色亮一级 #9FD3C1（悬停）。</summary>
        public static readonly Color AccentBright = new Color(159f / 255f, 211f / 255f, 193f / 255f, 1f);

        /// <summary>强调色淡痕 rgba(126,171,158,0.14)：字砖底、选中底、标签底。</summary>
        public static readonly Color AccentWash = new Color(126f / 255f, 171f / 255f, 158f / 255f, 0.14f);

        /// <summary>强调色描边 rgba(126,171,158,0.42)：悬停/选中边框。</summary>
        public static readonly Color AccentLine = new Color(126f / 255f, 171f / 255f, 158f / 255f, 0.42f);

        /// <summary>强调底上的文字（深墨）#08110F。</summary>
        public static readonly Color OnAccent = new Color(8f / 255f, 17f / 255f, 15f / 255f, 1f);

        /// <summary>主文本 宣纸白 #F0ECE5。</summary>
        public static readonly Color TextPrimary = new Color(240f / 255f, 236f / 255f, 229f / 255f, 1f);

        /// <summary>次文本 #A29D93。</summary>
        public static readonly Color TextSecondary = new Color(162f / 255f, 157f / 255f, 147f / 255f, 1f);

        /// <summary>弱文本 #6E6A62。</summary>
        public static readonly Color TextTertiary = new Color(110f / 255f, 106f / 255f, 98f / 255f, 1f);

        /// <summary>金色 #C8A858：只用于货币数字、品质「传世/金」、印章。</summary>
        public static readonly Color Gold = new Color(200f / 255f, 168f / 255f, 88f / 255f, 1f);

        /// <summary>危险 / 生命值 #C0554F。</summary>
        public static readonly Color Blood = new Color(192f / 255f, 85f / 255f, 79f / 255f, 1f);

        /// <summary>全局 Flat 皮肤开关。默认开启：功能页统一使用「墨域 Flat」。</summary>
        public static bool Enabled { get; set; } = true;

        /// <summary>面板默认描边：Flat 使用发丝线，旧皮肤保留弱金线（独立字面值，避免主题静态初始化循环）。</summary>
        public static Color PanelBorder => Enabled
            ? Hairline : new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.15f);

        /// <summary>raised / 输入控件描边。</summary>
        public static Color ControlBorder => Enabled
            ? Hairline : new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.15f);

        /// <summary>默认面板底色；仅替换原本的深墨中性面，彩色状态底由调用方保留。</summary>
        public static Color PanelSurface(float alpha = 0.85f)
            => Enabled ? WithAlpha(Surface2, alpha) : new Color(20f / 255f, 23f / 255f, 30f / 255f, alpha);

        /// <summary>Flat 标题色：宣纸白；旧皮肤为鎏金。</summary>
        public static Color TitleText => Enabled
            ? TextPrimary : new Color(224f / 255f, 200f / 255f, 128f / 255f, 1f);

        /// <summary>Flat 次级标题/分组强调：青玉；旧皮肤为鎏金。</summary>
        public static Color SectionAccent => Enabled
            ? Accent : new Color(200f / 255f, 168f / 255f, 88f / 255f, 1f);

        /// <summary>Flat 次级正文。</summary>
        public static Color SecondaryText => Enabled
            ? TextSecondary : new Color(184f / 255f, 176f / 255f, 160f / 255f, 1f);

        /// <summary>Flat 弱正文。</summary>
        public static Color MutedText => Enabled
            ? TextTertiary : new Color(138f / 255f, 130f / 255f, 117f / 255f, 1f);

        /// <summary>面板默认圆角，兼容旧布局的 8px 上限。</summary>
        public static float PanelCornerRadius(float fallback = 8f)
            => Enabled ? RadiusPanel : fallback;

        /// <summary>卡片 / 列表行圆角。</summary>
        public static float CardCornerRadius(float fallback = 4f)
            => Enabled ? RadiusCard : fallback;

        /// <summary>小控件 / 字砖圆角。</summary>
        public static float ControlCornerRadius(float fallback = 2f)
            => Enabled ? RadiusControl : fallback;

        /// <summary>把旧页面常用的 2/4/8px 圆角映射到 Flat 阶梯；0 保留给顶栏与分割条。</summary>
        public static float NormalizePanelRadius(float radius)
        {
            if (!Enabled || radius <= 0f) return radius;
            if (radius <= 2.1f) return RadiusChip;
            if (radius <= 5f) return RadiusControl;
            if (radius <= 9f) return RadiusPanel;
            return radius;
        }

        /// <summary>
        /// 只收敛旧鎏金三令牌的弱描边；品质色、朱红、青玉和高透明状态色保持原样。
        /// </summary>
        public static Color NormalizePanelBorder(Color color)
        {
            if (!Enabled || color.A <= 0f || color.A > 0.34f) return color;

            bool Matches(Color candidate, Color gold)
                => Mathf.Abs(candidate.R - gold.R) < 0.035f
                   && Mathf.Abs(candidate.G - gold.G) < 0.035f
                   && Mathf.Abs(candidate.B - gold.B) < 0.035f;

            var goldPrimary = new Color(200f / 255f, 168f / 255f, 88f / 255f, 1f);
            var goldBright = new Color(224f / 255f, 200f / 255f, 128f / 255f, 1f);
            var goldDeep = new Color(138f / 255f, 116f / 255f, 56f / 255f, 1f);
            bool legacyGold = Matches(color, goldPrimary)
                              || Matches(color, goldBright)
                              || Matches(color, goldDeep);
            return legacyGold ? Hairline : color;
        }

        #endregion

        #region 形状

        /// <summary>弹层 / 大面板圆角 14。</summary>
        public const float RadiusPanel = 14f;

        /// <summary>卡片 / 列表行圆角 12。</summary>
        public const float RadiusCard = 12f;

        /// <summary>控件（输入、按钮、字砖）圆角 10。</summary>
        public const float RadiusControl = 10f;

        /// <summary>字砖 / 小方块圆角 8。</summary>
        public const float RadiusChip = 8f;

        /// <summary>胶囊 999。</summary>
        public const float RadiusPill = 999f;

        #endregion

        #region 动效（秒）

        /// <summary>按下 / 图标切换 0.10s。</summary>
        public const float MotionFast = 0.10f;

        /// <summary>悬停 / 颜色变化 / 焦点环 0.16s。</summary>
        public const float MotionBase = 0.16f;

        /// <summary>弹层 / 页签 / 切页 0.24s。</summary>
        public const float MotionSlow = 0.24f;

        /// <summary>数值 / 进度 0.42s。</summary>
        public const float MotionData = 0.42f;

        #endregion

        #region 便捷构造

        /// <summary>返回保留 RGB 的指定透明度变体。</summary>
        public static Color WithAlpha(Color color, float alpha)
        {
            return new Color(color.R, color.G, color.B, alpha);
        }

        /// <summary>按 0~1 插值两个表面色（悬停过渡用，避免瞬间跳变）。</summary>
        public static Color Lerp(Color from, Color to, float t)
        {
            t = Mathf.Clamp(t, 0f, 1f);
            return new Color(
                from.R + (to.R - from.R) * t,
                from.G + (to.G - from.G) * t,
                from.B + (to.B - from.B) * t,
                from.A + (to.A - from.A) * t);
        }

        #endregion
    }
}
