using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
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

    public Task<string?> PickImageSavePathAsync(string suggestedFileName) =>
        OnUiThread(async window =>
        {
            var file = await window.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
            {
                Title = "Save diagram image",
                SuggestedFileName = suggestedFileName,
                DefaultExtension = "png",
                FileTypeChoices = [new Avalonia.Platform.Storage.FilePickerFileType("PNG image") { Patterns = ["*.png"] }],
            });
            return file?.TryGetLocalPath();
        });

    public Task<bool> ShowRestoreAsync(RestoreDialogViewModel restore) =>
        OnUiThread(async window => await new RestoreWindow { DataContext = restore }.ShowDialog<bool?>(window) == true);

    public Task<string?> PickOpenFileAsync(string title, string typeName, IReadOnlyList<string> patterns) =>
        OnUiThread(async window =>
        {
            var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(typeName) { Patterns = [.. patterns] }, FilePickerFileTypes.All],
            });
            return files.Count == 0 ? null : files[0].TryGetLocalPath();
        });

    public Task<bool> ShowExportAsync(ExportDialogViewModel options) =>
        OnUiThread(async window => await new ExportWindow { DataContext = options }.ShowDialog<bool?>(window) == true);

    public Task<string?> PickSavePathAsync(string title, string suggestedFileName, string typeName, string extension) =>
        OnUiThread(async window =>
        {
            var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title,
                SuggestedFileName = suggestedFileName,
                DefaultExtension = extension.TrimStart('.'),
                FileTypeChoices = [new FilePickerFileType(typeName) { Patterns = [$"*{extension}"] }],
            });
            return file?.TryGetLocalPath();
        });

    public Task CopyImageAsync(Avalonia.Media.Imaging.Bitmap image) =>
        OnUiThread(async window =>
        {
            if (window.Clipboard is { } clipboard)
            {
                await clipboard.SetBitmapAsync(image);
            }

            return true;
        });

    public Task CopyTextAsync(string text) =>
        OnUiThread(async window =>
        {
            if (window.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text);
            }

            return true;
        });

    public Task<string?> PromptAsync(ConnectionProfile profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var target = profile.Host is null ? string.Empty : $" ({profile.Username}@{profile.Host})";
        var secret = profile.Authentication.SecretName() ?? "password";
        var name = char.ToUpperInvariant(secret[0]) + secret[1..];
        return OnUiThread(window => PromptWindow.Password($"{name} required", $"{name} for {profile.Name}{target}").ShowDialog<string?>(window));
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
