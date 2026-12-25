using Bortle.Core;

namespace Bortle.Tests;

/// <summary>A temporary folder with helpers for making small but valid audio files.</summary>
public sealed class TestFiles : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("bortle-test").FullName;
    public string Dir(string name) => Directory.CreateDirectory(Path.Combine(Root, name)).FullName;

    /// <summary>Silent MPEG-1 Layer III frames, 128 kbps at 44.1 kHz.</summary>
    public string Mp3(string name, int frames = 100)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var s = File.Create(path);
        var frame = new byte[417];
        frame[0] = 0xFF; frame[1] = 0xFB; frame[2] = 0x90; frame[3] = 0x64;
        for (var i = 0; i < frames; i++) s.Write(frame);
        return path;
    }

    public string Mp3(string name, string title, string artist, string album, int number, int frames = 100)
    {
        var path = Mp3(name, frames);
        Tags.Write(new Track { Path = path, Title = title, Artist = artist, Album = album, TrackNumber = number });
        return path;
    }

    public string Wav(string name)
    {
        var path = Path.Combine(Root, name);
        using var w = new BinaryWriter(File.Create(path));
        const int n = 44100 * 2;
        w.Write("RIFF"u8); w.Write(36 + n); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(44100); w.Write(88200); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(n); w.Write(new byte[n]);
        return path;
    }

    public Library NewLibrary(string name, Settings? s = null)
    {
        s ??= new Settings();
        if (s.MusicFolder.Length == 0) s.MusicFolder = Dir(name + "/Music");
        return new Library(Path.Combine(Dir(name), "library.json"), s);
    }

    public void Dispose() => Directory.Delete(Root, true);
}
