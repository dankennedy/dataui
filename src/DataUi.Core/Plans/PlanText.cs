namespace DataUi.Core.Plans;

internal static class PlanText
{
    /// <summary>The statement's first line, to label its plan in the raw output.</summary>
    public static string FirstLine(string statement)
    {
        var trimmed = statement.Trim();
        var end = trimmed.IndexOfAny(['\r', '\n']);
        return end < 0 ? trimmed : trimmed[..end];
    }
}
