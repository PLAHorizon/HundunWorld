using FlaxEngine;
using FlaxEngine.GUI;
using System;
using System.Collections.Generic;

namespace HundunWorld.Game.UI.StyleSystem
{
    /// <summary>
    /// 燕云十六声风格水墨武侠 UI 主题 Token 系统。
    /// 对应 HTML 设计方案 <c>colors_and_type.css</c> 中的 <c>:root</c> 变量，
    /// 作为所有 Ink 组件与页面的设计 Token 来源。
    /// 与 <see cref="ChineseClassicalTheme"/> 并存，互不引用，不替换旧 UI。
    /// </summary>
    public static class InkWashTheme
    {
        #region 背景层 — 深墨黑

        /// <summary>默认背景色 #0E1016</summary>
        public static readonly Color BaseDefault = new Color(14f / 255f, 16f / 255f, 22f / 255f, 1f);

        /// <summary>次级背景：Flat 使用 Surface1，Legacy 保持墨黑。</summary>
        public static Color BaseSecondary => InkFlatTokens.Enabled
            ? InkFlatTokens.Surface1 : new Color(20f / 255f, 23f / 255f, 30f / 255f, 1f);

        /// <summary>三级背景：Flat 使用 Surface3，Legacy 保持旧墨灰。</summary>
        public static Color BaseTertiary => InkFlatTokens.Enabled
            ? InkFlatTokens.Surface3 : new Color(28f / 255f, 31f / 255f, 40f / 255f, 1f);

        /// <summary>抬升背景：Flat 使用 Surface4，Legacy 保持旧墨灰。</summary>
        public static Color BaseElevated => InkFlatTokens.Enabled
            ? InkFlatTokens.Surface4 : new Color(26f / 255f, 29f / 255f, 38f / 255f, 1f);

        /// <summary>面板背景：Flat 为 Surface2 × 85%，Legacy 保持墨蓝半透明。</summary>
        public static Color Panel => InkFlatTokens.Enabled
            ? InkFlatTokens.WithAlpha(InkFlatTokens.Surface2, 0.85f)
            : new Color(20f / 255f, 23f / 255f, 30f / 255f, 0.85f);

        /// <summary>纯色面板背景：Flat 为 Surface2，Legacy 为 #14171E。</summary>
        public static Color PanelSolid => InkFlatTokens.Enabled
            ? InkFlatTokens.Surface2 : new Color(20f / 255f, 23f / 255f, 30f / 255f, 1f);

        /// <summary>虚空背景 #0E1016</summary>
        public static readonly Color Void = new Color(14f / 255f, 16f / 255f, 22f / 255f, 1f);

        /// <summary>深渊背景 #0A0B10</summary>
        public static readonly Color Abyss = new Color(10f / 255f, 11f / 255f, 16f / 255f, 1f);

        /// <summary>遮罩色 rgba(8,9,14,0.72)</summary>
        public static readonly Color Scrim = new Color(8f / 255f, 9f / 255f, 14f / 255f, 0.72f);

        /// <summary>金雾叠加层 rgba(200,168,88,0.04) — 对应 --ink-bg-mist</summary>
        public static readonly Color BgMist = new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.04f);

        /// <summary>悬停高亮底：Flat 使用 Surface3 半透明，Legacy 为淡金。</summary>
        public static Color BgHover => InkFlatTokens.Enabled
            ? InkFlatTokens.WithAlpha(InkFlatTokens.Surface3, 0.62f)
            : new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.08f);

        #endregion

        #region 鎏金系 — 品牌主色

        /// <summary>鎏金主色 #C8A858</summary>
        public static readonly Color GoldPrimary = new Color(200f / 255f, 168f / 255f, 88f / 255f, 1f);

        /// <summary>鎏金亮色 #E0C880</summary>
        public static readonly Color GoldBright = new Color(224f / 255f, 200f / 255f, 128f / 255f, 1f);

        /// <summary>鎏金深色 #8A7438</summary>
        public static readonly Color GoldDeep = new Color(138f / 255f, 116f / 255f, 56f / 255f, 1f);

        /// <summary>鎏金辉光 rgba(200,168,88,0.4)</summary>
        public static readonly Color GoldGlow = new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.4f);

        /// <summary>品牌悬停色 #E0C880</summary>
        public static readonly Color BrandHover = new Color(224f / 255f, 200f / 255f, 128f / 255f, 1f);

        /// <summary>品牌激活色 #8A7438</summary>
        public static readonly Color BrandActive = new Color(138f / 255f, 116f / 255f, 56f / 255f, 1f);

        /// <summary>品牌禁用色 rgba(200,168,88,0.28)</summary>
        public static readonly Color BrandDisabled = new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.28f);

        /// <summary>弱化金 rgba(200,168,88,0.5) — 对应 --ink-gold-dim</summary>
        public static readonly Color GoldDim = new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.5f);

        /// <summary>淡金：保留给品质、货币与成就等金色语义。</summary>
        public static readonly Color GoldFaint = new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.15f);

        /// <summary>弱选中/悬停底：Flat 改为青玉淡痕，避免交互大面积铺金。</summary>
        public static Color GoldTrace => InkFlatTokens.Enabled
            ? InkFlatTokens.AccentWash
            : new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.08f);

        #endregion

        #region 古铜系 — 辅助主色

        /// <summary>古铜主色 #B87333</summary>
        public static readonly Color BronzePrimary = new Color(184f / 255f, 115f / 255f, 51f / 255f, 1f);

        /// <summary>古铜亮色 #D4944E</summary>
        public static readonly Color BronzeBright = new Color(212f / 255f, 148f / 255f, 78f / 255f, 1f);

        /// <summary>古铜深色 #7A4A20</summary>
        public static readonly Color BronzeDeep = new Color(122f / 255f, 74f / 255f, 32f / 255f, 1f);

        /// <summary>古铜辉光 rgba(184,115,51,0.4)</summary>
        public static readonly Color BronzeGlow = new Color(184f / 255f, 115f / 255f, 51f / 255f, 0.4f);

        #endregion

        #region 朱红系 — 战斗/危险/传世品质强调

        /// <summary>朱红主色 #c0392b</summary>
        public static readonly Color VermilionPrimary = new Color(192f / 255f, 57f / 255f, 43f / 255f, 1f);

        /// <summary>朱红亮色 #d9504a</summary>
        public static readonly Color VermilionBright = new Color(217f / 255f, 80f / 255f, 74f / 255f, 1f);

        /// <summary>朱红深色 #a93226</summary>
        public static readonly Color VermilionDeep = new Color(169f / 255f, 50f / 255f, 38f / 255f, 1f);

        /// <summary>朱红褪色 #8b2a20</summary>
        public static readonly Color VermilionFaded = new Color(139f / 255f, 42f / 255f, 32f / 255f, 1f);

        /// <summary>朱红辉光 rgba(192,57,43,0.4)</summary>
        public static readonly Color VermilionGlow = new Color(192f / 255f, 57f / 255f, 43f / 255f, 0.4f);

        #endregion

        #region 纸色系 — 浅色卷轴/对话框/信笺面板

        /// <summary>纸色亮色 #f5f0e8</summary>
        public static readonly Color PaperBright = new Color(245f / 255f, 240f / 255f, 232f / 255f, 1f);

        /// <summary>纸色 #ebe5d8</summary>
        public static readonly Color Paper = new Color(235f / 255f, 229f / 255f, 216f / 255f, 1f);

        /// <summary>陈旧纸色 #d4c9b8</summary>
        public static readonly Color PaperAged = new Color(212f / 255f, 201f / 255f, 184f / 255f, 1f);

        /// <summary>褪色纸色 #c8bba8</summary>
        public static readonly Color PaperFaded = new Color(200f / 255f, 187f / 255f, 168f / 255f, 1f);

        /// <summary>暗纸色 #a89e8a</summary>
        public static readonly Color PaperDark = new Color(168f / 255f, 158f / 255f, 138f / 255f, 1f);

        /// <summary>纸色面板背景 rgba(245,240,232,0.92)</summary>
        public static readonly Color PaperPanelBg = new Color(245f / 255f, 240f / 255f, 232f / 255f, 0.92f);

        /// <summary>纸色面板边框 rgba(168,158,138,0.4)</summary>
        public static readonly Color PaperPanelBorder = new Color(168f / 255f, 158f / 255f, 138f / 255f, 0.4f);

        #endregion

        #region 春青系 — 主色品牌色（新设计方案 game-ui-system 核心）

        /// <summary>春青主色 #7EAB9E — 对应 --ink-jade-primary，生命/内力/增益主色</summary>
        public static readonly Color JadePrimary = new Color(126f / 255f, 171f / 255f, 158f / 255f, 1f);

        /// <summary>嫩绿青亮色 #A8D4C4 — 对应 --ink-jade-bright，悬停态/高亮/青玉萤光粒子</summary>
        public static readonly Color JadeBright = new Color(168f / 255f, 212f / 255f, 196f / 255f, 1f);

        /// <summary>深青色 #5E8B7E — 对应 --ink-jade-deep，按下态/激活态/描边强调</summary>
        public static readonly Color JadeDeep = new Color(94f / 255f, 139f / 255f, 126f / 255f, 1f);

        /// <summary>春青辉光 rgba(126,171,158,0.45) — 对应 --ink-jade-glow</summary>
        public static readonly Color JadeGlow = new Color(126f / 255f, 171f / 255f, 158f / 255f, 0.45f);

        /// <summary>弱化青 rgba(126,171,158,0.55) — 对应 --ink-jade-dim</summary>
        public static readonly Color JadeDim = new Color(126f / 255f, 171f / 255f, 158f / 255f, 0.55f);

        /// <summary>极弱青 rgba(126,171,158,0.15) — 对应 --ink-jade-faint</summary>
        public static readonly Color JadeFaint = new Color(126f / 255f, 171f / 255f, 158f / 255f, 0.15f);

        #endregion

        #region 朱砂系 — 生命/危险补充色

        /// <summary>血色主色 #B85450 — 对应 --ink-blood-primary，敌对/扣血/危险</summary>
        public static readonly Color BloodPrimary = new Color(184f / 255f, 84f / 255f, 80f / 255f, 1f);

        /// <summary>血色亮色 #D87470 — 对应 --ink-blood-bright，高亮态/删除/扣减</summary>
        public static readonly Color BloodBright = new Color(216f / 255f, 116f / 255f, 112f / 255f, 1f);

        /// <summary>血色深色 #8A3E3A — 对应 --ink-blood-deep，铜牌/深底</summary>
        public static readonly Color BloodDeep = new Color(138f / 255f, 62f / 255f, 58f / 255f, 1f);

        /// <summary>血色辉光 rgba(184,84,80,0.4) — 对应 --ink-blood-glow</summary>
        public static readonly Color BloodGlow = new Color(184f / 255f, 84f / 255f, 80f / 255f, 0.4f);

        /// <summary>弱化血色 rgba(184,84,80,0.5) — 对应 --ink-blood-dim</summary>
        public static readonly Color BloodDim = new Color(184f / 255f, 84f / 255f, 80f / 255f, 0.5f);

        /// <summary>淡血色 rgba(184,84,80,0.12) — 对应 --ink-blood-faint，仇人/危险底色</summary>
        public static readonly Color BloodFaint = new Color(184f / 255f, 84f / 255f, 80f / 255f, 0.12f);

        #endregion

        #region 春色 / 墨青系 — 自然生机与深潭墨韵

        /// <summary>墨青底色 #0E1318</summary>
        public static readonly Color InkCyanBase = new Color(14f / 255f, 19f / 255f, 24f / 255f, 1f);

        /// <summary>墨青次级 #121A20</summary>
        public static readonly Color InkCyanSecondary = new Color(18f / 255f, 26f / 255f, 32f / 255f, 1f);

        /// <summary>春色芽绿 #8FAE6B</summary>
        public static readonly Color SpringGreenPrimary = new Color(143f / 255f, 174f / 255f, 107f / 255f, 1f);

        /// <summary>春色亮绿 #A8C77D</summary>
        public static readonly Color SpringGreenBright = new Color(168f / 255f, 199f / 255f, 125f / 255f, 1f);

        /// <summary>春色辉光 rgba(143,174,107,0.35)</summary>
        public static readonly Color SpringGreenGlow = new Color(143f / 255f, 174f / 255f, 107f / 255f, 0.35f);

        /// <summary>墨青半透明面板 rgba(18,26,32,0.85)</summary>
        public static readonly Color PanelInkCyan = new Color(18f / 255f, 26f / 255f, 32f / 255f, 0.85f);

        #endregion

        #region 品质色 — 九档，与材料品阶同一套色（白/绿/蓝/黄/紫/绯红/京红/橙/金）

        /*
         * 色值唯一权威是 Horizon.Game.Sim.Contracts 的 ItemQualityChain.ColorHex。
         * 这里逐字对应，改一处必须改两处——ItemEditorContractTests 会比对两边的数组，
         * 漂了就会红。档位顺序也与 ItemQualityChain 一致（0 白 → 8 金）。
         */

        /// <summary>白品 #8A8275</summary>
        public static readonly Color QualityCommon = new Color(138f / 255f, 130f / 255f, 117f / 255f, 1f);

        /// <summary>绿品 #6B8E5A</summary>
        public static readonly Color QualityUncommon = new Color(107f / 255f, 142f / 255f, 90f / 255f, 1f);

        /// <summary>蓝品 #4A7EA8</summary>
        public static readonly Color QualityRare = new Color(74f / 255f, 126f / 255f, 168f / 255f, 1f);

        /// <summary>黄品 #D0B24A</summary>
        public static readonly Color QualitySuperior = new Color(208f / 255f, 178f / 255f, 74f / 255f, 1f);

        /// <summary>紫品 #8B5E9E</summary>
        public static readonly Color QualityEpic = new Color(139f / 255f, 94f / 255f, 158f / 255f, 1f);

        /// <summary>绯红 #D0554E（偏亮，与京红拉开距离）</summary>
        public static readonly Color QualityCrimson = new Color(208f / 255f, 85f / 255f, 78f / 255f, 1f);

        /// <summary>京红 #A81E28（正红偏深）</summary>
        public static readonly Color QualityScarlet = new Color(168f / 255f, 30f / 255f, 40f / 255f, 1f);

        /// <summary>橙品 #CC7C3A（原「传说」暗金改为真橙，避免与金档糊在一起）</summary>
        public static readonly Color QualityLegendary = new Color(204f / 255f, 124f / 255f, 58f / 255f, 1f);

        /// <summary>金品 #E6CC80（顶档）</summary>
        public static readonly Color QualityArtifact = new Color(230f / 255f, 204f / 255f, 128f / 255f, 1f);

        #endregion

        #region 五行色 — ui-design-guidelines.md §1.4（饱和度降低 15% 融入水墨基调）

        /// <summary>金行 #D4C4A0（白） — 对应 --ink-element-metal，金生水</summary>
        public static readonly Color ElementMetal = new Color(212f / 255f, 196f / 255f, 160f / 255f, 1f);

        /// <summary>木行 #6B8E5A（青） — 对应 --ink-element-wood，木生火</summary>
        public static readonly Color ElementWood = new Color(107f / 255f, 142f / 255f, 90f / 255f, 1f);

        /// <summary>水行 #4A6E8A（黑） — 对应 --ink-element-water，水生木</summary>
        public static readonly Color ElementWater = new Color(74f / 255f, 110f / 255f, 138f / 255f, 1f);

        /// <summary>火行 #B85638（红） — 对应 --ink-element-fire，火生土</summary>
        public static readonly Color ElementFire = new Color(184f / 255f, 86f / 255f, 56f / 255f, 1f);

        /// <summary>土行 #8A7B5A（黄） — 对应 --ink-element-earth，土生金</summary>
        public static readonly Color ElementEarth = new Color(138f / 255f, 123f / 255f, 90f / 255f, 1f);

        /// <summary>
        /// 五行枚举，对应金/木/水/火/土。
        /// 用于功法、属性、阵法、相生相克关系展示。
        /// </summary>
        public enum InkElement
        {
            /// <summary>金行 — 金生水</summary>
            Metal,

            /// <summary>木行 — 木生火</summary>
            Wood,

            /// <summary>水行 — 水生木</summary>
            Water,

            /// <summary>火行 — 火生土</summary>
            Fire,

            /// <summary>土行 — 土生金</summary>
            Earth
        }

        /// <summary>
        /// 根据五行返回对应色。
        /// </summary>
        /// <param name="element">五行</param>
        /// <returns>五行色</returns>
        public static Color ElementColor(InkElement element)
        {
            return element switch
            {
                InkElement.Metal => ElementMetal,
                InkElement.Wood => ElementWood,
                InkElement.Water => ElementWater,
                InkElement.Fire => ElementFire,
                InkElement.Earth => ElementEarth,
                _ => ElementMetal
            };
        }

        /// <summary>
        /// 判断 src 是否生克 dst（相生关系）。
        /// 相生序：金→水→木→火→土→金
        /// </summary>
        /// <param name="src">源五行</param>
        /// <param name="dst">目标五行</param>
        /// <returns>true=相生；false=不相生</returns>
        public static bool IsElementGenerating(InkElement src, InkElement dst)
        {
            return src switch
            {
                InkElement.Metal => dst == InkElement.Water,
                InkElement.Wood => dst == InkElement.Fire,
                InkElement.Water => dst == InkElement.Wood,
                InkElement.Fire => dst == InkElement.Earth,
                InkElement.Earth => dst == InkElement.Metal,
                _ => false
            };
        }

        #endregion

        #region 粒子动效色 — ink-particles.css（4 种粒子类型）

        /// <summary>金粉粒子核心 #F0D898（径向渐变中心色）</summary>
        public static readonly Color ParticleGoldCore = new Color(240f / 255f, 216f / 255f, 152f / 255f, 1f);

        /// <summary>金粉粒子中段 #C8A858（径向渐变 50%）</summary>
        public static readonly Color ParticleGoldMid = new Color(200f / 255f, 168f / 255f, 88f / 255f, 1f);

        /// <summary>金粉粒子辉光 rgba(200,168,88,0.8)</summary>
        public static readonly Color ParticleGoldGlow = new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.8f);

        /// <summary>金粉粒子外层辉光 rgba(200,168,88,0.4)</summary>
        public static readonly Color ParticleGoldGlowSoft = new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.4f);

        /// <summary>青玉萤光核心 #C8E6D8（径向渐变中心色）</summary>
        public static readonly Color ParticleJadeCore = new Color(200f / 255f, 230f / 255f, 216f / 255f, 1f);

        /// <summary>青玉萤光中段 #A8D4C4（径向渐变 50%）</summary>
        public static readonly Color ParticleJadeMid = new Color(168f / 255f, 212f / 255f, 196f / 255f, 1f);

        /// <summary>青玉萤光辉光 rgba(168,212,196,0.7)</summary>
        public static readonly Color ParticleJadeGlow = new Color(168f / 255f, 212f / 255f, 196f / 255f, 0.7f);

        /// <summary>青玉萤光外层辉光 rgba(126,171,158,0.4)</summary>
        public static readonly Color ParticleJadeGlowSoft = new Color(126f / 255f, 171f / 255f, 158f / 255f, 0.4f);

        /// <summary>环境微粒 rgba(168,212,196,0.5)</summary>
        public static readonly Color ParticleAmbientJade = new Color(168f / 255f, 212f / 255f, 196f / 255f, 0.5f);

        /// <summary>环境微粒金 rgba(224,200,128,0.4)</summary>
        public static readonly Color ParticleAmbientGold = new Color(224f / 255f, 200f / 255f, 128f / 255f, 0.4f);

        /// <summary>墨韵涟漪边 rgba(168,212,196,0.3)</summary>
        public static readonly Color RippleJade = new Color(168f / 255f, 212f / 255f, 196f / 255f, 0.3f);

        /// <summary>墨韵涟漪金边 rgba(224,200,128,0.4)</summary>
        public static readonly Color RippleGold = new Color(224f / 255f, 200f / 255f, 128f / 255f, 0.4f);

        #endregion

        #region 动效曲线与持续时间 — ink-particles.css + ui-design-guidelines.md §3

        /// <summary>
        /// 统一缓动曲线 — cubic-bezier(0.16, 1, 0.3, 1)，参考苹果 HIG ease-out。
        /// 用于所有粒子动效、面板过渡、按钮反馈。
        /// </summary>
        public static readonly Float2 EasingEaseOutC1 = new Float2(0.16f, 1.0f);

        /// <summary>动效曲线第三参数</summary>
        public const float EasingEaseOutC2 = 0.3f;

        /// <summary>动效曲线第四参数</summary>
        public const float EasingEaseOutC3 = 1.0f;

        /// <summary>金粉飘落持续时间 800ms — 对应 gold-burst 动画</summary>
        public const float DurationGoldBurst = 0.8f;

        /// <summary>墨韵涟漪持续时间 1200ms — 对应 ink-ripple 动画</summary>
        public const float DurationInkRipple = 1.2f;

        /// <summary>青玉萤光持续时间 1000ms — 对应 jade-firefly 动画</summary>
        public const float DurationJadeFirefly = 1.0f;

        /// <summary>环境微粒漂移周期 4000ms — 对应 ambient-drift 动画</summary>
        public const float DurationAmbientDrift = 4.0f;

        /// <summary>面板进入过渡 200ms — 对应 panel-entering 动画</summary>
        public const float DurationPanelEnter = 0.2f;

        /// <summary>面板进入 Y 位移 8px — 对应 translateY(8px)</summary>
        public const float PanelEnterOffsetY = 8f;

        /// <summary>Toast 入场持续时间 300ms — 对应 toast-slide-in 动画</summary>
        public const float DurationToastIn = 0.3f;

        /// <summary>Toast 入场 Y 位移 12px — 对应 translateY(-12px)</summary>
        public const float ToastInOffsetY = 12f;

        /// <summary>Toast 入场缩放 0.95 — 对应 scale(0.95)</summary>
        public const float ToastInScale = 0.95f;

        /// <summary>按钮按下缩放 0.97 — 对应 ds-btn:active scale(0.97)</summary>
        public const float ButtonPressScale = 0.97f;

        /// <summary>按钮按下过渡 100ms</summary>
        public const float DurationButtonPress = 0.1f;

        /// <summary>prefers-reduced-motion 模式下动画持续时间 0.01ms</summary>
        public const float DurationReducedMotion = 0.00001f;

        /// <summary>金粉粒子大小（小）4px</summary>
        public const float ParticleGoldSizeSm = 4f;

        /// <summary>金粉粒子大小（大）6px</summary>
        public const float ParticleGoldSizeLg = 6f;

        /// <summary>青玉萤光粒子大小 5px</summary>
        public const float ParticleJadeSize = 5f;

        /// <summary>环境微粒大小 3px</summary>
        public const float ParticleAmbientSize = 3f;

        /// <summary>墨韵涟漪初始描边 3px</summary>
        public const float RippleStrokeInitial = 3f;

        /// <summary>墨韵涟漪结束描边 1px</summary>
        public const float RippleStrokeFinal = 1f;

        /// <summary>墨韵涟漪第二环延迟 30%（动画 0-30% 不可见）</summary>
        public const float RippleSecondDelay = 0.3f;

        /// <summary>墨韵涟漪第二环最终缩放 1.2</summary>
        public const float RippleSecondScale = 1.2f;

        /// <summary>
        /// 判断是否启用 reduced motion（动效降至 0.01ms）。
        /// 默认返回 false，可由 InkParticleSystem 在初始化时根据系统偏好或玩家设置覆盖。
        /// </summary>
        public static bool ReducedMotion { get; set; } = false;

        /// <summary>
        /// 根据当前动效偏好返回实际持续时间。
        /// </summary>
        /// <param name="duration">正常模式下的持续时间（秒）</param>
        /// <returns>实际持续时间</returns>
        public static float GetDuration(float duration)
        {
            return ReducedMotion ? DurationReducedMotion : duration;
        }

        #endregion

        #region 状态色 — colors_and_type.css 暗色覆盖值

        /// <summary>成功状态 #5E8B5E — 对应 --status-success-default(dark)</summary>
        public static readonly Color Success = new Color(94f / 255f, 139f / 255f, 94f / 255f, 1f);

        /// <summary>警告状态 #C47B3E — 对应 --status-warning-default(dark)</summary>
        public static readonly Color Warning = new Color(196f / 255f, 123f / 255f, 62f / 255f, 1f);

        /// <summary>错误状态 #B85450（--status-error-default / --ink-blood-primary）</summary>
        public static readonly Color Error = new Color(184f / 255f, 84f / 255f, 80f / 255f, 1f);

        /// <summary>信息状态 #4A7BA8 — 对应 --status-info-default(dark)</summary>
        public static readonly Color Info = new Color(74f / 255f, 123f / 255f, 168f / 255f, 1f);

        /// <summary>提醒状态 #C49B5E — 对应 --status-alert-default(dark)</summary>
        public static readonly Color Alert = new Color(196f / 255f, 155f / 255f, 94f / 255f, 1f);

        /// <summary>提醒悬停 #D4BB7E — 对应 --status-alert-hover(dark)</summary>
        public static readonly Color AlertHover = new Color(212f / 255f, 187f / 255f, 126f / 255f, 1f);

        /// <summary>成功悬停 #7EAB7E — 对应 --status-success-hover(dark)</summary>
        public static readonly Color SuccessHover = new Color(126f / 255f, 171f / 255f, 126f / 255f, 1f);

        /// <summary>错误悬停 #D87470 — 对应 --status-error-hover(dark)，同 BloodBright</summary>
        public static readonly Color ErrorHover = BloodBright;

        #endregion

        #region 文字色

        /// <summary>默认文字 #F0EDE4 — 对应 --ink-text-primary，宣纸白</summary>
        public static readonly Color TextDefault = new Color(240f / 255f, 237f / 255f, 228f / 255f, 1f);

        /// <summary>次级文字：Flat 使用 #A29D93，Legacy 保持浅褐。</summary>
        public static Color TextSecondary => InkFlatTokens.Enabled
            ? InkFlatTokens.TextSecondary
            : new Color(184f / 255f, 176f / 255f, 160f / 255f, 1f);

        /// <summary>三级文字：Flat 使用 #6E6A62，Legacy 保持旧墨褐。</summary>
        public static Color TextTertiary => InkFlatTokens.Enabled
            ? InkFlatTokens.TextTertiary
            : new Color(138f / 255f, 130f / 255f, 117f / 255f, 1f);

        /// <summary>弱化文字 rgba(240,237,228,0.4) — 对应 --ink-text-faint</summary>
        public static readonly Color TextFaint = new Color(240f / 255f, 237f / 255f, 228f / 255f, 0.4f);

        /// <summary>禁用文字 rgba(240,237,228,0.3) — 对应 --ink-text-disabled</summary>
        public static readonly Color TextDisabled = new Color(240f / 255f, 237f / 255f, 228f / 255f, 0.3f);

        /// <summary>品牌文字 #E0C880；金色同时保留给成就、稀有与货币语义。</summary>
        public static readonly Color TextBrand = new Color(224f / 255f, 200f / 255f, 128f / 255f, 1f);

        /// <summary>品牌上文字 #1A1408</summary>
        public static readonly Color TextOnBrand = new Color(26f / 255f, 20f / 255f, 8f / 255f, 1f);

        /// <summary>纸色上文字 #2a2520</summary>
        public static readonly Color TextOnPaper = new Color(42f / 255f, 37f / 255f, 32f / 255f, 1f);

        /// <summary>金色强调文字 #C8A858 — 对应 --ink-text-gold</summary>
        public static readonly Color TextGold = new Color(200f / 255f, 168f / 255f, 88f / 255f, 1f);

        /// <summary>青色强调文字 #A8D4C4 — 对应 --ink-text-jade</summary>
        public static readonly Color TextJade = new Color(168f / 255f, 212f / 255f, 196f / 255f, 1f);

        /// <summary>危险/扣减文字 #D87470 — 对应 --ink-text-blood</summary>
        public static readonly Color TextBlood = new Color(216f / 255f, 116f / 255f, 112f / 255f, 1f);

        /// <summary>反色文本 #0E1016 — 对应 --ink-text-inverse，金底/青底上的反色文本</summary>
        public static readonly Color TextInverse = new Color(14f / 255f, 16f / 255f, 22f / 255f, 1f);

        /// <summary>朱红文字 #d9504a</summary>
        public static readonly Color TextVermilion = new Color(217f / 255f, 80f / 255f, 74f / 255f, 1f);

        #endregion

        #region 边框色

        /// <summary>中性边框 L1：Flat 使用发丝线，Legacy 为淡金。</summary>
        public static Color BorderNeutralL1 => InkFlatTokens.Enabled
            ? InkFlatTokens.Hairline : new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.08f);

        /// <summary>中性边框 L2：Flat 使用发丝线，Legacy 为弱金线。</summary>
        public static Color BorderNeutralL2 => InkFlatTokens.Enabled
            ? InkFlatTokens.Hairline : new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.15f);

        /// <summary>中性边框 L3：Flat 使用强一级发丝线，Legacy 为金线。</summary>
        public static Color BorderNeutralL3 => InkFlatTokens.Enabled
            ? InkFlatTokens.HairlineStrong : new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.25f);

        /// <summary>标准边框：Flat 使用单层细线；品质色与强调边框不走这里。</summary>
        public static Color BorderGold => InkFlatTokens.Enabled
            ? InkFlatTokens.Hairline : new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.25f);

        /// <summary>金色高亮边框（选中态）rgba(200,168,88,0.5) — 对应 --ink-border-gold-bright</summary>
        public static readonly Color BorderGoldBright = new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.5f);

        /// <summary>金色强边框 rgba(200,168,88,0.6) — 保留旧 Token 向后兼容</summary>
        public static readonly Color BorderGoldStrong = new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.6f);

        /// <summary>弱金边：Flat 自动收敛为中性发丝线。</summary>
        public static Color BorderGoldSubtle => InkFlatTokens.Enabled
            ? InkFlatTokens.Hairline : new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.15f);

        /// <summary>极弱描边：Flat 自动收敛为中性发丝线。</summary>
        public static Color BorderFaint => InkFlatTokens.Enabled
            ? InkFlatTokens.Hairline : new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.08f);

        /// <summary>青色边（增益/成功）rgba(94,139,126,0.3) — 对应 --ink-border-jade</summary>
        public static readonly Color BorderJade = new Color(94f / 255f, 139f / 255f, 126f / 255f, 0.3f);

        /// <summary>古铜边框 rgba(184,115,51,0.3)</summary>
        public static readonly Color BorderBronze = new Color(184f / 255f, 115f / 255f, 51f / 255f, 0.3f);

        /// <summary>朱红边框 rgba(192,57,43,0.35)</summary>
        public static readonly Color BorderVermilion = new Color(192f / 255f, 57f / 255f, 43f / 255f, 0.35f);

        /// <summary>分割线：Flat 使用白色 7% 发丝线，Legacy 为淡金。</summary>
        public static Color Divider => InkFlatTokens.Enabled
            ? InkFlatTokens.Hairline : new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.12f);

        #endregion

        #region 阴影 — 水墨纵深（新设计方案 game-ui-system）

        /// <summary>深阴影 rgba(0,0,0,0.6) — 对应 --ink-shadow-deep</summary>
        public static readonly Color ShadowDeep = new Color(0f, 0f, 0f, 0.6f);

        /// <summary>中阴影 rgba(0,0,0,0.4) — 对应 --ink-shadow-mid</summary>
        public static readonly Color ShadowMid = new Color(0f, 0f, 0f, 0.4f);

        /// <summary>软阴影 rgba(0,0,0,0.2) — 对应 --ink-shadow-soft</summary>
        public static readonly Color ShadowSoft = new Color(0f, 0f, 0f, 0.2f);

        /// <summary>金色辉光 rgba(200,168,88,0.2) — 对应 --ink-shadow-gold，传说品质发光</summary>
        public static readonly Color ShadowGold = new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.2f);

        /// <summary>春青辉光 rgba(126,171,158,0.45) — 玩家点发光，复用 JadeGlow</summary>
        public static readonly Color ShadowJade = JadeGlow;

        /// <summary>内阴影色 rgba(200,168,88,0.08) — 对应 --ink-shadow-inset (inset 0 1px 0)</summary>
        public static readonly Color ShadowInset = new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.08f);

        #endregion

        #region 圆角 — 古风克制（新设计方案 2/4/8/12/16px 阶梯）

        /// <summary>无圆角 0px</summary>
        public const float RadiusNone = 0f;

        /// <summary>小圆角：Flat 8px / Legacy 2px。</summary>
        public static float RadiusSm => InkFlatTokens.Enabled ? 8f : 2f;

        /// <summary>中圆角：Flat 10px / Legacy 4px。</summary>
        public static float RadiusMd => InkFlatTokens.Enabled ? 10f : 4f;

        /// <summary>大圆角：Flat 14px / Legacy 8px。</summary>
        public static float RadiusLg => InkFlatTokens.Enabled ? 14f : 8f;

        /// <summary>超大圆角：Flat 16px / Legacy 12px。</summary>
        public static float RadiusXl => InkFlatTokens.Enabled ? 16f : 12f;

        /// <summary>特大圆角：Flat 18px / Legacy 16px。</summary>
        public static float Radius2xl => InkFlatTokens.Enabled ? 18f : 16f;

        /// <summary>全圆角 999px</summary>
        public const float RadiusFull = 999f;

        #endregion

        #region 间距

        /// <summary>间距 1 — 4px</summary>
        public const float Space1 = 4f;

        /// <summary>间距 2 — 8px</summary>
        public const float Space2 = 8f;

        /// <summary>间距 3 — 12px</summary>
        public const float Space3 = 12f;

        /// <summary>间距 4 — 16px</summary>
        public const float Space4 = 16f;

        /// <summary>间距 5 — 24px</summary>
        public const float Space5 = 24f;

        /// <summary>间距 6 — 32px</summary>
        public const float Space6 = 32f;

        /// <summary>间距 8 — 48px</summary>
        public const float Space8 = 48f;

        #endregion

        #region 控件高度 — 燕云融合规范（hundun-yy-ui --ink-control-h-*）三尺寸

        /// <summary>小控件高度 28px（--ink-control-h-sm）</summary>
        public const float ControlHSm = 28f;

        /// <summary>中控件高度 36px（--ink-control-h-md，默认）</summary>
        public const float ControlHMd = 36f;

        /// <summary>大控件高度 44px（--ink-control-h-lg）</summary>
        public const float ControlHLg = 44f;

        #endregion

        #region 纹理资产路径 — SubTask 2.3

        /// <summary>横屏加载背景纹理资产路径</summary>
        public const string TexAssetPathLoadingLandscape = "Content/InkWash/Textures/bg-loading-landscape";

        /// <summary>山峦加载背景纹理资产路径</summary>
        public const string TexAssetPathLoadingMountain = "Content/InkWash/Textures/bg-loading-mountain";

        /// <summary>章节水墨背景纹理资产路径</summary>
        public const string TexAssetPathChapterInk = "Content/InkWash/Textures/bg-chapter-ink";

        /// <summary>水墨场景背景纹理资产路径</summary>
        public const string TexAssetPathInkWashScene = "Content/InkWash/Textures/bg-ink-wash-scene";

        /// <summary>角色命名背景纹理资产路径</summary>
        public const string TexAssetPathCcNaming = "Content/InkWash/Textures/bg-cc-naming";

        /// <summary>角色预览背景纹理资产路径（带 .flax 后缀）</summary>
        public const string TexAssetPathCharPreviewV2 = "Content/InkWash/Textures/bg-char-preview-v2.flax";

        #endregion

        #region 字体系统

        public enum FontRole
        {
            Display,
            Heading,
            Body,
            Number,
            Prose
        }

        public const string FontAssetPathDisplay = "Content/Fonts/NotoSerifSC-Bold.flax";
        public const string FontAssetPathHeading = "Content/Fonts/NotoSerifSC-Bold.flax";
        public const string FontAssetPathBody = "Content/Fonts/NotoSansSC-Regular.flax";
        // Number 角色的默认字体必须能画中文：旧值 Inter-Bold 只有拉丁字形，
        // 打包后一旦加载成功，所有直接拿 GetFont(Number) 画的中文标签都会变方块。
        public const string FontAssetPathNumber = "Content/Fonts/NotoSansSC-Regular.flax";
        // Inter-Bold 只有拉丁字形；保留常量仅为兼容旧代码，GetFontForText 不再返回它：
        // 动态标签会先定字体后写文本，Latin-only 字体是打包后中文变方块的根因。
        public const string FontAssetPathNumberLatin = "Content/Fonts/Inter-Bold.flax";
        public const string FontAssetPathProse = "Content/Fonts/NotoSerifSC-Regular.flax";

        /// <summary>FlaxEngine 内置默认字体资产路径（降级兜底用）</summary>
        private const string EngineDefaultFontPath = "Content/Fonts/Source_Han_Serif_SC_Light_Light.flax";

        // ------------------------------------------------------------------
        // 字体资产 GUID（取自已导入 .flax 头部 offset 28 起的 16 字节）。
        // 打包（cooked）后 Content.GetAssetInfo(路径) 只会查 assets cache 的路径索引，
        // 命中与否取决于 cook 阶段的登记方式；GUID 则一定在索引里，所以加载顺序是
        // 「先 GUID，后路径变体」。资产被重新导入会换 GUID —— 那时 GUID 失效会自动
        // 落到路径回退，不影响出字，只需顺手更新这里的常量。
        // ------------------------------------------------------------------

        /// <summary>NotoSerifSC-Bold.flax（展示/标题）</summary>
        private static readonly System.Guid GuidDisplay = new System.Guid("bf2b5761-8299-46e8-8e96-7986c72bb49d");

        /// <summary>NotoSansSC-Regular.flax（正文；Number 角色与之共用，保证中文可显示）</summary>
        private static readonly System.Guid GuidBody = new System.Guid("d12bc478-5e32-4439-8ccb-51dee89180c6");

        /// <summary>Number 角色默认资产 = NotoSansSC-Regular（同正文，含中文）</summary>
        private static readonly System.Guid GuidNumber = new System.Guid("d12bc478-5e32-4439-8ccb-51dee89180c6");

        /// <summary>Inter-Bold.flax（纯拉丁数字专用，<b>只有拉丁字形，不含中文</b>）</summary>
        private static readonly System.Guid GuidNumberLatin = new System.Guid("e5f60459-5631-4850-a628-d5d318ce265f");

        /// <summary>NotoSerifSC-Regular.flax（宋体正文）</summary>
        private static readonly System.Guid GuidProse = new System.Guid("7fe651eb-b15c-4d62-a165-7c9f47e45742");

        /// <summary>Source_Han_Serif_SC_Light_Light.flax（兜底中文字体）</summary>
        private static readonly System.Guid GuidEngineDefault = new System.Guid("9c613534-a9d4-4289-82f8-1f268201e0b0");

        /// <summary>展示字体资产（运行时由 <see cref="InitializeFonts"/> 赋值，初始为 null）</summary>
        public static FontAsset FontDisplay;

        /// <summary>标题字体资产（运行时由 <see cref="InitializeFonts"/> 赋值，初始为 null）</summary>
        public static FontAsset FontHeading;

        /// <summary>正文字体资产（运行时由 <see cref="InitializeFonts"/> 赋值，初始为 null）</summary>
        public static FontAsset FontBody;

        /// <summary>数字角色字体资产（含中文，运行时由 <see cref="InitializeFonts"/> 赋值）</summary>
        public static FontAsset FontNumber;

        /// <summary>
        /// Inter-Bold 资产（仅保留加载用于诊断/兼容；<b>不再</b>绑定到任何 Label，
        /// 因为 Label 的字体在文本写入前就确定，Latin-only 字体会让运行期写入的中文变方块）。
        /// </summary>
        public static FontAsset FontNumberLatin;

        /// <summary>宋体正文资产（运行时由 <see cref="InitializeFonts"/> 赋值，初始为 null）</summary>
        public static FontAsset FontProse;

        /// <summary>引擎默认字体缓存（降级兜底，避免反复加载）</summary>
        private static FontAsset _engineDefaultFont;

        /// <summary>
        /// 判断字体资产是否已就绪（非空且已加载完成）。
        /// </summary>
        /// <param name="font">待检测的字体资产</param>
        /// <returns>已就绪返回 true，否则 false</returns>
        private static bool IsFontReady(FontAsset font)
        {
            return font != null && font.IsLoaded;
        }

        /// <summary>字体是否已完成初始化（可能由 <see cref="GetFont"/> 惰性触发）。</summary>
        public static bool FontsInitialized => _fontsInitialized;

        private static bool _fontsInitialized;
        private static bool _fontsLoading;

        /// <summary>是否已经把中文资产写进 Flax 全局 GUI 样式（幂等）。</summary>
        private static bool _globalGuiFontsApplied;

        /// <summary>上一次全部字体加载失败后的重试时刻（秒），避免每帧阻塞重试。</summary>
        private static float _fontRetryAt = -1f;

        /// <summary>「文本 → 字体」解析结果缓存（key = 角色 + 文本），避免每帧都逐字查字形。</summary>
        private static readonly Dictionary<string, FontAsset> _textFontCache = new Dictionary<string, FontAsset>();

        /// <summary>
        /// 获取（必要时加载并缓存）兜底字体资产，作为最终降级。
        /// 使用 Source_Han_Serif_SC_Light_Light 作为兜底（GUID 优先、路径回退）。
        /// 加载失败时返回 null，不抛异常。
        /// </summary>
        /// <returns>兜底字体资产，或 null</returns>
        private static FontAsset GetEngineDefaultFont()
        {
            if (IsFontReady(_engineDefaultFont))
                return _engineDefaultFont;

            _engineDefaultFont = LoadFontAsset(EngineDefaultFontPath, GuidEngineDefault, "EngineDefault");
            return _engineDefaultFont;
        }

        /// <summary>
        /// 从 Content/Fonts/ 加载全部水墨字体资产（幂等）。
        /// <see cref="GetFont"/> 在首次取字体时也会自动调用它 —— 这样任何在
        /// MainUIManager 之前就开始绘制的 UI（登录页、加载页、提前创建的技能栏）
        /// 都不会拿到 null 字体，不会出现"字没画出来"。
        /// </summary>
        public static void InitializeFonts()
        {
            if (_fontsInitialized || _fontsLoading)
                return;

            _fontsLoading = true;
            try
            {
                FontDisplay = LoadFontAsset(FontAssetPathDisplay, GuidDisplay, nameof(FontDisplay));
                FontHeading = LoadFontAsset(FontAssetPathHeading, GuidDisplay, nameof(FontHeading));
                FontBody = LoadFontAsset(FontAssetPathBody, GuidBody, nameof(FontBody));
                FontNumber = LoadFontAsset(FontAssetPathNumber, GuidNumber, nameof(FontNumber));
                FontNumberLatin = LoadFontAsset(FontAssetPathNumberLatin, GuidNumberLatin, nameof(FontNumberLatin));
                FontProse = LoadFontAsset(FontAssetPathProse, GuidProse, nameof(FontProse));

                _textFontCache.Clear();

                // 全部字体都没拿到时不要钉死"已初始化"，否则启动过早（内容系统未就绪）会导致
                // 整个进程生命周期内一直是空字体；改为 5 秒后重试。
                _fontsInitialized = IsFontReady(FontBody) || IsFontReady(FontHeading)
                                    || IsFontReady(FontDisplay) || IsFontReady(FontProse)
                                    || IsFontReady(FontNumber);
                if (_fontsInitialized)
                {
                    _fontRetryAt = -1f;
                    LogFontDiagnostics();
                    // 关键：把中文字体写进 Flax 全局 GUI 样式。插件、弹窗等没有显式
                    // 指定 Font 的控件会继续用引擎默认 Roboto，打包后中文全是方块。
                    ApplyGlobalGuiFonts();
                }
                else
                {
                    _fontRetryAt = (float)Time.UnscaledGameTime + 5f;
                    Debug.LogError("[InkWashTheme] 全部字体加载失败，5 秒后重试");
                }
            }
            finally
            {
                _fontsLoading = false;
            }
        }

        /// <summary>
        /// 把中文字体写进 Flax 全局 GUI 样式（<see cref="Style.Current"/>）。
        /// <para>
        /// 打包版日志实证：Ink UI 自身字体加载全部成功，但 NPC 对话、提示框等
        /// 未显式指定 Font 的控件仍然报 <c>Font Roboto doesn't contain character</c>。
        /// Roboto 是引擎默认字体，不含中文字形；编辑器里靠系统字体回退碰巧能看，
        /// 打包后就变方块。这里从官方全局样式入口根治，而不是逐个控件补丁。
        /// </para>
        /// <para>字号沿用引擎样式里的原值，只替换字体资产，不改变现有排版。</para>
        /// </summary>
        public static void ApplyGlobalGuiFonts()
        {
            if (_globalGuiFontsApplied)
                return;

            var style = Style.Current;
            if (style == null)
                return;

            var body = IsFontReady(FontBody) ? FontBody : GetFont(FontRole.Body);
            var heading = IsFontReady(FontHeading) ? FontHeading : body;
            if (!IsFontReady(body) && !IsFontReady(heading))
                return; // 字体还没就绪，InitializeFonts 重试时会再调用

            // Style.Font* 的类型是 FlaxEngine.Font（已烘焙字号），不是 FontReference，
            // 因此用 FontAsset.CreateFont(size) 生成对应字号的字体对象。
            float titleSize = style.FontTitle != null && style.FontTitle.Size > 0f ? style.FontTitle.Size : 24f;
            float largeSize = style.FontLarge != null && style.FontLarge.Size > 0f ? style.FontLarge.Size : 18f;
            float mediumSize = style.FontMedium != null && style.FontMedium.Size > 0f ? style.FontMedium.Size : 13f;
            float smallSize = style.FontSmall != null && style.FontSmall.Size > 0f ? style.FontSmall.Size : 10f;

            style.FontTitle = heading.CreateFont(titleSize);
            style.FontLarge = heading.CreateFont(largeSize);
            style.FontMedium = body.CreateFont(mediumSize);
            style.FontSmall = body.CreateFont(smallSize);

            _globalGuiFontsApplied = true;
            Debug.Log("[InkWashTheme] 全局 GUI 默认字体已切换为中文资产，避免打包版 Roboto 方块字");
        }

        /// <summary>首次取字体时惰性初始化，避免调用顺序导致字体为空。</summary>
        private static void EnsureFontsLoaded()
        {
            if (_fontsInitialized || _fontsLoading)
                return;

            if (_fontRetryAt > 0f && Time.UnscaledGameTime < _fontRetryAt)
                return;

            InitializeFonts();
        }

        /// <summary>
        /// 加载单个字体资产：GUID 优先，路径变体其次；全部失败返回 null 并记日志（不抛异常）。
        /// </summary>
        /// <param name="path">资产路径（编辑器/未加密包下可用）</param>
        /// <param name="id">资产 GUID（打包后最可靠的寻址方式）</param>
        /// <param name="roleName">角色名（用于日志标识）</param>
        private static FontAsset LoadFontAsset(string path, System.Guid id, string roleName)
        {
            var byId = TryLoadFont(id, roleName, "GUID");
            if (byId != null)
                return byId;

            foreach (var candidate in EnumeratePathVariants(path))
            {
                var byPath = TryLoadFont(candidate, roleName, "路径");
                if (byPath != null)
                    return byPath;
            }

            Debug.LogError($"[InkWashTheme] 字体加载失败: {roleName}（GUID={id:N} / 路径={path}），将使用降级字体");
            return null;
        }

        /// <summary>按 GUID 加载字体（打包构建推荐路径）。</summary>
        private static FontAsset TryLoadFont(System.Guid id, string roleName, string via)
        {
            if (id == System.Guid.Empty)
                return null;

            try
            {
                var font = Content.Load<FontAsset>(id, 15000.0);
                if (IsFontReady(font))
                {
                    Debug.Log($"[InkWashTheme] 字体加载成功（{via}）: {roleName} ← {id:N}");
                    return font;
                }

                Debug.LogWarning($"[InkWashTheme] 字体按 {via} 未就绪: {roleName}（{id:N}）");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[InkWashTheme] 字体按 {via} 加载异常: {roleName}（{id:N}）— {ex.Message}");
            }

            return null;
        }

        /// <summary>按路径加载字体（GUID 失效时的回退）。</summary>
        private static FontAsset TryLoadFont(string path, string roleName, string via)
        {
            try
            {
                var font = Content.Load<FontAsset>(path, 15000.0);
                if (IsFontReady(font))
                {
                    Debug.Log($"[InkWashTheme] 字体加载成功（{via}）: {roleName} ← {path}");
                    return font;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[InkWashTheme] 字体按 {via} 加载异常: {roleName}（{path}）— {ex.Message}");
            }

            return null;
        }

        /// <summary>
        /// 路径变体：原路径、去扩展名、去 <c>Content/</c> 前缀 —— cooked 包里的路径形态
        /// 与编辑器不完全一致，多试几种写法比赌一种稳。
        /// </summary>
        private static string[] EnumeratePathVariants(string path)
        {
            if (string.IsNullOrEmpty(path))
                return Array.Empty<string>();

            string noExt = StripExtension(path);
            string stripped = path.StartsWith("Content/", StringComparison.OrdinalIgnoreCase)
                ? path.Substring("Content/".Length)
                : path;
            string strippedNoExt = StripExtension(stripped);

            var variants = new List<string>(4) { path };
            if (noExt != path) variants.Add(noExt);
            if (stripped != path)
            {
                variants.Add(stripped);
                if (strippedNoExt != stripped) variants.Add(strippedNoExt);
            }

            return variants.ToArray();
        }

        private static string StripExtension(string path)
        {
            int dot = path.LastIndexOf('.');
            int slash = path.LastIndexOf('/');
            return dot > slash && dot > 0 ? path.Substring(0, dot) : path;
        }

        /// <summary>启动时打一行字体清单：出问题时一眼能看出哪个角色没加载到、走的哪条寻址。</summary>
        private static void LogFontDiagnostics()
        {
            Debug.Log("[InkWashTheme] 字体就绪: "
                + $"Display={Describe(FontDisplay)}, Heading={Describe(FontHeading)}, "
                + $"Body={Describe(FontBody)}, Number={Describe(FontNumber)}, "
                + $"NumberLatin={Describe(FontNumberLatin)}, Prose={Describe(FontProse)}");
        }

        private static string Describe(FontAsset font)
        {
            if (!IsFontReady(font))
                return "null";

            try
            {
                return string.IsNullOrEmpty(font.FamilyName) ? "ok" : font.FamilyName;
            }
            catch
            {
                return "ok";
            }
        }

        /// <summary>
        /// 根据字体角色获取字体资产，永不抛异常，且首次调用会自动完成初始化。
        /// 降级策略：
        /// 1) 优先返回对应角色的字体资产（若已加载）；
        /// 2) 若缺失，依次尝试其他已加载的水墨字体（正文→标题→展示→宋体→数字）；
        /// 3) 最终降级到内置中文兜底字体（Source_Han_Serif）；
        /// 4) 若兜底也不可用，返回 null，调用方将其用于 <see cref="FontReference"/> 时
        ///    引擎会自动渲染为内置字体。
        /// </summary>
        /// <param name="role">字体角色</param>
        /// <returns>已就绪的字体资产，或 null（由引擎默认字体兜底）</returns>
        public static FontAsset GetFont(FontRole role)
        {
            EnsureFontsLoaded();

            // 1. 优先返回对应角色字体
            FontAsset result = role switch
            {
                FontRole.Display => FontDisplay,
                FontRole.Heading => FontHeading,
                FontRole.Body => FontBody,
                FontRole.Number => FontNumber,
                FontRole.Prose => FontProse,
                _ => FontBody
            };
            if (IsFontReady(result))
                return result;

            // 2. 跨角色降级：依次尝试其他已加载的水墨字体
            if (IsFontReady(FontBody)) return FontBody;
            if (IsFontReady(FontHeading)) return FontHeading;
            if (IsFontReady(FontDisplay)) return FontDisplay;
            if (IsFontReady(FontProse)) return FontProse;
            if (IsFontReady(FontNumber)) return FontNumber;

            // 3. 最终降级：内置中文兜底字体
            return GetEngineDefaultFont();
        }

        /// <summary>
        /// 按「文本实际字形」挑字体：角色字体缺字时自动换成能覆盖整段文本的水墨字体。
        ///
        /// 注意：这里绝不返回只有拉丁字形的 Inter-Bold。UI 里大量标签是「创建时用空串/数字
        /// 定字体，之后运行期再写入中文」（例如锻造卡片的「攻1 防2 亲3 生4」），
        /// 一旦标签持有 Latin-only 字体，打包后中文必然变方块，而且不会有任何日志报错。
        /// Number 角色统一使用含中文的 NotoSansSC，数字观感略变但字形零缺失。
        ///
        /// 用法：<c>InkRenderHelper.GetFontRef(role, size, text)</c> 或直接调用本方法。
        /// </summary>
        /// <param name="role">期望的字体角色（决定默认观感）</param>
        /// <param name="text">即将绘制的文本</param>
        /// <returns>能覆盖 <paramref name="text"/> 的字体；都覆盖不了时返回期望角色的字体</returns>
        public static FontAsset GetFontForText(FontRole role, string text)
        {
            var preferred = GetFont(role);

            // 纯拉丁/数字/标点直接沿用角色字体（Number 角色现已是 CJK 字体）。
            if (string.IsNullOrEmpty(text) || !ContainsCjk(text))
                return preferred;

            if (CoversAll(preferred, text))
                return preferred;

            string key = ((int)role).ToString() + "|" + text;
            if (_textFontCache.TryGetValue(key, out var cached))
                return cached;

            FontAsset resolved = null;
            foreach (var candidate in EnumerateTextFallbacks())
            {
                if (CoversAll(candidate, text))
                {
                    resolved = candidate;
                    break;
                }
            }

            resolved ??= preferred;
            if (_textFontCache.Count > 512)
                _textFontCache.Clear();
            _textFontCache[key] = resolved;
            return resolved;
        }

        /// <summary>文本里是否含中日韩文字/全角符号（决定要不要做"缺字换字体"判断）。</summary>
        private static bool ContainsCjk(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if ((c >= 0x2E80 && c <= 0x9FFF)     // CJK 部首扩展 ~ 统一汉字
                    || (c >= 0x3000 && c <= 0x303F)  // 中文标点
                    || (c >= 0xF900 && c <= 0xFAFF)  // 兼容汉字
                    || (c >= 0xFE30 && c <= 0xFE4F)  // 竖排标点
                    || (c >= 0xFF00 && c <= 0xFFEF)) // 全角字符
                    return true;
            }

            return false;
        }

        /// <summary>按观感优先级排列的"能画中文"的候选字体。</summary>
        private static IEnumerable<FontAsset> EnumerateTextFallbacks()
        {
            if (IsFontReady(FontBody)) yield return FontBody;
            if (IsFontReady(FontHeading)) yield return FontHeading;
            if (IsFontReady(FontDisplay)) yield return FontDisplay;
            if (IsFontReady(FontProse)) yield return FontProse;

            var fallback = GetEngineDefaultFont();
            if (IsFontReady(fallback)) yield return fallback;
        }

        /// <summary>字体是否包含 <paramref name="text"/> 里每个字符的字形（空白/控制符跳过）。</summary>
        private static bool CoversAll(FontAsset font, string text)
        {
            if (!IsFontReady(font))
                return false;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c) || char.IsControl(c))
                    continue;

                // 代理对（emoji 等）无法用单个 char 判定，交给替换字体处理
                if (char.IsSurrogate(c))
                    return false;

                try
                {
                    if (!font.ContainsChar(c))
                        return false;
                }
                catch
                {
                    return false;
                }
            }

            return true;
        }

        #endregion

        #region 品质辅助方法

        /// <summary>
        /// 水墨主题品质等级枚举：<b>序数 = 物品 <c>base_quality</c>（0..8）</b>。
        /// <para>
        /// 成员名描述的是<b>基座颜色</b>（白/绿/蓝/黄/紫/绯红/京红/橙/金），
        /// 玩家看到的<b>品质名</b>（凡品/良品/上品/精品/极品/灵品/玄品/仙品/神品）由
        /// <c>ItemQualityChain.Display</c> 给出——两列同一张表，不要在这里另存一份名字。
        /// </para>
        /// <para>改档位顺序 = 改游戏里所有物品的强弱，必须同时改 <c>ItemQualityChain</c> 与迁移脚本。</para>
        /// </summary>
        public enum InkQuality
        {
            /// <summary>0 · 白（凡品）</summary>
            Common = 0,

            /// <summary>1 · 绿（良品）</summary>
            Uncommon = 1,

            /// <summary>2 · 蓝（上品）</summary>
            Rare = 2,

            /// <summary>3 · 黄（精品）</summary>
            Superior = 3,

            /// <summary>4 · 紫（极品）</summary>
            Epic = 4,

            /// <summary>5 · 绯红（灵品）</summary>
            Crimson = 5,

            /// <summary>6 · 京红（玄品）</summary>
            Scarlet = 6,

            /// <summary>7 · 橙（仙品）</summary>
            Legendary = 7,

            /// <summary>8 · 金（神品，顶档）</summary>
            Artifact = 8
        }

        /// <summary>
        /// 根据品质等级返回对应品质色。
        /// </summary>
        /// <param name="quality">品质等级</param>
        /// <returns>品质色</returns>
        public static Color QualityColor(InkQuality quality)
        {
            return quality switch
            {
                InkQuality.Common => QualityCommon,
                InkQuality.Uncommon => QualityUncommon,
                InkQuality.Rare => QualityRare,
                InkQuality.Superior => QualitySuperior,
                InkQuality.Epic => QualityEpic,
                InkQuality.Crimson => QualityCrimson,
                InkQuality.Scarlet => QualityScarlet,
                InkQuality.Legendary => QualityLegendary,
                InkQuality.Artifact => QualityArtifact,
                _ => QualityCommon
            };
        }

        /// <summary>
        /// 根据品质等级返回带 0.35 alpha 的发光色，用于品质外发光效果。
        /// </summary>
        /// <param name="quality">品质等级</param>
        /// <returns>带透明度的品质发光色</returns>
        public static Color QualityGlowColor(InkQuality quality)
        {
            var baseColor = QualityColor(quality);
            return new Color(baseColor.R, baseColor.G, baseColor.B, 0.35f);
        }

        /// <summary>
        /// 根据品质等级返回略加亮的品质文字色，保证可读性。
        /// </summary>
        /// <param name="quality">品质等级</param>
        /// <returns>略加亮的品质文字色</returns>
        public static Color QualityTextColor(InkQuality quality)
        {
            var c = QualityColor(quality);
            return new Color(c.R * 0.92f + 0.08f, c.G * 0.92f + 0.08f, c.B * 0.92f + 0.08f, 1f);
        }

        #endregion

        #region 描边辅助方法

        /// <summary>
        /// 为按钮设置金线飞白描边效果。
        /// 通过 <see cref="Button.BorderColor"/> 与 <see cref="Button.BorderThickness"/> 属性实现，
        /// 描边色取 <see cref="BorderGoldStrong"/>（强金线），模拟水墨毛笔飞白描边。
        /// </summary>
        /// <param name="button">目标按钮，为 null 时直接返回</param>
        /// <param name="thickness">描边厚度（像素），小于等于 0 时取默认 1px</param>
        public static void SetBrushBorder(Button button, float thickness)
        {
            if (button == null)
                return;

            button.BorderColor = BorderGoldStrong;
            button.BorderThickness = thickness > 0f ? thickness : 1f;
        }

        #endregion


        #region 掉落包裹（Loot Bag）

        /// <summary>掉落包裹面板底色 rgba(18,18,18,0.92)</summary>
        public static readonly Color LootBagPanelBg = new Color(18f / 255f, 18f / 255f, 18f / 255f, 0.92f);

        /// <summary>掉落包裹面板暗金描边 rgba(212,175,55,0.25)</summary>
        public static readonly Color LootBagPanelBorder = new Color(212f / 255f, 175f / 255f, 55f / 255f, 0.25f);

        /// <summary>掉落包裹标题金 #E6C27A</summary>
        public static readonly Color LootBagTitle = new Color(230f / 255f, 194f / 255f, 122f / 255f, 1f);

        /// <summary>物品卡常态填充 rgba(255,255,255,0.02)</summary>
        public static readonly Color LootBagRowBg = new Color(1f, 1f, 1f, 0.02f);

        /// <summary>物品卡悬停填充 rgba(255,255,255,0.06)</summary>
        public static readonly Color LootBagRowHoverBg = new Color(1f, 1f, 1f, 0.06f);

        /// <summary>物品卡描边 rgba(255,255,255,0.05)（保留未用）</summary>
        public static readonly Color LootBagRowBorder = new Color(1f, 1f, 1f, 0.05f);

        /// <summary>已拾取行的整体不透明度</summary>
        public const float LootBagPickedOpacity = 0.4f;

        /// <summary>包裹按钮常态填充（透明）</summary>
        public static readonly Color LootBagButtonBg = new Color(212f / 255f, 175f / 255f, 55f / 255f, 0f);

        /// <summary>包裹按钮悬停填充 rgba(212,175,55,0.08)</summary>
        public static readonly Color LootBagButtonHoverBg = new Color(212f / 255f, 175f / 255f, 55f / 255f, 0.08f);

        /// <summary>包裹按钮描边暗金 rgba(212,175,55,0.30)</summary>
        public static readonly Color LootBagButtonBorder = new Color(212f / 255f, 175f / 255f, 55f / 255f, 0.30f);

        /// <summary>面板柔和下投影 rgba(0,0,0,0.60)</summary>
        public static readonly Color LootBagShadow = new Color(0f, 0f, 0f, 0.60f);

        /// <summary>面板内圈暗金细线 rgba(212,175,55,0.10)（保留不再引用）</summary>
        public static readonly Color LootBagInnerBorder = new Color(212f / 255f, 175f / 255f, 55f / 255f, 0.10f);

        /// <summary>包裹按钮渐变底部填充（保留不再引用）</summary>
        public static readonly Color LootBagButtonBgBottom = new Color(212f / 255f, 175f / 255f, 55f / 255f, 0.10f);

        /// <summary>包裹按钮渐变底部悬停填充（保留不再引用）</summary>
        public static readonly Color LootBagButtonHoverBgBottom = new Color(212f / 255f, 175f / 255f, 55f / 255f, 0.18f);

        /// <summary>面板渐变顶部色（保留不再引用）</summary>
        public static readonly Color LootBagPanelBgTop = new Color(28f / 255f, 28f / 255f, 32f / 255f, 0.95f);

        /// <summary>面板渐变底部色（保留不再引用）</summary>
        public static readonly Color LootBagPanelBgBottom = new Color(15f / 255f, 15f / 255f, 18f / 255f, 0.95f);

        /// <summary>面板内圈白光细线 rgba(255,255,255,0.05)（保留不再引用）</summary>
        public static readonly Color LootBagInsetHighlight = new Color(1f, 1f, 1f, 0.05f);

        /// <summary>倒计时标签灰 #888888</summary>
        public static readonly Color LootBagTimerText = new Color(136f / 255f, 136f / 255f, 136f / 255f, 1f);

        /// <summary>倒计时数值金 #E6C27A</summary>
        public static readonly Color LootBagTime = new Color(230f / 255f, 194f / 255f, 122f / 255f, 1f);

        /// <summary>物品卡悬停描边 rgba(255,255,255,0.10)（保留未用）</summary>
        public static readonly Color LootBagRowHoverBorder = new Color(1f, 1f, 1f, 0.10f);

        /// <summary>物品数量文字 #888888</summary>
        public static readonly Color LootBagCountText = new Color(136f / 255f, 136f / 255f, 136f / 255f, 1f);

        /// <summary>包裹按钮悬停描边 rgba(212,175,55,0.80)</summary>
        public static readonly Color LootBagButtonHoverBorder = new Color(212f / 255f, 175f / 255f, 55f / 255f, 0.80f);

        /// <summary>物品名称绿色品质 #88D4B3（保留未用）</summary>
        public static readonly Color LootBagQualityGreen = new Color(136f / 255f, 212f / 255f, 179f / 255f, 1f);

        /// <summary>物品名称上品蓝 #88B3D4</summary>
        public static readonly Color LootBagQualityBlue = new Color(136f / 255f, 179f / 255f, 212f / 255f, 1f);

        /// <summary>绿色品质名称外发光（保留未用）</summary>
        public static readonly Color LootBagGlowGreen = new Color(136f / 255f, 212f / 255f, 179f / 255f, 0.15f);

        /// <summary>蓝色品质名称外发光（保留未用）</summary>
        public static readonly Color LootBagGlowBlue = new Color(136f / 255f, 179f / 255f, 212f / 255f, 0.15f);

        /// <summary>标题文字投影 rgba(0,0,0,0.50)</summary>
        public static readonly Color LootBagTitleShadow = new Color(0f, 0f, 0f, 0.50f);

        /// <summary>关闭按钮悬停圆盘 rgba(255,255,255,0.10)</summary>
        public static readonly Color LootBagCloseHoverBg = new Color(1f, 1f, 1f, 0.10f);

        /// <summary>关闭按钮图标灰 #777777</summary>
        public static readonly Color LootBagCloseIcon = new Color(119f / 255f, 119f / 255f, 119f / 255f, 1f);

        /// <summary>关闭按钮悬停图标白 #FFFFFF</summary>
        public static readonly Color LootBagCloseHoverIcon = new Color(1f, 1f, 1f, 1f);

        /// <summary>面板圆角 10px</summary>
        public const float LootBagRadiusPanel = 10f;

        /// <summary>卡片圆角 6px</summary>
        public const float LootBagRadiusCard = 6f;

        /// <summary>物品卡极淡整圈描边（保留未用）</summary>
        public static readonly Color LootBagRowBorderFaint = new Color(1f, 1f, 1f, 0.03f);

        /// <summary>物品卡四角金角常态（保留未用）</summary>
        public static readonly Color LootBagRowCorner = new Color(200f / 255f, 168f / 255f, 88f / 255f, 0.55f);

        /// <summary>物品卡四角金角悬停（保留未用）</summary>
        public static readonly Color LootBagRowCornerHover = new Color(232f / 255f, 208f / 255f, 153f / 255f, 0.90f);

        /// <summary>顶部金线中心色 rgba(230,194,122,0.60)</summary>
        public static readonly Color LootBagPanelTopSheen = new Color(230f / 255f, 194f / 255f, 122f / 255f, 0.60f);

        /// <summary>面板内发光金 rgba(212,175,55,0.05)</summary>
        public static readonly Color LootBagInsetGoldGlow = new Color(212f / 255f, 175f / 255f, 55f / 255f, 0.05f);

        /// <summary>副标题金 rgba(230,194,122,0.70)</summary>
        public static readonly Color LootBagSubtitleText = new Color(230f / 255f, 194f / 255f, 122f / 255f, 0.70f);

        /// <summary>物品描述灰 #888888</summary>
        public static readonly Color LootBagDescText = new Color(136f / 255f, 136f / 255f, 136f / 255f, 1f);

        /// <summary>已拾取图标灰 #666666</summary>
        public static readonly Color LootBagIconMuted = new Color(102f / 255f, 102f / 255f, 102f / 255f, 1f);

        /// <summary>神话品质金 #F2D06B</summary>
        public static readonly Color LootBagQualityMyth = new Color(242f / 255f, 208f / 255f, 107f / 255f, 1f);

        /// <summary>神话品质背景 rgba(242,208,107,0.12)</summary>
        public static readonly Color LootBagQualityMythBg = new Color(242f / 255f, 208f / 255f, 107f / 255f, 0.12f);

        /// <summary>灵品品质橙 #E6A15C</summary>
        public static readonly Color LootBagQualitySpirit = new Color(230f / 255f, 161f / 255f, 92f / 255f, 1f);

        /// <summary>灵品品质背景 rgba(230,161,92,0.12)</summary>
        public static readonly Color LootBagQualitySpiritBg = new Color(230f / 255f, 161f / 255f, 92f / 255f, 0.12f);

        /// <summary>上品品质背景 rgba(136,179,212,0.12)</summary>
        public static readonly Color LootBagQualitySuperiorBg = new Color(136f / 255f, 179f / 255f, 212f / 255f, 0.12f);

        /// <summary>凡品品质 #CCCCCC</summary>
        public static readonly Color LootBagQualityCommon = new Color(204f / 255f, 204f / 255f, 204f / 255f, 1f);

        /// <summary>凡品品质背景 rgba(204,204,204,0.05)</summary>
        public static readonly Color LootBagQualityCommonBg = new Color(204f / 255f, 204f / 255f, 204f / 255f, 0.05f);

        /// <summary>按钮悬停柔和金色外发光 rgba(212,175,55,0.15)</summary>
        public static readonly Color LootBagButtonGlow = new Color(212f / 255f, 175f / 255f, 55f / 255f, 0.15f);

        /// <summary>通用悬停白 rgba(255,255,255,0.10)</summary>
        public static readonly Color LootBagHoverWhite = new Color(1f, 1f, 1f, 0.10f);

        #endregion
    }
}
