using System.Windows;
using System.Windows.Controls;
using Echobox.Audio;

namespace Echobox;

/// <summary>
/// Page « Mixeur » : gain d'entrée du micro, puis un volume par destination (Discord, Clipo, casque)
/// pour ta voix et pour les sons. Les curseurs de la barre du bas de la page Sons et le volume
/// « M'entendre dans le casque » de la page Effets de voix sont les mêmes réglages, tenus synchronisés.
/// </summary>
public partial class MainWindow
{
    private bool _mixerSyncing;

    // Affichage : retombée douce des vu-mètres, maintien des alertes quelques secondes.
    private double _mixIn, _mixDiscord, _mixClipoVoice, _mixClipoSounds;
    private float _discordReduction, _clipoReduction;
    private DateTime _rawClipUntil = DateTime.MinValue;

    private void InitMixer()
    {
        SyncMixerSliders();
        UpdateMixerLabels();
    }

    /// <summary>Recopie la configuration dans tous les curseurs de volume, sans déclencher leurs événements.</summary>
    private void SyncMixerSliders()
    {
        _mixerSyncing = true;
        try
        {
            MixInputSlider.Value = _config.MicVolume;
            MixDiscordVoiceSlider.Value = _config.DiscordVoiceVolume ?? 1f;
            MixDiscordSoundsSlider.Value = _config.SoundsToMicVolume;
            MixClipoVoiceSlider.Value = _config.ClipoVoiceVolume ?? 1f;
            MixClipoSoundsSlider.Value = _config.ClipoSoundsVolume ?? _config.SoundsToMicVolume;
            MixMonitorSoundsSlider.Value = _config.MonitorVolume;
            MixMonitorVoiceSlider.Value = _config.VoiceMonitorVolume;

            MicVolSlider.Value = _config.DiscordVoiceVolume ?? 1f;
            SndVolSlider.Value = _config.SoundsToMicVolume;
            MonVolSlider.Value = _config.MonitorVolume;
        }
        finally { _mixerSyncing = false; }
        UpdateMixerLabels();
    }

    private void Mixer_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _mixerSyncing) return;
        _config.MicVolume = (float)MixInputSlider.Value;
        _config.DiscordVoiceVolume = (float)MixDiscordVoiceSlider.Value;
        _config.SoundsToMicVolume = (float)MixDiscordSoundsSlider.Value;
        _config.ClipoVoiceVolume = (float)MixClipoVoiceSlider.Value;
        _config.ClipoSoundsVolume = (float)MixClipoSoundsSlider.Value;
        _config.MonitorVolume = (float)MixMonitorSoundsSlider.Value;
        if (sender == MixMonitorVoiceSlider)
        {
            _config.VoiceMonitorVolume = (float)MixMonitorVoiceSlider.Value;
            _engine.SetVoiceMonitorVolume(_config.VoiceMonitorVolume);
            // Même réglage que sur la page Effets de voix.
            VoiceMonitorVolSlider.Value = _config.VoiceMonitorVolume;
        }
        MixerLevelsChanged();
    }

    /// <summary>Applique les volumes au moteur, resynchronise les curseurs et enregistre.</summary>
    private void MixerLevelsChanged()
    {
        ApplyMixerLevels();
        SyncMixerSliders();
        ConfigStore.Save(_config);
    }

    private void ApplyMixerLevels()
    {
        var l = _engine.Levels;
        l.Input = _config.MicVolume;
        l.DiscordVoice = _config.DiscordVoiceVolume ?? 1f;
        l.DiscordSounds = _config.SoundsToMicVolume;
        l.ClipoVoice = _config.ClipoVoiceVolume ?? 1f;
        l.ClipoSounds = _config.ClipoSoundsVolume ?? _config.SoundsToMicVolume;
        l.MonitorSounds = _config.MonitorVolume;
    }

    private void UpdateMixerLabels()
    {
        MixInputLabel.Text = $"Gain · {MixInputSlider.Value:P0}";
        MixDiscordVoiceLabel.Text = $"Ma voix · {MixDiscordVoiceSlider.Value:P0}";
        MixDiscordSoundsLabel.Text = $"Sons · {MixDiscordSoundsSlider.Value:P0}";
        MixClipoVoiceLabel.Text = $"Ma voix · {MixClipoVoiceSlider.Value:P0}";
        MixClipoSoundsLabel.Text = $"Sons · {MixClipoSoundsSlider.Value:P0}";
        MixMonitorVoiceLabel.Text = $"Ma voix · {MixMonitorVoiceSlider.Value:P0}";
        MixMonitorSoundsLabel.Text = $"Sons · {MixMonitorSoundsSlider.Value:P0}";

        MicVolLabel.Text = $"Ma voix vers Discord · {MicVolSlider.Value:P0}";
        SndVolLabel.Text = $"Sons vers Discord · {SndVolSlider.Value:P0}";
        MonVolLabel.Text = $"Sons dans le casque · {MonVolSlider.Value:P0}";
    }

    /// <summary>Appelé toutes les 50 ms quand la page Mixeur est affichée.</summary>
    private void UpdateMixerMeters()
    {
        static double Fall(double shown, float now) => Math.Max(now, shown * 0.85);
        _mixIn = Fall(_mixIn, _engine.MicPeak);
        _mixDiscord = Fall(_mixDiscord, _engine.VirtualOutPeak);
        _mixClipoVoice = Fall(_mixClipoVoice, _engine.ClipoVoicePeak);
        _mixClipoSounds = Fall(_mixClipoSounds, _engine.ClipoSoundsPeak);
        MixInputMeter.Value = Math.Min(1, _mixIn);
        MixDiscordMeter.Value = Math.Min(1, _mixDiscord);
        MixClipoVoiceMeter.Value = Math.Min(1, _mixClipoVoice);
        MixClipoSoundsMeter.Value = Math.Min(1, _mixClipoSounds);

        // Le micro sature déjà en entrée (réglage Windows trop haut) : rien ne peut plus le réparer après.
        if (_engine.RawMicPeak >= 0.99f) _rawClipUntil = DateTime.Now.AddSeconds(6);
        MixInputWarning.Visibility = DateTime.Now < _rawClipUntil ? Visibility.Visible : Visibility.Collapsed;
        MixInputMeter.Foreground = (System.Windows.Media.Brush)FindResource(_mixIn >= 0.99 ? "Warning" : "Accent");

        // Atténuation des limiteurs, maintenue un instant pour être lisible.
        _discordReduction = Math.Min(_engine.LimiterReductionDb, _discordReduction * 0.95f);
        _clipoReduction = Math.Min(_engine.ClipoLimiterReductionDb, _clipoReduction * 0.95f);
        MixDiscordLimiter.Text = !_config.Limiter
            ? "Limiteur désactivé (Paramètres → Voix et mixage)."
            : LimiterText(_discordReduction);
        MixClipoLimiter.Text = _clipo == null ? "Envoi vers Clipo indisponible." : LimiterText(_clipoReduction);
    }

    private static string LimiterText(float reductionDb) => reductionDb <= -0.5f
        ? $"Limiteur : agit ({reductionDb:0} dB), le son ne sature pas.".Replace("-", "−")
        : "Limiteur : prêt, n'agit pas.";
}
