using Avalonia.Controls;
using Avalonia.Threading;
using DataUi.App.ViewModels;
using DataUi.App.Views;
using DataUi.Core.Connections;

namespace DataUi.App.Services;

/// <summary>Shows dialogs as modal windows over the main window; safe to call from any thread.</summary>
public sealed class WindowDialogService(Func<Window?> owner) : IDialogService
{
    public Task<bool> EditConnectionAsync(ConnectionEditorViewModel editor) =>
        OnUiThread(async window => await new ConnectionEditorWindow { DataContext = editor }.ShowDialog<bool?>(window) == true);

    public Task<bool> ConfirmAsync(string title, string message, string confirmText) =>
        OnUiThread(async window => await PromptWindow.Confirmation(title, message, confirmText).ShowDialog<string?>(window) is not null);

    public Task<string?> PickFromHistoryAsync(HistorySearchViewModel search) =>
        OnUiThread(window => new HistoryWindow { DataContext = search }.ShowDialog<string?>(window));

    public Task<string?> PromptAsync(ConnectionProfile profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var target = profile.Host is null ? profile.Name : $"{profile.Username}@{profile.Host}";
        return OnUiThread(window => PromptWindow.Password("Password required", $"Password for {profile.Name} ({target})").ShowDialog<string?>(window));
    }

    private async Task<T> OnUiThread<T>(Func<Window, Task<T>> show)
    {
        return await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var window = owner() ?? throw new InvalidOperationException("No window is open to own the dialog.");
            return await show(window);
        });
    }
}
