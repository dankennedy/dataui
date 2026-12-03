using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Platform;
using DataUi.App.ViewModels;

namespace DataUi.App.Views;

/// <summary>
/// Shows the official documentation page for the keyword at the caret. The native web view is
/// created on first use, so consoles that never open help pay nothing for it.
/// </summary>
public sealed partial class SyntaxHelpPanel : UserControl
{
    private QueryDocumentViewModel? document;
    private NativeWebView? webView;

    public SyntaxHelpPanel()
    {
        InitializeComponent();
        BackButton.Click += (_, _) => webView?.GoBack();
        OpenInBrowserButton.Click += async (_, _) =>
        {
            if ((webView?.Source ?? document?.HelpTopic?.Url) is { } url && TopLevel.GetTopLevel(this) is { } topLevel)
            {
                await topLevel.Launcher.LaunchUriAsync(url);
            }
        };
        DataContextChanged += (_, _) =>
        {
            if (document is not null)
            {
                document.PropertyChanged -= OnDocumentPropertyChanged;
            }

            document = DataContext as QueryDocumentViewModel;
            if (document is not null)
            {
                document.PropertyChanged += OnDocumentPropertyChanged;
            }

            ShowTopic();
        };
    }

    /// <summary>The web view, once help has been shown.</summary>
    public NativeWebView? WebView => webView;

    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(QueryDocumentViewModel.HelpTopic) or nameof(QueryDocumentViewModel.IsHelpOpen))
        {
            ShowTopic();
        }
    }

    private void ShowTopic()
    {
        if (document is not { IsHelpOpen: true, HelpTopic: { } topic })
        {
            return;
        }

        if (webView is null)
        {
            webView = new NativeWebView();
            webView.EnvironmentRequested += OnEnvironmentRequested;

            // Links that would open a new window (target=_blank) stay in the panel.
            webView.NewWindowRequested += (_, e) =>
            {
                if (e.Request is { } request)
                {
                    webView.Navigate(request);
                }

                e.Handled = true;
            };
            WebViewHost.Child = webView;
        }

        if (webView.Source != topic.Url)
        {
            webView.Navigate(topic.Url);
        }
    }

    // WebView2 would otherwise keep its profile beside the executable, which may not be writable.
    private static void OnEnvironmentRequested(object? sender, WebViewEnvironmentRequestedEventArgs e)
    {
        if (e is WindowsWebView2EnvironmentRequestedEventArgs windows)
        {
            windows.UserDataFolder = Path.Combine(AppServices.DefaultHome, "WebView2");
        }
    }
}
