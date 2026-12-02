using Avalonia.Data.Converters;
using DataUi.Core.Execution;

namespace DataUi.App.Views;

public static class SeverityConverters
{
    public static IValueConverter IsError { get; } =
        new FuncValueConverter<MessageSeverity, bool>(severity => severity == MessageSeverity.Error);

    public static IValueConverter IsWarning { get; } =
        new FuncValueConverter<MessageSeverity, bool>(severity => severity == MessageSeverity.Warning);
}
