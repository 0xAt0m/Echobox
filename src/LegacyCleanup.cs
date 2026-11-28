using System.Diagnostics;
using System.IO;

namespace Echobox;

/// <summary>
/// Désinstalle les versions antérieures au démarrage, quelle que soit la façon dont Echobox a été
/// installée (install.bat, zip de la release ou mise à jour automatique) :
/// l'ancienne « Soundboard » (avant le renommage) et toute autre copie d'Echobox.
/// Les données (%APPDATA%\SoundboardW11 puis %APPDATA%\Echobox) ne sont jamais touchées :
/// elles sont reprises par ConfigStore.
/// </summary>
public static class LegacyCleanup
{
    private const string LegacyExeName = "Soundboard";
    private const string LegacyProduct = "Soundboard";
    private const string ShortcutName = "Echobox.lnk";
    private const string LegacyShortcutName = "Soundboard.lnk";

    private static string ProgramsDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
    private static string LegacyInstallDir => Path.Combine(ProgramsDir, "SoundboardW11");
    private static string StartMenuDir => Environment.GetFolderPath(Environment.SpecialFolder.Programs);
    private static string DesktopDir => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    /// <summary>
    /// Arrête les anciennes versions encore lancées. À appeler avant de charger la configuration
    /// et d'enregistrer les raccourcis clavier, qu'elles bloqueraient sinon.
    /// </summary>
    public static void StopOldInstances()
    {
        var self = Environment.ProcessId;
        foreach (var p in Process.GetProcessesByName(LegacyExeName).Concat(Process.GetProcessesByName("Echobox")))
        {
            using (p)
            {
                try
                {
                    if (p.Id == self || !IsOldVersion(p)) continue;
                    p.Kill();
                    p.WaitForExit(3000);
                }
                catch
                {
                    // Processus déjà terminé ou inaccessible : on continue.
                }
            }
        }
    }

    private static bool IsOldVersion(Process p)
    {
        var path = p.MainModule?.FileName;
        if (string.IsNullOrEmpty(path)) return false;
        if (p.ProcessName.Equals("Echobox", StringComparison.OrdinalIgnoreCase))
            // Une autre copie d'Echobox (ailleurs sur le disque) : l'instance unique empêche
            // normalement ce cas ; on ne touche qu'aux versions plus anciennes.
            return !SamePath(path, Environment.ProcessPath) && IsOlder(path);
        // L'ancienne soundboard : produit « Soundboard » compilé à partir de ce projet.
        var info = FileVersionInfo.GetVersionInfo(path);
        return info.ProductName == LegacyProduct || IsUnder(path, LegacyInstallDir);
    }

    private static bool IsOlder(string exePath)
    {
        var theirs = FileVersionInfo.GetVersionInfo(exePath);
        var mine = typeof(LegacyCleanup).Assembly.GetName().Version ?? new Version(0, 0);
        var their = new Version(theirs.FileMajorPart, theirs.FileMinorPart, theirs.FileBuildPart);
        return their < new Version(mine.Major, mine.Minor, Math.Max(0, mine.Build));
    }

    /// <summary>
    /// Supprime l'ancien programme, ses raccourcis et son démarrage auto, puis s'assure qu'Echobox
    /// a son propre raccourci dans le menu Démarrer. Lent (disque, COM) : à lancer en arrière-plan.
    /// </summary>
    public static void RemoveOldInstallAndFixShortcuts()
    {
        var exe = Environment.ProcessPath;
        bool hadDesktopShortcut = false;

        // Anciens raccourcis « Soundboard » (menu Démarrer et Bureau).
        foreach (var dir in new[] { StartMenuDir, DesktopDir })
        {
            var lnk = SafeCombine(dir, LegacyShortcutName);
            if (lnk == null || !File.Exists(lnk)) continue;
            var target = ReadShortcutTarget(lnk);
            if (target != null && !target.EndsWith(LegacyExeName + ".exe", StringComparison.OrdinalIgnoreCase)) continue;
            if (TryDelete(lnk) && dir == DesktopDir) hadDesktopShortcut = true;
        }

        // Ancien dossier d'installation (le processus vient d'être arrêté ; on réessaie un peu).
        if (exe != null && !IsUnder(exe, LegacyInstallDir))
        {
            for (int i = 0; i < 5 && Directory.Exists(LegacyInstallDir); i++)
            {
                try { Directory.Delete(LegacyInstallDir, true); }
                catch { Thread.Sleep(1000); }
            }
        }

        // Raccourcis Echobox : toujours dans le menu Démarrer, sur le Bureau s'il y en avait un.
        if (exe == null) return;
        EnsureShortcut(SafeCombine(StartMenuDir, ShortcutName), exe, createIfMissing: true);
        EnsureShortcut(SafeCombine(DesktopDir, ShortcutName), exe, createIfMissing: hadDesktopShortcut);
    }

    private static void EnsureShortcut(string? lnk, string exe, bool createIfMissing)
    {
        if (lnk == null) return;
        try
        {
            var exists = File.Exists(lnk);
            if (!exists && !createIfMissing) return;
            if (exists && SamePath(ReadShortcutTarget(lnk), exe)) return;
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic link = shell.CreateShortcut(lnk);
            link.TargetPath = exe;
            link.WorkingDirectory = Path.GetDirectoryName(exe);
            link.IconLocation = exe + ",0";
            link.Description = "Echobox";
            link.Save();
        }
        catch
        {
            // Pas de raccourci : l'appli fonctionne quand même.
        }
    }

    private static string? ReadShortcutTarget(string lnk)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return null;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic link = shell.CreateShortcut(lnk);
            string target = link.TargetPath;
            return string.IsNullOrEmpty(target) ? null : target;
        }
        catch { return null; }
    }

    private static string? SafeCombine(string dir, string name) =>
        string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, name);

    private static bool TryDelete(string file)
    {
        try { File.Delete(file); return true; } catch { return false; }
    }

    private static bool SamePath(string? a, string? b) =>
        a != null && b != null &&
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsUnder(string path, string dir)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}
