using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using DnaLinuxDesktop.Views;
using SkiaSharp;

static class CaptionTests
{
    public static async Task Run()
    {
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
