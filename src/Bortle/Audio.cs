using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Bortle.Core;
using Concentus;
using Concentus.Oggfile;
using NAudio.Lame;
using NAudio.MediaFoundation;
using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Bortle;

/// <summary>Opens any supported audio file for reading.</summary>
static class AudioReader
{
    public static WaveStream Open(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        try
        {
            switch (ext)
            {
                case ".ogg" or ".oga": return new VorbisWaveReader(path);
                case ".opus": return new OpusReader(path);
                case ".aif" or ".aiff": return new AiffFileReader(path);
            }
        }
        catch (Exception e) when (e is not (FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException))
        { /* mislabelled: let Windows try */ }
        try { return new MediaFoundationReader(path); }
        catch (Exception e) when (e is COMException or DllNotFoundException or InvalidOperationException)
        {
            // Media Foundation is missing from "N" editions and is picky about damaged files.
            try
            {
                if (ext == ".mp3") return new Mp3FileReader(path);
                if (ext == ".wav") return new WaveFileReader(path);
            }
            catch (Exception) { /* report the clearer error below */ }
            throw new InvalidDataException(e is DllNotFoundException
                ? "Windows is missing its media features. Install the Media Feature Pack from Settings > Apps > Optional features."
                : "This file cannot be played. It may be damaged or copy-protected.", e);
        }
    }

    /// <summary>The same audio reduced to at most two channels.</summary>
    public static ISampleProvider Stereo(WaveStream reader)
    {
        var s = reader.ToSampleProvider();
        return s.WaveFormat.Channels <= 2 ? s : new DownmixProvider(s);
    }
}

/// <summary>Mixes surround sound down to stereo. Assumes the usual FL FR FC LFE … channel order.</summary>
sealed class DownmixProvider(ISampleProvider source) : ISampleProvider
{
    readonly int channels = source.WaveFormat.Channels;
    float[] buffer = [];
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);

    public int Read(float[] output, int offset, int count)
    {
        var frames = count / 2;
        if (buffer.Length < frames * channels) buffer = new float[frames * channels];
        var got = source.Read(buffer, 0, frames * channels) / channels;
        for (var i = 0; i < got; i++)
        {
            var f = buffer.AsSpan(i * channels, channels);
            float l = f[0], r = f[1];
            for (var c = 2; c < channels; c++)
            {
                if (c == 2 && channels != 4) { l += f[c] * 0.7f; r += f[c] * 0.7f; }
                else if (c == 3 && channels >= 6) continue; // low-frequency channel
                else if (c % 2 == 0) l += f[c] * 0.5f;
                else r += f[c] * 0.5f;
            }
            output[offset + i * 2] = Math.Clamp(l * 0.6f, -1, 1);
            output[offset + i * 2 + 1] = Math.Clamp(r * 0.6f, -1, 1);
        }
        return got * 2;
    }
}

sealed class OpusReader : WaveStream
{
    readonly FileStream file;
    readonly OpusOggReadStream opus;
    byte[] pending = [];
    int used;
    long position;

    public OpusReader(string path)
    {
        file = File.OpenRead(path);
        opus = new OpusOggReadStream(OpusCodecFactory.CreateDecoder(48000, 2), file);
        if (!opus.HasNextPacket && opus.LastError != null)
        {
            file.Dispose();
            throw new InvalidDataException(opus.LastError);
        }
        Length = (long)(opus.TotalTime.TotalSeconds * WaveFormat.AverageBytesPerSecond) / 4 * 4;
    }

    public override WaveFormat WaveFormat { get; } = new(48000, 16, 2);
    public override long Length { get; }

    public override long Position
    {
        get => position;
        set
        {
            position = Math.Clamp(value, 0, Length) / 4 * 4;
            opus.SeekTo(TimeSpan.FromSeconds((double)position / WaveFormat.AverageBytesPerSecond));
            used = pending.Length;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var total = 0;
        while (total < count)
        {
            if (used == pending.Length)
            {
                if (!opus.HasNextPacket) break;
                var samples = opus.DecodeNextPacket();
                if (samples == null) continue; // a header or damaged packet
                pending = MemoryMarshal.AsBytes<short>(samples).ToArray();
                used = 0;
            }
            var n = Math.Min(count - total, pending.Length - used);
            Buffer.BlockCopy(pending, used, buffer, offset + total, n);
            used += n;
            total += n;
        }
        position += total;
        return total;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) file.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Plays one song at a time. Use from the UI thread; events arrive there too.</summary>
sealed class AudioPlayer : IDisposable
{
    WaveOutEvent? output;
    WaveStream? reader;
    VolumeSampleProvider? volumeStage;
    float volume = 0.8f;

    public event Action? Ended;
    public event Action<string>? Failed;

    public bool IsLoaded => reader != null;
    public bool IsPlaying => output?.PlaybackState == PlaybackState.Playing;
    public TimeSpan Length => reader?.TotalTime ?? TimeSpan.Zero;

    public TimeSpan Position
    {
        get => reader?.CurrentTime ?? TimeSpan.Zero;
        set
        {
            if (reader == null) return;
            var max = reader.TotalTime - TimeSpan.FromMilliseconds(200);
            reader.CurrentTime = value < TimeSpan.Zero ? TimeSpan.Zero : value > max && max > TimeSpan.Zero ? max : value;
        }
    }

    /// <summary>0 to 1.</summary>
    public float Volume
    {
        get => volume;
        set
        {
            volume = Math.Clamp(value, 0, 1);
            // Squared, because loudness is not perceived linearly.
            if (volumeStage != null) volumeStage.Volume = volume * volume;
        }
    }

    public void Play(string path, TimeSpan start = default, bool paused = false)
    {
        Stop();
        try
        {
            reader = AudioReader.Open(path);
            if (start > TimeSpan.Zero) Position = start;
            volumeStage = new VolumeSampleProvider(AudioReader.Stereo(reader)) { Volume = volume * volume };
            var o = output = new WaveOutEvent { DesiredLatency = 200 };
            o.PlaybackStopped += (_, e) =>
            {
                if (output != o) return; // superseded by another song
                if (e.Exception != null) { Stop(); Failed?.Invoke(e.Exception.Message); }
                else Ended?.Invoke();
            };
            o.Init(volumeStage);
            if (!paused) o.Play();
        }
        catch (Exception e)
        {
            Stop();
            Failed?.Invoke(e is NAudio.MmException ? "No sound device is available." : e.Message);
        }
    }

    public void Pause() => output?.Pause();
    public void Resume() => output?.Play();

    public void Stop()
    {
        var (o, r) = (output, reader);
        output = null; reader = null; volumeStage = null;
        o?.Dispose();
        r?.Dispose();
    }

    public void Dispose() => Stop();
}

sealed class AudioConverter : IAudioConverter
{
    public void ToMp3(string source, string target, int kbps, CancellationToken ct)
    {
        using var reader = AudioReader.Open(source);
        var audio = AudioReader.Stereo(reader);
        // Every MP3 player handles these two rates; others are not a safe bet.
        if (audio.WaveFormat.SampleRate is not (44100 or 48000)) audio = new WdlResamplingSampleProvider(audio, 44100);
        var pcm = audio.ToWaveProvider16();
        using var writer = new LameMP3FileWriter(target, pcm.WaveFormat, kbps);
        var buffer = new byte[pcm.WaveFormat.AverageBytesPerSecond];
        long total = 0;
        int n;
        while ((n = pcm.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            writer.Write(buffer, 0, n);
            total += n;
        }
        if (total == 0) throw new InvalidDataException("The file contains no audio that can be converted.");
    }

    public byte[]? SmallJpeg(byte[] image, int maxSize)
    {
        try
        {
            using var small = Artwork.Fit(image, maxSize, Color.White);
            using var ms = new MemoryStream();
            using var quality = new EncoderParameters(1);
            quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L);
            small.Save(ms, ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid), quality);
            return ms.ToArray();
        }
        catch (Exception e) when (Artwork.IsImageError(e)) { return null; }
    }
}

static class Artwork
{
    // GDI+ reports unreadable images as any of these.
    public static bool IsImageError(Exception e) => e is ArgumentException or ExternalException or OutOfMemoryException;

    public static Bitmap Fit(byte[] image, int maxSize, Color background)
    {
        using var ms = new MemoryStream(image);
        using var full = Image.FromStream(ms);
        var scale = Math.Min(1.0, (double)maxSize / Math.Max(full.Width, full.Height));
        var size = new Size(Math.Max(1, (int)(full.Width * scale)), Math.Max(1, (int)(full.Height * scale)));
        var result = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(result);
        g.Clear(background);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(full, new Rectangle(Point.Empty, size));
        return result;
    }

    /// <summary>A square picture for grids, with a drawn placeholder when there is no artwork.</summary>
    public static Bitmap Square(byte[]? image, int size)
    {
        var result = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (image != null)
        {
            try
            {
                using var art = Fit(image, size, Color.White);
                g.Clear(Color.White);
                g.DrawImage(art, (size - art.Width) / 2, (size - art.Height) / 2, art.Width, art.Height);
                g.DrawRectangle(Pens.LightGray, 0, 0, size - 1, size - 1);
                return result;
            }
            catch (Exception e) when (IsImageError(e)) { }
        }
        g.Clear(Color.FromArgb(232, 236, 241));
        g.DrawRectangle(Pens.LightGray, 0, 0, size - 1, size - 1);
        using var brush = new SolidBrush(Color.FromArgb(160, 172, 186));
        using var pen = new Pen(brush, size * 0.045f);
        float u = size / 16f;
        g.FillEllipse(brush, 4.2f * u, 10 * u, 3 * u, 2.4f * u);
        g.FillEllipse(brush, 9.2f * u, 9 * u, 3 * u, 2.4f * u);
        g.DrawLine(pen, 6.9f * u, 11 * u, 6.9f * u, 4.6f * u);
        g.DrawLine(pen, 11.9f * u, 10 * u, 11.9f * u, 3.6f * u);
        g.FillPolygon(brush, new PointF[] { new(6.55f * u, 4.4f * u), new(12.25f * u, 3.3f * u), new(12.25f * u, 5.2f * u), new(6.55f * u, 6.3f * u) });
        return result;
    }
}
