namespace Bortle.Core;

public sealed class Settings
{
    public string MusicFolder { get; set; } = "";
    /// <summary>Copy files added by hand into the music folder.</summary>
    public bool CopyToMusicFolder { get; set; } = true;
    /// <summary>Move and rename files when their tags are edited.</summary>
    public bool KeepOrganized { get; set; } = true;
    public float Volume { get; set; } = 0.8f;
    public bool Shuffle { get; set; }
    public RepeatMode Repeat { get; set; }

    public string SoulseekUser { get; set; } = "";
    /// <summary>Encrypted by the app for the current Windows user.</summary>
    public string SoulseekPassword { get; set; } = "";
    public bool SoulseekAutoConnect { get; set; } = true;
    public int SoulseekPort { get; set; } = 50300;
    public bool ShareLibrary { get; set; }
    public int UploadSlots { get; set; } = 2;

    /// <summary>Folders the user added by hand as players.</summary>
    public List<string> ExtraPlayerFolders { get; set; } = [];
    public Dictionary<string, PlayerProfile> Players { get; set; } = [];
}

public enum RepeatMode { Off, All, One }
