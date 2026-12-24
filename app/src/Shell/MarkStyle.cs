namespace SightPilot.Shell;

/// <summary>The colours of one mark: of the words, of what is behind them, and of the frame around the target.</summary>
public readonly record struct MarkStyle(Color Ink, Color Back, Color Frame) {
    // --accent and --ink in tokens.css.
    static readonly Color Usual = Color.FromArgb(0x1f, 0x6f, 0xeb), Dark = Color.FromArgb(0x1b, 0x1d, 0x21), Light = Color.White;

    /// <summary>Fills in what was not given so that the words can be read. Both given are taken as they are.</summary>
    public static MarkStyle For(Color? ink, Color? back) {
        var b = back ?? (ink is { } i && Contrast(i, Usual) < 3 ? Contrast(i, Light) >= 3 ? Light : Dark : Usual);
        // White is what people expect on a strong colour, even where black would measure a little better.
        return new(ink ?? (Contrast(Light, b) >= 3 ? Light : Dark), b, back ?? Usual);
    }

    /// <summary>The line around frames, so they show on any background.</summary>
    public Color Halo => Contrast(Light, Frame) >= 3 ? Color.FromArgb(225, Light) : Color.FromArgb(150, Dark);

    /// <summary>Reads a CSS colour; null when it is none. Marks are never translucent, so alpha is dropped.</summary>
    public static Color? Colour(string? text) {
        text = text?.Trim() ?? "";
        if (text.StartsWith('#') && text.Length is 5 or 9) text = text[..(text.Length == 5 ? 4 : 7)];
        // A bare number would be read as a packed colour.
        if (text.Length == 0 || char.IsAsciiDigit(text[0]) || text[0] == '#' && text.Length is not (4 or 7)) return null;
        try {
            var c = ColorTranslator.FromHtml(text);
            return c.IsEmpty ? null : Color.FromArgb(c.R, c.G, c.B);
        } catch (Exception e) when (e is ArgumentException or FormatException) {
            return null;
        }
    }

    /// <summary>The contrast ratio of WCAG, 1 to 21.</summary>
    public static double Contrast(Color a, Color b) {
        static double Part(byte c) => c <= 10 ? c / 255.0 / 12.92 : Math.Pow((c / 255.0 + 0.055) / 1.055, 2.4);
        static double Luminance(Color c) => 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
