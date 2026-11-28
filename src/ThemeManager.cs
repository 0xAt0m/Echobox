using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Echobox;

public sealed record ThemeDef(string Key, string Label, bool IsDark,
    string Bg, string Sidebar, string Panel, string PanelHover, string Stroke, string Fg, string Muted, string Accent);

public sealed record AccentDef(string Key, string Label, string Color);

/// <summary>Thèmes d'affichage. Les couleurs sont des ressources dynamiques remplacées à chaud.</summary>
public static class ThemeManager
{
    public static readonly ThemeDef[] Themes =
    {
        new("dark",     "Sombre",  true,  "#1E1F22", "#17181A", "#2B2D31", "#35373C", "#3A3C42", "#F2F3F5", "#A0A4AB", "#5865F2"),
        new("light",    "Clair",   false, "#F3F4F6", "#E6E8EC", "#FFFFFF", "#ECEEF2", "#D6D9DF", "#1F2329", "#5F6670", "#4F5BD5"),
        new("midnight", "Minuit",  true,  "#0B0D12", "#07080B", "#141824", "#1C2232", "#232A3D", "#E6EAF2", "#8A93A6", "#3B82F6"),
        new("neon",     "Néon",    true,  "#0A0A0F", "#050508", "#15131F", "#211C33", "#2E2547", "#F5F3FF", "#9B93B8", "#E040FB"),
        new("forest",   "Forêt",   true,  "#121915", "#0D120F", "#1B2620", "#24332A", "#2E4035", "#E8F1EA", "#93A89A", "#3BA55D"),
    };

    public static readonly AccentDef[] Accents =
    {
        new("theme",  "Du thème",  ""),
        new("blurple","Bleu-violet", "#5865F2"),
        new("blue",   "Bleu",      "#3B82F6"),
        new("green",  "Vert",      "#3BA55D"),
        new("orange", "Orange",    "#F97316"),
        new("pink",   "Rose",      "#EB459E"),
        new("red",    "Rouge",     "#ED4245"),
        new("purple", "Violet",    "#A855F7"),
    };

    public static ThemeDef Current { get; private set; } = Themes[0];

    public static ThemeDef Find(string? key) => Themes.FirstOrDefault(t => t.Key == key) ?? Themes[0];

    public static Color ParseColor(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static void Apply(string? themeKey, string? accentKey)
    {
        var t = Find(themeKey);
        Current = t;
        var accentHex = Accents.FirstOrDefault(a => a.Key == accentKey && a.Color != "")?.Color ?? t.Accent;
        var res = Application.Current.Resources;
        void Set(string key, string hex)
        {
            var b = new SolidColorBrush(ParseColor(hex));
            b.Freeze();
            res[key] = b;
        }
        Set("Bg", t.Bg);
        Set("Sidebar", t.Sidebar);
        Set("Panel", t.Panel);
        Set("PanelHover", t.PanelHover);
        Set("Stroke", t.Stroke);
        Set("Fg", t.Fg);
        Set("Muted", t.Muted);
        Set("Accent", accentHex);
        Set("AccentFg", IsLight(ParseColor(accentHex)) ? "#111111" : "#FFFFFF");

        foreach (Window w in Application.Current.Windows) ApplyTitleBar(w);
    }

    private static bool IsLight(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) > 170;

    // ----- Barre de titre Windows 11 assortie au thème -----

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_CAPTION_COLOR = 35;

    public static void ApplyTitleBar(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int dark = Current.IsDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            var c = ParseColor(Current.Bg);
            int colorRef = c.R | (c.G << 8) | (c.B << 16); // COLORREF = 0x00BBGGRR
            DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref colorRef, sizeof(int));
        }
        catch
        {
            // Windows 10 ou plus ancien : on garde la barre de titre par défaut.
        }
    }
}
