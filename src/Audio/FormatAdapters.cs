using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Echobox.Audio;

public static class FormatAdapters
{
    /// <summary>Convertit n'importe quelle source float en stéréo à la fréquence voulue.</summary>
    public static ISampleProvider ToStereo(ISampleProvider source, int sampleRate)
    {
        ISampleProvider s = source.WaveFormat.Channels switch
        {
            1 => new MonoToStereoSampleProvider(source),
            2 => source,
            _ => new FirstTwoChannelsSampleProvider(source)
        };
        if (s.WaveFormat.SampleRate != sampleRate)
            s = new WdlResamplingSampleProvider(s, sampleRate);
        return s;
    }
}

/// <summary>Garde les deux premiers canaux d'une source multicanal.</summary>
public sealed class FirstTwoChannelsSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly int _channels;
    private float[] _buffer = Array.Empty<float>();

    public FirstTwoChannelsSampleProvider(ISampleProvider source)
    {
        _source = source;
        _channels = source.WaveFormat.Channels;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(float[] buffer, int offset, int count)
    {
        var frames = count / 2;
        var needed = frames * _channels;
        if (_buffer.Length < needed) _buffer = new float[needed];
        var read = _source.Read(_buffer, 0, needed);
        var framesRead = read / _channels;
        for (int f = 0; f < framesRead; f++)
        {
            buffer[offset + f * 2] = _buffer[f * _channels];
            buffer[offset + f * 2 + 1] = _buffer[f * _channels + 1];
        }
        return framesRead * 2;
    }
}
