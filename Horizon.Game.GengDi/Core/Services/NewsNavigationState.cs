namespace Horizon.Game.GengDi.Core.Services
{
    /// <summary>
    /// 新闻列表 ↔ 全文阅读页的轻量参数传递。
    /// 沿用工程内 LibraryNavigationState 的「静态选择态 + 工厂读取」模式，
    /// 不改动 MainViewModel 的导航工厂签名。
    /// </summary>
    public static class NewsNavigationState
    {
        /// <summary>待打开的篇目 Id（对应 news.json 中的 article.id）。</summary>
        public static string SelectedNewsId { get; set; } = string.Empty;

        /// <summary>返回列表时要恢复的来源筛选（来源代码或 ALL）。</summary>
        public static string SourceFilter { get; set; } = "ALL";

        /// <summary>返回列表时要恢复的栏目筛选。</summary>
        public static string CategoryFilter { get; set; } = "全部栏目";

        public static void Reset()
        {
            SelectedNewsId = string.Empty;
            SourceFilter = "ALL";
            CategoryFilter = "全部栏目";
        }
    }
}
