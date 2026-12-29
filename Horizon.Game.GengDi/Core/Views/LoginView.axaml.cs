using Avalonia.Controls;
using Avalonia.Interactivity;
using Horizon.Game.GengDi.Core.ViewModels;

namespace Horizon.Game.GengDi.Core.Views
{
    public partial class LoginView : UserControl
    {
        private readonly LoginDashboardViewModel _dashboardViewModel;

        public LoginView()
        {
            InitializeComponent();
            _dashboardViewModel = new LoginDashboardViewModel();
            DataContext = _dashboardViewModel;
            Loaded += LoginView_Loaded;

            // 输入框聚焦态：驱动外层 Border 的边框高亮
            UsernameBox.GotFocus += (_, _) => UsernameField.Classes.Add("is-focused");
            UsernameBox.LostFocus += (_, _) => UsernameField.Classes.Remove("is-focused");
            PasswordBox.GotFocus += (_, _) => PasswordField.Classes.Add("is-focused");
            PasswordBox.LostFocus += (_, _) => PasswordField.Classes.Remove("is-focused");
            TogglePasswordButton.Click += TogglePasswordButton_Click;
        }

        private async void LoginView_Loaded(object sender, RoutedEventArgs e)
        {
            Loaded -= LoginView_Loaded;
            await _dashboardViewModel.LoginVm.InitializeAsync();
            await _dashboardViewModel.LoadDashboardData();
        }

        private void TogglePasswordButton_Click(object? sender, RoutedEventArgs e)
        {
            // PasswordChar 为 '\0' 时表示明文显示
            var reveal = PasswordBox.PasswordChar != '\0';
            PasswordBox.PasswordChar = reveal ? '\0' : '*';
            EyeOpenIcon.IsVisible = reveal;
            EyeOffIcon.IsVisible = !reveal;
        }
    }
}
