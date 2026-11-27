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
