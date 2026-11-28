using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using Horizon.Game.GengDi.Core.Services;
using Horizon.Game.GengDi.Models;
#if NEWS_VIDEO
using LibVLCSharp.Avalonia;
using LibVLCSharp.Shared;
#endif

namespace Horizon.Game.GengDi.Core.Controls
{
    /// <summary>
    /// 新闻视频块播放器。
    ///
    /// 桌面端使用 LibVLCSharp.Avalonia 的官方 <c>VideoView</c>（原生子窗口直接渲染，软硬解由 VLC 自行选择）。
    /// 控制条刻意排在画面区下方而不是浮在视频上：原生子窗口始终位于 Avalonia 内容之上，浮层会被遮挡。
    ///
    /// 原生库缺失、解码失败或非桌面平台时，自动降级为「系统播放器打开」，并在控件内提示原因。
    /// </summary>
    public partial class NewsVideoPlayer : UserControl
    {
        public static readonly StyledProperty<NewsMediaItem> MediaProperty =
            AvaloniaProperty.Register<NewsVideoPlayer, NewsMediaItem>(nameof(Media));

        public static readonly StyledProperty<Bitmap> PosterProperty =
            AvaloniaProperty.Register<NewsVideoPlayer, Bitmap>(nameof(Poster));

        private Image _posterImage;
        private ContentControl _videoHost;
        private Button _playOverlay;
        private Border _durationBadge;
        private TextBlock _durationText;
        private Border _controlBar;
        private Button _playPauseButton;
        private Avalonia.Controls.ProgressBar _progress;
        private TextBlock _timeText;
        private Border _messageBar;
        private TextBlock _messageText;
        private bool _isDetached;

        public NewsVideoPlayer()
        {
            InitializeComponent();
            CacheControls();
            UpdateVisualState();
        }

        /// <summary>视频块数据。</summary>
        public NewsMediaItem Media
        {
            get => GetValue(MediaProperty);
            set => SetValue(MediaProperty, value);
        }

        /// <summary>封面帧（由视图模型异步解码后注入）。</summary>
        public Bitmap Poster
        {
            get => GetValue(PosterProperty);
            set => SetValue(PosterProperty, value);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == MediaProperty)
            {
                UpdateVisualState();
            }
            else if (change.Property == PosterProperty)
            {
                if (_posterImage != null)
                {
                    _posterImage.Source = Poster;
                    _posterImage.IsVisible = Poster != null;
                }
            }
        }

        private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

        private void CacheControls()
        {
            _posterImage = this.FindControl<Image>("PosterImage");
            _videoHost = this.FindControl<ContentControl>("VideoHost");
            _playOverlay = this.FindControl<Button>("PlayOverlay");
            _durationBadge = this.FindControl<Border>("DurationBadge");
            _durationText = this.FindControl<TextBlock>("DurationText");
            _controlBar = this.FindControl<Border>("ControlBar");
            _playPauseButton = this.FindControl<Button>("PlayPauseButton");
            _progress = this.FindControl<Avalonia.Controls.ProgressBar>("Progress");
            _timeText = this.FindControl<TextBlock>("TimeText");
            _messageBar = this.FindControl<Border>("MessageBar");
            _messageText = this.FindControl<TextBlock>("MessageText");
        }

        private void UpdateVisualState()
        {
            var media = Media;
            if (_durationText != null)
            {
                _durationText.Text = string.IsNullOrWhiteSpace(media?.Duration) ? "视频" : media.Duration;
            }

            if (_durationBadge != null)
            {
                _durationBadge.IsVisible = media != null && media.IsVideo;
            }
        }

        // ===== 交互 =====

        private void OnPlayClicked(object sender, RoutedEventArgs e)
        {
            var media = Media;
            if (media == null || string.IsNullOrWhiteSpace(media.Source))
            {
                ShowMessage("该视频块缺少文件地址。");
                return;
            }

            var location = NewsMediaLoader.Instance.ResolveVideoLocation(media.Source);
            if (string.IsNullOrWhiteSpace(location))
            {
                ShowMessage($"视频文件未随包提供：{media.Source}");
                return;
            }

            HideMessage();
            StartPlayback(location);
        }

        private void OnPlayPauseClicked(object sender, RoutedEventArgs e)
        {
#if NEWS_VIDEO
            if (_mediaPlayer == null)
            {
                return;
            }

            if (_mediaPlayer.IsPlaying)
            {
                _mediaPlayer.SetPause(true);
                SetPlayingUi(false, keepVideoSurface: true);
            }
            else
            {
                _mediaPlayer.SetPause(false);
                SetPlayingUi(true, keepVideoSurface: true);
            }
#endif
        }

        private void OnCloseClicked(object sender, RoutedEventArgs e)
        {
            StopPlayback();
            SetPlayingUi(false);
        }

        // ===== 播放 =====

        private void StartPlayback(string location)
        {
#if NEWS_VIDEO
            try
            {
                // 先切到播放态让 VideoView 挂到可视树（VideoView 是 NativeControlHost，
                // 未附着时不会创建原生窗口，此时起播会只有声音没有画面）
                SetPlayingUi(true);
                EnsurePlayer();
                using var media = new LibVLCSharp.Shared.Media(_libVlc, location, FromType.FromLocation);
                _mediaPlayer.Play(media);
            }
            catch (Exception ex)
            {
                DiagLog.Log($"[NewsVideo] LibVLC 播放失败：{ex.Message}");
                FallbackToSystemPlayer(location, ex.Message);
            }
#else
            FallbackToSystemPlayer(location, "当前构建未包含内嵌解码器");
#endif
        }

        /// <param name="playing">是否处于播放态。</param>
        /// <param name="keepVideoSurface">暂停时保留视频画面与进度条。</param>
        private void SetPlayingUi(bool playing, bool keepVideoSurface = false)
        {
            var showSurface = playing || keepVideoSurface;

            if (_posterImage != null) _posterImage.IsVisible = !showSurface;
            if (_playOverlay != null) _playOverlay.IsVisible = !showSurface;
            if (_videoHost != null) _videoHost.IsVisible = showSurface;
            if (_controlBar != null) _controlBar.IsVisible = showSurface;
            if (_durationBadge != null) _durationBadge.IsVisible = !showSurface && Media != null;

            if (_playPauseButton?.Content is SymbolIcon icon)
            {
                icon.Symbol = playing ? Symbol.Pause : Symbol.Play;
            }
        }

        private void FallbackToSystemPlayer(string location, string reason)
        {
            ShowMessage($"内嵌播放不可用（{reason}），已尝试调用系统播放器。");
#if DESKTOP
            try
            {
                Process.Start(new ProcessStartInfo(location) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowMessage($"无法启动系统播放器：{ex.Message}");
            }
#endif
        }

        private void ShowMessage(string text)
        {
            if (_messageBar == null || _messageText == null)
            {
                return;
            }

            _messageText.Text = text;
            _messageBar.IsVisible = true;
        }

        private void HideMessage()
        {
            if (_messageBar != null)
            {
                _messageBar.IsVisible = false;
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            _isDetached = true;
            StopPlayback();
        }

#if NEWS_VIDEO
        private static LibVLC _libVlc;
        private static readonly object LibVlcGate = new object();

        private MediaPlayer _mediaPlayer;
        private VideoView _videoView;

        private void EnsurePlayer()
        {
            lock (LibVlcGate)
            {
                if (_libVlc == null)
                {
                    LibVLCSharp.Shared.Core.Initialize();
                    _libVlc = new LibVLC("--no-video-title-show", "--quiet", "--no-osd");
                }
            }

            if (_mediaPlayer != null)
            {
                return;
            }

            _mediaPlayer = new MediaPlayer(_libVlc);
            _mediaPlayer.PositionChanged += OnPositionChanged;
            _mediaPlayer.TimeChanged += OnTimeChanged;
            _mediaPlayer.EndReached += OnEndReached;

            if (_videoHost != null && !_isDetached)
            {
                _videoView = new VideoView
                {
                    MediaPlayer = _mediaPlayer,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch
                };
                _videoHost.Content = _videoView;
            }
        }

        private void OnPositionChanged(object sender, MediaPlayerPositionChangedEventArgs e)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_progress != null)
                {
                    _progress.Value = Math.Clamp(e.Position, 0d, 1d);
                }
            });
        }

        private void OnTimeChanged(object sender, MediaPlayerTimeChangedEventArgs e)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_timeText == null || _mediaPlayer == null)
                {
                    return;
                }

                _timeText.Text = $"{Format(e.Time)} / {Format(_mediaPlayer.Length)}";
            });
        }

        private void OnEndReached(object sender, EventArgs e)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_progress != null)
                {
                    _progress.Value = 1;
                }

                SetPlayingUi(false);
            });
        }

        private static string Format(long milliseconds)
        {
            var span = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
            return $"{(int)span.TotalMinutes:00}:{span.Seconds:00}";
        }

        private void StopPlayback()
        {
            if (_videoHost != null)
            {
                _videoHost.Content = null;
                _videoHost.IsVisible = false;
            }

            if (_videoView != null)
            {
                try
                {
                    _videoView.MediaPlayer = null;
                }
                catch
                {
                    // 忽略解绑异常
                }

                _videoView = null;
            }

            var player = _mediaPlayer;
            _mediaPlayer = null;

            if (player != null)
            {
                // LibVLC 要求在非回调线程上停止
                Task.Run(() =>
                {
                    try
                    {
                        player.Stop();
                    }
                    catch
                    {
                        // 忽略停止异常
                    }
                    finally
                    {
                        player.Dispose();
                    }
                });
            }
        }
#else
        private void StopPlayback()
        {
            if (_videoHost != null)
            {
                _videoHost.Content = null;
                _videoHost.IsVisible = false;
            }
        }
#endif
    }
}
