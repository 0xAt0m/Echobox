using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Echobox.Audio;
using NAudio.CoreAudioApi;

namespace Echobox;

/// <summary>Description d'une sauvegarde (fichier manifest.json de l'archive).</summary>
public sealed class BackupManifest
{
    public const string FormatName = "echobox-backup";
    public string Format { get; set; } = FormatName;
    public int FormatVersion { get; set; } = 1;
    public string? AppVersion { get; set; }
    public DateTime CreatedAt { get; set; }
    public int SoundCount { get; set; }

    // Les identifiants de périphériques changent d'un PC à l'autre : on garde leurs noms
    // pour retrouver les mêmes (casque, micro, VB-Cable) sur le nouveau PC.
    public string? InputDeviceName { get; set; }
    public string? VirtualMicDeviceName { get; set; }
    public string? MonitorDeviceName { get; set; }
}

/// <summary>Ce que l'utilisateur choisit d'importer.</summary>
public sealed class ImportOptions
{
    public bool Sounds { get; set; } = true;
    /// <summary>Vrai : les sons actuels sont remplacés. Faux : les sons importés s'ajoutent.</summary>
    public bool ReplaceSounds { get; set; }
    public bool Settings { get; set; } = true;
}

public sealed class ImportReport
{
    public int Added { get; set; }
    public int AlreadyPresent { get; set; }
    public int HotkeysDropped { get; set; }
    public int DevicesNotFound { get; set; }
    public bool SettingsImported { get; set; }
    public string? SafetyCopy { get; set; }
}

/// <summary>Sauvegarde lue depuis une archive, avec ses fichiers extraits dans un dossier temporaire.</summary>
public sealed class BackupContents : IDisposable
{
    public required BackupManifest Manifest { get; init; }
    public required AppConfig Config { get; init; }
    public required string FilesDir { get; init; }
    public string SoundsDir => Path.Combine(FilesDir, "sounds");
    public string IconsDir => Path.Combine(FilesDir, "icons");

    public void Dispose()
    {
        try { Directory.Delete(FilesDir, true); } catch { }
    }
}

/// <summary>
/// Export et import de tous les sons et réglages d'Echobox dans une seule archive .zip,
/// pour passer d'un PC à un autre ou garder une copie de secours.
///
/// Contenu de l'archive :
///   manifest.json   version, date, noms des périphériques audio
///   config.json     réglages et liste des sons (même format que %APPDATA%\Echobox\config.json)
///   sounds\…        fichiers audio
///   icons\…         icônes des sons
/// </summary>
public static class Backup
{
    public static string SafetyDir => Path.Combine(ConfigStore.DataDir, "sauvegardes");

    public static string DefaultFileName => $"Echobox-sauvegarde-{DateTime.Now:yyyy-MM-dd}.zip";

    /// <summary>Écrit l'archive. Renvoie le nombre de sons exportés (ceux dont le fichier a disparu sont ignorés).</summary>
    public static int Export(AppConfig config, string zipPath)
    {
        var copy = Clone(config);
        copy.Sounds = config.Sounds.Where(s => File.Exists(Path.Combine(ConfigStore.SoundsDir, SafeName(s.FileName))))
                                   .Select(Clone).ToList();
        var manifest = new BackupManifest
        {
            AppVersion = Updater.CurrentVersion.ToString(3),
            CreatedAt = DateTime.Now,
            SoundCount = copy.Sounds.Count,
            InputDeviceName = DeviceName(DataFlow.Capture, config.InputDeviceId),
            VirtualMicDeviceName = DeviceName(DataFlow.Render, config.VirtualMicDeviceId),
            MonitorDeviceName = DeviceName(DataFlow.Render, config.MonitorDeviceId)
        };

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(zipPath))!);
        var tmp = zipPath + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            WriteJson(zip, "manifest.json", manifest);
            WriteJson(zip, "config.json", copy);
            foreach (var s in copy.Sounds)
            {
                zip.CreateEntryFromFile(Path.Combine(ConfigStore.SoundsDir, SafeName(s.FileName)),
                                        "sounds/" + SafeName(s.FileName), CompressionLevel.Optimal);
                if (s.IconFileName == null) continue;
                var icon = Path.Combine(ConfigStore.IconsDir, SafeName(s.IconFileName));
                if (File.Exists(icon))
                    zip.CreateEntryFromFile(icon, "icons/" + SafeName(s.IconFileName), CompressionLevel.Optimal);
            }
        }
        File.Move(tmp, zipPath, true);
        return copy.Sounds.Count;
    }

    /// <summary>Lit une archive créée par <see cref="Export"/>. Lève InvalidDataException si ce n'en est pas une.</summary>
    public static BackupContents Read(string zipPath)
    {
        var dir = Path.Combine(Path.GetTempPath(), "Echobox-import-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var configEntry = zip.GetEntry("config.json")
                ?? throw new InvalidDataException("Ce fichier n'est pas une sauvegarde Echobox (config.json absent).");
            var config = ReadJson<AppConfig>(configEntry)
                ?? throw new InvalidDataException("La sauvegarde est illisible (config.json vide).");
            var manifestEntry = zip.GetEntry("manifest.json");
            var manifest = (manifestEntry != null ? ReadJson<BackupManifest>(manifestEntry) : null) ?? new BackupManifest();
            if (manifest.Format != BackupManifest.FormatName)
                throw new InvalidDataException("Ce fichier n'est pas une sauvegarde Echobox.");

            Directory.CreateDirectory(Path.Combine(dir, "sounds"));
            Directory.CreateDirectory(Path.Combine(dir, "icons"));
            foreach (var entry in zip.Entries)
            {
                // Seuls les fichiers à plat de sounds\ et icons\ sont extraits, sous leur seul nom
                // (aucun chemin de l'archive ne peut écrire ailleurs).
                var parts = entry.FullName.Replace('\\', '/').Split('/');
                if (parts.Length != 2 || parts[0] is not ("sounds" or "icons") || parts[1].Length == 0) continue;
                var name = SafeName(parts[1]);
                if (name.Length == 0) continue;
                entry.ExtractToFile(Path.Combine(dir, parts[0], name), true);
            }

            config.Sounds ??= new();
            config.VoiceEffectHotkeys ??= new();
            config.VoiceEffectAmounts ??= new();
            config.Sounds = config.Sounds
                .Where(s => !string.IsNullOrEmpty(s.FileName) && File.Exists(Path.Combine(dir, "sounds", SafeName(s.FileName))))
                .ToList();
            manifest.SoundCount = config.Sounds.Count;
            return new BackupContents { Manifest = manifest, Config = config, FilesDir = dir };
        }
        catch (Exception ex) when (ex is not InvalidDataException)
        {
            try { Directory.Delete(dir, true); } catch { }
            if (ex is JsonException) throw new InvalidDataException("La sauvegarde est illisible : " + ex.Message, ex);
            throw;
        }
        catch
        {
            try { Directory.Delete(dir, true); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Fusionne la sauvegarde avec la configuration actuelle, copie les fichiers et enregistre.
    /// Une copie de secours de l'état actuel est faite avant toute modification.
    /// Renvoie la nouvelle configuration (l'appli doit redémarrer pour l'utiliser).
    /// </summary>
    public static (AppConfig config, ImportReport report) Import(AppConfig current, BackupContents backup, ImportOptions options)
    {
        var report = new ImportReport();

        Directory.CreateDirectory(SafetyDir);
        var safety = Path.Combine(SafetyDir, $"avant-import-{DateTime.Now:yyyy-MM-dd-HHmmss}.zip");
        Export(current, safety);
        report.SafetyCopy = safety;

        AppConfig result;
        if (options.Settings)
        {
            result = Clone(backup.Config);
            // Propres à ce PC : on garde les valeurs actuelles.
            result.DevicesInitialized = current.DevicesInitialized;
            result.TrayHintShown = current.TrayHintShown;
            result.InputDeviceId = MatchDevice(DataFlow.Capture, backup.Config.InputDeviceId, backup.Manifest.InputDeviceName, current.InputDeviceId, report);
            result.VirtualMicDeviceId = MatchDevice(DataFlow.Render, backup.Config.VirtualMicDeviceId, backup.Manifest.VirtualMicDeviceName, current.VirtualMicDeviceId, report);
            result.MonitorDeviceId = MatchDevice(DataFlow.Render, backup.Config.MonitorDeviceId, backup.Manifest.MonitorDeviceName, current.MonitorDeviceId, report);
            report.SettingsImported = true;
        }
        else
        {
            result = Clone(current);
        }

        result.Sounds = options.Sounds && options.ReplaceSounds ? new() : current.Sounds.Select(Clone).ToList();
        if (options.Sounds)
        {
            foreach (var src in backup.Config.Sounds)
            {
                if (result.Sounds.Any(s => s.Id == src.Id)) { report.AlreadyPresent++; continue; }
                var item = Clone(src);
                var ext = Path.GetExtension(SafeName(src.FileName)).ToLowerInvariant();
                item.FileName = item.Id + ext;
                if (!options.ReplaceSounds && File.Exists(Path.Combine(ConfigStore.SoundsDir, item.FileName)))
                {
                    item.Id = Guid.NewGuid().ToString("N");
                    item.FileName = item.Id + ext;
                }
                File.Copy(Path.Combine(backup.SoundsDir, SafeName(src.FileName)),
                          Path.Combine(ConfigStore.SoundsDir, item.FileName), true);

                item.IconFileName = null;
                if (src.IconFileName != null)
                {
                    var icon = Path.Combine(backup.IconsDir, SafeName(src.IconFileName));
                    if (File.Exists(icon))
                    {
                        item.IconFileName = item.Id + Path.GetExtension(icon).ToLowerInvariant();
                        File.Copy(icon, Path.Combine(ConfigStore.IconsDir, item.IconFileName), true);
                    }
                }

                // Un raccourci déjà pris par un autre son (ou par « Tout arrêter », ou un effet de voix) n'est pas repris.
                if (item.Hotkey != null && (result.Sounds.Any(s => item.Hotkey.SameAs(s.Hotkey)) || item.Hotkey.SameAs(result.StopAllHotkey) ||
                                            result.VoiceEffectHotkeys.Values.Any(h => item.Hotkey.SameAs(h))))
                {
                    item.Hotkey = null;
                    report.HotkeysDropped++;
                }
                result.Sounds.Add(item);
                report.Added++;
            }
        }

        ConfigStore.Save(result);
        // L'instance en cours ne doit plus réécrire l'ancienne configuration avant de redémarrer.
        ConfigStore.Frozen = true;

        if (options.Sounds && options.ReplaceSounds) DeleteUnreferencedFiles(result);
        return (result, report);
    }

    /// <summary>Supprime les fichiers de sons et d'icônes qui ne servent plus (ils restent dans la copie de secours).</summary>
    private static void DeleteUnreferencedFiles(AppConfig config)
    {
        var sounds = config.Sounds.Select(s => s.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var icons = config.Sounds.Where(s => s.IconFileName != null).Select(s => s.IconFileName!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.GetFiles(ConfigStore.SoundsDir))
            if (!sounds.Contains(Path.GetFileName(f))) { try { File.Delete(f); } catch { } }
        foreach (var f in Directory.GetFiles(ConfigStore.IconsDir))
            if (!icons.Contains(Path.GetFileName(f))) { try { File.Delete(f); } catch { } }
    }

    /// <summary>
    /// Retrouve sur ce PC le périphérique choisi dans la sauvegarde. Aucun choisi (« aucun ») : aucun.
    /// Même identifiant (même PC) ou même nom : celui-là. Sinon on garde le choix actuel.
    /// </summary>
    private static string? MatchDevice(DataFlow flow, string? savedId, string? savedName, string? currentId, ImportReport report)
    {
        if (savedId == null) return null;
        List<DeviceInfo> devices;
        try { devices = AudioEngine.ListDevices(flow); } catch { return currentId; }
        var match = devices.FirstOrDefault(d => d.Id == savedId)
                 ?? (savedName == null ? null : devices.FirstOrDefault(d => string.Equals(d.Name, savedName, StringComparison.OrdinalIgnoreCase)));
        if (match != null) return match.Id;
        report.DevicesNotFound++;
        return currentId;
    }

    private static string? DeviceName(DataFlow flow, string? id)
    {
        if (id == null) return null;
        try { return AudioEngine.ListDevices(flow).FirstOrDefault(d => d.Id == id)?.Name; }
        catch { return null; }
    }

    /// <summary>Nom de fichier seul, sans dossier ni caractère interdit.</summary>
    private static string SafeName(string? name)
    {
        var n = Path.GetFileName(name ?? "");
        return n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || n is "." or ".." ? "" : n;
    }

    private static T Clone<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, ConfigStore.Options), ConfigStore.Options)!;

    private static void WriteJson<T>(ZipArchive zip, string name, T value)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        JsonSerializer.Serialize(stream, value, ConfigStore.Options);
    }

    private static T? ReadJson<T>(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return JsonSerializer.Deserialize<T>(stream, ConfigStore.Options);
    }
}
