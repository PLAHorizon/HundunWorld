using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Horizon.Game.GengDi.Core.ViewModels;

namespace Horizon.Game.GengDi.Core.Views
{
    public partial class LibraryView : UserControl
    {
        /// <summary>页面左右留白 48 + 左栏 220 + 列间距 20。</summary>
        private const double SidebarAndPadding = 288d;

        public LibraryView()
        {
            InitializeComponent();
            var viewModel = new LibraryViewModel();
            DataContext = viewModel;
            _ = viewModel.LoadAsync();
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == BoundsProperty) UpdateBooksWidth();
        }

        /// <summary>
        /// 限制卡片区最大宽度，避免 WrapPanel 以内容期望宽度参与 Grid 测量，
        /// 把右侧卡片撑出视口后被裁切。
        /// </summary>
        private void UpdateBooksWidth()
        {
            var books = this.FindControl<ItemsControl>("LibraryBooks");
            if (books is null) return;
            books.MaxWidth = Math.Max(0, Bounds.Width - SidebarAndPadding);
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (DataContext is LibraryViewModel viewModel)
            {
                _ = viewModel.LoadAsync();
            }
        }
    }
}
