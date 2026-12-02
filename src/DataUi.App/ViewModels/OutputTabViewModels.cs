using System.Collections.ObjectModel;
using System.Globalization;
using DataUi.Core.Execution;
using DataUi.Core.Results;

namespace DataUi.App.ViewModels;

public abstract class OutputTabViewModel
{
    public abstract string Header { get; }
}

public sealed class MessagesTabViewModel : OutputTabViewModel
{
    // Bounded so a long-lived console cannot grow without limit.
    private const int MaxMessages = 5_000;

    public override string Header => "Messages";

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

public sealed class ResultTabViewModel(ResultSet result) : OutputTabViewModel
{
    public ResultSet Result { get; } = result;

    public override string Header => string.Create(
        CultureInfo.CurrentCulture,
        $"Result {Result.Index + 1} ({Result.RowCount:N0}{(Result.HasMoreRows ? "+" : string.Empty)})");
}
