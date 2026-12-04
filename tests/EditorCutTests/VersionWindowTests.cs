using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DnaLinuxDesktop.Services;
using DnaLinuxDesktop.Views;

static class VersionWindowTests
{
    public static async Task Run()
    {
        var tmp = Directory.CreateTempSubdirectory("dna-versions-ui-");
        var tree = tmp.CreateSubdirectory("decomp").FullName;
        var file = Path.Combine(tree, "version.txt"); File.WriteAllText(file,"first\n");
        var samples = new[] {
            ("w-build.prop", "ro.build.id=OLD", "ro.build.id=NEW"),
            ("w-notes.TXT", "旧设置", "新设置"), ("w-config.json", "  \"debug\": false", "  \"debug\": true"),
            ("w-readme.md", "# Before", "# After"), ("w-values.xml", "<v>old</v>", "<v>new</v>")
        };
        foreach (var (path, before, _) in samples) File.WriteAllText(Path.Combine(tree,path), "stable context\n" + before + "\n");
        var binary = Path.Combine(tree, "zzz.bin"); File.WriteAllBytes(binary,[0,1,2]);
        // Exercise real mapped windows without altering the desktop user's settings.
        var flags = new[] { "DNA_REDUCE_MOTION", "LIBGL_ALWAYS_SOFTWARE", "GTK_ANIMATIONS" };
        var original = flags.Select(Environment.GetEnvironmentVariable).ToArray();
        try {
            foreach (var flag in flags) Environment.SetEnvironmentVariable(flag, null);
            foreach (var flag in new string?[] { null, null, "DNA_REDUCE_MOTION", "LIBGL_ALWAYS_SOFTWARE", "GTK_ANIMATIONS" }) {
                if (flag != null) Environment.SetEnvironmentVariable(flag, flag == "GTK_ANIMATIONS" ? "0" : "1");
                var transient = new DecompVersionsWindow(tree);
                var shell = transient.FindControl<Grid>("VersionShell")!;
                int closing = 0, closed = 0;
                transient.Closing += (_,_) => closing++;
                var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                transient.Closed += (_,_) => { closed++; finished.TrySetResult(); };
                transient.Show();
                Check(flag == null ? shell.Opacity < 1 && shell.RenderTransform is TranslateTransform : shell.Opacity == 1 && shell.RenderTransform == null, "Open motion setting: " + flag);
                transient.Close();
                Check(!transient.IsVisible && shell.IsEnabled && closing == 1 && closed == 1,
                    "A single native close must dismiss immediately without disabling the visual tree: " + flag);
                await finished.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Check(closed == 1 && !Directory.Exists(Path.Combine(tree,".git")), "Rapid close must complete exactly once without initializing");
                if (flag != null) Environment.SetEnvironmentVariable(flag, null);
            }
        } finally { for (int i=0; i<flags.Length; i++) Environment.SetEnvironmentVariable(flags[i], original[i]); }
        Console.WriteLine("PASS version window: repeated opens, single immediate native close during load in normal, reduced and software modes");
        var window = new DecompVersionsWindow(tree);
        T Control<T>(string name) where T:Control => window.FindControl<T>(name) ?? throw new Exception(name);
        var panel = Control<Grid>("Panel");
        async Task Wait(Func<bool> ready) { var limit = DateTime.UtcNow.AddSeconds(6); while (!ready()) { if (DateTime.UtcNow > limit) throw new Exception("Timed out: " + Control<TextBlock>("Notice").Text); await Task.Delay(25); } }
        async Task Ready() { await Wait(() => panel.IsEnabled); if (!string.IsNullOrEmpty(Control<TextBlock>("Notice").Text)) throw new Exception(Control<TextBlock>("Notice").Text); }
        static void Click(Button b) { if (!b.IsEffectivelyEnabled) throw new Exception("Disabled: " + b.Name); ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(b)!).Invoke(); }
        async Task<Window> Open(string button) { Click(Control<Button>(button)); await Wait(() => window.OwnedWindows.Count > 0); return window.OwnedWindows[0]; }
        async Task Confirm(string button, params string[] values) { var modal = await Open(button); var inputs = modal.GetVisualDescendants().OfType<TextBox>().ToArray(); for (int i=0;i<values.Length;i++) inputs[i].Text=values[i]; var ok = modal.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ConfirmAction"); await Wait(() => ok.IsEffectivelyEnabled); Click(ok); await Wait(() => window.OwnedWindows.Count == 0); await Ready(); }
        static void Check(bool value, string message) { if (!value) throw new Exception(message); }
        try {
            window.Show(); await Wait(() => Control<StackPanel>("Setup").IsVisible); await Ready();
            var declined = await Open("InitButton");
            window.Close();
            Check(window.IsVisible && !Directory.Exists(Path.Combine(tree,".git")), "Window close must not accept initialization");
            if (declined.IsVisible) declined.Close(); await Ready();
            Check(!Directory.Exists(Path.Combine(tree,".git")), "Opening/cancelling must not initialize");
            await Confirm("InitButton"); var commits = Control<ListBox>("Commits"); Check(commits.Items.Count==1,"Initial snapshot");
            var patch = Control<DiffTextView>("Patch"); var files = Control<ListBox>("Changes");
            await Wait(() => patch.Text?.Contains("+first") == true);
            if (original[0] == null && original[1] == null && original[2] != "0") {
                bool sawReveal = false;
                void OnOpacity(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e) { if (e.Property == Avalonia.Visual.OpacityProperty && patch.Opacity < 1) sawReveal = true; }
                patch.PropertyChanged += OnOpacity;
                files.SelectedItem = files.Items.OfType<VersionFile>().Single(f => f.Path == "w-build.prop");
                await Wait(() => sawReveal && patch.Opacity == 1 && patch.Text?.Contains("ro.build.id=OLD") == true);
                patch.PropertyChanged -= OnOpacity;
            }
            static void CheckColors(DiffTextView view, string before, string after) {
                bool dark = view.ActualThemeVariant == ThemeVariant.Dark;
                var red = Color.Parse(dark ? "#FDA4A4" : "#B91C1C"); var green = Color.Parse(dark ? "#86EFAC" : "#166534");
                var normal = ((ISolidColorBrush)view.Foreground!).Color;
                var seen = new HashSet<string>();
                foreach (var line in view.TextLayout.TextLines) {
                    var runs = line.TextRuns.Where(r => r.Text.Length > 0 && !string.IsNullOrEmpty(r.Text.ToString().TrimEnd('\r','\n'))).ToArray();
                    string text = string.Concat(runs.Select(r => r.Text.ToString())).TrimEnd('\r','\n');
                    var expected = text == "-" + before ? red : text == "+" + after ? green : normal;
                    foreach (var run in runs) Check((run.Properties?.ForegroundBrush as ISolidColorBrush)?.Color == expected, $"Wrong {view.ActualThemeVariant} color: {text}");
                    seen.Add(text);
                }
                Check(seen.Contains("-"+before) && seen.Contains("+"+after) && seen.Any(t => t.StartsWith("--- ")) && seen.Any(t => t.StartsWith("+++ ")), "Missing colored lines or headers");
                view.SelectAll(); Check(view.SelectedText == view.Text, "Selection must preserve complete unified patch for copying");
                view.SelectionEnd = view.SelectionStart;
            }
            async Task VerifyRenderedLines(string scope) {
                foreach (var (path, before, after) in samples) {
                    files.SelectedItem = files.Items.OfType<VersionFile>().Single(f => f.Path == path);
                    await Wait(() => patch.IsEffectivelyVisible && patch.Bounds.Height > 0 && patch.Text?.StartsWith("--- ") == true &&
                        patch.Text.Contains("-" + before + "\n") && patch.Text.Contains("+" + after + "\n"));
                    CheckColors(patch, before, after);
                    Console.WriteLine($"PASS rendered {scope} {path}: -{before} / +{after}");
                }
            }
            await Confirm("BranchButton", "ui-check");
            var branches=Control<ComboBox>("Branches"); branches.SelectedItem=branches.Items.OfType<VersionBranch>().Single(b=>b.Name=="ui-check");
            await Confirm("SwitchButton");
            foreach (var (path, _, after) in samples) File.WriteAllText(Path.Combine(tree,path), "stable context\n" + after + "\n");
            File.WriteAllText(file,"second\n"); File.WriteAllBytes(binary,[0,3,4,5]); Click(Control<Button>("RefreshButton")); await Wait(() => Control<Button>("CommitButton").IsEnabled); await Ready();
            await Wait(() => patch.Text?.Contains("-first") == true && patch.Text.Contains("+second"));
            window.RequestedThemeVariant = ThemeVariant.Light;
            await VerifyRenderedLines("pending");
            files.SelectedItem = files.Items.OfType<VersionFile>().Single(f => f.Path == "zzz.bin");
            await Wait(() => patch.Text?.Contains("3 B → 4 B") == true);
            await Confirm("CommitButton", "Change the sample", "UI exercise");
            var changed=commits.Items.OfType<VersionCommit>().Single(c => c.Message.Contains("UI exercise")); Check(Equals(commits.SelectedItem,changed),"New commit must automatically show its own differences");
            await Wait(() => patch.Text?.Contains("-first") == true && patch.Text.Contains("+second"));
            window.RequestedThemeVariant = ThemeVariant.Dark;
            await VerifyRenderedLines("commit");
            var diff=await Open("DiffButton"); await Wait(() => diff.GetVisualDescendants().OfType<DiffTextView>().Any(b => b.Text?.Contains("+second")==true)); var list = diff.GetVisualDescendants().OfType<ListBox>().Single();
            CheckColors(diff.GetVisualDescendants().OfType<DiffTextView>().Single(), "first", "second");
            var blob = list.Items.OfType<VersionFile>().Single(f => f.Path == "zzz.bin"); list.SelectedItem = blob;
            await Wait(() => diff.GetVisualDescendants().OfType<DiffTextView>().Any(b => b.Text?.Contains("3 B → 4 B")==true && b.Text.Contains(blob.OldBlob!) && b.Text.Contains(blob.NewBlob!))); diff.Close(); await Ready();
            void SelectRoot() => commits.SelectedItem=commits.Items.OfType<VersionCommit>().Single(c => c.Parents.Length==0);
            SelectRoot();
            await Wait(() => patch.Text?.Contains("+first") == true && !patch.Text.Contains("+second"));
            var initialDiff = await Open("DiffButton"); await Wait(() => initialDiff.GetVisualDescendants().OfType<DiffTextView>().Any(b => b.Text?.Contains("+first")==true)); initialDiff.Close(); await Ready();
            await Confirm("PreviewButton"); Check(File.ReadAllText(file)=="first\n" && commits.Items.Count==3 && ((VersionCommit)commits.SelectedItem!).Parents.Contains(changed.Hash), "Temporary rollback appends a compensating commit without removing its parent");
            await Confirm("ReturnButton"); Check(File.ReadAllText(file)=="second\n" && commits.Items.Count==4, "Return appends restoring commit");
            SelectRoot();
            await Confirm("PreviewButton"); File.WriteAllText(file, "preview edits\n");
            var untracked = Path.Combine(tree, "temporary.txt"); File.WriteAllText(untracked, "temporary");
            Click(Control<Button>("RefreshButton")); await Wait(() => !Control<Button>("ReturnButton").IsEnabled); await Ready();
            var cancelHead = await Open("HeadButton");
            Check(cancelHead.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "ui-check"), "Confirm original branch destination");
            cancelHead.Close(); await Ready(); Check(File.Exists(untracked) && File.ReadAllText(file) == "preview edits\n", "Cancelled discard must leave edits intact");
            await Confirm("HeadButton"); Check(!File.Exists(untracked) && File.ReadAllText(file) == "second\n" && !Control<Button>("ReturnButton").IsVisible, "Discard and return to original HEAD");
            SelectRoot(); var declineRollback = await Open("RestoreButton"); declineRollback.Close(); await Ready();
            Check(File.ReadAllText(file)=="second\n" && commits.Items.Count==6, "Cancelled permanent rollback preserves six commits");
            await Confirm("RestoreButton"); Check(File.ReadAllText(file)=="first\n" && commits.Items.Count==1 && window.WorktreeChanged,"Permanent rollback truncates branch history");
            File.WriteAllText(file,"uncommitted\n");
            var cancelDelete = await Open("DeleteHistoryButton");
            Click(cancelDelete.GetVisualDescendants().OfType<Button>().Single(b => b.IsCancel)); await Ready();
            Check(Directory.Exists(Path.Combine(tree,".git")) && File.ReadAllText(file)=="uncommitted\n", "Cancel must leave history and files intact");
            await Confirm("DeleteHistoryButton");
            Check(Control<StackPanel>("Setup").IsVisible && !Directory.Exists(Path.Combine(tree,".git")) && File.ReadAllText(file)=="uncommitted\n", "Delete must return to setup without changing current files");
            Console.WriteLine("PASS version window: opt-in/cancel, branch, inline worktree/root/commit diffs, preview/return, confirmed discard, restore and history deletion");
        } finally { window.Close(); await Wait(() => !window.IsVisible); tmp.Delete(true); }
    }
}
