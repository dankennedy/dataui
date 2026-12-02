using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DataUi.App.Services;
using DataUi.App.ViewModels;
using DataUi.App.Views;

namespace DataUi.App;

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var dialogs = new WindowDialogService(() => desktop.MainWindow);

            // The local store is a small SQLite file; opening it synchronously keeps startup simple
            // and costs a few milliseconds.
            var services = AppServices.CreateAsync(AppServices.DefaultHome, secrets: null, dialogs).GetAwaiter().GetResult();
            desktop.MainWindow = new MainWindow { DataContext = new MainWindowViewModel(services, dialogs) };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
