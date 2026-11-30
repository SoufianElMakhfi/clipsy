using System.Diagnostics;
using System.IO.Pipes;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Clipsy;

/// <summary>
/// Audiogerät → Named Pipe → ffmpeg. Spiel-Sound per WASAPI-Loopback, Mikrofon per WASAPI-Capture.
/// Taktet in Echtzeit und füllt Stille auf (Loopback liefert bei Stille keine Daten),
/// damit Ton und Bild synchron bleiben.
/// </summary>
internal sealed class AudioPump : IDisposable
{
    readonly NamedPipeServerStream pipe;
    readonly WasapiCapture? capture;
    readonly MMDevice? device;
    readonly ByteFifo fifo;
    readonly int rate, blockAlign;
    readonly CancellationTokenSource cts = new();
    long lastDataTicks;
    Thread? thread;
    float volume = 1f;
    readonly string format;

    /// <summary>Lautstärke 0–2 (1 = unverändert). Wirkt sofort, ohne die Aufnahme neu zu starten.</summary>
    public float Volume { get => Volatile.Read(ref volume); set => Volatile.Write(ref volume, Math.Clamp(value, 0f, 2f)); }

    public AudioInput Input { get; }

    /// <param name="deviceId">Geräte-ID; null = nur Stille</param>
    /// <param name="loopback">true = Spiel-Sound (Ausgabegerät), false = Mikrofon</param>
    public AudioPump(string? deviceId, bool loopback)
    {
        var name = "clipsy_audio_" + Guid.NewGuid().ToString("N");
        pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                                         PipeOptions.Asynchronous, 0, 1 << 16);
        string fmt = "f32le";
        int channels = 2;
        rate = 48000;
        blockAlign = 8;
        try
        {
            if (deviceId is null) throw new InvalidOperationException("kein Gerät gefunden");
            using (var en = new MMDeviceEnumerator()) device = en.GetDevice(deviceId);
            capture = loopback ? new WasapiLoopbackCapture(device) : new WasapiCapture(device);
            Log.Write($"{(loopback ? "Spiel-Sound" : "Mikrofon")}: {device.FriendlyName}");
            var wf = capture.WaveFormat;
            rate = wf.SampleRate;
            channels = wf.Channels;
            blockAlign = wf.BlockAlign;
            fmt = wf.BitsPerSample switch
            {
                16 => "s16le",
                24 => "s24le",
                _ => wf.Encoding == WaveFormatEncoding.Pcm ? "s32le" : "f32le",
            };
            capture.DataAvailable += (_, e) =>
            {
                fifo!.Write(e.Buffer, 0, e.BytesRecorded);
                Interlocked.Exchange(ref lastDataTicks, Stopwatch.GetTimestamp());
            };
        }
        catch (Exception ex)
        {
            Log.Write($"Audio ({(loopback ? "Spiel-Sound" : "Mikrofon")}) nicht verfügbar, nehme Stille auf: {ex.Message}");
            capture?.Dispose();
            capture = null;
            rate = 48000; channels = 2; blockAlign = 8; fmt = "f32le";
        }
        fifo = new ByteFifo(rate * blockAlign * 2);
        format = fmt;
        Input = new AudioInput($@"\\.\pipe\{name}", fmt, rate, channels);
    }

    public void Start()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "ClipsyAudio", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    void Run()
    {
        try
        {
            pipe.WaitForConnectionAsync(cts.Token).GetAwaiter().GetResult();
            try { capture?.StartRecording(); }
            catch (Exception ex) { Log.Write($"Audio-Start fehlgeschlagen: {ex.Message}"); }

            var sw = Stopwatch.StartNew();
            long written = 0;
            var buf = new byte[rate * blockAlign];
            while (!cts.IsCancellationRequested)
            {
                Thread.Sleep(10);
                long due = (long)(sw.Elapsed.TotalSeconds * rate) - written;
                if (due <= 0) continue;

                int frames = (int)Math.Min(due, rate);
                int fromFifo = Math.Min(fifo.Count / blockAlign, frames);
                long sinceData = Stopwatch.GetTimestamp() - Interlocked.Read(ref lastDataTicks);
                bool silent = sinceData > Stopwatch.Frequency / 20;   // > 50 ms keine Daten → Stille
                bool behind = due > rate / 10;                        // > 100 ms Rückstand → auffüllen
                int zeros = silent || behind ? frames - fromFifo : 0;

                if (fromFifo > 0)
                {
                    int n = fifo.Read(buf, 0, fromFifo * blockAlign);
                    SampleGain.Apply(buf, n, format, Volume);
                    pipe.Write(buf, 0, n);
                }
                if (zeros > 0)
                {
                    Array.Clear(buf, 0, zeros * blockAlign);
                    pipe.Write(buf, 0, zeros * blockAlign);
                }
                written += fromFifo + zeros;

                // Drift-Schutz: nie mehr als 200 ms puffern
                int left = fifo.Count / blockAlign;
                if (left > rate / 5) fifo.Discard((left - rate / 20) * blockAlign);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }               // ffmpeg beendet → Pipe zu
        catch (ObjectDisposedException) { }
        catch (Exception ex) { Log.Write($"Audio-Fehler: {ex.Message}"); }
    }

    public void Dispose()
    {
        cts.Cancel();
        try { capture?.StopRecording(); } catch { }
        try { capture?.Dispose(); } catch { }
        try { device?.Dispose(); } catch { }
        try { pipe.Dispose(); } catch { }
        thread?.Join(1000);
    }
}

/// <summary>Lautstärke direkt auf rohe PCM-Samples anwenden (mit Begrenzung statt Übersteuern-Überlauf).</summary>
public static class SampleGain
{
    public static void Apply(byte[] buf, int length, string format, float gain)
    {
        if (Math.Abs(gain - 1f) < 0.001f) return;
        var span = buf.AsSpan(0, length);
        switch (format)
        {
            case "f32le":
                var f = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(span);
                for (int i = 0; i < f.Length; i++) f[i] = Math.Clamp(f[i] * gain, -1f, 1f);
                break;
            case "s16le":
                var s16 = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(span);
                for (int i = 0; i < s16.Length; i++) s16[i] = (short)Math.Clamp(s16[i] * gain, short.MinValue, short.MaxValue);
                break;
            case "s32le":
                var s32 = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(span);
                for (int i = 0; i < s32.Length; i++) s32[i] = (int)Math.Clamp(s32[i] * (double)gain, int.MinValue, int.MaxValue);
                break;
            case "s24le":
                for (int i = 0; i + 2 < length; i += 3)
                {
                    int v = (buf[i] | buf[i + 1] << 8 | (sbyte)buf[i + 2] << 16);
                    v = (int)Math.Clamp(v * gain, -8388608f, 8388607f);
                    buf[i] = (byte)v; buf[i + 1] = (byte)(v >> 8); buf[i + 2] = (byte)(v >> 16);
                }
                break;
        }
    }
}

/// <summary>Thread-sicherer Ringpuffer für Bytes; bei Überlauf fliegen die ältesten Daten raus.</summary>
public sealed class ByteFifo(int capacity)
{
    readonly byte[] buf = new byte[capacity];
    readonly object gate = new();
    int head, count;

    public int Count { get { lock (gate) return count; } }

    public void Write(byte[] src, int offset, int length)
    {
        lock (gate)
        {
            if (length > buf.Length) { offset += length - buf.Length; length = buf.Length; }
            int overflow = count + length - buf.Length;
            if (overflow > 0) { head = (head + overflow) % buf.Length; count -= overflow; }
            int tail = (head + count) % buf.Length;
            int first = Math.Min(length, buf.Length - tail);
            Buffer.BlockCopy(src, offset, buf, tail, first);
            Buffer.BlockCopy(src, offset + first, buf, 0, length - first);
            count += length;
        }
    }

    public int Read(byte[] dst, int offset, int length)
    {
        lock (gate)
        {
            length = Math.Min(length, count);
            int first = Math.Min(length, buf.Length - head);
            Buffer.BlockCopy(buf, head, dst, offset, first);
            Buffer.BlockCopy(buf, 0, dst, offset + first, length - first);
            head = (head + length) % buf.Length;
            count -= length;
            return length;
        }
    }

    public void Discard(int length)
    {
        lock (gate)
        {
            length = Math.Min(length, count);
            head = (head + length) % buf.Length;
            count -= length;
        }
    }
}
