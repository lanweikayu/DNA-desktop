using System.Diagnostics;
using DnaLinuxDesktop.Services;
using DnaLinuxDesktop.ViewModels;

static void Assert(bool cond, string msg)
{
    if (!cond) throw new Exception($"ASSERTION FAILED: {msg}");
}

Console.WriteLine("=== C# Service & ViewModel Verification ===");
using var home = new TestHome();
var scratchHome = home.Directory;
Environment.SetEnvironmentVariable("HOME", scratchHome.FullName);
Environment.SetEnvironmentVariable("DNA_HOME", scratchHome.FullName);
Assert(AppPaths.HomeDir == scratchHome.FullName, "Refusing to run outside the isolated test home");

// 1. ProjectService: DNA_ prefix, automatic input/decomp/out dirs, duplicate rejection
ProjectService.Instance.DeleteProjects(new[] { "DNA_unit_alpha" });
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
// Exercise the same activation path as a double-click, independent of selection.
var requests = new List<(string Kind, string Path)>();
fmVm.OpenFileAsTextRequested += path => requests.Add(("text", path));
fmVm.OpenFileAsArchiveRequested += path => requests.Add(("archive", path));
foreach (var (name, kind) in new[] {
    ("a.json", "text"), ("build.PROP", "text"), ("notes.txt", "text"), ("manifest.Xml", "text"),
    ("policy.cil", "text"), ("hosts", "text"), (".env", "text"), (".hidden.JsOn", "text"),
    ("backup.zip", "archive"), ("app.APK", "archive"), ("classes.v2.JaR", "archive"),
    ("backup.zip.bak", ""), ("system.img", "") })
{
    var path = Path.Combine(inpDir, name);
    fmVm.OpenEntry(new() { Name = name, FullPath = path });
    Assert(kind == "" ? requests.Count == 0 : requests.SequenceEqual(new[] { (kind, path) }), $"Wrong opener: {name}");
    requests.Clear();
}
var namedDirectory = Directory.CreateDirectory(Path.Combine(inpDir, "folder.apk"));
fmVm.OpenEntry(new() { Name = namedDirectory.Name, FullPath = namedDirectory.FullName, IsDirectory = true });
Assert(fmVm.CurrentPath == namedDirectory.FullName && requests.Count == 0, "Directory must navigate, not open an archive");
namedDirectory.Delete();
File.WriteAllText(Path.Combine(inpDir, "a.txt"), "1");
File.WriteAllText(Path.Combine(inpDir, "b.txt"), "2");
File.WriteAllText(Path.Combine(inpDir, "c.txt"), "3");

fmVm.NavigateTo(inpDir);
Assert(fmVm.RelativeBreadcrumb == "/DNA/DNA_unit_alpha/input", "Project breadcrumb must use archive-style separators");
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

// Conflict resolution prompt on Copy & Move: Overwrite / KeepBoth / Skip / ApplyToAll
File.WriteAllText(Path.Combine(outDir, "a.txt"), "OLD_OUT_A");
File.WriteAllText(Path.Combine(outDir, "b.txt"), "OLD_OUT_B");
fmVm.NavigateTo(inpDir);
fmVm.ClearSelectionCommand.Execute(null);
fmVm.Entries.First(e => e.Name == "a.txt").IsSelected = true;
fmVm.Entries.First(e => e.Name == "b.txt").IsSelected = true;
fmVm.UpdateSelectionStats();
fmVm.CopySelectedCommand.Execute(null);
fmVm.NavigateTo(outDir);
fmVm.PasteClipboardCommand.Execute(null);
Assert(fmVm.IsConflictDialogOpen && fmVm.ConflictMessage.Contains("a.txt"), "Copy conflict dialog must open for a.txt");
// 1) Skip a.txt -> keeps OLD_OUT_A, moves to b.txt conflict
fmVm.ResolveConflictSkipCommand.Execute(null);
Assert(File.ReadAllText(Path.Combine(outDir, "a.txt")) == "OLD_OUT_A", "Skip should preserve existing a.txt");
Assert(fmVm.IsConflictDialogOpen && fmVm.ConflictMessage.Contains("b.txt"), "Should next prompt for b.txt");
// 2) KeepBoth b.txt -> creates b_copy1.txt and preserves OLD_OUT_B
fmVm.ResolveConflictKeepBothCommand.Execute(null);
Assert(!fmVm.IsConflictDialogOpen, "Conflict dialog should close after last item");
Assert(File.ReadAllText(Path.Combine(outDir, "b.txt")) == "OLD_OUT_B" && File.ReadAllText(Path.Combine(outDir, "b_copy1.txt")) == "2", "KeepBoth failed");
// 3) Overwrite via Move conflict
var mvSrc = Path.Combine(inpDir, "mv_test.txt");
File.WriteAllText(mvSrc, "NEW_MV");
File.WriteAllText(Path.Combine(outDir, "mv_test.txt"), "OLD_MV");
fmVm.NavigateTo(inpDir);
fmVm.ClearSelectionCommand.Execute(null);
fmVm.Entries.First(e => e.Name == "mv_test.txt").IsSelected = true;
fmVm.UpdateSelectionStats();
fmVm.MoveSelectedCommand.Execute(null);
fmVm.NavigateTo(outDir);
fmVm.PasteClipboardCommand.Execute(null);
Assert(fmVm.IsConflictDialogOpen && fmVm.ConflictMessage.Contains("mv_test.txt"), "Move conflict dialog must open");
fmVm.ResolveConflictOverwriteCommand.Execute(null);
Assert(!fmVm.IsConflictDialogOpen && !File.Exists(mvSrc) && File.ReadAllText(Path.Combine(outDir, "mv_test.txt")) == "NEW_MV", "Move overwrite failed");
// Clean outDir for subsequent tests
fmVm.SelectAllCommand.Execute(null);
fmVm.ConfirmDeleteCommand.Execute(null);

// Symlink + root sandbox check
var fmSvc = FileManagerService.Instance;
Assert(!fmSvc.IsInsideRoot("/etc"), "Must reject paths outside ~/DNA");
fmSvc.CreateSymlink(inpDir, "a_link", "a.txt");
Assert(fmSvc.ListEntries(inpDir).Any(e => e.Name == "a_link" && e.IsSymlink && e.SymlinkTarget == "a.txt"), "Symlink failed");
if (OperatingSystem.IsWindows())
{
    Assert(AppPaths.ProductName == "DNA-desktop-windows" && LocalizationService.Instance["AppTitle"] == AppPaths.ProductName &&
        FileVersionInfo.GetVersionInfo(typeof(AppPaths).Assembly.Location).ProductName == AppPaths.ProductName,
        "Win32 title and product metadata must agree");
    var readOnly = Path.Combine(inpDir, "只读.txt");
    File.WriteAllText(readOnly, "原文");
    File.SetAttributes(readOnly, FileAttributes.ReadOnly);
    var reader = new TextEditorViewModel(readOnly);
    Assert(reader.IsReadOnly && !reader.CanSave && !reader.SaveDocument() && !File.Exists(readOnly + ".bak"), "Read-only editor guards");
    fmSvc.DeleteEntries([readOnly]);
    Assert(!File.Exists(readOnly), "Cannot delete read-only file");
    var caseDir = Directory.CreateDirectory(Path.Combine(inpDir, "rom")).FullName;
    fmSvc.RenameEntry(caseDir, "ROM");
    Assert(Directory.GetDirectories(inpDir).Select(Path.GetFileName).Contains("ROM", StringComparer.Ordinal), "Case-only directory rename");
    var nested = Path.Combine(caseDir, "文件.txt");
    File.WriteAllText(nested, "one");
    File.SetAttributes(nested, FileAttributes.ReadOnly);
    File.SetAttributes(caseDir, File.GetAttributes(caseDir) | FileAttributes.ReadOnly);
    fmSvc.DeleteEntries([caseDir]);
    Assert(!Directory.Exists(caseDir), "Cannot delete a read-only directory tree");
    var link = Path.Combine(inpDir, "a_link");
    fmSvc.CopySingleEntry(link, outDir);
    var copied = fmSvc.ListEntries(outDir).Single(e => e.Name == "a_link");
    Assert(copied.IsSymlink && copied.SymlinkTarget == "a.txt", "Copied ROM link lost its target");
    fmSvc.RenameEntry(copied.FullPath, "other_link");
    fmSvc.MoveSingleEntry(Path.Combine(outDir, "other_link"), inpDir);
    Assert(fmSvc.ResolveFileForOpen(fmSvc.ListEntries(inpDir).Single(e => e.Name == "other_link")) ==
        Path.Combine(inpDir, "a.txt"), "Moved ROM link must still open its relative target");
    var external = scratchHome.CreateSubdirectory("external");
    File.WriteAllText(Path.Combine(external.FullName, "sentinel.txt"), "untouched");
    var junction = Path.Combine(inpDir, "junction");
    var python = new ProcessStartInfo(Environment.GetEnvironmentVariable("DNA_PYTHON") ?? "python.exe")
    {
        UseShellExecute = false, CreateNoWindow = true
    };
    foreach (var arg in new[] { "-c", "import _winapi,sys; _winapi.CreateJunction(*sys.argv[1:])", external.FullName, junction })
        python.ArgumentList.Add(arg);
    using var create = Process.Start(python)!;
    create.WaitForExit();
    Assert(create.ExitCode == 0, "Cannot create test junction");
    Assert(!fmSvc.IsInsideRoot(Path.Combine(junction, "sentinel.txt")) &&
        fmSvc.SearchEntries(inpDir, "sentinel.txt", recursive: true).Results.Count == 0, "Junction search crossed the sandbox");
    fmSvc.CopySingleEntry(junction, outDir);
    var copy = Path.Combine(outDir, "junction");
    Assert(new DirectoryInfo(copy).LinkTarget == new DirectoryInfo(junction).LinkTarget, "Junction copy changed its target");
    var renamed = fmSvc.RenameEntry(copy, "junction-copy");
    fmSvc.MoveSingleEntry(renamed, inpDir);
    fmSvc.DeleteEntries([junction, Path.Combine(inpDir, "junction-copy")]);
    Assert(File.ReadAllText(Path.Combine(external.FullName, "sentinel.txt")) == "untouched", "Deleting a junction traversed its target");
}

// Rename file & folder check
fmSvc.RenameEntry(Path.Combine(inpDir, "a.txt"), "renamed_a.prop");
Assert(File.Exists(Path.Combine(inpDir, "renamed_a.prop")) && !File.Exists(Path.Combine(inpDir, "a.txt")), "File rename failed");
var subDir = Path.Combine(inpDir, "sub_folder");
Directory.CreateDirectory(subDir);
File.WriteAllText(Path.Combine(subDir, "build.prop"), "ro.product.model=DNA\nro.debuggable=0\nro.product.brand=DNA\n");
fmSvc.RenameEntry(subDir, "sub_renamed");
Assert(Directory.Exists(Path.Combine(inpDir, "sub_renamed")) && !Directory.Exists(subDir), "Folder rename failed");

// Recursive file search check
var (searchHits, trunc) = fmSvc.SearchEntries(path1!, "build.prop", recursive: true);
Assert(!trunc && searchHits.Count == 1 && searchHits[0].Name == "build.prop" && searchHits[0].RelativeLocation.Contains("sub_renamed"), "Recursive search failed");
var (wildHits, _) = fmSvc.SearchEntries(inpDir, "*.prop", recursive: true);
Assert(wildHits.Count == 2, $"Wildcard search expected 2 .prop files, got {wildHits.Count}");

// TextEditorViewModel: any-suffix open, find, replace current, replace all, .bak backup toggle, save LF
var origBakSetting = SettingsService.Instance.Current.CreateTextBackup;
try
{
    SettingsService.Instance.Current.CreateTextBackup = true;
    if (OperatingSystem.IsLinux())
    {
        var restrictedFile = Path.Combine(inpDir, "只读文本.txt");
        File.WriteAllText(restrictedFile, "原文");
        File.SetUnixFileMode(restrictedFile, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        // Root and users with effective write capabilities can still open a 0444 file for writing.
        bool writable;
        try { using var probe = File.Open(restrictedFile, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); writable = true; }
        catch (UnauthorizedAccessException) { writable = false; }
        var readOnlyEditor = new TextEditorViewModel(restrictedFile);
        Assert(readOnlyEditor.CanSave == writable && readOnlyEditor.IsReadOnly == !writable, "Editor must match effective write permissions on 0444 files");
        Assert(File.ReadAllText(restrictedFile) == "原文", "Checking editability must preserve file contents");
        File.SetUnixFileMode(restrictedFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Assert(new TextEditorViewModel(restrictedFile).CanSave, "A writable file must remain editable");
    }
    var bomFile = Path.Combine(inpDir, "BOM 注释.txt");
    File.WriteAllText(bomFile, "原文\r\n", new System.Text.UTF8Encoding(true));
    var bom = new TextEditorViewModel(bomFile);
    bom.ToggleLineEndingCommand.Execute(null);
    Assert(bom.IsDirty && bom.LineEndingDisplay == "LF", "Changing CRLF must dirty the document");
    bom.RestoreSavedCommand.Execute(null);
    Assert(!bom.IsDirty && bom.LineEndingDisplay == "CRLF", "Restore saved line endings");
    bom.Content += "下一行\n";
    Assert(bom.SaveDocument() && File.ReadAllBytes(bomFile).SequenceEqual(
        new byte[] { 0xef, 0xbb, 0xbf }.Concat("原文\r\n下一行\r\n"u8.ToArray())), "Preserve UTF-8 BOM and CRLF");
    bom.ToggleLineEndingCommand.Execute(null);
    Assert(bom.SaveDocument() && bom.LineEndingDisplay == "LF", "Save converted line endings");
    bom.RestoreOpenedCommand.Execute(null);
    Assert(bom.IsDirty && bom.LineEndingDisplay == "CRLF" && bom.Content == "原文\n", "Restore opened line endings");
    var propPath = Path.Combine(inpDir, "sub_renamed", "build.prop");
    var bakPath = propPath + ".bak";
    var edVm = new TextEditorViewModel(propPath);
    Assert(!edVm.HasLoadError && !edVm.IsDirty && edVm.LineEndingDisplay == "LF", "TextEditor load failed");
    edVm.SearchText = "DNA";
    Assert(edVm.MatchSummary.Contains("2"), $"Expected 2 matches, got {edVm.MatchSummary}");
    edVm.ReplaceText = "DNA_LINUX";
    edVm.ReplaceAllCommand.Execute(null);
    Assert(edVm.IsDirty && edVm.Content.Contains("ro.product.model=DNA_LINUX") && edVm.Content.Contains("ro.product.brand=DNA_LINUX"), "ReplaceAll failed");
    Assert(edVm.SaveDocument() && !edVm.IsDirty, "TextEditor save failed");
    Assert(File.ReadAllText(propPath).Contains("ro.product.model=DNA_LINUX"), "Saved text missing on disk");
    Assert(File.Exists(bakPath) && File.ReadAllText(bakPath).Contains("ro.product.model=DNA\n"), ".bak backup must preserve pre-edit content");

    // 2nd save in the same session must NOT clobber original .bak
    edVm.Content += "ro.extra=1\n";
    Assert(edVm.SaveDocument(), "2nd save failed");
    Assert(!File.ReadAllText(bakPath).Contains("ro.extra=1"), "2nd save in same session should preserve original .bak");

    // Disabled in Settings: no .bak generated
    SettingsService.Instance.Current.CreateTextBackup = false;
    var noBakFile = Path.Combine(inpDir, "sub_renamed", "nobak.conf");
    File.WriteAllText(noBakFile, "key=1\n");
    var edNoBak = new TextEditorViewModel(noBakFile);
    edNoBak.Content = "key=2\n";
    Assert(edNoBak.SaveDocument(), "No-bak save failed");
    Assert(!File.Exists(noBakFile + ".bak"), "Must NOT create .bak when CreateTextBackup is false");
}
finally
{
    SettingsService.Instance.Current.CreateTextBackup = origBakSetting;
}

// ArchivePreviewService: any-suffix ZIP/APK/JAR preview, virtual dirs, search, read/save text entry, extract
var fakeApkPath = Path.Combine(inpDir, "custom_no_zip_ext.dat_archive");
using (var fs = File.Create(fakeApkPath))
using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
{
    var mf = zip.CreateEntry("META-INF/MANIFEST.MF");
    using (var writer = new StreamWriter(mf.Open())) writer.Write("Manifest-Version: 1.0\nCreated-By: DNA\n");
    var cfg = zip.CreateEntry("assets/config.json");
    using (var writer = new StreamWriter(cfg.Open())) writer.Write("{\"mode\":\"test\"}\n");
}
var arcDoc = ArchivePreviewService.Instance.LoadArchive(fakeApkPath);
Assert(arcDoc.Format == ArchiveFormatKind.Zip && arcDoc.FileCount == 2, "Archive load (arbitrary suffix) failed");
if (OperatingSystem.IsLinux())
{
    var originalMode = File.GetUnixFileMode(fakeApkPath);
    File.SetUnixFileMode(fakeApkPath, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
    bool writable;
    try { using var probe = File.Open(fakeApkPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); writable = true; }
    catch (UnauthorizedAccessException) { writable = false; }
    Assert(arcDoc.IsWritable == writable && new TextEditorViewModel(arcDoc, "assets/config.json").IsReadOnly == !writable,
        "Archive editor must match effective write permissions");
    File.SetUnixFileMode(fakeApkPath, originalMode);
}
var rootKids = ArchivePreviewService.Instance.GetChildren(arcDoc, "");
Assert(rootKids.Count == 2 && rootKids.All(k => k.IsDirectory), "Archive virtual folder synthesis failed");
var arcHits = ArchivePreviewService.Instance.SearchEntries(arcDoc, "config.json");
Assert(arcHits.Count == 1 && arcHits[0].FullPath == "assets/config.json", "Archive internal search failed");

// Edit & save JSON inside the arbitrary-suffix ZIP archive via TextEditorViewModel
var arcEd = new TextEditorViewModel(arcDoc, "assets/config.json");
Assert(arcEd.Content.Contains("\"mode\":\"test\""), "Archive entry text read failed");
arcEd.SearchText = "test";
arcEd.ReplaceText = "prod";
arcEd.ReplaceCurrentCommand.Execute(null);
Assert(arcEd.SaveDocument(), "Archive entry save-back failed");
var updatedBytes = ArchivePreviewService.Instance.ReadEntryBytes(arcDoc, "assets/config.json");
Assert(System.Text.Encoding.UTF8.GetString(updatedBytes).Contains("\"mode\":\"prod\""), "Archive save-back not persisted");

// Extract archive entries cleanly into out/
int extCnt = ArchivePreviewService.Instance.ExtractEntries(arcDoc, new[] { "META-INF" }, outDir);
Assert(extCnt == 1 && File.Exists(Path.Combine(outDir, "META-INF", "MANIFEST.MF")), "Archive extract failed");
File.SetAttributes(fakeApkPath, FileAttributes.ReadOnly);
Assert(!arcDoc.IsWritable && new TextEditorViewModel(arcDoc, "assets/config.json").IsReadOnly,
    "Read-only APK must open its entries in read-only mode");
File.SetAttributes(fakeApkPath, FileAttributes.Normal);
var tarPath = Path.Combine(inpDir, "测试 archive.data");
using (var tarStream = File.Create(tarPath))
using (var gzip = new System.IO.Compression.GZipStream(tarStream, System.IO.Compression.CompressionLevel.Fastest))
using (var tar = new System.Formats.Tar.TarWriter(gzip))
{
    var item = new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "./目录/build.prop")
    {
        DataStream = new MemoryStream("test"u8.ToArray())
    };
    tar.WriteEntry(item);
}
var tarDoc = ArchivePreviewService.Instance.LoadArchive(tarPath);
Assert(tarDoc.Format == ArchiveFormatKind.Tar && tarDoc.FileCount == 1, "TAR metadata failed");
Assert(ArchivePreviewService.Instance.ReadEntryBytes(tarDoc, "目录/build.prop").SequenceEqual("test"u8.ToArray()), "TAR preview failed");
Assert(ArchivePreviewService.Instance.ExtractEntries(tarDoc, ["目录"], outDir) == 1 &&
    File.ReadAllText(Path.Combine(outDir, "目录", "build.prop")) == "test", "TAR selection extraction failed");
if (OperatingSystem.IsWindows())
{
    foreach (var format in new[] { "zip", "tar" })
    {
        var archive = Path.Combine(inpDir, "case." + format);
        var names = new[] { "Settings/build.prop", "settings/build.prop" };
        using (var file = File.Create(archive))
        {
            if (format == "zip")
            {
                using var writer = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Create);
                foreach (var name in names) { using var target = writer.CreateEntry(name).Open(); target.Write("abc"u8); }
            }
            else
            {
                using var writer = new System.Formats.Tar.TarWriter(file);
                foreach (var name in names) writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(
                    System.Formats.Tar.TarEntryType.RegularFile, name) { DataStream = new MemoryStream("abc"u8.ToArray()) });
            }
        }
        var doc = ArchivePreviewService.Instance.LoadArchive(archive);
        var dest = Directory.CreateDirectory(Path.Combine(outDir, format)).FullName;
        try { ArchivePreviewService.Instance.ExtractEntries(doc, null, dest); throw new Exception("Case collision silently merged entries"); }
        catch (Exception ex) when (ex.Message.Contains("大小写")) { }
        Assert(!Directory.EnumerateFileSystemEntries(dest).Any(), "Case collision left partial output");
        Assert(ArchivePreviewService.Instance.ExtractEntries(doc, [names[0]], dest) == 1 &&
            File.ReadAllText(Path.Combine(dest, names[0])) == "abc", "A single selected case variant must extract");
    }
}
Console.WriteLine("  [OK] FileManager multi-select, symlink, sandbox, rename, recursive search, TextEditor, and ArchivePreview verified");

// 3. TerminalLogService high-throughput burst test + semantic green/red classification
Assert(TerminalLogService.ClassifyLine("> 分解完成: /home/user/DNA/DNA_1/decomp/system") == DnaLinuxDesktop.Models.TerminalLogLevel.Success, "Success line should classify as Success (green)");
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

// 4. Python-only plugins: archive, folder, discovery, execution and invalid manifests
var ps = PluginService.Instance;
var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
if (!Directory.Exists(Path.Combine(repoRoot, "examples")))
    repoRoot = Directory.GetCurrentDirectory();
var (pOk1, pMsg1) = ps.InstallPluginFromArchive(Path.Combine(repoRoot, "examples", "rom-info-inspector.zip"));
Assert(pOk1, $"Archive plugin install failed: {pMsg1}");
var jsonPlugin = ps.ListPlugins().Single(p => p.Id == "rom-info-inspector");
Assert(await ps.ExecutePluginAsync(jsonPlugin, "DNA_unit_alpha", path1!, new() { ["SHOW_BUILD_PROP"] = "0", ["FILTER_KEY"] = "" }) == 0, "Sample Python plugin failed");
var fixture = Directory.CreateTempSubdirectory("dna-python-plugin-");
try
{
    var manifestPath = Path.Combine(fixture.FullName, "plugin.json");
    var script = "import os, sys\nprint('plugin-probe:' + os.environ['DNA_PROJECT_NAME'] + ':' + os.environ['ARG'])\nsys.exit(17)\n";
    File.WriteAllText(Path.Combine(fixture.FullName, "run.py"), script);
    File.WriteAllText(manifestPath, """{"parameters":[{"name":"ARG"}]}""");
    Assert(ps.InstallPluginFromFolder(fixture.FullName).Success, "Default Python entry was rejected");
    var testPlugin = ps.ListPlugins().Single(p => p.Id == fixture.Name);
    Assert(await ps.ExecutePluginAsync(testPlugin, "DNA_unit_alpha", path1!, new() { ["ARG"] = "a b" }) == 17, "Python exit code lost");
    Assert(TerminalLogService.Instance.GetFullLogText().Contains("plugin-probe:DNA_unit_alpha:a b"), "Plugin environment/output lost");
    if (OperatingSystem.IsWindows())
    {
        var extra = Path.Combine(fixture.FullName, "资源.dat");
        File.WriteAllText(extra, "new resource");
        File.WriteAllText(Path.Combine(fixture.FullName, "run.py"), "raise RuntimeError('incomplete update')");
        using (File.Open(extra, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert(!ps.InstallPluginFromFolder(fixture.FullName).Success, "Locked plugin update should report failure");
        Assert(File.ReadAllText(Path.Combine(testPlugin.FolderPath, "run.py")) == script, "Failed upgrade replaced installed plugin");
        File.WriteAllText(Path.Combine(fixture.FullName, "run.py"), script);
    }
    else
    {
        var entryScript = Path.Combine(fixture.FullName, "run.py");
        var link = Path.Combine(fixture.FullName, "linked-resource");
        File.WriteAllText(entryScript, "raise RuntimeError('incomplete update')");
        File.CreateSymbolicLink(link, "run.py");
        Assert(!ps.InstallPluginFromFolder(fixture.FullName).Success, "A linked plugin resource should fail to import");
        Assert(File.ReadAllText(Path.Combine(testPlugin.FolderPath, "run.py")) == script, "Failed update replaced the installed plugin");
        File.Delete(link);
        File.WriteAllText(entryScript, script);
    }
    var terminal = TerminalLogService.Instance;
    var prior = terminal.BeginTask();
    var next = terminal.BeginTask();
    terminal.EndTask(prior);
    terminal.CancelTask();
    Assert(prior.IsCancellationRequested && next.IsCancellationRequested, "Old task completion detached cancel from the new task");
    terminal.EndTask(next);
    var pidPath = Path.Combine(fixture.FullName, "子进程.pid");
    File.WriteAllText(Path.Combine(testPlugin.FolderPath, "run.py"), """
        import os, sys, pathlib, subprocess
        child = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(30)'])
        pathlib.Path(os.environ['PID_FILE']).write_text(str(child.pid))
        child.wait()
        """);
    var running = ps.ExecutePluginAsync(testPlugin, "DNA_unit_alpha", path1!, new() { ["PID_FILE"] = pidPath });
    using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
        while (!File.Exists(pidPath) || new FileInfo(pidPath).Length == 0) await Task.Delay(50, limit.Token);
    using (var child = Process.GetProcessById(int.Parse(File.ReadAllText(pidPath))))
    {
        terminal.CancelTask();
        Assert(await running.WaitAsync(TimeSpan.FromSeconds(5)) == -2, "Plugin did not return its cancel status");
        Assert(child.WaitForExit(4000), "Cancelling the plugin left its worker running");
    }
    File.WriteAllText(Path.Combine(fixture.FullName, "main.py"), script);
    foreach (var invalid in new[] { "{}invalid", """{"entry":"run.sh"}""", """{"entry":"../run.py"}""", """{"entry":"/outside.py"}""", """{"interpreter":"sh"}""", """{"inline_command":"unused"}""" })
    {
        File.WriteAllText(manifestPath, invalid);
        Assert(!ps.InstallPluginFromFolder(fixture.FullName).Success, $"Installed invalid manifest: {invalid}");
        Assert(ps.ListPlugins().Any(p => p.Id == fixture.Name), "Invalid import replaced working plugin");
    }
    File.Delete(manifestPath);
    Assert(ps.InstallPluginFromFolder(fixture.FullName).Success && ps.ListPlugins().Single(p => p.Id == fixture.Name).Entry == "main.py", "Manifestless Python plugin was not discovered");
    File.Delete(Path.Combine(fixture.FullName, "main.py"));
    File.Delete(Path.Combine(fixture.FullName, "run.py"));
    File.WriteAllText(Path.Combine(fixture.FullName, "index.xml"), "<action/>");
    File.WriteAllText(Path.Combine(fixture.FullName, "run.sh"), "exit 0");
    Assert(!ps.InstallPluginFromFolder(fixture.FullName).Success, "Accepted a legacy shell/XML plugin");
}
finally
{
    ps.DeletePlugins(new[] { jsonPlugin.FolderName, fixture.Name });
    fixture.Delete(true);
}
Console.WriteLine("  [OK] PluginService verified");

// 5. WorkspaceViewModel default-empty Pane 3, non-disabling menu clicks & split repack rules
var ws = new WorkspaceViewModel(() => { });
ws.LoadProject("DNA_unit_alpha", path1!);
Assert(!ws.HasSelectedAction, "Pane 3 MUST be empty by default");
ws.SelectMenuActionCommand.Execute("ExtractBin");
ws.IsBinCloudMode = true;
ws.BinCloudUrl = "https://example.invalid/ota.zip";
await ws.ExecuteActiveActionCommand.ExecuteAsync(null);
Assert(ws.ActionNotice.Contains("先解析"), "An unparsed payload must not extract everything");
ws.BinPartitions.Add(new() { Value = "vbmeta" });
await ws.ExecuteActiveActionCommand.ExecuteAsync(null);
Assert(ws.ActionNotice.Contains("至少勾选"), "An empty partition selection must not extract everything");
ws.SelectAllBinPartitionsCommand.Execute(null);
ws.BinCloudUrl += "?other";
Assert(ws.BinPartitions.Count == 0, "Changing source must discard stale selections");
// Accept the engine's HTTP connection but withhold the response. Cancellation
// must interrupt the live parser, not just dismiss the progress indicator.
using (var stalled = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
{
    stalled.Start();
    var port = ((System.Net.IPEndPoint)stalled.LocalEndpoint).Port;
    ws.BinCloudUrl = $"http://127.0.0.1:{port}/ota.zip";
    var parsing = ws.ParseBinSourceCommand.ExecuteAsync(null);
    try
    {
        using var connection = await stalled.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert(ws.ParseBinSourceCommand.IsRunning, "Pending parser should expose its busy state");
        ws.ParseBinSourceCancelCommand.Execute(null);
        await parsing.WaitAsync(TimeSpan.FromSeconds(5));
        Assert(ws.BinPartitions.Count == 0 && !ws.ParseBinSourceCommand.IsRunning, "Cancellation must finish without stale partitions");
        var stream = connection.GetStream();
        var buf = new byte[2048];
        while (await stream.ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(5)) != 0) { }
    }
    finally { ws.ParseBinSourceCommand.Cancel(); }
}
ws.SelectMenuActionCommand.Execute("RepackImg");
Assert(ws.SelectMenuActionCommand.CanExecute("ExtractImg"), "Menu buttons MUST stay enabled during scan (no flicker)");
Assert(ws.HasSelectedAction && ws.ShowRepackFormatRawSparse && !ws.ShowRepackBrLevel, "RepackImg rules mismatch");
ws.SelectMenuActionCommand.Execute("RepackDat");
Assert(!ws.ShowRepackFormatRawSparse && !ws.ShowRepackBrLevel, "RepackDat rules mismatch");
ws.SelectMenuActionCommand.Execute("RepackBr");
Assert(!ws.ShowRepackFormatRawSparse && ws.ShowRepackBrLevel, "RepackBr rules mismatch");
Console.WriteLine("  [OK] WorkspaceViewModel verified (zero button-disable flicker)");

// 6. SettingsViewModel decimal? DefaultSuperSizeGb spin-friendly round-trip (preserving user settings)
var settingsFile = AppPaths.SettingsFile;
string? savedSettingsJson = File.Exists(settingsFile) ? File.ReadAllText(settingsFile) : null;
try
{
    var svm = new SettingsViewModel(() => { });
    svm.DefaultSuperSizeGb = 9.0m;
    Assert(Math.Abs(SettingsService.Instance.Current.DefaultSuperSizeGb - 9.0) < 0.001, "SettingsViewModel persist failed");
    svm.DefaultSuperSizeGb = null;
    Assert(Math.Abs(SettingsService.Instance.Current.DefaultSuperSizeGb - 8.5) < 0.001, "SettingsViewModel null fallback failed");
    svm.Ext4SparePercent = 5;
    Assert(SettingsService.Instance.Current.Ext4SparePercent == 5, "Ext4SparePercent persist failed");
    svm.Ext4SparePercent = 99;
    Assert(SettingsService.Instance.Current.Ext4SparePercent == 10, "Ext4SparePercent upper clamp failed");
    svm.Ext4SparePercent = 0;
    Assert(SettingsService.Instance.Current.Ext4SparePercent == 1, "Ext4SparePercent lower clamp failed");
    svm.ResetDefaultsCommand.Execute(null);
    Assert(svm.Ext4SparePercent == 1 && SettingsService.Instance.Current.Ext4SparePercent == 1, "Ext4SparePercent default MUST be 1%");
}
finally
{
    if (savedSettingsJson != null)
        File.WriteAllText(settingsFile, savedSettingsJson);
    else if (File.Exists(settingsFile))
        File.Delete(settingsFile);
    SettingsService.Instance.Load();
}
Console.WriteLine("  [OK] SettingsViewModel verified");

// Cleanup (wait briefly for async WorkspaceViewModel scan process to exit so it won't recreate DNA_unit_alpha)
await Task.Delay(350);
ProjectService.Instance.DeleteProjects(new[] { "DNA_unit_alpha" });
Console.WriteLine("ALL C# SERVICE & VIEWMODEL TESTS PASSED 100%!");

sealed class TestHome : IDisposable
{
    public DirectoryInfo Directory { get; } = System.IO.Directory.CreateTempSubdirectory("dna-service-home-");
    public void Dispose() => Directory.Delete(recursive: true);
}
