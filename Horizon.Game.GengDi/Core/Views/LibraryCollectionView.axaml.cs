using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Horizon.Game.GengDi.Core.ViewModels;

namespace Horizon.Game.GengDi.Core.Views
{
    public partial class LibraryCollectionView : UserControl
    {
        private const double HorizontalPadding = 48d;

        public LibraryCollectionView()
        {
            InitializeComponent();
            DataContext = new LibraryCollectionViewModel();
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

        private void UpdateBooksWidth()
        {
            var books = this.FindControl<ItemsControl>("CollectionBooks");
            if (books is null) return;
            books.MaxWidth = Math.Max(0, Bounds.Width - HorizontalPadding);
        }
    }
}
