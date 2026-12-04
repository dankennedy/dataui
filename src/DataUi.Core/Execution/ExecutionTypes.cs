using System.Globalization;
using DataUi.Core.Results;

namespace DataUi.Core.Execution;

public enum MessageSeverity
{
    Info,
    Warning,
    Error,
}

public sealed record ExecutionMessage(DateTimeOffset Timestamp, MessageSeverity Severity, string Text)
{
    public static ExecutionMessage Info(string text) => new(DateTimeOffset.Now, MessageSeverity.Info, text);

    public static ExecutionMessage Warning(string text) => new(DateTimeOffset.Now, MessageSeverity.Warning, text);

    public static ExecutionMessage Error(string text) => new(DateTimeOffset.Now, MessageSeverity.Error, text);

    public string TimestampText => Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.CurrentCulture);
}

/// <param name="RowLimit">Maximum rows fetched per result set; null fetches all.</param>
public sealed record ExecutionOptions(int? RowLimit)
{
    public const int DefaultRowLimit = 500;

    public static ExecutionOptions Default { get; } = new(DefaultRowLimit);
}

public enum ExecutionStatus
{
    Succeeded = 1,
    Failed = 2,
    Cancelled = 3,

    /// <summary>Recorded in history when the run starts; still running, or the app stopped first.</summary>
    Running = 4,
}

public sealed record ExecutionResult(
    ExecutionStatus Status,
    IReadOnlyList<ResultSet> ResultSets,
    TimeSpan Duration,
    long RowsFetched,
    string? ErrorMessage,
    string? DatabaseAfter);

/// <summary>A captured plan with the context gathered for it; <see cref="Plan"/> is null unless it succeeded.</summary>
/// <param name="Warning">An error the server reported while some statements still produced plans.</param>
public sealed record PlanCaptureResult(
    ExecutionStatus Status,
    Plans.ExecutionPlan? Plan,
    IReadOnlyList<Plans.PlanTableContext> Tables,
    TimeSpan Duration,
    string? Warning);

public sealed record QueryHistoryEntry(
    Guid ConnectionId,
    string? Database,
    string Sql,
    DateTimeOffset StartedAt,
    TimeSpan Duration,
    long RowsFetched,
    ExecutionStatus Status,
    string? ErrorMessage)
{
    public long Id { get; init; }
}
