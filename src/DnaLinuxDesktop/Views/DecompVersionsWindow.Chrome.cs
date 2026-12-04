using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace DnaLinuxDesktop.Views;

public partial class DecompVersionsWindow
{
    private void CaptionDrag(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount == 1 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }
    private void CaptionDoubleTap(object? sender, TappedEventArgs e) => ToggleSize();
    private void CaptionMaximize(object? sender, RoutedEventArgs e) => ToggleSize();
    private void ToggleSize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CaptionMinimize(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void CaptionClose(object? sender, RoutedEventArgs e) => Close();
}
