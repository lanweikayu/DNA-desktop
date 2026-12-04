using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Utilities;

namespace DnaLinuxDesktop.Views;

// Keep a single selectable text document: styling never changes clipboard text.
public sealed class DiffTextView : SelectableTextBlock
{
    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);
    public DiffTextView()
    {
        FontFamily = FontFamily.Parse("monospace");
        ActualThemeVariantChanged += (_, _) => InvalidateTextLayout();
    }

    protected override TextLayout CreateTextLayout(string? text)
    {
        if (text == null || !text.StartsWith("--- ", StringComparison.Ordinal)) return base.CreateTextLayout(text);
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        var face = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        var added = new GenericTextRunProperties(face, FontSize, foregroundBrush: Brush.Parse(dark ? "#86EFAC" : "#166534"));
        var removed = new GenericTextRunProperties(face, FontSize, foregroundBrush: Brush.Parse(dark ? "#FDA4A4" : "#B91C1C"));
        var spans = new List<ValueSpan<TextRunProperties>>();
        bool inHunk = false;
        for (int start = 0; start < text.Length;) {
            var end = text.IndexOf('\n', start);
            if (end < 0) end = text.Length; else end++;
            var line = text.AsSpan(start, end-start);
            if (line.StartsWith("@@ ")) inHunk = true;
            else if (inHunk && line[0] is '+' or '-')
                spans.Add(new(start, line.Length, line[0] == '+' ? added : removed));
            start = end;
        }
        return new TextLayout(text, face, FontSize, Foreground, flowDirection: FlowDirection, textStyleOverrides: spans);
    }
}
