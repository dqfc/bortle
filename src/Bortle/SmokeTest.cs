using Bortle.Core;
using NAudio.Wave;

namespace Bortle;

/// <summary>
/// Run by the build with --smoke-test: opens every page, decodes every format, and syncs a
/// player folder, using the real Windows components that unit tests cannot reach.
/// </summary>
static class SmokeTest
{
    public static int Run(string data, string output, string? samples)
    {
        var report = new StringWriter();
        var failed = 0;
        void Check(string name, Action a)
        {
            try { a(); report.WriteLine("ok    " + name); }
            catch (Exception e) { failed++; report.WriteLine($"FAIL  {name}\n{e}"); }
        }
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        void Pump(int ms)
        {
            for (var end = Environment.TickCount64 + ms; Environment.TickCount64 < end; Thread.Sleep(10)) Application.DoEvents();
        }

        var player = Directory.CreateDirectory(Path.Combine(output, "Player")).FullName;
        JsonStore.Save(Path.Combine(data, "settings.json"), new Settings
        {
            MusicFolder = Path.Combine(output, "Library"), ExtraPlayerFolders = [player], SoulseekAutoConnect = false,
        });
        try
        {
            using var app = new AppState(data);
            var n = 0;
            foreach (var f in samples != null ? AudioFiles.Find(Path.GetFullPath(samples)).Order().ToList() : [])
                Check("import and convert " + Path.GetFileName(f), () =>
                {
                    var t = app.Library.Import(f);
                    if (n++ % 2 == 0) Tags.WriteArtwork(t.Path, app.Converter.SmallJpeg(Cover(n), 500)!);
                    var mp3 = Path.Combine(output, "check.mp3");
                    app.Converter.ToMp3(t.Path, mp3, 192, default);
                    using var original = AudioReader.Open(t.Path);
                    using var made = AudioReader.Open(mp3);
                    var off = Math.Abs(original.TotalTime.TotalSeconds - made.TotalTime.TotalSeconds);
                    if (off > 0.2) throw new Exception($"Length is off by {off:0.00} s.");
                    original.CurrentTime = original.TotalTime / 2;
                    if (original.ToSampleProvider().Read(new float[4096], 0, 4096) == 0) throw new Exception("Seeking failed.");
                });
            app.Library.CreatePlaylist("Favourites", app.Library.Tracks.Take(3));
            Check("password", () => { app.Password = "pässword"; if (app.Password != "pässword") throw new Exception("Did not survive."); app.Password = ""; });
            Check("sync", () =>
            {
                var d = PlayerDetector.Scan([player]).Single(p => p.AddedByHand);
                var r = PlayerJobs.Sync(app, d, app.Library.Tracks, true, new Progress<SyncProgress>(), default);
                if (r.Errors.Count > 0) throw new Exception(string.Join("\n", r.Errors));
                var files = d.Storage.AudioFiles().ToList();
                if (files.Count != app.Library.Tracks.Count || files.Any(f => !f.EndsWith(".mp3"))) throw new Exception(string.Join("\n", files));
                ((FolderStorage)d.Storage).FixPlayOrder("Music");
                if (PlayerJobs.Sync(app, d, app.Library.Tracks, true, new Progress<SyncProgress>(), default).Copied != 0) throw new Exception("The second sync copied songs again.");
            });
            using var form = new MainForm(app);
            if (NAudio.Wave.WaveInterop.waveOutGetNumDevs() == 0) report.WriteLine("skip  playback (this computer has no sound device)");
            else Check("playback", () =>
            {
                string? problem = null;
                var ended = false;
                using var audio = new AudioPlayer { Volume = 0.2f };
                audio.Failed += m => problem = m;
                audio.Ended += () => ended = true;
                audio.Play(app.Library.Tracks[0].Path);
                Pump(1200);
                if (problem != null) throw new Exception(problem);
                if (!audio.IsPlaying || audio.Position.TotalSeconds < 0.5) throw new Exception($"Not playing; at {audio.Position}.");
                audio.Pause();
                var at = audio.Position;
                Pump(300);
                if (audio.IsPlaying || audio.Position != at) throw new Exception("Did not pause.");
                audio.Position = TimeSpan.FromSeconds(2.4);
                audio.Resume();
                Pump(1800);
                if (!ended) throw new Exception("The end of the song was not noticed.");
            });
            Check("window", () => { form.Show(); Pump(2500); });
            foreach (var (name, show) in form.PagesForTest().ToList())
                Check("page " + name, () => { show(); Pump(900); Capture(form, Path.Combine(output, name + ".png")); });
            var tracks = app.Library.Tracks.Take(2).ToList();
            foreach (var (name, make) in new (string, Func<Form>)[]
            {
                ("info", () => new InfoDialog([tracks[0]])), ("info-many", () => new InfoDialog(tracks)),
                ("preferences", () => new PreferencesDialog(app, false)), ("account", () => new PreferencesDialog(app, true)),
            })
                Check("dialog " + name, () => { using var d = make(); d.Show(form); Pump(400); Capture(d, Path.Combine(output, "dialog-" + name + ".png")); });
            Check("close", form.Close);
        }
        catch (Exception e) { failed++; report.WriteLine("FAIL  " + e); }
        report.WriteLine(failed == 0 ? "PASSED" : $"{failed} FAILED");
        File.WriteAllText(Path.Combine(output, "report.txt"), report.ToString());
        return failed == 0 ? 0 : 1;
    }

    static void Capture(Form f, string path)
    {
        using var b = new Bitmap(f.Width, f.Height);
        f.DrawToBitmap(b, new Rectangle(Point.Empty, f.Size));
        b.Save(path);
    }

    static byte[] Cover(int n)
    {
        using var b = new Bitmap(600, 600);
        using (var g = Graphics.FromImage(b))
        {
            g.Clear(Color.FromArgb(40 + n * 23 % 200, 90 + n * 47 % 150, 190 - n * 31 % 150));
            g.FillEllipse(Brushes.WhiteSmoke, 150, 150, 300, 300);
        }
        using var ms = new MemoryStream();
        b.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        return ms.ToArray();
    }
}
