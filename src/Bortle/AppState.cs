using System.Security.Cryptography;
using System.Text;
using Bortle.Core;

namespace Bortle;

/// <summary>Everything the windows share: settings, library, network, and audio.</summary>
sealed class AppState : IDisposable
{
    readonly string settingsFile;
    readonly System.Threading.Timer saver;
    readonly Lock importGate = new();

    public string DataFolder { get; }
    public Settings Settings { get; }
    public Library Library { get; }
    public SoulseekService Soulseek { get; }
    public AudioPlayer Audio { get; } = new();
    public PlayQueue Queue { get; } = new();
    public AudioConverter Converter { get; } = new();

    public AppState(string dataFolder)
    {
        DataFolder = dataFolder;
        settingsFile = Path.Combine(dataFolder, "settings.json");
        Settings = JsonStore.Load<Settings>(settingsFile);
        if (Settings.MusicFolder.Length == 0)
            Settings.MusicFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Bortle");
        Library = new Library(Path.Combine(dataFolder, "library.json"), Settings);
        Soulseek = new SoulseekService(Library, Settings, dataFolder);
        Audio.Volume = Settings.Volume;
        Queue.SetShuffle(Settings.Shuffle);
        saver = new(_ => TrySave());
        Library.Changed += () => saver.Change(1500, Timeout.Infinite);
        Soulseek.Completed += OnDownloaded;
    }

    void OnDownloaded(Download d, string path)
    {
        try
        {
            lock (importGate) Library.Import(path, move: true, hintPath: d.RemotePath);
            Library.NotifyChanged();
        }
        catch (Exception e)
        {
            Log.Write("Adding a download", e);
            d.State = DownloadState.Failed;
            d.Error = "Downloaded, but could not be added to the library: " + e.Message;
        }
    }

    void TrySave()
    {
        try { Library.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("Saving the library", e); }
    }

    public void SaveSettings()
    {
        try { JsonStore.Save(settingsFile, Settings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("Saving settings", e); }
    }

    public PlayerProfile ProfileFor(PlayerDevice d)
    {
        if (!Settings.Players.TryGetValue(d.Id, out var p)) Settings.Players[d.Id] = p = new PlayerProfile();
        return p;
    }

    public string Password
    {
        get
        {
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Settings.SoulseekPassword), null, DataProtectionScope.CurrentUser)); }
            catch (Exception e) when (e is CryptographicException or FormatException) { return ""; }
        }
        set => Settings.SoulseekPassword = value.Length == 0 ? ""
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
    }

    public void Dispose()
    {
        Audio.Dispose();
        Soulseek.Dispose();
        saver.Dispose();
        TrySave();
        SaveSettings();
    }
}
