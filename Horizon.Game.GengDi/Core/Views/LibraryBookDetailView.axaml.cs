using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Horizon.Game.GengDi.Core.Services;
using Horizon.Game.GengDi.Core.ViewModels;

namespace Horizon.Game.GengDi.Core.Views
{
    public partial class LibraryBookDetailView : UserControl
    {
        public LibraryBookDetailView()
        {
            InitializeComponent();
            DataContext = new LibraryBookDetailViewModel(LibraryNavigationState.SelectedBookId);
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }
    }
}
