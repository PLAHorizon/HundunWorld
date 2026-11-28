namespace Horizon.Game.GengDi.Core.Services
{
    /// <summary>
    /// 典籍页面间的轻量参数传递。
    /// MainViewModel 的导航工厂不接收参数，沿用工程内 FlowerSpeciesDetail 的
    /// 「静态选择态 + 工厂读取」模式，避免改动全局导航签名。
    /// </summary>
    public static class LibraryNavigationState
    {
        public static string SelectedBookId { get; set; } = string.Empty;

        public static string SelectedChapterId { get; set; } = string.Empty;
    }
}
