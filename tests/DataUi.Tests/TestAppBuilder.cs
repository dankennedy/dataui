using Avalonia;
using Avalonia.Headless;
using DataUi.Tests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace DataUi.Tests;

public static class TestAppBuilder
{
    // Skia rendering (not headless drawing) so tests can capture real frames of the UI.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<DataUi.App.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
