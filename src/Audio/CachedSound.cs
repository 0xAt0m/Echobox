using NAudio.Wave;

namespace Echobox.Audio;

/// <summary>Son décodé une fois pour toutes en mémoire (float 32 bits), pour un départ instantané.</summary>
public sealed class CachedSound
{
    public float[] Samples { get; }
    public WaveFormat Format { get; }

    public CachedSound(string path)
    {
        // AudioFileReader lit WAV, MP3, AIFF, et via Media Foundation : M4A/AAC, WMA, FLAC…
        using var reader = new AudioFileReader(path);
        Format = reader.WaveFormat;
        var samples = new List<float>((int)Math.Min(reader.Length / 4, int.MaxValue));
        var buffer = new float[Format.SampleRate * Format.Channels];
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
            samples.AddRange(new ArraySegment<float>(buffer, 0, read));
        Samples = samples.ToArray();
    }

    /// <summary>Volume perçu et pic de la partie [début, fin] du son, à 100 %.</summary>
    public LoudnessInfo MeasureLoudness(int startMs, int? endMs)
    {
        var ch = Format.Channels;
        long ToSample(int ms) => (long)ms * Format.SampleRate / 1000 * ch;
        var total = Samples.LongLength;
        var from = Math.Clamp(ToSample(startMs), 0, total);
        var to = endMs is int e ? Math.Clamp(ToSample(e), from, total) : total;
        return Loudness.Measure(Samples, ch, Format.SampleRate, from, to);
    }
}

/// <summary>Réglages de lecture d'un son (non destructifs : le fichier n'est jamais modifié).</summary>
public readonly record struct PlaybackOptions(float Gain, int StartMs, int? EndMs)
{
    public static readonly PlaybackOptions Default = new(1f, 0, null);
    public static PlaybackOptions From(SoundItem s) => new(s.Volume, s.TrimStartMs, s.TrimEndMs);
}

/// <summary>Une lecture d'un CachedSound. Plusieurs lectures peuvent partager le même son.</summary>
public sealed class CachedSoundSampleProvider : ISampleProvider
{
    private readonly CachedSound _sound;
    private readonly float _gain;
    private readonly long _start;
    private readonly long _end;
    private readonly long _fadeSamples;
    private readonly bool _fadeIn;
    private readonly bool _fadeOut;
    private long _position;
    private volatile bool _stopped;

    public CachedSoundSampleProvider(CachedSound sound) : this(sound, PlaybackOptions.Default) { }

    public CachedSoundSampleProvider(CachedSound sound, PlaybackOptions options)
    {
        _sound = sound;
        _gain = Math.Max(0f, options.Gain);
        var ch = sound.Format.Channels;
        long ToSample(int ms) => (long)ms * sound.Format.SampleRate / 1000 * ch;
        var total = sound.Samples.LongLength;
        _start = Math.Clamp(ToSample(options.StartMs), 0, total);
        _end = options.EndMs is int e ? Math.Clamp(ToSample(e), _start, total) : total;
        _position = _start;
        // Petits fondus (5 ms) aux points de coupe pour éviter un « clic ».
        _fadeSamples = (long)(sound.Format.SampleRate * 0.005) * ch;
        _fadeIn = _start > 0;
        _fadeOut = _end < total;
    }

    public WaveFormat WaveFormat => _sound.Format;

    /// <summary>Arrête la lecture : le mélangeur retire la source au prochain bloc.</summary>
    public void Stop() => _stopped = true;

    /// <summary>Lecture terminée (fin atteinte ou arrêtée).</summary>
    public bool Finished => _stopped || Interlocked.Read(ref _position) >= _end;

    public int Read(float[] buffer, int offset, int count)
    {
        if (_stopped) return 0;
        var n = (int)Math.Min(_end - _position, count);
        if (n <= 0) return 0;
        var src = _sound.Samples;
        for (int i = 0; i < n; i++)
        {
            var pos = _position + i;
            var g = _gain;
            if (_fadeIn && pos - _start < _fadeSamples) g *= (float)(pos - _start) / _fadeSamples;
            if (_fadeOut && _end - pos < _fadeSamples) g *= (float)(_end - pos) / _fadeSamples;
            buffer[offset + i] = src[pos] * g;
        }
        Interlocked.Add(ref _position, n);
        return n;
    }
}
