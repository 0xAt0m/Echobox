using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Echobox.Audio;
using NAudio.CoreAudioApi;

namespace Echobox;

/// <summary>Ce qu'une archive contient (tout, pour changer de PC, ou seulement quelques sons à partager).</summary>
[Flags]
public enum BackupParts
{
    None = 0,
    /// <summary>Sons, avec icônes, volumes et rognages.</summary>
    Sounds = 1,
    /// <summary>Raccourcis clavier des sons.</summary>
    SoundHotkeys = 2,
    /// <summary>Périphériques, volumes, voix et mixage, intensité des effets de voix, normalisation.</summary>
    Audio = 4,
    /// <summary>Raccourcis « Tout arrêter » et des effets de voix.</summary>
    Shortcuts = 8,
    /// <summary>Thème, couleur, disposition, démarrage, mises à jour.</summary>
    Appearance = 16,
    Settings = Audio | Shortcuts | Appearance,
    All = Sounds | SoundHotkeys | Settings
}

/// <summary>Description d'une sauvegarde (fichier manifest.json de l'archive).</summary>
public sealed class BackupManifest
{
    public const string FormatName = "echobox-backup";
    public string Format { get; set; } = FormatName;
    public int FormatVersion { get; set; } = 2;
    /// <summary>Parties présentes. Absent (archives v1, avant la v0.11) : tout.</summary>
    public BackupParts? Parts { get; set; }
    public string? AppVersion { get; set; }
    public DateTime CreatedAt { get; set; }
    public int SoundCount { get; set; }

    // Les identifiants de périphériques changent d'un PC à l'autre : on garde leurs noms
    // pour retrouver les mêmes (casque, micro, VB-Cable) sur le nouveau PC.
    public string? InputDeviceName { get; set; }
    public string? VirtualMicDeviceName { get; set; }
    public string? MonitorDeviceName { get; set; }

    [JsonIgnore]
    public BackupParts Contents => Parts ?? BackupParts.All;
    public bool Has(BackupParts part) => (Contents & part) == part;
}

/// <summary>Ce que l'utilisateur choisit d'exporter.</summary>
public sealed class ExportOptions
{
    public BackupParts Parts { get; set; } = BackupParts.All;
    /// <summary>Sons à exporter (identifiants). null = tous.</summary>
    public IReadOnlyCollection<string>? SoundIds { get; set; }
}

/// <summary>Ce que l'utilisateur choisit d'importer.</summary>
public sealed class ImportOptions
{
    public BackupParts Parts { get; set; } = BackupParts.All;
    /// <summary>Sons à importer (identifiants dans l'archive). null = tous.</summary>
    public IReadOnlyCollection<string>? SoundIds { get; set; }
    /// <summary>Vrai : les sons actuels sont remplacés. Faux : les sons importés s'ajoutent.</summary>
    public bool ReplaceSounds { get; set; }
    /// <summary>Vrai si des réglages sont importés : Echobox doit redémarrer pour les appliquer.</summary>
    public bool NeedsRestart => (Parts & BackupParts.Settings) != 0;
}

public sealed class ImportReport
{
    public int Added { get; set; }
    public int AlreadyPresent { get; set; }
    public int HotkeysDropped { get; set; }
    public int DevicesNotFound { get; set; }
    /// <summary>Parties réellement importées.</summary>
    public BackupParts Imported { get; set; }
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
/// Export et import des sons et réglages d'Echobox dans une archive .zip : tout (pour passer
/// d'un PC à un autre, ou garder une copie de secours) ou seulement certains sons (pour les
/// partager avec des amis).
///
/// Contenu de l'archive :
///   manifest.json   version, date, parties présentes, noms des périphériques audio
///   config.json     réglages et liste des sons (même format que %APPDATA%\Echobox\config.json ;
///                   les parties non exportées gardent leurs valeurs par défaut)
///   sounds\…        fichiers audio
///   icons\…         icônes des sons
/// </summary>
public static class Backup
{
    public static string SafetyDir => Path.Combine(ConfigStore.DataDir, "sauvegardes");

    public static string DefaultFileName => $"Echobox-sauvegarde-{DateTime.Now:yyyy-MM-dd}.zip";

    /// <summary>Nom proposé pour un export : sauvegarde (avec réglages), un son, ou un lot de sons.</summary>
    public static string SuggestFileName(AppConfig config, ExportOptions options)
    {
        if ((options.Parts & BackupParts.Settings) != 0) return DefaultFileName;
        if (options.SoundIds is { Count: 1 } ids)
        {
            var one = config.Sounds.FirstOrDefault(s => ids.Contains(s.Id));
            var invalid = Path.GetInvalidFileNameChars();
            var name = new string((one?.Name ?? "").Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
            if (name.Length > 0) return $"Echobox-son-{name}.zip";
        }
        return $"Echobox-sons-{DateTime.Now:yyyy-MM-dd}.zip";
    }

    /// <summary>Écrit l'archive. Renvoie le nombre de sons exportés (ceux dont le fichier a disparu sont ignorés).</summary>
    public static int Export(AppConfig config, string zipPath, ExportOptions? options = null)
    {
        options ??= new ExportOptions();
        var parts = options.Parts;
        if (!parts.HasFlag(BackupParts.Sounds)) parts &= ~BackupParts.SoundHotkeys;

        // On part des valeurs par défaut : seules les parties choisies sont écrites
        // (un pack de sons partagé ne contient ni tes périphériques ni tes réglages).
        var copy = new AppConfig();
        if (parts.HasFlag(BackupParts.Audio))
        {
            CopyAudio(config, copy);
            copy.InputDeviceId = config.InputDeviceId;
            copy.VirtualMicDeviceId = config.VirtualMicDeviceId;
            copy.MonitorDeviceId = config.MonitorDeviceId;
        }
        if (parts.HasFlag(BackupParts.Shortcuts)) CopyShortcuts(config, copy);
        if (parts.HasFlag(BackupParts.Appearance)) CopyAppearance(config, copy);

        copy.Sounds = !parts.HasFlag(BackupParts.Sounds) ? new() : config.Sounds
            .Where(s => options.SoundIds == null || options.SoundIds.Contains(s.Id))
            .Where(s => File.Exists(Path.Combine(ConfigStore.SoundsDir, SafeName(s.FileName))))
            .Select(Clone).ToList();
        if (!parts.HasFlag(BackupParts.SoundHotkeys))
            foreach (var s in copy.Sounds) s.Hotkey = null;

        var manifest = new BackupManifest
        {
            Parts = parts,
            AppVersion = Updater.CurrentVersion.ToString(3),
            CreatedAt = DateTime.Now,
            SoundCount = copy.Sounds.Count
        };
        if (parts.HasFlag(BackupParts.Audio))
        {
            manifest.InputDeviceName = DeviceName(DataFlow.Capture, config.InputDeviceId);
            manifest.VirtualMicDeviceName = DeviceName(DataFlow.Render, config.VirtualMicDeviceId);
            manifest.MonitorDeviceName = DeviceName(DataFlow.Render, config.MonitorDeviceId);
        }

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
    /// Seules les parties choisies (et présentes dans l'archive) sont reprises.
    /// Une copie de secours de l'état actuel est faite avant toute modification.
    /// Renvoie la nouvelle configuration (si des réglages sont importés, l'appli doit redémarrer).
    /// </summary>
    public static (AppConfig config, ImportReport report) Import(AppConfig current, BackupContents backup, ImportOptions options)
    {
        var report = new ImportReport();
        var parts = options.Parts & backup.Manifest.Contents;
        if (!parts.HasFlag(BackupParts.Sounds)) parts &= ~BackupParts.SoundHotkeys;
        report.Imported = parts;

        Directory.CreateDirectory(SafetyDir);
        var safety = Path.Combine(SafetyDir, $"avant-import-{DateTime.Now:yyyy-MM-dd-HHmmss}.zip");
        Export(current, safety);
        report.SafetyCopy = safety;

        var src = backup.Config;
        var result = Clone(current);
        if (parts.HasFlag(BackupParts.Audio))
        {
            CopyAudio(src, result);
            result.InputDeviceId = MatchDevice(DataFlow.Capture, src.InputDeviceId, backup.Manifest.InputDeviceName, current.InputDeviceId, report);
            result.VirtualMicDeviceId = MatchDevice(DataFlow.Render, src.VirtualMicDeviceId, backup.Manifest.VirtualMicDeviceName, current.VirtualMicDeviceId, report);
            result.MonitorDeviceId = MatchDevice(DataFlow.Render, src.MonitorDeviceId, backup.Manifest.MonitorDeviceName, current.MonitorDeviceId, report);
        }
        if (parts.HasFlag(BackupParts.Shortcuts)) CopyShortcuts(src, result);
        if (parts.HasFlag(BackupParts.Appearance)) CopyAppearance(src, result);

        var replace = parts.HasFlag(BackupParts.Sounds) && options.ReplaceSounds;
        result.Sounds = replace ? new() : current.Sounds.Select(Clone).ToList();
        if (parts.HasFlag(BackupParts.Sounds))
        {
            foreach (var s in src.Sounds.Where(s => options.SoundIds == null || options.SoundIds.Contains(s.Id)))
            {
                if (result.Sounds.Any(x => x.Id == s.Id)) { report.AlreadyPresent++; continue; }
                var item = Clone(s);
                var ext = Path.GetExtension(SafeName(s.FileName)).ToLowerInvariant();
                item.FileName = item.Id + ext;
                if (!replace && File.Exists(Path.Combine(ConfigStore.SoundsDir, item.FileName)))
                {
                    item.Id = Guid.NewGuid().ToString("N");
                    item.FileName = item.Id + ext;
                }
                File.Copy(Path.Combine(backup.SoundsDir, SafeName(s.FileName)),
                          Path.Combine(ConfigStore.SoundsDir, item.FileName), true);

                item.IconFileName = null;
                if (s.IconFileName != null)
                {
                    var icon = Path.Combine(backup.IconsDir, SafeName(s.IconFileName));
                    if (File.Exists(icon))
                    {
                        item.IconFileName = item.Id + Path.GetExtension(icon).ToLowerInvariant();
                        File.Copy(icon, Path.Combine(ConfigStore.IconsDir, item.IconFileName), true);
                    }
                }

                if (!parts.HasFlag(BackupParts.SoundHotkeys)) item.Hotkey = null;
                // Un raccourci déjà pris par un autre son (ou par « Tout arrêter », ou un effet de voix) n'est pas repris.
                if (item.Hotkey != null && IsTaken(result, item.Hotkey))
                {
                    item.Hotkey = null;
                    report.HotkeysDropped++;
                }
                result.Sounds.Add(item);
                report.Added++;
            }
        }

        // Raccourcis globaux importés déjà utilisés par un de tes sons gardés : le son garde le sien.
        if (parts.HasFlag(BackupParts.Shortcuts))
        {
            bool UsedBySound(HotkeyDef h) => result.Sounds.Any(s => h.SameAs(s.Hotkey));
            if (result.StopAllHotkey != null && UsedBySound(result.StopAllHotkey))
            {
                result.StopAllHotkey = null;
                report.HotkeysDropped++;
            }
            foreach (var key in result.VoiceEffectHotkeys.Where(kv => UsedBySound(kv.Value)).Select(kv => kv.Key).ToList())
            {
                result.VoiceEffectHotkeys.Remove(key);
                report.HotkeysDropped++;
            }
        }

        ConfigStore.Save(result);
        if (replace) DeleteUnreferencedFiles(result);
        return (result, report);
    }

    private static bool IsTaken(AppConfig config, HotkeyDef hotkey) =>
        config.Sounds.Any(s => hotkey.SameAs(s.Hotkey)) || hotkey.SameAs(config.StopAllHotkey) ||
        config.VoiceEffectHotkeys.Values.Any(h => hotkey.SameAs(h));

    // ---------- Parties de la configuration ----------

    /// <summary>Volumes, voix et mixage, effets de voix (intensités), normalisation. Sans les périphériques.</summary>
    private static void CopyAudio(AppConfig from, AppConfig to)
    {
        from.NormalizeMixer(); // sauvegarde d'avant le mixeur : même conversion qu'au démarrage
        to.MicVolume = from.MicVolume;
        to.SoundsToMicVolume = from.SoundsToMicVolume;
        to.MonitorVolume = from.MonitorVolume;
        to.DiscordVoiceVolume = from.DiscordVoiceVolume;
        to.ClipoVoiceVolume = from.ClipoVoiceVolume;
        to.ClipoSoundsVolume = from.ClipoSoundsVolume;
        to.NoiseSuppression = from.NoiseSuppression;
        to.NoiseReductionLevel = from.NoiseReductionLevel;
        to.NoiseGate = from.NoiseGate;
        to.NoiseGateThresholdDb = from.NoiseGateThresholdDb;
        to.Ducking = from.Ducking;
        to.DuckingDb = from.DuckingDb;
        to.Limiter = from.Limiter;
        to.VoiceEffectAmounts = new Dictionary<string, float>(from.VoiceEffectAmounts ?? new());
        to.VoiceMonitorMode = from.VoiceMonitorMode;
        to.VoiceMonitorVolume = from.VoiceMonitorVolume;
        to.VoiceEffectCue = from.VoiceEffectCue;
        to.ScaleKey = from.ScaleKey;
        to.Scale = from.Scale;
        to.LoudnessTarget = from.LoudnessTarget;
    }

    /// <summary>Raccourcis globaux hors sons : « Tout arrêter » et effets de voix.</summary>
    private static void CopyShortcuts(AppConfig from, AppConfig to)
    {
        to.StopAllHotkey = from.StopAllHotkey == null ? null : Clone(from.StopAllHotkey);
        to.VoiceEffectHotkeys = (from.VoiceEffectHotkeys ?? new()).ToDictionary(kv => kv.Key, kv => Clone(kv.Value));
    }

    private static void CopyAppearance(AppConfig from, AppConfig to)
    {
        to.Theme = from.Theme;
        to.Accent = from.Accent;
        to.Layout = from.Layout;
        to.AutoStart = from.AutoStart;
        to.StartMinimized = from.StartMinimized;
        to.CloseToTray = from.CloseToTray;
        to.AutoUpdate = from.AutoUpdate;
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
