using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using OsuMusicPlayer.Mobile.Core;
using Xunit;

namespace OsuMusicPlayer.Server.Tests;

public sealed class MusicServerTests
{
    [Fact]
    public async Task LibraryViews_CombinePlaylistOrderFavouritesSearchAndPagination()
    {
        var bridge = new FakeBridge("missing.mp3");
        bridge.Playlists.Add(new ServerPlaylist(Guid.NewGuid(), "Ordered mix", [bridge.Tracks[1].Id, Guid.NewGuid(), bridge.Tracks[0].Id, bridge.Tracks[1].Id]));
        bridge.Playlists.Add(new ServerPlaylist(Guid.NewGuid(), "Empty", []));
        await using var server = new MusicServer();
        await server.StartAsync(new MusicServerOptions { Port = 0, AllowRemoteConnections = false }, bridge);
        using var client = new HttpClient { BaseAddress = new Uri(server.Urls[0]) };

        var playlists = await client.GetFromJsonAsync<ServerPlaylist[]>("/api/playlists");
        playlists.Should().HaveCount(2);
        playlists![0].Name.Should().Be("Ordered mix");
        var playlistId = bridge.Playlists[0].Id;
        var first = await client.GetFromJsonAsync<JsonElement>($"/api/tracks?playlist={playlistId}&limit=1");
        first.GetProperty("total").GetInt32().Should().Be(2, "missing and duplicate identifiers do not produce rows");
        first.GetProperty("items")[0].GetProperty("title").GetString().Should().Be("Idol");
        var second = await client.GetFromJsonAsync<JsonElement>($"/api/tracks?playlist={playlistId}&offset=1&limit=1");
        second.GetProperty("items")[0].GetProperty("title").GetString().Should().Be("Exit");

        var favourites = await client.GetFromJsonAsync<JsonElement>("/api/tracks?favourites=true");
        favourites.GetProperty("total").GetInt32().Should().Be(1);
        favourites.GetProperty("items")[0].GetProperty("isFavourite").GetBoolean().Should().BeTrue();
        var filtered = await client.GetFromJsonAsync<JsonElement>($"/api/tracks?playlist={playlistId}&favourites=true&q=camellia");
        filtered.GetProperty("total").GetInt32().Should().Be(0);
        var empty = await client.GetFromJsonAsync<JsonElement>($"/api/tracks?playlist={bridge.Playlists[1].Id}");
        empty.GetProperty("total").GetInt32().Should().Be(0);
        (await client.GetAsync($"/api/tracks?playlist={Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var all = await client.GetFromJsonAsync<JsonElement>("/api/tracks");
        all.GetProperty("total").GetInt32().Should().Be(2, "existing unfiltered API remains compatible");
        var page = await client.GetStringAsync("/");
        page.Should().Contain("id=\"view\"").And.Contain("Favourites").And.Contain("/api/playlists");
    }

    [Fact]
    public async Task Server_ServesLibraryStateStreamingAndControls()
    {
        var audioPath = Path.Combine(Path.GetTempPath(), $"osu-server-test-{Guid.NewGuid():N}.mp3");
        await File.WriteAllBytesAsync(audioPath, Enumerable.Range(0, 1000).Select(static i => (byte)i).ToArray());
        var bridge = new FakeBridge(audioPath);
        await using var server = new MusicServer();
        try
        {
            await server.StartAsync(new MusicServerOptions { Port = 0, AllowRemoteConnections = false }, bridge);
            server.IsRunning.Should().BeTrue();
            server.Port.Should().BeGreaterThan(0);
            server.Urls.Should().ContainSingle().Which.Should().Be($"http://localhost:{server.Port}/");
            using var client = new HttpClient { BaseAddress = new Uri(server.Urls[0]) };

            var page = await client.GetStringAsync("/");
            page.Should().Contain("<title>osu! music player</title>");
            var overlay = await client.GetStringAsync("/overlay");
            overlay.Should().Contain("overlay");
            overlay.Should().Contain("/overlay-assets/overlay.css");
            using var overlayCss = await client.GetAsync("/overlay-assets/overlay.css");
            overlayCss.StatusCode.Should().Be(HttpStatusCode.OK);
            overlayCss.Content.Headers.ContentType!.MediaType.Should().Be("text/css");

            var list = await client.GetFromJsonAsync<JsonElement>("/api/tracks?q=camellia&limit=10");
            list.GetProperty("total").GetInt32().Should().Be(1);
            var item = list.GetProperty("items")[0];
            item.GetProperty("title").GetString().Should().Be("Exit");
            item.TryGetProperty("audioPath", out _).Should().BeFalse("file paths never leave the server");

            var state = await client.GetFromJsonAsync<JsonElement>("/api/state");
            state.GetProperty("isPlaying").GetBoolean().Should().BeFalse();

            (await client.PostAsync($"/api/play/{bridge.Tracks[0].Id}", null)).StatusCode.Should().Be(HttpStatusCode.OK);
            bridge.Played.Should().Equal(bridge.Tracks[0].Id);
            (await client.PostAsync($"/api/play/{Guid.NewGuid()}", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await client.PostAsync("/api/volume?value=0.25", null)).StatusCode.Should().Be(HttpStatusCode.OK);
            bridge.Volume.Should().Be(0.25);
            (await client.PostAsync("/api/seek?seconds=-1", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await client.PostAsync($"/api/favourite/{bridge.Tracks[1].Id}", null)).StatusCode.Should().Be(HttpStatusCode.OK);
            bridge.Favourited.Should().Equal(bridge.Tracks[1].Id);

            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/tracks/{bridge.Tracks[0].Id}/audio");
            request.Headers.Range = new RangeHeaderValue(100, 199);
            using var response = await client.SendAsync(request);
            response.StatusCode.Should().Be(HttpStatusCode.PartialContent);
            response.Content.Headers.ContentType!.MediaType.Should().Be("audio/mpeg");
            (await response.Content.ReadAsByteArrayAsync()).Should().HaveCount(100).And.StartWith(new byte[] { 100, 101, 102 });

            (await client.GetAsync($"/api/tracks/{bridge.Tracks[1].Id}/audio")).StatusCode.Should().Be(HttpStatusCode.NotFound, "the second track has no file");

            await server.StopAsync();
            server.IsRunning.Should().BeFalse();
        }
        finally
        {
            File.Delete(audioPath);
        }
    }

    [Fact]
    public async Task OverlayPage_ReadsEditsOnEachRequestAndFallsBackWhenMissing()
    {
        var root = Path.Combine(Path.GetTempPath(), $"osu-overlay-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "overlay.html");
        try
        {
            await File.WriteAllTextAsync(file, "<html>My overlay</html>");
            var page = (await MusicServer.overlayPage(root)).Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ContentHttpResult>().Subject;
            page.ResponseContent.Should().Be("<html>My overlay</html>");
            await File.WriteAllTextAsync(file, "<html>Edited overlay</html>");
            page = (await MusicServer.overlayPage(root)).Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ContentHttpResult>().Subject;
            page.ResponseContent.Should().Be("<html>Edited overlay</html>");
            File.Delete(file);
            page = (await MusicServer.overlayPage(root)).Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ContentHttpResult>().Subject;
            page.ResponseContent.Should().Contain("<title>osu! music player overlay</title>");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void OverlayFiles_ConfinesPathsAndAllowsOnlyWebAssets()
    {
        var root = Path.Combine(Path.GetTempPath(), $"osu-overlay-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "overlay.html"), "<html></html>");
        File.WriteAllText(Path.Combine(root, "overlay.css"), "body {}");
        try
        {
            OverlayFiles.TryResolve(root, "overlay.html").Should().Be(Path.Combine(root, "overlay.html"));
            OverlayFiles.TryResolve(root, "overlay.css").Should().Be(Path.Combine(root, "overlay.css"));
            OverlayFiles.TryResolve(root, "../secrets.txt").Should().BeNull();
            OverlayFiles.TryResolve(root, "sub/../../secrets.txt").Should().BeNull();
            OverlayFiles.TryResolve(root, "overlay.html/../secret.txt").Should().BeNull();
            OverlayFiles.TryResolve(root, "settings.json").Should().BeNull();
            OverlayFiles.ContentType("overlay.css").Should().Be("text/css");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MobileClient_UsesServerContract()
    {
        var bridge = new FakeBridge(Path.Combine(Path.GetTempPath(), "unused-mobile-test.mp3"));
        await using var server = new MusicServer();
        await server.StartAsync(new MusicServerOptions { Port = 0, AllowRemoteConnections = false }, bridge);
        using var httpClient = new HttpClient { BaseAddress = new Uri(server.Urls[0]) };
        var client = new MobileServerClient(httpClient);

        var page = await client.GetTracksAsync("camellia", limit: 10);
        page.Total.Should().Be(1);
        page.Items.Should().ContainSingle().Which.Id.Should().Be(bridge.Tracks[0].Id);
        (await client.GetStateAsync()).Volume.Should().Be(1);

        await client.PlayAsync(bridge.Tracks[0].Id);
        bridge.Played.Should().ContainSingle().Which.Should().Be(bridge.Tracks[0].Id);
        await client.SetVolumeAsync(0.25);
        bridge.Volume.Should().Be(0.25);
        client.GetAudioUri(bridge.Tracks[0].Id).AbsolutePath.Should().Be($"/api/tracks/{bridge.Tracks[0].Id:D}/audio");

        await client.SetFavouriteAsync(bridge.Tracks[0].Id, true);
        bridge.Tracks[0].IsFavourite.Should().BeTrue();
        var idsOnly = await client.GetFavouritesAsync(idsOnly: true);
        idsOnly.Ids.Should().BeEquivalentTo([bridge.Tracks[0].Id, bridge.Tracks[1].Id]);
        idsOnly.Tracks.Should().BeNull();

        var synced = await client.SyncFavouritesAsync([new MobileFavouriteChange(bridge.Tracks[1].Id, false)]);
        synced.Ids.Should().Equal(bridge.Tracks[0].Id);
        synced.Tracks.Should().ContainSingle().Which.Id.Should().Be(bridge.Tracks[0].Id);
    }

    [Fact]
    public async Task MobileClient_RejectsInvalidAddressesAndControlValues()
    {
        using var noAddress = new HttpClient();
        FluentActions.Invoking(() => new MobileServerClient(noAddress)).Should().Throw<ArgumentException>();

        using var httpClient = new HttpClient { BaseAddress = new Uri("http://localhost:5150/") };
        var client = new MobileServerClient(httpClient);
        using var pathAddress = new HttpClient { BaseAddress = new Uri("http://localhost:5150/remote/") };
        FluentActions.Invoking(() => new MobileServerClient(pathAddress)).Should().Throw<ArgumentException>();
        await FluentActions.Awaiting(() => client.SeekAsync(double.NaN)).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await FluentActions.Awaiting(() => client.SetVolumeAsync(1.5)).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await FluentActions.Awaiting(() => client.GetTracksAsync(offset: -1)).Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ContentTypes_AreSniffedForExtensionlessLazerFiles()
    {
        var ogg = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(ogg, "OggS...."u8.ToArray());
        var png = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(png, [0x89, (byte)'P', (byte)'N', (byte)'G', 0, 0]);
        try
        {
            MusicServer.audioContentType(ogg).Should().Be("audio/ogg");
            MusicServer.audioContentType("song.MP3").Should().Be("audio/mpeg");
            MusicServer.imageContentType(png).Should().Be("image/png");
            MusicServer.imageContentType("missing.jpg").Should().Be("image/jpeg");
        }
        finally
        {
            File.Delete(ogg);
            File.Delete(png);
        }
    }

    private sealed class FakeBridge : IPlayerBridge
    {
        public FakeBridge(string audioPath)
        {
            Tracks =
            [
                new ServerTrack(Guid.NewGuid(), "Exit", "Camellia", "Mapper", 200, 240, 123, false, "stable", false) { AudioPath = audioPath },
                new ServerTrack(Guid.NewGuid(), "Idol", "YOASOBI", "Mapper", 166, 213, null, true, "lazer", false),
            ];
        }

        public List<ServerTrack> Tracks { get; }
        public List<ServerPlaylist> Playlists { get; } = [];
        public List<Guid> Played { get; } = [];
        public List<Guid> Favourited { get; } = [];
        public double Volume { get; private set; } = 1;

        public Task<IReadOnlyList<ServerTrack>> GetTracksAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ServerTrack>>(Tracks);
        public Task<IReadOnlyList<ServerPlaylist>> GetPlaylistsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ServerPlaylist>>(Playlists);
        public Task<ServerTrack?> GetTrackAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Tracks.FirstOrDefault(track => track.Id == id));
        public Task<PlayerState> GetStateAsync(CancellationToken cancellationToken) => Task.FromResult(new PlayerState(null, false, 0, 0, Volume, "None", false, "Off", []));
        public Task<bool> PlayAsync(Guid id, CancellationToken cancellationToken) { var ok = Tracks.Any(track => track.Id == id); if (ok) { Played.Add(id); } return Task.FromResult(ok); }
        public Task TogglePlayAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PauseAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ResumeAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task NextAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PreviousAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SeekAsync(double seconds, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SetVolumeAsync(double volume, CancellationToken cancellationToken) { Volume = volume; return Task.CompletedTask; }
        public Task<bool> EnqueueAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Tracks.Any(track => track.Id == id));
        public Task<bool> ToggleFavouriteAsync(Guid id, CancellationToken cancellationToken)
        {
            var index = Tracks.FindIndex(track => track.Id == id);
            if (index < 0)
            {
                return Task.FromResult(false);
            }

            Favourited.Add(id);
            Tracks[index] = Tracks[index] with { IsFavourite = !Tracks[index].IsFavourite };
            return Task.FromResult(true);
        }

        public Task<bool> SetFavouriteAsync(Guid id, bool isFavourite, CancellationToken cancellationToken)
        {
            var index = Tracks.FindIndex(track => track.Id == id);
            if (index < 0)
            {
                return Task.FromResult(false);
            }

            Tracks[index] = Tracks[index] with { IsFavourite = isFavourite };
            return Task.FromResult(true);
        }

        public Task<int> SyncFavouritesAsync(IReadOnlyList<FavouriteChange> changes, CancellationToken cancellationToken)
        {
            var count = 0;
            foreach (var change in changes)
            {
                var index = Tracks.FindIndex(track => track.Id == change.Id);
                if (index >= 0)
                {
                    Tracks[index] = Tracks[index] with { IsFavourite = change.IsFavourite };
                    count++;
                }
            }

            return Task.FromResult(count);
        }
    }
}
