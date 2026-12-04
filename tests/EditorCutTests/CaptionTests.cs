using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using System.Runtime.InteropServices;
using DnaLinuxDesktop.Views;
using SkiaSharp;

static class CaptionTests
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    private static void CheckWindowIcons()
    {
        // The editor and archive browser each open as independent taskbar windows.
        foreach (var window in new Window[] { new TextEditorWindow(), new ArchivePreviewWindow(), new Window() })
        {
            try
            {
                window.Show();
                var hwnd = window.TryGetPlatformHandle()?.Handle ?? 0;
                const uint WM_GETICON = 0x007F;
                if (window.Icon == null || hwnd == 0 || SendMessage(hwnd, WM_GETICON, 1, 0) == 0)
                    throw new Exception($"Missing native application icon on {window.GetType().Name}");
            }
            finally { window.Close(); }
        }
        Console.WriteLine("PASS native icons for independent windows and dialogs");
    }

    public static async Task Run()
    {
        CheckWindowIcons();
        var w = new DecompVersionsWindow();
        try {
            w.Show();
            foreach (var theme in new[]{ThemeVariant.Light, ThemeVariant.Dark}) {
                w.RequestedThemeVariant = theme;
                await Task.Delay(220);
                var shell = w.FindControl<Grid>("VersionShell")!;
                using var bitmap = new RenderTargetBitmap(new PixelSize((int)shell.Bounds.Width,(int)shell.Bounds.Height));
                bitmap.Render(shell);
                using var encoded = new MemoryStream(); bitmap.Save(encoded); encoded.Position = 0;
                using var pixels = SKBitmap.Decode(encoded);
                foreach (var kind in new[]{"Minimize", "Maximize", "Close"}) {
                    var b = w.FindControl<Button>(kind+"CaptionButton")!;
                    var center = b.TranslatePoint(new Point(b.Bounds.Width/2,b.Bounds.Height/2), shell)!.Value;
                    int x=(int)center.X,y=(int)center.Y, contrasting=0;
                    var bg=pixels.GetPixel(x-12,y);
                    for(int i=x-7;i<=x+7;i++) for(int j=y-7;j<=y+7;j++) {
                        var p=pixels.GetPixel(i,j);
                        if (Math.Abs(p.Red-bg.Red)+Math.Abs(p.Green-bg.Green)+Math.Abs(p.Blue-bg.Blue)>200) contrasting++;
                    }
                    if (contrasting<14) throw new Exception($"{theme} {kind}: glyph not visible, {contrasting} pixels");
                    Console.WriteLine($"PASS {theme} {kind}: {contrasting} contrasting glyph pixels");
                }
            }
        } finally { w.Close(); }
    }
}
