using System.Diagnostics;
using System.IO.Compression;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DnaLinuxDesktop.Services;
using DnaLinuxDesktop.ViewModels;
using DnaLinuxDesktop.Views;

static class SecondaryWindowTests
{
    public static async Task Run()
    {
        using var scratch = new ScratchDocument("original");
        var settings = SettingsService.Instance.Current;
        var oldBase = settings.ProjectBaseDirectory;
        var distro = Environment.GetEnvironmentVariable("WSL_DISTRO_NAME");
        try
        {
            settings.ProjectBaseDirectory = Path.GetDirectoryName(scratch.Path);
            await CheckWorkspace(distro);
        }
        finally
        {
            Environment.SetEnvironmentVariable("WSL_DISTRO_NAME", distro);
            settings.ProjectBaseDirectory = oldBase;
        }
    }

    static async Task CheckWorkspace(string? distro)
    {
        var vm = new WorkspaceViewModel(() => { });
        var project = Path.Combine(AppPaths.ProjectsRootDir, "DNA_test");
        vm.LoadProject(Path.GetFileName(project), project);
        var tree = Path.Combine(project, "decomp");
        var diskFile = Path.Combine(tree, "草稿.txt");
        File.WriteAllText(diskFile, "original");
        var archiveFile = Path.Combine(tree, "归档.zip");
        using (var archive = ZipFile.Open(archiveFile, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("草稿.txt").Open()))
            writer.Write("archived");
        vm.FileManager.NavigateTo(tree);

        var view = new WorkspaceView { DataContext = vm };
        var owner = new Window { Content = view, Width = 1000, Height = 640 };
        owner.Show();
        try
        {
            var versionsButton = view.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Text == vm.L["MenuVersions"]).FindAncestorOfType<Button>()!;
            var display = Environment.GetEnvironmentVariable("DISPLAY") ?? "";
            if (!string.IsNullOrEmpty(distro) && File.Exists("/mnt/wslg/versions.txt") &&
                System.Text.RegularExpressions.Regex.IsMatch(display, @"^(unix)?:0(\.[0-9]+)?$"))
                await CheckWindowPolicy(true, vm, owner, versionsButton, diskFile, archiveFile);
            Environment.SetEnvironmentVariable("WSL_DISTRO_NAME", null);
            await CheckWindowPolicy(false, vm, owner, versionsButton, diskFile, archiveFile);
        }
        finally
        {
            owner.Close();
        }
    }

    static async Task CheckWindowPolicy(bool wslg, WorkspaceViewModel vm, Window owner, Button versionsButton,
        string diskFile, string archiveFile)
    {
        var windows = new List<Window>();
        using var watch = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (!windows.Contains(window)) windows.Add(window);
        });
        try
        {
            Invoke(versionsButton);
            await Until(() => windows.OfType<DecompVersionsWindow>().Any(w => w.IsVisible), "versions opens");
            var versions = windows.OfType<DecompVersionsWindow>().Single();
            Check(wslg ? versions.Owner == null : owner.OwnedWindows.Contains(versions), "versions window ownership");
            if (wslg)
            {
                var initialize = versions.FindControl<Button>("InitButton")!;
                await Until(() => initialize.IsEffectivelyVisible && initialize.IsEffectivelyEnabled, "version setup is ready");
                var panel = versions.FindControl<Grid>("Panel")!;
                bool reloaded = false;
                void DetectReload(object? _, AvaloniaPropertyChangedEventArgs e)
                {
                    // The version overview disables the panel synchronously before reading Git.
                    if (e.Property == InputElement.IsEnabledProperty && !panel.IsEnabled) reloaded = true;
                }
                panel.PropertyChanged += DetectReload;
                versions.WindowState = WindowState.Minimized;
                Invoke(versionsButton);
                await Until(() => versions.IsVisible && versions.WindowState != WindowState.Minimized,
                    "restore the same versions window");
                panel.PropertyChanged -= DetectReload;
                Check(windows.OfType<DecompVersionsWindow>().Count() == 1, "single versions window");
                Check(!reloaded && initialize.IsEffectivelyEnabled, "restore without reloading version data");

                Invoke(initialize);
                await Until(() => versions.OwnedWindows.Count == 1, "confirmation belongs to restored versions window");
                versions.OwnedWindows.Single().Close();
            }
            versions.Close();
            await Until(() => !versions.IsVisible && owner.IsVisible && owner.OwnedWindows.Count == 0,
                "workspace remains usable after closing versions");

            var file = vm.FileManager.Entries.Single(item => item.FullPath == diskFile);
            vm.FileManager.OpenEntry(file);
            await Until(() => windows.OfType<TextEditorWindow>().Any(w => w.IsVisible), "disk editor opens");
            var disk = windows.OfType<TextEditorWindow>().Single();
            Check(disk.Owner == null, "disk editor is independent");
            if (wslg)
                await CheckDraft(disk, () => vm.FileManager.OpenEntry(file), windows, "disk draft");
            else
            {
                vm.FileManager.OpenEntry(file);
                await Until(() => windows.OfType<TextEditorWindow>().Count() == 2, "ordinary desktop allows independent editors");
            }
            Check(File.ReadAllText(diskFile) == "original", "disk draft stays unsaved");
            if (!wslg) return;

            var zip = vm.FileManager.Entries.Single(item => item.FullPath == archiveFile);
            vm.FileManager.OpenEntry(zip);
            await Until(() => windows.OfType<ArchivePreviewWindow>().Any(w => w.IsVisible), "archive opens");
            var preview = windows.OfType<ArchivePreviewWindow>().Single();
            var archiveVm = (ArchivePreviewViewModel)preview.DataContext!;
            var entry = archiveVm.VisibleEntries.Single(item => item.FullPath == "草稿.txt");
            archiveVm.OpenItem(entry);
            await Until(() => windows.OfType<TextEditorWindow>().Count() == 2, "member opens separately from namesake on disk");
            var member = windows.OfType<TextEditorWindow>().Single(w => w != disk);
            await CheckDraft(member, () => archiveVm.OpenItem(entry), windows, "archive draft");
            using var archive = ZipFile.OpenRead(archiveFile);
            using var reader = new StreamReader(archive.Entries.Single().Open());
            Check(reader.ReadToEnd() == "archived", "archive draft stays unsaved");
        }
        finally
        {
            foreach (var window in windows.AsEnumerable().Reverse().ToArray())
            {
                if (!window.IsVisible) continue;
                window.Close();
                if (window is TextEditorWindow { DataContext: TextEditorViewModel { IsUnsavedConfirmOpen: true } })
                {
                    Invoke(window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("danger-btn")));
                    await Until(() => !window.IsVisible, "discard test draft");
                }
            }
        }
    }

    static async Task CheckDraft(TextEditorWindow editor, Action reopen, List<Window> windows, string draft)
    {
        var box = editor.FindControl<TextBox>("EditorTextBox")!;
        box.Text = draft;
        var document = (TextEditorViewModel)editor.DataContext!;
        await Until(() => document.IsDirty && document.Content == draft, "edit bound text");
        var count = windows.OfType<TextEditorWindow>().Count();
        editor.WindowState = WindowState.Minimized;
        reopen();
        await Until(() => editor.WindowState != WindowState.Minimized, "restore existing " + draft);
        Check(windows.OfType<TextEditorWindow>().Count() == count && ReferenceEquals(document, editor.DataContext)
            && box.Text == draft && document.IsDirty, "preserve instance and " + draft);
    }

    static void Invoke(Button button) =>
        ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(button)!).Invoke();

    static async Task Until(Func<bool> condition, string description)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(4))
            await Task.Delay(20);
        Check(condition(), description);
    }

    static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
    }
}
