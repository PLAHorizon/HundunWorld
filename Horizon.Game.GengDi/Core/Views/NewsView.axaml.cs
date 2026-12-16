using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Horizon.Game.GengDi.Core.ViewModels;

namespace Horizon.Game.GengDi.Core.Views
{
    public partial class NewsView : UserControl
    {
        public NewsView()
        {
            InitializeComponent();
            DataContext = new NewsViewModel();
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }

        protected override void OnUnloaded(RoutedEventArgs e)
        {
            base.OnUnloaded(e);
            (DataContext as NewsViewModel)?.StopAutoRefresh();
        }

        /// <summary>搜索框回车即筛选（避免每次输入都查库）。</summary>
        private async void OnSearchKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter && e.Key != Key.Return)
            {
                return;
            }

            e.Handled = true;
            if (DataContext is NewsViewModel viewModel)
            {
                await viewModel.ReloadAsync();
            }
        }

        /// <summary>整卡点击进入全文阅读页。</summary>
        private void OnNewsCardTapped(object sender, TappedEventArgs e)
        {
            if (sender is Control { DataContext: NewsCardItem item } && item.OpenCommand != null)
            {
                if (item.OpenCommand.CanExecute(null))
                {
                    item.OpenCommand.Execute(null);
                }
            }
        }
    }
}
