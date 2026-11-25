using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AgentBoard.App.ViewModels;

namespace AgentBoard.App.Views;

public partial class MainWindow : Window, IUiHost
{
    readonly MainViewModel? _vm;
    readonly AppOptions _options = AppOptions.Parse([]);
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    const double CompactBelow = 1120;

    public MainWindow()
    {
        InitializeComponent();
    }

    public MainWindow(MainViewModel vm, AppOptions options) : this()
    {
        _vm = vm;
        _options = options;
        DataContext = vm;
        vm.Host = this;
        vm.SelectedTab = Array.IndexOf(AppOptions.Tabs, options.Tab);
        if (options.Section is { } section) vm.SettingsSection = section;
        if (options.Select is { } id && !vm.SelectById(options.Tab, id)) Console.Error.WriteLine($"No {options.Tab} task with id {id}");
        if (options.Edit is { } field) vm.EditNoteForScreenshot(field);

        _timer.Tick += async (_, _) => await vm.TickAsync();
        _timer.Start();
        Closing += OnClosing;

        if (options.Size is { } size)
        {
            Width = size.Width;
            Height = size.Height;
        }
        // Narrow windows drop the least important list columns (styles select on "compact").
        Classes.Set("compact", Width < CompactBelow);
        SizeChanged += (_, e) => Classes.Set("compact", e.NewSize.Width < CompactBelow);

        if (options.IsTestRun)
        {
            // Laid out and rendered like a normal window, but off-screen and never activated, so nobody's focus moves.
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(-20000, -20000);
            ShowActivated = false;
            ShowInTaskbar = false;
            Opened += async (_, _) => await RunTestHooksAsync();
        }
    }

    /// <summary>
    /// Closing while a save or mail fetch runs: cancel it (which kills the headless Claude child and its tree) and
    /// close once the operation has wound down, instead of leaving the child orphaned.
    /// </summary>
    bool _discardConfirmed;

    void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // Closing with unsaved settings or an unsaved note asks first, as leaving the page does (never in test runs).
        var unsaved = _vm is { IsSettingsDirty: true } ? _vm.Strings.Get("settingsUnsaved") : _vm is { HasUnsavedNote: true } ? _vm.UnsavedNoteQuestion : null;
        if (unsaved is not null && !_options.IsTestRun && !_discardConfirmed)
        {
            e.Cancel = true;
            _ = ConfirmDiscardAndCloseAsync(unsaved);
            return;
        }
        if (_vm is null || _vm.RequestClose(() => Dispatcher.UIThread.Post(Close)))
        {
            _timer.Stop();
            return;
        }
        e.Cancel = true;
    }

    async Task RunTestHooksAsync()
    {
        if (_vm is null) return;
        try
        {
            await Task.Delay(400);
            if (_options.SelfTest == "open")
            {
                _vm.TickAllClosed();
                WriteOut("IDS " + string.Join(",", _vm.ActiveRows.Where(r => r.IsChecked).Select(r => r.Id)));
                await _vm.OpenSelectedCommand.ExecuteAsync(null);
            }
            else if (_options.SelfTest == "start")
            {
                // The launching path ("Start and open"): in a dry run it only shows the command and writes nothing.
                _vm.PrepareStartSelfTest();
                await _vm.StartAndOpenCommand.ExecuteAsync(null);
            }
            else if (_options.SelfTest == "activate")
            {
                // The plain "Start": a status change only, written for real even in a dry run (like Mark done).
                _vm.ActivateSelfTest();
            }
            else if (_options.SelfTest == "mail")
            {
                var started = DateTime.Now;
                await _vm.FetchMailCommand.ExecuteAsync(null);
                WriteOut($"SECONDS {(int)(DateTime.Now - started).TotalSeconds}");
            }
            if (_options.SelfTest is not null)
            {
                WriteOut("STATUS " + _vm.StatusText);
                if (_vm.ActiveCommand is { } a) WriteOut("COMMAND " + a);
                if (_vm.PendingCommand is { } p) WriteOut("COMMAND " + p);
            }
            await Task.Delay(400);
            if (_options.Dialog is { } dialogName && _options.Screenshot is { } dialogPng)
            {
                // Screenshot-only: the dialog is shown off-screen like this window and closed again; nothing is saved
                // (the sample's save attempt stops at the empty title).
                Window dialog;
                if (dialogName == "unsaved")
                {
                    // The question leaving the settings page with unsaved changes asks.
                    var s = _vm.Strings;
                    dialog = new ConfirmWindow(s.Get("settingsUnsavedCaption"), s.Get("settingsUnsaved"), s.Get("confirmYes"), s.Get("confirmNo"));
                }
                else if (dialogName == "confirm")
                {
                    // The question 'Mark done' asks, for the first active task.
                    var s = _vm.Strings;
                    var title = _vm.ActiveRows.FirstOrDefault()?.FullTitle ?? s.Get("untitled");
                    dialog = new ConfirmWindow(s.Get("confirmCaption"), s.Format("confirmDone", title), s.Get("confirmYes"), s.Get("confirmNo"));
                }
                else if (dialogName.StartsWith("setup-", StringComparison.Ordinal))
                {
                    // Canned checks (--mail-state picks the connector state) and a made-up Documents folder: nothing is run, and
                    // nothing is written (Finish is never pressed).
                    var setupVm = new SetupViewModel(SetupViewModel.Services.ForScreenshots(@"C:\Users\Example\AppData\Roaming\AgentBoard",
                        @"C:\Users\Example\Documents", _options.MailState is { } state ? App.CannedMailState(state) : null), _vm.Strings);
                    setupVm.FillSampleForScreenshot();
                    setupVm.GoTo(SetupViewModel.IndexOf(dialogName["setup-".Length..]));
                    dialog = new SetupWindow(setupVm);
                }
                else
                {
                    var dialogVm = _vm.CreateAddTaskDialog();
                    if (dialogName == "add-task-sample") dialogVm.FillSampleForScreenshot();
                    dialog = new AddTaskWindow(dialogVm);
                }
                dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                dialog.Position = new PixelPoint(-20000, -20000);
                dialog.ShowActivated = false;
                dialog.ShowInTaskbar = false;
                dialog.Show(this);
                await Task.Delay(600);
                SaveScreenshot(dialog, dialogPng);
                WriteOut("SCREENSHOT " + dialogPng);
                dialog.Close();
            }
            else if (_options.Screenshot is { } png)
            {
                if (_options.ScrollEnd)
                {
                    foreach (var scroller in this.GetVisualDescendants().OfType<ScrollViewer>().Where(v => v.IsEffectivelyVisible)) scroller.ScrollToEnd();
                    await Task.Delay(300);
                }
                SaveScreenshot(this, png);
                WriteOut("SCREENSHOT " + png);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Test hook failed: " + ex.Message);
            App.ExitCode = 1;
        }
        Close();
    }

    /// <summary>Test-hook output: UTF-8 on stdout, whatever the console code page is.</summary>
    internal static void WriteOut(string line)
    {
        using var stdout = Console.OpenStandardOutput();
        var bytes = new System.Text.UTF8Encoding(false).GetBytes(line + Environment.NewLine);
        stdout.Write(bytes, 0, bytes.Length);
        stdout.Flush();
    }

    internal static void SaveScreenshot(Window window, string path)
    {
        var scaling = window.RenderScaling;
        var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(window.Bounds.Width * scaling)), Math.Max(1, (int)Math.Ceiling(window.Bounds.Height * scaling)));
        using var bitmap = new RenderTargetBitmap(size, new Vector(96 * scaling, 96 * scaling));
        bitmap.Render(window);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        bitmap.Save(path, PngBitmapEncoderOptions.Default);
    }

    async Task ConfirmDiscardAndCloseAsync(string question)
    {
        var s = _vm!.Strings;
        if (!await ConfirmAsync(question, s.Get("settingsUnsavedCaption"))) return;
        _discardConfirmed = true;
        Close();
    }

    public async Task<bool> ConfirmAsync(string message, string caption)
    {
        var strings = _vm!.Strings;
        var dialog = new ConfirmWindow(caption, message, strings.Get("confirmYes"), strings.Get("confirmNo"));
        return await dialog.ShowDialog<bool>(this);
    }

    public async Task<string?> ShowAddTaskAsync(AddTaskViewModel dialog) => await new AddTaskWindow(dialog).ShowDialog<string?>(this);

    public async Task<SetupOutcome?> ShowSetupAsync(SetupViewModel dialog) =>
        await new SetupWindow(dialog) { WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false }.ShowDialog<SetupOutcome?>(this);

    public async Task<string?> PickFolderAsync(string title, string? startFolder)
    {
        // A test run never shows the picker (its window is off-screen and nobody answers): as if it was cancelled.
        if (_options.IsTestRun) return null;
        var options = new FolderPickerOpenOptions { Title = title, AllowMultiple = false };
        if (startFolder is not null) options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(startFolder);
        var result = await StorageProvider.OpenFolderPickerAsync(options);
        return result.Count > 0 ? result[0].TryGetLocalPath() : null;
    }
}
