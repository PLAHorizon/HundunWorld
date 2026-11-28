using System;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Horizon.Game.GengDi.Core.Services;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.ViewModels
{
    /// <summary>
    /// 正文块视图项：把 <see cref="NewsBlock"/>（文字 / 图片 / 视频）包装成可直接绑定的对象，
    /// 并负责异步解码配图与视频封面。
    /// </summary>
    public sealed class NewsBlockItem : ViewModelBase
    {
        private Bitmap _image;
        private Bitmap _poster;
        private bool _isLoading;
        private bool _loadFailed;
        private readonly bool _hasMissingVideo;

        public NewsBlockItem(NewsBlock block)
        {
            Block = block ?? throw new ArgumentNullException(nameof(block));

            if (Block.IsVideo && Block.Media != null)
            {
                _hasMissingVideo = NewsMediaLoader.Instance.ResolveVideoLocation(Block.Media.Source) == null;
            }
        }

        public NewsBlock Block { get; }

        public NewsMediaItem Media => Block.Media;

        public bool IsText => Block.IsText;

        public bool IsImage => Block.IsImage;

        public bool IsVideo => Block.IsVideo;

        public string Text => Block.Text ?? string.Empty;

        public string Caption => Media?.Caption ?? string.Empty;

        public string Credit => Media?.Credit ?? string.Empty;

        public string CaptionLine => Media?.CaptionLine ?? string.Empty;

        public bool HasCaptionLine => !string.IsNullOrWhiteSpace(CaptionLine);

        public string Duration => Media?.Duration ?? string.Empty;

        /// <summary>静态配图。</summary>
        public Bitmap Image
        {
            get => _image;
            private set
            {
                if (SetProperty(ref _image, value))
                {
                    OnPropertyChanged(nameof(HasImage));
                    OnPropertyChanged(nameof(ShowPlaceholder));
                }
            }
        }

        /// <summary>视频封面帧。</summary>
        public Bitmap Poster
        {
            get => _poster;
            private set => SetProperty(ref _poster, value);
        }

        public bool HasImage => Image != null;

        /// <summary>媒体加载中/失败时显示占位块。</summary>
        public bool ShowPlaceholder => !IsText && Image == null && Poster == null && !IsVideo;

        /// <summary>占位文案：加载中 / 资源缺失。</summary>
        public string PlaceholderText => LoadFailed ? "配图不可用（资源缺失）" : "配图加载中…";

        public bool IsLoading
        {
            get => _isLoading;
            private set => SetProperty(ref _isLoading, value);
        }

        public bool LoadFailed
        {
            get => _loadFailed;
            private set
            {
                if (SetProperty(ref _loadFailed, value))
                {
                    OnPropertyChanged(nameof(ShowPlaceholder));
                    OnPropertyChanged(nameof(PlaceholderText));
                }
            }
        }

        /// <summary>视频文件缺失（未随包提供）时为 true，用于在播放器上给出明确提示。</summary>
        public bool HasMissingVideo => _hasMissingVideo;

        /// <summary>解码本块需要的位图（图片本身 / 视频封面）。幂等，可重复调用。</summary>
        public async Task LoadMediaAsync()
        {
            if (IsText || Media == null)
            {
                return;
            }

            if (_image != null || _poster != null || IsLoading)
            {
                return;
            }

            IsLoading = true;
            try
            {
                if (IsImage)
                {
                    Image = await NewsMediaLoader.Instance.LoadImageAsync(Media.Source, 1000);
                    LoadFailed = Image == null;
                }
                else if (IsVideo)
                {
                    var posterSource = string.IsNullOrWhiteSpace(Media.Poster) ? null : Media.Poster;
                    if (posterSource != null)
                    {
                        Poster = await NewsMediaLoader.Instance.LoadImageAsync(posterSource, 720);
                    }
                }
            }
            catch (Exception ex)
            {
                DiagLog.Log($"[NewsBlock] 媒体加载失败：{ex.Message}");
                LoadFailed = true;
            }
            finally
            {
                IsLoading = false;
            }
        }
    }
}
