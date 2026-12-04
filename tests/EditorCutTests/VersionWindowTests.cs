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
        var binary = Path.Combine(tree, "zzz.bin"); File.WriteAllBytes(binary,[0,1,2]);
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
            var declined = await Open("InitButton"); declined.Close(); await Ready();
            Check(!Directory.Exists(Path.Combine(tree,".git")), "Opening/cancelling must not initialize");
            await Confirm("InitButton"); var commits = Control<ListBox>("Commits"); Check(commits.Items.Count==1,"Initial snapshot");
            await Confirm("BranchButton", "ui-check");
            var branches=Control<ComboBox>("Branches"); branches.SelectedItem=branches.Items.OfType<VersionBranch>().Single(b=>b.Name=="ui-check");
            await Confirm("SwitchButton");
            File.WriteAllText(file,"second\n"); File.WriteAllBytes(binary,[0,3,4,5]); Click(Control<Button>("RefreshButton")); await Wait(() => Control<Button>("CommitButton").IsEnabled); await Ready();
            await Confirm("CommitButton", "Change the sample", "UI exercise");
            var changed=commits.Items.OfType<VersionCommit>().Single(c => c.Message.Contains("UI exercise")); commits.SelectedItem=changed;
            var diff=await Open("DiffButton"); await Wait(() => diff.GetVisualDescendants().OfType<TextBox>().Any(b => b.Text?.Contains("+second")==true)); var list = diff.GetVisualDescendants().OfType<ListBox>().Single();
            var blob = list.Items.OfType<VersionFile>().Single(f => f.Path == "zzz.bin"); list.SelectedItem = blob;
            await Wait(() => diff.GetVisualDescendants().OfType<TextBox>().Any(b => b.Text?.Contains("3 B → 4 B")==true && b.Text.Contains(blob.OldBlob!) && b.Text.Contains(blob.NewBlob!))); diff.Close(); await Ready();
            commits.SelectedItem=commits.Items.OfType<VersionCommit>().Single(c => c.Parents.Length==0);
            var initialDiff = await Open("DiffButton"); await Wait(() => initialDiff.GetVisualDescendants().OfType<TextBox>().Any(b => b.Text?.Contains("+first")==true)); initialDiff.Close(); await Ready();
            await Confirm("PreviewButton"); Check(File.ReadAllText(file)=="first\n", "Preview must restore snapshot bytes");
            await Confirm("ReturnButton"); Check(File.ReadAllText(file)=="second\n", "Return must restore branch bytes");
            await Confirm("RestoreButton"); Check(File.ReadAllText(file)=="first\n" && commits.Items.Count==3 && window.WorktreeChanged,"Permanent restore must preserve history");
            File.WriteAllText(file,"uncommitted\n");
            var cancelDelete = await Open("DeleteHistoryButton");
            Click(cancelDelete.GetVisualDescendants().OfType<Button>().Single(b => b.IsCancel)); await Ready();
            Check(Directory.Exists(Path.Combine(tree,".git")) && File.ReadAllText(file)=="uncommitted\n", "Cancel must leave history and files intact");
            await Confirm("DeleteHistoryButton");
            Check(Control<StackPanel>("Setup").IsVisible && !Directory.Exists(Path.Combine(tree,".git")) && File.ReadAllText(file)=="uncommitted\n", "Delete must return to setup without changing current files");
            Console.WriteLine("PASS version window: opt-in/cancel, branch, commit, diff, preview/return, restore and history deletion");
        } finally { window.Close(); tmp.Delete(true); }
    }
}
