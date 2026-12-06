using System.Windows.Media;

namespace Vireo.Controls;

/// <summary>
/// How tabs go when they are shredded, the same five as on the phone (Settings, Tabs: Shred animation). The animations
/// themselves are drawn by the window's interface (Shell/shred.js); Bubble is the default.
/// </summary>
public static class ShredMotion
{
    public static readonly string[] Kinds = ["bubble", "ribbons", "button", "slash", "crosscut"];
}

/// <summary>The shred's colours, shared with the Shred question.</summary>
internal static class ShredPlay
{
    public static Color Red => App.LightLook ? Color.FromRgb(0xC2, 0x1A, 0x3A) : Color.FromRgb(0xD4, 0x2A, 0x4A);

    public static Color Mix(Color a, Color b, double p) => Color.FromArgb((byte)Lerp(a.A, b.A, p), (byte)Lerp(a.R, b.R, p), (byte)Lerp(a.G, b.G, p), (byte)Lerp(a.B, b.B, p));

    private static double Lerp(double a, double b, double p) => a + (b - a) * p;
}
