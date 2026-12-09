using Tantify.Core.Models;

namespace Tantify.UI.Services;

public interface IPlatformServices
{
    bool IsDesktop { get; }
    Task<string?> PickFolderAsync(string title);
    Task<string?> SaveDownloadToSharedFolderAsync(string tempFilePath, TantifyTrack track, string extension);
    Task<IReadOnlyList<TantifyTrack>> DiscoverSharedDownloadsAsync();
    Task ShareTrackAsync(TantifyTrack track);
    Task<bool> DeleteLocalAudioFileAsync(string? pathOrUri);
    void ApplyAppIconPreset(AppIconPreset preset);
    string? GetSystemAccentHex();
    event Action<string?>? SystemAccentChanged;
    void SetMiniPlayerMode(bool enabled);
    void MinimizeWindow();
    void ToggleMaximizeWindow();
    void CloseWindow();
}

public sealed class NullPlatformServices : IPlatformServices
{
    public bool IsDesktop => false;
    public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    public Task<string?> SaveDownloadToSharedFolderAsync(string tempFilePath, TantifyTrack track, string extension)
        => Task.FromResult<string?>(null);
    public Task<IReadOnlyList<TantifyTrack>> DiscoverSharedDownloadsAsync()
        => Task.FromResult<IReadOnlyList<TantifyTrack>>([]);
    public Task ShareTrackAsync(TantifyTrack track) => Task.CompletedTask;
    public Task<bool> DeleteLocalAudioFileAsync(string? pathOrUri) => Task.FromResult(false);
    public void ApplyAppIconPreset(AppIconPreset preset) { }
    public string? GetSystemAccentHex() => null;
    public event Action<string?>? SystemAccentChanged { add { } remove { } }
    public void SetMiniPlayerMode(bool enabled) { }
    public void MinimizeWindow() { }
    public void ToggleMaximizeWindow() { }
    public void CloseWindow() { }
}
