using System.Text.Json.Serialization;

namespace OsuMusicPlayer.Mobile.Core;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MobileTrackPage))]
[JsonSerializable(typeof(MobilePlayerState))]
[JsonSerializable(typeof(MobileTrack))]
[JsonSerializable(typeof(MobileFavouriteChange))]
[JsonSerializable(typeof(MobileFavouriteSyncRequest))]
[JsonSerializable(typeof(MobileFavouriteSnapshot))]
[JsonSerializable(typeof(MobileFavouriteStoreState))]
public partial class MobileJsonContext : JsonSerializerContext;
