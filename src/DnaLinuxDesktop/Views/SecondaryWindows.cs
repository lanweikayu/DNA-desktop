using Avalonia.Controls;
using DnaLinuxDesktop.Services;
using DnaLinuxDesktop.ViewModels;

namespace DnaLinuxDesktop.Views;

// Use independent top-level windows on WSLg so minimizing a tool does not
// disable the workspace. Each key stays registered until the window closes.
internal static class SecondaryWindows
{
    private static readonly Dictionary<string, DecompVersionsWindow> Versions = new(StringComparer.Ordinal);
    private static readonly Dictionary<(string Path, string? Entry), TextEditorWindow> Editors = new();

    private static void Restore(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        if (window.OwnedWindows.LastOrDefault(w => w.IsVisible) is { } dialog)
        {
            // Remapping a modal window would end its ShowDialog task.
            if (dialog.WindowState == WindowState.Minimized)
                dialog.WindowState = WindowState.Normal;
            dialog.Activate();
            return;
        }
        // WSLg can leave XWayland's state at Normal while the Windows host is
        // iconic. Activate and changing WindowState alone cannot restore it.
        // Remap this same top-level, preserving its controls and view model.
        window.Hide();
        window.Show();
        window.Activate();
    }

    public static bool TryCloseForExit(IEnumerable<Window> windows)
    {
        var tools = windows.Where(w => w is TextEditorWindow or DecompVersionsWindow or ArchivePreviewWindow).ToArray();
        foreach (var window in tools)
        {
            if (window.OwnedWindows.Any(w => w.IsVisible))
            {
                Restore(window);
                return false;
            }
            if (window is TextEditorWindow { DataContext: TextEditorViewModel { IsDirty: true, CanSave: true } })
            {
                Restore(window);
                window.Close(); // Reuses the editor's save/discard/cancel prompt.
                return false;
            }
        }
        foreach (var window in tools)
        {
            window.Close();
            if (window.IsVisible)
            {
                Restore(window);
                return false;
            }
        }
        return true;
    }

    public static void OpenVersions(string decompPath, Window owner, WorkspaceViewModel workspace)
    {
        var path = Path.GetFullPath(decompPath);
        if (Versions.TryGetValue(path, out var open))
        {
            Restore(open);
            return;
        }
        if (workspace.Terminal.IsBusy) return;
        var project = Path.GetDirectoryName(path)!;
        var window = new DecompVersionsWindow(path);
        window.TreeUpdated += () =>
        {
            if (workspace.ProjectPath == project)
                workspace.FileManager.NotifyExternalModification(project);
        };
        window.Closed += (_, _) => Versions.Remove(path);
        Versions.Add(path, window);
        FileManagerView.ShowCenteredDetached(window, owner);
    }

    public static void OpenEditor(Window? owner, string filePath, string? archiveEntry, Func<TextEditorViewModel> create)
    {
        var key = (Path.GetFullPath(filePath), archiveEntry);
        if (WslgSession.IsActive && Editors.TryGetValue(key, out var open))
        {
            Restore(open);
            return;
        }
        var window = new TextEditorWindow { DataContext = create() };
        if (WslgSession.IsActive)
        {
            Editors.Add(key, window);
            window.Closed += (_, _) => Editors.Remove(key);
        }
        FileManagerView.ShowCenteredDetached(window, owner);
    }
}
