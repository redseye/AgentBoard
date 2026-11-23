using Avalonia.Controls;

namespace AgentBoard.App.Views;

/// <summary>A start-up error (bad arguments, no data root): shown, then the app exits.</summary>
public partial class MessageWindow : Window
{
    public MessageWindow()
    {
        InitializeComponent();
    }

    public MessageWindow(string caption, string message, string ok) : this()
    {
        Title = caption;
        MessageText.Text = message;
        OkButton.Content = ok;
        OkButton.Click += (_, _) => Close();
    }
}
