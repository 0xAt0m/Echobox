using System.IO;
using System.IO.Pipes;
using System.Threading.Channels;
using NAudio.Wave;

namespace Echobox.Audio;

/// <summary>
/// Publie pour Clipo un flux audio dans un tube nommé (protocole version 1, voir README).
/// Deux instances : \\.\pipe\SoundboardW11.Clipo, le mélange « sons seuls » (sans la voix),
/// et \\.\pipe\Echobox.Voice, ta voix seule après réduction de bruit (sans les sons).
/// Un seul client par tube, reconnexion automatique. Vit pendant toute la durée de l'application, indépendamment
/// du moteur audio (qui est relancé à chaque changement de périphérique).
/// </summary>
public sealed class ClipoStream : IDisposable
{
    public const string PipeName = "SoundboardW11.Clipo";
    /// <summary>Ta voix traitée (passe-haut, RNNoise, expandeur, porte, volume « Ma voix »), sans les sons.</summary>
    public const string VoicePipeName = "Echobox.Voice";
    public const ushort ProtocolVersion = 1;
    private const ushort FormatFloat32 = 1;

    // ~64 blocs de 10 à 20 ms. Au-delà, les plus anciens sont jetés : Clipo comble par du silence.
    private readonly Channel<float[]> _queue = Channel.CreateBounded<float[]>(
        new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private volatile bool _connected;
    private volatile int _rate;          // 0 = pas de format (micro virtuel inactif)
    private volatile int _channels = 2;
    private int _formatVersion;

    private readonly string _pipeName;

    public ClipoStream(string pipeName = PipeName)
    {
        _pipeName = pipeName;
        _loop = Task.Run(RunAsync);
    }

    /// <summary>Clipo est connecté et reçoit les sons.</summary>
    public bool Connected => _connected;

    /// <summary>
    /// Annonce le format du chemin « micro virtuel ». Un changement ferme la connexion en cours :
    /// Clipo se reconnecte et relit un nouvel en-tête. 0 = plus rien à publier.
    /// </summary>
    public void SetFormat(int sampleRate, int channels)
    {
        if (sampleRate == _rate && channels == _channels) return;
        _rate = sampleRate;
        _channels = channels;
        Interlocked.Increment(ref _formatVersion);
    }

    /// <summary>Appelé depuis le fil audio : copie et rend la main, ne bloque jamais.</summary>
    public void Push(float[] buffer, int offset, int count)
    {
        if (!_connected || count <= 0) return;
        var copy = new float[count];
        Array.Copy(buffer, offset, copy, 0, count);
        _queue.Writer.TryWrite(copy);
    }

    private async Task RunAsync()
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (_rate == 0) { await Task.Delay(500, token); continue; }

                using var server = new NamedPipeServerStream(_pipeName, PipeDirection.Out, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token);

                // Le format a pu disparaître pendant l'attente : on ne publie pas d'en-tête invalide.
                int version = Volatile.Read(ref _formatVersion);
                int rate = _rate, channels = _channels;
                if (rate == 0) continue;

                while (_queue.Reader.TryRead(out _)) { } // pas de vieux son
                await server.WriteAsync(Header(rate, channels), token);
                await server.FlushAsync(token);
                _connected = true;

                while (!token.IsCancellationRequested && version == Volatile.Read(ref _formatVersion))
                {
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                    wait.CancelAfter(250); // vérifie régulièrement un changement de format
                    float[] block;
                    try { block = await _queue.Reader.ReadAsync(wait.Token); }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { continue; }

                    var bytes = new byte[block.Length * sizeof(float)];
                    Buffer.BlockCopy(block, 0, bytes, 0, bytes.Length);
                    await server.WriteAsync(bytes, token);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException)
            {
                // Clipo fermé ou tube occupé : on attend un peu puis on recrée le serveur.
                _connected = false;
                await SafeDelay(200, token);
            }
            catch (UnauthorizedAccessException)
            {
                _connected = false;
                await SafeDelay(2000, token);
            }
            finally { _connected = false; }
        }
    }

    private static async Task SafeDelay(int ms, CancellationToken token)
    {
        try { await Task.Delay(ms, token); } catch (OperationCanceledException) { }
    }

    /// <summary>En-tête de 16 octets, petit-boutiste : SBCL, version, canaux, fréquence, format, réservé.</summary>
    public static byte[] Header(int rate, int channels)
    {
        var h = new byte[16];
        "SBCL"u8.CopyTo(h);
        BitConverter.TryWriteBytes(h.AsSpan(4), ProtocolVersion);
        BitConverter.TryWriteBytes(h.AsSpan(6), (ushort)channels);
        BitConverter.TryWriteBytes(h.AsSpan(8), rate);
        BitConverter.TryWriteBytes(h.AsSpan(12), FormatFloat32);
        return h; // octets 14-15 : 0
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop.Wait(1000); } catch { }
        _cts.Dispose();
    }
}

/// <summary>Laisse passer le signal tel quel et en envoie une copie à Clipo.</summary>
public sealed class ClipoTapSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly ClipoStream _out;

    public ClipoTapSampleProvider(ISampleProvider source, ClipoStream output)
    {
        _source = source;
        _out = output;
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        int n = _source.Read(buffer, offset, count);
        _out.Push(buffer, offset, n);
        return n;
    }
}
