using NAudio.Wave;

namespace Echobox.Audio;

/// <summary>Effets de voix disponibles. Un seul est actif à la fois.</summary>
public enum VoiceEffectKind
{
    None = 0,
    Deep,
    High,
    Monster,
    Robot,
    Radio,
    Phone,
    Echo,
    Reverb,
    Distortion,
    // v0.12 : effets qui suivent la hauteur de ta voix.
    Autotune,
    Vocoder,
    Harmony,
    Chorus,
}

/// <summary>Description d'un effet pour l'interface (nom, icône, réglage).</summary>
public sealed record VoiceEffectInfo(
    VoiceEffectKind Kind,
    string Id,
    string Name,
    string Description,
    string Glyph,
    float DefaultAmount,
    Func<float, string> AmountText)
{
    /// <summary>Demi-tons pour les effets de hauteur, selon l'intensité (0..1).</summary>
    public static float DeepSemitones(float a) => -(2f + 10f * a);
    public static float HighSemitones(float a) => 2f + 10f * a;
    public static float MonsterSemitones(float a) => -(5f + 7f * a);

    private static string Semis(float s) => $"{(s > 0 ? "+" : "−")}{Math.Abs(s):0} demi-tons";
    private static string Pct(float a) => $"{a:P0}";

    public static readonly VoiceEffectInfo[] All =
    {
        new(VoiceEffectKind.None, "none", "Voix normale", "Aucun effet : ta voix telle quelle.", "\uE720", 0, _ => ""),
        new(VoiceEffectKind.Deep, "deep", "Grave", "Voix plus basse.", "\uE70D", 0.4f, a => Semis(DeepSemitones(a))),
        new(VoiceEffectKind.High, "high", "Aiguë", "Voix plus haute, façon dessin animé.", "\uE70E", 0.5f, a => Semis(HighSemitones(a))),
        new(VoiceEffectKind.Monster, "monster", "Monstre", "Très grave, sombre et un peu saturée.", "\uE7FC", 0.4f, a => Semis(MonsterSemitones(a))),
        new(VoiceEffectKind.Robot, "robot", "Robot", "Voix métallique et vibrante.", "\uE99A", 0.8f, Pct),
        new(VoiceEffectKind.Radio, "radio", "Radio", "Talkie-walkie : bande étroite, grésillement.", "\uEC05", 0.5f, Pct),
        new(VoiceEffectKind.Phone, "phone", "Téléphone", "Vieux combiné téléphonique.", "\uE717", 0.5f, Pct),
        new(VoiceEffectKind.Echo, "echo", "Écho", "Ta voix se répète, comme dans un canyon.", "\uE8EE", 0.5f, Pct),
        new(VoiceEffectKind.Reverb, "reverb", "Cathédrale", "Réverbération d'une grande salle.", "\uE80F", 0.5f, Pct),
        new(VoiceEffectKind.Distortion, "distortion", "Distorsion", "Voix saturée, façon mégaphone poussé à fond.", "\uE945", 0.5f, Pct),
        new(VoiceEffectKind.Autotune, "autotune", "Autotune", "Ta voix est recalée en permanence sur les notes de la gamme, même quand tu parles.", "\uEC4F", 1f, AutotuneText),
        new(VoiceEffectKind.Vocoder, "vocoder", "Vocodeur", "Voix de synthétiseur qui chante ta mélodie, façon robot musical.", "\uE8D6", 0.4f,
            a => a < 0.05f ? "une seule voix" : $"chœur {a:P0}"),
        new(VoiceEffectKind.Harmony, "harmony", "Harmonie", "Deux voix ajoutées à la tierce et à la quinte : un chœur à trois.", "\uE716", 0.6f, Pct),
        new(VoiceEffectKind.Chorus, "chorus", "Foule", "Plusieurs voix en même temps, légèrement décalées (effet « chorus ») : comme si vous étiez plusieurs à parler.", "\uE8B1", 0.5f, Pct),
    };

    /// <summary>
    /// Vitesse de correction de l'autotune. Les 20 % du haut du curseur sont instantanés : la note saute
    /// d'un coup et reste parfaitement plate (l'effet « robot » des chanteurs), le plus fort possible.
    /// </summary>
    public static float AutotuneRetuneMs(float a) => a >= 0.8f ? 0f : (0.8f - a) * 250f;
    private static string AutotuneText(float a) =>
        a >= 0.8f ? "maximale (instantanée)" : $"correction en {AutotuneRetuneMs(a):0} ms";

    /// <summary>Effets dont les réglages incluent la tonalité et la gamme.</summary>
    public static bool UsesScale(VoiceEffectKind k) => k is VoiceEffectKind.Autotune or VoiceEffectKind.Vocoder;

    public static VoiceEffectInfo Of(VoiceEffectKind kind) => All.First(e => e.Kind == kind);
    public static VoiceEffectInfo? ById(string? id) => All.FirstOrDefault(e => e.Id == id);
}

/// <summary>Quand renvoyer ta voix dans ton casque.</summary>
public enum VoiceMonitorMode
{
    Never = 0,
    /// <summary>Seulement quand un effet est actif (défaut) : tu entends ce que tes amis entendent.</summary>
    WithEffect = 1,
    Always = 2,
}

/// <summary>Un effet traitant la voix en mono 48 kHz, échantillon par échantillon, en place.</summary>
internal interface IVoiceEffect
{
    /// <param name="amount">Intensité 0..1, lue à chaque bloc (réglable en direct).</param>
    void Process(float[] buffer, int offset, int count, float amount);
    /// <summary>Remet l'effet à zéro (queues d'écho effacées) avant de l'activer.</summary>
    void Reset();
}

/// <summary>
/// Chaîne d'effets de voix, entre le nettoyage (VoiceProcessor) et le mélange avec les sons.
/// Changer d'effet fait un fondu enchaîné de 30 ms (pas de clic). L'effet précédent continue de
/// recevoir ta voix pendant le fondu, puis s'arrête : il ne coûte plus rien.
///
/// Latence ajoutée : 0 pour la voix normale et les filtres (radio, téléphone, robot, écho,
/// réverbération, distorsion, chorus, vocodeur), environ 20 ms pour les changements de hauteur
/// (grave, aiguë, monstre), environ 27 ms pour l'autotune et l'harmonie (PSOLA).
/// </summary>
public sealed class VoiceEffectsProcessor : ISampleProvider
{
    private const int Rate = 48000;
    private const int FadeSamples = Rate * 30 / 1000;

    private readonly ISampleProvider _source;
    private readonly MixSettings _settings;
    private readonly IVoiceEffect?[] _effects;
    private VoiceEffectKind _current = VoiceEffectKind.None;
    private VoiceEffectKind _previous = VoiceEffectKind.None;
    private int _fadeLeft;
    private float[] _dry = Array.Empty<float>();
    private float[] _old = Array.Empty<float>();
    private volatile bool _active;

    public VoiceEffectsProcessor(ISampleProvider monoSource48k, MixSettings settings)
    {
        if (monoSource48k.WaveFormat.Channels != 1 || monoSource48k.WaveFormat.SampleRate != Rate)
            throw new ArgumentException("La voix doit arriver en mono 48 kHz.", nameof(monoSource48k));
        _source = monoSource48k;
        _settings = settings;
        WaveFormat = monoSource48k.WaveFormat;
        _effects = new IVoiceEffect?[Enum.GetValues<VoiceEffectKind>().Length];
        _effects[(int)VoiceEffectKind.Deep] = new PitchEffect(VoiceEffectInfo.DeepSemitones);
        _effects[(int)VoiceEffectKind.High] = new PitchEffect(VoiceEffectInfo.HighSemitones);
        _effects[(int)VoiceEffectKind.Monster] = new MonsterEffect();
        _effects[(int)VoiceEffectKind.Robot] = new RobotEffect();
        _effects[(int)VoiceEffectKind.Radio] = new RadioEffect();
        _effects[(int)VoiceEffectKind.Phone] = new PhoneEffect();
        _effects[(int)VoiceEffectKind.Echo] = new EchoEffect();
        _effects[(int)VoiceEffectKind.Reverb] = new ReverbEffect();
        _effects[(int)VoiceEffectKind.Distortion] = new DistortionEffect();
        _effects[(int)VoiceEffectKind.Autotune] = new AutotuneEffect(settings);
        _effects[(int)VoiceEffectKind.Vocoder] = new VocoderEffect(settings);
        _effects[(int)VoiceEffectKind.Harmony] = new HarmonyEffect();
        _effects[(int)VoiceEffectKind.Chorus] = new ChorusEffect();
    }

    public WaveFormat WaveFormat { get; }

    /// <summary>Un effet est en train de modifier ta voix.</summary>
    public bool Active => _active;

    public int Read(float[] buffer, int offset, int count)
    {
        int n = _source.Read(buffer, offset, count);
        if (n <= 0) return n;

        var wanted = _settings.VoiceEffect;
        if (wanted != _current)
        {
            _previous = _current;
            _current = wanted;
            _effects[(int)_current]?.Reset();
            _fadeLeft = FadeSamples;
        }
        _active = _current != VoiceEffectKind.None;

        if (_fadeLeft == 0)
        {
            Apply(_current, buffer, offset, n);
            return n;
        }

        // Fondu enchaîné : l'ancien effet et le nouveau traitent la même voix.
        if (_dry.Length < n) { _dry = new float[n]; _old = new float[n]; }
        Array.Copy(buffer, offset, _dry, 0, n);
        Array.Copy(buffer, offset, _old, 0, n);
        Apply(_previous, _old, 0, n);
        Apply(_current, buffer, offset, n);
        for (int i = 0; i < n; i++)
        {
            if (_fadeLeft > 0)
            {
                // Fondu à puissance constante.
                var t = 1f - (float)_fadeLeft / FadeSamples;
                var gNew = MathF.Sin(t * MathF.PI / 2);
                var gOld = MathF.Cos(t * MathF.PI / 2);
                buffer[offset + i] = buffer[offset + i] * gNew + _old[i] * gOld;
                _fadeLeft--;
            }
        }
        return n;
    }

    private void Apply(VoiceEffectKind kind, float[] buffer, int offset, int count)
    {
        var fx = _effects[(int)kind];
        if (fx == null) return;
        fx.Process(buffer, offset, count, Math.Clamp(_settings.EffectAmount(kind), 0f, 1f));
    }
}

/// <summary>Petits outils communs aux effets.</summary>
internal static class Dsp
{
    public const int Rate = 48000;

    /// <summary>Évite les nombres dénormalisés (très lents) dans les boucles de rétroaction.</summary>
    public static float Flush(float v) => Math.Abs(v) < 1e-15f ? 0f : v;

    /// <summary>Saturation douce, gain unitaire pour les petits signaux.</summary>
    public static float SoftClip(float x) => MathF.Tanh(x);
}

/// <summary>
/// Changement de hauteur à faible latence : deux têtes de lecture glissent dans une ligne à retard
/// et se relaient avec un fondu en sinus² (méthode « delay-line » des harmoniseurs de scène).
/// Les formants suivent la hauteur : grave = voix de géant, aiguë = voix de dessin animé.
/// Latence moyenne : la moitié de la fenêtre, soit environ 20 ms.
/// </summary>
internal sealed class PitchShifter
{
    private const int Window = 1920;          // 40 ms
    private const int Size = 4096;            // tampon circulaire (puissance de 2)
    private const int Mask = Size - 1;
    private readonly float[] _buf = new float[Size];
    private int _w;
    private double _phase;

    public void Reset()
    {
        Array.Clear(_buf);
        _w = 0;
        _phase = 0;
    }

    public float Process(float x, float ratio)
    {
        _buf[_w] = x;
        _phase += (1.0 - ratio) / Window;
        _phase -= Math.Floor(_phase);
        var p2 = _phase + 0.5;
        if (p2 >= 1) p2 -= 1;
        var g1 = Math.Sin(Math.PI * _phase); g1 *= g1;
        var g2 = Math.Sin(Math.PI * p2); g2 *= g2;
        var y = Tap(_phase * Window) * g1 + Tap(p2 * Window) * g2;
        _w = (_w + 1) & Mask;
        return (float)y;
    }

    /// <summary>Lecture interpolée à « d » échantillons dans le passé (au moins 2 pour l'interpolation).</summary>
    private float Tap(double d)
    {
        var pos = _w - d - 2;
        var i = (int)Math.Floor(pos);
        var f = (float)(pos - i);
        // Interpolation d'Hermite à 4 points : moins de grésillement que la linéaire.
        var xm1 = _buf[(i - 1) & Mask];
        var x0 = _buf[i & Mask];
        var x1 = _buf[(i + 1) & Mask];
        var x2 = _buf[(i + 2) & Mask];
        var c1 = 0.5f * (x1 - xm1);
        var c2 = xm1 - 2.5f * x0 + 2f * x1 - 0.5f * x2;
        var c3 = 0.5f * (x2 - xm1) + 1.5f * (x0 - x1);
        return ((c3 * f + c2) * f + c1) * f + x0;
    }
}

internal sealed class PitchEffect : IVoiceEffect
{
    private readonly Func<float, float> _semitones;
    private readonly PitchShifter _shifter = new();

    public PitchEffect(Func<float, float> semitones) => _semitones = semitones;

    public void Reset() => _shifter.Reset();

    public void Process(float[] buffer, int offset, int count, float amount)
    {
        var ratio = MathF.Pow(2f, _semitones(amount) / 12f);
        for (int i = 0; i < count; i++)
            buffer[offset + i] = _shifter.Process(buffer[offset + i], ratio);
    }
}

/// <summary>Très grave + aigus coupés + légère saturation.</summary>
internal sealed class MonsterEffect : IVoiceEffect
{
    private readonly PitchShifter _shifter = new();
    private readonly Biquad _lp1 = Biquad.LowPass(Dsp.Rate, 3200, 0.707);
    private readonly Biquad _lp2 = Biquad.LowPass(Dsp.Rate, 3200, 0.707);

    public void Reset() { _shifter.Reset(); _lp1.Reset(); _lp2.Reset(); }

    public void Process(float[] buffer, int offset, int count, float amount)
    {
        var ratio = MathF.Pow(2f, VoiceEffectInfo.MonsterSemitones(amount) / 12f);
        const float drive = 2.2f;
        for (int i = 0; i < count; i++)
        {
            var y = _shifter.Process(buffer[offset + i], ratio);
            y = (float)_lp2.Process(_lp1.Process(y));
            buffer[offset + i] = Dsp.SoftClip(y * drive) / drive * 1.4f;
        }
    }
}

/// <summary>
/// Robot : modulation en anneau (voix multipliée par une onde à 50 Hz, le timbre « Dalek »)
/// puis un filtre en peigne court qui donne la résonance métallique.
/// L'intensité dose le mélange avec la voix d'origine.
/// </summary>
internal sealed class RobotEffect : IVoiceEffect
{
    private const double RingHz = 50;
    private const int CombDelay = Dsp.Rate / 120; // résonance vers 120 Hz
    private const float CombFeedback = 0.55f;
    private readonly float[] _comb = new float[CombDelay];
    private int _c;
    private double _phase;

    public void Reset() { Array.Clear(_comb); _c = 0; _phase = 0; }

    public void Process(float[] buffer, int offset, int count, float amount)
    {
        var inc = 2 * Math.PI * RingHz / Dsp.Rate;
        for (int i = 0; i < count; i++)
        {
            var x = buffer[offset + i];
            var ring = x * (float)Math.Sin(_phase) * 1.5f;
            _phase += inc;
            if (_phase > 2 * Math.PI) _phase -= 2 * Math.PI;

            var y = ring + CombFeedback * _comb[_c];
            _comb[_c] = Dsp.Flush(y);
            if (++_c == CombDelay) _c = 0;
            y *= 0.8f;

            buffer[offset + i] = x * (1 - amount) + y * amount;
        }
    }
}

/// <summary>Talkie-walkie : bande 500–2600 Hz, saturation, léger grésillement qui suit la voix.</summary>
internal sealed class RadioEffect : IVoiceEffect
{
    private readonly Biquad _hp1 = Biquad.HighPass(Dsp.Rate, 500, 0.707);
    private readonly Biquad _hp2 = Biquad.HighPass(Dsp.Rate, 500, 0.707);
    private readonly Biquad _lp1 = Biquad.LowPass(Dsp.Rate, 2600, 0.707);
    private readonly Biquad _lp2 = Biquad.LowPass(Dsp.Rate, 2600, 0.707);
    private readonly Random _rng = new(1);
    private float _env;

    public void Reset() { _hp1.Reset(); _hp2.Reset(); _lp1.Reset(); _lp2.Reset(); _env = 0; }

    public void Process(float[] buffer, int offset, int count, float amount)
    {
        // Plus l'intensité est forte, plus ça sature ; le niveau de sortie reste à peu près constant.
        var drive = 2f + 10f * amount;
        var makeup = 0.45f / MathF.Sqrt(drive);
        var hiss = 0.04f * amount;
        for (int i = 0; i < count; i++)
        {
            var x = buffer[offset + i];
            var a = Math.Abs(x);
            _env = a > _env ? a : _env * 0.9995f;
            var y = (float)_lp2.Process(_lp1.Process(_hp2.Process(_hp1.Process(x))));
            // Le grésillement n'existe que pendant que tu parles : pas de bruit permanent dans Discord.
            y += ((float)_rng.NextDouble() * 2 - 1) * hiss * Math.Min(1f, _env * 4);
            buffer[offset + i] = Dsp.SoftClip(y * 3f * drive) * makeup;
        }
    }
}

/// <summary>Vieux téléphone : bande 300–3400 Hz et quantification grossière (bruit numérique).</summary>
internal sealed class PhoneEffect : IVoiceEffect
{
    private readonly Biquad _hp1 = Biquad.HighPass(Dsp.Rate, 320, 0.707);
    private readonly Biquad _hp2 = Biquad.HighPass(Dsp.Rate, 320, 0.707);
    private readonly Biquad _lp1 = Biquad.LowPass(Dsp.Rate, 3400, 0.707);
    private readonly Biquad _lp2 = Biquad.LowPass(Dsp.Rate, 3400, 0.707);
    private readonly Biquad _lp3 = Biquad.LowPass(Dsp.Rate, 3400, 0.707);
    private int _hold;
    private float _held;

    public void Reset() { _hp1.Reset(); _hp2.Reset(); _lp1.Reset(); _lp2.Reset(); _lp3.Reset(); _hold = 0; _held = 0; }

    public void Process(float[] buffer, int offset, int count, float amount)
    {
        // Compression type loi µ, puis quantification : de 10 bits (léger) à 5 bits (très abîmé).
        var levels = MathF.Pow(2f, 10f - 5f * amount);
        const float mu = 255f;
        var logMu = MathF.Log(1 + mu);
        for (int i = 0; i < count; i++)
        {
            var y = (float)_lp2.Process(_lp1.Process(_hp2.Process(_hp1.Process(buffer[offset + i])))) * 1.5f;
            // Échantillonnage à 8 kHz (comme le réseau téléphonique) : on garde 1 échantillon sur 6.
            if (_hold == 0)
            {
                var c = Math.Clamp(y, -1f, 1f);
                var e = MathF.Sign(c) * MathF.Log(1 + mu * Math.Abs(c)) / logMu;
                e = MathF.Round(e * levels) / levels;
                _held = MathF.Sign(e) * (MathF.Pow(1 + mu, Math.Abs(e)) - 1) / mu;
            }
            if (++_hold == 6) _hold = 0;
            buffer[offset + i] = (float)_lp3.Process(_held) * 0.9f;
        }
    }
}

/// <summary>Écho : répétitions toutes les 280 ms, de plus en plus sourdes.</summary>
internal sealed class EchoEffect : IVoiceEffect
{
    private const int Delay = Dsp.Rate * 280 / 1000;
    private readonly float[] _line = new float[Delay];
    private readonly Biquad _damp = Biquad.LowPass(Dsp.Rate, 3500, 0.707);
    private int _p;

    public void Reset() { Array.Clear(_line); _p = 0; _damp.Reset(); }

    public void Process(float[] buffer, int offset, int count, float amount)
    {
        var feedback = 0.3f + 0.35f * amount; // 0.30 → 0.65
        var wet = 0.35f + 0.3f * amount;
        for (int i = 0; i < count; i++)
        {
            var x = buffer[offset + i];
            var d = _line[_p];
            _line[_p] = Dsp.Flush((float)_damp.Process(x + d * feedback));
            if (++_p == Delay) _p = 0;
            buffer[offset + i] = x + d * wet;
        }
    }
}

/// <summary>
/// Réverbération « Freeverb » (Jezar, domaine public) en mono : 8 filtres en peigne amortis en parallèle,
/// puis 4 passe-tout en série. Prédélai de 25 ms pour garder la voix intelligible.
/// </summary>
internal sealed class ReverbEffect : IVoiceEffect
{
    private static readonly int[] CombTunings = { 1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617 };
    private static readonly int[] AllpassTunings = { 556, 441, 341, 225 };
    private const float FixedGain = 0.015f;
    private const int PreDelay = Dsp.Rate * 25 / 1000;

    private readonly float[][] _combs;
    private readonly int[] _combPos;
    private readonly float[] _combStore;
    private readonly float[][] _allpasses;
    private readonly int[] _apPos;
    private readonly float[] _pre = new float[PreDelay];
    private int _preP;

    public ReverbEffect()
    {
        // Les réglages d'origine sont donnés à 44,1 kHz.
        static int Scale(int n) => n * Dsp.Rate / 44100;
        _combs = CombTunings.Select(t => new float[Scale(t)]).ToArray();
        _combPos = new int[_combs.Length];
        _combStore = new float[_combs.Length];
        _allpasses = AllpassTunings.Select(t => new float[Scale(t)]).ToArray();
        _apPos = new int[_allpasses.Length];
    }

    public void Reset()
    {
        foreach (var c in _combs) Array.Clear(c);
        foreach (var a in _allpasses) Array.Clear(a);
        Array.Clear(_combPos); Array.Clear(_combStore); Array.Clear(_apPos);
        Array.Clear(_pre); _preP = 0;
    }

    public void Process(float[] buffer, int offset, int count, float amount)
    {
        var room = 0.78f + 0.18f * amount;   // taille de la salle (durée de la queue)
        const float damp = 0.35f;
        var wet = (0.25f + 0.35f * amount) * 3f;
        var dry = 1f - 0.3f * amount;
        for (int i = 0; i < count; i++)
        {
            var x = buffer[offset + i];
            var input = _pre[_preP] * FixedGain;
            _pre[_preP] = x;
            if (++_preP == PreDelay) _preP = 0;

            float sum = 0;
            for (int k = 0; k < _combs.Length; k++)
            {
                var line = _combs[k];
                var p = _combPos[k];
                var o = line[p];
                _combStore[k] = Dsp.Flush(o * (1 - damp) + _combStore[k] * damp);
                line[p] = input + _combStore[k] * room;
                if (++p == line.Length) p = 0;
                _combPos[k] = p;
                sum += o;
            }
            for (int k = 0; k < _allpasses.Length; k++)
            {
                var line = _allpasses[k];
                var p = _apPos[k];
                var b = line[p];
                var o = -sum + b;
                line[p] = Dsp.Flush(sum + b * 0.5f);
                if (++p == line.Length) p = 0;
                _apPos[k] = p;
                sum = o;
            }
            buffer[offset + i] = x * dry + sum * wet;
        }
    }
}

/// <summary>Distorsion : gain fort, écrêtage doux asymétrique, aigus adoucis.</summary>
internal sealed class DistortionEffect : IVoiceEffect
{
    private readonly Biquad _hp = Biquad.HighPass(Dsp.Rate, 150, 0.707);
    private readonly Biquad _lp = Biquad.LowPass(Dsp.Rate, 4500, 0.707);

    public void Reset() { _hp.Reset(); _lp.Reset(); }

    public void Process(float[] buffer, int offset, int count, float amount)
    {
        var drive = 4f + 36f * amount;
        for (int i = 0; i < count; i++)
        {
            var x = (float)_hp.Process(buffer[offset + i]) * drive;
            // Asymétrique : un peu d'harmoniques paires, plus « chaud » qu'un écrêtage symétrique.
            var y = x >= 0 ? MathF.Tanh(x) : 0.8f * MathF.Tanh(x * 1.25f);
            buffer[offset + i] = (float)_lp.Process(y) * 0.2f;
        }
    }
}

/// <summary>
/// Copie ta voix (après effets) vers le casque, à travers un petit tampon anti-saccades.
/// Le gain suit le mode choisi (jamais, avec un effet, toujours) avec un fondu de 20 ms.
/// </summary>
public sealed class VoiceMonitorTap : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly VoiceMonitorBuffer _target;
    private readonly Func<bool> _enabled;
    private readonly float _step;
    private float _gain;
    private float[] _copy = Array.Empty<float>();

    public VoiceMonitorTap(ISampleProvider source, VoiceMonitorBuffer target, Func<bool> enabled)
    {
        _source = source;
        _target = target;
        _enabled = enabled;
        _step = 1f / (source.WaveFormat.SampleRate * 0.02f);
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        int n = _source.Read(buffer, offset, count);
        float target = _enabled() ? 1f : 0f;
        if (target == 0 && _gain == 0) return n; // rien à envoyer : le casque reçoit du silence
        if (_copy.Length < n) _copy = new float[n];
        for (int i = 0; i < n; i++)
        {
            if (_gain < target) _gain = Math.Min(target, _gain + _step);
            else if (_gain > target) _gain = Math.Max(target, _gain - _step);
            _copy[i] = buffer[offset + i] * _gain;
        }
        _target.Write(_copy, 0, n);
        return n;
    }
}

/// <summary>
/// Tampon entre le chemin « micro virtuel » (qui fabrique ta voix) et le casque (qui la lit),
/// deux périphériques qui ne tournent pas exactement à la même vitesse.
/// Vise 30 ms de réserve : en cas de manque, il se tait puis se reremplit ; en cas d'excès
/// (au-delà de 90 ms), il jette le surplus pour ne pas laisser grandir le retard.
/// </summary>
public sealed class VoiceMonitorBuffer : ISampleProvider
{
    private readonly float[] _ring;
    private readonly int _target, _max;
    private int _r, _count;
    private bool _primed;
    private readonly object _lock = new();

    public VoiceMonitorBuffer(int sampleRate = 48000)
    {
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1);
        _ring = new float[sampleRate / 2];
        _target = sampleRate * 30 / 1000;
        _max = sampleRate * 90 / 1000;
    }

    public WaveFormat WaveFormat { get; }

    public void Write(float[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            for (int i = 0; i < count; i++)
            {
                if (_count == _ring.Length) { _r = (_r + 1) % _ring.Length; _count--; }
                _ring[(_r + _count) % _ring.Length] = buffer[offset + i];
                _count++;
            }
            if (_count > _max)
            {
                var drop = _count - _target;
                _r = (_r + drop) % _ring.Length;
                _count -= drop;
            }
        }
    }

    public void Clear()
    {
        lock (_lock) { _count = 0; _primed = false; }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            if (!_primed && _count >= _target) _primed = true;
            int n = _primed ? Math.Min(count, _count) : 0;
            for (int i = 0; i < n; i++)
            {
                buffer[offset + i] = _ring[_r];
                _r = (_r + 1) % _ring.Length;
            }
            _count -= n;
            if (n < count)
            {
                Array.Clear(buffer, offset + n, count - n);
                if (_primed) _primed = false;
            }
        }
        return count;
    }
}

/// <summary>Petit bip dans le casque pour confirmer qu'un effet s'active (montant) ou se coupe (descendant).</summary>
public sealed class CueSampleProvider : ISampleProvider
{
    private readonly float _f1, _f2;
    private readonly int _length;
    private int _i;
    private double _phase;

    public CueSampleProvider(int sampleRate, bool on)
    {
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1);
        (_f1, _f2) = on ? (660f, 990f) : (990f, 520f);
        _length = sampleRate * 140 / 1000;
    }

    public WaveFormat WaveFormat { get; }

    public int Read(float[] buffer, int offset, int count)
    {
        int n = Math.Min(count, _length - _i);
        if (n <= 0) return 0;
        var rate = WaveFormat.SampleRate;
        for (int k = 0; k < n; k++, _i++)
        {
            var t = (float)_i / _length;
            var f = t < 0.5f ? _f1 : _f2;
            _phase += 2 * Math.PI * f / rate;
            // Enveloppe douce sur chaque moitié : pas de clic.
            var half = t < 0.5f ? t * 2 : (t - 0.5f) * 2;
            var env = MathF.Sin(MathF.PI * half);
            buffer[offset + k] = (float)Math.Sin(_phase) * env * 0.18f;
        }
        return n;
    }
}
