using System.Runtime.InteropServices;
using NAudio.Wave;

namespace Echobox.Audio;

/// <summary>
/// Réglages du traitement, modifiables en direct depuis l'interface pendant que le fil audio les lit.
/// </summary>
public sealed class MixSettings
{
    private volatile bool _noiseSuppression = true;
    private volatile int _noiseReductionLevel = (int)NoiseReductionLevel.Normal;
    private volatile bool _noiseGate;
    private volatile float _gateThresholdDb = -50;
    private volatile bool _ducking;
    private volatile float _duckingDb = -10;
    private volatile bool _limiter = true;

    /// <summary>Réduction de bruit de la voix (RNNoise).</summary>
    public bool NoiseSuppression { get => _noiseSuppression; set => _noiseSuppression = value; }
    /// <summary>Intensité de la réduction de bruit (voix seulement).</summary>
    public NoiseReductionLevel NoiseReductionLevel
    {
        get => (NoiseReductionLevel)_noiseReductionLevel;
        set => _noiseReductionLevel = (int)value;
    }
    /// <summary>Coupe le micro sous un seuil (quand tu ne parles pas).</summary>
    public bool NoiseGate { get => _noiseGate; set => _noiseGate = value; }
    public float GateThresholdDb { get => _gateThresholdDb; set => _gateThresholdDb = value; }
    /// <summary>Baisse les sons envoyés à Discord quand tu parles.</summary>
    public bool Ducking { get => _ducking; set => _ducking = value; }
    public float DuckingDb { get => _duckingDb; set => _duckingDb = value; }
    /// <summary>Limiteur sur le micro virtuel : rien ne dépasse −1 dBFS.</summary>
    public bool Limiter { get => _limiter; set => _limiter = value; }

    private volatile int _voiceEffect;
    private volatile int _voiceMonitorMode = (int)Audio.VoiceMonitorMode.WithEffect;
    private readonly float[] _effectAmounts = VoiceEffectInfo.All
        .OrderBy(e => (int)e.Kind).Select(e => e.DefaultAmount).ToArray();

    /// <summary>Effet de voix actif (un seul à la fois).</summary>
    public VoiceEffectKind VoiceEffect { get => (VoiceEffectKind)_voiceEffect; set => _voiceEffect = (int)value; }

    /// <summary>Intensité (0..1) d'un effet, lue par le fil audio à chaque bloc.</summary>
    public float EffectAmount(VoiceEffectKind kind) => Volatile.Read(ref _effectAmounts[(int)kind]);
    public void SetEffectAmount(VoiceEffectKind kind, float amount) =>
        Volatile.Write(ref _effectAmounts[(int)kind], Math.Clamp(amount, 0f, 1f));

    private volatile int _scaleKey;
    private volatile int _scale = (int)Audio.MusicalScale.Major;

    /// <summary>Tonique de la gamme de l'autotune et du vocodeur (0 = do, 1 = do#… 11 = si).</summary>
    public int ScaleKey { get => _scaleKey; set => _scaleKey = ((value % 12) + 12) % 12; }
    public MusicalScale Scale { get => (MusicalScale)_scale; set => _scale = (int)value; }

    /// <summary>Quand renvoyer ta voix dans ton casque.</summary>
    public VoiceMonitorMode VoiceMonitorMode
    {
        get => (VoiceMonitorMode)_voiceMonitorMode;
        set => _voiceMonitorMode = (int)value;
    }
}

/// <summary>Intensité de la réduction de bruit de la voix.</summary>
public enum NoiseReductionLevel
{
    /// <summary>RNNoise seul (comportement des versions 0.7.x).</summary>
    Light = 0,
    /// <summary>RNNoise + atténuation de 30 dB entre les phrases : plus de souffle quand tu te tais.</summary>
    Normal = 1,
    /// <summary>Deux passes de RNNoise + silence complet entre les phrases.</summary>
    Strong = 2,
}

/// <summary>Accès à RNNoise (rnnoise.dll, compilée avec l'appli). Absente : la réduction de bruit est désactivée.</summary>
public static class RNNoise
{
    public const int FrameSize = 480; // 10 ms à 48 kHz
    public const int SampleRate = 48000;
    private const string Lib = "rnnoise";

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr rnnoise_create(IntPtr model);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void rnnoise_destroy(IntPtr st);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern float rnnoise_process_frame(IntPtr st, [Out] float[] output, [In] float[] input);

    private static readonly Lazy<bool> _available = new(() =>
    {
        try
        {
            var st = rnnoise_create(IntPtr.Zero);
            if (st == IntPtr.Zero) return false;
            rnnoise_destroy(st);
            return true;
        }
        catch { return false; } // DllNotFoundException, EntryPointNotFoundException, BadImageFormatException
    });

    public static bool Available => _available.Value;
}

/// <summary>Ramène n'importe quelle source à un seul canal (moyenne des canaux).</summary>
public sealed class ToMonoSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly int _channels;
    private float[] _buffer = Array.Empty<float>();

    public ToMonoSampleProvider(ISampleProvider source)
    {
        _source = source;
        _channels = source.WaveFormat.Channels;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(float[] buffer, int offset, int count)
    {
        if (_channels == 1) return _source.Read(buffer, offset, count);
        var needed = count * _channels;
        if (_buffer.Length < needed) _buffer = new float[needed];
        var frames = _source.Read(_buffer, 0, needed) / _channels;
        for (int f = 0; f < frames; f++)
        {
            float sum = 0;
            for (int c = 0; c < _channels; c++) sum += _buffer[f * _channels + c];
            buffer[offset + f] = sum / _channels;
        }
        return frames;
    }
}

/// <summary>
/// Chaîne de traitement de la voix, en mono 48 kHz, avant le mélange avec les sons :
/// passe-haut 80 Hz (souffle, ronflements) → réduction de bruit RNNoise (une ou deux passes)
/// → expandeur guidé par la détection de parole → porte de bruit facultative.
///
/// Les sons d'Echobox ne passent JAMAIS ici : ils sont ajoutés après, dans le mélangeur
/// (voir AudioEngine.Start). Un son faible n'est donc jamais coupé ni atténué par ce traitement.
///
/// RNNoise laisse un léger souffle résiduel quand tu te tais ; c'est ce « bruit blanc » qu'on
/// entendait dans les clips. L'expandeur l'abaisse (ou le coupe) entre les phrases, en se fiant
/// à la probabilité de parole calculée par RNNoise plutôt qu'à un seuil de niveau : une voix douce
/// passe, un souffle fort ne passe pas.
///
/// Latence : 30 ms avec la réduction (trame d'entrée + RNNoise + 2e passe ou son équivalent),
/// identique pour les trois intensités pour que changer de réglage ne crée pas de saut ; 10 ms sans.
/// </summary>
public sealed class VoiceProcessor : ISampleProvider, IDisposable
{
    private const int Rate = RNNoise.SampleRate;
    private const int N = RNNoise.FrameSize;

    private readonly ISampleProvider _source;
    private readonly MixSettings _settings;
    private readonly Biquad _highPass = Biquad.HighPass(Rate, 80, 0.707);
    private readonly float[] _in = new float[N];
    private readonly float[] _mid = new float[N];   // sortie de la 1re passe
    private readonly float[] _out = new float[N];
    private readonly float[] _delay = new float[N]; // retard équivalent à la 2e passe, quand elle n'est pas utilisée
    private int _pos;
    private IntPtr _state, _state2;
    private readonly object _stateLock = new();

    // Expandeur guidé par la parole (après RNNoise)
    private int _voiceHoldLeft;  // échantillons pendant lesquels on considère que tu parles encore
    private float _expGain = 1;  // gain appliqué (lissé)
    private readonly float _expAttack, _expRelease;
    private readonly int _voiceHoldSamples;
    private const float VoiceOpenProbability = 0.5f;
    private static readonly float LoudOpen = (float)LoudnessInfo.FromDb(-30); // un cri ou un rire passe toujours

    // Porte de bruit (seuil de niveau, facultative)
    private float _env;          // enveloppe du niveau (linéaire)
    private float _gateGain = 1; // gain appliqué (lissé)
    private int _holdLeft;       // échantillons avant fermeture
    private readonly float _envRelease, _gateAttack, _gateRelease;
    private readonly int _holdSamples;

    // Détection de parole (pour baisser les sons)
    private int _speechHoldLeft;
    private volatile bool _speaking;
    private volatile float _vad;

    public VoiceProcessor(ISampleProvider monoSource48k, MixSettings settings)
    {
        if (monoSource48k.WaveFormat.Channels != 1 || monoSource48k.WaveFormat.SampleRate != Rate)
            throw new ArgumentException("La voix doit arriver en mono 48 kHz.", nameof(monoSource48k));
        _source = monoSource48k;
        _settings = settings;
        WaveFormat = monoSource48k.WaveFormat;
        if (RNNoise.Available)
        {
            _state = RNNoise.rnnoise_create(IntPtr.Zero);
            _state2 = RNNoise.rnnoise_create(IntPtr.Zero);
        }

        float Coef(double ms) => (float)Math.Exp(-1.0 / (Rate * ms / 1000));
        _envRelease = Coef(60);
        _gateAttack = Coef(2);
        _gateRelease = Coef(80);
        _holdSamples = Rate * 250 / 1000;
        _expAttack = Coef(3);
        _expRelease = Coef(150);
        _voiceHoldSamples = Rate * 300 / 1000;
    }

    public WaveFormat WaveFormat { get; }

    /// <summary>Réduction de bruit réellement active (bibliothèque présente et option cochée).</summary>
    public bool DenoiseActive => _state != IntPtr.Zero && _settings.NoiseSuppression;

    /// <summary>Vrai pendant que tu parles (avec 300 ms de maintien).</summary>
    public bool Speaking => _speaking;

    /// <summary>Probabilité de parole donnée par RNNoise (0..1), pour l'affichage.</summary>
    public float VoiceProbability => _vad;

    /// <summary>Atténuation de l'expandeur entre les phrases (0 = laisse passer), en dB.</summary>
    private static float ExpanderDepthDb(NoiseReductionLevel level) => level switch
    {
        NoiseReductionLevel.Normal => -30f,
        NoiseReductionLevel.Strong => -80f, // silence complet
        _ => 0f
    };

    public int Read(float[] buffer, int offset, int count)
    {
        int n = _source.Read(buffer, offset, count);
        bool denoise = DenoiseActive;
        var level = _settings.NoiseReductionLevel;
        bool twoPasses = denoise && level == NoiseReductionLevel.Strong;
        float depth = denoise ? (float)LoudnessInfo.FromDb(ExpanderDepthDb(level)) : 1f;
        bool expand = depth < 1f;
        bool gate = _settings.NoiseGate;
        float threshold = (float)LoudnessInfo.FromDb(_settings.GateThresholdDb);
        float closeThreshold = threshold * 0.5f; // hystérésis de 6 dB

        for (int i = 0; i < n; i++)
        {
            var x = (float)_highPass.Process(buffer[offset + i]);

            // Trame RNNoise : on sort l'échantillon de la trame précédente à la même position.
            _in[_pos] = x;
            var y = _out[_pos];
            if (++_pos == N)
            {
                _pos = 0;
                ProcessFrame(denoise, twoPasses);
            }

            // Enveloppe de niveau (montée instantanée, descente en 60 ms).
            var a = Math.Abs(y);
            _env = a > _env ? a : a + (_env - a) * _envRelease;

            if (!denoise && _env > 0.0056f) // ≈ −45 dBFS sans RNNoise : on se fie au niveau
                _speechHoldLeft = _voiceHoldSamples;
            if (_speechHoldLeft > 0) _speechHoldLeft--;

            // Expandeur : plein gain pendant la parole (et 300 ms après), atténué sinon.
            if (expand)
            {
                float target = _voiceHoldLeft > 0 || _env > LoudOpen ? 1f : depth;
                var c = target > _expGain ? _expAttack : _expRelease;
                _expGain = target + (_expGain - target) * c;
                y *= _expGain;
            }
            else _expGain = 1;
            if (_voiceHoldLeft > 0) _voiceHoldLeft--;

            if (gate)
            {
                if (_env > threshold) _holdLeft = _holdSamples;
                else if (_env < closeThreshold && _holdLeft > 0) _holdLeft--;
                float target = _holdLeft > 0 ? 1f : 0f;
                var c = target > _gateGain ? _gateAttack : _gateRelease;
                _gateGain = target + (_gateGain - target) * c;
                y *= _gateGain;
            }
            else _gateGain = 1;

            buffer[offset + i] = y;
        }
        _speaking = _speechHoldLeft > 0;
        return n;
    }

    /// <summary>Traite la trame pleine de _in et range le résultat dans _out (sorti pendant la trame suivante).</summary>
    private void ProcessFrame(bool denoise, bool twoPasses)
    {
        if (!denoise)
        {
            Array.Copy(_in, _out, N);
            _vad = 0;
            _voiceHoldLeft = 0;
            return;
        }

        // RNNoise travaille sur l'échelle d'un entier 16 bits.
        for (int k = 0; k < N; k++) _in[k] *= 32768f;
        float p;
        lock (_stateLock)
        {
            if (_state == IntPtr.Zero) { Array.Clear(_out); return; }
            // Tableaux de float : épinglés par le marshaling, sans copie.
            p = RNNoise.rnnoise_process_frame(_state, _mid, _in);
            // La 2e passe tourne toujours, pour qu'elle soit « chaude » quand on passe en « Forte ».
            RNNoise.rnnoise_process_frame(_state2, _out, _mid);
        }
        if (!twoPasses)
        {
            // Même latence qu'avec deux passes : changer d'intensité ne crée pas de saut.
            Array.Copy(_delay, _out, N);
        }
        Array.Copy(_mid, _delay, N);
        for (int k = 0; k < N; k++) _out[k] *= 1f / 32768f;

        _vad = p;
        if (p > 0.6f) _speechHoldLeft = _voiceHoldSamples;
        // La probabilité porte sur la trame qu'on vient d'analyser, qui sortira dans 10 à 20 ms :
        // l'expandeur s'ouvre donc un peu avant le début des mots, rien n'est mangé.
        if (p >= VoiceOpenProbability) _voiceHoldLeft = _voiceHoldSamples + N;
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_state != IntPtr.Zero) RNNoise.rnnoise_destroy(_state);
            if (_state2 != IntPtr.Zero) RNNoise.rnnoise_destroy(_state2);
            _state = _state2 = IntPtr.Zero;
        }
    }
}

/// <summary>Baisse les sons envoyés à Discord pendant que tu parles (atténuation douce).</summary>
public sealed class DuckingSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly MixSettings _settings;
    private readonly Func<bool> _speaking;
    private readonly float _attack, _release;
    private float _gain = 1;

    public DuckingSampleProvider(ISampleProvider source, MixSettings settings, Func<bool> speaking)
    {
        _source = source;
        _settings = settings;
        _speaking = speaking;
        var frameRate = source.WaveFormat.SampleRate;
        _attack = (float)Math.Exp(-1.0 / (frameRate * 0.03));  // 30 ms pour baisser
        _release = (float)Math.Exp(-1.0 / (frameRate * 0.4));  // 400 ms pour remonter
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        int n = _source.Read(buffer, offset, count);
        float target = _settings.Ducking && _speaking() ? (float)LoudnessInfo.FromDb(_settings.DuckingDb) : 1f;
        int ch = WaveFormat.Channels;
        for (int i = 0; i < n; i += ch)
        {
            var c = target < _gain ? _attack : _release;
            _gain = target + (_gain - target) * c;
            for (int k = 0; k < ch && i + k < n; k++) buffer[offset + i + k] *= _gain;
        }
        return n;
    }
}

/// <summary>
/// Limiteur à anticipation (5 ms) : le signal ne dépasse jamais −1 dBFS, ce qui évite la saturation.
/// Cœur de calcul partagé par le limiteur de l'envoi Discord et ceux des envois Clipo.
/// </summary>
public sealed class PeakLimiter
{
    private readonly int _ch;
    private readonly int _look;        // anticipation, en trames
    private readonly float[] _delay;   // tampon circulaire (trames × canaux)
    private readonly float[] _req;     // gain requis des trames en attente + la trame entrante
    private int _w, _r;
    private float _gain = 1;
    private readonly float _attackStep, _release;
    public const float Ceiling = 0.891f; // −1 dBFS

    public PeakLimiter(int sampleRate, int channels)
    {
        _ch = channels;
        _look = Math.Max(1, sampleRate * 5 / 1000);
        _delay = new float[_look * _ch];
        _req = new float[_look + 1];
        Array.Fill(_req, 1f);
        _attackStep = 1f / _look;
        _release = (float)Math.Exp(-1.0 / (sampleRate * 0.12));
    }

    /// <summary>Atténuation du dernier bloc, en dB (0 = rien), pour l'affichage.</summary>
    public float GainReductionDb { get; private set; }

    /// <summary>Traite le bloc en place. <paramref name="on"/> = false : simple retard, sans limitation.</summary>
    public void Process(float[] buffer, int offset, int count, bool on = true)
    {
        int frames = count / _ch;
        float minGain = 1;
        for (int f = 0; f < frames; f++)
        {
            int baseIdx = offset + f * _ch;
            float peak = 0;
            for (int c = 0; c < _ch; c++) peak = Math.Max(peak, Math.Abs(buffer[baseIdx + c]));
            float need = on && peak > Ceiling ? Ceiling / peak : 1f;

            // Gain cible = le plus petit gain requis sur toute la fenêtre d'anticipation.
            // La fenêtre couvre la trame qui sort (retardée) jusqu'à celle qui entre.
            _req[_r] = need;
            if (++_r == _req.Length) _r = 0;
            float target = 1f;
            for (int k = 0; k < _req.Length; k++) if (_req[k] < target) target = _req[k];

            // Descente linéaire en au plus une fenêtre (jamais en retard), remontée douce.
            if (target < _gain) _gain = Math.Max(target, _gain - _attackStep);
            else _gain = target + (_gain - target) * _release;
            if (_gain < minGain) minGain = _gain;

            for (int c = 0; c < _ch; c++)
            {
                var delayed = _delay[_w * _ch + c];
                _delay[_w * _ch + c] = buffer[baseIdx + c];
                var y = delayed * _gain;
                // Filet de sécurité : jamais au-delà du plafond.
                if (on) y = Math.Clamp(y, -Ceiling, Ceiling);
                buffer[baseIdx + c] = y;
            }
            if (++_w == _look) _w = 0;
        }
        GainReductionDb = (float)LoudnessInfo.ToDb(minGain);
    }
}

/// <summary>Limiteur de l'envoi Discord (micro virtuel), activable dans les réglages.</summary>
public sealed class LimiterSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly MixSettings _settings;
    private readonly PeakLimiter _core;

    public LimiterSampleProvider(ISampleProvider source, MixSettings settings)
    {
        _source = source;
        _settings = settings;
        _core = new PeakLimiter(source.WaveFormat.SampleRate, source.WaveFormat.Channels);
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    /// <summary>Atténuation en cours, en dB (0 = rien), pour l'affichage.</summary>
    public float GainReductionDb => _core.GainReductionDb;

    public int Read(float[] buffer, int offset, int count)
    {
        int n = _source.Read(buffer, offset, count);
        _core.Process(buffer, offset, n, _settings.Limiter);
        return n;
    }
}

/// <summary>
/// Gain réglable en direct (mixeur), lu à chaque bloc et appliqué en rampe sur le bloc
/// pour éviter les claquements quand on bouge un curseur.
/// </summary>
public sealed class LiveGainSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly Func<float> _target;
    private float _gain;

    public LiveGainSampleProvider(ISampleProvider source, Func<float> target)
    {
        _source = source;
        _target = target;
        _gain = target();
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        int n = _source.Read(buffer, offset, count);
        float target = _target();
        Apply(buffer, offset, n, WaveFormat.Channels, ref _gain, target);
        return n;
    }

    /// <summary>Applique un gain en rampe linéaire de <paramref name="gain"/> vers <paramref name="target"/>.</summary>
    public static void Apply(float[] buffer, int offset, int n, int channels, ref float gain, float target)
    {
        if (gain == target)
        {
            if (target == 1f) return;
            for (int i = 0; i < n; i++) buffer[offset + i] *= target;
            return;
        }
        int frames = Math.Max(1, n / channels);
        float step = (target - gain) / frames;
        float g = gain;
        for (int f = 0; f < frames; f++)
        {
            g += step;
            for (int c = 0; c < channels; c++)
            {
                int i = offset + f * channels + c;
                if (i < offset + n) buffer[i] *= g;
            }
        }
        gain = target;
    }
}
