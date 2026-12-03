using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DataUi.App.ViewModels;

namespace DataUi.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        ExplorerTree.DoubleTapped += OnExplorerDoubleTapped;

        // Tunnelling, so the shortcut works wherever focus is, including in the editor.
        AddHandler(KeyDownEvent, OnWindowKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && (e.PhysicalKey == PhysicalKey.H || e.Key == Key.H)
            && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.ShowHistoryCommand.Execute(null);
            e.Handled = true;
        }
    }

    // Double-clicking a node below a connection opens a console on it, as in DataGrip: a view or
    // routine opens with its source. On connections and folders, double-click keeps its usual
    // expand/collapse meaning.
    private void OnExplorerDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (viewModel.Explorer.SelectedNode is ObjectNodeViewModel { HasDefinition: true })
        {
            viewModel.OpenDefinitionCommand.Execute(null);
            e.Handled = true;
        }
        else if (viewModel.Explorer.SelectedNode is { Kind: not (ExplorerNodeKind.Folder or ExplorerNodeKind.Connection or ExplorerNodeKind.Message) })
        {
            viewModel.OpenConsoleCommand.Execute(null);
            e.Handled = true;
        }
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (DataContext is MainWindowViewModel viewModel)
        {
            foreach (var document in viewModel.Documents)
            {
                await document.DisposeAsync();
            }
        }
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (DataContext is MainWindowViewModel viewModel)
        {
            _ = viewModel.InitialiseAsync();
        }
    }
}
