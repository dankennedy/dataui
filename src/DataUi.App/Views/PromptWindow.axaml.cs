using Avalonia.Controls;

namespace DataUi.App.Views;

/// <summary>A small modal used for confirmations and password entry. Closes with the input text, or null.</summary>
public sealed partial class PromptWindow : Window
{
    public PromptWindow()
    {
        InitializeComponent();
        CancelButton.Click += (_, _) => Close(null);
        ConfirmButton.Click += (_, _) => Close(InputBox.IsVisible ? InputBox.Text ?? string.Empty : string.Empty);
    }

    public static PromptWindow Confirmation(string title, string message, string confirmText)
    {
        var window = new PromptWindow { Title = title };
        window.MessageText.Text = message;
        window.ConfirmButton.Content = confirmText;
        return window;
    }

    public static PromptWindow Password(string title, string message)
    {
        var window = new PromptWindow { Title = title };
        window.MessageText.Text = message;
        window.InputBox.IsVisible = true;
        window.Opened += (_, _) => window.InputBox.Focus();
        return window;
    }
}
