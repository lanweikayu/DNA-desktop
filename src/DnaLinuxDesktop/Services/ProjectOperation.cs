namespace DnaLinuxDesktop.Services;

// The workspace and detached history windows run on the UI thread. Hold the
// project lease across awaits so a checkout cannot replace an active pack input.
internal sealed class ProjectOperation : IDisposable
{
    private static readonly HashSet<string> Active = new(StringComparer.Ordinal);
    private readonly string _project;
    private ProjectOperation(string project) => _project = project;

    public static ProjectOperation? TryBegin(string projectPath)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectPath));
        return Active.Add(path) ? new ProjectOperation(path) : null;
    }

    public void Dispose() => Active.Remove(_project);
}
