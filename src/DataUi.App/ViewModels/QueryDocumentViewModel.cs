using System.Collections.ObjectModel;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataUi.App.Services;
using DataUi.App.Views.Highlighting;
using DataUi.Core.Connections;
using DataUi.Core.Help;
using DataUi.Core.Execution;
using DataUi.Core.Formatting;
using DataUi.Core.Plans;
using DataUi.Core.Results;

namespace DataUi.App.ViewModels;

/// <summary>A console ran DDL; the explorer and cache for these databases may be stale.</summary>
public sealed class SchemaChangedEventArgs(ConnectionProfile connection, IReadOnlyList<string> databases, bool databaseListChanged) : EventArgs
{
    public ConnectionProfile Connection { get; } = connection;

    public IReadOnlyList<string> Databases { get; } = databases;

    public bool DatabaseListChanged { get; } = databaseListChanged;
}

public sealed record RowLimitOption(string Label, int? Limit)
{
    public static IReadOnlyList<RowLimitOption> All { get; } =
    [
        new("500 rows", ExecutionOptions.DefaultRowLimit),
        new("1,000 rows", 1_000),
        new("10,000 rows", 10_000),
        new("100,000 rows", 100_000),
        new("All rows", null),
    ];
}

/// <summary>
/// One query console: its SQL, its connection (fixed for the console's life) and database, its own
/// database session (decision 0008), and the messages and results of its runs.
/// </summary>
public sealed partial class QueryDocumentViewModel : DocumentViewModel
{
    private static readonly TimeSpan StreamInterval = TimeSpan.FromMilliseconds(100);

    private readonly AppServices services;
    private readonly IDialogService dialogs;
    private DatabaseSession? session;
    private CancellationTokenSource? executionCancellation;
    private bool suppressDatabaseChange;

    public QueryDocumentViewModel(
        string title, AppServices services, IDialogService dialogs, ConnectionProfile connection, string? database, string? text = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Title = title;
        this.services = services;
        this.dialogs = dialogs;
        Connection = connection;
        Document = new TextDocument(text ?? string.Empty);
        OutputTabs = [Messages];
        SelectedOutputTab = Messages;
        SelectedRowLimit = RowLimitOption.All[0];
        DatabasesLoaded = LoadDatabasesAsync(database ?? connection.Database);
    }

    public string Title { get; }

    public override string Header => $"{Title} [{Connection.Name}]";

    public override bool HasOutput => true;

    public ConnectionProfile Connection { get; }

    public PlatformIcon ConnectionIcon => PlatformIcon.For(Connection);

    /// <summary>
    /// Held here rather than in the view so text and undo history survive the editor view being
    /// recreated when the user switches console tabs.
    /// </summary>
    public TextDocument Document { get; }

    public ObservableCollection<string> Databases { get; } = [];

    public MessagesTabViewModel Messages { get; } = new();

    public ObservableCollection<OutputTabViewModel> OutputTabs { get; }

    [ObservableProperty]
    public partial string? SelectedDatabase { get; set; }

    [ObservableProperty]
    public partial RowLimitOption SelectedRowLimit { get; set; }

    [ObservableProperty]
    public partial OutputTabViewModel? SelectedOutputTab { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand), nameof(ExecuteCommand), nameof(ExportCommand), nameof(ExplainEstimatedCommand), nameof(ExplainActualCommand))]
    public partial bool IsExecuting { get; private set; }

    /// <summary>Whether the syntax help panel is open beside the editor (F1).</summary>
    [ObservableProperty]
    public partial bool IsHelpOpen { get; set; }

    /// <summary>The documentation page the help panel shows.</summary>
    [ObservableProperty]
    public partial HelpTopic? HelpTopic { get; private set; }

    [RelayCommand]
    private void CloseHelp() => IsHelpOpen = false;

    /// <summary>
    /// Points the help at the keyword around <paramref name="caret"/> in <paramref name="text"/>; leaves
    /// the current page when nothing there is documented.
    /// </summary>
    public void ShowHelpAt(string text, int caret)
    {
        var platform = Connection.Platform;
        Show(SyntaxHelp.For(platform).Find(text, caret, HelpContext, word => SqlGrammars.IsKnownWord(platform, word)));
    }

    /// <summary>Points the help at a selected phrase rather than the word at the caret.</summary>
    public void ShowHelpForSelection(string selection)
    {
        var platform = Connection.Platform;
        Show(SyntaxHelp.For(platform).FindSelection(selection, HelpContext, word => SqlGrammars.IsKnownWord(platform, word)));
    }

    private HelpContext HelpContext => new(session?.ServerVersion, PlatformIcon.IsAzureSql(Connection.Host));

    private void Show(HelpTopic? topic)
    {
        if (topic is not null && topic.Url != HelpTopic?.Url)
        {
            HelpTopic = topic;
        }
    }

    /// <summary>
    /// The current database's schema for completion, from memory or the local cache (introspected
    /// once if never loaded); null without a database or if it cannot be loaded.
    /// </summary>
    public async Task<DataUi.Core.Schema.DatabaseSchema?> GetCompletionSchemaAsync()
    {
        if ((session?.Database ?? SelectedDatabase) is not { } database)
        {
            return null;
        }

        try
        {
            return await Task.Run(() => services.Schema.GetSchemaAsync(Connection, database, refresh: false, CancellationToken.None));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Completion is a convenience; a schema that cannot load just offers nothing.
            return null;
        }
    }

    public bool PlatformHasSchemas => services.Platforms.Get(Connection.Platform).HasSchemas;

    /// <summary>Completes when the connection's databases have been listed.</summary>
    public Task DatabasesLoaded { get; }

    /// <summary>Raised to put text at the editor's caret; the view handles it, as only it knows the caret.</summary>
    public event EventHandler<string>? InsertRequested;

    /// <summary>Inserts <paramref name="text"/> unchanged (line endings included) at the caret, or at the end with no editor.</summary>
    public void InsertText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (InsertRequested is { } handler)
        {
            handler(this, text);
        }
        else
        {
            Document.Insert(Document.TextLength, text);
        }
    }

    /// <summary>Raised after a run whose SQL contains DDL, whether or not every statement succeeded.</summary>
    public event EventHandler<SchemaChangedEventArgs>? SchemaChanged;

    [RelayCommand(CanExecute = nameof(CanExecute))]
    private async Task ExecuteAsync(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        executionCancellation = cancellation;
        IsExecuting = true;
        RemoveResultTabs();
        SelectedOutputTab = Messages;

        // Rows stream into the visible grid on a UI timer while the reader thread keeps fetching.
        var streamTimer = new DispatcherTimer(StreamInterval, DispatcherPriority.Background, (_, _) => SyncResultTabs());
        streamTimer.Start();
        try
        {
            session ??= new DatabaseSession(Connection, SelectedDatabase, services.Connections, services.Store);
            Messages.Add(ExecutionMessage.Info($"{Connection.Name}{(session.Database is null ? string.Empty : $".{session.Database}")}> {Summarise(sql)}"));

            var currentSession = session;
            var databaseBefore = session.Database;
            var options = new ExecutionOptions(SelectedRowLimit.Limit);
            var result = await Task.Run(
                () => currentSession.ExecuteAsync(
                    sql,
                    options,
                    message => Dispatcher.UIThread.Post(() => Messages.Add(message)),
                    cancellation.Token,
                    resultSet => Dispatcher.UIThread.Post(() => AddResultTab(resultSet))),
                CancellationToken.None);

            // Let queued messages and result tabs land before the summary.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            streamTimer.Stop();
            SyncResultTabs();
            Messages.Add(ExecutionMessage.Info($"{result.Status} in {result.Duration.TotalMilliseconds:N0} ms."));
            if (result.Status != ExecutionStatus.Succeeded || result.ResultSets.Count == 0)
            {
                SelectedOutputTab = Messages;
            }

            SyncDatabase(result.DatabaseAfter);
            if (SchemaChanges.Detect(sql) is { } change)
            {
                string[] databases = [.. new[] { databaseBefore, result.DatabaseAfter }.OfType<string>().Distinct(StringComparer.Ordinal)];
                SchemaChanged?.Invoke(this, new SchemaChangedEventArgs(Connection, databases, change.DatabaseListChanged));
            }
        }
        finally
        {
            streamTimer.Stop();
            executionCancellation = null;
            IsExecuting = false;
        }
    }

    private bool CanExecute(string? sql) => !IsExecuting;

    public PlanSupport PlanSupport => services.Platforms.Get(Connection.Platform).PlanSupport;

    public bool SupportsEstimatedPlan => PlanSupport.HasFlag(PlanSupport.Estimated);

    public bool SupportsActualPlan => PlanSupport.HasFlag(PlanSupport.Actual);

    /// <summary>Shows the plan the optimiser would use, without running anything (Ctrl+L).</summary>
    [RelayCommand(CanExecute = nameof(CanExecute))]
    private Task ExplainEstimatedAsync(string? sql) => ExplainAsync(sql, PlanMode.Estimated);

    /// <summary>Runs the SQL and shows the plan with what really happened (Ctrl+Shift+L).</summary>
    [RelayCommand(CanExecute = nameof(CanExecute))]
    private Task ExplainActualAsync(string? sql) => ExplainAsync(sql, PlanMode.Actual);

    private async Task ExplainAsync(string? sql, PlanMode mode)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return;
        }

        var wanted = mode == PlanMode.Actual ? PlanSupport.Actual : PlanSupport.Estimated;
        if (!PlanSupport.HasFlag(wanted))
        {
            Messages.Add(ExecutionMessage.Warning($"{services.Platforms.Get(Connection.Platform).DisplayName} has no {mode.ToString().ToLowerInvariant()} plans."));
            SelectedOutputTab = Messages;
            return;
        }

        // An actual plan runs the statements for real, so ask before anything that writes.
        if (mode == PlanMode.Actual
            && SqlStatements.Split(sql, Connection.Platform).FirstOrDefault(statement => SqlStatements.ChangesData(statement, Connection.Platform)) is { } writing
            && !await dialogs.ConfirmAsync(
                "Run to get the actual plan?",
                $"Getting the actual plan runs the SQL, and it changes data or schema:\n\n{Summarise(writing)}\n\nRun it?",
                "Run"))
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        executionCancellation = cancellation;
        IsExecuting = true;
        RemovePlanTabs();
        SelectedOutputTab = Messages;
        try
        {
            session ??= new DatabaseSession(Connection, SelectedDatabase, services.Connections, services.Store);
            var label = mode == PlanMode.Actual ? "actual plan" : "estimated plan";
            Messages.Add(ExecutionMessage.Info($"{Connection.Name}{(session.Database is null ? string.Empty : $".{session.Database}")}> {label} of {Summarise(sql)}"));
            var schema = await GetCompletionSchemaAsync();
            var currentSession = session;
            var databaseBefore = session.Database;
            var result = await Task.Run(
                () => currentSession.ExplainAsync(sql, mode, schema, message => Dispatcher.UIThread.Post(() => Messages.Add(message)), cancellation.Token),
                CancellationToken.None);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

            if (result.Plan is { } plan)
            {
                var statistics = result.Tables.Select(table => table.Statistics).OfType<TableStatistics>().ToList();
                var findings = await Task.Run(() => PlanAnalyzer.Analyse(plan, statistics));
                var platform = services.Platforms.Get(Connection.Platform).DisplayName;
                var source = new PlanSource(platform, session.ServerVersion, session.Database, DateTimeOffset.Now);
                var planLabel = $"{Header} at {source.CapturedAt.ToLocalTime():HH:mm:ss}: {Summarise(sql, 80)}";
                var tab = new PlanTabViewModel(plan, findings, result.Tables, source, dialogs, services.PlanBaseline, planLabel);
                OutputTabs.Add(tab);
                SelectedOutputTab = tab;
                Messages.Add(ExecutionMessage.Info($"Plan captured in {result.Duration.TotalMilliseconds:N0} ms: {tab.Summary}"));
            }
            else
            {
                Messages.Add(ExecutionMessage.Info($"{result.Status} in {result.Duration.TotalMilliseconds:N0} ms."));
            }

            SyncDatabase(session.Database);
            if (mode == PlanMode.Actual && SchemaChanges.Detect(sql) is { } change)
            {
                string[] databases = [.. new[] { databaseBefore, session.Database }.OfType<string>().Distinct(StringComparer.Ordinal)];
                SchemaChanged?.Invoke(this, new SchemaChangedEventArgs(Connection, databases, change.DatabaseListChanged));
            }
        }
        finally
        {
            executionCancellation = null;
            IsExecuting = false;
        }
    }

    private void RemovePlanTabs()
    {
        for (var index = OutputTabs.Count - 1; index >= 0; index--)
        {
            if (OutputTabs[index] is PlanTabViewModel plan)
            {
                plan.Detach();
                OutputTabs.RemoveAt(index);
            }
        }
    }

    /// <summary>Rows written by the running export, then its total; shown beside the progress bar.</summary>
    [ObservableProperty]
    public partial string? ExportStatus { get; private set; }

    /// <summary>Raised by Ctrl+E with the SQL to export; the main window asks where and how.</summary>
    public event EventHandler<string>? ExportRequested;

    [RelayCommand(CanExecute = nameof(CanExecute))]
    private void Export(string? sql)
    {
        if (!string.IsNullOrWhiteSpace(sql))
        {
            ExportRequested?.Invoke(this, sql);
        }
    }

    /// <summary>Runs <paramref name="sql"/> and writes every row to <paramref name="path"/>, with no row limit.</summary>
    public async Task RunExportAsync(string sql, string path, Core.Export.ExportOptions options)
    {
        using var cancellation = new CancellationTokenSource();
        executionCancellation = cancellation;
        IsExecuting = true;
        SelectedOutputTab = Messages;

        // The reader thread counts rows; the UI shows the latest count a few times a second.
        long written = 0;
        ExportStatus = "Exporting…";
        var progressTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) =>
            ExportStatus = $"Exported {Interlocked.Read(ref written):N0} rows…");
        progressTimer.Start();
        try
        {
            session ??= new DatabaseSession(Connection, SelectedDatabase, services.Connections, services.Store);
            Messages.Add(ExecutionMessage.Info($"{Connection.Name}{(session.Database is null ? string.Empty : $".{session.Database}")}> export {Summarise(sql)}"));
            var currentSession = session;
            var result = await Task.Run(
                () => currentSession.ExportAsync(
                    sql, path, options, message => Dispatcher.UIThread.Post(() => Messages.Add(message)), cancellation.Token,
                    rows => Interlocked.Exchange(ref written, rows)),
                CancellationToken.None);
            progressTimer.Stop();
            ExportStatus = result.Status == ExecutionStatus.Succeeded
                ? $"Exported {result.RowsFetched:N0} rows"
                : $"Export {result.Status.ToString().ToLowerInvariant()} after {result.RowsFetched:N0} rows";
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Messages.Add(result.Status == ExecutionStatus.Succeeded
                ? ExecutionMessage.Info($"Exported {result.RowsFetched:N0} rows in {result.Duration.TotalMilliseconds:N0} ms.")
                : ExecutionMessage.Info($"Export {result.Status} in {result.Duration.TotalMilliseconds:N0} ms after {result.RowsFetched:N0} rows."));
            SyncDatabase(result.DatabaseAfter);
        }
        finally
        {
            progressTimer.Stop();
            executionCancellation = null;
            IsExecuting = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsExecuting))]
    private void Cancel()
    {
        if (executionCancellation is not { IsCancellationRequested: false } cancellation)
        {
            return;
        }

        Messages.Add(ExecutionMessage.Warning("Cancelling…"));

        // Drivers cancel from the token's callbacks and may wait on the server to acknowledge
        // (SqlClient does), which would freeze the window if run on the UI thread.
        _ = Task.Run(() =>
        {
            try
            {
                cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The run finished while the request was on its way.
            }
        });
    }

    public override async ValueTask DisposeAsync()
    {
        executionCancellation?.Cancel();
        RemovePlanTabs();
        if (session is not null)
        {
            await session.DisposeAsync();
            session = null;
        }

        await base.DisposeAsync();
    }

    partial void OnSelectedDatabaseChanged(string? value)
    {
        if (suppressDatabaseChange || value is null || session is null || string.Equals(session.Database, value, StringComparison.Ordinal))
        {
            return;
        }

        var current = session;
        _ = Task.Run(() => current.ChangeDatabaseAsync(value, message => Dispatcher.UIThread.Post(() => Messages.Add(message)), CancellationToken.None));
    }

    /// <summary>Re-reads the database list from the cache, keeping the selected database.</summary>
    public Task ReloadDatabasesAsync() => LoadDatabasesAsync(SelectedDatabase);

    private async Task LoadDatabasesAsync(string? preferred)
    {
        suppressDatabaseChange = true;
        try
        {
            var list = await Task.Run(() => services.Schema.GetDatabasesAsync(Connection, refresh: false, CancellationToken.None));
            Databases.Clear();
            foreach (var name in list.Databases)
            {
                Databases.Add(name);
            }

            SelectedDatabase = preferred is not null && Databases.Contains(preferred, StringComparer.OrdinalIgnoreCase)
                ? Databases.First(name => string.Equals(name, preferred, StringComparison.OrdinalIgnoreCase))
                : preferred ?? Databases.FirstOrDefault();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Messages.Add(ExecutionMessage.Error($"Could not list databases: {exception.Message}"));
            SelectedDatabase = preferred;
        }
        finally
        {
            suppressDatabaseChange = false;
        }
    }

    private void RemoveResultTabs()
    {
        for (var index = OutputTabs.Count - 1; index >= 0; index--)
        {
            if (OutputTabs[index] is ResultTabViewModel)
            {
                OutputTabs.RemoveAt(index);
            }
        }
    }

    // The first result is shown as soon as it starts, so rows are visible while they stream.
    private void AddResultTab(ResultSet resultSet)
    {
        var tab = new ResultTabViewModel(resultSet);
        OutputTabs.Add(tab);
        if (resultSet.Index == 0)
        {
            SelectedOutputTab = tab;
        }
    }

    private void SyncResultTabs()
    {
        foreach (var tab in OutputTabs)
        {
            if (tab is ResultTabViewModel result)
            {
                result.Sync();
            }
        }
    }

    private void SyncDatabase(string? database)
    {
        if (database is null || string.Equals(database, SelectedDatabase, StringComparison.Ordinal))
        {
            return;
        }

        suppressDatabaseChange = true;
        try
        {
            if (!Databases.Contains(database))
            {
                Databases.Add(database);
            }

            SelectedDatabase = database;
        }
        finally
        {
            suppressDatabaseChange = false;
        }
    }

    private static string Summarise(string sql, int length = 200)
    {
        var singleLine = string.Join(' ', sql.Split((char[])['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return singleLine.Length <= length ? singleLine : string.Concat(singleLine.AsSpan(0, length), "…");
    }
}
