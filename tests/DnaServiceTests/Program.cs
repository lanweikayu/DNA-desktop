using System.Diagnostics;
using DnaLinuxDesktop.Services;
using DnaLinuxDesktop.ViewModels;

static void Assert(bool cond, string msg)
{
    if (!cond) throw new Exception($"ASSERTION FAILED: {msg}");
}

Console.WriteLine("=== C# Service & ViewModel Verification ===");

// 1. ProjectService: DNA_ prefix, automatic input/decomp/out dirs, duplicate rejection
var (ok1, msg1, path1) = ProjectService.Instance.CreateProject("unit_alpha");
Assert(ok1 && path1 != null && Path.GetFileName(path1) == "DNA_unit_alpha", $"Create failed: {msg1}");
Assert(Directory.Exists(Path.Combine(path1!, "input")), "Missing DNA_xx/input");
Assert(Directory.Exists(Path.Combine(path1!, "decomp")), "Missing DNA_xx/decomp");
Assert(Directory.Exists(Path.Combine(path1!, "out")), "Missing DNA_xx/out");

var (okDup, msgDup, _) = ProjectService.Instance.CreateProject("unit_alpha");
Assert(!okDup, "Duplicate project MUST be rejected!");
Console.WriteLine($"  [OK] ProjectService input/decomp/out layout + duplicate rejection ({msgDup})");

// 2. FileManagerService & FileManagerViewModel multi-select (SelectAll, InvertSelection, multi-copy/move/delete)
var fmVm = new FileManagerViewModel();
var inpDir = Path.Combine(path1!, "input");
var outDir = Path.Combine(path1!, "out");
File.WriteAllText(Path.Combine(inpDir, "a.txt"), "1");
File.WriteAllText(Path.Combine(inpDir, "b.txt"), "2");
File.WriteAllText(Path.Combine(inpDir, "c.txt"), "3");

fmVm.NavigateTo(inpDir);
Assert(fmVm.Entries.Count == 3, "Expected 3 entries");
fmVm.SelectAllCommand.Execute(null);
Assert(fmVm.SelectedCount == 3 && fmVm.IsAllSelected, "SelectAll failed");
fmVm.Entries[0].IsSelected = false;
fmVm.UpdateSelectionStats();
Assert(fmVm.SelectedCount == 2 && !fmVm.IsAllSelected, "Partial selection failed");
fmVm.InvertSelectionCommand.Execute(null);
Assert(fmVm.SelectedCount == 1 && fmVm.Entries[0].IsSelected, "InvertSelection failed");

// Multi-copy 2 files from input/ to out/
fmVm.SelectAllCommand.Execute(null);
fmVm.Entries[2].IsSelected = false;
fmVm.UpdateSelectionStats();
fmVm.CopySelectedCommand.Execute(null);
fmVm.NavigateTo(outDir);
fmVm.PasteClipboardCommand.Execute(null);
Assert(File.Exists(Path.Combine(outDir, "a.txt")) && File.Exists(Path.Combine(outDir, "b.txt")) && !File.Exists(Path.Combine(outDir, "c.txt")), "Multi-copy failed");

// Multi-delete 2 files in out/
fmVm.SelectAllCommand.Execute(null);
fmVm.ConfirmDeleteCommand.Execute(null);
Assert(fmVm.Entries.Count == 0, "Multi-delete failed");

// Symlink + root sandbox check
var fmSvc = FileManagerService.Instance;
Assert(!fmSvc.IsInsideRoot("/etc"), "Must reject paths outside ~/DNA");
fmSvc.CreateSymlink(inpDir, "a_link", "a.txt");
Assert(fmSvc.ListEntries(inpDir).Any(e => e.Name == "a_link" && e.IsSymlink && e.SymlinkTarget == "a.txt"), "Symlink failed");
Console.WriteLine("  [OK] FileManager multi-select (SelectAll/Invert/Batch Copy & Delete) + symlink + sandbox verified");

// 3. TerminalLogService high-throughput burst test + semantic green/red classification
Assert(TerminalLogService.ClassifyLine("> 分解完成: /home/zhangweihan/DNA/DNA_1/decomp/system") == DnaLinuxDesktop.Models.TerminalLogLevel.Success, "Success line should classify as Success (green)");
Assert(TerminalLogService.ClassifyLine("[OK] 任务完成: 分解img") == DnaLinuxDesktop.Models.TerminalLogLevel.Success, "OK line should classify as Success (green)");
Assert(TerminalLogService.ClassifyLine("[ERROR] 任务失败 (退出码 1)") == DnaLinuxDesktop.Models.TerminalLogLevel.Error, "Error line should classify as Error (red)");
Assert(TerminalLogService.ClassifyLine("> 分解失败") == DnaLinuxDesktop.Models.TerminalLogLevel.Error, "Failure line should classify as Error (red)");
Assert(TerminalLogService.ClassifyLine("$ mkfs.erofs ...") == DnaLinuxDesktop.Models.TerminalLogLevel.Command, "Command line should classify as Command");

var sw = Stopwatch.StartNew();
for (int i = 0; i < 10_000; i++)
    TerminalLogService.Instance.AppendLine($"extract line {i}");
sw.Stop();
Assert(sw.ElapsedMilliseconds < 500, $"TerminalLogService enqueue too slow: {sw.ElapsedMilliseconds}ms");
Assert(TerminalLogService.Instance.GetFullLogText().Contains("extract line 9999"), "Copy buffer missing latest lines");
Console.WriteLine($"  [OK] TerminalLogService semantic green/red colors + 10,000-line non-blocking enqueue ({sw.ElapsedMilliseconds}ms)");

// 4. PluginService zip + legacy index.xml
var ps = PluginService.Instance;
var (pOk1, pMsg1) = ps.InstallPluginFromArchive("/home/zhangweihan/workspace/dnalinux/examples/rom-info-inspector.zip");
Assert(pOk1, $"Archive plugin install failed: {pMsg1}");
var (pOk2, pMsg2) = ps.InstallPluginFromFolder("/home/zhangweihan/workspace/dnalinux/examples/legacy-xml-sample");
Assert(pOk2, $"XML plugin install failed: {pMsg2}");
var plugins = ps.ListPlugins();
var jsonPlugin = plugins.FirstOrDefault(p => p.Id == "rom-info-inspector");
var xmlPlugin = plugins.FirstOrDefault(p => p.FormatBadge == "index.xml");
Assert(jsonPlugin != null && xmlPlugin != null, "Plugins not discovered");
Assert(await ps.ExecutePluginAsync(jsonPlugin!, "DNA_unit_alpha", path1!, new() { ["SHOW_BUILD_PROP"] = "0", ["FILTER_KEY"] = "" }) == 0, "json plugin failed");
Assert(await ps.ExecutePluginAsync(xmlPlugin!, "DNA_unit_alpha", path1!, new() { ["TARGET_SUBDIR"] = "" }) == 0, "xml plugin failed");
ps.DeletePlugins(new[] { jsonPlugin!.FolderName, xmlPlugin!.FolderName });
Console.WriteLine("  [OK] PluginService verified");

// 5. WorkspaceViewModel default-empty Pane 3, non-disabling menu clicks & split repack rules
var ws = new WorkspaceViewModel(() => { });
ws.LoadProject("DNA_unit_alpha", path1!);
Assert(!ws.HasSelectedAction, "Pane 3 MUST be empty by default");
ws.SelectMenuActionCommand.Execute("RepackImg");
Assert(ws.SelectMenuActionCommand.CanExecute("ExtractImg"), "Menu buttons MUST stay enabled during scan (no flicker)");
Assert(ws.HasSelectedAction && ws.ShowRepackFormatRawSparse && !ws.ShowRepackBrLevel, "RepackImg rules mismatch");
ws.SelectMenuActionCommand.Execute("RepackDat");
Assert(!ws.ShowRepackFormatRawSparse && !ws.ShowRepackBrLevel, "RepackDat rules mismatch");
ws.SelectMenuActionCommand.Execute("RepackBr");
Assert(!ws.ShowRepackFormatRawSparse && ws.ShowRepackBrLevel, "RepackBr rules mismatch");
Console.WriteLine("  [OK] WorkspaceViewModel verified (zero button-disable flicker)");

// Cleanup
ProjectService.Instance.DeleteProjects(new[] { "DNA_unit_alpha" });
Console.WriteLine("ALL C# SERVICE & VIEWMODEL TESTS PASSED 100%!");
