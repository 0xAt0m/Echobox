namespace Echobox.Audio;

/// <summary>Gammes proposées pour l'autotune et le vocodeur.</summary>
public enum MusicalScale
{
    Chromatic = 0,
    Major = 1,
    Minor = 2,
    /// <summary>Pentatonique majeure : 5 notes, très « chantante », peu de fausses notes possibles.</summary>
    Pentatonic = 3,
}

/// <summary>Notes, gammes et conversions fréquence ↔ demi-tons.</summary>
public static class Music
{
    public static readonly string[] NoteNames = { "Do", "Do♯", "Ré", "Mi♭", "Mi", "Fa", "Fa♯", "Sol", "La♭", "La", "Si♭", "Si" };

    private static readonly int[][] Degrees =
    {
        new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 },
        new[] { 0, 2, 4, 5, 7, 9, 11 },
        new[] { 0, 2, 3, 5, 7, 8, 10 },
        new[] { 0, 2, 4, 7, 9 },
    };

    public static double ToMidi(double hz) => 69 + 12 * Math.Log2(hz / 440.0);
    public static double ToHz(double midi) => 440.0 * Math.Pow(2, (midi - 69) / 12.0);

    /// <summary>Note de la gamme la plus proche (en demi-tons MIDI, entier).</summary>
    public static int Snap(double midi, int key, MusicalScale scale)
    {
        var degrees = Degrees[Math.Clamp((int)scale, 0, Degrees.Length - 1)];
        int center = (int)Math.Round(midi);
        int best = center;
        double bestDist = double.MaxValue;
        for (int n = center - 6; n <= center + 6; n++)
        {
            int rel = ((n - key) % 12 + 12) % 12;
            if (Array.IndexOf(degrees, rel) < 0) continue;
            var d = Math.Abs(n - midi);
            if (d < bestDist) { bestDist = d; best = n; }
        }
        return best;
    }
}

/// <summary>
/// Détection de la hauteur de la voix (algorithme YIN, de Cheveigné et Kawahara, 2002).
/// Pour rester léger, l'analyse se fait à 12 kHz sur 25 ms, toutes les 10 ms : environ 5 millions
/// d'opérations par seconde. Plage : 70 à 1000 Hz (voix parlée et chantée, homme ou femme).
///
/// Réglée pour la voix parlée, bien moins régulière que le chant (v0.13) : seuil tolérant, repli sur
/// le meilleur minimum quand il est assez net, garde contre les erreurs d'octave, et maintien de la
/// dernière hauteur pendant 80 ms quand une trame douteuse tombe au milieu d'un mot.
/// </summary>
internal sealed class PitchTracker
{
    private const int Down = 4;                 // 48 kHz → 12 kHz
    private const int Fs = Dsp.Rate / Down;
    private const int MinLag = Fs / 1000;       // 1000 Hz
    private const int MaxLag = Fs / 70;         // 70 Hz
    private const int Window = 300;             // 25 ms
    private const int Hop = Fs / 100;           // 10 ms
    private const int Need = Window + MaxLag;
    private const float Threshold = 0.3f;       // premier creux sous ce seuil
    private const float Fallback = 0.5f;        // sinon, meilleur creux accepté s'il est sous ce seuil
    private const float MinRms = 0.003f;        // ≈ −50 dBFS : en dessous, on considère qu'il n'y a pas de voix
    private const int HoldFrames = 8;           // 80 ms de maintien

    private readonly Biquad _aa1 = Biquad.LowPass(Dsp.Rate, 2500, 0.707);
    private readonly Biquad _aa2 = Biquad.LowPass(Dsp.Rate, 2500, 0.707);
    private readonly float[] _ring = new float[1024];
    private readonly float[] _frame = new float[Need];
    private readonly float[] _d = new float[MaxLag + 2];
    private int _w, _phase, _sinceHop, _filled;
    private float _last;        // dernière hauteur fiable
    private int _sinceLast = 1000;

    /// <summary>Fréquence fondamentale en Hz, ou 0 si la trame n'est pas voisée (silence, consonne).</summary>
    public float Frequency { get; private set; }

    public void Reset()
    {
        _aa1.Reset(); _aa2.Reset();
        Array.Clear(_ring);
        _w = _phase = _sinceHop = _filled = 0;
        Frequency = 0;
        _last = 0;
        _sinceLast = 1000;
    }

    public void Push(float x)
    {
        var y = (float)_aa2.Process(_aa1.Process(x));
        if (++_phase < Down) return;
        _phase = 0;
        _ring[_w] = y;
        _w = (_w + 1) & (_ring.Length - 1);
        if (_filled < Need) _filled++;
        if (++_sinceHop < Hop || _filled < Need) return;
        _sinceHop = 0;
        Analyze();
    }

    private void Analyze()
    {
        double energy = 0;
        for (int k = 0; k < Need; k++)
        {
            var v = _ring[(_w - Need + k) & (_ring.Length - 1)];
            _frame[k] = v;
            if (k < Window) energy += v * v;
        }
        var rms = Math.Sqrt(energy / Window);
        if (rms < MinRms) { _sinceLast = 1000; Frequency = 0; return; }
        var f = Detect();
        if (f > 0)
        {
            _last = f;
            _sinceLast = 0;
            Frequency = f;
        }
        else if (++_sinceLast <= HoldFrames && rms > MinRms * 3) Frequency = _last; // trou bref au milieu d'un mot
        else Frequency = 0;
    }

    private float Detect()
    {
        // Différence moyenne normalisée cumulée.
        _d[0] = 1;
        double running = 0;
        int found = -1;
        for (int tau = 1; tau <= MaxLag; tau++)
        {
            double sum = 0;
            for (int j = 0; j < Window; j++)
            {
                var diff = _frame[j] - _frame[j + tau];
                sum += diff * diff;
            }
            running += sum;
            _d[tau] = running > 0 ? (float)(sum * tau / running) : 1;
            if (found < 0 && tau >= MinLag + 1 && _d[tau - 1] < Threshold && _d[tau] > _d[tau - 1])
                found = tau - 1; // premier minimum sous le seuil
        }
        if (found < 0)
        {
            // Pas de creux net : on prend le meilleur, s'il reste assez marqué.
            int best = MinLag + 1;
            for (int tau = MinLag + 2; tau < MaxLag; tau++) if (_d[tau] < _d[best]) best = tau;
            if (_d[best] > Fallback) return 0;
            found = best;
        }

        // Garde contre les erreurs d'octave : si la hauteur précédente est récente et que le creux au double
        // (ou à la moitié) de la période est presque aussi bon, on reste près de la hauteur précédente.
        if (_last > 0 && _sinceLast <= HoldFrames)
        {
            var prevLag = Fs / _last;
            foreach (var alt in new[] { found * 2, found / 2 })
            {
                if (alt <= MinLag || alt >= MaxLag) continue;
                if (Math.Abs(alt - prevLag) < Math.Abs(found - prevLag) * 0.5 && _d[alt] < _d[found] + 0.15f)
                {
                    // Affine sur le minimum local voisin.
                    int b = alt;
                    for (int t2 = Math.Max(MinLag, alt - 2); t2 <= Math.Min(MaxLag - 1, alt + 2); t2++) if (_d[t2] < _d[b]) b = t2;
                    found = b;
                    break;
                }
            }
        }

        // Interpolation parabolique autour du minimum.
        double t = found;
        if (found > 1 && found < MaxLag)
        {
            double a = _d[found - 1], b = _d[found], c = _d[found + 1];
            var den = a - 2 * b + c;
            if (Math.Abs(den) > 1e-9) t += Math.Clamp(0.5 * (a - c) / den, -1, 1);
        }
        return (float)(Fs / t);
    }
}

/// <summary>
/// Changement de hauteur par PSOLA (superposition-addition synchrone de la période) : la voix est
/// découpée en grains de deux périodes, centrés sur ses impulsions (marques d'analyse), puis recollés
/// plus serrés (plus aigu) ou plus espacés (plus grave). Les formants ne bougent pas : la voix reste naturelle.
///
/// Les marques d'analyse suivent la voix d'elle-même (une par période, recalées sur le pic de la forme
/// d'onde) ; chaque marque de synthèse prend la marque d'analyse la plus proche dans le temps. Avec un
/// rapport de 1, la sortie est exactement l'entrée retardée. Les parties non voisées (consonnes, souffle)
/// sont découpées en grains fixes de 5 ms et ressortent telles quelles.
/// Latence fixe : 1600 échantillons (33 ms), le temps d'avoir deux périodes et demie de la voix la plus grave.
/// </summary>
internal sealed class PsolaShifter
{
    public const int Latency = 1600;
    private const int Size = 8192;
    private const int Mask = Size - 1;
    private const int MaxPeriod = 600;   // 80 Hz
    private const int MinPeriod = 40;    // 1200 Hz
    private const int UnvoicedPeriod = 240;
    private const int MarkCount = 256;

    private readonly float[] _in = new float[Size];
    private readonly float[] _lp = new float[Size];   // voix très filtrée (presque le fondamental seul) pour repérer les pics
    private readonly float[] _out = new float[Size];
    // Un passe-bas fort ne laisse que le fondamental : un seul pic net par période, toujours le même.
    private readonly Biquad _lpf = Biquad.LowPass(Dsp.Rate, 320, 0.707);
    private readonly Biquad _lpf2 = Biquad.LowPass(Dsp.Rate, 320, 0.707);
    // Marques d'analyse : position et période associée (tampon circulaire, de la plus ancienne à la plus récente).
    private readonly long[] _markPos = new long[MarkCount];
    private readonly int[] _markT = new int[MarkCount];
    private int _markHead, _markLen;
    private long _i, _nextA, _nextS;
    private bool _lastVoiced;

    public void Reset()
    {
        Array.Clear(_in); Array.Clear(_lp); Array.Clear(_out);
        _lpf.Reset(); _lpf2.Reset();
        _markHead = _markLen = 0;
        _i = _nextA = _nextS = 0;
        _lastVoiced = false;
    }

    /// <param name="period">Période de la voix en échantillons (0 = non voisé).</param>
    /// <param name="ratio">Rapport de hauteur voulu (2 = une octave plus haut).</param>
    /// <param name="targetPeriod">
    /// Si &gt; 0 : période de sortie imposée (autotune). Les grains sont posés exactement à cet écart,
    /// quelle que soit la hauteur d'entrée : la note de sortie est parfaitement juste et stable.
    /// </param>
    public float Process(float x, float period, float ratio, float targetPeriod = 0)
    {
        _in[_i & Mask] = x;
        _lp[_i & Mask] = (float)_lpf2.Process(_lpf.Process(x));
        bool voiced = period > 0;
        int T = voiced ? Math.Clamp((int)MathF.Round(period), MinPeriod, MaxPeriod) : UnvoicedPeriod;
        float r = voiced ? Math.Clamp(ratio, 0.5f, 2f) : 1f;

        // 1. Marques d'analyse : une par période, posées dès qu'on voit un quart de période après elles.
        while (_nextA + T / 4 <= _i)
        {
            long a = _nextA;
            if (voiced)
            {
                // Recalage sur le pic le plus proche : les grains successifs restent en phase avec la voix.
                if (_lastVoiced && _markLen > 0) a = Peak(a - T / 4, a + T / 4);
                else a = Peak(a - T / 2, a + T / 4);
            }
            AddMark(a, T);
            _nextA = Math.Max(a, _nextA - T / 4) + T;
            _lastVoiced = voiced;
        }

        // 2. Marques de synthèse : on pose chaque grain dès que les échantillons dont il a besoin sont arrivés.
        while (_nextS + T * 3 / 2 <= _i && _markLen > 0)
        {
            int k = Nearest(_nextS);
            long a = _markPos[k];
            int ta = _markT[k];
            float hop;
            if (!voiced) hop = ta;
            else if (targetPeriod > 0) hop = Math.Clamp(targetPeriod, ta * 0.5f, ta * 2f);
            else hop = ta / r;
            AddGrain(a, _nextS, ta, hop / ta);
            _nextS += Math.Max(1, (int)MathF.Round(hop));
        }

        var o = (_i - Latency) & Mask;
        var y = _out[o];
        _out[o] = 0;
        _i++;
        return y;
    }

    private long Peak(long from, long to)
    {
        if (to > _i - 1) to = _i - 1;
        if (from < _i - Size + 1) from = _i - Size + 1;
        long best = Math.Max(from, Math.Min(to, _nextA));
        float bv = float.MinValue;
        for (long t = from; t <= to; t++)
        {
            var v = _lp[t & Mask];
            if (v > bv) { bv = v; best = t; }
        }
        return best;
    }

    private void AddMark(long pos, int T)
    {
        int idx = (_markHead + _markLen) % MarkCount;
        if (_markLen == MarkCount) { _markHead = (_markHead + 1) % MarkCount; _markLen--; idx = (_markHead + _markLen) % MarkCount; }
        _markPos[idx] = pos;
        _markT[idx] = T;
        _markLen++;
    }

    /// <summary>Marque d'analyse la plus proche de s (et on oublie les plus anciennes, devenues inutiles).</summary>
    private int Nearest(long s)
    {
        while (_markLen > 1)
        {
            int next = (_markHead + 1) % MarkCount;
            if (Math.Abs(_markPos[next] - s) <= Math.Abs(_markPos[_markHead] - s)) { _markHead = next; _markLen--; }
            else break;
        }
        return _markHead;
    }

    private void AddGrain(long a, long s, int T, float gain)
    {
        // Fenêtre de Hann de 2T : les grains espacés de T se somment à 1 ; espacés de T/r, à r (d'où le gain 1/r).
        var step = MathF.PI / T;
        for (int m = -T; m < T; m++)
        {
            var w = 0.5f + 0.5f * MathF.Cos(m * step);
            _out[(s + m) & Mask] += _in[(a + m) & Mask] * w * gain;
        }
    }
}

/// <summary>
/// Autotune : la hauteur détectée est ramenée sur la note la plus proche de la gamme choisie.
/// L'intensité règle la vitesse de correction : à fond, le saut d'une note à l'autre est instantané
/// (l'effet « robot » des chanteurs) ; plus bas, la voix glisse vers la note, plus naturelle.
/// </summary>
internal sealed class AutotuneEffect : IVoiceEffect
{
    private readonly MixSettings _settings;
    private readonly PitchTracker _tracker = new();
    private readonly PsolaShifter _shifter = new();
    private float _shift;       // correction appliquée, en demi-tons (lissée)
    private int _held = -1;     // note visée, gardée tant qu'on n'est pas nettement plus près d'une autre

    public AutotuneEffect(MixSettings settings) => _settings = settings;

    public void Reset() { _tracker.Reset(); _shifter.Reset(); _shift = 0; _held = -1; }

    public void Process(float[] buffer, int offset, int count, float amount)
    {
        var key = _settings.ScaleKey;
        var scale = _settings.Scale;
        var ms = VoiceEffectInfo.AutotuneRetuneMs(amount);
        var coef = ms < 1 ? 1f : 1f - MathF.Exp(-1f / (Dsp.Rate * ms / 1000f));
        for (int i = 0; i < count; i++)
        {
            var x = buffer[offset + i];
            _tracker.Push(x);
            var f = _tracker.Frequency;
            float period = 0;
            if (f > 0)
            {
                var midi = Music.ToMidi(f);
                var target = Music.Snap(midi, key, scale);
                // Petite hystérésis : une voix entre deux notes ne saute pas sans cesse de l'une à l'autre.
                if (_held < 0 || Math.Abs(midi - _held) > Math.Abs(midi - target) + 0.15) _held = target;
                var want = (float)(_held - midi);
                _shift += (want - _shift) * coef;
                period = Dsp.Rate / f;
                // Période de sortie imposée : la note visée (moins le reste de glissement s'il y en a).
                var outHz = Music.ToHz(midi + _shift);
                buffer[offset + i] = _shifter.Process(x, period, 1f, (float)(Dsp.Rate / outHz));
                continue;
            }
            _held = -1;
            buffer[offset + i] = _shifter.Process(x, 0, 1f);
        }
    }
}

/// <summary>
/// Harmonie : ta voix + une tierce majeure et une quinte au-dessus (PSOLA, formants gardés).
/// Ta voix est retardée d'autant que les deux autres pour rester parfaitement ensemble.
/// </summary>
internal sealed class HarmonyEffect : IVoiceEffect
{
    private static readonly float Third = MathF.Pow(2f, 4f / 12f);
    private static readonly float Fifth = MathF.Pow(2f, 7f / 12f);
    private readonly PitchTracker _tracker = new();
    private readonly PsolaShifter _third = new(), _fifth = new();
    private readonly float[] _dry = new float[PsolaShifter.Latency];
    private int _p;

    public void Reset() { _tracker.Reset(); _third.Reset(); _fifth.Reset(); Array.Clear(_dry); _p = 0; }

    public void Process(float[] buffer, int offset, int count, float amount)
    {
        var level = 0.75f * amount;
        for (int i = 0; i < count; i++)
        {
            var x = buffer[offset + i];
            _tracker.Push(x);
            var f = _tracker.Frequency;
            var period = f > 0 ? Dsp.Rate / f : 0;
            var h1 = _third.Process(x, period, Third);
            var h2 = _fifth.Process(x, period, Fifth);
            var dry = _dry[_p];
            _dry[_p] = x;
            if (++_p == _dry.Length) _p = 0;
            // Non voisé : les grains rendent la voix d'origine, on ne la triple pas.
            var y = f > 0 ? dry + (h1 + h2) * level : dry;
            buffer[offset + i] = y * (1f / (1f + level * 0.5f));
        }
    }
}

/// <summary>
/// Vocodeur à 20 bandes (100 Hz – 8 kHz) : l'enveloppe de ta voix dans chaque bande module un
/// synthétiseur (dents de scie). Le synthé chante la note de la gamme la plus proche de ta voix et
/// garde la dernière note quand tu ne fais que chuchoter ou articuler. Les bandes aiguës utilisent
/// du bruit pour que les consonnes (s, ch, t) restent compréhensibles.
/// L'intensité ajoute un chœur : quinte et octave au-dessus (v0.13 : plus d'octave en dessous, qui alourdissait).
/// Le synthé joue une octave au-dessus de la note de ta voix, et les aigus sont relevés.
/// </summary>
internal sealed class VocoderEffect : IVoiceEffect
{
    private const int Bands = 20;
    private const double LowHz = 100, HighHz = 8000;
    private const double NoiseAbove = 4500;

    private readonly MixSettings _settings;
    private readonly PitchTracker _tracker = new();
    private readonly Biquad[] _mod1 = new Biquad[Bands], _mod2 = new Biquad[Bands];
    private readonly Biquad[] _car1 = new Biquad[Bands], _car2 = new Biquad[Bands];
    private readonly bool[] _noiseBand = new bool[Bands];
    private readonly float[] _env = new float[Bands];
    private readonly float _attack, _release;
    private readonly Random _rng = new(7);
    private readonly Biquad _presence = Biquad.HighShelf(Dsp.Rate, 2500, 6, 0.707);
    private double _ph1, _ph2, _ph3;
    private double _freq = Music.ToHz(60); // do 4 au départ
    private double _targetFreq = Music.ToHz(60);

    public VocoderEffect(MixSettings settings)
    {
        _settings = settings;
        var ratio = Math.Pow(HighHz / LowHz, 1.0 / (Bands - 1));
        var q = 1 / (Math.Sqrt(ratio) - 1 / Math.Sqrt(ratio)) * 1.2;
        for (int b = 0; b < Bands; b++)
        {
            var fc = LowHz * Math.Pow(ratio, b);
            _mod1[b] = Biquad.BandPass(Dsp.Rate, fc, q);
            _mod2[b] = Biquad.BandPass(Dsp.Rate, fc, q);
            _car1[b] = Biquad.BandPass(Dsp.Rate, fc, q);
            _car2[b] = Biquad.BandPass(Dsp.Rate, fc, q);
            _noiseBand[b] = fc > NoiseAbove;
        }
        _attack = 1f - MathF.Exp(-1f / (Dsp.Rate * 0.004f));
        _release = 1f - MathF.Exp(-1f / (Dsp.Rate * 0.03f));
    }

    public void Reset()
    {
        _tracker.Reset();
        foreach (var f in _mod1.Concat(_mod2).Concat(_car1).Concat(_car2)) f.Reset();
        Array.Clear(_env);
        _presence.Reset();
        _ph1 = _ph2 = _ph3 = 0;
    }

    /// <summary>Dent de scie limitée en bande (PolyBLEP) : pas de sifflement de repliement.</summary>
    private static float Saw(ref double phase, double inc)
    {
        phase += inc;
        if (phase >= 1) phase -= 1;
        var t = phase;
        var y = 2 * t - 1;
        if (t < inc) { var u = t / inc; y -= u + u - u * u - 1; }
        else if (t > 1 - inc) { var u = (t - 1) / inc; y -= u * u + u + u + 1; }
        return (float)y;
    }

    public void Process(float[] buffer, int offset, int count, float amount)
    {
        var key = _settings.ScaleKey;
        var scale = _settings.Scale;
        var glide = 1 - Math.Exp(-1.0 / (Dsp.Rate * 0.015));
        for (int i = 0; i < count; i++)
        {
            var x = buffer[offset + i];
            _tracker.Push(x);
            var f = _tracker.Frequency;
            // Une octave au-dessus de ta voix : timbre de robot chanteur, plus clair et plus lisible que la note réelle.
            if (f > 0) _targetFreq = Music.ToHz(Music.Snap(Music.ToMidi(f), key, scale) + 12);
            _freq += (_targetFreq - _freq) * glide;

            var inc = _freq / Dsp.Rate;
            var carrier = Saw(ref _ph1, inc);
            if (amount > 0.01f)
                carrier += amount * 0.6f * (Saw(ref _ph2, inc * 1.4983) + Saw(ref _ph3, inc * 2));
            var noise = (float)(_rng.NextDouble() * 2 - 1);

            float y = 0;
            for (int b = 0; b < Bands; b++)
            {
                var m = (float)_mod2[b].Process(_mod1[b].Process(x));
                var a = Math.Abs(m);
                _env[b] += (a - _env[b]) * (a > _env[b] ? _attack : _release);
                _env[b] = Dsp.Flush(_env[b]);
                var c = (float)_car2[b].Process(_car1[b].Process(_noiseBand[b] ? noise : carrier));
                y += c * _env[b];
            }
            buffer[offset + i] = (float)_presence.Process(y) * 5f;
        }
    }
}

/// <summary>Chorus : trois copies légèrement retardées et désaccordées (retards modulés de 12 à 30 ms).</summary>
internal sealed class ChorusEffect : IVoiceEffect
{
    private const int Size = 4096;
    private const int Mask = Size - 1;
    private static readonly double[] BaseMs = { 14, 20, 26 };
    private static readonly double[] RateHz = { 0.31, 0.47, 0.73 };
    private const double DepthMs = 3.5;

    private readonly float[] _buf = new float[Size];
    private readonly double[] _lfo = new double[3];
    private int _w;

    public void Reset() { Array.Clear(_buf); _w = 0; Array.Clear(_lfo); _lfo[1] = 2.1; _lfo[2] = 4.2; }

    public ChorusEffect() => Reset();

    public void Process(float[] buffer, int offset, int count, float amount)
    {
        var wet = 0.25f + 0.45f * amount;
        for (int i = 0; i < count; i++)
        {
            var x = buffer[offset + i];
            _buf[_w] = x;
            float sum = 0;
            for (int v = 0; v < 3; v++)
            {
                _lfo[v] += 2 * Math.PI * RateHz[v] / Dsp.Rate;
                if (_lfo[v] > 2 * Math.PI) _lfo[v] -= 2 * Math.PI;
                var d = (BaseMs[v] + DepthMs * Math.Sin(_lfo[v])) * Dsp.Rate / 1000;
                var pos = _w - d;
                var k = (int)Math.Floor(pos);
                var fr = (float)(pos - k);
                sum += _buf[k & Mask] * (1 - fr) + _buf[(k + 1) & Mask] * fr;
            }
            _w = (_w + 1) & Mask;
            buffer[offset + i] = (x + sum * wet / 1.5f) / (1f + wet * 0.5f);
        }
    }
}
