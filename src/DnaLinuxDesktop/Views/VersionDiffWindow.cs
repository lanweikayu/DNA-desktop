using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DnaLinuxDesktop.Services;

namespace DnaLinuxDesktop.Views;

internal sealed class VersionDiffWindow : Window
{
    public VersionDiffWindow(DecompVersionService service, VersionCommit target, VersionCommit[] history)
    {
        var l = LocalizationService.Instance;
        Title = $"{l["VerDiff"]} · {target.ShortHash}";
        Width = 850; Height = 560; MinWidth = 600; MinHeight = 400; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var grid = new Grid { Margin = new Thickness(16), RowDefinitions = new("Auto,Auto,*"), ColumnDefinitions = new("2*,3*") };
        var heading = new TextBlock { Text = $"{target.ShortHash} · {target.Title}", FontSize = 18, FontWeight = FontWeight.Bold };
        Grid.SetColumnSpan(heading, 2); grid.Children.Add(heading);
        var bases = history.Where(c => c.Hash != target.Hash).ToArray();
        var selector = new ComboBox { MaxWidth = 680, ItemsSource = new[]{l["VerParent"]}.Concat(bases.Select(c => $"{c.ShortHash} · {c.Title}")), SelectedIndex = 0 };
        Grid.SetRow(selector, 1); Grid.SetColumnSpan(selector, 2); grid.Children.Add(selector);
        var files = new ListBox { Margin = new Thickness(0, 8, 8, 0) }; Grid.SetRow(files, 2); grid.Children.Add(files);
        var viewer = new TextBox { Margin = new Thickness(0, 8, 0, 0), IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = FontFamily.Parse("monospace") };
        Grid.SetColumn(viewer, 1); Grid.SetRow(viewer, 2); grid.Children.Add(viewer); Content = grid;
        int generation = 0;
        string? Base() => selector.SelectedIndex <= 0 ? null : bases[selector.SelectedIndex-1].Hash;
        async Task ShowPatch() {
            var seq = ++generation;
            if (files.SelectedItem is not VersionFile f) { viewer.Text = ""; return; }
            viewer.Text = l["VerLoading"];
            try {
                var reply = await service.RunAsync("diff", new { @base = Base(), target = target.Hash, path = f.Path });
                if (seq != generation) return;
                viewer.Text = $"{f.Status} · {f.Path}\n{f.OldSize?.ToString() ?? "—"} B → {f.NewSize?.ToString() ?? "—"} B\n{f.OldBlob ?? "—"} → {f.NewBlob ?? "—"}\n\n{reply.Diff}" + (reply.Truncated ? "\n" + l["VerTruncated"] : "");
            } catch (Exception ex) { if (seq == generation) viewer.Text = ex.Message; }
        }
        async Task Reload() {
            files.ItemsSource = null;
            var seq = ++generation; viewer.Text = l["VerLoading"];
            try {
                var reply = await service.RunAsync("diff", new { @base = Base(), target = target.Hash });
                if (seq != generation) return;
                files.ItemsSource = reply.Files;
                if (reply.Files.Length == 0) viewer.Text = l["VerNoDiff"]; else files.SelectedIndex = 0;
            } catch (Exception ex) { if (seq == generation) viewer.Text = ex.Message; }
        }
        Opened += async (_,_) => await Reload(); selector.SelectionChanged += async (_,_) => await Reload(); files.SelectionChanged += async (_,_) => await ShowPatch();
    }
}
