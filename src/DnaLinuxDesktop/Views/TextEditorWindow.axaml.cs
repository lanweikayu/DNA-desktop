using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using DnaLinuxDesktop.ViewModels;

namespace DnaLinuxDesktop.Views;

public partial class TextEditorWindow : Window
{
    private TextEditorViewModel? _vm;

    public TextEditorWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        PropertyChanged += OnWinPropertyChanged;
        KeyDown += OnEditorWindowKeyDown;
        EditorTextBox.PropertyChanged += OnEditorTextBoxPropertyChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm != null)
        {
            _vm.SelectionRequested -= OnSelectionRequested;
            _vm.PropertyChanged -= OnVmPropertyChanged;
        }
        _vm = DataContext as TextEditorViewModel;
        if (_vm != null)
        {
            _vm.SelectionRequested += OnSelectionRequested;
            _vm.PropertyChanged += OnVmPropertyChanged;
            ApplyWrapMode(_vm.WordWrap);
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TextEditorViewModel.WordWrap) && _vm != null)
            ApplyWrapMode(_vm.WordWrap);
    }

    private void ApplyWrapMode(bool wrap)
    {
        EditorTextBox.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
    }

    private void OnEditorTextBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBox.CaretIndexProperty && _vm != null)
        {
            _vm.UpdateCaretInfo(EditorTextBox.CaretIndex);
        }
    }

    private void OnSelectionRequested(int start, int length)
    {
        var textLen = EditorTextBox.Text?.Length ?? 0;
        start = Math.Clamp(start, 0, textLen);
        int end = Math.Clamp(start + length, 0, textLen);
        EditorTextBox.SelectionStart = start;
        EditorTextBox.SelectionEnd = end;
        EditorTextBox.CaretIndex = end;
        EditorTextBox.Focus();
    }

    private void OnEditorWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm == null) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (e.Key == Key.S)
            {
                _vm.Save();
                e.Handled = true;
            }
            else if (e.Key == Key.F || e.Key == Key.H)
            {
                _vm.IsFindBarVisible = true;
                FindBox.Focus();
                FindBox.SelectAll();
                e.Handled = true;
            }
        }
        else if (e.Key == Key.F3)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                _vm.FindPrevious();
            else
                _vm.FindNext();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _vm.IsUnsavedConfirmOpen)
        {
            _vm.IsUnsavedConfirmOpen = false;
            e.Handled = true;
        }
    }

    private void OnFindBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm != null)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                _vm.FindPrevious();
            else
                _vm.FindNext();
            e.Handled = true;
        }
    }

    private async void OnCuttingToClipboard(object? sender, RoutedEventArgs e)
    {
        e.Handled = true; // Both the context menu and Ctrl+X raise this event.
        var editor = EditorTextBox;
        var vm = _vm;
        if (vm == null || !editor.CanCut || Clipboard is not { } clipboard) return;

        var text = editor.Text;
        var start = editor.SelectionStart;
        var end = editor.SelectionEnd;
        var selected = editor.SelectedText;
        try
        {
            var write = clipboard.SetTextAsync(selected);
            // X11 can already serve the new text while SetTextAsync is still
            // waiting for SAVE_TARGETS. Confirm delivery before deleting anything.
            if (!write.IsCompleted && OperatingSystem.IsLinux())
            {
                var read = clipboard.GetTextAsync();
                await Task.WhenAny(write, read).WaitAsync(TimeSpan.FromSeconds(3));
                if (!write.IsCompleted && await read != selected)
                {
                    vm.StatusNotice = "无法确认剪贴板内容，未删除选区";
                    return;
                }
            }
            if (write.IsCompleted || !OperatingSystem.IsLinux()) await write;
        }
        catch (Exception ex)
        {
            vm.StatusNotice = $"剪切失败，未删除选区：{ex.Message}";
            return;
        }

        // Never delete a different selection or a subsequently edited document.
        if (_vm == vm && editor.CanCut && ReferenceEquals(editor.Text, text) &&
            editor.SelectionStart == start && editor.SelectionEnd == end)
            editor.SelectedText = string.Empty;
    }

    private void OnUndoClick(object? sender, RoutedEventArgs e) => EditorTextBox.Undo();
    private void OnRedoClick(object? sender, RoutedEventArgs e) => EditorTextBox.Redo();
    private void OnCopyClick(object? sender, RoutedEventArgs e) => EditorTextBox.Copy();
    private void OnPasteClick(object? sender, RoutedEventArgs e) => EditorTextBox.Paste();

    private async void OnPasteReplaceClick(object? sender, RoutedEventArgs e)
    {
        if (_vm == null || _vm.IsReadOnly) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;
        var clipText = await clipboard.GetTextAsync();
        if (clipText == null) return;

        int selStart = Math.Min(EditorTextBox.SelectionStart, EditorTextBox.SelectionEnd);
        int selEnd = Math.Max(EditorTextBox.SelectionStart, EditorTextBox.SelectionEnd);
        int selLen = selEnd - selStart;

        if (selLen > 0)
        {
            _vm.ReplaceAtSelection(selStart, selLen, clipText);
            _vm.StatusNotice = "已用剪贴板内容替换选中文本";
        }
        else if (!string.IsNullOrEmpty(_vm.SearchText))
        {
            _vm.ReplaceText = clipText;
            _vm.ReplaceCurrent();
        }
        else
        {
            int caret = EditorTextBox.CaretIndex;
            _vm.ReplaceAtSelection(caret, 0, clipText);
            _vm.StatusNotice = "已在光标处粘贴";
        }
    }

    private async void OnPasteToReplaceClick(object? sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;
        var clipText = await clipboard.GetTextAsync();
        if (clipText != null)
        {
            _vm.ReplaceText = clipText;
            _vm.StatusNotice = "已将剪贴板内容填入替换框";
        }
    }

    private void OnWinPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WindowStateProperty)
        {
            bool max = WindowState == WindowState.Maximized;
            if (WindowFrameBorder != null)
                WindowFrameBorder.BorderThickness = max ? new Thickness(0) : new Thickness(1);
            if (ResizeHandlesLayer != null)
                ResizeHandlesLayer.IsVisible = !max;
        }
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Control c && IsInsideButton(c)) return;
        BeginMoveDrag(e);
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control c && IsInsideButton(c)) return;
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeRestoreClick(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnRequestCloseClick(object? sender, RoutedEventArgs e)
    {
        if (_vm != null && _vm.IsDirty && _vm.CanSave)
        {
            _vm.IsUnsavedConfirmOpen = true;
            return;
        }
        Close();
    }

    private void OnCancelCloseClick(object? sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.IsUnsavedConfirmOpen = false;
    }

    private void OnDiscardAndCloseClick(object? sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.IsUnsavedConfirmOpen = false;
        Close();
    }

    private void OnSaveAndCloseClick(object? sender, RoutedEventArgs e)
    {
        if (_vm != null && _vm.SaveDocument())
        {
            _vm.IsUnsavedConfirmOpen = false;
            Close();
        }
    }

    private void OnResizePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (sender is Control { Tag: string tag } && Enum.TryParse<WindowEdge>(tag, out var edge))
            BeginResizeDrag(edge, e);
    }

    private static bool IsInsideButton(Control? ctrl)
    {
        while (ctrl != null)
        {
            if (ctrl is Button) return true;
            ctrl = ctrl.Parent as Control;
        }
        return false;
    }
}
