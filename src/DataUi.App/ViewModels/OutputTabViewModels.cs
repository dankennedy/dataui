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

/// <summary>A result set shown while it streams: <see cref="Sync"/> pulls newly fetched rows into the grid.</summary>
public sealed class ResultTabViewModel : OutputTabViewModel
{
    private readonly List<object?[]> pending = [];

    public ResultTabViewModel(ResultSet result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Result = result;
        UpdateHeader();
    }

    public ResultSet Result { get; }

    public StreamingRowCollection Rows { get; } = new();

    /// <summary>Moves rows fetched since the last call into <see cref="Rows"/>. UI thread only.</summary>
    public void Sync()
    {
        Result.CopyRowsFrom(Rows.Count, pending);
        Rows.AddRange(pending);
        pending.Clear();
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
