using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using DnaLinuxDesktop.ViewModels;
using DnaLinuxDesktop.Views;

static class HistoryTests
{
    public static void Run()
    {
        const string a = "opened A", b = "saved B", c = "edited C", d = "branch D";
        using var file = new ScratchDocument(a);
        int saves = 0;
        var vm = new TextEditorViewModel(file.Path, () => saves++);
        var window = new TextEditorWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();
            var box = window.FindControl<TextBox>("EditorTextBox")!;
            var back = Button("HistoryBackButton");
            var next = Button("HistoryForwardButton");
            var opened = Button("RestoreOpenedButton");
            var saved = Button("RestoreSavedButton");
            State(a, a, false);
            Require(!back.IsEffectivelyEnabled && !next.IsEffectivelyEnabled, "history empty on open");
            Edit(b);
            KeyPress(Key.S);
            Require(saves == 1, "Ctrl+S saved exactly once");
            State(b, b, false);
            Edit(c);
            State(c, b, true);
            Click(opened); State(a, b, true);
            Click(back); State(c, b, true);
            Click(next); State(a, b, true);
            Click(saved); State(b, b, false);
            Click(back); State(a, b, true);
            Click(next); State(b, b, false);
            foreach (var expected in new[] { a, c, b, a }) { Click(back); State(expected, b, expected != b); }
            Require(!back.IsEffectivelyEnabled, "back disabled at opened document");
            KeyPress(Key.Z); State(a, b, true);
            Click(next); State(b, b, false);
            Edit(d); State(d, b, true);
            Require(!next.IsEffectivelyEnabled, "new edit discards old redo branch");
            Click(back); State(b, b, false);
            Click(next); State(d, b, true);
            KeyPress(Key.S); State(d, d, false);
            var revisions = Enumerable.Range(1, 12).Select(i => $"revision {i}").ToArray();
            foreach (var revision in revisions) Edit(revision);
            for (int i = revisions.Length - 2; i >= 0; i--) { Click(back); State(revisions[i], d, true); }
            Click(back); State(d, d, false);
            foreach (var revision in revisions) { Click(next); State(revision, d, true); }
            Click(opened); State(a, d, true);
            Click(saved); State(d, d, false);
            Click(back); State(a, d, true);
            Click(back); State(revisions[^1], d, true);
            // Both snapshots differ and Back has history; disabling must be due to read-only.
            vm.IsReadOnly = true;
            Pump();
            Require(box.IsReadOnly, "read-only binding");
            foreach (var button in new[] { back, next, opened, saved })
                Require(!button.IsEffectivelyEnabled, $"read-only disables {button.Name}");
            KeyPress(Key.Z); State(revisions[^1], d, true);
            Require(saves == 2, "restore and navigation never saved");
            Console.WriteLine("PASS history, snapshots and read-only guards");

            Button Button(string name) => window.FindControl<Button>(name) ?? throw new Exception($"Missing {name}");
            void State(string text, string disk, bool dirty)
            {
                Pump();
                Require(box.Text == text && vm.Content == text && vm.IsDirty == dirty,
                    $"expected {text} (dirty={dirty}), got {box.Text} / {vm.Content} (dirty={vm.IsDirty})");
                Require(File.ReadAllText(file.Path) == disk, "disk contents changed unexpectedly");
            }
            void Edit(string value)
            {
                box.Focus();
                box.SelectAll();
                box.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = value });
                Pump();
            }
            void KeyPress(Key key)
            {
                box.Focus();
                box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = KeyModifiers.Control });
                Pump();
            }
        }
        finally { window.Close(); }
    }

    static void Click(Button button)
    {
        Require(button.IsEffectivelyEnabled, $"{button.Name} must be enabled");
        ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(button)!).Invoke();
        Pump();
    }
    static void Pump() => Dispatcher.UIThread.RunJobs();
    static void Require(bool ok, string msg) { if (!ok) throw new Exception(msg); }
}
