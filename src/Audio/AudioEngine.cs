using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Echobox.Audio;

public sealed record DeviceInfo(string? Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// Deux chemins audio indépendants, réglés par le mixeur (voir <see cref="MixerLevels"/>) :
///
///   Chemin « micro virtuel » (ce que Discord entend) :
///     vrai micro ─► passe-haut ─► réduction de bruit ─► porte ─► effet de voix ─┬─► (copie vers le casque, facultative)
///                                                                               ▼
///                                                                        entrée micro ─┬─► envoi Clipo ─► limiteur ─► piste Micro (voix seule)
///                                                                                      ▼
///                                                                              envoi Discord ─┐
///                                                                                             ├─► mélangeur ─► limiteur ─► « CABLE Input »
///     sons d'Echobox ─┬─► envoi Discord ─► (baissés quand tu parles) ─────────────────────────┘
///                     └─► envoi Clipo ─► limiteur ─► piste Soundboard (sons seuls)
///
///   Chemin « retour casque » (ce que tu entends) :
///     sons d'Echobox ─► mélangeur ─► volume ─┬─► ton casque
///     ta voix (copie, avec son effet) ─► volume ─┘
///
/// Par défaut, ta voix n'est renvoyée dans ton casque que quand un effet est actif, pour que tu
/// entendes ce que tes amis entendent (réglable : jamais, avec un effet, toujours).
/// </summary>
public sealed class AudioEngine : IDisposable
{
    // Au-delà de ce retard, on vide le tampon micro pour rester réactif
    // (les horloges du micro et du câble virtuel dérivent légèrement).
    private static readonly TimeSpan MaxMicLatency = TimeSpan.FromMilliseconds(120);
    private const int OutputLatencyMs = 40;

    private WasapiCapture? _capture;
    private BufferedWaveProvider? _micBuffer;
    private WasapiOut? _virtualOut;
    private WasapiOut? _monitorOut;

    private MixingSampleProvider? _soundsToMic;
    private MixingSampleProvider? _soundsToMonitor;
    private ClipoTapSampleProvider? _clipoVoiceTap;
    private ClipoTapSampleProvider? _clipoSoundsTap;
    private VoiceProcessor? _voice;
    private VoiceEffectsProcessor? _effects;
    private VolumeSampleProvider? _voiceMonitorVolume;
    private MixingSampleProvider? _monitorMix;
    private readonly VoiceMonitorBuffer _voiceMonitor = new(RNNoise.SampleRate);
    private float _voiceMonitorLevel = 0.8f;
    private LimiterSampleProvider? _limiter;
    private int _virtualRate;
    private int _monitorRate;

    private readonly object _lock = new();
    private readonly Dictionary<string, List<CachedSoundSampleProvider>> _playing = new();

    public List<string> Warnings { get; } = new();

    /// <summary>Traitement de la voix et du mélange (réduction de bruit, porte, atténuation, limiteur), réglable en direct.</summary>
    public MixSettings Settings { get; } = new();

    /// <summary>Volumes du mixeur : entrée micro, envois Discord, Clipo et casque.</summary>
    public MixerLevels Levels { get; } = new();

    /// <summary>La réduction de bruit RNNoise est disponible (rnnoise.dll présente).</summary>
    public static bool NoiseSuppressionAvailable => RNNoise.Available;

    /// <summary>Vrai pendant que tu parles (sert à baisser les sons, affiché dans l'interface).</summary>
    public bool Speaking => _voice?.Speaking == true;

    /// <summary>Un effet de voix est en train de modifier ta voix.</summary>
    public bool VoiceEffectActive => _effects?.Active == true;

    /// <summary>Atténuation actuelle du limiteur en dB (0 = n'agit pas).</summary>
    public float LimiterReductionDb => _limiter?.GainReductionDb ?? 0;

    /// <summary>Copie « sons seuls » pour Clipo (facultatif, vit plus longtemps que le moteur).</summary>
    public ClipoStream? Clipo { get; set; }

    /// <summary>Copie « voix seule », après réduction de bruit, pour la piste Micro de Clipo (facultatif).</summary>
    public ClipoStream? ClipoVoice { get; set; }

    private volatile float _micPeak;
    private volatile float _rawMicPeak;
    private volatile float _outPeak;
    /// <summary>Niveau crête de ta voix après le gain d'entrée (0..1), mis à jour toutes les 50 ms.</summary>
    public float MicPeak => _micPeak;
    /// <summary>Niveau crête de ton micro tel que Windows le donne, avant tout traitement (1 = saturation).</summary>
    public float RawMicPeak => _rawMicPeak;
    /// <summary>Niveau crête envoyé dans le micro virtuel (voix + sons).</summary>
    public float VirtualOutPeak => _outPeak;
    /// <summary>Niveau crête de l'envoi Clipo « voix » (après son limiteur).</summary>
    public float ClipoVoicePeak => _clipoVoiceTap?.Peak ?? 0;
    /// <summary>Niveau crête de l'envoi Clipo « sons » (après son limiteur).</summary>
    public float ClipoSoundsPeak => _clipoSoundsTap?.Peak ?? 0;
    /// <summary>Atténuation actuelle des limiteurs des envois Clipo (voix, sons), en dB.</summary>
    public float ClipoLimiterReductionDb => Math.Min(_clipoVoiceTap?.GainReductionDb ?? 0, _clipoSoundsTap?.GainReductionDb ?? 0);

    private static ISampleProvider Meter(ISampleProvider src, Action<float> report)
    {
        var m = new MeteringSampleProvider(src, src.WaveFormat.SampleRate / 20);
        m.StreamVolume += (_, e) => report(e.MaxSampleValues.Length == 0 ? 0 : e.MaxSampleValues.Max());
        return m;
    }
    public bool VirtualMicActive => _virtualOut != null;
    public bool MonitorActive => _monitorOut != null;
    public bool CaptureActive => _capture != null;

    private volatile bool _faulted;
    /// <summary>Vrai si un flux s'est arrêté tout seul (périphérique débranché, mis en veille…).</summary>
    public bool Faulted => _faulted;

    // ---------- Périphériques ----------

    public static List<DeviceInfo> ListDevices(DataFlow flow)
    {
        using var en = new MMDeviceEnumerator();
        return en.EnumerateAudioEndPoints(flow, DeviceState.Active)
                 .Select(d => new DeviceInfo(d.ID, d.FriendlyName))
                 .OrderBy(d => d.Name)
                 .ToList();
    }

    public static string? DefaultDeviceId(DataFlow flow, Role role)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            return en.GetDefaultAudioEndpoint(flow, role).ID;
        }
        catch { return null; }
    }

    public static bool IsVirtualCableInput(string name) =>
        name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("VB-Audio Virtual Cable", StringComparison.OrdinalIgnoreCase) && !name.Contains("Output", StringComparison.OrdinalIgnoreCase);

    public static bool IsVirtualCableOutput(string name) =>
        name.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase);

    // ---------- Démarrage / arrêt ----------

    /// <summary>Démarre les deux chemins. Les volumes sont lus en direct dans <see cref="Levels"/>.</summary>
    public void Start(string? inputId, string? virtualMicId, string? monitorId)
    {
        Stop();
        Warnings.Clear();
        _faulted = false;
        using var en = new MMDeviceEnumerator();

        // Chemin micro virtuel
        if (virtualMicId != null)
        {
            try
            {
                var dev = en.GetDevice(virtualMicId);
                _virtualRate = dev.AudioClient.MixFormat.SampleRate;
                var fmt = WaveFormat.CreateIeeeFloatWaveFormat(_virtualRate, 2);

                _soundsToMic = new MixingSampleProvider(fmt) { ReadFully = true };

                var master = new MixingSampleProvider(fmt) { ReadFully = true };
                bool voiceStarted = false;
                // Envoi Clipo « sons » : les sons joués vers Discord, AVANT l'ajout de la voix, à leur propre volume.
                // Les aperçus (monitorOnly) ne passent pas par ici, donc pas dans la piste Clipo.
                // L'envoi Discord a son propre volume, puis les sons baissent pendant que tu parles (si l'option est active) ;
                // Clipo les reçoit sans cette baisse.
                ISampleProvider sounds = _soundsToMic;
                if (Clipo != null) sounds = _clipoSoundsTap = new ClipoTapSampleProvider(sounds, Clipo, () => Levels.ClipoSounds);
                sounds = new LiveGainSampleProvider(sounds, () => Levels.DiscordSounds);
                master.AddMixerInput(new DuckingSampleProvider(sounds, Settings, () => _voice?.Speaking == true));

                if (inputId != null)
                {
                    try
                    {
                        var mic = StartCapture(en.GetDevice(inputId));
                        // Voix : mono 48 kHz → passe-haut, réduction de bruit, porte → format du câble.
                        ISampleProvider mono = Meter(new ToMonoSampleProvider(mic), v => _rawMicPeak = v);
                        if (mono.WaveFormat.SampleRate != RNNoise.SampleRate)
                            mono = new WdlResamplingSampleProvider(mono, RNNoise.SampleRate);
                        _voice = new VoiceProcessor(mono, Settings);
                        _effects = new VoiceEffectsProcessor(_voice, Settings);
                        // Copie vers le casque avant le volume « Ma voix » : le casque a son propre réglage.
                        var fx = _effects;
                        var tapped = new VoiceMonitorTap(fx, _voiceMonitor, () => Settings.VoiceMonitorMode switch
                        {
                            VoiceMonitorMode.Always => true,
                            VoiceMonitorMode.WithEffect => Settings.VoiceEffect != VoiceEffectKind.None || fx.Active,
                            _ => false
                        });
                        // Entrée micro (commune), puis un envoi par destination.
                        ISampleProvider voice = Meter(new LiveGainSampleProvider(tapped, () => Levels.Input), v => _micPeak = v);
                        // Envoi Clipo « voix seule » : ta voix nettoyée, à son propre volume, AVANT l'ajout des sons.
                        if (ClipoVoice != null) voice = _clipoVoiceTap = new ClipoTapSampleProvider(voice, ClipoVoice, () => Levels.ClipoVoice);
                        voice = new LiveGainSampleProvider(voice, () => Levels.DiscordVoice);
                        ClipoVoice?.SetFormat(RNNoise.SampleRate, 1);
                        voiceStarted = true;
                        master.AddMixerInput(FormatAdapters.ToStereo(voice, _virtualRate));
                    }
                    catch (Exception ex)
                    {
                        Warnings.Add("Micro réel indisponible : " + Explain(ex, "ton micro"));
                    }
                }

                if (!voiceStarted) ClipoVoice?.SetFormat(0, 1);
                _limiter = new LimiterSampleProvider(master, Settings);
                _virtualOut = OpenOutput(dev, Meter(_limiter, v => _outPeak = v));
                Clipo?.SetFormat(_virtualRate, 2);
                var vo = _virtualOut;
                vo.PlaybackStopped += (_, e) => { if (e.Exception != null && ReferenceEquals(vo, _virtualOut)) _faulted = true; };
            }
            catch (Exception ex)
            {
                Warnings.Add("Micro virtuel indisponible : " + Explain(ex, "CABLE Input"));
                DisposeVirtualPath();
                Clipo?.SetFormat(0, 2);
                ClipoVoice?.SetFormat(0, 1);
            }
        }
        else
        {
            Warnings.Add("Aucun micro virtuel choisi : Discord n'entendra pas les sons. Installe VB-Cable (voir le guide).");
            Clipo?.SetFormat(0, 2);
            ClipoVoice?.SetFormat(0, 1);
        }

        // Chemin retour casque
        if (monitorId != null)
        {
            try
            {
                var dev = en.GetDevice(monitorId);
                _monitorRate = dev.AudioClient.MixFormat.SampleRate;
                var fmt = WaveFormat.CreateIeeeFloatWaveFormat(_monitorRate, 2);
                _soundsToMonitor = new MixingSampleProvider(fmt) { ReadFully = true };
                var monitorSounds = new LiveGainSampleProvider(_soundsToMonitor, () => Levels.MonitorSounds);
                _voiceMonitor.Clear();
                _voiceMonitorVolume = new VolumeSampleProvider(FormatAdapters.ToStereo(_voiceMonitor, _monitorRate))
                {
                    Volume = _voiceMonitorLevel
                };
                _monitorMix = new MixingSampleProvider(fmt) { ReadFully = true };
                _monitorMix.AddMixerInput(monitorSounds);
                _monitorMix.AddMixerInput(_voiceMonitorVolume);
                _monitorOut = OpenOutput(dev, _monitorMix);
                var mo = _monitorOut;
                mo.PlaybackStopped += (_, e) => { if (e.Exception != null && ReferenceEquals(mo, _monitorOut)) _faulted = true; };
            }
            catch (Exception ex)
            {
                Warnings.Add("Casque indisponible : " + Explain(ex, "ton casque"));
                _monitorOut?.Dispose();
                _monitorOut = null;
                _soundsToMonitor = null;
                _voiceMonitorVolume = null;
                _monitorMix = null;
            }
        }
    }

    private const int AUDCLNT_E_DEVICE_IN_USE = unchecked((int)0x8889000A);
    private const int AUDCLNT_E_UNSUPPORTED_FORMAT = unchecked((int)0x88890008);

    /// <summary>
    /// Ouvre une sortie en mode partagé. Certains pilotes refusent le mode « événement » :
    /// on réessaie alors en mode « interrogation », puis une dernière fois après une courte pause
    /// (le temps qu'une ancienne connexion au périphérique soit libérée).
    /// </summary>
    private static WasapiOut OpenOutput(MMDevice device, ISampleProvider source)
    {
        Exception? last = null;
        foreach (var (eventSync, delayMs) in new[] { (true, 0), (false, 0), (false, 300) })
        {
            if (delayMs > 0) Thread.Sleep(delayMs);
            var output = new WasapiOut(device, AudioClientShareMode.Shared, eventSync, OutputLatencyMs);
            try
            {
                output.Init(source);
                output.Play();
                return output;
            }
            catch (Exception ex)
            {
                output.Dispose();
                last = ex;
            }
        }
        throw last!;
    }

    /// <summary>Traduit les erreurs audio Windows les plus courantes.</summary>
    private static string Explain(Exception ex, string what) => ex.HResult switch
    {
        AUDCLNT_E_DEVICE_IN_USE =>
            $"{what} est pris en mode exclusif par une autre application (0x8889000A). " +
            "Dans Panneau de configuration Son, Propriétés du périphérique, onglet Avancé : décoche « Autoriser les applications à prendre le contrôle exclusif », puis relance Echobox.",
        AUDCLNT_E_UNSUPPORTED_FORMAT => $"format audio de {what} non pris en charge (0x88890008).",
        _ => $"{ex.Message} (0x{ex.HResult:X8})"
    };

    private ISampleProvider StartCapture(MMDevice device)
    {
        _capture = new WasapiCapture(device, true, 20);
        var wf = _capture.WaveFormat;
        // Le format partagé WASAPI est presque toujours du float 32 bits « extensible » ;
        // on le ramène à un format simple que NAudio sait convertir.
        bool isFloat = wf.Encoding == WaveFormatEncoding.IeeeFloat ||
                       (wf.Encoding == WaveFormatEncoding.Extensible && wf.BitsPerSample == 32);
        var plain = isFloat
            ? WaveFormat.CreateIeeeFloatWaveFormat(wf.SampleRate, wf.Channels)
            : new WaveFormat(wf.SampleRate, wf.BitsPerSample, wf.Channels);

        var buffer = new BufferedWaveProvider(plain)
        {
            DiscardOnBufferOverflow = true,
            BufferDuration = TimeSpan.FromMilliseconds(500),
            ReadFully = true // silence quand le tampon est vide : le mélangeur ne s'arrête jamais
        };
        _micBuffer = buffer;
        _capture.DataAvailable += (_, e) =>
        {
            if (buffer.BufferedDuration > MaxMicLatency) buffer.ClearBuffer();
            buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
        };
        var cap = _capture;
        cap.RecordingStopped += (_, e) => { if (e.Exception != null && ReferenceEquals(cap, _capture)) _faulted = true; };
        _capture.StartRecording();
        return buffer.ToSampleProvider();
    }

    public void Stop()
    {
        StopAll();
        // Plus de voix : Clipo est déconnecté et reprend ton vrai micro jusqu'au redémarrage du moteur.
        ClipoVoice?.SetFormat(0, 1);
        _micPeak = 0;
        _rawMicPeak = 0;
        _outPeak = 0;
        _capture?.StopRecording();
        _capture?.Dispose();
        _capture = null;
        _micBuffer = null;
        DisposeVirtualPath();
        _monitorOut?.Stop();
        _monitorOut?.Dispose();
        _monitorOut = null;
        _soundsToMonitor = null;
        _voiceMonitorVolume = null;
        _monitorMix = null;
    }

    private void DisposeVirtualPath()
    {
        _virtualOut?.Stop();
        _virtualOut?.Dispose();
        _virtualOut = null;
        _voice?.Dispose();
        _voice = null;
        _effects = null;
        _limiter = null;
        _soundsToMic = null;
        _clipoVoiceTap = null;
        _clipoSoundsTap = null;
    }

    // ---------- Lecture ----------

    /// <summary>
    /// Joue un son sur les deux chemins. Relancer un son déjà en cours le redémarre
    /// (hypothèse : on évite l'empilement en cas d'appuis répétés).
    /// </summary>
    public void Play(string soundId, CachedSound sound) => Play(soundId, sound, PlaybackOptions.Default);

    /// <param name="monitorOnly">true = aperçu : seulement dans le casque, pas vers Discord.</param>
    public void Play(string soundId, CachedSound sound, PlaybackOptions options, bool monitorOnly = false)
    {
        lock (_lock)
        {
            StopSoundLocked(soundId);
            var instances = new List<CachedSoundSampleProvider>();
            if (_soundsToMic != null && !monitorOnly)
            {
                var p = new CachedSoundSampleProvider(sound, options);
                instances.Add(p);
                _soundsToMic.AddMixerInput(FormatAdapters.ToStereo(p, _virtualRate));
            }
            if (_soundsToMonitor != null)
            {
                var p = new CachedSoundSampleProvider(sound, options);
                instances.Add(p);
                _soundsToMonitor.AddMixerInput(FormatAdapters.ToStereo(p, _monitorRate));
            }
            _playing[soundId] = instances;
        }
    }

    /// <summary>Identifiants des sons en cours de lecture (pour les mettre en évidence).</summary>
    public HashSet<string> PlayingIds()
    {
        lock (_lock)
        {
            foreach (var id in _playing.Where(kv => kv.Value.All(p => p.Finished)).Select(kv => kv.Key).ToList())
                _playing.Remove(id);
            return _playing.Keys.ToHashSet();
        }
    }

    public void StopSound(string soundId)
    {
        lock (_lock) StopSoundLocked(soundId);
    }

    private void StopSoundLocked(string soundId)
    {
        if (_playing.Remove(soundId, out var list))
            foreach (var p in list) p.Stop();
    }

    public void StopAll()
    {
        lock (_lock)
        {
            foreach (var list in _playing.Values)
                foreach (var p in list) p.Stop();
            _playing.Clear();
        }
    }

    // ---------- Volumes (modifiables en direct) ----------

    /// <summary>Volume de ta voix dans ton casque (quand elle y est renvoyée).</summary>
    public void SetVoiceMonitorVolume(float v)
    {
        _voiceMonitorLevel = v;
        if (_voiceMonitorVolume != null) _voiceMonitorVolume.Volume = v;
    }

    /// <summary>Bip court dans le casque seulement (confirmation d'un raccourci d'effet).</summary>
    public void PlayCue(bool on)
    {
        var mix = _monitorMix;
        if (mix == null) return;
        mix.AddMixerInput(FormatAdapters.ToStereo(new CueSampleProvider(RNNoise.SampleRate, on), _monitorRate));
    }

    public void Dispose() => Stop();
}
