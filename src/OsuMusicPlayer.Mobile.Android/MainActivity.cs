using Android.App;
using Android.Content.PM;
using Android.OS;
using Avalonia.Android;
using OsuMusicPlayer.Mobile.Core;

namespace OsuMusicPlayer.Mobile.Android;

[Activity(
    Label = "osu! ミュージックプレーヤー",
    Theme = "@style/MobileTheme.NoActionBar",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public sealed class MainActivity : AvaloniaMainActivity<global::OsuMusicPlayer.Mobile.App.App>
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        var context = ApplicationContext ?? this;
        var filesDirectory = context.FilesDir?.AbsolutePath;
        global::OsuMusicPlayer.Mobile.App.App.AudioServiceFactory = () => new AndroidMobileAudioService(context);
        if (!string.IsNullOrWhiteSpace(filesDirectory))
        {
            var favouritesPath = Path.Combine(filesDirectory, "favourites.json");
            global::OsuMusicPlayer.Mobile.App.App.FavouriteStoreFactory = () => new FileMobileFavouriteStore(favouritesPath);
        }

        base.OnCreate(savedInstanceState);
    }
}
