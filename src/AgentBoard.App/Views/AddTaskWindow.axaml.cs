using Avalonia.Controls;
using Avalonia.Platform.Storage;
using AgentBoard.App.ViewModels;

namespace AgentBoard.App.Views;

/// <summary>The add-task dialog; ShowDialog&lt;string?&gt; returns the new task's id, or null when cancelled.</summary>
public partial class AddTaskWindow : Window
{
    public AddTaskWindow()
    {
        InitializeComponent();
    }

    public AddTaskWindow(AddTaskViewModel vm) : this()
    {
        DataContext = vm;
        vm.PickFolder = PickFolderAsync;
        // Saving only on the button: Enter belongs to the multi-line description.
        SaveButton.Click += (_, _) => { if (vm.TrySave()) Close(vm.CreatedId); };
        CancelButton.Click += (_, _) => Close(null);
        Opened += (_, _) => { if (ShowActivated) TitleBox.Focus(); };
    }

    async Task<string?> PickFolderAsync(string title, string? startFolder)
    {
        var options = new FolderPickerOpenOptions { Title = title, AllowMultiple = false };
        if (startFolder is not null) options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(startFolder);
        var result = await StorageProvider.OpenFolderPickerAsync(options);
        return result.Count > 0 ? result[0].TryGetLocalPath() : null;
    }
}
