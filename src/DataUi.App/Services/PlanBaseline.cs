using DataUi.Core.Plans;

namespace DataUi.App.Services;

/// <summary>A plan kept to compare later plans against, with what is needed to describe and brief it.</summary>
public sealed record PlanSnapshot(
    ExecutionPlan Plan, IReadOnlyList<PlanFinding> Findings, IReadOnlyList<PlanTableContext> Tables, PlanSource Source, string Label)
{
    public string Brief(string title) => PlanReport.Build(Plan, Source, Findings, Tables, title);
}

/// <summary>
/// The one baseline plan for the whole app, so a plan captured in one console can be compared
/// with plans from any other. UI thread only.
/// </summary>
public sealed class PlanBaseline
{
    public PlanSnapshot? Current { get; private set; }

    public event EventHandler? Changed;

    public void Set(PlanSnapshot? snapshot)
    {
        Current = snapshot;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
