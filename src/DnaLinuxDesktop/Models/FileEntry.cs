using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DnaLinuxDesktop.Models;

public enum FileIconKind
{
    Folder,
    Symlink,
    Image,
    Archive,
    Binary,
    Script,
    Config,
    File
}

public partial class FileEntry : ObservableObject
{
    private static StreamGeometry? _folderGeom;
    private static StreamGeometry? _symlinkGeom;
    private static StreamGeometry? _imageGeom;
    private static StreamGeometry? _archiveGeom;
    private static StreamGeometry? _scriptGeom;
    private static StreamGeometry? _fileGeom;

    private static StreamGeometry GetGeom(ref StreamGeometry? cache, string data) =>
        cache ??= StreamGeometry.Parse(data);

    private static readonly IBrush FolderBrush = new SolidColorBrush(Color.Parse("#F59E0B"));
    private static readonly IBrush SymlinkBrush = new SolidColorBrush(Color.Parse("#38BDF8"));
    private static readonly IBrush ImageBrush = new SolidColorBrush(Color.Parse("#60A5FA"));
    private static readonly IBrush ArchiveBrush = new SolidColorBrush(Color.Parse("#A78BFA"));
    private static readonly IBrush BinaryBrush = new SolidColorBrush(Color.Parse("#818CF8"));
    private static readonly IBrush ScriptBrush = new SolidColorBrush(Color.Parse("#4ADE80"));
    private static readonly IBrush ConfigBrush = new SolidColorBrush(Color.Parse("#FBBF24"));
    private static readonly IBrush FileBrush = new SolidColorBrush(Color.Parse("#94A3B8"));

    public string Name { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public string RelativeLocation { get; set; } = string.Empty;
    public bool IsDirectory { get; set; }
    public bool IsSymlink { get; set; }
    public string SymlinkTarget { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string SizeDisplay { get; set; } = string.Empty;
    public string TypeDisplay { get; set; } = string.Empty;
    public string ModifiedDisplay { get; set; } = string.Empty;
    public FileIconKind IconKind { get; set; } = FileIconKind.File;

    public bool CanOpenAsFile => !IsDirectory;
    public bool HasRelativeLocation => !string.IsNullOrEmpty(RelativeLocation);

    public StreamGeometry IconData => IconKind switch
    {
        FileIconKind.Folder => GetGeom(ref _folderGeom, "M10 4H4c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V8c0-1.1-.9-2-2-2h-8l-2-2z"),
        FileIconKind.Symlink => GetGeom(ref _symlinkGeom, "M3.9 12c0-1.71 1.39-3.1 3.1-3.1h4V7H7c-2.76 0-5 2.24-5 5s2.24 5 5 5h4v-1.9H7c-1.71 0-3.1-1.39-3.1-3.1zM8 13h8v-2H8v2zm9-6h-4v1.9h4c1.71 0 3.1 1.39 3.1 3.1s-1.39 3.1-3.1 3.1h-4V17h4c2.76 0 5-2.24 5-5s-2.24-5-5-5z"),
        FileIconKind.Image => GetGeom(ref _imageGeom, "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm0 14.5c-2.49 0-4.5-2.01-4.5-4.5S9.51 7.5 12 7.5s4.5 2.01 4.5 4.5-2.01 4.5-4.5 4.5zm0-5.5c-.55 0-1 .45-1 1s.45 1 1 1 1-.45 1-1-.45-1-1-1z"),
        FileIconKind.Archive => GetGeom(ref _archiveGeom, "M20 6h-3V4c0-1.1-.9-2-2-2H9c-1.1 0-2 .9-2 2v2H4c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V8c0-1.1-.9-2-2-2zM9 4h6v2H9V4zm11 16H4V8h16v12zm-9-9h2v2h-2v-2zm0 4h2v3h-2v-3z"),
        FileIconKind.Script => GetGeom(ref _scriptGeom, "M9.4 16.6L4.8 12l4.6-4.6L8 6l-6 6 6 6 1.4-1.4zm5.2 0l4.6-4.6-4.6-4.6L16 6l6 6-6 6-1.4-1.4z"),
        _ => GetGeom(ref _fileGeom, "M14 2H6c-1.1 0-2 .9-2 2v16c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V8l-6-6zm2 16H8v-2h8v2zm0-4H8v-2h8v2zm-3-5V3.5L18.5 9H13z")
    };

    public IBrush IconBrush => IconKind switch
    {
        FileIconKind.Folder => FolderBrush,
        FileIconKind.Symlink => SymlinkBrush,
        FileIconKind.Image => ImageBrush,
        FileIconKind.Archive => ArchiveBrush,
        FileIconKind.Binary => BinaryBrush,
        FileIconKind.Script => ScriptBrush,
        FileIconKind.Config => ConfigBrush,
        _ => FileBrush
    };

    public string DisplayName => IsSymlink ? $"{Name} -> {SymlinkTarget}" : Name;

    [ObservableProperty]
    private bool _isSelected;
}
