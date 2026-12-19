using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Horizon.Game.GengDi.Core.Services;
using Horizon.Game.GengDi.Models;
using Xunit;

namespace Horizon.Game.GengDi.Tests.Services;

/// <summary>
/// CC0 网络音乐源校验：
/// - 清单必须可用、曲目必须带双 CDN 直链（不随包发布音频）
/// - 搜索/榜单/歌单必须返回带可解析音源的曲目
/// - 音源注册表中该源必须存在，且能被 SourceSelector 选中
/// </summary>
public class Cc0NetworkMusicSourceTests
{
    private static readonly string CatalogPath =
        Path.Combine(AppContext.BaseDirectory, "Assets", "Data", "network_music.json");

    private static readonly Cc0NetworkMusicSourceProvider Provider =
        Cc0NetworkMusicSourceProvider.Instance;

    [Fact]
    public void Catalog_File_ExistsAndIsJson()
    {
        Assert.True(File.Exists(CatalogPath), $"缺少网络曲库清单: {CatalogPath}");
        var text = File.ReadAllText(CatalogPath);
        Assert.Contains("\"tracks\"", text);
        Assert.Contains("raw.githubusercontent.com", text);
        Assert.Contains("cdn.jsdelivr.net", text);
    }

    [Fact]
    public void Catalog_LoadsTracks_WithFallbackUrls()
    {
        var count = Provider.GetTrackCount();
        Assert.True(count > 50, $"CC0 曲目数过少: {count}");

        var songs = Provider.GetAllSongs(20);
        Assert.Equal(20, songs.Count);
        foreach (var song in songs)
        {
            Assert.Equal("cc0", song.Source);
            Assert.Equal("mp3", song.FileFormat);
            Assert.StartsWith("cc0_", song.Id);
            Assert.Contains("https://", song.AudioUrl);
        }
    }

    [Fact]
    public async Task GetSongUrl_Cc0Track_ReturnsHttpUrl()
    {
        var song = Provider.GetAllSongs(1).First();
        var url = await Provider.GetSongUrlAsync(song.Id);
        Assert.False(string.IsNullOrWhiteSpace(url), $"未返回播放直链: {song.Id}");
        Assert.StartsWith("https://", url);
    }

    [Fact]
    public async Task SearchSongs_MatchesTitleAndCategory()
    {
        var byTitle = await Provider.SearchSongsAsync("jazz", 10);
        Assert.NotEmpty(byTitle);
        Assert.All(byTitle, s => Assert.Equal("cc0", s.Source));

        var byCategory = await Provider.SearchSongsAsync("ambient", 10);
        Assert.NotEmpty(byCategory);
    }

    [Fact]
    public async Task Playlists_AndPlaylistSongs_AreConsistent()
    {
        var playlists = await Provider.GetTopPlaylistsAsync(10);
        Assert.NotEmpty(playlists);
        Assert.All(playlists, p => Assert.StartsWith("cc0_pl_", p.Id));

        var first = playlists[0];
        var songs = await Provider.GetPlaylistSongsAsync(first.Id);
        Assert.NotEmpty(songs);
        Assert.All(songs, s => Assert.Equal("cc0", s.Source));
    }

    [Fact]
    public void Registry_ContainsCc0Provider_AndSelectorPicksItForCc0Song()
    {
        var registry = MusicSourceRegistry.Instance;
        registry.InitializeDefaultProviders();
        Assert.NotNull(registry.GetProvider("cc0"));

        var song = Provider.GetAllSongs(1).First();
        var sources = new MusicSourceSelector().GetSourcesForSong(song);
        Assert.Single(sources);
        Assert.Equal("cc0", sources[0].SourceName);
    }

    [Fact]
    public void GetFallbackSong_ReturnsPlayableCc0Song()
    {
        var failed = new Song { Id = "netease_123456", Title = "测试歌曲", Source = "netease" };
        var fallback = Provider.GetFallbackSong(failed);

        Assert.NotNull(fallback);
        Assert.Equal("cc0", fallback.Source);
        Assert.StartsWith("cc0_", fallback.Id);
        Assert.StartsWith("https://", fallback.AudioUrl);
        Assert.True(fallback.FileSize >= 1024 * 1024, "降级曲目应为完整曲目而非转场音效");
    }

    [Fact]
    public async Task Selector_FallsBackToCc0_WhenNeteaseUnavailable()
    {
        var health = SourceHealthTracker.Instance;
        try
        {
            health.ResetSource("netease");
            var selector = new MusicSourceSelector();

            var neteaseSong = new Song { Id = "netease_1", Title = "x", Source = "netease" };
            // 健康时只交给网易云自身解析
            var healthySources = selector.GetSourcesForSong(neteaseSong);
            Assert.Single(healthySources);
            Assert.Equal("netease", healthySources[0].SourceName);

            // 连续失败后判定失效
            for (int i = 0; i < 5; i++) health.RecordFailure("netease", 0);
            Assert.False(selector.IsSourceAvailable("netease"));
            Assert.Empty(selector.GetSourcesForSong(neteaseSong));

            // 失效时可直接取到 CC0 替代曲目，且不把 netease id 丢给 CC0 导致健康度污染
            var fallback = selector.GetCc0FallbackSong(neteaseSong);
            Assert.NotNull(fallback);
            Assert.Equal("cc0", fallback.Source);

            var cc0FailedBefore = health.GetRecord("cc0").FailedRequests;
            var url = await selector.GetSongUrlWithFallback("netease_1", neteaseSong);
            Assert.Null(url);
            Assert.Equal(cc0FailedBefore, health.GetRecord("cc0").FailedRequests);
        }
        finally
        {
            health.ResetSource("netease");
        }
    }

    [Fact]
    public void PlayQueue_ReplaceCurrentSong_UpdatesCurrentAndRaisesNotification()
    {
        var queue = new PlayQueue();
        queue.AddSong(new Song { Id = "netease_1", Source = "netease", Title = "A" });
        var fired = new List<string>();
        queue.PropertyChanged += (s, e) => { if (e.PropertyName != null) fired.Add(e.PropertyName); };

        var fallback = new Song { Id = "cc0_x", Source = "cc0", Title = "B" };
        queue.ReplaceCurrentSong(fallback);

        Assert.Same(fallback, queue.CurrentSong);
        Assert.Contains(nameof(PlayQueue.CurrentSong), fired);
    }
}
