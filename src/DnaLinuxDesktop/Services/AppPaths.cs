using System.Diagnostics;
using System.Text;

namespace DnaLinuxDesktop.Services;

public static class AppPaths
{
    public static string HomeDir => Environment.GetEnvironmentVariable("DNA_HOME") is { Length: > 0 } home && Path.IsPathFullyQualified(home)
        ? Path.GetFullPath(home) : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    internal static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    public static string ProductName => OperatingSystem.IsWindows() ? "DNA-desktop-windows" : "DNA-desktop-linux";
    public static string ConfigDir => Path.Combine(HomeDir, ".DNA");
    public static string SettingsFile => Path.Combine(ConfigDir, "settings.json");
    public static string PluginsDir => Path.Combine(ConfigDir, "plugins");
    public static string ProjectBaseDirectory => SettingsService.Instance.Current.ProjectBaseDirectory is { } parent
        && Path.IsPathFullyQualified(parent) && !parent.Contains('\0') ? Path.GetFullPath(parent) : HomeDir;
    public static string ProjectsRootDir => Path.Combine(ProjectBaseDirectory, "DNA");

    public static string EngineScriptPath => FindEngineScript("dna_cli.py");

    public static string FindEngineScript(string name)
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "engine", name),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "engine", name)),
            Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "src", "engine", name))
        };
        return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
    }

    public static string ToolsDir
    {
        get
        {
            if (Environment.GetEnvironmentVariable("DNA_TOOLS_DIR") is { Length: > 0 } configured)
                return Path.GetFullPath(configured);
            var folder = OperatingSystem.IsWindows() ? "tools-windows" : "tools";
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "tools"),
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", folder)),
                Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "src", folder))
            };
            return candidates.FirstOrDefault(Directory.Exists) ?? candidates[0];
        }
    }

    internal static ProcessStartInfo PythonProcess(string script)
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "python", "python.exe");
        var executable = Environment.GetEnvironmentVariable("DNA_PYTHON");
        if (string.IsNullOrWhiteSpace(executable))
            executable = OperatingSystem.IsWindows() ? (File.Exists(bundled) ? bundled : "python.exe") : "python3";
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in new[] { "-X", "utf8", "-u", script })
            info.ArgumentList.Add(arg);
        var dirs = new[] { ToolsDir, Path.Combine(AppContext.BaseDirectory, "git", "cmd"), Path.GetDirectoryName(executable) };
        info.Environment["PATH"] = string.Join(Path.PathSeparator, dirs.Where(dir => Directory.Exists(dir))
            .Append(Environment.GetEnvironmentVariable("PATH") ?? string.Empty));
        info.Environment["DNA_TOOLS_DIR"] = ToolsDir;
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        info.Environment["PYTHONUTF8"] = "1";
        info.Environment["PYTHONUNBUFFERED"] = "1";
        return info;
    }

    internal static bool IsValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name is not "." and not ".." &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.Contains('\\') &&
        (!OperatingSystem.IsWindows() || (!name.EndsWith('.') && !name.EndsWith(' ') &&
            !System.Text.RegularExpressions.Regex.IsMatch(name,
                @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])(\.|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)));

    private static string CanonicalDirectory(string path, int depth = 0)
    {
        if (depth > 40) throw new IOException("Too many directory links.");
        var current = Path.GetPathRoot(path)!;
        foreach (var part in path[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (new DirectoryInfo(current).LinkTarget is { } target)
                current = CanonicalDirectory(Path.GetFullPath(target, Path.GetDirectoryName(current)!), depth + 1);
        }
        return current;
    }

    public static void ValidateProjectRoot(string root)
    {
        if (new DirectoryInfo(root).LinkTarget != null)
            throw new IOException(LocalizationService.Instance["UnsafeProjectRoot"]);
        var config = CanonicalDirectory(ConfigDir);
        var actual = CanonicalDirectory(root);
        if (actual.Equals(config, PathComparison) || actual.StartsWith(config + Path.DirectorySeparatorChar, PathComparison))
            throw new IOException(LocalizationService.Instance["UnsafeProjectRoot"]);
    }

    public static void EnsureConfigDirectories()
    {
        Directory.CreateDirectory(ConfigDir);
        Directory.CreateDirectory(PluginsDir);
    }

    public static void EnsureDirectories()
    {
        EnsureConfigDirectories();
        var root = ProjectsRootDir;
        ValidateProjectRoot(root);
        Directory.CreateDirectory(root);
    }
}
