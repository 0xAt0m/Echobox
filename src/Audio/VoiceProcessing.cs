using System.Runtime.InteropServices;
using NAudio.Wave;

namespace Echobox.Audio;

/// <summary>
/// Réglages du traitement, modifiables en direct depuis l'interface pendant que le fil audio les lit.
/// </summary>
public sealed class MixSettings
{
    private volatile bool _noiseSuppression = true;
    private volatile bool _noiseGate;
    private volatile float _gateThresholdDb = -50;
    private volatile bool _ducking;
    private volatile float _duckingDb = -10;
    private volatile bool _limiter = true;

    /// <summary>Réduction de bruit de la voix (RNNoise).</summary>
    public bool NoiseSuppression { get => _noiseSuppression; set => _noiseSuppression = value; }
    /// <summary>Coupe le micro sous un seuil (quand tu ne parles pas).</summary>
    public bool NoiseGate { get => _noiseGate; set => _noiseGate = value; }
    public float GateThresholdDb { get => _gateThresholdDb; set => _gateThresholdDb = value; }
    /// <summary>Baisse les sons envoyés à Discord quand tu parles.</summary>
    public bool Ducking { get => _ducking; set => _ducking = value; }
    public float DuckingDb { get => _duckingDb; set => _duckingDb = value; }
    /// <summary>Limiteur sur le micro virtuel : rien ne dépasse −1 dBFS.</summary>
    public bool Limiter { get => _limiter; set => _limiter = value; }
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
/// passe-haut 80 Hz (souffle, ronflements) → réduction de bruit RNNoise → porte de bruit.
/// Ajoute 10 ms de latence (une trame RNNoise), même quand la réduction est désactivée,
/// pour que l'activer ou la couper ne crée pas de saut.
/// </summary>
public sealed class VoiceProcessor : ISampleProvider, IDisposable
{
    private readonly ISampleProvider _source;
    private readonly MixSettings _settings;
    private readonly Biquad _highPass = Biquad.HighPass(RNNoise.SampleRate, 80, 0.707);
    private readonly float[] _in = new float[RNNoise.FrameSize];
    private readonly float[] _out = new float[RNNoise.FrameSize];
    private int _pos;
    private IntPtr _state;
    private readonly object _stateLock = new();

    // Porte de bruit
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
        if (monoSource48k.WaveFormat.Channels != 1 || monoSource48k.WaveFormat.SampleRate != RNNoise.SampleRate)
            throw new ArgumentException("La voix doit arriver en mono 48 kHz.", nameof(monoSource48k));
        _source = monoSource48k;
        _settings = settings;
        WaveFormat = monoSource48k.WaveFormat;
        if (RNNoise.Available) _state = RNNoise.rnnoise_create(IntPtr.Zero);

        float Coef(double ms) => (float)Math.Exp(-1.0 / (RNNoise.SampleRate * ms / 1000));
        _envRelease = Coef(60);
        _gateAttack = Coef(2);
        _gateRelease = Coef(80);
        _holdSamples = RNNoise.SampleRate * 250 / 1000;
    }

    public WaveFormat WaveFormat { get; }

    /// <summary>Réduction de bruit réellement active (bibliothèque présente et option cochée).</summary>
    public bool DenoiseActive => _state != IntPtr.Zero && _settings.NoiseSuppression;

    /// <summary>Vrai pendant que tu parles (avec 300 ms de maintien).</summary>
    public bool Speaking => _speaking;

    /// <summary>Probabilité de parole donnée par RNNoise (0..1), pour l'affichage.</summary>
    public float VoiceProbability => _vad;

    public int Read(float[] buffer, int offset, int count)
    {
        int n = _source.Read(buffer, offset, count);
        bool denoise = DenoiseActive;
        bool gate = _settings.NoiseGate;
        float threshold = (float)LoudnessInfo.FromDb(_settings.GateThresholdDb);
        float closeThreshold = threshold * 0.5f; // hystérésis de 6 dB

        for (int i = 0; i < n; i++)
        {
            var x = (float)_highPass.Process(buffer[offset + i]);

            // Trame RNNoise : on sort l'échantillon de la trame précédente à la même position.
            _in[_pos] = x;
            var y = _out[_pos];
            if (++_pos == RNNoise.FrameSize)
            {
                _pos = 0;
                if (denoise)
                {
                    // RNNoise travaille sur l'échelle d'un entier 16 bits.
                    for (int k = 0; k < _in.Length; k++) _in[k] *= 32768f;
                    float p;
                    lock (_stateLock)
                    {
                        // Tableaux de float : épinglés par le marshaling, sans copie.
                        p = _state != IntPtr.Zero ? RNNoise.rnnoise_process_frame(_state, _out, _in) : 0;
                    }
                    for (int k = 0; k < _out.Length; k++) _out[k] *= 1f / 32768f;
                    _vad = p;
                    if (p > 0.6f) _speechHoldLeft = RNNoise.SampleRate * 300 / 1000;
                }
                else
                {
                    Array.Copy(_in, _out, _in.Length);
                    _vad = 0;
                }
            }

            // Enveloppe de niveau (montée instantanée, descente en 60 ms).
            var a = Math.Abs(y);
            _env = a > _env ? a : a + (_env - a) * _envRelease;

            if (!denoise && _env > 0.0056f) // ≈ −45 dBFS sans RNNoise : on se fie au niveau
                _speechHoldLeft = RNNoise.SampleRate * 300 / 1000;
            if (_speechHoldLeft > 0) _speechHoldLeft--;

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

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_state != IntPtr.Zero) RNNoise.rnnoise_destroy(_state);
            _state = IntPtr.Zero;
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
/// Limiteur à anticipation (5 ms) sur le micro virtuel : le mélange voix + sons ne dépasse jamais
/// −1 dBFS, ce qui évite la saturation et les coupures de Discord sur les sons très forts.
/// </summary>
public sealed class LimiterSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly MixSettings _settings;
    private readonly int _ch;
    private readonly int _look;        // anticipation, en trames
    private readonly float[] _delay;   // tampon circulaire (trames × canaux)
    private readonly float[] _req;     // gain requis des trames en attente + la trame entrante
    private int _w, _r;
    private float _gain = 1;
    private readonly float _attackStep, _release;
    private const float Ceiling = 0.891f; // −1 dBFS
    private float[] _scratch = Array.Empty<float>();

    public LimiterSampleProvider(ISampleProvider source, MixSettings settings)
    {
        _source = source;
        _settings = settings;
        _ch = source.WaveFormat.Channels;
        var rate = source.WaveFormat.SampleRate;
        _look = Math.Max(1, rate * 5 / 1000);
        _delay = new float[_look * _ch];
        _req = new float[_look + 1];
        Array.Fill(_req, 1f);
        _attackStep = 1f / _look;
        _release = (float)Math.Exp(-1.0 / (rate * 0.12));
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    /// <summary>Atténuation en cours, en dB (0 = rien), pour l'affichage.</summary>
    public float GainReductionDb { get; private set; }

    public int Read(float[] buffer, int offset, int count)
    {
        int n = _source.Read(buffer, offset, count);
        bool on = _settings.Limiter;
        int frames = n / _ch;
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
        return n;
    }
}
