using FluentAssertions;
using OsuMusicPlayer.Mobile.App;
using OsuMusicPlayer.Mobile.Core;
using Xunit;

namespace OsuMusicPlayer.Server.Tests;

public sealed class MobileViewModelTests
{
    [Fact]
    public async Task SavedTrack_CanPlayWithoutServerConnection()
    {
        var track = new MobileTrack(Guid.NewGuid(), "Title", "Artist", "Mapper", 180, 120, null, false, "stable", false);
        using var audio = new FakeAudioService(track);
        using var viewModel = new MobileViewModel(audio);
        viewModel.SelectedDownloadedTrack = track;

        await viewModel.PlayDownloadedCommand.ExecuteAsync(null);

        audio.PlayedId.Should().Be(track.Id);
        viewModel.PhoneTitle.Should().Contain("Artist").And.Contain("Title");
        viewModel.ActivePlayingTrack.Should().NotBeNull();
        viewModel.IsCurrentlyPlaying.Should().BeTrue();
    }

    [Fact]
    public async Task PlayTrack_NextAndSeek_UpdatePlayerState()
    {
        var track1 = new MobileTrack(Guid.NewGuid(), "First", "Artist A", "Mapper", 190, 200, null, false, "lazer", false);
        var track2 = new MobileTrack(Guid.NewGuid(), "Second", "Artist B", "Mapper", 150, 180, null, false, "stable", false);
        using var audio = new FakeAudioService(track1, track2);
        using var viewModel = new MobileViewModel(audio);

        await Task.Delay(50);
        viewModel.LibraryTracks.Should().HaveCount(2);

        await viewModel.PlayTrackCommand.ExecuteAsync(viewModel.LibraryTracks[0]);
        viewModel.ActiveTrackTitle.Should().Be("First");
        viewModel.OpenNowPlayingCommand.Execute(null);
        viewModel.IsNowPlayingOpen.Should().BeTrue();

        await viewModel.SeekToRatioAsync(0.5);
        audio.LastSeekSeconds.Should().BeApproximately(100, 0.1);

        await viewModel.NextActiveCommand.ExecuteAsync(null);
        audio.PlayedId.Should().Be(track2.Id);
        viewModel.ActiveTrackTitle.Should().Be("Second");
    }

    [Fact]
    public void NavigationAndFilters_UpdateVisibleState()
    {
        var track1 = new MobileTrack(Guid.NewGuid(), "Fast", "Artist", "Mapper", 210, 100, null, true, "stable", false);
        var track2 = new MobileTrack(Guid.NewGuid(), "Slow", "Artist", "Mapper", 120, 250, null, false, "stable", false);
        using var audio = new FakeAudioService(track1, track2);
        using var viewModel = new MobileViewModel(audio);

        viewModel.SelectTabCommand.Execute("1");
        viewModel.IsSearchTab.Should().BeTrue();

        viewModel.SetHomeFilterCommand.Execute("3");
        viewModel.IsHomeFilterHighBpm.Should().BeTrue();
        viewModel.HomeTracks.Should().ContainSingle(item => item.Id == track1.Id);
    }

    [Fact]
    public async Task FileFavouriteStore_PersistsAndRecoversFromCorruption()
    {
        var path = Path.Combine(Path.GetTempPath(), $"osu-mobile-fav-{Guid.NewGuid():N}", "favourites.json");
        try
        {
            var store = new FileMobileFavouriteStore(path);
            var id = Guid.NewGuid();
            var state = new MobileFavouriteStoreState(
                true,
                [id],
                [new MobileFavouriteChange(id, true)],
                [new MobileTrack(id, "Title", "Artist", "Mapper", 180, 120, null, true, "lazer", false)]);

            await store.SaveAsync(state);
            var loaded = await store.LoadAsync();
            loaded.HasSyncedWithServer.Should().BeTrue();
            loaded.FavouriteIds.Should().Equal(id);
            loaded.PendingChanges.Should().ContainSingle().Which.Should().Be(new MobileFavouriteChange(id, true));
            loaded.CachedFavouriteTracks.Should().ContainSingle().Which.Id.Should().Be(id);

            await File.WriteAllTextAsync(path, "{corrupt");
            var fallback = await store.LoadAsync();
            fallback.HasSyncedWithServer.Should().BeFalse();
            fallback.FavouriteIds.Should().BeEmpty();
        }
        finally
        {
            var dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Favourites_SyncBidirectionallyAcrossOfflineRestartsAndPolling()
    {
        var trackA = new MobileTrack(Guid.NewGuid(), "Alpha", "Artist A", "Mapper", 180, 150, null, false, "lazer", false);
        var trackB = new MobileTrack(Guid.NewGuid(), "Beta", "Artist B", "Mapper", 170, 140, null, true, "lazer", false);
        var trackC = new MobileTrack(Guid.NewGuid(), "Gamma", "Artist C", "Mapper", 190, 160, null, true, "stable", false);

        var bridge = new SyncBridge([trackA, trackB, trackC]);
        await using var server = new MusicServer();
        await server.StartAsync(new MusicServerOptions { Port = 0, AllowRemoteConnections = false }, bridge);

        var store = new InMemoryFavouriteStore();
        using (var offlineVm = new MobileViewModel(new FakeAudioService(trackA, trackB), store))
        {
            await Task.Delay(50);
            offlineVm.SetHomeFilterCommand.Execute("1");
            offlineVm.HomeTracks.Should().ContainSingle().Which.Id.Should().Be(trackB.Id);

            // Offline edits: favourite A, unfavourite B.
            offlineVm.SetHomeFilterCommand.Execute("0");
            var itemA = offlineVm.HomeTracks.Single(item => item.Id == trackA.Id);
            var itemB = offlineVm.HomeTracks.Single(item => item.Id == trackB.Id);
            await offlineVm.ToggleTrackFavouriteCommand.ExecuteAsync(itemA);
            await offlineVm.ToggleTrackFavouriteCommand.ExecuteAsync(itemB);

            itemA.IsFavourite.Should().BeTrue();
            itemB.IsFavourite.Should().BeFalse();
        }

        // Reopen offline and verify edits survived, then connect to PC and verify two-way convergence.
        using var onlineVm = new MobileViewModel(new FakeAudioService(trackA, trackB), store);
        await Task.Delay(50);
        onlineVm.SetHomeFilterCommand.Execute("1");
        onlineVm.HomeTracks.Should().ContainSingle().Which.Id.Should().Be(trackA.Id);

        onlineVm.ServerAddress = server.Urls[0];
        await onlineVm.ConnectCommand.ExecuteAsync(null);
        onlineVm.IsConnected.Should().BeTrue();

        // PC should now reflect A=true, B=false, and retain C=true.
        bridge.FavouriteIds.Should().BeEquivalentTo([trackA.Id, trackC.Id]);
        // Android should reflect PC's full favourite set { A, C }.
        onlineVm.HomeTracks.Select(static item => item.Id).Should().BeEquivalentTo([trackA.Id, trackC.Id]);

        // Now PC unfavourites C and favourites B; polling on Android should pick it up.
        await bridge.SetFavouriteAsync(trackC.Id, false, CancellationToken.None);
        await bridge.SetFavouriteAsync(trackB.Id, true, CancellationToken.None);
        for (var i = 0; i < 6; i++)
        {
            await onlineVm.RefreshPlaybackProgressAsync();
        }

        onlineVm.HomeTracks.Select(static item => item.Id).Should().BeEquivalentTo([trackA.Id, trackB.Id]);
    }

    private sealed class FakeAudioService(params MobileTrack[] tracks) : IMobileAudioService
    {
        private readonly MobileTrack[] downloaded = tracks;

        public Guid? PlayedId { get; private set; }
        public double? LastSeekSeconds { get; private set; }

        public Task PlayAsync(Uri audioUri, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ToggleAsync() => Task.CompletedTask;

        public Task SeekAsync(double seconds, CancellationToken cancellationToken = default)
        {
            LastSeekSeconds = seconds;
            return Task.CompletedTask;
        }

        public Task<MobilePlaybackStatus> GetPlaybackStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new MobilePlaybackStatus(PlayedId is not null, LastSeekSeconds ?? 0, 200));

        public Task DownloadAsync(MobileTrack value, Uri audioUri, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task PlayDownloadedAsync(Guid id, CancellationToken cancellationToken = default)
        {
            PlayedId = id;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<MobileTrack>> GetDownloadedTracksAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<MobileTrack>>(downloaded);

        public void Dispose() { }
    }

    private sealed class InMemoryFavouriteStore : IMobileFavouriteStore
    {
        private MobileFavouriteStoreState state = MobileFavouriteStoreState.Empty;

        public Task<MobileFavouriteStoreState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);

        public Task SaveAsync(MobileFavouriteStoreState nextState, CancellationToken cancellationToken = default)
        {
            state = nextState;
            return Task.CompletedTask;
        }
    }

    private sealed class SyncBridge(IEnumerable<MobileTrack> initialTracks) : IPlayerBridge
    {
        private readonly List<ServerTrack> tracks = initialTracks
            .Select(static t => new ServerTrack(t.Id, t.Title, t.Artist, t.Creator, t.Bpm, t.LengthSeconds, t.OnlineId, t.IsFavourite, t.Source, t.HasBackground))
            .ToList();

        public IEnumerable<Guid> FavouriteIds => tracks.Where(static t => t.IsFavourite).Select(static t => t.Id);

        public Task<IReadOnlyList<ServerTrack>> GetTracksAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ServerTrack>>(tracks.ToArray());

        public Task<ServerTrack?> GetTrackAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(tracks.FirstOrDefault(track => track.Id == id));

        public Task<PlayerState> GetStateAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new PlayerState(null, false, 0, 0, 1, "None", false, "Off", []));

        public Task<bool> PlayAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task TogglePlayAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PauseAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ResumeAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task NextAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PreviousAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SeekAsync(double seconds, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SetVolumeAsync(double volume, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<bool> EnqueueAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<bool> ToggleFavouriteAsync(Guid id, CancellationToken cancellationToken)
        {
            var index = tracks.FindIndex(track => track.Id == id);
            if (index < 0)
            {
                return Task.FromResult(false);
            }

            tracks[index] = tracks[index] with { IsFavourite = !tracks[index].IsFavourite };
            return Task.FromResult(true);
        }

        public Task<bool> SetFavouriteAsync(Guid id, bool isFavourite, CancellationToken cancellationToken)
        {
            var index = tracks.FindIndex(track => track.Id == id);
            if (index < 0)
            {
                return Task.FromResult(false);
            }

            tracks[index] = tracks[index] with { IsFavourite = isFavourite };
            return Task.FromResult(true);
        }

        public Task<int> SyncFavouritesAsync(IReadOnlyList<FavouriteChange> changes, CancellationToken cancellationToken)
        {
            var updated = 0;
            foreach (var change in changes)
            {
                var index = tracks.FindIndex(track => track.Id == change.Id);
                if (index >= 0)
                {
                    tracks[index] = tracks[index] with { IsFavourite = change.IsFavourite };
                    updated++;
                }
            }

            return Task.FromResult(updated);
        }
    }
}
