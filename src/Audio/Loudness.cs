namespace Echobox.Audio;

/// <summary>Volume perçu (LUFS intégré, ITU-R BS.1770-4 / EBU R128) et pic d'un extrait.</summary>
public readonly record struct LoudnessInfo(double Lufs, double PeakDb)
{
    /// <summary>Extrait silencieux ou trop court : pas de mesure exploitable.</summary>
    public bool IsSilent => double.IsNegativeInfinity(Lufs) || double.IsNaN(Lufs);

    public static double ToDb(double gain) => gain <= 0 ? double.NegativeInfinity : 20 * Math.Log10(gain);
    public static double FromDb(double db) => Math.Pow(10, db / 20);
}

public static class Loudness
{
    /// <summary>Cibles proposées (LUFS). −18 laisse ta voix au-dessus des sons dans Discord.</summary>
    public static readonly int[] Targets = { -14, -16, -18, -20, -23 };
    public const int DefaultTarget = -18;
    /// <summary>Le pic d'un son normalisé ne dépasse pas cette valeur (dBFS).</summary>
    public const double PeakCeilingDb = -1.0;

    /// <summary>
    /// Mesure le volume perçu des échantillons [from, to) d'un signal entrelacé.
    /// Filtre de pondération K, blocs de 400 ms avec 75 % de recouvrement,
    /// porte absolue à −70 LUFS puis porte relative à −10 LU.
    /// </summary>
    public static LoudnessInfo Measure(float[] samples, int channels, int sampleRate, long from = 0, long to = -1)
    {
        if (to < 0 || to > samples.LongLength) to = samples.LongLength;
        from = Math.Clamp(from - from % channels, 0, to);
        long frames = (to - from) / channels;

        float peak = 0;
        for (long i = from; i < from + frames * channels; i++)
        {
            var a = Math.Abs(samples[i]);
            if (a > peak) peak = a;
        }
        if (frames == 0) return new LoudnessInfo(double.NegativeInfinity, double.NegativeInfinity);

        // Énergie pondérée K par tranche de 100 ms (un bloc = 4 tranches).
        int step = Math.Max(1, sampleRate / 10);
        int steps = (int)(frames / step);
        var stepEnergy = new double[Math.Max(steps, 1)];
        var filters = new KWeighting[channels];
        for (int c = 0; c < channels; c++) filters[c] = new KWeighting(sampleRate);

        long idx = from;
        for (int s = 0; s < steps; s++)
        {
            double sum = 0;
            for (int f = 0; f < step; f++)
            {
                for (int c = 0; c < channels; c++)
                {
                    // BS.1770 : poids 1,0 pour gauche / droite / centre ; surround ignoré ici (≤ 2 canaux en pratique).
                    var y = filters[c].Process(samples[idx++]);
                    sum += y * y;
                }
            }
            stepEnergy[s] = sum / step;
        }

        // Sons plus courts que 400 ms : un seul bloc sur toute la durée.
        var blocks = new List<double>();
        if (steps < 4)
        {
            double sum = 0;
            var short_ = new KWeighting[channels];
            for (int c = 0; c < channels; c++) short_[c] = new KWeighting(sampleRate);
            for (long f = 0; f < frames; f++)
                for (int c = 0; c < channels; c++)
                {
                    var y = short_[c].Process(samples[from + f * channels + c]);
                    sum += y * y;
                }
            blocks.Add(sum / frames);
        }
        else
        {
            for (int b = 0; b + 4 <= steps; b++)
                blocks.Add((stepEnergy[b] + stepEnergy[b + 1] + stepEnergy[b + 2] + stepEnergy[b + 3]) / 4);
        }

        static double L(double energy) => energy <= 0 ? double.NegativeInfinity : -0.691 + 10 * Math.Log10(energy);

        var abs = blocks.Where(e => L(e) > -70).ToList();
        if (abs.Count == 0) return new LoudnessInfo(double.NegativeInfinity, LoudnessInfo.ToDb(peak));
        var relGate = L(abs.Average()) - 10;
        var rel = abs.Where(e => L(e) > relGate).ToList();
        var lufs = L((rel.Count > 0 ? rel : abs).Average());
        return new LoudnessInfo(lufs, LoudnessInfo.ToDb(peak));
    }

    /// <summary>
    /// Gain (linéaire) qui amène l'extrait à la cible, sans que son pic dépasse <see cref="PeakCeilingDb"/>.
    /// <paramref name="peakLimited"/> indique que le pic a empêché d'atteindre la cible.
    /// </summary>
    public static double GainFor(LoudnessInfo m, double targetLufs, double maxGain, out bool peakLimited)
    {
        peakLimited = false;
        if (m.IsSilent) return 1;
        var gainDb = targetLufs - m.Lufs;
        var peakRoomDb = PeakCeilingDb - m.PeakDb;
        if (gainDb > peakRoomDb) { gainDb = peakRoomDb; peakLimited = true; }
        var g = LoudnessInfo.FromDb(gainDb);
        if (g > maxGain) { g = maxGain; peakLimited = true; }
        return g;
    }

    /// <summary>Filtre de pondération K (étage « tête » + passe-haut RLB), coefficients recalculés pour toute fréquence.</summary>
    private sealed class KWeighting
    {
        private readonly Biquad _shelf, _highPass;

        public KWeighting(int rate)
        {
            // Mêmes formules que libebur128 : à 48 kHz elles redonnent exactement les coefficients de la norme.
            double f0 = 1681.974450955533, g = 3.999843853973347, q = 0.7071752369554196;
            double k = Math.Tan(Math.PI * f0 / rate);
            double vh = Math.Pow(10, g / 20), vb = Math.Pow(vh, 0.4996667741545416);
            double a0 = 1 + k / q + k * k;
            _shelf = new Biquad((vh + vb * k / q + k * k) / a0, 2 * (k * k - vh) / a0, (vh - vb * k / q + k * k) / a0,
                                1, 2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);
            f0 = 38.13547087602444; q = 0.5003270373238773;
            k = Math.Tan(Math.PI * f0 / rate);
            a0 = 1 + k / q + k * k;
            _highPass = new Biquad(1, -2, 1, 1, 2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);
        }

        public double Process(double x) => _highPass.Process(_shelf.Process(x));
    }
}

/// <summary>Filtre biquadratique (formules du « Audio EQ Cookbook »).</summary>
public sealed class Biquad
{
    private readonly double _b0, _b1, _b2, _a1, _a2;
    private double _z1, _z2;

    public Biquad(double b0, double b1, double b2, double a0, double a1, double a2)
    {
        _b0 = b0 / a0; _b1 = b1 / a0; _b2 = b2 / a0; _a1 = a1 / a0; _a2 = a2 / a0;
    }

    public static Biquad HighPass(double rate, double f0, double q)
    {
        var w = 2 * Math.PI * f0 / rate;
        var cos = Math.Cos(w);
        var alpha = Math.Sin(w) / (2 * q);
        return new Biquad((1 + cos) / 2, -(1 + cos), (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
    }

    public static Biquad LowPass(double rate, double f0, double q)
    {
        var w = 2 * Math.PI * f0 / rate;
        var cos = Math.Cos(w);
        var alpha = Math.Sin(w) / (2 * q);
        return new Biquad((1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
    }

    /// <summary>Passe-bande à gain unitaire au centre.</summary>
    public static Biquad BandPass(double rate, double f0, double q)
    {
        var w = 2 * Math.PI * f0 / rate;
        var cos = Math.Cos(w);
        var alpha = Math.Sin(w) / (2 * q);
        return new Biquad(alpha, 0, -alpha, 1 + alpha, -2 * cos, 1 - alpha);
    }

    public static Biquad HighShelf(double rate, double f0, double gainDb, double q)
    {
        var a = Math.Pow(10, gainDb / 40);
        var w = 2 * Math.PI * f0 / rate;
        var cos = Math.Cos(w);
        var alpha = Math.Sin(w) / (2 * q);
        var sq = 2 * Math.Sqrt(a) * alpha;
        return new Biquad(
            a * ((a + 1) + (a - 1) * cos + sq),
            -2 * a * ((a - 1) + (a + 1) * cos),
            a * ((a + 1) + (a - 1) * cos - sq),
            (a + 1) - (a - 1) * cos + sq,
            2 * ((a - 1) - (a + 1) * cos),
            (a + 1) - (a - 1) * cos - sq);
    }

    public double Process(double x)
    {
        // Forme directe II transposée.
        var y = _b0 * x + _z1;
        _z1 = _b1 * x - _a1 * y + _z2;
        _z2 = _b2 * x - _a2 * y;
        return y;
    }

    public void Reset() { _z1 = 0; _z2 = 0; }
}
