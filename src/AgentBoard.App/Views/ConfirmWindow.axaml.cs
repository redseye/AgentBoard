using Avalonia.Controls;

namespace AgentBoard.App.Views;

/// <summary>A yes/no question; ShowDialog&lt;bool&gt; returns true for yes.</summary>
public partial class ConfirmWindow : Window
{
    public ConfirmWindow()
    {
        InitializeComponent();
    }

    public ConfirmWindow(string caption, string message, string yes, string no) : this()
    {
        Title = caption;
        MessageText.Text = message;
        YesButton.Content = yes;
        NoButton.Content = no;
        YesButton.Click += (_, _) => Close(true);
        NoButton.Click += (_, _) => Close(false);
    }
}
