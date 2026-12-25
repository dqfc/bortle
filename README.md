# Bortle

A music library and player for Windows, with built-in Soulseek downloads and syncing for portable players.

- **Library**: songs, albums with artwork, playlists, ratings, play counts, column browser, instant search. Files are kept in tidy `Artist\Album\01 Title` folders, and follow along when you edit their details.
- **Soulseek**: search the network, download a whole album or single songs, and they land in your library sorted into albums. Interrupted downloads resume. Sharing your library is optional and off by default.
- **Portable players**: players that show up as a drive, MTP devices, memory cards, or any folder. Songs are converted to MP3 as they are copied. Copy by drag and drop, or sync everything or chosen playlists.
- **Plays** MP3, AAC/M4A, FLAC, WMA, WAV, AIFF, Ogg Vorbis and Opus.

## Install

You need 64-bit Windows 10 or 11. Download `BortleSetup` from the [releases page](../../releases), or from the latest run on the [Actions page](../../actions), and run it. It installs for your user only and needs nothing else.

Your library and settings are in `%APPDATA%\Bortle`, and your music is in `Music\Bortle` unless you choose another folder. Uninstalling leaves both in place.

## Soulseek

Choose **Soulseek > Account Settings**, and enter a name and password. If the name is unused, Soulseek creates the account when you connect. Please download and share only music you have the right to.

## Players

Connect a player and it appears in the sidebar. If one doesn't, choose **Players > Use a Folder as a Player** and pick its drive.

If a player plays songs in the wrong order, open its page and choose **Fix Play Order**.

iPods running Apple's own software only list songs from Apple's database, which Bortle does not write. iPods running Rockbox work.

## Build

With the .NET 10 SDK and [NSIS](https://nsis.sourceforge.io):

```
dotnet test tests/Bortle.Tests
dotnet publish src/Bortle -c Release -r win-x64 --self-contained -o publish
makensis installer/Bortle.nsi
```

GitHub Actions does the same on every push. On the default branch it also publishes a release with the installer attached, and each commit raises the version by one: 1.0.0, 1.0.1, 1.0.2 and so on. A push of several commits makes one release, numbered for the last of them.

| Folder | Contents |
| --- | --- |
| `src/Bortle.Core` | Library, organizing, Soulseek and player syncing. No Windows dependencies. |
| `src/Bortle` | The Windows Forms app, audio, and device detection. |
| `tests` | Unit tests, including transfers between two Soulseek clients on a local test server. |
| `installer` | The NSIS script. |

## License

[GNU General Public License v3](LICENSE), as required by Soulseek.NET. Bortle also uses NAudio, NAudio.Lame and LAME, TagLib#, NVorbis, Concentus and MediaDevices.
