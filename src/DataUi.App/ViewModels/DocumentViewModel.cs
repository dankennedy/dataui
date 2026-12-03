using CommunityToolkit.Mvvm.ComponentModel;

namespace DataUi.App.ViewModels;

/// <summary>A tab in the work area: a query console or a relationship diagram.</summary>
public abstract class DocumentViewModel : ObservableObject, IAsyncDisposable
{
    public abstract string Header { get; }

    /// <summary>Consoles show the output pane below them; other documents use the full height.</summary>
    public virtual bool HasOutput => false;

    public virtual ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}
