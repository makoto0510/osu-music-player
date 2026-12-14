using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OsuMusicPlayer.Mobile.Core;

namespace OsuMusicPlayer.Mobile.App;

public sealed partial class MobileViewModel : ObservableObject, IDisposable
{
    private static readonly IBrush DefaultCoverBrush = new LinearGradientBrush
    {
        StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
        EndPoint = new Avalonia.RelativePoint(1, 1, Avalonia.RelativeUnit.Relative),
        GradientStops =
        [
            new GradientStop(Color.Parse("#14B8A6"), 0),
            new GradientStop(Color.Parse("#0F172A"), 1)
        ]
    };

    private const int FavouritePollIntervalTicks = 6;

    private readonly IMobileAudioService? audioService;
    private readonly IMobileFavouriteStore? favouriteStore;
    private readonly HashSet<Guid> downloadedIds = [];
    private readonly HashSet<Guid> favouriteIds = [];
    private readonly Dictionary<Guid, bool> pendingFavouriteChanges = [];
    private readonly Dictionary<Guid, MobileTrack> serverFavouriteTracks = [];
    private readonly Dictionary<Guid, Bitmap> artworkCache = [];
    private readonly Task initializationTask;
    private HttpClient? httpClient;
    private MobileServerClient? server;
    private bool hasSyncedFavourites;
    private bool isSyncingFavourites;
    private bool isRefreshingProgress;
    private int favouritePollTickCount;
    private bool disposed;

    public ObservableCollection<MobileTrack> Tracks { get; } = [];
    public ObservableCollection<MobileTrack> DownloadedTracks { get; } = [];
    public ObservableCollection<MobileTrackViewModel> HomeTracks { get; } = [];
    public ObservableCollection<MobileTrackViewModel> RecentTracks { get; } = [];
    public ObservableCollection<MobileTrackViewModel> SearchResults { get; } = [];
    public ObservableCollection<MobileTrackViewModel> LibraryTracks { get; } = [];

    public MobileViewModel(IMobileAudioService? audioService = null, IMobileFavouriteStore? favouriteStore = null)
    {
        this.audioService = audioService;
        this.favouriteStore = favouriteStore;
        initializationTask = InitializeLocalStateAsync();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHomeTab))]
    [NotifyPropertyChangedFor(nameof(IsSearchTab))]
    [NotifyPropertyChangedFor(nameof(IsLibraryTab))]
    [NotifyPropertyChangedFor(nameof(IsDeviceTab))]
    private int activeTabIndex;

    public bool IsHomeTab => ActiveTabIndex == 0;
    public bool IsSearchTab => ActiveTabIndex == 1;
    public bool IsLibraryTab => ActiveTabIndex == 2;
    public bool IsDeviceTab => ActiveTabIndex == 3;

    [ObservableProperty]
    private bool isNowPlayingOpen;

    [ObservableProperty]
    private string serverAddress = string.Empty;

    [ObservableProperty]
    private string searchText = string.Empty;

    [ObservableProperty]
    private string status = "PC の Settings → Server / OBS でサーバーと Allow LAN を有効にしてください。";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionBadgeText))]
    private bool isConnected;

    public string ConnectionBadgeText => IsConnected ? "PC接続中" : "未接続";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeviceStatusText))]
    [NotifyPropertyChangedFor(nameof(IsPhoneDeviceSelected))]
    [NotifyPropertyChangedFor(nameof(ActiveTrackTitle))]
    [NotifyPropertyChangedFor(nameof(ActiveTrackArtist))]
    private bool isPcPlaybackMode;

    public bool IsPhoneDeviceSelected => !IsPcPlaybackMode;
    public string DeviceStatusText => IsPcPlaybackMode ? "PCで再生中" : "このスマホで再生中";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHomeFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsHomeFilterFavourite))]
    [NotifyPropertyChangedFor(nameof(IsHomeFilterOffline))]
    [NotifyPropertyChangedFor(nameof(IsHomeFilterHighBpm))]
    private int homeFilterIndex;

    public bool IsHomeFilterAll => HomeFilterIndex == 0;
    public bool IsHomeFilterFavourite => HomeFilterIndex == 1;
    public bool IsHomeFilterOffline => HomeFilterIndex == 2;
    public bool IsHomeFilterHighBpm => HomeFilterIndex == 3;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLibraryFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsLibraryFilterSaved))]
    [NotifyPropertyChangedFor(nameof(IsLibraryFilterFavourite))]
    private int libraryFilterIndex = 1;

    public bool IsLibraryFilterAll => LibraryFilterIndex == 0;
    public bool IsLibraryFilterSaved => LibraryFilterIndex == 1;
    public bool IsLibraryFilterFavourite => LibraryFilterIndex == 2;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HomeCountText))]
    private int totalTrackCount;

    public string HomeCountText => $"{TotalTrackCount:N0} 曲";

    [ObservableProperty]
    private string currentTitle = "再生中の曲はありません";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedTrackDisplay))]
    private MobileTrack? selectedTrack;

    public string SelectedTrackDisplay => SelectedTrack is { } track
        ? $"{track.Title} — {track.Artist}"
        : "曲を選択してください";

    [ObservableProperty]
    private MobileTrack? selectedDownloadedTrack;

    [ObservableProperty]
    private string phoneTitle = "スマホでは再生していません";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveTrackTitle))]
    [NotifyPropertyChangedFor(nameof(ActiveTrackArtist))]
    [NotifyPropertyChangedFor(nameof(ActiveCoverBrush))]
    [NotifyPropertyChangedFor(nameof(ActiveArtwork))]
    [NotifyPropertyChangedFor(nameof(HasActiveArtwork))]
    [NotifyPropertyChangedFor(nameof(IsActiveFavourite))]
    [NotifyPropertyChangedFor(nameof(IsActiveDownloaded))]
    [NotifyPropertyChangedFor(nameof(NowPlayingSourceText))]
    private MobileTrackViewModel? activePlayingTrack;

    public string ActiveTrackTitle => ActivePlayingTrack?.Title
        ?? (IsPcPlaybackMode ? CurrentTitle : "再生中の曲はありません");

    public string ActiveTrackArtist => ActivePlayingTrack?.Artist
        ?? (IsConnected ? "タップして再生" : "まずはデバイス画面から接続");

    public IBrush ActiveCoverBrush => ActivePlayingTrack?.CoverBrush ?? DefaultCoverBrush;
    public Bitmap? ActiveArtwork => ActivePlayingTrack?.Artwork;
    public bool HasActiveArtwork => ActiveArtwork is not null;
    public bool IsActiveFavourite => ActivePlayingTrack?.IsFavourite ?? false;
    public bool IsActiveDownloaded => ActivePlayingTrack?.IsDownloaded ?? false;
    public string NowPlayingSourceText => IsPcPlaybackMode ? "PC (Desktop)" : (ActivePlayingTrack?.IsDownloaded == true && !IsConnected ? "オフライン保存済み" : "ライブラリ");

    [ObservableProperty]
    private bool isCurrentlyPlaying;

    [ObservableProperty]
    private bool isShuffleEnabled;

    [ObservableProperty]
    private bool isRepeatEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentTimeText))]
    [NotifyPropertyChangedFor(nameof(ProgressRatio))]
    private double currentPositionSeconds;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalTimeText))]
    [NotifyPropertyChangedFor(nameof(ProgressRatio))]
    private double totalDurationSeconds;

    public string CurrentTimeText => MobileTrackViewModel.FormatDuration(CurrentPositionSeconds);
    public string TotalTimeText => MobileTrackViewModel.FormatDuration(TotalDurationSeconds);

    public double ProgressRatio => TotalDurationSeconds > 0
        ? Math.Clamp(CurrentPositionSeconds / TotalDurationSeconds, 0, 1)
        : 0;

    public bool HasRecentTracks => RecentTracks.Count > 0;
    public bool HasHomeTracks => HomeTracks.Count > 0;
    public bool HasSearchResults => SearchResults.Count > 0;
    public bool HasLibraryTracks => LibraryTracks.Count > 0;

    [RelayCommand]
    private void SelectTab(string? indexText)
    {
        if (int.TryParse(indexText, out var index) && index is >= 0 and <= 3)
        {
            ActiveTabIndex = index;
            IsNowPlayingOpen = false;
        }
    }

    [RelayCommand]
    private void OpenNowPlaying()
    {
        if (ActivePlayingTrack is not null || IsConnected)
        {
            IsNowPlayingOpen = true;
        }
    }

    [RelayCommand]
    private void CloseNowPlaying() => IsNowPlayingOpen = false;

    [RelayCommand]
    private void SelectPhoneDevice() => IsPcPlaybackMode = false;

    [RelayCommand]
    private void SelectPcDevice() => IsPcPlaybackMode = true;

    [RelayCommand]
    private void SetHomeFilter(string? indexText)
    {
        if (int.TryParse(indexText, out var index) && index is >= 0 and <= 3)
        {
            HomeFilterIndex = index;
            RebuildHomeTracks();
        }
    }

    [RelayCommand]
    private void SetLibraryFilter(string? indexText)
    {
        if (int.TryParse(indexText, out var index) && index is >= 0 and <= 2)
        {
            LibraryFilterIndex = index;
            RebuildLibraryTracks();
        }
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (!Uri.TryCreate(ServerAddress.Trim(), UriKind.Absolute, out var address) ||
            (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps) ||
            address.AbsolutePath != "/" || address.Query.Length != 0 || address.Fragment.Length != 0)
        {
            Status = "サーバーのURLを http://192.168.1.10:5150/ の形式で入力してください。";
            return;
        }

        await initializationTask.ConfigureAwait(true);

        var nextHttpClient = new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromSeconds(10) };
        var nextServer = new MobileServerClient(nextHttpClient);
        try
        {
            var page = await nextServer.GetTracksAsync().ConfigureAwait(true);
            await SyncFavouritesWithServerAsync(nextServer, forceFullFetch: true).ConfigureAwait(true);
            var state = await nextServer.GetStateAsync().ConfigureAwait(true);
            httpClient?.Dispose();
            httpClient = nextHttpClient;
            server = nextServer;
            IsConnected = true;
            favouritePollTickCount = 0;
            TotalTrackCount = page.Total;
            ReplaceTracks(page.Items);
            ApplyServerState(state);
            Status = $"接続済み · {page.Total} 曲";
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException)
        {
            nextHttpClient.Dispose();
            IsConnected = false;
            Status = $"接続できません: {exception.Message}";
        }
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        if (server is null)
        {
            var query = SearchText.Trim();
            var filtered = string.IsNullOrWhiteSpace(query)
                ? DownloadedTracks.ToArray()
                : DownloadedTracks.Where(t => MatchesQuery(t, query)).ToArray();
            ReplaceSearchResults(filtered);
            Status = $"保存済みから検索: {filtered.Length} 曲";
            return;
        }

        try
        {
            var page = await server.GetTracksAsync(SearchText).ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(SearchText))
            {
                ReplaceTracks(page.Items);
            }

            ReplaceSearchResults(page.Items);
            Status = $"検索結果: {page.Total} 曲（先頭 {page.Items.Count} 曲を表示）";
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException)
        {
            Status = $"検索に失敗しました: {exception.Message}";
        }
    }

    [RelayCommand]
    private async Task ApplyQuickCategoryAsync(string? categoryKey)
    {
        if (categoryKey == "favourite")
        {
            ReplaceSearchResults(GetFavouriteSourceTracks().ToArray());
            return;
        }

        var source = Tracks.Count > 0 ? Tracks : DownloadedTracks;
        if (server is not null && Tracks.Count == 0)
        {
            await SearchAsync().ConfigureAwait(true);
            source = Tracks;
        }

        IEnumerable<MobileTrack> filtered = categoryKey switch
        {
            "highbpm" => source.Where(static t => t.Bpm >= 180),
            "short" => source.Where(static t => t.LengthSeconds is > 0 and < 120),
            "long" => source.Where(static t => t.LengthSeconds >= 240),
            _ => source
        };

        ReplaceSearchResults(filtered.ToArray());
    }

    [RelayCommand]
    private Task PlaySelectedAsync() => ExecuteAsync(client => SelectedTrack is { } track
        ? client.PlayAsync(track.Id)
        : Task.CompletedTask);

    [RelayCommand]
    private Task ToggleAsync() => ExecuteAsync(client => client.ToggleAsync());

    [RelayCommand]
    private Task NextAsync() => ExecuteAsync(client => client.NextAsync());

    [RelayCommand]
    private Task PreviousAsync() => ExecuteAsync(client => client.PreviousAsync());

    [RelayCommand]
    private async Task PlayOnPhoneAsync()
    {
        if (audioService is null || SelectedTrack is not { } track)
        {
            Status = "再生する曲を選択してください。";
            return;
        }

        await PlayTrackOnPhoneCoreAsync(track).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task PlayTrackAsync(MobileTrackViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        SelectedTrack = item.Track;
        if (item.IsDownloaded)
        {
            SelectedDownloadedTrack = item.Track;
        }

        if (IsPcPlaybackMode && server is not null)
        {
            await ExecuteAsync(client => client.PlayAsync(item.Id)).ConfigureAwait(true);
            SetActivePlayingTrack(item.Track, isPlaying: true);
            return;
        }

        await PlayTrackOnPhoneCoreAsync(item.Track).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task PlayItemOnPcAsync(MobileTrackViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        SelectedTrack = item.Track;
        await ExecuteAsync(client => client.PlayAsync(item.Id)).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task TogglePhoneAsync()
    {
        if (audioService is null)
        {
            Status = "スマホの音声再生を利用できません。";
            return;
        }

        try
        {
            await audioService.ToggleAsync().ConfigureAwait(true);
            IsCurrentlyPlaying = !IsCurrentlyPlaying;
        }
        catch (Exception exception)
        {
            Status = $"スマホの再生操作に失敗しました: {exception.Message}";
        }
    }

    [RelayCommand]
    private async Task ToggleActivePlaybackAsync()
    {
        if (IsPcPlaybackMode)
        {
            await ToggleAsync().ConfigureAwait(true);
            return;
        }

        if (ActivePlayingTrack is null)
        {
            var first = HomeTracks.FirstOrDefault() ?? LibraryTracks.FirstOrDefault();
            if (first is not null)
            {
                await PlayTrackAsync(first).ConfigureAwait(true);
            }

            return;
        }

        await TogglePhoneAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task NextActiveAsync()
    {
        if (IsPcPlaybackMode)
        {
            await NextAsync().ConfigureAwait(true);
            return;
        }

        var list = GetActiveTrackList();
        if (list.Count == 0)
        {
            return;
        }

        MobileTrackViewModel target;
        if (IsShuffleEnabled && list.Count > 1)
        {
            var candidates = list.Where(item => item.Id != ActivePlayingTrack?.Id).ToArray();
            target = candidates[Random.Shared.Next(candidates.Length)];
        }
        else
        {
            var currentIndex = FindActiveIndex(list);
            var nextIndex = currentIndex >= 0 ? (currentIndex + 1) % list.Count : 0;
            target = list[nextIndex];
        }

        await PlayTrackAsync(target).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task PreviousActiveAsync()
    {
        if (IsPcPlaybackMode)
        {
            await PreviousAsync().ConfigureAwait(true);
            return;
        }

        if (CurrentPositionSeconds > 3 && audioService is not null)
        {
            await SeekToSecondsAsync(0).ConfigureAwait(true);
            return;
        }

        var list = GetActiveTrackList();
        if (list.Count == 0)
        {
            return;
        }

        var currentIndex = FindActiveIndex(list);
        var prevIndex = currentIndex > 0 ? currentIndex - 1 : list.Count - 1;
        await PlayTrackAsync(list[prevIndex]).ConfigureAwait(true);
    }

    [RelayCommand]
    private void ToggleShuffle() => IsShuffleEnabled = !IsShuffleEnabled;

    [RelayCommand]
    private void ToggleRepeat() => IsRepeatEnabled = !IsRepeatEnabled;

    [RelayCommand]
    private async Task DownloadSelectedAsync()
    {
        if (SelectedTrack is not { } track)
        {
            Status = "サーバーに接続して曲を選択してください。";
            return;
        }

        await DownloadCoreAsync(track).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task DownloadTrackAsync(MobileTrackViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        SelectedTrack = item.Track;
        await DownloadCoreAsync(item.Track).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task DownloadActiveTrackAsync() => ActivePlayingTrack is { } active
        ? DownloadCoreAsync(active.Track)
        : Task.CompletedTask;

    [RelayCommand]
    private async Task PlayDownloadedAsync()
    {
        if (audioService is null || (SelectedDownloadedTrack ?? SelectedTrack) is not { } track)
        {
            Status = "保存済みの曲を選択してください。";
            return;
        }

        try
        {
            await audioService.PlayDownloadedAsync(track.Id).ConfigureAwait(true);
            PhoneTitle = $"スマホで再生中: {track.Artist} — {track.Title}";
            SetActivePlayingTrack(track, isPlaying: true);
        }
        catch (Exception exception)
        {
            Status = $"保存済みの曲を再生できません: {exception.Message}";
        }
    }

    [RelayCommand]
    private Task ToggleActiveFavouriteAsync() => ActivePlayingTrack is { } active
        ? ToggleFavouriteCoreAsync(active.Track)
        : Task.CompletedTask;

    [RelayCommand]
    private Task ToggleTrackFavouriteAsync(MobileTrackViewModel? item) => item is not null
        ? ToggleFavouriteCoreAsync(item.Track)
        : Task.CompletedTask;

    [RelayCommand]
    private async Task RefreshCurrentViewAsync()
    {
        await initializationTask.ConfigureAwait(true);
        await LoadDownloadsAsync().ConfigureAwait(true);
        if (server is not null)
        {
            try
            {
                await SyncFavouritesWithServerAsync(server, forceFullFetch: true).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException)
            {
                Status = $"お気に入り同期に失敗しました: {exception.Message}";
            }

            await SearchAsync().ConfigureAwait(true);
        }
    }

    public async Task SeekToRatioAsync(double ratio)
    {
        if (TotalDurationSeconds <= 0)
        {
            return;
        }

        var seconds = Math.Clamp(ratio, 0, 1) * TotalDurationSeconds;
        await SeekToSecondsAsync(seconds).ConfigureAwait(true);
    }

    public async Task SeekToSecondsAsync(double seconds)
    {
        var clamped = Math.Max(0, seconds);
        if (IsPcPlaybackMode)
        {
            if (server is null)
            {
                return;
            }

            try
            {
                await server.SeekAsync(clamped).ConfigureAwait(true);
                CurrentPositionSeconds = clamped;
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                Status = $"シークに失敗しました: {exception.Message}";
            }

            return;
        }

        if (audioService is null)
        {
            return;
        }

        try
        {
            await audioService.SeekAsync(clamped).ConfigureAwait(true);
            CurrentPositionSeconds = clamped;
        }
        catch (Exception exception)
        {
            Status = $"シークに失敗しました: {exception.Message}";
        }
    }

    public async Task RefreshPlaybackProgressAsync()
    {
        if (disposed || isRefreshingProgress)
        {
            return;
        }

        isRefreshingProgress = true;
        try
        {
            if (server is not null)
            {
                if (IsPcPlaybackMode)
                {
                    var state = await server.GetStateAsync().ConfigureAwait(true);
                    ApplyServerState(state);
                }

                favouritePollTickCount++;
                if (favouritePollTickCount >= FavouritePollIntervalTicks)
                {
                    favouritePollTickCount = 0;
                    await SyncFavouritesWithServerAsync(server, forceFullFetch: false).ConfigureAwait(true);
                }

                if (IsPcPlaybackMode)
                {
                    return;
                }
            }

            if (audioService is null || ActivePlayingTrack is null)
            {
                return;
            }

            var statusResult = await audioService.GetPlaybackStatusAsync().ConfigureAwait(true);
            var wasPlaying = IsCurrentlyPlaying;
            IsCurrentlyPlaying = statusResult.IsPlaying;
            CurrentPositionSeconds = statusResult.PositionSeconds;
            if (statusResult.DurationSeconds > 0)
            {
                TotalDurationSeconds = statusResult.DurationSeconds;
            }

            if (wasPlaying && !statusResult.IsPlaying && statusResult.DurationSeconds > 1 &&
                statusResult.PositionSeconds >= statusResult.DurationSeconds - 0.6)
            {
                if (IsRepeatEnabled)
                {
                    await PlayTrackAsync(ActivePlayingTrack).ConfigureAwait(true);
                }
                else
                {
                    await NextActiveAsync().ConfigureAwait(true);
                }
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException or ObjectDisposedException)
        {
            // Transient network or lifecycle errors during polling should not crash the UI.
        }
        finally
        {
            isRefreshingProgress = false;
        }
    }

    private async Task PlayTrackOnPhoneCoreAsync(MobileTrack track)
    {
        if (audioService is null)
        {
            Status = "スマホの音声再生を利用できません。";
            return;
        }

        try
        {
            if (downloadedIds.Contains(track.Id) || server is null)
            {
                await audioService.PlayDownloadedAsync(track.Id).ConfigureAwait(true);
            }
            else
            {
                await audioService.PlayAsync(server.GetAudioUri(track.Id)).ConfigureAwait(true);
            }

            PhoneTitle = $"スマホで再生中: {track.Artist} — {track.Title}";
            SetActivePlayingTrack(track, isPlaying: true);
        }
        catch (Exception exception)
        {
            Status = $"スマホで再生できません: {exception.Message}";
        }
    }

    private async Task DownloadCoreAsync(MobileTrack track)
    {
        if (audioService is null || server is null)
        {
            Status = "サーバーに接続して曲を選択してください。";
            return;
        }

        try
        {
            Status = $"ダウンロード中: {track.Artist} — {track.Title}";
            var trackToSave = track with { IsFavourite = IsTrackFavourite(track) };
            await audioService.DownloadAsync(trackToSave, server.GetAudioUri(track.Id)).ConfigureAwait(true);
            await LoadDownloadsAsync().ConfigureAwait(true);
            Status = $"アプリ内に保存しました: {track.Artist} — {track.Title}";
        }
        catch (Exception exception)
        {
            Status = $"ダウンロードに失敗しました: {exception.Message}";
        }
    }

    private async Task LoadDownloadsAsync()
    {
        if (audioService is null)
        {
            return;
        }

        try
        {
            var tracks = await audioService.GetDownloadedTracksAsync().ConfigureAwait(true);
            DownloadedTracks.Clear();
            downloadedIds.Clear();
            foreach (var track in tracks)
            {
                DownloadedTracks.Add(track);
                downloadedIds.Add(track.Id);
            }

            if (Tracks.Count == 0)
            {
                TotalTrackCount = DownloadedTracks.Count;
            }

            RebuildAllCollections();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status = $"保存済みの曲を読み込めません: {exception.Message}";
        }
    }

    private async Task ExecuteAsync(Func<MobileServerClient, Task> command)
    {
        if (server is null)
        {
            Status = "先にサーバーへ接続してください。";
            return;
        }

        try
        {
            await command(server).ConfigureAwait(true);
            var state = await server.GetStateAsync().ConfigureAwait(true);
            ApplyServerState(state);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException)
        {
            Status = $"操作に失敗しました: {exception.Message}";
        }
    }

    private void ApplyServerState(MobilePlayerState state)
    {
        CurrentTitle = state.Current is { } track ? $"{track.Artist} — {track.Title}" : "再生中の曲はありません";
        if (IsPcPlaybackMode && state.Current is { } pcTrack)
        {
            IsCurrentlyPlaying = state.IsPlaying;
            CurrentPositionSeconds = state.PositionSeconds;
            TotalDurationSeconds = state.DurationSeconds > 0 ? state.DurationSeconds : pcTrack.LengthSeconds;
            if (ActivePlayingTrack?.Id != pcTrack.Id)
            {
                SetActivePlayingTrack(pcTrack, state.IsPlaying);
            }
            else if (!pendingFavouriteChanges.ContainsKey(pcTrack.Id) && ActivePlayingTrack.IsFavourite != pcTrack.IsFavourite)
            {
                if (pcTrack.IsFavourite)
                {
                    favouriteIds.Add(pcTrack.Id);
                    serverFavouriteTracks[pcTrack.Id] = pcTrack;
                }
                else
                {
                    favouriteIds.Remove(pcTrack.Id);
                    serverFavouriteTracks.Remove(pcTrack.Id);
                }

                ActivePlayingTrack.IsFavourite = pcTrack.IsFavourite;
                OnPropertyChanged(nameof(IsActiveFavourite));
                SyncTrackStates();
            }
        }
    }

    private void SetActivePlayingTrack(MobileTrack track, bool isPlaying)
    {
        var vm = CreateTrackItem(track);
        ActivePlayingTrack = vm;
        IsCurrentlyPlaying = isPlaying;
        TotalDurationSeconds = track.LengthSeconds;
        CurrentPositionSeconds = 0;

        var existing = RecentTracks.FirstOrDefault(item => item.Id == track.Id);
        if (existing is not null)
        {
            RecentTracks.Remove(existing);
        }

        RecentTracks.Insert(0, vm);
        while (RecentTracks.Count > 3)
        {
            RecentTracks.RemoveAt(RecentTracks.Count - 1);
        }

        OnPropertyChanged(nameof(HasRecentTracks));
        SyncTrackStates();
        _ = LoadArtworkAsync(vm);
    }

    private async Task LoadArtworkAsync(MobileTrackViewModel item)
    {
        if (disposed || item.Artwork is not null || server is null || httpClient is null || !item.Track.HasBackground)
        {
            return;
        }

        if (artworkCache.TryGetValue(item.Id, out var cached))
        {
            item.Artwork = cached;
            if (ActivePlayingTrack?.Id == item.Id)
            {
                OnPropertyChanged(nameof(ActiveArtwork));
                OnPropertyChanged(nameof(HasActiveArtwork));
            }

            return;
        }

        try
        {
            var bytes = await httpClient.GetByteArrayAsync(server.GetBackgroundUri(item.Id)).ConfigureAwait(true);
            if (disposed || bytes.Length == 0)
            {
                return;
            }

            using var stream = new MemoryStream(bytes);
            var bitmap = new Bitmap(stream);
            artworkCache[item.Id] = bitmap;
            item.Artwork = bitmap;
            if (ActivePlayingTrack?.Id == item.Id)
            {
                OnPropertyChanged(nameof(ActiveArtwork));
                OnPropertyChanged(nameof(HasActiveArtwork));
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidOperationException or ArgumentException)
        {
            // Keep gradient fallback artwork if background image fails to load.
        }
    }

    private void ReplaceTracks(IReadOnlyList<MobileTrack> tracks)
    {
        Tracks.Clear();
        foreach (var track in tracks)
        {
            Tracks.Add(track);
        }

        RebuildAllCollections();
        if (SearchResults.Count == 0 && tracks.Count > 0)
        {
            ReplaceSearchResults(tracks);
        }
    }

    private void RebuildAllCollections()
    {
        RebuildHomeTracks();
        RebuildLibraryTracks();
        if (SearchResults.Count == 0)
        {
            ReplaceSearchResults(Tracks.Count > 0 ? Tracks : DownloadedTracks);
        }
        else
        {
            SyncTrackStates();
        }
    }

    private void RebuildHomeTracks()
    {
        IEnumerable<MobileTrack> filtered;
        if (HomeFilterIndex == 1)
        {
            filtered = GetFavouriteSourceTracks();
        }
        else
        {
            var source = Tracks.Count > 0 ? Tracks : DownloadedTracks;
            filtered = HomeFilterIndex switch
            {
                2 => DownloadedTracks,
                3 => source.Where(static t => t.Bpm >= 180),
                _ => source
            };
        }

        HomeTracks.Clear();
        foreach (var track in filtered)
        {
            HomeTracks.Add(CreateTrackItem(track));
        }

        if (RecentTracks.Count == 0 && HomeFilterIndex != 1)
        {
            foreach (var item in HomeTracks.Take(3))
            {
                RecentTracks.Add(item);
            }

            OnPropertyChanged(nameof(HasRecentTracks));
        }

        OnPropertyChanged(nameof(HasHomeTracks));
    }

    private void RebuildLibraryTracks()
    {
        IEnumerable<MobileTrack> filtered;
        if (LibraryFilterIndex == 2)
        {
            filtered = GetFavouriteSourceTracks();
        }
        else
        {
            var source = Tracks.Count > 0 ? Tracks : DownloadedTracks;
            filtered = LibraryFilterIndex switch
            {
                0 => source,
                _ => DownloadedTracks
            };
        }

        LibraryTracks.Clear();
        foreach (var track in filtered)
        {
            LibraryTracks.Add(CreateTrackItem(track));
        }

        OnPropertyChanged(nameof(HasLibraryTracks));
    }

    private void ReplaceSearchResults(IReadOnlyList<MobileTrack> tracks)
    {
        SearchResults.Clear();
        foreach (var track in tracks)
        {
            SearchResults.Add(CreateTrackItem(track));
        }

        OnPropertyChanged(nameof(HasSearchResults));
    }

    private MobileTrackViewModel CreateTrackItem(MobileTrack track)
    {
        var vm = new MobileTrackViewModel(
            track,
            downloadedIds.Contains(track.Id),
            ActivePlayingTrack?.Id == track.Id)
        {
            IsFavourite = IsTrackFavourite(track)
        };

        if (artworkCache.TryGetValue(track.Id, out var cached))
        {
            vm.Artwork = cached;
        }

        return vm;
    }

    private bool IsTrackFavourite(MobileTrack track)
    {
        if (pendingFavouriteChanges.TryGetValue(track.Id, out var pending))
        {
            return pending;
        }

        return hasSyncedFavourites
            ? favouriteIds.Contains(track.Id)
            : favouriteIds.Contains(track.Id) || track.IsFavourite;
    }

    private async Task InitializeLocalStateAsync()
    {
        if (favouriteStore is not null)
        {
            await LoadFavouritesAsync().ConfigureAwait(true);
        }

        await LoadDownloadsAsync().ConfigureAwait(true);
    }

    private async Task LoadFavouritesAsync()
    {
        if (favouriteStore is null)
        {
            return;
        }

        try
        {
            var state = await favouriteStore.LoadAsync().ConfigureAwait(true);
            if (!hasSyncedFavourites)
            {
                hasSyncedFavourites = state.HasSyncedWithServer;
                favouriteIds.UnionWith(state.FavouriteIds);
                if (state.CachedFavouriteTracks is not null)
                {
                    foreach (var track in state.CachedFavouriteTracks)
                    {
                        serverFavouriteTracks.TryAdd(track.Id, track);
                    }
                }
            }

            foreach (var change in state.PendingChanges)
            {
                pendingFavouriteChanges.TryAdd(change.Id, change.IsFavourite);
            }

            foreach (var (id, isFavourite) in pendingFavouriteChanges)
            {
                if (isFavourite)
                {
                    favouriteIds.Add(id);
                }
                else
                {
                    favouriteIds.Remove(id);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // Keep default empty favourite state if local file cannot be read.
        }
    }

    private async Task SaveFavouritesAsync()
    {
        if (favouriteStore is null)
        {
            return;
        }

        var state = new MobileFavouriteStoreState(
            hasSyncedFavourites,
            favouriteIds.ToArray(),
            pendingFavouriteChanges.Select(static pair => new MobileFavouriteChange(pair.Key, pair.Value)).ToArray(),
            serverFavouriteTracks.Values.ToArray());
        try
        {
            await favouriteStore.SaveAsync(state).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // Persistence failure should not break in-memory interaction.
        }
    }

    private async Task ToggleFavouriteCoreAsync(MobileTrack track)
    {
        await initializationTask.ConfigureAwait(true);

        var nextValue = !IsTrackFavourite(track);
        pendingFavouriteChanges[track.Id] = nextValue;
        if (nextValue)
        {
            favouriteIds.Add(track.Id);
            serverFavouriteTracks[track.Id] = track with { IsFavourite = true };
        }
        else
        {
            favouriteIds.Remove(track.Id);
            serverFavouriteTracks.Remove(track.Id);
        }

        UpdateTrackCollectionsFavouriteFlag();
        if (ActivePlayingTrack?.Id == track.Id)
        {
            ActivePlayingTrack.IsFavourite = nextValue;
            OnPropertyChanged(nameof(IsActiveFavourite));
        }

        SyncTrackStates();
        if (IsHomeFilterFavourite)
        {
            RebuildHomeTracks();
        }

        if (IsLibraryFilterFavourite)
        {
            RebuildLibraryTracks();
        }

        await SaveFavouritesAsync().ConfigureAwait(true);

        if (server is not null)
        {
            try
            {
                await server.SetFavouriteAsync(track.Id, nextValue).ConfigureAwait(true);
                if (pendingFavouriteChanges.TryGetValue(track.Id, out var latestPending) && latestPending == nextValue)
                {
                    pendingFavouriteChanges.Remove(track.Id);
                    await SaveFavouritesAsync().ConfigureAwait(true);
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                Status = $"お気に入り同期に失敗しました（次回接続時に再同期します）: {exception.Message}";
            }
        }
    }

    private async Task SyncFavouritesWithServerAsync(MobileServerClient client, bool forceFullFetch)
    {
        if (isSyncingFavourites)
        {
            return;
        }

        isSyncingFavourites = true;
        try
        {
            var pendingSnapshot = pendingFavouriteChanges
                .Select(static pair => new MobileFavouriteChange(pair.Key, pair.Value))
                .ToArray();

            if (pendingSnapshot.Length > 0)
            {
                var syncedSnapshot = await client.SyncFavouritesAsync(pendingSnapshot).ConfigureAwait(true);
                foreach (var change in pendingSnapshot)
                {
                    if (pendingFavouriteChanges.TryGetValue(change.Id, out var currentPending) && currentPending == change.IsFavourite)
                    {
                        pendingFavouriteChanges.Remove(change.Id);
                    }
                }

                await ApplyServerFavouriteSnapshotAsync(syncedSnapshot).ConfigureAwait(true);
                return;
            }

            if (forceFullFetch)
            {
                var fullSnapshot = await client.GetFavouritesAsync(idsOnly: false).ConfigureAwait(true);
                await ApplyServerFavouriteSnapshotAsync(fullSnapshot).ConfigureAwait(true);
                return;
            }

            var idsSnapshot = await client.GetFavouritesAsync(idsOnly: true).ConfigureAwait(true);
            if (!AreFavouriteIdsInSync(idsSnapshot.Ids))
            {
                var fullSnapshot = await client.GetFavouritesAsync(idsOnly: false).ConfigureAwait(true);
                await ApplyServerFavouriteSnapshotAsync(fullSnapshot).ConfigureAwait(true);
            }
        }
        finally
        {
            isSyncingFavourites = false;
        }
    }

    private bool AreFavouriteIdsInSync(IReadOnlyList<Guid> serverIds)
    {
        if (!hasSyncedFavourites)
        {
            return false;
        }

        var serverSet = new HashSet<Guid>(serverIds);
        foreach (var (id, pendingValue) in pendingFavouriteChanges)
        {
            if (pendingValue)
            {
                serverSet.Add(id);
            }
            else
            {
                serverSet.Remove(id);
            }
        }

        return favouriteIds.SetEquals(serverSet);
    }

    private async Task ApplyServerFavouriteSnapshotAsync(MobileFavouriteSnapshot snapshot)
    {
        hasSyncedFavourites = true;
        favouriteIds.Clear();
        favouriteIds.UnionWith(snapshot.Ids);
        foreach (var (id, pendingValue) in pendingFavouriteChanges)
        {
            if (pendingValue)
            {
                favouriteIds.Add(id);
            }
            else
            {
                favouriteIds.Remove(id);
            }
        }

        if (snapshot.Tracks is not null)
        {
            serverFavouriteTracks.Clear();
            foreach (var track in snapshot.Tracks)
            {
                serverFavouriteTracks[track.Id] = track with { IsFavourite = favouriteIds.Contains(track.Id) };
            }
        }

        UpdateTrackCollectionsFavouriteFlag();
        if (IsHomeFilterFavourite)
        {
            RebuildHomeTracks();
        }

        if (IsLibraryFilterFavourite)
        {
            RebuildLibraryTracks();
        }

        SyncTrackStates();
        await SaveFavouritesAsync().ConfigureAwait(true);
    }

    private void UpdateTrackCollectionsFavouriteFlag()
    {
        for (var i = 0; i < Tracks.Count; i++)
        {
            var track = Tracks[i];
            var isFav = IsTrackFavourite(track);
            if (track.IsFavourite != isFav)
            {
                Tracks[i] = track with { IsFavourite = isFav };
            }
        }

        for (var i = 0; i < DownloadedTracks.Count; i++)
        {
            var track = DownloadedTracks[i];
            var isFav = IsTrackFavourite(track);
            if (track.IsFavourite != isFav)
            {
                DownloadedTracks[i] = track with { IsFavourite = isFav };
            }
        }
    }

    private IEnumerable<MobileTrack> GetFavouriteSourceTracks()
    {
        if (Tracks.Count == 0 && !IsConnected)
        {
            return DownloadedTracks.Where(IsTrackFavourite);
        }

        var seen = new HashSet<Guid>();
        var result = new List<MobileTrack>();
        foreach (var track in serverFavouriteTracks.Values)
        {
            if (seen.Add(track.Id) && IsTrackFavourite(track))
            {
                result.Add(track with { IsFavourite = true });
            }
        }

        foreach (var track in Tracks)
        {
            if (seen.Add(track.Id) && IsTrackFavourite(track))
            {
                result.Add(track with { IsFavourite = true });
            }
        }

        foreach (var track in DownloadedTracks)
        {
            if (seen.Add(track.Id) && IsTrackFavourite(track))
            {
                result.Add(track with { IsFavourite = true });
            }
        }

        return result
            .OrderBy(static track => track.Artist, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(static track => track.Title, StringComparer.CurrentCultureIgnoreCase);
    }

    private void SyncTrackStates()
    {
        var activeId = ActivePlayingTrack?.Id;
        if (ActivePlayingTrack is not null)
        {
            ActivePlayingTrack.IsDownloaded = downloadedIds.Contains(ActivePlayingTrack.Id);
            ActivePlayingTrack.IsFavourite = IsTrackFavourite(ActivePlayingTrack.Track);
        }

        foreach (var collection in new[] { HomeTracks, RecentTracks, SearchResults, LibraryTracks })
        {
            foreach (var item in collection)
            {
                item.IsPlaying = item.Id == activeId;
                item.IsDownloaded = downloadedIds.Contains(item.Id);
                item.IsFavourite = IsTrackFavourite(item.Track);
            }
        }

        OnPropertyChanged(nameof(IsActiveDownloaded));
        OnPropertyChanged(nameof(IsActiveFavourite));
    }

    private IReadOnlyList<MobileTrackViewModel> GetActiveTrackList() => ActiveTabIndex switch
    {
        1 when SearchResults.Count > 0 => SearchResults,
        2 when LibraryTracks.Count > 0 => LibraryTracks,
        _ when HomeTracks.Count > 0 => HomeTracks,
        _ => LibraryTracks
    };

    private int FindActiveIndex(IReadOnlyList<MobileTrackViewModel> list)
    {
        if (ActivePlayingTrack is null)
        {
            return -1;
        }

        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Id == ActivePlayingTrack.Id)
            {
                return i;
            }
        }

        return -1;
    }

    private static bool MatchesQuery(MobileTrack track, string query)
    {
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return terms.All(term =>
            track.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            track.Artist.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            track.Creator.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        foreach (var bitmap in artworkCache.Values)
        {
            bitmap.Dispose();
        }

        artworkCache.Clear();
        httpClient?.Dispose();
        audioService?.Dispose();
    }
}
