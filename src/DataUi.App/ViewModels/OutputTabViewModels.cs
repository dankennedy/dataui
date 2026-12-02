using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DataUi.Core.Execution;
using DataUi.Core.Results;

namespace DataUi.App.ViewModels;

public abstract partial class OutputTabViewModel : ObservableObject
{
    [ObservableProperty]
    public partial string Header { get; protected set; } = string.Empty;
}

public sealed class MessagesTabViewModel : OutputTabViewModel
{
    // Bounded so a long-lived console cannot grow without limit.
    private const int MaxMessages = 5_000;

    public MessagesTabViewModel() => Header = "Messages";

    public ObservableCollection<ExecutionMessage> Messages { get; } = [];

    public void Add(ExecutionMessage message)
    {
        Messages.Add(message);
        while (Messages.Count > MaxMessages)
        {
            Messages.RemoveAt(0);
        }
    }
}

/// <summary>A result set shown while it streams: <see cref="Sync"/> exposes newly fetched rows to the grid.</summary>
public sealed class ResultTabViewModel : OutputTabViewModel
{
    public ResultTabViewModel(ResultSet result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Result = result;
        Rows = new ResultRowCollection(result);
        UpdateHeader();
    }

    public ResultSet Result { get; }

    public ResultRowCollection Rows { get; }

    /// <summary>UI thread only.</summary>
    public void Sync()
    {
        Rows.Refresh();
        UpdateHeader();
    }

    private void UpdateHeader()
    {
        var suffix = Result.IsComplete
            ? Result.HasMoreRows ? "+" : string.Empty
            : "…";
        Header = string.Create(CultureInfo.CurrentCulture, $"Result {Result.Index + 1} ({Rows.Count:N0}{suffix})");
    }
}
