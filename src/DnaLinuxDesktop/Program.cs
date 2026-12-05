using Avalonia;
using DnaLinuxDesktop.Services;

namespace DnaLinuxDesktop;

internal sealed class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
        if (WslgSession.IsActive &&
            string.Equals(Environment.GetEnvironmentVariable("DNA_WSLG_RENDERER"), "software", StringComparison.OrdinalIgnoreCase))
        {
            builder.With(new X11PlatformOptions { RenderingMode = new[] { X11RenderingMode.Software } });
        }
        return builder;
    }
}
