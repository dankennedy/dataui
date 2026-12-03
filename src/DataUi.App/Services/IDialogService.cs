using DataUi.App.ViewModels;
using DataUi.Core.Connections;

namespace DataUi.App.Services;

/// <summary>Modal dialogs, behind an interface so view models stay testable without windows.</summary>
public interface IDialogService : IPasswordPrompt
{
    /// <summary>Shows the connection editor; true when the user saved.</summary>
    Task<bool> EditConnectionAsync(ConnectionEditorViewModel editor);

    Task<bool> ConfirmAsync(string title, string message, string confirmText);

    /// <summary>Asks where to save an image, suggesting a file name; the chosen local path, or null if cancelled.</summary>
    Task<string?> PickImageSavePathAsync(string suggestedFileName);

    Task CopyImageAsync(Avalonia.Media.Imaging.Bitmap image);

    /// <summary>Shows the restore dialog; true when a restore succeeded.</summary>
    Task<bool> ShowRestoreAsync(RestoreDialogViewModel restore);

    /// <summary>An Open picker for one file type; the chosen local path, or null if cancelled.</summary>
    Task<string?> PickOpenFileAsync(string title, string typeName, IReadOnlyList<string> patterns);

    /// <summary>Shows the export dialog; true when the user chose to export.</summary>
    Task<bool> ShowExportAsync(ExportDialogViewModel options);

    /// <summary>A Save As picker for one file type; the chosen local path, or null if cancelled.</summary>
    Task<string?> PickSavePathAsync(string title, string suggestedFileName, string typeName, string extension);

    Task CopyTextAsync(string text);

    /// <summary>Shows the query history search; the chosen SQL, or null if cancelled.</summary>
    Task<string?> PickFromHistoryAsync(HistorySearchViewModel search);
}
