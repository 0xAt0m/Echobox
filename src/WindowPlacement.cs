using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using IOPath = System.IO.Path;
using IOFile = System.IO.File;
using IODirectory = System.IO.Directory;

namespace Echobox;

/// <summary>
/// Retient l'écran, la position, la taille et l'état (fenêtré ou agrandi) de la fenêtre principale
/// dans %APPDATA%\Echobox\fenetre.json, et les rend à l'ouverture suivante, y compris après une
/// mise à jour ou un import. Fichier à part de config.json : un import ou une réinitialisation des
/// réglages ne le touche pas.
/// Si l'écran d'origine n'est plus branché, la fenêtre revient sur l'écran principal.
/// </summary>
public sealed class WindowPlacementKeeper
{
    private static string FilePath => IOPath.Combine(ConfigStore.DataDir, "fenetre.json");

    private readonly Window _window;
    private readonly DispatcherTimer _saveDelay;
    private bool _restored;

    public WindowPlacementKeeper(Window window)
    {
        _window = window;
        _saveDelay = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveDelay.Tick += (_, _) => { _saveDelay.Stop(); Save(); };

        // Une place connue : WPF ne doit pas recentrer la fenêtre par-dessus.
        if (Load() != null) window.WindowStartupLocation = WindowStartupLocation.Manual;

        // SourceInitialized arrive au premier Show(), avant que la fenêtre soit visible.
        window.SourceInitialized += (_, _) => Restore();
        // Enregistrement au fil de l'eau (1 s après le dernier changement) : la place est gardée
        // même si Echobox est coupé net (arrêt du PC, plantage).
        window.LocationChanged += (_, _) => SaveSoon();
        window.SizeChanged += (_, _) => SaveSoon();
        window.StateChanged += (_, _) => SaveSoon();
    }

    private void SaveSoon()
    {
        if (!_restored) return;
        _saveDelay.Stop();
        _saveDelay.Start();
    }

    /// <summary>Enregistre la place actuelle (fermeture, mise à jour, passage dans la zone de notification).</summary>
    public void Save()
    {
        _saveDelay.Stop();
        if (!_restored) return; // fenêtre jamais affichée : on garde la place enregistrée
        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(hwnd, ref wp)) return;

        var (dx, dy) = WorkspaceOffset();
        var r = Shift(wp.rcNormalPosition, dx, dy);
        if (r.Right - r.Left < 50 || r.Bottom - r.Top < 50) return;
        // Réduite dans la barre des tâches : on rouvre comme avant la réduction.
        var maximized = wp.showCmd == SW_SHOWMAXIMIZED ||
                        (wp.showCmd == SW_SHOWMINIMIZED && (wp.flags & WPF_RESTORETOMAXIMIZED) != 0) ||
                        _window.WindowState == WindowState.Maximized;
        var saved = new SavedPlacement
        {
            Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom,
            Maximized = maximized
        };
        try
        {
            IODirectory.CreateDirectory(ConfigStore.DataDir);
            var tmp = FilePath + ".tmp";
            IOFile.WriteAllText(tmp, JsonSerializer.Serialize(saved, new JsonSerializerOptions { WriteIndented = true }));
            IOFile.Move(tmp, FilePath, true);
        }
        catch { /* pas grave : la fenêtre s'ouvrira au centre */ }
    }

    private static SavedPlacement? Load()
    {
        try
        {
            if (!IOFile.Exists(FilePath)) return null;
            var p = JsonSerializer.Deserialize<SavedPlacement>(IOFile.ReadAllText(FilePath));
            if (p == null || p.Right - p.Left < 50 || p.Bottom - p.Top < 50) return null;
            return p;
        }
        catch { return null; }
    }

    private void Restore()
    {
        try
        {
            var saved = Load();
            var hwnd = new WindowInteropHelper(_window).Handle;
            if (saved == null || hwnd == IntPtr.Zero) return;

            var rect = new RECT { Left = saved.Left, Top = saved.Top, Right = saved.Right, Bottom = saved.Bottom };
            var monitor = MonitorFromRect(ref rect, MONITOR_DEFAULTTONULL);
            if (monitor == IntPtr.Zero)
            {
                // Écran débranché : taille d'origine, centrée sur l'écran principal, agrandie si elle l'était.
                rect = CenterOn(MonitorFromWindow(IntPtr.Zero, MONITOR_DEFAULTTOPRIMARY), rect);
            }
            else
            {
                rect = FitInto(monitor, rect);
            }

            var (dx, dy) = WorkspaceOffset();
            var wp = new WINDOWPLACEMENT
            {
                length = Marshal.SizeOf<WINDOWPLACEMENT>(),
                flags = 0,
                // La fenêtre est encore cachée ici ; WPF l'affiche juste après dans l'état ainsi choisi.
                showCmd = saved.Maximized ? SW_SHOWMAXIMIZED : SW_SHOWNORMAL,
                ptMinPosition = new POINT { X = -1, Y = -1 },
                ptMaxPosition = new POINT { X = -1, Y = -1 },
                rcNormalPosition = Shift(rect, -dx, -dy)
            };
            SetWindowPlacement(hwnd, ref wp);
        }
        catch { /* place par défaut */ }
        finally { _restored = true; }
    }

    /// <summary>Ramène le rectangle (coordonnées d'écran) dans la zone de travail de l'écran
    /// (résolution baissée, barre des tâches déplacée…).</summary>
    private static RECT FitInto(IntPtr monitor, RECT r)
    {
        var work = WorkArea(monitor);
        if (work == null) return r;
        var a = work.Value;
        var w = Math.Min(r.Right - r.Left, a.Right - a.Left);
        var h = Math.Min(r.Bottom - r.Top, a.Bottom - a.Top);
        var x = Math.Clamp(r.Left, a.Left, a.Right - w);
        var y = Math.Clamp(r.Top, a.Top, a.Bottom - h);
        return new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
    }

    private static RECT CenterOn(IntPtr monitor, RECT r)
    {
        var work = WorkArea(monitor);
        if (work == null) return r;
        var a = work.Value;
        var w = Math.Min(r.Right - r.Left, a.Right - a.Left);
        var h = Math.Min(r.Bottom - r.Top, a.Bottom - a.Top);
        var x = a.Left + (a.Right - a.Left - w) / 2;
        var y = a.Top + (a.Bottom - a.Top - h) / 2;
        return new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
    }

    /// <summary>
    /// rcNormalPosition de GetWindowPlacement / SetWindowPlacement est en « coordonnées de zone de
    /// travail » : décalées de la barre des tâches quand elle est en haut ou à gauche de l'écran
    /// principal. Ce décalage permet de passer en coordonnées d'écran, celles qu'on enregistre.
    /// </summary>
    private static (int dx, int dy) WorkspaceOffset()
    {
        var primary = MonitorFromWindow(IntPtr.Zero, MONITOR_DEFAULTTOPRIMARY);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (primary == IntPtr.Zero || !GetMonitorInfo(primary, ref info)) return (0, 0);
        return (info.rcWork.Left - info.rcMonitor.Left, info.rcWork.Top - info.rcMonitor.Top);
    }

    private static RECT Shift(RECT r, int dx, int dy) =>
        new() { Left = r.Left + dx, Top = r.Top + dy, Right = r.Right + dx, Bottom = r.Bottom + dy };

    private static RECT? WorkArea(IntPtr monitor)
    {
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return null;
        return info.rcWork;
    }

    private sealed class SavedPlacement
    {
        public int Left { get; set; }
        public int Top { get; set; }
        public int Right { get; set; }
        public int Bottom { get; set; }
        public bool Maximized { get; set; }
    }

    // ---------- Win32 ----------

    private const int SW_SHOWNORMAL = 1, SW_SHOWMINIMIZED = 2, SW_SHOWMAXIMIZED = 3;
    private const int WPF_RESTORETOMAXIMIZED = 2;
    private const int MONITOR_DEFAULTTONULL = 0, MONITOR_DEFAULTTOPRIMARY = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length, flags, showCmd;
        public POINT ptMinPosition, ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public int dwFlags;
    }

    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT wp);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT wp);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref RECT rect, int flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hWnd, int flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
}
