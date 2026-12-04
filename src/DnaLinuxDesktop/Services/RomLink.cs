using System.Diagnostics;
using System.Text;

namespace DnaLinuxDesktop.Services;

internal static class RomLink
{
    // Cygwin's system-file symlink representation is understood by the Windows ROM tools.
    // Preserve the Android target verbatim, including leading / and forward slashes.
    private static readonly byte[] Header = [.. "!<symlink>"u8, 0xff, 0xfe];

    internal static string? Target(FileSystemInfo entry)
    {
        if (entry.LinkTarget is { } native) return native;
        if (!OperatingSystem.IsWindows() || entry is not FileInfo file || !file.Exists ||
            file.Length < Header.Length + 4 || file.Length > 65536 || (file.Length & 1) != 0)
            return null;
        try
        {
            using var input = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> prefix = stackalloc byte[Header.Length];
            input.ReadExactly(prefix);
            if (!prefix.SequenceEqual(Header)) return null;
            var bytes = new byte[(int)(input.Length - Header.Length)];
            input.ReadExactly(bytes);
            if (bytes[^2] != 0 || bytes[^1] != 0) return null;
            var target = Encoding.Unicode.GetString(bytes, 0, bytes.Length - 2);
            return target.Contains('\0') ? null : target;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal static void Create(string path, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(path, target);
            return;
        }
        if (target.Length == 0 || target.Length * 2L + Header.Length + 2 > 65536 || target.Contains('\0'))
            throw new ArgumentException("软链接目标路径无效");
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(Header);
            stream.Write(Encoding.Unicode.GetBytes(target));
            stream.Write([0, 0]);
        }
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.System);
    }

    internal static void CopyHostLink(FileSystemInfo source, string destination)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(destination, source.LinkTarget!);
            return;
        }
        var info = AppPaths.PythonProcess(AppPaths.FindEngineScript("rom_links.py"));
        foreach (var argument in new[] { "copy-host-link", source.FullName, destination })
            info.ArgumentList.Add(argument);
        using var proc = Process.Start(info) ?? throw new IOException("无法复制链接");
        var error = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0) throw new IOException(error.Trim());
    }
}
