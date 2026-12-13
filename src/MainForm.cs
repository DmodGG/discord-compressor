using System.Collections.Specialized;
using System.Drawing.Drawing2D;

namespace DiscordCompressor;

class MainForm : Form
{
    static readonly Color Bg = Color.FromArgb(30, 31, 34);
    static readonly Color Panel = Color.FromArgb(43, 45, 49);
    static readonly Color Accent = Color.FromArgb(88, 101, 242);
    static readonly Color Good = Color.FromArgb(35, 165, 90);
    static readonly Color Bad = Color.FromArgb(242, 63, 67);
    static readonly Color TextColor = Color.FromArgb(242, 243, 245);
    static readonly Color Muted = Color.FromArgb(148, 155, 164);

    readonly DropZone _zone;
    readonly ProgressBarFlat _bar;
    readonly Label _status;
    readonly LinkLabel _showFolder;
    bool _busy;
    string? _lastOutput;

    public MainForm(string[]? startFiles = null)
    {
        Text = "Discord Compressor";
        ClientSize = new Size(460, 330);
        MinimumSize = new Size(380, 300);
        BackColor = Bg;
        ForeColor = TextColor;
        Font = new Font("Segoe UI", 10f);
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        _zone = new DropZone { Dock = DockStyle.Fill };
        _zone.Click += (_, _) => Browse();

        _bar = new ProgressBarFlat { Dock = DockStyle.Top, Height = 6, Visible = false };

        _status = new Label
        {
            Dock = DockStyle.Top, Height = 48, ForeColor = Muted, TextAlign = ContentAlignment.MiddleCenter,
            Text = "Output is copied to your clipboard. Paste into Discord with Ctrl+V.",
        };

        _showFolder = new LinkLabel
        {
            Dock = DockStyle.Top, Height = 24, TextAlign = ContentAlignment.TopCenter, Visible = false,
            Text = "Show in folder", LinkColor = Accent, ActiveLinkColor = TextColor,
        };
        _showFolder.LinkClicked += (_, _) =>
        {
            if (_lastOutput != null && File.Exists(_lastOutput))
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{_lastOutput}\"");
        };

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 84, Padding = new Padding(20, 6, 20, 6) };
        bottom.Controls.Add(_showFolder);
        bottom.Controls.Add(_status);
        bottom.Controls.Add(_bar);

        var inner = new Panel { Dock = DockStyle.Fill, Padding = new Padding(20, 20, 20, 0) };
        inner.Controls.Add(_zone);

        Controls.Add(inner);
        Controls.Add(bottom);

        // Dropping anywhere on the window works, not just on the zone.
        foreach (Control c in new Control[] { this, _zone, inner, bottom })
        {
            c.AllowDrop = true;
            c.DragEnter += OnDragEnter;
            c.DragLeave += (_, _) => _zone.Hot = false;
            c.DragDrop += OnDragDrop;
        }

        Shown += (_, _) =>
        {
            CheckFfmpeg();
            // Clips dropped onto the desktop icon arrive as launch arguments.
            if (_zone.Enabled && startFiles is { Length: > 0 }) _ = Run(startFiles);
        };
    }

    void CheckFfmpeg()
    {
        if (Compressor.Ffmpeg == null || Compressor.Ffprobe == null)
        {
            SetStatus("ffmpeg isn't installed. In PowerShell run: winget install Gyan.FFmpeg", Bad);
            _zone.Enabled = false;
        }
    }

    void OnDragEnter(object? sender, DragEventArgs e)
    {
        if (!_busy && e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            e.Effect = DragDropEffects.Copy;
            _zone.Hot = true;
        }
        else e.Effect = DragDropEffects.None;
    }

    void OnDragDrop(object? sender, DragEventArgs e)
    {
        _zone.Hot = false;
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            _ = Run(files);
    }

    void Browse()
    {
        if (_busy || !_zone.Enabled) return;
        using var dlg = new OpenFileDialog
        {
            Title = "Pick a clip to compress",
            Filter = "Videos|*.mp4;*.mov;*.mkv;*.webm;*.avi;*.flv;*.wmv;*.m4v;*.ts|All files|*.*",
            Multiselect = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) _ = Run(dlg.FileNames);
    }

    async Task Run(string[] files)
    {
        if (_busy) return;
        _busy = true;
        _showFolder.Visible = false;
        _bar.Visible = true;
        var outputs = new StringCollection();
        var errors = new List<string>();

        for (int i = 0; i < files.Length; i++)
        {
            var file = files[i];
            string prefix = files.Length > 1 ? $"[{i + 1}/{files.Length}] " : "";
            _zone.Caption = Path.GetFileName(file);
            var progress = new Progress<(double pct, string status)>(p =>
            {
                _bar.Value = p.pct;
                SetStatus(prefix + p.status, Muted);
            });
            try
            {
                var outPath = await Task.Run(() => Compressor.Compress(file, progress, CancellationToken.None));
                outputs.Add(outPath);
                _lastOutput = outPath;
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
        }

        _bar.Visible = false;
        _zone.Caption = null;
        _busy = false;

        if (outputs.Count > 0)
        {
            try { Clipboard.SetFileDropList(outputs); } catch { }
            double mb = new FileInfo(outputs[^1]!).Length / 1_000_000.0;
            string what = outputs.Count == 1 ? $"Done, {mb:0.0} MB." : $"Done, {outputs.Count} clips.";
            SetStatus($"{what} Copied: paste into Discord with Ctrl+V.", Good);
            _showFolder.Visible = true;
        }
        if (errors.Count > 0)
        {
            if (outputs.Count == 0) SetStatus("Something went wrong.", Bad);
            MessageBox.Show(this, string.Join("\n\n", errors), "Couldn't compress", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    void SetStatus(string text, Color color)
    {
        _status.Text = text;
        _status.ForeColor = color;
    }

    /// <summary>The big dashed "drop here" area.</summary>
    class DropZone : Control
    {
        bool _hot;
        string? _caption;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Hot { get => _hot; set { _hot = value; Invalidate(); } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string? Caption { get => _caption; set { _caption = value; Invalidate(); } }

        public DropZone()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            Cursor = Cursors.Hand;
        }

        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? Bg);

            var r = new Rectangle(1, 1, Width - 3, Height - 3);
            using var path = Rounded(r, 14);
            using (var fill = new SolidBrush(Hot ? Color.FromArgb(50, 54, 92) : Panel)) g.FillPath(fill, path);
            using (var pen = new Pen(Hot ? Accent : Color.FromArgb(78, 80, 88), 2f) { DashStyle = DashStyle.Dash })
                g.DrawPath(pen, path);

            // Simple film-strip glyph.
            int cx = Width / 2, cy = Height / 2 - 26;
            var icon = new Rectangle(cx - 26, cy - 18, 52, 36);
            using (var ip = Rounded(icon, 6))
            using (var ib = new SolidBrush(Hot ? Accent : Color.FromArgb(110, 114, 124)))
                g.FillPath(ib, ip);
            using (var tri = new SolidBrush(Panel))
                g.FillPolygon(tri, new[] { new Point(cx - 7, cy - 10), new Point(cx - 7, cy + 10), new Point(cx + 11, cy) });

            string title = !Enabled ? "ffmpeg missing" : Caption ?? (Hot ? "Let go to compress" : "Drop a clip here");
            string sub = Caption != null ? "working on it…" : "or click to browse · fits it under 10 MB";
            using var tf = new Font("Segoe UI Semibold", 13f);
            using var sf = new Font("Segoe UI", 9.5f);
            var fmt = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            g.DrawString(title, tf, new SolidBrush(TextColor), new RectangleF(10, cy + 30, Width - 20, 28), fmt);
            g.DrawString(sub, sf, new SolidBrush(Muted), new RectangleF(10, cy + 58, Width - 20, 22), fmt);
        }

        static GraphicsPath Rounded(Rectangle r, int radius)
        {
            int d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    /// <summary>A thin flat progress bar in Discord's accent colour.</summary>
    class ProgressBarFlat : Control
    {
        double _value;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public double Value { get => _value; set { _value = Math.Clamp(value, 0, 1); Invalidate(); } }

        public ProgressBarFlat()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.FromArgb(56, 58, 64));
            using var b = new SolidBrush(Accent);
            e.Graphics.FillRectangle(b, 0, 0, (int)(Width * _value), Height);
        }
    }
}
