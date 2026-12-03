using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DataUi.Core.Execution;
using DataUi.Storage;

namespace DataUi.App.ViewModels;

/// <summary>One row of the history search.</summary>
public sealed class HistoryItemViewModel(HistorySearchResult result)
{
    private const int PreviewLength = 300;

    public QueryHistoryEntry Entry { get; } = result.Entry;

    public string Sql => Entry.Sql;

    public string When => Entry.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);

    public string Connection => (result.ConnectionName ?? "(deleted connection)") + (Entry.Database is null ? string.Empty : $" · {Entry.Database}");

    /// <summary>The SQL on one line, for the list; the full text shows in the preview.</summary>
    public string Preview
    {
        get
        {
            var oneLine = string.Join(' ', Sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return oneLine.Length > PreviewLength ? string.Concat(oneLine.AsSpan(0, PreviewLength), "…") : oneLine;
        }
    }

    public bool Failed => Entry.Status is ExecutionStatus.Failed or ExecutionStatus.Cancelled;
}

/// <summary>
/// Searches query history (Ctrl+H): newest first, filtered by text and a date range that starts at
/// the last month. The chosen entry's SQL goes into the current console unchanged.
/// </summary>
public sealed partial class HistorySearchViewModel : ObservableObject
{
    public const int MaxResults = 500;
    private static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(150);

    private readonly LocalStore store;
    private int searchVersion;

    private readonly IReadOnlyCollection<Guid>? connectionIds;

    /// <param name="connectionIds">The connections whose history is searched; all when null.</param>
    public HistorySearchViewModel(LocalStore store, IReadOnlyCollection<Guid>? connectionIds = null, TimeProvider? timeProvider = null)
    {
        this.store = store;
        this.connectionIds = connectionIds;
        var today = (timeProvider ?? TimeProvider.System).GetLocalNow().Date;
        FromDate = today.AddMonths(-1);
        ToDate = today;
        Searched = SearchAsync(TimeSpan.Zero);
    }

    public ObservableCollection<HistoryItemViewModel> Items { get; } = [];

    [ObservableProperty]
    public partial string? SearchText { get; set; }

    [ObservableProperty]
    public partial DateTime? FromDate { get; set; }

    [ObservableProperty]
    public partial DateTime? ToDate { get; set; }

    [ObservableProperty]
    public partial HistoryItemViewModel? SelectedItem { get; set; }

    [ObservableProperty]
    public partial string Summary { get; private set; } = string.Empty;

    /// <summary>The latest search; completes when its results are in <see cref="Items"/>.</summary>
    public Task Searched { get; private set; }

    partial void OnSearchTextChanged(string? value) => Searched = SearchAsync(SearchDelay);

    partial void OnFromDateChanged(DateTime? value) => Searched = SearchAsync(TimeSpan.Zero);

    partial void OnToDateChanged(DateTime? value) => Searched = SearchAsync(TimeSpan.Zero);

    private async Task SearchAsync(TimeSpan delay)
    {
        // A newer search (typing continues) supersedes this one; only the latest updates the list.
        var version = ++searchVersion;
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay);
        }

        if (version != searchVersion)
        {
            return;
        }

        // Whole local days: from the start of the From day to the end of the To day.
        var from = FromDate is { } fromDay ? new DateTimeOffset(fromDay.Date, TimeZoneInfo.Local.GetUtcOffset(fromDay.Date)) : DateTimeOffset.MinValue;
        var to = ToDate is { } toDay ? new DateTimeOffset(toDay.Date.AddDays(1), TimeZoneInfo.Local.GetUtcOffset(toDay.Date.AddDays(1))) : DateTimeOffset.MaxValue;
        var text = SearchText;
        var results = await Task.Run(() => store.SearchHistoryAsync(text, from, to, MaxResults, connectionIds));
        if (version != searchVersion)
        {
            return;
        }

        Items.Clear();
        foreach (var result in results)
        {
            Items.Add(new HistoryItemViewModel(result));
        }

        SelectedItem = Items.FirstOrDefault();
        Summary = results.Count switch
        {
            0 => "No queries match.",
            1 => "1 query",
            >= MaxResults => $"The latest {MaxResults:N0} matching queries",
            _ => $"{results.Count:N0} queries",
        };
    }
}
