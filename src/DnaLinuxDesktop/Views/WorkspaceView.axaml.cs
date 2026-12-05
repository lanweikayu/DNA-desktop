using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using DnaLinuxDesktop.ViewModels;
using DnaLinuxDesktop.Services;

namespace DnaLinuxDesktop.Views;

public partial class WorkspaceView : UserControl
{
    private WorkspaceViewModel? _boundVm;
    private CancellationTokenSource? _animCts;

    public WorkspaceView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundVm != null)
            _boundVm.PropertyChanged -= OnVmPropertyChanged;

        _boundVm = DataContext as WorkspaceViewModel;
        if (_boundVm != null)
            _boundVm.PropertyChanged += OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceViewModel.SelectedAction) && _boundVm?.HasSelectedAction == true)
        {
            if (ActionBodyScrollViewer != null)
                ActionBodyScrollViewer.Offset = Vector.Zero;
            PlayActionDetailTransition();
        }
    }

    private void PlayActionDetailTransition()
    {
        if (ActionDetailPanel == null) return;
        _animCts?.Cancel();
        _animCts?.Dispose();
        _animCts = new CancellationTokenSource();

        var anim = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(200),
            Easing = new CubicEaseOut(),
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0d),
                    Setters =
                    {
                        new Setter(OpacityProperty, 0d),
                        new Setter(TranslateTransform.YProperty, 12d)
                    }
                },
                new KeyFrame
                {
                    Cue = new Cue(1d),
                    Setters =
                    {
                        new Setter(OpacityProperty, 1d),
                        new Setter(TranslateTransform.YProperty, 0d)
                    }
                }
            }
        };

        _ = anim.RunAsync(ActionDetailPanel, _animCts.Token);
    }

    private async void OnVersionsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not WorkspaceViewModel vm ||
            TopLevel.GetTopLevel(this) is not Window owner) return;
        var decomp = Path.Combine(vm.ProjectPath, "decomp");
        if (WslgSession.IsActive)
        {
            SecondaryWindows.OpenVersions(decomp, owner, vm);
            return;
        }
        if (vm.Terminal.IsBusy) return;
        var window = new DecompVersionsWindow(decomp);
        await window.ShowDialog(owner);
        if (window.WorktreeChanged)
        {
            vm.FileManager.Refresh();
            await vm.RefreshActiveActionListAsync();
        }
    }

    private async void OnBrowseBinFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not WorkspaceViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择刷机包 (.zip) 或 payload.bin",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("OTA ROM / Payload") { Patterns = new[] { "*.zip", "*.bin" } },
                FilePickerFileTypes.All
            }
        });

        if (files.Count > 0)
        {
            var localPath = files[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(localPath))
                vm.BinLocalPath = localPath;
        }
    }
}
