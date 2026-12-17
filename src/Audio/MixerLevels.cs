namespace Echobox.Audio;

/// <summary>
/// Volumes du mixeur (1 = 100 %), modifiables en direct depuis l'interface pendant que le fil audio les lit.
///
///   ta voix ─► entrée micro ─┬─► envoi Discord (voix) ─┐
///                            ├─► envoi Clipo (voix) ─► limiteur ─► piste Micro de Clipo
///                            └─► casque (voix, réglage « M'entendre dans le casque »)
///   sons ────────────────────┬─► envoi Discord (sons) ─┴─► mélange ─► limiteur ─► CABLE Input (Discord)
///                            ├─► envoi Clipo (sons) ─► limiteur ─► piste Soundboard de Clipo
///                            └─► casque (sons)
///
/// Chaque destination a donc son propre volume : monter ta voix pour Discord ne change plus
/// ce que Clipo enregistre, et inversement.
/// </summary>
public sealed class MixerLevels
{
    private volatile float _input = 1f;
    private volatile float _discordVoice = 1f;
    private volatile float _discordSounds = 0.8f;
    private volatile float _clipoVoice = 1f;
    private volatile float _clipoSounds = 0.8f;
    private volatile float _monitorSounds = 0.6f;

    /// <summary>Gain d'entrée de ton micro, commun à toutes les destinations.</summary>
    public float Input { get => _input; set => _input = Clamp(value); }
    public float DiscordVoice { get => _discordVoice; set => _discordVoice = Clamp(value); }
    public float DiscordSounds { get => _discordSounds; set => _discordSounds = Clamp(value); }
    public float ClipoVoice { get => _clipoVoice; set => _clipoVoice = Clamp(value); }
    public float ClipoSounds { get => _clipoSounds; set => _clipoSounds = Clamp(value); }
    public float MonitorSounds { get => _monitorSounds; set => _monitorSounds = Clamp(value); }

    private static float Clamp(float v) => float.IsFinite(v) ? Math.Clamp(v, 0f, 4f) : 1f;
}
