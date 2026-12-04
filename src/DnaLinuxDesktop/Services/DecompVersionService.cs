using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace DnaLinuxDesktop.Services;

// Transport only: all repository and safety decisions belong to the shared engine.
public class DecompVersionService(string decompPath)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    public async Task<VersionResult> RunAsync(string action, object? arguments = null)
    {
        var script = AppPaths.FindEngineScript("decomp_versions.py");
        var info = new ProcessStartInfo("python3") {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var part in new[] { script, Path.GetFullPath(decompPath), action }) info.ArgumentList.Add(part);
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        using var process = Process.Start(info) ?? throw new IOException("python3");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(JsonSerializer.Serialize(arguments ?? new { }, Json)).ConfigureAwait(false);
        process.StandardInput.Close();
        await process.WaitForExitAsync().ConfigureAwait(false);
        var (output, errors) = (await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        if (string.IsNullOrWhiteSpace(output)) throw new IOException(errors.Trim());
        var response = JsonSerializer.Deserialize<VersionResult>(output, Json);
        if (response is not { Ok: true } || process.ExitCode != 0)
            throw new IOException(response?.Error ?? errors.Trim());
        return response;
    }
}

public sealed record VersionResult
{
    public bool Ok { get; init; }
    public string? Error { get; init; }
    public bool Initialized { get; init; }
    public bool Dirty { get; init; }
    public bool Preview { get; init; }
    public bool Merging { get; init; }
    public string? PreviewBranch { get; init; }
    public string? Kind { get; init; }
    public string? ReturnBranch { get; init; }
    public string? Branch { get; init; }
    public string? Head { get; init; }
    public VersionFile[] Changes { get; init; } = [];
    public VersionCommit[] Commits { get; init; } = [];
    public VersionBranch[] Branches { get; init; } = [];
    public VersionFile[] Files { get; init; } = [];
    public string Diff { get; init; } = "";
    public bool Truncated { get; init; }
}
public sealed record VersionCommit(string Hash, string ShortHash, string Date, string Message, string[] Parents)
{
    public string Title => Message.Split('\n', 2)[0];
    public string Caption => $"{ShortHash}  ·  {Date}";
}
public sealed record VersionBranch(string Name, string Hash, bool Current)
{
    public override string ToString() => Name;
}
public sealed record VersionFile(string Path, string Status, string? OldBlob, string? NewBlob, long? OldSize, long? NewSize)
{
    public override string ToString() => $"{Status}   {Path}";
}
