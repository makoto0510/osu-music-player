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
}
