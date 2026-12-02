using DataUi.App.ViewModels;
using DataUi.Core.Connections;

namespace DataUi.App.Services;

/// <summary>Modal dialogs, behind an interface so view models stay testable without windows.</summary>
public interface IDialogService : IPasswordPrompt
{
    /// <summary>Shows the connection editor; true when the user saved.</summary>
    Task<bool> EditConnectionAsync(ConnectionEditorViewModel editor);

    Task<bool> ConfirmAsync(string title, string message, string confirmText);
}
