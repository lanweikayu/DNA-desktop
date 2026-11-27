namespace DnaLinuxDesktop.Services;

public static class AppPaths
{
    public static string HomeDir => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string ConfigDir => Path.Combine(HomeDir, ".DNA");
    public static string SettingsFile => Path.Combine(ConfigDir, "settings.json");
    public static string PluginsDir => Path.Combine(ConfigDir, "plugins");
    public static string ProjectsRootDir => Path.Combine(HomeDir, "DNA");

    public static string EngineScriptPath
    {
        get
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "engine", "dna_cli.py"),
                "/usr/local/DNA/engine/dna_cli.py",
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "engine", "dna_cli.py")),
                Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "src", "engine", "dna_cli.py"))
            };
            return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
        }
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

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(ConfigDir);
        Directory.CreateDirectory(PluginsDir);
        Directory.CreateDirectory(ProjectsRootDir);
    }
}
