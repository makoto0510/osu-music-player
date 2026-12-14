using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using OsuMusicPlayer.Mobile.Core;

namespace OsuMusicPlayer.Mobile.App;

public sealed partial class MobileTrackViewModel : ObservableObject
{
    private static readonly (Color Start, Color End)[] CoverPalettes =
    [
        (Color.Parse("#0D9488"), Color.Parse("#0F172A")),
        (Color.Parse("#2563EB"), Color.Parse("#1E1B4B")),
        (Color.Parse("#4F46E5"), Color.Parse("#1E1B4B")),
        (Color.Parse("#E11D48"), Color.Parse("#4C0519")),
        (Color.Parse("#D97706"), Color.Parse("#451A03")),
        (Color.Parse("#7C3AED"), Color.Parse("#2E1065"))
    ];

    public MobileTrackViewModel(MobileTrack track, bool isDownloaded, bool isPlaying)
    {
        Track = track ?? throw new ArgumentNullException(nameof(track));
        this.isDownloaded = isDownloaded;
        this.isPlaying = isPlaying;
        isFavourite = track.IsFavourite;
        CoverBrush = CreateCoverBrush(track.Id);
    }

    public MobileTrack Track { get; }
    public Guid Id => Track.Id;
    public string Title => Track.Title;
    public string Artist => Track.Artist;
    public string DurationText => FormatDuration(Track.LengthSeconds);
    public string SubtitleText => $"{Track.Artist} · {DurationText}";
    public string BpmSubtitleText => Track.Bpm > 0
        ? $"{Track.Artist} · BPM {Math.Round(Track.Bpm)}"
        : SubtitleText;
    public string SavedSubtitleText => $"{Track.Artist} · オフライン保存済み";
    public IBrush CoverBrush { get; }

    [ObservableProperty]
    private bool isPlaying;

    [ObservableProperty]
    private bool isDownloaded;

    [ObservableProperty]
    private bool isFavourite;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasArtwork))]
    private Bitmap? artwork;

    public bool HasArtwork => Artwork is not null;

    public static string FormatDuration(double totalSeconds)
    {
        if (!double.IsFinite(totalSeconds) || totalSeconds <= 0)
        {
            return "0:00";
        }

        var whole = (int)Math.Floor(totalSeconds);
        var minutes = whole / 60;
        var seconds = whole % 60;
        return $"{minutes}:{seconds:D2}";
    }

    private static LinearGradientBrush CreateCoverBrush(Guid id)
    {
        var bytes = id.ToByteArray();
        var index = (bytes[0] + bytes[5] + bytes[10]) % CoverPalettes.Length;
        var (start, end) = CoverPalettes[index];
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(start, 0),
                new GradientStop(end, 1)
            ]
        };
    }
}
