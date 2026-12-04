namespace DnaLinuxDesktop.Services;

public static class AppPaths
{
    public static string HomeDir => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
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
            Path.Combine("/usr/local/DNA/engine", name),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "engine", name)),
            Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "src", "engine", name))
        };
        return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
    }

    public static string ToolsDir
    {
        get
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "tools"),
                "/usr/local/DNA/tools",
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "tools")),
                Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "src", "tools"))
            };
            return candidates.FirstOrDefault(Directory.Exists) ?? candidates[0];
        }
    }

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
        if (actual == config || actual.StartsWith(config + Path.DirectorySeparatorChar, StringComparison.Ordinal))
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
