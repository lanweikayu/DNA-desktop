using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using DnaLinuxDesktop;
using DnaLinuxDesktop.ViewModels;
using DnaLinuxDesktop.Views;

AppBuilder.Configure<CutTestApp>()
    .UsePlatformDetect()
    .SetupWithoutStarting();

using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
int errors = 0;
bool completed = false;
Dispatcher.UIThread.Post(async () =>
{
    if (!args.Contains("--versions-only"))
    {
        foreach (bool useMenu in new[] { true, false })
        {
            try { await CheckCut(useMenu); }
            catch (Exception ex) { Console.Error.WriteLine($"FAIL {(useMenu ? "context menu" : "Ctrl+X")}: {ex}"); errors++; }
        }
        try { HistoryTests.Run(); }
        catch (Exception ex) { Console.Error.WriteLine($"FAIL history: {ex}"); errors++; }
    }
    try { await SecondaryWindowTests.Run(); Console.WriteLine("PASS secondary window ownership, restoration and unsaved drafts"); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL secondary windows: {ex}"); errors++; }
    try { await CaptionTests.Run(); await VersionWindowTests.Run(); }
    catch (Exception ex) { Console.Error.WriteLine($"FAIL version window: {ex}"); errors++; }
    completed = true;
    stop.Cancel();
});
Dispatcher.UIThread.MainLoop(stop.Token);
if (!completed) Console.Error.WriteLine("FAIL: desktop test timed out");
return completed && errors == 0 ? 0 : 1;

static async Task CheckCut(bool useMenu)
{
    const string prefix = "first: ", suffix = " :last";
    string selection = $"剪🙂\n{Guid.NewGuid():N}";
    string original = prefix + selection + suffix, remaining = prefix + suffix;
    using var scratch = new ScratchDocument(original);
    var vm = new TextEditorViewModel(scratch.Path);
    var window = new TextEditorWindow { DataContext = vm };
    try
    {
        Console.WriteLine($"Starting {(useMenu ? "context menu" : "Ctrl+X")}");
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var editor = window.FindControl<TextBox>("EditorTextBox")!;
        var clipboard = window.Clipboard ?? throw new Exception("Missing desktop clipboard");
        editor.Focus();
        editor.SelectionStart = prefix.Length;
        editor.SelectionEnd = prefix.Length + selection.Length;
        Check(editor.SelectedText == selection, "pre-cut selection");
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        editor.TextChanged += (_, _) => { if (editor.Text == remaining) changed.TrySetResult(); };
        int cuts = 0;
        editor.AddHandler(TextBox.CuttingToClipboardEvent, (_, _) => cuts++, handledEventsToo: true);
        if (useMenu)
        {
            var flyout = editor.ContextFlyout as MenuFlyout ?? throw new Exception("Missing text edit flyout");
            flyout.ShowAt(editor);
            Dispatcher.UIThread.RunJobs();
            var cut = flyout.Items.OfType<MenuItem>().Single(item =>
                item.InputGesture?.Key == Key.X || Equals(item.Header, "Cut"));
            var command = cut.Command ?? throw new Exception("Unbound Cut command");
            Check(command.CanExecute(cut.CommandParameter), "Cut menu enabled");
            command.Execute(cut.CommandParameter);
            flyout.Hide();
        }
        else
        {
            editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.X, KeyModifiers = KeyModifiers.Control });
        }
        Dispatcher.UIThread.RunJobs();
        Check(cuts == 1, "one routed cut");
        // Don't start a second X11 selection read while the application is reading.
        await Task.WhenAny(changed.Task, Task.Delay(TimeSpan.FromSeconds(4)));
        Check(await clipboard.GetTextAsync().WaitAsync(TimeSpan.FromSeconds(3)) == selection, "clipboard payload");
        Check(editor.Text == remaining && vm.Content == remaining && vm.IsDirty, "post-cut text and binding");
        Check(editor.CaretIndex == prefix.Length && editor.SelectionStart == editor.SelectionEnd, "collapsed selection");
        Shortcut(editor, Key.Z);
        Check(editor.Text == original && vm.Content == original && !vm.IsDirty, "one-step undo");
        Shortcut(editor, Key.Y);
        Check(editor.Text == remaining && vm.Content == remaining && vm.IsDirty, "one-step redo");
        Check(vm.SaveDocument() && !vm.IsDirty && File.ReadAllText(scratch.Path) == remaining, "saved text");
        // Copy remains non-destructive, and guarded cuts must not replace its payload.
        editor.SelectionStart = 0;
        editor.SelectionEnd = prefix.Length;
        editor.Copy();
        Check(await clipboard.GetTextAsync().WaitAsync(TimeSpan.FromSeconds(3)) == prefix, "Copy payload");
        editor.SelectionStart = editor.SelectionEnd = prefix.Length;
        Check(!editor.CanCut, "empty selection cannot cut");
        editor.Cut();
        editor.IsReadOnly = true;
        editor.SelectionStart = prefix.Length;
        editor.SelectionEnd = remaining.Length;
        Check(!editor.CanCut, "read-only cannot cut");
        editor.Cut();
        Check(await clipboard.GetTextAsync().WaitAsync(TimeSpan.FromSeconds(3)) == prefix, "guarded cuts preserve clipboard");
        Check(editor.Text == remaining && vm.Content == remaining && !vm.IsDirty, "guarded edits preserve document");
        Console.WriteLine($"PASS {(useMenu ? "context menu" : "Ctrl+X")}");
    }
    finally { window.Close(); }

    void Check(bool ok, string what)
    {
        if (!ok) throw new Exception($"{(useMenu ? "context menu" : "Ctrl+X")}: {what}");
    }
}

static void Shortcut(TextBox editor, Key key)
{
    editor.Focus();
    editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,
        Key = key, KeyModifiers = KeyModifiers.Control });
    Dispatcher.UIThread.RunJobs();
}

// Load the actual app resources, without initializing user settings or the main window.
sealed class CutTestApp : App
{
    public override void OnFrameworkInitializationCompleted() { }
}

sealed class ScratchDocument : IDisposable
{
    readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("dna-cut-");
    public string Path => System.IO.Path.Combine(directory.FullName, "document.txt");
    public ScratchDocument(string text) => File.WriteAllText(Path, text);
    public void Dispose() => directory.Delete(recursive: true);
}
