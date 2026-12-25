using System.Text;
using Bortle.Core;

namespace Bortle.Tests;

public sealed class PlayerTests : IDisposable
{
    sealed class FakeConverter(TestFiles files) : IAudioConverter
    {
        public int Conversions;
        public void ToMp3(string source, string target, int kbps, CancellationToken ct)
        {
            Conversions++;
            File.Copy(files.Mp3("converted.mp3"), target);
        }
        public byte[]? SmallJpeg(byte[] image, int maxSize) => [0xFF, 0xD8, 0xFF, 0xD9];
    }

    readonly TestFiles files = new();
    readonly FakeConverter converter;
    readonly PlayerProfile profile = new();
    readonly PlayerManifest manifest = new();
    readonly FolderStorage storage;
    readonly Library lib;

    public PlayerTests()
    {
        converter = new(files);
        storage = new FolderStorage(files.Dir("player"));
        lib = files.NewLibrary("lib");
    }

    public void Dispose() => files.Dispose();
    PlayerSync Sync() => new(storage, profile, manifest, converter);
    string OnPlayer(string path) => Path.Combine(storage.Root, path);

    Track Wav(string title, int number)
    {
        var t = lib.Import(files.Wav(title + ".wav"));
        t.Title = title; t.Artist = "Band"; t.Album = "Record"; t.TrackNumber = number;
        return t;
    }

    [Fact]
    public void ConvertsEverythingToMp3ButNeverReencodesMp3()
    {
        var mp3 = lib.Import(files.Mp3("x.mp3", "Jóga", "Björk", "Homogenic", 2));
        var result = Sync().Copy([Wav("Wave", 1), mp3], null, null, default);
        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Copied);
        Assert.Equal(1, converter.Conversions);
        Assert.Equal(["Music/Band/Record/01 Wave.mp3", "Music/Bjork/Homogenic/02 Joga.mp3"], storage.AudioFiles().Order());
    }

    [Fact]
    public void WritesTagsOldPlayersCanRead()
    {
        var t = lib.Import(files.Mp3("x.mp3", "Jóga", "Björk", "Homogenic", 2));
        Tags.WriteArtwork(t.Path, [0xFF, 0xD8, 0xFF, 0xD9]);
        Sync().Copy([t], null, null, default);
        var bytes = File.ReadAllBytes(OnPlayer("Music/Bjork/Homogenic/02 Joga.mp3"));
        Assert.Equal("ID3"u8.ToArray(), bytes[..3]);
        Assert.Equal(3, bytes[3]);
        Assert.Equal("TAG", Encoding.ASCII.GetString(bytes[^128..^125]));
        Assert.True(bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes("Björk")) > 0);
        Assert.True(bytes.AsSpan().IndexOf("APIC"u8) > 0);
        var back = Tags.Read(OnPlayer("Music/Bjork/Homogenic/02 Joga.mp3"));
        Assert.Equal(("Jóga", "Björk", 2), (back.Title, back.Artist, back.TrackNumber));
    }

    [Fact]
    public void SecondSyncCopiesNothingUntilSomethingChanges()
    {
        var t = lib.Import(files.Mp3("x.mp3", "One", "Band", "Record", 1));
        Sync().Copy([t], null, null, default);
        Assert.Equal(1, Sync().Copy([t], null, null, default).Skipped);
        t.Title = "Uno";
        lib.Update(t);
        Assert.Equal(1, Sync().Copy([t], null, null, default).Copied);
        Assert.Equal(["Music/Band/Record/01 Uno.mp3"], storage.AudioFiles());
    }

    [Fact]
    public void MirrorRemovesOnlyWhatBortleAdded()
    {
        var a = lib.Import(files.Mp3("a.mp3", "A", "Band", "Record", 1));
        var b = lib.Import(files.Mp3("b.mp3", "B", "Band", "Record", 2));
        files.Mp3("player/Music/Band/Record/mine.mp3");
        Sync().Mirror([a, b], null, null, default);
        Assert.Equal(1, Sync().Mirror([b], null, null, default).Removed);
        Assert.Equal(["Music/Band/Record/02 B.mp3", "Music/Band/Record/mine.mp3"], storage.AudioFiles().Order());
    }

    [Fact]
    public void NeverOverwritesFilesAlreadyOnThePlayer()
    {
        var theirs = files.Mp3("player/Music/Band/Record/01 A.mp3", 3);
        var size = new FileInfo(theirs).Length;
        Sync().Copy([lib.Import(files.Mp3("a.mp3", "A", "Band", "Record", 1))], null, null, default);
        Assert.Equal(size, new FileInfo(theirs).Length);
        Assert.True(File.Exists(OnPlayer("Music/Band/Record/01 A (2).mp3")));
    }

    [Fact]
    public void OneBadSongDoesNotStopTheRest()
    {
        var a = lib.Import(files.Mp3("a.mp3", "A", "Band", "Record", 1));
        var b = lib.Import(files.Mp3("b.mp3", "B", "Band", "Record", 2));
        File.Delete(a.Path);
        var r = Sync().Copy([a, b], null, null, default);
        Assert.Single(r.Errors);
        Assert.Equal(1, r.Copied);
    }

    [Fact]
    public void WritesRelativePlaylists()
    {
        var t = lib.Import(files.Mp3("a.mp3", "A", "Band", "Record", 1));
        var sync = Sync();
        sync.Copy([t], null, null, default);
        sync.WritePlaylists([("Mix", [t])], default);
        Assert.Equal("Band\\Record\\01 A.mp3\r\n", File.ReadAllText(OnPlayer("Music/Mix.m3u")));
    }

    [Fact]
    public void FixPlayOrderKeepsEveryFileAndRecovers()
    {
        foreach (var n in new[] { "10 J", "2 B", "1 A" }) files.Mp3($"player/Music/X/{n}.mp3", 2);
        files.Mp3("player/Music/X.sorting/3 C.mp3", 2);
        storage.FixPlayOrder("Music");
        Assert.Equal(["1 A.mp3", "10 J.mp3", "2 B.mp3", "3 C.mp3"],
            Directory.GetFiles(OnPlayer("Music/X")).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal));
        Assert.Equal(["X"], Directory.GetDirectories(OnPlayer("Music")).Select(d => Path.GetFileName(d)));
    }

    [Fact]
    public void RefusesPathsOutsideThePlayer() =>
        Assert.Throws<IOException>(() => storage.Exists("../library.json"));
}
