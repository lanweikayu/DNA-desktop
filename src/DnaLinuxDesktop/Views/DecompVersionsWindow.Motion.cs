using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace DnaLinuxDesktop.Views;

public partial class DecompVersionsWindow
{
    // The window owns its timers. No animation holds up data loading or captures a later window.
    private Motion? _shellMotion, _contentMotion;
    private bool _closed, _readOnlyLoad;
    private readonly bool _motionEnabled = !Flag("DNA_REDUCE_MOTION") && !Flag("LIBGL_ALWAYS_SOFTWARE")
        && Environment.GetEnvironmentVariable("GTK_ANIMATIONS") != "0";
    private static bool Flag(string name) => Environment.GetEnvironmentVariable(name)?.ToLowerInvariant() is "1" or "true" or "yes" or "on";

    private void AttachMotion()
    {
        Opened += LoadOnFirstOpen;
        async void LoadOnFirstOpen(object? sender, EventArgs e)
        {
            Opened -= LoadOnFirstOpen;
            if (_motionEnabled) _shellMotion = new Motion(VersionShell, .65, 1, 6, 0, 155);
            await Run(Load, readOnly: true);
        }
        Closing += (_, e) => {
            // Delegate dismissal directly to the native window. Do not dim or disable
            // the visual tree or post a second Close while a large patch is displayed.
            if (e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown or WindowCloseReason.OwnerWindowClosing) return;
            if (_busy && !_readOnlyLoad) e.Cancel = true;
        };
        Closed += (_, _) => {
            _closed = true; _listGeneration++; _patchGeneration++;
            _contentMotion?.Stop(); _shellMotion?.Stop();
        };
    }

    private void Reveal(Control content)
    {
        if (!_motionEnabled || _closed) return;
        _contentMotion?.Stop(reset: true);
        _contentMotion = new Motion(content, .78, 1, 0, 0, 95);
    }

    private sealed class Motion
    {
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
        private readonly Control _target;
        public Motion(Control target, double from, double to, double yFrom, double yTo, int milliseconds)
        {
            _target = target;
            var transform = yFrom != 0 || yTo != 0 ? new TranslateTransform(0, yFrom) : null;
            if (transform != null) target.RenderTransform = transform;
            target.Opacity = from;
            var elapsed = Stopwatch.StartNew();
            _timer.Tick += (_, _) => {
                var t = Math.Min(1, elapsed.Elapsed.TotalMilliseconds / milliseconds);
                var eased = 1 - Math.Pow(1 - t, 3);
                target.Opacity = from + (to - from) * eased;
                if (transform != null) transform.Y = yFrom + (yTo - yFrom) * eased;
                if (t < 1) return;
                Stop(); target.Opacity = to;
                if (transform != null && yTo == 0) target.RenderTransform = null;
            };
            _timer.Start();
        }
        public void Stop(bool reset = false) { _timer.Stop(); if (reset) _target.Opacity = 1; }
    }
}
