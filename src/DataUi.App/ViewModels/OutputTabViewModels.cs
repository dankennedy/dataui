using System.Collections.ObjectModel;
using System.Globalization;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataUi.Core.Connections;
using DataUi.Core.Execution;
using DataUi.Core.Results;

namespace DataUi.App.ViewModels;

public abstract partial class OutputTabViewModel : ObservableObject
{
    [ObservableProperty]
    public partial string Header { get; protected set; } = string.Empty;
}

public sealed partial class MessagesTabViewModel : OutputTabViewModel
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

    [RelayCommand]
    private void Clear() => Messages.Clear();
}

/// <summary>A result set shown while it streams: <see cref="Sync"/> exposes newly fetched rows to the grid.</summary>
public sealed partial class ResultTabViewModel : OutputTabViewModel
{
    private readonly string title;

    /// <param name="title">The tab's name; "Result N" when null.</param>
    public ResultTabViewModel(ResultSet result, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        Result = result;
        this.title = title ?? string.Create(CultureInfo.CurrentCulture, $"Result {result.Index + 1}");
        UpdateHeader();
    }

    public ResultSet Result { get; }

    /// <summary>Rows the grid shows; catches up with the result's published rows on each <see cref="Sync"/>.</summary>
    [ObservableProperty]
    public partial int RowCount { get; private set; }

    /// <summary>UI thread only.</summary>
    public void Sync()
    {
        RowCount = Result.RowCount;
        UpdateHeader();
    }

    private void UpdateHeader()
    {
        var suffix = Result.IsComplete
            ? Result.HasMoreRows ? "+" : string.Empty
            : "…";
        Header = string.Create(CultureInfo.CurrentCulture, $"{title} ({RowCount:N0}{suffix})");
    }
}

/// <summary>The source of a view or routine, shown read-only (Alt+F1).</summary>
public sealed class DefinitionTabViewModel : OutputTabViewModel
{
    public DefinitionTabViewModel(string definition, DatabasePlatformKind platform)
    {
        Header = "Definition";
        Document = new TextDocument(definition);
        Platform = platform;
    }

    public TextDocument Document { get; }

    public DatabasePlatformKind Platform { get; }
}
