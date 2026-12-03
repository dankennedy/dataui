using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataUi.App.Services;
using DataUi.Core.Export;

namespace DataUi.App.ViewModels;

public sealed record ExportFormatOption(string Label, ExportFormat Format)
{
    public static IReadOnlyList<ExportFormatOption> All { get; } =
    [
        new("CSV (comma-separated)", ExportFormat.Csv),
        new("Tab-delimited", ExportFormat.Tsv),
        new("JSON Lines", ExportFormat.JsonLines),
    ];
}

/// <summary>
/// The export dialog (Ctrl+E): format, headers, quoting and the file to write. Defaults to CSV with
/// headers, quoting only where required, in the documents folder; the last choices are remembered
/// for the rest of the session.
/// </summary>
public sealed partial class ExportDialogViewModel : ObservableObject
{
    private static ExportOptions? lastOptions;
    private static string? lastFolder;

    private readonly IDialogService dialogs;

    public ExportDialogViewModel(IDialogService dialogs, string baseName, TimeProvider? timeProvider = null)
    {
        this.dialogs = dialogs;
        var options = lastOptions ?? new ExportOptions(ExportFormat.Csv);
        SelectedFormat = ExportFormatOption.All.First(option => option.Format == options.Format);
        IncludeHeaders = options.IncludeHeaders;
        QuoteAll = options.QuoteAll;
        var folder = lastFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var stamp = (timeProvider ?? TimeProvider.System).GetLocalNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        FilePath = Path.Combine(folder, $"{Safe(baseName)}.{stamp}{options.Extension}");
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDelimited))]
    public partial ExportFormatOption SelectedFormat { get; set; }

    [ObservableProperty]
    public partial bool IncludeHeaders { get; set; }

    [ObservableProperty]
    public partial bool QuoteAll { get; set; }

    [ObservableProperty]
    public partial string FilePath { get; set; }

    [ObservableProperty]
    public partial string? Error { get; private set; }

    /// <summary>Headers and quoting apply to CSV and tab-delimited only.</summary>
    public bool IsDelimited => SelectedFormat.Format != ExportFormat.JsonLines;

    public ExportOptions Options => new(SelectedFormat.Format, IncludeHeaders, QuoteAll);

    /// <summary>True once the choices are valid; remembers them for the next export.</summary>
    public bool Accept()
    {
        if (string.IsNullOrWhiteSpace(FilePath) || !Path.IsPathFullyQualified(FilePath.Trim()))
        {
            Error = "Enter the full path of the file to write.";
            return false;
        }

        FilePath = FilePath.Trim();
        lastOptions = Options;
        lastFolder = Path.GetDirectoryName(FilePath);
        return true;
    }

    partial void OnSelectedFormatChanged(ExportFormatOption value)
    {
        // Keep the extension in step with the format, unless the user chose their own.
        var extension = Path.GetExtension(FilePath);
        if (FilePath is not null && extension is ".csv" or ".tsv" or ".jsonl" or "")
        {
            FilePath = Path.ChangeExtension(FilePath, Options.Extension);
        }
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (await dialogs.PickSavePathAsync("Export to", Path.GetFileName(FilePath), SelectedFormat.Label, Options.Extension) is { } path)
        {
            FilePath = path;
        }
    }

    private static string Safe(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string([.. name.Select(character => invalid.Contains(character) ? '_' : character)]);
        return string.IsNullOrWhiteSpace(safe) ? "export" : safe;
    }
}
