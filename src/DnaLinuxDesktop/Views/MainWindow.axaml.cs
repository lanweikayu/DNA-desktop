using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using DnaLinuxDesktop.Services;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;

namespace DnaLinuxDesktop.Views;

public partial class MainWindow : Window
{
    private bool _openAnimationStarted;
    private bool _isClosingAnimated;
    private bool _allowClose;
    private CancellationTokenSource? _openAnimCts;

    public MainWindow()
    {
        InitializeComponent();
        PropertyChanged += OnWindowPropertyChanged;
        Opened += OnWindowOpened;
        Closing += OnWindowClosing;
        if (WslgSession.IsActive)
            Activated += OnWslgActivated;
        UpdateWindowChromeState();
    }

    private void OnWslgActivated(object? sender, EventArgs e)
    {
        // The host may present an already mapped XWayland window again. Dirty
        // the opaque root border after activation so the compositor gets a fresh frame.
        Dispatcher.UIThread.Post(() =>
        {
            if (IsActive && IsVisible && !_isClosingAnimated && WindowState != WindowState.Minimized)
                WindowFrameBorder.InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    private bool HasTransparentCompositor() =>
        ActualTransparencyLevel == WindowTransparencyLevel.Transparent;

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WindowStateProperty || e.Property == ActualTransparencyLevelProperty)
        {
            UpdateWindowChromeState();
        }
    }

    private void UpdateWindowChromeState()
    {
        bool maximized = WindowState == WindowState.Maximized;
        bool hasAlpha = HasTransparentCompositor();

        if (!hasAlpha && WindowFrameBorder?.Background != null)
        {
            Background = WindowFrameBorder.Background;
        }
        else if (hasAlpha)
        {
            Background = Brushes.Transparent;
        }

        if (WindowFrameBorder != null)
        {
            WindowFrameBorder.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);
        }
        if (ResizeHandlesLayer != null)
            ResizeHandlesLayer.IsVisible = !maximized;
        if (MaximizeGlyph != null)
            MaximizeGlyph.IsVisible = !maximized;
        if (RestoreGlyph != null)
            RestoreGlyph.IsVisible = maximized;
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        if (_openAnimationStarted)
            return;
        _openAnimationStarted = true;
        UpdateWindowChromeState();

        Dispatcher.UIThread.Post(() => _ = PlayOpenAnimationAsync(), DispatcherPriority.Loaded);
    }

    private async Task PlayOpenAnimationAsync()
    {
        _openAnimCts?.Cancel();
        _openAnimCts = new CancellationTokenSource();
        var ct = _openAnimCts.Token;

        try
        {
            // Yield one frame so X11/Weston maps the initial hidden window cleanly before tweening
            await Task.Delay(20, ct);

            if (HasTransparentCompositor())
            {
                WindowFrameBorder.Transitions = new Transitions
                {
                    new DoubleTransition
                    {
                        Property = OpacityProperty,
                        Duration = TimeSpan.FromMilliseconds(280),
                        Easing = new CubicEaseOut()
                    },
                    new TransformOperationsTransition
                    {
                        Property = RenderTransformProperty,
                        Duration = TimeSpan.FromMilliseconds(300),
                        Easing = new CubicEaseOut()
                    }
                };
                WindowFrameBorder.Opacity = 1.0;
                WindowFrameBorder.RenderTransform = TransformOperations.Parse("translateY(0px) scale(1)");
            }
            else
            {
                WindowFrameBorder.Transitions = null;
                WindowFrameBorder.Opacity = 1.0;
                WindowFrameBorder.RenderTransform = TransformOperations.Parse("translateY(0px) scale(1)");
            }

            // Reveal brand crest inside launch curtain
            LaunchBrandStack.Opacity = 1.0;
            LaunchBrandStack.RenderTransform = TransformOperations.Parse("translateY(0px) scale(1)");

            await Task.Delay(320, ct);

            // Smoothly dissolve launch curtain and settle main shell
            LaunchBrandStack.RenderTransform = TransformOperations.Parse("translateY(-6px) scale(1.05)");
            LaunchBrandStack.Opacity = 0.0;
            LaunchSplashOverlay.Opacity = 0.0;
            LaunchSplashOverlay.IsHitTestVisible = false;
            RootShellGrid.RenderTransform = TransformOperations.Parse("scale(1)");

            await Task.Delay(280, ct);
            LaunchSplashOverlay.IsVisible = false;
        }
        catch (OperationCanceledException)
        {
            // Interrupted by immediate close; ignore cleanly
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose || e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown)
            return;

        e.Cancel = true;
        if (_isClosingAnimated)
            return;

        if (WslgSession.IsActive && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
            !SecondaryWindows.TryCloseForExit(desktop.Windows))
            return;

        _isClosingAnimated = true;
        _openAnimCts?.Cancel();
        _ = PlayCloseAnimationAndExitAsync();
    }

    private async Task PlayCloseAnimationAndExitAsync()
    {
        try
        {
            WindowFrameBorder.IsHitTestVisible = false;

            if (HasTransparentCompositor())
            {
                WindowFrameBorder.Transitions = new Transitions
                {
                    new DoubleTransition
                    {
                        Property = OpacityProperty,
                        Duration = TimeSpan.FromMilliseconds(220),
                        Easing = new CubicEaseIn()
                    },
                    new TransformOperationsTransition
                    {
                        Property = RenderTransformProperty,
                        Duration = TimeSpan.FromMilliseconds(220),
                        Easing = new CubicEaseIn()
                    }
                };

                var scale = WindowState == WindowState.Maximized ? "0.97" : "0.95";
                WindowFrameBorder.RenderTransform = TransformOperations.Parse($"translateY(14px) scale({scale})");
                WindowFrameBorder.Opacity = 0.0;

                await Task.Delay(235);
            }
            else
            {
                // Graceful fallback on non-composited X11 desktops
                LaunchSplashOverlay.IsVisible = true;
                LaunchSplashOverlay.Opacity = 0.0;
                LaunchBrandStack.Opacity = 0.0;
                await Task.Delay(16);
                RootShellGrid.RenderTransform = TransformOperations.Parse("scale(0.96)");
                LaunchSplashOverlay.Opacity = 1.0;

                await Task.Delay(210);
            }
        }
        finally
        {
            _allowClose = true;
            Close();
        }
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        if (e.Source is Control ctrl && IsInsideButton(ctrl))
            return;
        BeginMoveDrag(e);
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control ctrl && IsInsideButton(ctrl))
            return;
        ToggleMaximize();
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreClick(object? sender, RoutedEventArgs e) =>
        ToggleMaximize();

    private void OnCloseClick(object? sender, RoutedEventArgs e) =>
        Close();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    private void OnResizePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        if (sender is Control { Tag: string tag } && Enum.TryParse<WindowEdge>(tag, out var edge))
        {
            BeginResizeDrag(edge, e);
        }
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
