using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Horizon.Game.GengDi.Core.Services;
using Horizon.Game.GengDi.Core.ViewModels;

namespace Horizon.Game.GengDi.Core.Views
{
    public partial class LibraryReaderView : UserControl
    {
        private readonly LibraryReaderViewModel _viewModel;
        private ScrollViewer _readingScroll;

        public LibraryReaderView()
        {
            InitializeComponent();
            _viewModel = new LibraryReaderViewModel(
                LibraryNavigationState.SelectedBookId,
                LibraryNavigationState.SelectedChapterId);
            DataContext = _viewModel;
            _viewModel.ChapterChanged += ResetReadingScroll;
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
            _readingScroll = this.FindControl<ScrollViewer>("ReadingScroll");
        }

        private void ResetReadingScroll()
        {
            Dispatcher.UIThread.Post(() =>
            {
                _readingScroll ??= this.FindControl<ScrollViewer>("ReadingScroll");
                if (_readingScroll != null)
                {
                    _readingScroll.Offset = new Vector(0, 0);
                }
            });
        }
    }
}
