using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Echobox;

public sealed record UpdateInfo(Version Version, string Tag, string ZipUrl, string? Sha256Url, long Size, string Notes);

/// <summary>
/// Mise à jour automatique depuis les releases GitHub du dépôt.
/// 1. Lit la dernière release publiée (API publique, sans jeton : le dépôt doit être public).
/// 2. Télécharge l'archive Echobox-win-x64.zip et vérifie son empreinte SHA-256.
/// 3. Remplace les fichiers de l'appli (un exe en cours d'exécution peut être renommé, pas écrasé),
///    relance la nouvelle version et quitte. Les sons et réglages (%APPDATA%) ne sont pas touchés.
/// </summary>
public static class Updater
{
    /// <summary>Dépôt GitHub « propriétaire/nom ».</summary>
    public const string Repository = "0xAt0m/Echobox";
    public const string AssetName = "Echobox-win-x64.zip";
    public const string UpdatedArg = "--updated";
    private const string OldSuffix = ".old";

    public static Version CurrentVersion =>
        typeof(Updater).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);

    /// <summary>
    /// Nom de la version de test (« PR-12 ») si cet exe vient de l'installeur joint à une pull request,
    /// sinon null. Une version de test n'est jamais remplacée automatiquement : la mise à jour est
    /// seulement proposée, pour pouvoir tester tranquillement.
    /// </summary>
    public static string? TestBuild { get; } = typeof(Updater).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .OfType<System.Reflection.AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "EchoboxTestBuild")?.Value is { Length: > 0 } t ? t : null;

    /// <summary>Version affichée : « 0.13.1 » ou « 0.13.1 (test PR-12) ».</summary>
    public static string DisplayVersion => TestBuild == null ? CurrentVersion.ToString() : $"{CurrentVersion} (test {TestBuild})";

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Echobox-Updater", CurrentVersion.ToString()));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return http;
    }

    /// <summary>Renvoie la mise à jour disponible, ou null si l'appli est à jour.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken token = default)
    {
        using var http = CreateClient();
        using var resp = await http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", token);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // aucune release (ou dépôt privé)
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(token));
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return null;

        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!TryParseVersion(tag, out var version) || version <= CurrentVersion) return null;

        string? zipUrl = null, shaUrl = null;
        long size = 0;
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString();
            var url = asset.GetProperty("browser_download_url").GetString();
            if (name == AssetName) { zipUrl = url; size = asset.GetProperty("size").GetInt64(); }
            else if (name == AssetName + ".sha256") shaUrl = url;
        }
        if (zipUrl == null) return null;
        var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        return new UpdateInfo(version, tag, zipUrl, shaUrl, size, notes);
    }

    public static bool TryParseVersion(string tag, out Version version)
    {
        var t = tag.Trim().TrimStart('v', 'V');
        var dash = t.IndexOf('-');
        if (dash >= 0) t = t[..dash];
        if (Version.TryParse(t, out var v))
        {
            version = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            return true;
        }
        version = new Version(0, 0, 0);
        return false;
    }

    /// <summary>Télécharge, vérifie et décompresse la mise à jour. Renvoie le dossier prêt à installer.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, CancellationToken token = default)
    {
        var work = Path.Combine(Path.GetTempPath(), "Echobox-update");
        if (Directory.Exists(work)) Directory.Delete(work, true);
        Directory.CreateDirectory(work);
        var zipPath = Path.Combine(work, AssetName);

        using var http = CreateClient();
        http.Timeout = TimeSpan.FromMinutes(10);
        await using (var src = await http.GetStreamAsync(info.ZipUrl, token))
        await using (var dst = File.Create(zipPath))
            await src.CopyToAsync(dst, token);

        if (info.Size > 0 && new FileInfo(zipPath).Length != info.Size)
            throw new InvalidDataException("Téléchargement incomplet.");

        if (info.Sha256Url != null)
        {
            var expected = (await http.GetStringAsync(info.Sha256Url, token)).Trim().Split(' ', '\t', '\n', '\r')[0];
            string actual;
            await using (var f = File.OpenRead(zipPath))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(f, token));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Empreinte SHA-256 incorrecte : mise à jour refusée.");
        }

        var extracted = Path.Combine(work, "files");
        ZipFile.ExtractToDirectory(zipPath, extracted);
        if (!File.Exists(Path.Combine(extracted, "Echobox.exe")))
            throw new InvalidDataException("Archive de mise à jour invalide (Echobox.exe absent).");
        return extracted;
    }

    /// <summary>Dossier d'installation standard (celui d'install.bat).</summary>
    public static string InstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Echobox");

    /// <summary>
    /// Vrai si l'exe tourne depuis le dossier temporaire : c'est le cas quand on double-clique sur
    /// Echobox.exe à l'intérieur du zip, sans l'extraire. Ce dossier est en lecture seule pour la
    /// mise à jour et Windows peut le vider à tout moment.
    /// </summary>
    public static bool IsRunningFromTemp()
    {
        var exe = Environment.ProcessPath;
        return exe != null && IsUnder(exe, Path.GetTempPath());
    }

    /// <summary>
    /// Remplace les fichiers de l'appli par ceux de <paramref name="newFiles"/> puis lance la nouvelle version.
    /// Si l'appli tourne depuis le dossier temporaire (zip ouvert sans extraction), ou si son dossier
    /// n'est pas modifiable, la nouvelle version est installée dans le dossier standard.
    /// L'appelant doit quitter juste après.
    /// </summary>
    public static void InstallAndRestart(string newFiles, bool startHidden)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'exe inconnu.");
        var appDir = Path.GetDirectoryName(exe)!;
        var targetDir = IsRunningFromTemp() ? InstallDir : appDir;
        try
        {
            CopyFiles(newFiles, targetDir);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException && !SameDir(targetDir, InstallDir))
        {
            targetDir = InstallDir;
            CopyFiles(newFiles, targetDir);
        }
        Launch(targetDir, startHidden ? $"{UpdatedArg} {AutoStart.MinimizedArg}" : UpdatedArg);
    }

    /// <summary>
    /// Copie la version en cours (lancée depuis le zip) dans le dossier standard et la relance de là.
    /// Le démarrage automatique et les raccourcis sont repointés par la nouvelle instance.
    /// L'appelant doit quitter juste après. Renvoie false si la copie a échoué.
    /// </summary>
    public static bool RelocateToInstallDir(bool startHidden)
    {
        try
        {
            var appDir = Path.GetDirectoryName(Environment.ProcessPath)!;
            CopyFiles(appDir, InstallDir);
            Launch(InstallDir, startHidden ? $"{RelocatedArg} {AutoStart.MinimizedArg}" : RelocatedArg);
            return true;
        }
        catch { return false; }
    }

    public const string RelocatedArg = "--relocated";

    /// <summary>Copie tous les fichiers de <paramref name="sourceDir"/> dans <paramref name="targetDir"/>,
    /// en renommant d'abord les fichiers existants (possible même pour un exe en cours d'exécution).
    /// En cas d'échec, remet l'ancienne version en place.</summary>
    private static void CopyFiles(string sourceDir, string targetDir)
    {
        var replaced = new List<(string target, string? backup)>();
        try
        {
            foreach (var src in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                if (src.EndsWith(OldSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                var target = Path.Combine(targetDir, Path.GetRelativePath(sourceDir, src));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                string? backup = null;
                if (File.Exists(target))
                {
                    backup = target + OldSuffix;
                    if (File.Exists(backup)) File.Delete(backup);
                    File.Move(target, backup);
                }
                replaced.Add((target, backup));
                File.Copy(src, target);
            }
        }
        catch
        {
            // Échec en cours de route : on remet l'ancienne version en place.
            foreach (var (target, backup) in replaced)
            {
                try
                {
                    if (File.Exists(target)) File.Delete(target);
                    if (backup != null) File.Move(backup, target);
                }
                catch { }
            }
            throw;
        }
    }

    private static void Launch(string dir, string args)
    {
        var exe = Path.Combine(dir, "Echobox.exe");
        Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = dir });
    }

    private static bool SameDir(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar),
                      Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    private static bool IsUnder(string path, string dir)
    {
        var root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Au démarrage d'une nouvelle version : supprime les fichiers de l'ancienne.</summary>
    public static void CleanupOldFiles()
    {
        try
        {
            var dir = Path.GetDirectoryName(Environment.ProcessPath);
            if (dir == null) return;
            foreach (var f in Directory.EnumerateFiles(dir, "*" + OldSuffix, SearchOption.AllDirectories))
            {
                try { File.Delete(f); } catch { }
            }
            var work = Path.Combine(Path.GetTempPath(), "Echobox-update");
            if (Directory.Exists(work)) Directory.Delete(work, true);
        }
        catch { }
    }
}
