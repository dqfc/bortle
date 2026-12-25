using Bortle.Core;

namespace Bortle.Tests;

public sealed class LibraryTests : IDisposable
{
    readonly TestFiles files = new();
    public void Dispose() => files.Dispose();

    [Theory]
    [InlineData("AC/DC: Live?", "AC_DC_ Live_")]
    [InlineData("Wait...", "Wait")]
    [InlineData("con", "_con")]
    [InlineData("..", "_")]
    [InlineData("Björk", "Björk")]
    public void CleansNames(string input, string expected) => Assert.Equal(expected, Names.Clean(input));

    [Theory]
    [InlineData("Björk – Jóga", "Bjork - Joga")]
    [InlineData("Don’t Stop…", "Don't Stop")]
    [InlineData("Кино", "Кино")]
    [InlineData("中文歌曲", "中文歌曲")]
    [InlineData("Party 🎉", "Party _")]
    public void SimplifiesNames(string input, string expected) => Assert.Equal(expected, Names.Clean(input, simple: true));

    [Fact]
    public void ReadsWavTags()
    {
        var t = Tags.Read(Path.Combine(AppContext.BaseDirectory, "samples", "tone.wav"));
        Assert.Equal(("Plain Sailing", "Wavelength", "Carrier"), (t.Title, t.Artist, t.Album));
    }

    [Fact]
    public void NaturalOrderPutsTwoBeforeTen() =>
        Assert.Equal(["a1", "a2", "a10"], new[] { "a10", "a2", "a1" }.Order(Names.Natural));

    [Theory]
    [InlineData(@"@@x\Music\Air - Moon Safari\01 - La Femme d'Argent.mp3", "Air", "Moon Safari", "La Femme d'Argent", 1)]
    [InlineData(@"Air - Moon Safari\CD1\07. Remember.flac", "Air", "Moon Safari", "Remember", 7)]
    [InlineData(@"stuff\Air - Sexy Boy.mp3", "Air", "", "Sexy Boy", 0)]
    [InlineData(@"stuff\99 Problems.mp3", "", "", "Problems", 99)]
    [InlineData(@"stuff\1979.mp3", "", "", "1979", 0)]
    public void GuessesTagsFromPath(string path, string artist, string album, string title, int number)
    {
        var t = new Track();
        Tags.FillFromPath(t, path);
        Assert.Equal((artist, album, title, number), (t.Artist, t.Album, t.Title, t.TrackNumber));
    }

    [Fact]
    public void ImportFilesIntoAlbumFolders()
    {
        var lib = files.NewLibrary("lib");
        var source = files.Mp3("in/x.mp3", "One", "Band", "Record", 1);
        var t = lib.Import(source);
        Assert.Equal(Path.Combine(lib.MusicFolder, "Band", "Record", "01 One.mp3"), t.Path);
        Assert.True(File.Exists(source));
        Assert.Same(t, lib.Import(source));
        Assert.Single(lib.Tracks);
    }

    [Fact]
    public void DifferentSongsWithTheSameTagsBothSurvive()
    {
        var lib = files.NewLibrary("lib");
        var a = lib.Import(files.Mp3("a.mp3", "One", "Band", "Record", 1, frames: 50));
        var b = lib.Import(files.Mp3("b.mp3", "One", "Band", "Record", 1, frames: 90));
        Assert.NotEqual(a.Path, b.Path);
        Assert.NotEqual(new FileInfo(a.Path).Length, new FileInfo(b.Path).Length);
    }

    [Fact]
    public void EditingTagsMovesTheFileAndSurvivesReload()
    {
        var lib = files.NewLibrary("lib", new Settings { MusicFolder = files.Dir("m") });
        var t = lib.Import(files.Mp3("x.mp3", "One", "Band", "Record", 1));
        var oldFolder = Path.GetDirectoryName(t.Path)!;
        t.Album = "Other";
        lib.Update(t);
        lib.CreatePlaylist("Mix", [t]);
        lib.Save();
        lib.Save();

        Assert.EndsWith(Path.Combine("Band", "Other", "01 One.mp3"), t.Path);
        Assert.False(Directory.Exists(oldFolder));
        Assert.Equal("Other", Tags.Read(t.Path).Album);
        var again = files.NewLibrary("lib");
        Assert.Equal(t.Path, Assert.Single(again.TracksOf(Assert.Single(again.Playlists))).Path);
    }

    [Fact]
    public void AlbumsGroupGuestArtistsAndSortTracks()
    {
        var lib = files.NewLibrary("lib");
        lib.Import(files.Mp3("2.mp3", "Two", "Band feat. Guest", "Record", 2));
        lib.Import(files.Mp3("1.mp3", "One", "Band", "Record", 1));
        var album = Assert.Single(lib.Albums());
        Assert.Equal("Band", album.Artist);
        Assert.Equal(["One", "Two"], album.Tracks.Select(t => t.Title));
    }

    [Fact]
    public void DamagedLibraryFallsBackToBackup()
    {
        var path = Path.Combine(files.Root, "s.json");
        JsonStore.Save(path, new Settings { SoulseekUser = "first" });
        JsonStore.Save(path, new Settings { SoulseekUser = "second" });
        File.WriteAllText(path, "{ broken");
        Assert.Equal("first", JsonStore.Load<Settings>(path).SoulseekUser);
    }
}
