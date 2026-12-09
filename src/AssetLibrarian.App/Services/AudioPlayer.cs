using NAudio.Vorbis;
using NAudio.Wave;

namespace AssetLibrarian.App.Services;

/// <summary>
/// Plays sound previews: WAV, AIFF and OGG everywhere the decoder runs; MP3, FLAC and M4A through Windows' own
/// Media Foundation decoders. Playback itself uses NAudio's WaveOut, so it works on Windows only.
/// </summary>
public sealed class AudioPlayer : IDisposable
{
    private WaveOutEvent? _out;
    private WaveStream? _reader;

    public bool IsSupported => OperatingSystem.IsWindows();
    public event Action? Stopped;

    /// <summary>How long the playing sound is, and how far in it is.</summary>
    public TimeSpan Length => _reader?.TotalTime ?? TimeSpan.Zero;
    public TimeSpan Position => _reader?.CurrentTime ?? TimeSpan.Zero;

    /// <summary>A decoder for the file, or null when this kind of sound can't be read on this computer.</summary>
    public static WaveStream? Open(string path)
    {
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".wav": return new WaveFileReader(path);
            case ".aif": case ".aiff": return new AiffFileReader(path);
            case ".ogg": return new VorbisWaveReader(path);
            case ".mp3": case ".flac": case ".m4a":
                return OperatingSystem.IsWindows() ? new MediaFoundationReader(path) : null;
            default: return null;
        }
    }

    public void Play(string path)
    {
        Stop();
        if (!IsSupported) return;
        _reader = Open(path) ?? throw new NotSupportedException("this kind of sound file can't be played here");
        _out = new WaveOutEvent();
        // Going through a sample provider handles 8/16/24/32-bit and float files alike.
        _out.Init(_reader.ToSampleProvider());
        _out.PlaybackStopped += (_, _) => Stopped?.Invoke();
        _out.Play();
    }

    public void Stop()
    {
        _out?.Stop();
        _out?.Dispose(); _out = null;
        _reader?.Dispose(); _reader = null;
    }

    public void Dispose() => Stop();

    /// <summary>
    /// Waveform peaks and facts ("0:03.2 · 48 kHz · stereo") for any sound the decoder can read. WAV uses the fast reader
    /// that only samples slices; other formats are decoded in full (fine for sound effects, a moment for long music).
    /// </summary>
    public static (float[]? Peaks, string? Facts) Describe(string path, int columns)
    {
        try
        {
            using var r = Open(path);
            if (r == null) return (null, null);
            var fmt = r.WaveFormat;
            var facts = $"{Time(r.TotalTime)} · {fmt.SampleRate / 1000.0:0.#} kHz · " +
                        (fmt.Channels switch { 1 => "mono", 2 => "stereo", var c => $"{c} channels" }) +
                        (fmt.Encoding == WaveFormatEncoding.Pcm ? $" · {fmt.BitsPerSample}-bit" : "");
            float[]? peaks = Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase) ? Core.Preview.Waveform.Peaks(path, columns) : null;
            if (peaks == null)
            {
                var sp = r.ToSampleProvider();
                long total = Math.Max(1, (long)(r.TotalTime.TotalSeconds * fmt.SampleRate * fmt.Channels));
                peaks = new float[columns];
                var buf = new float[16384];
                long done = 0; int n;
                while ((n = sp.Read(buf, 0, buf.Length)) > 0)
                {
                    for (int i = 0; i < n; i++)
                    {
                        int c = (int)Math.Min(columns - 1, (done + i) * columns / total);
                        var v = Math.Abs(buf[i]);
                        if (v > peaks[c]) peaks[c] = v;
                    }
                    done += n;
                }
            }
            return (peaks, facts);
        }
        catch (Exception) { return (null, null); }
    }

    public static string Time(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds / 100}";
}
