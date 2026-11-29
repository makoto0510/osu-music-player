using OsuMusicPlayer.Mobile.Core;

namespace OsuMusicPlayer.Mobile.App;

public sealed record MobilePlaybackStatus(bool IsPlaying, double PositionSeconds, double DurationSeconds);

public interface IMobileAudioService : IDisposable
{
    Task PlayAsync(Uri audioUri, CancellationToken cancellationToken = default);
    Task ToggleAsync();
    Task SeekAsync(double seconds, CancellationToken cancellationToken = default);
    Task<MobilePlaybackStatus> GetPlaybackStatusAsync(CancellationToken cancellationToken = default);
    Task DownloadAsync(MobileTrack track, Uri audioUri, CancellationToken cancellationToken = default);
    Task PlayDownloadedAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MobileTrack>> GetDownloadedTracksAsync(CancellationToken cancellationToken = default);
}
