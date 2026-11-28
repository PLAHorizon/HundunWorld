using System;
using Avalonia.Controls;
using Horizon.Game.GengDi.Core.Views;

namespace Horizon.Game.GengDi.Core.Services
{
    public class NavigationService
    {
        private static NavigationService _instance;

        public NavigationService() { }

        public static NavigationService Instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = new NavigationService();
                }
                return _instance;
            }
        }

        public void NavigateTo<TView>(Window window) where TView : UserControl
        {
            var view = Activator.CreateInstance<TView>();
            window.Content = view;
        }

        public void NavigateTo<TView, TViewModel>(Window window, TViewModel viewModel) where TView : UserControl
        {
            var view = Activator.CreateInstance<TView>();
            view.DataContext = viewModel;
            window.Content = view;
        }

        public void NavigateToLogin()
        {
            var loginView = new LoginView();
            App.MainWindow.Content = loginView;
            App.MainWindow.Title = "登录";
        }

        public void NavigateToRegister()
        {
            var registerView = new RegisterView();
            App.MainWindow.Content = registerView;
            App.MainWindow.Title = "注册";
        }

        public void NavigateToMain()
        {
            App.MainWindow.Content = App.CreateMainShell();
            App.MainWindow.Title = "Horizon Game GengDi";
        }

        public void NavigateToProfile()
        {
            if (!TryNavigateInShell("Profile"))
            {
                App.MainWindow.Content = App.CreateMainShell("Profile");
            }
            App.MainWindow.Title = "个人设置";
        }

        public void NavigateToSecurity()
        {
            if (!TryNavigateInShell("Security"))
            {
                App.MainWindow.Content = App.CreateMainShell("Security");
            }
            App.MainWindow.Title = "安全设置";
        }

        /// <summary>打开藏书阁总览。</summary>
        public bool NavigateToLibrary()
        {
            return TryNavigateInShell("Library");
        }

        /// <summary>打开新闻列表。</summary>
        public bool NavigateToNews()
        {
            return TryNavigateInShell("News");
        }

        /// <summary>打开指定篇目的全文阅读页。</summary>
        public bool NavigateToNewsArticle(string newsId)
        {
            NewsNavigationState.SelectedNewsId = newsId ?? string.Empty;
            return TryNavigateInShell("NewsArticle");
        }

        /// <summary>
        /// 走全局后退栈返回上一页（阅读页「返回新闻」用），
        /// 避免把阅读页再压入历史造成「返回→又进阅读页」的回环。
        /// </summary>
        public bool NavigateBack()
        {
            if (App.MainWindow?.Content is MainView mainView &&
                mainView.DataContext is Core.ViewModels.MainViewModel viewModel &&
                viewModel.CanGoBack)
            {
                viewModel.GoBack();
                return true;
            }

            return false;
        }

        /// <summary>打开指定典籍详情页。</summary>
        public bool NavigateToLibraryBook(string bookId)
        {
            LibraryNavigationState.SelectedBookId = bookId ?? string.Empty;
            LibraryNavigationState.SelectedChapterId = string.Empty;
            return TryNavigateInShell("LibraryBookDetail");
        }

        /// <summary>重新打开当前典籍详情（阅读器返回用）。</summary>
        public bool NavigateToLibraryBookDetail()
        {
            return TryNavigateInShell("LibraryBookDetail");
        }

        /// <summary>打开指定典籍、指定章节的静读页。</summary>
        public bool NavigateToLibraryReader(string bookId, string chapterId)
        {
            LibraryNavigationState.SelectedBookId = bookId ?? string.Empty;
            LibraryNavigationState.SelectedChapterId = chapterId ?? string.Empty;
            return TryNavigateInShell("LibraryReader");
        }

        /// <summary>打开我的藏书。</summary>
        public bool NavigateToLibraryCollection()
        {
            return TryNavigateInShell("LibraryCollection");
        }

        private static bool TryNavigateInShell(string tag)
        {
            if (App.MainWindow?.Content is MainView mainView && mainView.DataContext is Core.ViewModels.MainViewModel viewModel)
            {
                return viewModel.NavigateTo(tag);
            }

            return false;
        }
    }
}
