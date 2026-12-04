using Avalonia.Data.Converters;
using Avalonia.Media;
using DataUi.Core.Plans;

namespace DataUi.App.ViewModels;

public static class PlanSeverityConverters
{
    // The cost column is 70 wide; the bar fills it at 100%.
    private const double CostColumnWidth = 70;

    public static readonly IValueConverter IsHigh = new FuncValueConverter<PlanFindingSeverity, bool>(severity => severity == PlanFindingSeverity.High);

    public static readonly IValueConverter IsMedium = new FuncValueConverter<PlanFindingSeverity, bool>(severity => severity == PlanFindingSeverity.Medium);

    public static readonly IValueConverter IsLow = new FuncValueConverter<PlanFindingSeverity, bool>(severity => severity == PlanFindingSeverity.Low);

    public static readonly IValueConverter BoldWhen = new FuncValueConverter<bool, FontWeight>(bold => bold ? FontWeight.SemiBold : FontWeight.Normal);

    public static readonly IValueConverter DimWhen = new FuncValueConverter<bool, double>(dim => dim ? 0.75 : 1);

    public static readonly IValueConverter ShareToWidth = new FuncValueConverter<double, double>(share => Math.Clamp(share, 0, 1) * CostColumnWidth);
}
