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

    /// <summary>
    /// Remplace les fichiers de l'appli par ceux de <paramref name="newFiles"/> puis lance la nouvelle version.
    /// L'appelant doit quitter juste après.
    /// </summary>
    public static void InstallAndRestart(string newFiles, bool startHidden)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'exe inconnu.");
        var appDir = Path.GetDirectoryName(exe)!;
        var replaced = new List<(string target, string backup)>();
        try
        {
            foreach (var src in Directory.EnumerateFiles(newFiles, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(appDir, Path.GetRelativePath(newFiles, src));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target))
                {
                    var backup = target + OldSuffix;
                    if (File.Exists(backup)) File.Delete(backup);
                    File.Move(target, backup); // possible même pour l'exe en cours d'exécution
                    replaced.Add((target, backup));
                }
                File.Copy(src, target);
            }
        }
        catch
        {
            // Échec en cours de route : on remet l'ancienne version en place.
            foreach (var (target, backup) in replaced)
            {
                try { if (File.Exists(target)) File.Delete(target); File.Move(backup, target); } catch { }
            }
            throw;
        }

        var args = startHidden ? $"{UpdatedArg} {AutoStart.MinimizedArg}" : UpdatedArg;
        Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = appDir });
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
