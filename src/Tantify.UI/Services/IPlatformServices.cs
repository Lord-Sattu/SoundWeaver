namespace Tantify.UI.Services;

public interface IPlatformServices
{
    bool IsDesktop { get; }
    Task<string?> PickFolderAsync(string title);
    void MinimizeWindow();
    void ToggleMaximizeWindow();
    void CloseWindow();
}

public sealed class NullPlatformServices : IPlatformServices
{
    public bool IsDesktop => false;
    public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    public void MinimizeWindow() { }
    public void ToggleMaximizeWindow() { }
    public void CloseWindow() { }
}
