using Avalonia.Controls;
using Avalonia.Platform.Storage;
using AgentBoard.App.ViewModels;

namespace AgentBoard.App.Views;

/// <summary>
/// The setup wizard. As a dialog, ShowDialog&lt;SetupOutcome?&gt; returns the outcome, or null when cancelled; as the first
/// window, await the view model's Result. Closing the window any other way counts as Cancel (nothing is written).
/// </summary>
public partial class SetupWindow : Window
{
    bool _closed;

    public SetupWindow()
    {
        InitializeComponent();
    }

    public SetupWindow(SetupViewModel vm) : this()
    {
        DataContext = vm;
        vm.PickFolder ??= PickFolderAsync;
        Closing += (_, _) => vm.Cancel();
        Closed += (_, _) => _closed = true;
        _ = CloseWhenDoneAsync(vm);
    }

    async Task CloseWhenDoneAsync(SetupViewModel vm)
    {
        var outcome = await vm.Result;
        if (!_closed) Close(outcome);
    }

    public async Task<string?> PickFolderAsync(string title, string? startFolder)
    {
        var options = new FolderPickerOpenOptions { Title = title, AllowMultiple = false };
        if (startFolder is not null) options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(startFolder);
        var result = await StorageProvider.OpenFolderPickerAsync(options);
        return result.Count > 0 ? result[0].TryGetLocalPath() : null;
    }
}
