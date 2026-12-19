using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Horizon.Game.GengDi.Core.Services;
using Horizon.Game.GengDi.Enums;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.ViewModels
{
    public class MusicDiscoverViewModel : ViewModelBase
    {
        private readonly MusicPlayerService _playerService;
        private readonly MusicLibraryService _libraryService;
        private List<Song> _recommendedSongs;
        private List<Song> _hotSongs;
        private List<Song> _newSongs;
        private List<Song> _risingSongs;
        private List<Playlist> _networkPlaylists;
        private MusicRankingType _selectedRankingType = MusicRankingType.Hot;
        private bool _isLoading;
        private bool _isNetworkAvailable;
        private LocalMusicImportViewModel _localImportViewModel;

        public MusicDiscoverViewModel()
        {
            _playerService = MusicPlayerService.Instance;
            _libraryService = MusicLibraryService.Instance;

            PlaySongCommand = new RelayCommand<Song>(PlaySong);
            PlayAllCommand = new RelayCommand<Song>(song => PlaySong(song));
            SelectRankingTypeCommand = new RelayCommand<MusicRankingType>(SelectRankingType);
            PlayPlaylistCommand = new RelayCommand<Playlist>(PlayPlaylist);
            OpenLocalImportDialogCommand = new RelayCommand(OpenLocalImportDialog);
        }

        public List<Song> RecommendedSongs
        {
            get => _recommendedSongs;
            set => SetProperty(ref _recommendedSongs, value);
        }

        public List<Song> HotSongs
        {
            get => _hotSongs;
            set => SetProperty(ref _hotSongs, value);
        }

        public List<Song> NewSongs
        {
            get => _newSongs;
            set => SetProperty(ref _newSongs, value);
        }

        public List<Song> RisingSongs
        {
            get => _risingSongs;
            set => SetProperty(ref _risingSongs, value);
        }

        public List<Playlist> NetworkPlaylists
        {
            get => _networkPlaylists;
            set { SetProperty(ref _networkPlaylists, value); OnPropertyChanged(nameof(HasNetworkPlaylists)); }
        }

        public MusicRankingType SelectedRankingType
        {
            get => _selectedRankingType;
            set => SetProperty(ref _selectedRankingType, value);
        }

        public bool IsLoading
        {
            get => _isLoading;
            set => SetProperty(ref _isLoading, value);
        }

        public bool IsNetworkAvailable
        {
            get => _isNetworkAvailable;
            set => SetProperty(ref _isNetworkAvailable, value);
        }

        public LocalMusicImportViewModel LocalImportViewModel
        {
            get => _localImportViewModel;
            set => SetProperty(ref _localImportViewModel, value);
        }

        public bool HasNetworkPlaylists => _networkPlaylists?.Count > 0;

        public List<Song> CurrentRankingSongs => _selectedRankingType switch
        {
            MusicRankingType.Hot => HotSongs,
            MusicRankingType.New => NewSongs,
            MusicRankingType.Rising => RisingSongs,
            _ => HotSongs
        };

        public ICommand PlaySongCommand { get; }
        public ICommand PlayAllCommand { get; }
        public ICommand SelectRankingTypeCommand { get; }
        public ICommand PlayPlaylistCommand { get; }
        public ICommand OpenLocalImportDialogCommand { get; }

        public async void Initialize()
        {
            IsLoading = true;
            try
            {
                try
                {
                    var selector = new MusicSourceSelector();
                    var newSongsTask = selector.SearchWithAllSources("热门歌曲", 30);
                    var playlistsTask = NeteaseMusicApiService.Instance.GetTopPlaylistsAsync(12);

                    var newSongs = await newSongsTask;
                    var playlists = await AwaitWithTimeoutAsync(playlistsTask, TimeSpan.FromSeconds(5), new List<Playlist>());

                    if (newSongs.Count > 0)
                    {
                        IsNetworkAvailable = true;
                        RecommendedSongs = newSongs.Take(6).ToList();
                        HotSongs = newSongs.OrderByDescending(s => s.PlayCount).ToList();
                        NewSongs = newSongs;
                        RisingSongs = newSongs.OrderBy(_ => Guid.NewGuid()).ToList();
                    }

                    if (playlists.Count > 0)
                    {
                        IsNetworkAvailable = true;
                        NetworkPlaylists = playlists;
                    }
                    else
                    {
                        // 网易云歌单失效时，用 CC0 稳定曲库歌单兜底
                        var cc0Playlists = await Cc0NetworkMusicSourceProvider.Instance.GetTopPlaylistsAsync(12);
                        if (cc0Playlists.Count > 0)
                        {
                            IsNetworkAvailable = true;
                            NetworkPlaylists = cc0Playlists;
                        }
                    }
                }
                catch
                {
                    IsNetworkAvailable = false;
                }

                if (HotSongs == null || HotSongs.Count == 0)
                {
                    // 网络 API 不可用或没结果时，用 CC0 网络曲库兜底。
                    // 这些曲目走 CDN 直链，只要有网就能流式播放，不依赖任何第三方音乐 API。
                    var cc0 = Cc0NetworkMusicSourceProvider.Instance;
                    var songs = cc0.GetAllSongs(60);

                    // 用户自己的本地曲库也合并进来（如果有）
                    try
                    {
                        var local = await _libraryService.GetAllSongsAsync();
                        if (local != null && local.Count > 0)
                            songs = local.Concat(songs).ToList();
                    }
                    catch { }

                    RecommendedSongs = songs.Take(6).ToList();
                    HotSongs = songs.OrderByDescending(s => s.PlayCount).ToList();
                    NewSongs = songs.OrderByDescending(s => s.AddedDate).ToList();
                    RisingSongs = songs.OrderBy(_ => Guid.NewGuid()).ToList();
                    if (songs.Count > 0) IsNetworkAvailable = true;
                }
                else
                {
                    // 网络 API 有结果时也用 CC0 补足"新歌"榜，避免榜单整列都指向
                    // 可能失效的网易云链接——至少保证有一个榜单整列可播。
                    var cc0New = Cc0NetworkMusicSourceProvider.Instance.GetAllSongs(30);
                    NewSongs = cc0New;
                }

                OnPropertyChanged(nameof(CurrentRankingSongs));
            }
            finally
            {
                IsLoading = false;
            }
        }

        private void OpenLocalImportDialog()
        {
            LocalImportViewModel = new LocalMusicImportViewModel();
            LocalImportViewModel.OpenDialog();
        }

        private void PlaySong(Song song)
        {
            if (song == null) return;
            _playerService.Play(song);
        }

        private void PlayPlaylist(Playlist playlist)
        {
            if (playlist == null) return;
            _ = PlayPlaylistAsync(playlist);
        }

        private async Task PlayPlaylistAsync(Playlist playlist)
        {
            if (playlist == null) return;

            var songs = await _libraryService.GetPlaylistSongsAsync(playlist.Id);
            if (songs.Count > 0) { _playerService.PlayAll(songs); return; }

            // CC0 稳定曲库歌单（cc0_pl_xxx）直接由 CC0 provider 解析
            if (playlist.Id.StartsWith("cc0_pl_", StringComparison.OrdinalIgnoreCase))
            {
                var cc0PlaylistSongs = await Cc0NetworkMusicSourceProvider.Instance.GetPlaylistSongsWithAudioUrlsAsync(playlist.Id);
                if (cc0PlaylistSongs.Count > 0) _playerService.PlayAll(cc0PlaylistSongs);
                return;
            }

            if (!playlist.Id.StartsWith("netease_pl_")) return;

            if (MusicSearchCacheService.Instance.TryGetPlaylistSongs(playlist.Id, out var cached))
            {
                if (cached.Count > 0) { _playerService.PlayAll(cached); return; }
            }

            try
            {
                var neteaseSongs = await NeteaseMusicApiService.Instance.GetPlaylistSongsWithAudioUrlsAsync(playlist.Id);
                if (neteaseSongs.Count > 0)
                {
                    MusicSearchCacheService.Instance.SetPlaylistSongs(playlist.Id, neteaseSongs);
                    _playerService.PlayAll(neteaseSongs);
                    return;
                }
            }
            catch { }

            // 网易云歌单失效时，直接改播 CC0 稳定曲库精选
            await PlayCc0FallbackPlaylistAsync();
        }

        private async Task PlayCc0FallbackPlaylistAsync()
        {
            var cc0Songs = await Cc0NetworkMusicSourceProvider.Instance.GetPlaylistSongsWithAudioUrlsAsync("cc0_pl_featured");
            if (cc0Songs.Count == 0) cc0Songs = Cc0NetworkMusicSourceProvider.Instance.GetFallbackSongs(30);
            if (cc0Songs.Count > 0) _playerService.PlayAll(cc0Songs);
        }

        private void SelectRankingType(MusicRankingType type)
        {
            SelectedRankingType = type;
            OnPropertyChanged(nameof(CurrentRankingSongs));
        }

        private static async Task<T> AwaitWithTimeoutAsync<T>(Task<T> task, TimeSpan timeout, T fallback)
        {
            var completed = await Task.WhenAny(task, Task.Delay(timeout));
            if (completed != task) return fallback;
            try { return await task; } catch { return fallback; }
        }

        // 旧的 BuildSampleSongs() 会生成 ID 为 song_N 的假歌，没有任何音源可解析，
        // 点播放必然失败。已移除，改由 Cc0NetworkMusicSourceProvider 提供真正可播的内容。
    }
}
