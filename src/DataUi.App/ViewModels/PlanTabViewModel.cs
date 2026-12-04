using System.Globalization;
using System.Text;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataUi.App.Services;
using DataUi.Core.Plans;

namespace DataUi.App.ViewModels;

/// <summary>A finding from the plan checks, linked to the operator it is about.</summary>
public sealed record PlanFindingViewModel(PlanFinding Finding, string Location)
{
    public string SeverityText => Finding.Severity.ToString();

    public string Title => Finding.Title;

    public string Detail => Finding.Detail;
}

/// <summary>A figure in the comparison with the baseline.</summary>
public sealed record PlanMetricViewModel(MetricChange Metric)
{
    public string Name => Metric.Name;

    public string Before => PlanComparison.Format(Metric.Before);

    public string After => PlanComparison.Format(Metric.After);

    public string Change => PlanReport.ChangeText(Metric);

    public PlanVerdict Verdict => Metric.Verdict;
}

/// <summary>One line of the operator table: a statement heading or an operator, indented by depth.</summary>
public sealed class PlanRowViewModel
{
    private const double IndentPerLevel = 14;

    private PlanRowViewModel(int statementIndex, string label)
    {
        StatementIndex = statementIndex;
        Label = label;
    }

    public int StatementIndex { get; }

    public PlanNode? Node { get; private init; }

    public bool IsStatement => Node is null;

    public string Label { get; }

    public Thickness Indent { get; private init; }

    /// <summary>The operator's own share of its statement's estimated cost, 0 to 1.</summary>
    public double CostShare { get; private init; }

    public string? CostText { get; private init; }

    public string? EstimatedRowsText { get; private init; }

    public string? ActualRowsText { get; private init; }

    public string? ExecutionsText { get; private init; }

    public string? TimeText { get; private init; }

    public bool HasWarnings { get; private init; }

    /// <summary>Everything known about the operator, for the details pane and tooltip.</summary>
    public string Details { get; private init; } = string.Empty;

    /// <summary>Costly or warned operators stand out so the eye goes to them first.</summary>
    public bool IsHot => HasWarnings || CostShare >= 0.25;

    public static PlanRowViewModel ForStatement(int index, PlanStatement statement, int statementCount)
    {
        ArgumentNullException.ThrowIfNull(statement);
        var text = string.Join(' ', statement.Text.Split((char[])['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var prefix = statementCount > 1 ? $"Statement {index + 1}: " : string.Empty;
        var details = new StringBuilder(statement.Text);
        AppendLine(details, statement.TotalCost is { } cost ? Format($"Estimated cost: {cost:G4}") : null);
        AppendLine(details, statement.PlanningTimeMs is { } planning ? Format($"Planning: {planning:N1} ms") : null);
        AppendLine(details, statement.ExecutionTimeMs is { } execution ? Format($"Execution: {execution:N1} ms") : null);
        foreach (var parameter in statement.Parameters)
        {
            AppendLine(details, $"Parameter {parameter.Name}: compiled {parameter.CompiledValue ?? "?"}, run with {parameter.RuntimeValue ?? "?"}");
        }

        foreach (var property in statement.Properties)
        {
            AppendLine(details, $"{property.Key}: {property.Value}");
        }

        return new PlanRowViewModel(index, prefix + (text.Length > 160 ? string.Concat(text.AsSpan(0, 160), "…") : text))
        {
            TimeText = statement.ExecutionTimeMs is { } time ? Format($"{time:N1} ms") : null,
            Details = details.ToString(),
        };
    }

    public static PlanRowViewModel ForNode(int statementIndex, PlanNode node, int depth, double? statementCost)
    {
        ArgumentNullException.ThrowIfNull(node);
        var share = statementCost is > 0 && node.OwnCost is { } own ? own / statementCost.Value : 0;
        var label = node.Detail is null ? PlanAnalyzer.Describe(node) : $"{PlanAnalyzer.Describe(node)} ({node.Detail})";
        return new PlanRowViewModel(statementIndex, node.Index is null ? label : $"{label} [{node.Index}]")
        {
            Node = node,
            Indent = new Thickness(depth * IndentPerLevel, 0, 0, 0),
            CostShare = share,
            CostText = statementCost is > 0 && node.OwnCost is not null ? Format($"{share:P0}") : null,
            EstimatedRowsText = node.EstimatedRows is { } estimated ? Format($"{estimated:N0}") : null,
            ActualRowsText = node.ActualRows is { } actual ? Format($"{actual:N0}") : null,
            ExecutionsText = (node.ActualExecutions ?? node.EstimatedExecutions) is { } executions ? Format($"{executions:N0}") : null,
            TimeText = node.ActualTimeMs is { } time ? Format($"{time:N1} ms") : null,
            HasWarnings = node.Warnings.Count > 0,
            Details = PlanReport.Summarise(node, statementCost).Replace(" | ", "\n", StringComparison.Ordinal),
        };
    }

    private static void AppendLine(StringBuilder text, string? line)
    {
        if (line is not null)
        {
            text.Append('\n').Append(line);
        }
    }

    private static string Format(FormattableString value) => value.ToString(CultureInfo.CurrentCulture);
}

/// <summary>
/// A captured plan in the output panel: the checks' findings, the operator tree as a table, and
/// ways to take it elsewhere (a Markdown brief for an AI assistant, or the engine's raw plan).
/// </summary>
public sealed partial class PlanTabViewModel : OutputTabViewModel
{
    private readonly IDialogService dialogs;
    private readonly PlanSource source;
    private readonly PlanBaseline baseline;
    private readonly PlanSnapshot snapshot;

    /// <param name="label">Says where and when the plan was captured, for comparisons ("console_1 [Sample] at 10:42: SELECT …").</param>
    public PlanTabViewModel(
        ExecutionPlan plan, IReadOnlyList<PlanFinding> findings, IReadOnlyList<PlanTableContext> tables, PlanSource source,
        IDialogService dialogs, PlanBaseline baseline, string label)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(baseline);
        Plan = plan;
        Tables = tables;
        this.source = source;
        this.dialogs = dialogs;
        this.baseline = baseline;
        snapshot = new PlanSnapshot(plan, findings, tables, source, label);
        Label = label;
        Header = plan.Mode == PlanMode.Actual ? "Actual plan" : "Estimated plan";

        var rows = new List<PlanRowViewModel>();
        for (var index = 0; index < plan.Statements.Count; index++)
        {
            var statement = plan.Statements[index];
            rows.Add(PlanRowViewModel.ForStatement(index, statement, plan.Statements.Count));
            rows.AddRange(PlanReport.Flatten(statement).Select(item => PlanRowViewModel.ForNode(index, item.Node, item.Depth + 1, statement.TotalCost)));
        }

        Rows = rows;
        Findings = [.. findings.Select(finding => new PlanFindingViewModel(finding, Locate(finding)))];
        RawFindings = findings;
        Summary = Findings.Count switch
        {
            0 => "No issues found by the checks.",
            1 => "1 finding.",
            var count => $"{count} findings.",
        };
        SelectedRow = rows.FirstOrDefault(row => !row.IsStatement);
        baseline.Changed += OnBaselineChanged;
        UpdateComparison();
    }

    public string Label { get; }

    /// <summary>True when this plan is the one others are compared with.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BaselineButtonText))]
    public partial bool IsBaseline { get; private set; }

    public string BaselineButtonText => IsBaseline ? "Clear baseline" : "Set as baseline";

    /// <summary>This plan against the baseline; null when there is none or this is it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasComparison))]
    public partial PlanComparison? Comparison { get; private set; }

    public bool HasComparison => Comparison is not null;

    [ObservableProperty]
    public partial string? BaselineLabel { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<PlanMetricViewModel> ComparisonMetrics { get; private set; } = [];

    /// <summary>Resolved and new findings as lines ("Resolved: …", "New: …").</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> FindingChanges { get; private set; } = [];

    /// <summary>Stops following the baseline; call when the tab is removed.</summary>
    public void Detach() => baseline.Changed -= OnBaselineChanged;

    private void OnBaselineChanged(object? sender, EventArgs e) => UpdateComparison();

    private void UpdateComparison()
    {
        var current = baseline.Current;
        IsBaseline = current == snapshot;
        if (current is null || IsBaseline)
        {
            Comparison = null;
            BaselineLabel = null;
            ComparisonMetrics = [];
            FindingChanges = [];
            return;
        }

        var comparison = PlanComparison.Compare(current.Plan, current.Findings, Plan, RawFindings);
        BaselineLabel = current.Label;
        ComparisonMetrics = [.. comparison.Metrics
            .Where(metric => metric.Before is not null || metric.After is not null)
            .Select(metric => new PlanMetricViewModel(metric))];
        FindingChanges = [
            .. comparison.Notes,
            .. comparison.Tables.Where(table => table.Before != table.After).Select(table => $"{table.Table}: {table.Before} → {table.After}"),
            .. comparison.ResolvedFindings.Select(finding => $"Resolved: {finding.Title}"),
            .. comparison.NewFindings.Select(finding => $"New: {finding.Title}"),
        ];
        Comparison = comparison;
    }

    [RelayCommand]
    private void ToggleBaseline() => baseline.Set(IsBaseline ? null : snapshot);

    [RelayCommand]
    private async Task CopyComparisonForAiAsync()
    {
        if (baseline.Current is not { } current || Comparison is null)
        {
            return;
        }

        var report = PlanReport.BuildComparison(
            Comparison, current.Label, current.Brief($"Baseline: {current.Label}"), Label, snapshot.Brief($"This plan: {Label}"));
        await dialogs.CopyTextAsync(report);
        Status = $"Copied the comparison for an AI assistant ({Size(report)}).";
    }

    public ExecutionPlan Plan { get; }

    public IReadOnlyList<PlanTableContext> Tables { get; }

    public IReadOnlyList<PlanRowViewModel> Rows { get; }

    public IReadOnlyList<PlanFindingViewModel> Findings { get; }

    public IReadOnlyList<PlanFinding> RawFindings { get; }

    public bool HasFindings => Findings.Count > 0;

    public bool ShowsActuals => Plan.Mode == PlanMode.Actual;

    public string Summary { get; }

    [ObservableProperty]
    public partial PlanRowViewModel? SelectedRow { get; set; }

    [ObservableProperty]
    public partial PlanFindingViewModel? SelectedFinding { get; set; }

    /// <summary>The outcome of the last copy or save.</summary>
    [ObservableProperty]
    public partial string? Status { get; private set; }

    /// <summary>The Markdown brief for an AI assistant; built on demand, as it holds the whole raw plan.</summary>
    public string BuildReport() => PlanReport.Build(Plan, source, RawFindings, Tables);

    // Choosing a finding shows the operator it is about.
    partial void OnSelectedFindingChanged(PlanFindingViewModel? value)
    {
        if (value?.Finding is { NodeId: { } nodeId } finding)
        {
            SelectedRow = Rows.FirstOrDefault(row => row.StatementIndex == finding.StatementIndex && row.Node?.Id == nodeId) ?? SelectedRow;
        }
    }

    [RelayCommand]
    private async Task CopyForAiAsync()
    {
        var report = BuildReport();
        await dialogs.CopyTextAsync(report);
        Status = $"Copied for an AI assistant ({Size(report)}).";
    }

    [RelayCommand]
    private async Task SaveForAiAsync()
    {
        if (await dialogs.PickSavePathAsync("Save plan review for an AI assistant", "plan-review.md", "Markdown", ".md") is not { } path)
        {
            return;
        }

        var report = BuildReport();
        await File.WriteAllTextAsync(path, report);
        Status = $"Saved {Path.GetFileName(path)} ({Size(report)}).";
    }

    // SQL Server plans save as .sqlplan, which SSMS opens as a graphical plan.
    [RelayCommand]
    private async Task SavePlanAsync()
    {
        var (typeName, extension) = Plan.Format switch
        {
            PlanFormat.SqlServerXml => ("SQL Server execution plan", ".sqlplan"),
            _ => ("Text", ".txt"),
        };
        if (await dialogs.PickSavePathAsync("Save plan", "plan" + extension, typeName, extension) is not { } path)
        {
            return;
        }

        await File.WriteAllTextAsync(path, Plan.Raw);
        Status = $"Saved {Path.GetFileName(path)}.";
    }

    [RelayCommand]
    private async Task CopyPlanAsync()
    {
        await dialogs.CopyTextAsync(Plan.Raw);
        Status = "Copied the raw plan.";
    }

    private string Locate(PlanFinding finding)
    {
        var statement = Plan.Statements.Count > 1 ? $"Statement {finding.StatementIndex + 1}" : null;
        var node = finding.NodeId is { } id
            ? Plan.Statements[finding.StatementIndex].Nodes.FirstOrDefault(item => item.Id == id)
            : null;
        return string.Join(", ", new[] { statement, node is null ? null : PlanAnalyzer.Describe(node) }.OfType<string>());
    }

    private static string Size(string text) =>
        text.Length < 1024 ? $"{text.Length} characters" : string.Create(CultureInfo.CurrentCulture, $"{text.Length / 1024.0:N0} KB");
}
