using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AgentBoard.App.ViewModels;

namespace AgentBoard.App.Views;

/// <summary>Progress or next step with its editor (shared by the active and done detail panels).</summary>
public partial class NoteFieldView : UserControl
{
    NoteView? _note;

    public NoteFieldView()
    {
        InitializeComponent();
        // Tunnel: the keys are taken before the multi-line box turns Enter into a new line.
        Editor.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) => Watch(DataContext as NoteView);
    }

    MainViewModel? Board => TopLevel.GetTopLevel(this)?.DataContext as MainViewModel;

    void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (Board is not { } board) return;
        if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            board.SaveNoteCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            board.CancelNoteCommand.Execute(null);
            e.Handled = true;
        }
    }

    void Watch(NoteView? note)
    {
        if (_note is not null) _note.PropertyChanged -= OnNoteChanged;
        _note = note;
        if (note is null) return;
        note.PropertyChanged += OnNoteChanged;
        if (note.IsEditing) FocusEditor();
    }

    void OnNoteChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NoteView.IsEditing) && _note is { IsEditing: true }) FocusEditor();
    }

    // Once the box is shown: focus, caret at the end, then the box with its Save and Cancel scrolled into view (focusing
    // alone scrolls only the box, which leaves the buttons below a short detail panel).
    void FocusEditor() => Dispatcher.UIThread.Post(() =>
    {
        Editor.Focus();
        Editor.CaretIndex = Editor.Text?.Length ?? 0;
        Dispatcher.UIThread.Post(() => EditorPanel.BringIntoView(), DispatcherPriority.Background);
    }, DispatcherPriority.Loaded);
}
