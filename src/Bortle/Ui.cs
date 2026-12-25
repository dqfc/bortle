using System.Drawing.Drawing2D;

namespace Bortle;

static class Ui
{
    public static string Time(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(seconds)));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : $"{t.Minutes}:{t:ss}";
    }

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} bytes",
    };

    public static string Count(int n, string one) => n == 1 ? $"1 {one}" : $"{n:N0} {one}s";

    public static void Error(IWin32Window? owner, string text) =>
        MessageBox.Show(owner, text, "Bortle", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    public static bool Confirm(IWin32Window? owner, string text, string? title = null) =>
        MessageBox.Show(owner, text, title ?? "Bortle", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.OK;

    public static Button Button(string text, Action click)
    {
        var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new(6, 2, 6, 2), UseVisualStyleBackColor = true, Anchor = AnchorStyles.Left };
        b.Click += (_, _) => click();
        return b;
    }

    public static Label Label(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new(3, 6, 6, 6) };

    public static FlowLayoutPanel Row(params Control[] items)
    {
        var p = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = Padding.Empty };
        p.Controls.AddRange(items);
        return p;
    }

    /// <summary>Asks for one line of text. Returns null if cancelled.</summary>
    public static string? Ask(IWin32Window owner, string title, string label, string value = "")
    {
        using var f = new Dialog(title);
        var box = new TextBox { Text = value, Width = f.LogicalToDeviceUnits(320), Anchor = AnchorStyles.Left | AnchorStyles.Right };
        f.Body.Controls.Add(Label(label));
        f.Body.Controls.Add(box);
        f.Validate2 = () => box.Text.Trim().Length > 0;
        return f.ShowDialog(owner) == DialogResult.OK ? box.Text.Trim() : null;
    }
}

/// <summary>A fixed dialog with OK and Cancel that sizes itself to its contents.</summary>
class Dialog : Form
{
    public TableLayoutPanel Body { get; } = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Padding = new(10), ColumnCount = 1 };
    /// <summary>Runs when OK is pressed; returning false keeps the dialog open.</summary>
    public Func<bool>? Validate2 { get; set; }

    public Dialog(string title)
    {
        Text = title;
        Font = SystemFonts.MessageBoxFont!;
        AutoScaleMode = AutoScaleMode.Font;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var ok = new Button { Text = "OK", AutoSize = true, MinimumSize = new(80, 26) };
        var cancel = new Button { Text = "Cancel", AutoSize = true, MinimumSize = new(80, 26), DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => { if (Validate2?.Invoke() != false) DialogResult = DialogResult.OK; };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, AutoSize = true, Padding = new(8) };
        buttons.Controls.AddRange([cancel, ok]);
        Controls.Add(Body);
        Controls.Add(buttons);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}

/// <summary>A ListView that does not flicker.</summary>
class SmoothListView : ListView
{
    public SmoothListView()
    {
        DoubleBuffered = true;
        View = View.Details;
        FullRowSelect = true;
        HideSelection = false;
        BorderStyle = BorderStyle.None;
        Dock = DockStyle.Fill;
        Native.ExplorerTheme(this);
    }
}

enum Glyph { Previous, Play, Pause, Next }

/// <summary>A round transport button.</summary>
sealed class GlyphButton : Button
{
    Glyph glyph;
    bool hover, down;
    public Glyph Glyph { get => glyph; set { if (glyph != value) { glyph = value; AccessibleName = value.ToString(); Invalidate(); } } }

    public GlyphButton(Glyph g)
    {
        glyph = g;
        AccessibleName = g.ToString();
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        TabStop = false;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(1, 1, Width - 3, Height - 3);
        using (var fill = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), down ? Color.Gainsboro : Color.White, down ? Color.Silver : hover ? Color.FromArgb(214, 228, 245) : Color.FromArgb(222, 222, 222), 90f))
            g.FillEllipse(fill, r);
        using (var edge = new Pen(Color.FromArgb(150, 150, 150))) g.DrawEllipse(edge, r);

        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, u = r.Width / 10;
        using var ink = new SolidBrush(Color.FromArgb(60, 60, 60));
        void Triangle(float x, float w) => g.FillPolygon(ink, new PointF[] { new(x, cy - 2 * u), new(x + w, cy), new(x, cy + 2 * u) });
        switch (glyph)
        {
            case Glyph.Play: Triangle(cx - 1.3f * u, 3.4f * u); break;
            case Glyph.Pause:
                g.FillRectangle(ink, cx - 1.6f * u, cy - 1.9f * u, 1.2f * u, 3.8f * u);
                g.FillRectangle(ink, cx + 0.4f * u, cy - 1.9f * u, 1.2f * u, 3.8f * u);
                break;
            case Glyph.Next: Triangle(cx - 2.3f * u, 2.3f * u); Triangle(cx, 2.3f * u); break;
            case Glyph.Previous: Triangle(cx + 2.3f * u, -2.3f * u); Triangle(cx, -2.3f * u); break;
        }
    }
}

/// <summary>The "now playing" window at the top, with a bar to seek.</summary>
sealed class NowPlayingDisplay : Control
{
    string title = "", detail = "";
    double seconds, length;
    bool dragging;
    double dragTo;

    /// <summary>The user picked a new position, in seconds.</summary>
    public event Action<double>? Seek;

    public NowPlayingDisplay()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleName = "Now playing";
    }

    public void Show(string title, string detail, double seconds, double length)
    {
        if (this.title == title && this.detail == detail && (int)this.seconds == (int)seconds && this.length == length) return;
        (this.title, this.detail, this.seconds, this.length) = (title, detail, seconds, length);
        AccessibleDescription = title.Length > 0 ? $"{title}, {detail}" : "Nothing playing";
        Invalidate();
    }

    int TimeWidth => LogicalToDeviceUnits(50);
    Rectangle Bar => new(TimeWidth, Height - LogicalToDeviceUnits(16), Math.Max(1, Width - 2 * TimeWidth), LogicalToDeviceUnits(6));
    double At(int x) => Math.Clamp((x - Bar.X) / (double)Bar.Width, 0, 1) * length;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && length > 0 && e.Y >= Bar.Y - LogicalToDeviceUnits(6)) { dragging = true; dragTo = At(e.X); Invalidate(); }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (dragging) { dragTo = At(e.X); Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (dragging) { dragging = false; seconds = dragTo; Seek?.Invoke(dragTo); Invalidate(); }
        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var radius = LogicalToDeviceUnits(8);
        using (var path = Round(new(0, 0, Width - 1, Height - 1), radius))
        using (var fill = new LinearGradientBrush(new Rectangle(0, 0, Width, Math.Max(1, Height)), Color.FromArgb(249, 251, 240), Color.FromArgb(226, 231, 210), 90f))
        using (var edge = new Pen(Color.FromArgb(160, 165, 145)))
        {
            g.FillPath(fill, path);
            g.DrawPath(edge, path);
        }
        const TextFormatFlags center = TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        var ink = Color.FromArgb(50, 55, 40);
        var line = Font.Height;
        if (title.Length == 0)
        {
            TextRenderer.DrawText(g, "Bortle", Font, new Rectangle(0, 0, Width, Height), Color.FromArgb(140, 145, 125), center | TextFormatFlags.VerticalCenter);
            return;
        }
        var top = Math.Max(2, (Bar.Y - 2 * line) / 2);
        using (var bold = new Font(Font, FontStyle.Bold))
            TextRenderer.DrawText(g, title, bold, new Rectangle(8, top, Width - 16, line + 2), ink, center);
        TextRenderer.DrawText(g, detail, Font, new Rectangle(8, top + line, Width - 16, line + 2), ink, center);

        var now = dragging ? dragTo : seconds;
        var bar = Bar;
        using (var back = new SolidBrush(Color.FromArgb(200, 206, 182))) g.FillRectangle(back, bar);
        if (length > 0)
        {
            var w = (int)(bar.Width * Math.Clamp(now / length, 0, 1));
            using var done = new SolidBrush(Color.FromArgb(95, 105, 75));
            g.FillRectangle(done, bar.X, bar.Y, w, bar.Height);
            var d = LogicalToDeviceUnits(10);
            g.FillEllipse(done, bar.X + w - d / 2, bar.Y + bar.Height / 2 - d / 2, d, d);
        }
        var times = new Rectangle(0, bar.Y + bar.Height / 2 - line / 2, TimeWidth, line);
        TextRenderer.DrawText(g, Ui.Time(now), Font, times, ink, center);
        times.X = Width - TimeWidth;
        TextRenderer.DrawText(g, "-" + Ui.Time(length - now), Font, times, ink, center);
    }

    static GraphicsPath Round(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        var d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
