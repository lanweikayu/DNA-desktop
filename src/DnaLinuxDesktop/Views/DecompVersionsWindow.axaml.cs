using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using DnaLinuxDesktop.Services;

namespace DnaLinuxDesktop.Views;

public partial class DecompVersionsWindow : Window
{
    private readonly DecompVersionService _service = null!;
    private readonly LocalizationService _l = LocalizationService.Instance;
    private VersionResult? _state;
    private bool _busy, _updatingSelection;
    private int _listGeneration, _patchGeneration;
    internal event Action? TreeUpdated;
    private readonly string? _projectPath;
    public bool WorktreeChanged { get; private set; }

    public DecompVersionsWindow() { InitializeComponent(); }

    public DecompVersionsWindow(string decompPath) : this()
    {
        _service = new(decompPath);
        _projectPath = Path.GetDirectoryName(Path.GetFullPath(decompPath));
        DataContext = _l;
        AttachMotion();
        Branches.SelectionChanged += (_, _) => UpdateButtons();
    }

    private async Task Run(Func<Task> action, bool readOnly = false)
    {
        if (_busy || _closed) return;
        _readOnlyLoad = readOnly;
        _busy = true;
        Panel.IsEnabled = false;
        Notice.Text = _l["VerLoading"];
        try { await action(); if (!_closed) Notice.Text = ""; }
        catch (Exception ex) { if (!_closed) Notice.Text = ex.Message; }
        finally { _busy = _readOnlyLoad = false; if (!_closed) Panel.IsEnabled = true; }
    }

    private Task Load() => Load(false);

    private async Task Load(bool selectHead)
    {
        var state = await _service.RunAsync("overview");
        if (_closed) return;
        var changedView = _state != null && _state.Initialized != state.Initialized;
        _listGeneration++; _patchGeneration++;
        _state = state;
        Setup.IsVisible = !state.Initialized;
        Dashboard.IsVisible = state.Initialized;
        if (changedView) Reveal(state.Initialized ? Dashboard : Setup);
        if (!state.Initialized) { Summary.Text = "decomp"; return; }
        var selected = selectHead ? state.Head : (Commits.SelectedItem as VersionCommit)?.Hash ?? state.Head;
        _updatingSelection = true;
        Commits.ItemsSource = state.Commits;
        Commits.SelectedItem = state.Commits.FirstOrDefault(c => c.Hash == selected) ?? state.Commits.FirstOrDefault();
        Branches.ItemsSource = state.Branches;
        Branches.SelectedItem = state.Branches.FirstOrDefault(b => b.Current);
        DiffScope.SelectedIndex = state.Dirty ? 0 : 1;
        _updatingSelection = false;
        Summary.Text = string.Join("   ·   ", state.Preview ? $"{_l["VerPreviewing"]}: {state.ReturnBranch}" : state.Branch,
            state.Head?[..Math.Min(10,state.Head.Length)], state.Merging ? _l["VerMerging"] : state.Dirty ? _l["VerDirty"] : _l["VerClean"]);
        UpdateButtons();
        await ReloadFiles();
    }

    private async Task ReloadFiles()
    {
        var seq = ++_listGeneration;
        _patchGeneration++;
        Changes.ItemsSource = null;
        Patch.Text = _l["VerLoading"];
        if (_state is not { Initialized:true }) return;
        try {
            var files = DiffScope.SelectedIndex == 0 ? (await _service.RunAsync("diff", new { working = true })).Files : Commits.SelectedItem is VersionCommit c
                ? (await _service.RunAsync("diff", new { target = c.Hash })).Files : [];
            if (seq != _listGeneration) return;
            Changes.ItemsSource = files;
            if (files.Length == 0) Patch.Text = _l[DiffScope.SelectedIndex == 0 ? "VerClean" : "VerNoDiff"];
            else Changes.SelectedIndex = 0;
        } catch (Exception ex) { if (seq == _listGeneration) Patch.Text = ex.Message; }
    }

    private async void FileSelected(object? sender, SelectionChangedEventArgs e)
    {
        var seq = ++_patchGeneration;
        if (Changes.SelectedItem is not VersionFile f) return;
        Patch.Text = _l["VerLoading"];
        try {
            object args = DiffScope.SelectedIndex == 0 ? new { working = true, path = f.Path }
                : new { target = (Commits.SelectedItem as VersionCommit)?.Hash, path = f.Path };
            var result = await _service.RunAsync("diff", args);
            if (seq == _patchGeneration) { Patch.Text = VersionDiffWindow.FormatPatch(result, _l); Reveal(Patch); }
        } catch (Exception ex) { if (seq == _patchGeneration) Patch.Text = ex.Message; }
    }

    private async void ScopeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_updatingSelection && _state?.Initialized == true) await ReloadFiles();
    }

    private void UpdateButtons()
    {
        if (_state is not {Initialized:true} s) return;
        var selected = Commits.SelectedItem as VersionCommit;
        var clean = !s.Dirty && !s.Preview && !s.Merging;
        CommitMessage.Text = selected?.Message;
        CommitButton.IsEnabled = s.Dirty && !s.Preview && !s.Merging;
        BranchButton.IsEnabled = clean;
        SwitchButton.IsEnabled = clean && Branches.SelectedItem is VersionBranch { Current:false };
        ReturnButton.IsVisible = s.Preview;
        ReturnButton.IsEnabled = !s.Dirty && !s.Merging && s.ReturnBranch != null;
        HeadButton.IsEnabled = !s.Merging && (s.Dirty || s.Preview) && (s.Preview ? s.ReturnBranch : s.Branch) != null;
        DiffButton.IsEnabled = selected != null;
        PreviewButton.IsEnabled = RestoreButton.IsEnabled = clean && selected != null && selected.Hash != s.Head;
    }

    private async Task Change(string action, object? args = null, bool changesTree = false)
    {
        using var operation = WslgSession.IsActive ? ProjectOperation.TryBegin(_projectPath!) : null;
        if (WslgSession.IsActive && (operation == null || TerminalLogService.Instance.IsBusy))
            throw new InvalidOperationException(_l["VerProjectBusy"]);
        var key = action == "init" ? "VerInitializing" : action == "commit" ? "VerSaving" : "VerLoading";
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        void Tick() => Notice.Text = $"{_l[key]}  ({(int)elapsed.Elapsed.TotalMinutes}:{elapsed.Elapsed.Seconds:00})";
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Tick();
        Tick(); timer.Start();
        try { await _service.RunAsync(action, args); }
        finally { timer.Stop(); }
        Notice.Text = _l["VerLoading"];
        WorktreeChanged |= changesTree;
        if (changesTree) TreeUpdated?.Invoke();
        await Load(selectHead: true);
    }

    private async void CommitSelected(object? s, SelectionChangedEventArgs e)
    {
        if (_updatingSelection || _state?.Initialized != true) return;
        UpdateButtons();
        if (DiffScope.SelectedIndex != 1) DiffScope.SelectedIndex = 1;
        else await ReloadFiles();
    }
    private async void RefreshClick(object? s, RoutedEventArgs e) => await Run(Load, readOnly: true);
    private async void InitClick(object? s, RoutedEventArgs e) => await Run(async () => {
        if (await Prompt("VerInit", "VerSetupHint") != null) await Change("init");
    });
    private async void DeleteHistoryClick(object? s, RoutedEventArgs e) => await Run(async () => {
        if (await Prompt("VerDeleteHistory", "VerDeleteHistoryHint") != null)
            await Change("delete_history", new { confirm = true });
    });
    private async void CommitClick(object? s, RoutedEventArgs e) => await Run(async () => {
        var fields = await Prompt("VerCommit", "VerCommitHint", "VerTitle", "VerReason");
        if (fields != null) await Change("commit", new { message = fields[0], reason = fields[1] });
    });
    private async void BranchClick(object? s, RoutedEventArgs e) => await Run(async () => {
        var fields = await Prompt("VerNewBranch", "VerBranchHint", "VerBranchName");
        if (fields != null) await Change("branch", new { name = fields[0] });
    });
    private async void SwitchClick(object? s, RoutedEventArgs e) => await Run(async () => {
        if (Branches.SelectedItem is VersionBranch b && await Prompt("VerSwitch", "VerSwitchHint", detail:b.Name) != null)
            await Change("switch", new { branch = b.Name }, true);
    });
    private async void HeadClick(object? s, RoutedEventArgs e) => await Run(async () => {
        if (await Prompt("VerHead", "VerHeadHint", detail: _state?.ReturnBranch ?? _state?.Branch) != null)
            await Change("return_head", new { confirm = true }, true);
    });
    private async void ReturnClick(object? s, RoutedEventArgs e) => await Run(async () => {
        if (await Prompt("VerReturn", "VerReturnHint", detail:_state?.ReturnBranch) != null) await Change("return", changesTree:true);
    });
    private async void PreviewClick(object? s, RoutedEventArgs e) => await Restore(false);
    private async void RestoreClick(object? s, RoutedEventArgs e) => await Restore(true);
    private async Task Restore(bool permanent) => await Run(async () => {
        if (Commits.SelectedItem is not VersionCommit c) return;
        var key = permanent ? "VerRestore" : "VerPreview";
        if (await Prompt(key, key + "Hint", detail:$"{_state?.Branch} → {c.ShortHash} · {c.Title}") != null)
            await Change(permanent ? "rollback" : "preview", permanent ? new { revision = c.Hash, confirm = true } : (object)new { revision = c.Hash }, true);
    });

    private async Task<string[]?> Prompt(string title, string hint, string? field = null, string? optional = null, string? detail = null)
    {
        var stack = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        stack.Children.Add(new TextBlock { Text = _l[hint], TextWrapping = TextWrapping.Wrap });
        if (detail != null) stack.Children.Add(new TextBlock { Text = detail, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap });
        var inputs = new List<TextBox>();
        foreach (var label in new[] {field, optional}.OfType<string>()) {
            stack.Children.Add(new TextBlock { Text = _l[label] });
            var box = new TextBox { Name = label, MaxLength = 1024 }; inputs.Add(box); stack.Children.Add(box);
        }
        var dialog = new Window { Title = _l[title], Width = 440, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = stack };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = _l["Cancel"], IsCancel = true };
        var ok = new Button { Name = "ConfirmAction", Content = _l[title], IsEnabled = field == null };
        if (inputs.Count > 0) inputs[0].TextChanged += (_,_) => ok.IsEnabled = !string.IsNullOrWhiteSpace(inputs[0].Text);
        cancel.Click += (_,_) => dialog.Close();
        ok.Click += (_,_) => dialog.Close(inputs.Select(b => b.Text?.Trim() ?? "").ToArray());
        buttons.Children.Add(cancel); buttons.Children.Add(ok); stack.Children.Add(buttons);
        return await dialog.ShowDialog<string[]?>(this);
    }

    private async void DiffClick(object? s, RoutedEventArgs e) => await Run(async () => {
        if (Commits.SelectedItem is VersionCommit c) await new VersionDiffWindow(_service, c, Commits.Items.OfType<VersionCommit>().ToArray()).ShowDialog(this);
    });
}
