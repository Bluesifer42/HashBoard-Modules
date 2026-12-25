using System.Globalization;

namespace HashBoard.Lights;

/// <summary>A colour as lights take it: red, green and blue, 0 to 255 each.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    /// <summary>The colours offered as swatches, and the names hb lights colour knows.</summary>
    public static readonly IReadOnlyList<(string Name, Rgb Colour)> Named = new (string, Rgb)[]
    {
        ("White", new(255, 255, 255)), ("Warm white", new(255, 170, 90)), ("Red", new(255, 0, 0)), ("Orange", new(255, 80, 0)),
        ("Amber", new(255, 150, 0)), ("Yellow", new(255, 220, 0)), ("Lime", new(140, 255, 0)), ("Green", new(0, 255, 0)),
        ("Mint", new(0, 255, 130)), ("Cyan", new(0, 255, 255)), ("Sky", new(0, 140, 255)), ("Blue", new(0, 0, 255)),
        ("Purple", new(130, 0, 255)), ("Magenta", new(255, 0, 255)), ("Pink", new(255, 50, 130)),
    };

    public string Hex => $"#{R:X2}{G:X2}{B:X2}";

    /// <summary>Its name when it is one of the swatches, else its #RRGGBB.</summary>
    public string Words
    {
        get { var me = this; var hit = Named.FirstOrDefault(n => n.Colour == me); return hit.Name ?? Hex; }
    }

    /// <summary>Reads a swatch's name, #RRGGBB, RRGGBB or #RGB.</summary>
    public static bool TryParse(string? text, out Rgb colour)
    {
        colour = default;
        var t = (text ?? "").Trim();
        foreach (var (name, c) in Named)
            if (string.Equals(name.Replace(" ", ""), t.Replace(" ", "").Replace("-", ""), StringComparison.OrdinalIgnoreCase)) { colour = c; return true; }
        t = t.TrimStart('#');
        if (t.Length == 3) t = string.Concat(t.Select(ch => new string(ch, 2)));
        if (t.Length != 6 || !t.All(Uri.IsHexDigit)) return false;
        int v = int.Parse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        colour = new((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    static byte Part(double x) => (byte)Math.Round(Math.Clamp(x, 0, 255));

    /// <summary>The same colour with this much of its light (0 to 1). A part that is lit stays lit unless it is 0.</summary>
    public Rgb Times(double amount)
    {
        byte To(byte part) => amount <= 0 || part == 0 ? (byte)0 : Math.Max((byte)1, Part(part * amount));
        return new(To(R), To(G), To(B));
    }

    /// <summary>On the way from this colour (0) to another (1).</summary>
    public Rgb Mix(Rgb other, double how) => new(Part(R + (other.R - R) * how), Part(G + (other.G - G) * how), Part(B + (other.B - B) * how));

    /// <summary>Where it is on the wheel (0 to 1), how strong it is (0 = white) and how light (0 = black).</summary>
    public (double Hue, double Strength, double Light) Hue()
    {
        double max = Math.Max(R, Math.Max(G, B)), span = max - Math.Min(R, Math.Min(G, B));
        if (span == 0) return (0, 0, max / 255);
        double h = max == R ? (G - B) / span : max == G ? 2 + (B - R) / span : 4 + (R - G) / span;
        return ((h / 6 + 1) % 1, span / max, max / 255);
    }

    /// <summary>Full-brightness colour from a hue (0 to 1 round the wheel) and how strong it is (0 = white, 1 = pure).</summary>
    public static Rgb FromHue(double hue, double strength)
    {
        hue = (Math.Clamp(hue, 0, 1) % 1) * 6;
        strength = Math.Clamp(strength, 0, 1);
        double Part(double n) { double k = (n + hue) % 6; return 1 - strength * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1)); }
        static byte To(double x) => (byte)Math.Round(Math.Clamp(x, 0, 1) * 255);
        return new(To(Part(5)), To(Part(3)), To(Part(1)));
    }
}
