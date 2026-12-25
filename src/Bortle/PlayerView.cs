using System.Drawing.Drawing2D;
using Bortle.Core;

namespace Bortle;

/// <summary>The page for a connected player: what is on it and how it syncs.</summary>
sealed class PlayerView : UserControl
{
    readonly AppState app;
    readonly PlayerDevice device;
    readonly PlayerProfile profile;
    readonly SmoothListView songs = new() { MultiSelect = true, BorderStyle = BorderStyle.FixedSingle };
    readonly CheckedListBox playlists = new() { CheckOnClick = true, IntegralHeight = false };
    readonly CapacityBar capacity = new() { Dock = DockStyle.Top };
    readonly Label status = new() { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new(6), UseMnemonic = false };
    readonly Button syncButton;
    bool loading = true;

    /// <summary>Runs work on the player in the background, one job at a time.</summary>
    public required Action<string, Func<IProgress<SyncProgress>, CancellationToken, SyncResult?>> RunJob { get; init; }
    public required Action EjectPlayer { get; init; }
    public required Action ForgetPlayer { get; init; }

    static readonly int[] Bitrates = [128, 192, 256, 320];

    public PlayerView(AppState app, PlayerDevice device)
    {
        this.app = app;
        this.device = device;
        profile = app.ProfileFor(device);
        Dock = DockStyle.Fill;
        BackColor = SystemColors.Window;
        Padding = new(10);
        int S(int n) => LogicalToDeviceUnits(n);

        var title = new Label { Text = device.Name, Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 14), AutoSize = true, Dock = DockStyle.Top, UseMnemonic = false };
        capacity.Height = S(40);

        // ---- What to sync ----
        var manual = new RadioButton { Text = "I'll choose songs myself", AutoSize = true, Checked = profile.Mode == SyncMode.Manual };
        var whole = new RadioButton { Text = "Everything in my library", AutoSize = true, Checked = profile.Mode == SyncMode.WholeLibrary };
        var some = new RadioButton { Text = "These playlists:", AutoSize = true, Checked = profile.Mode == SyncMode.Playlists };
        playlists.Size = new Size(S(230), S(96));
        FillPlaylists();
        var hint = new Label { Text = "Drag songs, albums or playlists onto the player in the sidebar, or right-click them.", AutoSize = true, MaximumSize = new(S(240), 0), ForeColor = SystemColors.GrayText };
        var what = Group("Music to Copy", manual, whole, some, playlists, hint);

        void ModeChanged()
        {
            profile.Mode = whole.Checked ? SyncMode.WholeLibrary : some.Checked ? SyncMode.Playlists : SyncMode.Manual;
            playlists.Enabled = some.Checked;
            hint.Visible = manual.Checked;
            syncButton!.Enabled = !manual.Checked;
            Saved();
        }

        // ---- How to write it ----
        ComboBox Combo(string[] items, int index, Action<int> set)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(210) };
            c.Items.AddRange(items);
            c.SelectedIndex = index;
            c.SelectedIndexChanged += (_, _) => { set(c.SelectedIndex); Saved(); };
            return c;
        }
        CheckBox Check(string text, bool on, Action<bool> set)
        {
            var c = new CheckBox { Text = text, Checked = on, AutoSize = true };
            c.CheckedChanged += (_, _) => { set(c.Checked); Saved(); };
            return c;
        }
        var folder = new TextBox { Text = profile.Folder, Width = S(210), PlaceholderText = "Top of the player" };
        folder.Leave += (_, _) => { profile.Folder = folder.Text.Trim(); Saved(); };
        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
        grid.Controls.AddRange([
            Ui.Label("MP3 quality"), Combo(["128 kbps (smallest)", "192 kbps", "256 kbps", "320 kbps (best)"], Math.Max(0, Array.IndexOf(Bitrates, profile.Bitrate)), i => profile.Bitrate = Bitrates[i]),
            Ui.Label("Folders"), Combo(["Artist, then album", "One per album", "None"], (int)profile.Layout, i => profile.Layout = (FolderLayout)i),
            Ui.Label("Copy into"), folder]);
        var how = Group("Options", grid,
            Check("Simplify file names", profile.SimpleNames, v => profile.SimpleNames = v),
            Check("Include artwork", profile.Artwork, v => profile.Artwork = v),
            Check("Copy playlists too", profile.WritePlaylists, v => profile.WritePlaylists = v),
            Check("Check each song after copying", profile.Verify, v => profile.Verify = v));

        syncButton = Ui.Button("Sync Now", Sync);
        var buttons = Ui.Row(syncButton, Ui.Button("Delete Selected Songs", DeleteSelected));
        if (device.Storage is FolderStorage)
        {
            var fix = Ui.Button("Fix Play Order", FixOrder);
            new ToolTip().SetToolTip(fix, "Use this if the player plays songs in the wrong order.");
            buttons.Controls.Add(fix);
        }
        if (device.Eject != null) buttons.Controls.Add(Ui.Button("Eject", () => EjectPlayer!()));
        if (device.AddedByHand) buttons.Controls.Add(Ui.Button("Stop Using This Folder", () => ForgetPlayer!()));
        buttons.Controls.Add(status);
        buttons.Dock = DockStyle.Top;

        var note = new Label { Text = "Songs are converted to MP3 as they are copied. Your library is not changed.", AutoSize = true, Dock = DockStyle.Top, ForeColor = SystemColors.GrayText, Padding = new(0, 2, 0, 4) };
        var options = Ui.Row(what, how);
        options.Dock = DockStyle.Top;

        songs.Columns.Add("On This Player", S(560));
        songs.Columns.Add("Folder", S(300));
        Controls.Add(songs);
        Controls.Add(buttons);
        Controls.Add(options);
        Controls.Add(note);
        if (device.Note != null)
            Controls.Add(new Label { Text = device.Note, AutoSize = false, Height = S(38), Dock = DockStyle.Top, BackColor = Color.FromArgb(255, 249, 219), Padding = new(6) });
        Controls.Add(capacity);
        Controls.Add(title);

        foreach (var r in new[] { manual, whole, some }) r.CheckedChanged += (_, _) => { if (r.Checked) ModeChanged(); };
        ModeChanged();
        playlists.ItemCheck += (_, e) =>
        {
            if (loading) return;
            var id = ((PlaylistItem)playlists.Items[e.Index]).Playlist.Id;
            profile.Playlists.Remove(id);
            if (e.NewValue == CheckState.Checked) profile.Playlists.Add(id);
            Saved();
        };
        songs.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) DeleteSelected(); };
        loading = false;
    }

    sealed record PlaylistItem(Playlist Playlist) { public override string ToString() => Playlist.Name; }

    void FillPlaylists()
    {
        foreach (var p in app.Library.Playlists) playlists.Items.Add(new PlaylistItem(p), profile.Playlists.Contains(p.Id));
    }

    GroupBox Group(string text, params Control[] items)
    {
        var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill };
        flow.Controls.AddRange(items);
        var g = new GroupBox { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new(LogicalToDeviceUnits(270), LogicalToDeviceUnits(210)), Padding = new(8, 4, 8, 4) };
        g.Controls.Add(flow);
        return g;
    }

    void Saved() { if (!loading) app.SaveSettings(); }

    protected override void OnLoad(EventArgs e) { base.OnLoad(e); _ = LoadContents(); }

    public async Task LoadContents()
    {
        status.Text = "Reading the player…";
        try
        {
            var (list, free, total) = await Task.Run(() => (device.Storage.AudioFiles().Order(Names.Natural).ToList(), device.Storage.FreeSpace, device.Storage.TotalSpace));
            if (IsDisposed) return;
            songs.BeginUpdate();
            songs.Items.Clear();
            songs.Items.AddRange(list.Select(p =>
            {
                var cut = p.LastIndexOf('/');
                return new ListViewItem([p[(cut + 1)..], cut > 0 ? p[..cut] : ""]) { Tag = p };
            }).ToArray());
            songs.EndUpdate();
            capacity.Show(total, free);
            status.Text = Ui.Count(list.Count, "song");
        }
        catch (Exception e)
        {
            Log.Write("Reading a player", e);
            if (!IsDisposed) status.Text = "The player could not be read. Try unplugging it and connecting it again.";
        }
    }

    void Sync()
    {
        if (profile.Mode == SyncMode.Manual) return;
        var chosen = app.Library.Playlists.Where(p => profile.Playlists.Contains(p.Id)).ToList();
        var tracks = profile.Mode == SyncMode.WholeLibrary ? app.Library.Tracks : chosen.SelectMany(app.Library.TracksOf).Distinct().ToList();
        var manifest = Manifests.Load(app.DataFolder, device);
        var keep = tracks.Select(t => t.Id).ToHashSet();
        var going = manifest.Songs.Keys.Count(id => !keep.Contains(id));
        if (going > 0 && !Ui.Confirm(this, $"{Ui.Count(going, "song")} that you copied earlier will be removed from {device.Name}, because they are no longer part of this sync.\n\nYour library is not affected.")) return;
        RunJob($"Syncing {device.Name}", (progress, ct) => PlayerJobs.Sync(app, device, tracks, true, progress, ct));
    }

    void DeleteSelected()
    {
        var paths = songs.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag!).ToList();
        if (paths.Count == 0) { status.Text = "Select songs in the list first."; return; }
        if (!Ui.Confirm(this, $"Delete {Ui.Count(paths.Count, "song")} from {device.Name}?")) return;
        RunJob($"Deleting from {device.Name}", (progress, ct) =>
        {
            var manifest = Manifests.Load(app.DataFolder, device);
            var result = new SyncResult();
            for (var i = 0; i < paths.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress.Report(new(i, paths.Count, paths[i]));
                try
                {
                    device.Storage.Delete(paths[i]);
                    foreach (var e in manifest.Songs.Where(e => e.Value.Path.Equals(paths[i], StringComparison.OrdinalIgnoreCase)).ToList()) manifest.Songs.Remove(e.Key);
                    result.Removed++;
                }
                catch (Exception e) when (e is not OperationCanceledException) { result.Errors.Add($"{paths[i]}: {e.Message}"); }
            }
            Manifests.Save(app.DataFolder, device, manifest);
            return result;
        });
    }

    void FixOrder()
    {
        if (profile.Folder.Trim('/', '\\', ' ').Length == 0)
        {
            Ui.Error(this, "To fix the play order, songs need to be in a folder. Enter a name under \"Copy into\" first.");
            return;
        }
        if (!Ui.Confirm(this, $"Bortle will rearrange the songs in the {profile.Folder} folder so that they play in order.\n\nDo not unplug the player until this is done.", "Fix Play Order")) return;
        RunJob($"Fixing play order on {device.Name}", (_, _) =>
        {
            ((FolderStorage)device.Storage).FixPlayOrder(profile.Folder);
            return null;
        });
    }
}

static class PlayerJobs
{
    /// <param name="mirror">Also remove songs that are not in the list.</param>
    public static SyncResult Sync(AppState app, PlayerDevice device, IReadOnlyList<Track> tracks, bool mirror, IProgress<SyncProgress> progress, CancellationToken ct)
    {
        var profile = app.ProfileFor(device);
        var manifest = Manifests.Load(app.DataFolder, device);
        var sync = new PlayerSync(device.Storage, profile, manifest, app.Converter);
        void Save() => Manifests.Save(app.DataFolder, device, manifest);
        var result = mirror ? sync.Mirror(tracks, progress, Save, ct) : sync.Copy(tracks, progress, Save, ct);
        if (profile.WritePlaylists)
        {
            try
            {
                var lists = app.Library.Playlists.Where(p => profile.Mode != SyncMode.Playlists || profile.Playlists.Contains(p.Id));
                sync.WritePlaylists(lists.Select(p => (p.Name, app.Library.TracksOf(p))), ct);
                Save();
            }
            catch (Exception e) when (e is not OperationCanceledException) { result.Errors.Add("Playlists: " + e.Message); }
        }
        return result;
    }
}

sealed class CapacityBar : Control
{
    long total, free;

    public CapacityBar() => SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

    public void Show(long total, long free) { (this.total, this.free) = (total, free); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? BackColor);
        if (total <= 0) return;
        var bar = new Rectangle(0, 3, Width - 1, LogicalToDeviceUnits(14));
        e.Graphics.FillRectangle(Brushes.WhiteSmoke, bar);
        var used = new Rectangle(bar.X, bar.Y, (int)(bar.Width * Math.Clamp(1 - (double)free / total, 0, 1)), bar.Height);
        if (used.Width > 0)
        {
            using var b = new LinearGradientBrush(bar, Color.FromArgb(120, 175, 235), Color.FromArgb(60, 120, 195), 90f);
            e.Graphics.FillRectangle(b, used);
        }
        e.Graphics.DrawRectangle(Pens.DarkGray, bar);
        TextRenderer.DrawText(e.Graphics, $"{Ui.Size(free)} free of {Ui.Size(total)}", Font, new Point(0, bar.Bottom + 2), SystemColors.GrayText);
    }
}
