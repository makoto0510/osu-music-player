using System.Text.Json;

namespace OsuMusicPlayer.Mobile.Core;

public interface IMobileFavouriteStore
{
    Task<MobileFavouriteStoreState> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(MobileFavouriteStoreState state, CancellationToken cancellationToken = default);
}

/// <summary>Persists synced favourite IDs and pending offline changes in a local JSON file.</summary>
public sealed class FileMobileFavouriteStore : IMobileFavouriteStore
{
    private readonly string filePath;
    private readonly SemaphoreSlim gate = new(1, 1);

    public FileMobileFavouriteStore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("A file path is required.", nameof(filePath));
        }

        this.filePath = filePath;
    }

    public async Task<MobileFavouriteStoreState> LoadAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(filePath))
            {
                return MobileFavouriteStoreState.Empty;
            }

            await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, true);
            return await JsonSerializer.DeserializeAsync(stream, MobileJsonContext.Default.MobileFavouriteStoreState, cancellationToken).ConfigureAwait(false)
                ?? MobileFavouriteStoreState.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return MobileFavouriteStoreState.Empty;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SaveAsync(MobileFavouriteStoreState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var partialPath = filePath + ".partial";
        try
        {
            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await using (var stream = new FileStream(partialPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, true))
            {
                await JsonSerializer.SerializeAsync(stream, state, MobileJsonContext.Default.MobileFavouriteStoreState, cancellationToken).ConfigureAwait(false);
            }

            File.Move(partialPath, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(partialPath))
            {
                File.Delete(partialPath);
            }

            gate.Release();
        }
    }
}
