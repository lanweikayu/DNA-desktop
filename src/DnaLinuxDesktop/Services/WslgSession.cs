namespace DnaLinuxDesktop.Services;

internal static class WslgSession
{
    public static bool IsActive
    {
        get
        {
            if (!OperatingSystem.IsLinux() ||
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WSL_DISTRO_NAME")))
                return false;

            // WSLg exports its XWayland server on local display 0. WSL can
            // also run DNA on a different X server, e.g. via SSH or Xvfb.
            var display = Environment.GetEnvironmentVariable("DISPLAY") ?? "";
            if (display.StartsWith("unix:", StringComparison.Ordinal))
                display = display[4..];
            return (display == ":0" || display.StartsWith(":0.", StringComparison.Ordinal)) &&
                   File.Exists("/mnt/wslg/versions.txt");
        }
    }
}
