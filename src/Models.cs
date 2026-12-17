using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace Echobox;

/// <summary>Une combinaison de touches (ex. Ctrl+Alt+1).</summary>
public sealed class HotkeyDef
{
    public ModifierKeys Modifiers { get; set; }
    public Key Key { get; set; }

    public bool SameAs(HotkeyDef? other) => other != null && other.Modifiers == Modifiers && other.Key == Key;

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Maj");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(KeyName(Key));
        return string.Join("+", parts);
    }

    private static string KeyName(Key k) => k switch
    {
        >= Key.D0 and <= Key.D9 => ((int)(k - Key.D0)).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "Pavé " + (int)(k - Key.NumPad0),
        Key.Add => "Pavé +",
        Key.Subtract => "Pavé -",
        Key.Multiply => "Pavé *",
        Key.Divide => "Pavé /",
        _ => k.ToString()
    };
}

public sealed class SoundItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>Nom du fichier audio dans le dossier "sounds".</summary>
    public string FileName { get; set; } = "";
    /// <summary>Nom du fichier image dans le dossier "icons" (facultatif).</summary>
    public string? IconFileName { get; set; }
    public HotkeyDef? Hotkey { get; set; }

    /// <summary>Volume propre au son (1 = 100 %).</summary>
    public float Volume { get; set; } = 1.0f;
    /// <summary>Début de lecture, en millisecondes depuis le début du fichier.</summary>
    public int TrimStartMs { get; set; }
    /// <summary>Fin de lecture en millisecondes ; null = jusqu'à la fin du fichier.</summary>
    public int? TrimEndMs { get; set; }

    [JsonIgnore]
    public bool IsEdited => Math.Abs(Volume - 1f) > 0.001f || TrimStartMs > 0 || TrimEndMs != null;

    /// <summary>Volume perçu de la partie gardée, à 100 % (LUFS). null = pas encore mesuré.</summary>
    public double? MeasuredLufs { get; set; }
    /// <summary>Pic de la partie gardée, à 100 % (dBFS).</summary>
    public double? MeasuredPeakDb { get; set; }
    /// <summary>Rognage pour lequel la mesure a été faite (« début:fin »).</summary>
    public string? MeasuredFor { get; set; }

    [JsonIgnore]
    public string TrimKey => $"{TrimStartMs}:{TrimEndMs?.ToString() ?? "end"}";
    [JsonIgnore]
    public bool MeasurementValid => MeasuredLufs != null && MeasuredFor == TrimKey;

    /// <summary>Volume perçu tel qu'il est joué (mesure + volume du son).</summary>
    [JsonIgnore]
    public double? EffectiveLufs => MeasurementValid && !double.IsInfinity(MeasuredLufs!.Value)
        ? MeasuredLufs + 20 * Math.Log10(Math.Max(Volume, 1e-6)) : null;
}

public sealed class AppConfig
{
    public string? InputDeviceId { get; set; }
    public string? VirtualMicDeviceId { get; set; }
    public string? MonitorDeviceId { get; set; }
    public bool DevicesInitialized { get; set; }

    // Mixeur (v0.14). MicVolume est le gain d'entrée du micro, commun à toutes les destinations ;
    // avant la v0.14 c'était le volume de la voix vers Discord ET vers Clipo (voir NormalizeMixer).
    public float MicVolume { get; set; } = 1.0f;
    /// <summary>Envoi Discord des sons (nom historique gardé pour les anciennes configurations).</summary>
    public float SoundsToMicVolume { get; set; } = 0.8f;
    /// <summary>Sons dans le casque.</summary>
    public float MonitorVolume { get; set; } = 0.6f;
    /// <summary>Envoi Discord de ta voix. null = configuration d'avant le mixeur, à convertir.</summary>
    public float? DiscordVoiceVolume { get; set; }
    /// <summary>Envoi Clipo de ta voix (piste Micro).</summary>
    public float? ClipoVoiceVolume { get; set; }
    /// <summary>Envoi Clipo des sons (piste Soundboard).</summary>
    public float? ClipoSoundsVolume { get; set; }

    /// <summary>
    /// Convertit une configuration d'avant le mixeur sans rien changer à ce que Discord entend :
    /// l'ancien volume « Ma voix » devient l'envoi Discord, l'entrée micro repart à 100 %,
    /// et Clipo reçoit ta voix à 100 % (au lieu du volume monté pour Discord) et les sons comme avant.
    /// </summary>
    public void NormalizeMixer()
    {
        if (DiscordVoiceVolume == null)
        {
            DiscordVoiceVolume = MicVolume;
            MicVolume = 1.0f;
        }
        ClipoVoiceVolume ??= 1.0f;
        ClipoSoundsVolume ??= SoundsToMicVolume;
    }

    public HotkeyDef? StopAllHotkey { get; set; }

    // Apparence
    public string Theme { get; set; } = "dark";
    public string Accent { get; set; } = "theme";
    /// <summary>large, compact ou list.</summary>
    public string Layout { get; set; } = "large";

    // Démarrage et arrière-plan
    public bool AutoStart { get; set; } = true;
    public bool StartMinimized { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool TrayHintShown { get; set; }

    // Voix et mixage (micro virtuel)
    public bool NoiseSuppression { get; set; } = true;
    /// <summary>0 = légère (RNNoise seul), 1 = normale, 2 = forte. Voir Audio.NoiseReductionLevel.</summary>
    public int NoiseReductionLevel { get; set; } = 1;
    public bool NoiseGate { get; set; }
    public float NoiseGateThresholdDb { get; set; } = -50;
    public bool Ducking { get; set; }
    public float DuckingDb { get; set; } = -10;
    public bool Limiter { get; set; } = true;

    // Effets de voix. L'effet actif n'est pas gardé : Echobox démarre toujours avec ta voix normale.
    /// <summary>Raccourci de chaque effet, par identifiant (« robot », « deep »…, « none » = voix normale).</summary>
    public Dictionary<string, HotkeyDef> VoiceEffectHotkeys { get; set; } = new();
    /// <summary>Intensité réglée pour chaque effet (0..1), par identifiant.</summary>
    public Dictionary<string, float> VoiceEffectAmounts { get; set; } = new();
    /// <summary>0 = jamais, 1 = seulement avec un effet, 2 = toujours. Voir Audio.VoiceMonitorMode.</summary>
    public int VoiceMonitorMode { get; set; } = 1;
    public float VoiceMonitorVolume { get; set; } = 0.8f;
    /// <summary>Bip dans le casque quand un raccourci active ou coupe un effet.</summary>
    public bool VoiceEffectCue { get; set; } = true;
    /// <summary>Tonique de l'autotune et du vocodeur (0 = do … 11 = si).</summary>
    public int ScaleKey { get; set; }
    /// <summary>0 = chromatique, 1 = majeure, 2 = mineure, 3 = pentatonique. Voir Audio.MusicalScale.</summary>
    public int Scale { get; set; } = 1;

    /// <summary>Volume perçu visé par « Normaliser » (LUFS).</summary>
    public int LoudnessTarget { get; set; } = -18;

    // Mises à jour
    public bool AutoUpdate { get; set; } = true;
    public List<SoundItem> Sounds { get; set; } = new();
}

/// <summary>Lecture / écriture de la configuration dans %APPDATA%\Echobox.</summary>
public static class ConfigStore
{
    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Echobox");
    public static string SoundsDir => Path.Combine(DataDir, "sounds");
    public static string IconsDir => Path.Combine(DataDir, "icons");
    internal static string ConfigPath => Path.Combine(DataDir, "config.json");

    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        // Un son silencieux mesure −∞ LUFS : à écrire tel quel plutôt que de faire échouer l'enregistrement.
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    /// <summary>Ancien dossier de données (avant le renommage en Echobox).</summary>
    private static string LegacyDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SoundboardW11");

    /// <summary>Reprend une seule fois les sons et réglages de l'ancienne version « Soundboard ».</summary>
    private static void MigrateLegacyData()
    {
        try
        {
            if (!Directory.Exists(LegacyDataDir) || File.Exists(ConfigPath)) return;
            if (!Directory.Exists(DataDir))
            {
                try { Directory.Move(LegacyDataDir, DataDir); return; }
                catch (IOException) { } // déplacement impossible (fichier ouvert…) : on copie
            }
            CopyTree(LegacyDataDir, DataDir);
        }
        catch
        {
            // En cas d'échec, l'ancien dossier reste intact : rien n'est perdu.
        }
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from))
        {
            var dest = Path.Combine(to, Path.GetFileName(f));
            if (!File.Exists(dest)) File.Copy(f, dest);
        }
        foreach (var d in Directory.GetDirectories(from))
            CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
    }

    public static AppConfig Load()
    {
        MigrateLegacyData();
        Directory.CreateDirectory(SoundsDir);
        Directory.CreateDirectory(IconsDir);
        try
        {
            if (File.Exists(ConfigPath))
            {
                var config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath), Options) ?? new AppConfig();
                config.NormalizeMixer();
                return config;
            }
        }
        catch
        {
            // Fichier corrompu : on garde une copie et on repart de zéro.
            try { File.Copy(ConfigPath, ConfigPath + ".bak", true); } catch { }
        }
        var fresh = new AppConfig();
        fresh.NormalizeMixer();
        return fresh;
    }

    /// <summary>Vrai après un import : l'instance en cours redémarre et ne doit plus rien écrire.</summary>
    public static volatile bool Frozen;

    public static void Save(AppConfig config)
    {
        if (Frozen) return;
        Directory.CreateDirectory(DataDir);
        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(config, Options));
        File.Move(tmp, ConfigPath, true);
    }
}
