using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Horizon.Game.GengDi.Core.Services;
using Horizon.Game.GengDi.Core.ViewModels;

namespace Horizon.Game.GengDi.Core.Views
{
    /// <summary>
    /// 新闻全文阅读页。正文与元数据全部来自离线转载库，按段落完整渲染（不截断）。
    /// </summary>
    public partial class NewsArticleView : UserControl
    {
        private readonly NewsArticleViewModel _viewModel;

        public NewsArticleView()
        {
            InitializeComponent();
            _viewModel = new NewsArticleViewModel(NewsNavigationState.SelectedNewsId);
            DataContext = _viewModel;
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }

        /// <summary>
        /// 页面被移出可视树（返回列表、切换篇章、导航离开）时结算一次阅读行为，
        /// 供「资讯」个性化推荐统计。FlushReadingAsync 内部保证只结算一次。
        /// </summary>
        protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            _ = _viewModel.FlushReadingAsync();
        }
    }
}
