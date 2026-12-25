using Bortle.Core;

namespace Bortle;

sealed class PreferencesDialog : Dialog
{
    readonly AppState app;
    readonly TextBox folder, user, password;
    readonly CheckBox copy, organize, autoConnect, share;
    readonly NumericUpDown port, slots;
    readonly TabControl tabs = new();

    /// <summary>True if the account or connection settings were changed.</summary>
    public bool AccountChanged { get; private set; }

    public PreferencesDialog(AppState app, bool showSoulseek) : base("Preferences")
    {
        this.app = app;
        var s = app.Settings;
        int S(int n) => LogicalToDeviceUnits(n);
        CheckBox Check(string text, bool on) => new() { Text = text, Checked = on, AutoSize = true };
        Label Note(string text) => new() { Text = text, AutoSize = true, MaximumSize = new(S(430), 0), ForeColor = SystemColors.GrayText, Margin = new(3, 0, 3, 8) };
        FlowLayoutPanel Page(string title)
        {
            var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, Padding = new(8) };
            var page = new TabPage(title) { UseVisualStyleBackColor = true };
            page.Controls.Add(flow);
            tabs.TabPages.Add(page);
            return flow;
        }

        tabs.Size = new Size(S(480), S(390));
        Body.Controls.Add(tabs);

        var library = Page("Library");
        folder = new TextBox { Text = s.MusicFolder, Width = S(340) };
        copy = Check("Copy songs to the music folder when adding them", s.CopyToMusicFolder);
        organize = Check("Keep the music folder organized by artist and album", s.KeepOrganized);
        library.Controls.AddRange([Ui.Label("Music folder"), Ui.Row(folder, Ui.Button("Browse…", Browse)),
            Note("Changing this affects songs you add from now on."), copy, organize,
            Note("Files are renamed and moved to match when you edit their details.")]);

        var account = Page("Soulseek");
        user = new TextBox { Text = s.SoulseekUser, Width = S(220) };
        password = new TextBox { Text = app.Password, Width = S(220), UseSystemPasswordChar = true };
        autoConnect = Check("Connect when Bortle starts", s.SoulseekAutoConnect);
        port = new NumericUpDown { Minimum = 1024, Maximum = 65535, Value = Math.Clamp(s.SoulseekPort, 1024, 65535), Width = S(80) };
        account.Controls.AddRange([Ui.Label("User name"), user, Ui.Label("Password"), password,
            Note("New to Soulseek? Pick any unused name and a password, and your account is created when you connect."),
            autoConnect, Ui.Label("Incoming port"), port,
            Note("If some users can't be reached, forward this TCP port to this computer in your router's settings.")]);

        var sharing = Page("Sharing");
        share = Check("Share my library on Soulseek", s.ShareLibrary);
        slots = new NumericUpDown { Minimum = 1, Maximum = 20, Value = Math.Clamp(s.UploadSlots, 1, 20), Width = S(60) };
        sharing.Controls.AddRange([share,
            Note("Other users can then search, browse and download every song in your library. Many users only allow downloads by people who share. Share only music you have the right to distribute."),
            Ui.Label("Uploads at the same time"), slots]);

        if (showSoulseek) tabs.SelectedIndex = 1;
        Validate2 = Accept;
    }

    void Browse()
    {
        using var d = new FolderBrowserDialog { SelectedPath = folder.Text, Description = "Choose the music folder", UseDescriptionForTitle = true };
        if (d.ShowDialog(this) == DialogResult.OK) folder.Text = d.SelectedPath;
    }

    bool Accept()
    {
        var path = folder.Text.Trim();
        try
        {
            if (!Path.IsPathFullyQualified(path)) throw new IOException("Enter a full path, such as D:\\Music.");
            Directory.CreateDirectory(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            tabs.SelectedIndex = 0;
            Ui.Error(this, "That music folder can't be used.\n\n" + e.Message);
            return false;
        }
        var name = user.Text.Trim();
        if (name.Length > 0 && password.Text.Length == 0)
        {
            tabs.SelectedIndex = 1;
            Ui.Error(this, "Enter a password for your Soulseek account.");
            return false;
        }
        var s = app.Settings;
        AccountChanged = s.SoulseekUser != name || app.Password != password.Text || s.SoulseekPort != (int)port.Value || s.UploadSlots != (int)slots.Value;
        s.MusicFolder = path;
        s.CopyToMusicFolder = copy.Checked;
        s.KeepOrganized = organize.Checked;
        s.SoulseekUser = name;
        app.Password = password.Text;
        s.SoulseekAutoConnect = autoConnect.Checked;
        s.SoulseekPort = (int)port.Value;
        s.ShareLibrary = share.Checked;
        s.UploadSlots = (int)slots.Value;
        app.SaveSettings();
        _ = app.Soulseek.PublishShareCountsAsync();
        return true;
    }
}
