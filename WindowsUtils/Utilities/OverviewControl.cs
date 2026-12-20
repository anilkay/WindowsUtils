using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using WindowsUtils.Core.SystemInfo;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

/// <summary>Shortcuts and a live summary of data already available in System Information and Disk Info.</summary>
internal sealed class OverviewControl : UtilityControl
{
    private readonly Bitmap _art = new(typeof(MainForm), "Assets.Overview.png");
    private readonly Panel _body = new() { Dock = DockStyle.Top };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15000 };
    private readonly Label _update = new() { ForeColor = Theme.SubtleText, Font = Theme.SmallFont, TextAlign = ContentAlignment.MiddleRight };
    private readonly ShellButton _refresh;
    private readonly ShellButton _device;
    private readonly ShellButton[] _meters;
    private readonly Label _quick = new() { Text = L.T("Quick access"), Font = Theme.HeadingFont, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ShellButton _all;
    private readonly ShellButton[] _shortcuts;
    private readonly string _drive = Path.GetPathRoot(SystemDetails.GetSystemDirectory()) ?? "";
    private readonly string _os = L.F("Windows   •   Build {0}   •   {1}", Environment.OSVersion.Version.Build,
        RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant());
    private readonly Label _title = new() { Text = MainForm.Home, Font = Theme.TitleFont, TextAlign = ContentAlignment.MiddleLeft };
    private bool _reading;

    private sealed record Metric(string Title, string Icon, Color Color, string Value, string Detail, double? Percent = null);

    public OverviewControl(Action<string> navigate)
    {
        BackColor = Theme.Background;
        DoubleBuffered = true;
        AutoScroll = true;
        var system = L.T("System Information");
        _device = new ShellButton(system, PaintDevice, () => navigate(system))
        {
            AccessibleDescription = L.F("{0}, {1}", Environment.MachineName, _os)
        };
        _refresh = new ShellButton(L.T("Refresh"), (b, g) =>
        {
            g.Tile(b.ClientRectangle, b.Px(8), b.Highlighted ? Theme.ControlHover : Theme.Surface, Theme.ControlBorder);
            g.Glyph("\uE72C", Theme.Text, new Rectangle(b.Px(5), 0, b.Px(30), b.Height));
            g.Label(b.Text, Theme.SemiboldFont, Theme.Text, new Rectangle(b.Px(38), 0, b.Width - b.Px(42), b.Height));
        }, () => _ = RefreshAsync());
        _all = new ShellButton(MainForm.Catalog, (b, g) =>
        {
            if (b.Highlighted)
                g.Tile(b.ClientRectangle, b.Px(8), Theme.NavSelected);
            g.Label(b.Text, Theme.SemiboldFont, Theme.Accent, new Rectangle(0, 0, b.Width - b.Px(30), b.Height), TextFormatFlags.Right);
            g.Glyph("\uE72A", Theme.Accent, new Rectangle(b.Width - b.Px(27), 0, b.Px(26), b.Height));
        }, () => navigate(MainForm.Catalog));
        _meters =
        [
            new(L.T("Memory"), PaintMetric, () => navigate(system)),
            new(L.F("System drive ({0})", _drive.TrimEnd('\\')), PaintMetric, () => navigate(L.T("Disk Info"))),
            new(L.T("Uptime"), PaintMetric, () => navigate(system)),
        ];
        _shortcuts =
        [
            ToolCatalog.Card(L.T("Folder Size Analyzer"), Theme.Amber, navigate),
            ToolCatalog.Card(L.T("Temp Cleaner"), Theme.Teal, navigate),
            ToolCatalog.Card(L.T("Duplicate Files"), Theme.Violet, navigate),
            ToolCatalog.Card(L.T("Network Info"), Theme.Blue, navigate),
            ToolCatalog.Card(L.T("File Locks"), Theme.Rose, navigate),
            ToolCatalog.Card(L.T("Installed Programs"), Theme.Teal, navigate),
        ];
        _body.Controls.AddRange([_title, _update, _refresh, _device, .. _meters, _quick, _all, .. _shortcuts]);
        Controls.Add(_body);
        _timer.Tick += (_, _) => _ = RefreshAsync();
        VisibleChanged += (_, _) => UpdateActivity();
        ParentChanged += (_, _) => UpdateActivity();
        Resize += (_, _) => Arrange();
        _body.Resize += (_, _) => Arrange();
        Arrange();
    }

    private void UpdateActivity()
    {
        _timer.Enabled = Parent != null && Visible;
        if (_timer.Enabled)
            _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_reading)
            return;
        _reading = true;
        try
        {
            var (total, free) = SystemDetails.Memory();
            SetUsage(_meters[0], "\uE950", Theme.Blue, (long)total, (long)free);
            var up = SystemDetails.Uptime();
            SetMetric(_meters[2], new Metric(_meters[2].Text, "\uE823", Theme.Teal,
                L.F("{0}d {1}h {2}m", (int)up.TotalDays, up.Hours, up.Minutes), L.F("Since {0:g}", DateTime.Now - up)));
            var disk = await Task.Run(SystemDetails.SystemDriveSpace);
            if (IsDisposed)
                return;
            SetUsage(_meters[1], "\uEDA2", Theme.Violet, disk.Total, disk.Available);
            _update.Text = L.F("Updated at {0:T}", DateTime.Now);
        }
        finally
        {
            _reading = false;
        }
    }

    private static void SetUsage(ShellButton b, string glyph, Color color, long total, long free)
    {
        var used = Math.Max(0, total - free);
        SetMetric(b, total > 0
            ? new Metric(b.Text, glyph, color, FormatBytes(used), L.F("of {0} used", FormatBytes(total)), 100.0 * used / total)
            : new Metric(b.Text, glyph, color, "—", L.T("Not available")));
    }

    private static void SetMetric(ShellButton b, Metric metric)
    {
        b.Tag = metric;
        b.AccessibleDescription = L.F("{0}, {1}", metric.Value, metric.Detail);
        b.Invalidate();
    }

    private void Arrange()
    {
        int Px(int n) => LogicalToDeviceUnits(n);
        int gap = Px(15), title = Px(60), section = Px(62);
        int columns = Width >= Px(820) ? 3 : 2;
        int rows = _shortcuts.Length / columns;
        var hero = Math.Clamp(Height / 4, Px(148), Px(218));
        var metrics = Math.Clamp(Height / 5 - Px(12), Px(112), Px(148));
        var tileHeight = Math.Clamp((Height - title - hero - metrics - section - rows * gap) / rows, Px(100), Px(150));
        var total = title + hero + metrics + section + (tileHeight + gap) * rows;
        _body.SuspendLayout();
        _body.Height = total;
        var w = _body.Width - (total > Height ? Px(5) : 0);
        var y = 0;
        _title.SetBounds(-Px(6), y, w / 2, Px(40));
        _refresh.SetBounds(w - Px(102), y + Px(3), Px(102), Px(35));
        _update.SetBounds(w / 2, y, w / 2 - Px(117), Px(40));
        y += title;
        _device.SetBounds(0, y, w, hero);
        y += hero + gap;
        void Row(Control[] cards, int count, int height)
        {
            for (int i = 0; i < cards.Length; i++)
            {
                int col = i % count, x = (w + gap) * col / count;
                int edge = (w + gap) * (col + 1) / count - gap;
                cards[i].SetBounds(x, y + i / count * (height + gap), edge - x, height);
            }
        }
        Row(_meters, 3, metrics);
        y += metrics;
        _quick.SetBounds(-Px(4), y, w / 2, section);
        _all.SetBounds(w - Px(130), y + (section - Px(36)) / 2, Px(130), Px(36));
        y += section;
        Row(_shortcuts, columns, tileHeight);
        _body.ResumeLayout(true);
    }

    private void PaintDevice(ShellButton b, Graphics g)
    {
        if (b.Width < 2 || b.Height < 2)
            return;
        var bounds = new RectangleF(.5f, .5f, b.Width - 1, b.Height - 1);
        using var shape = Theme.RoundedRect(bounds, b.Px(16));
        using var gradient = new LinearGradientBrush(bounds, Theme.HeroStart, Theme.HeroEnd, 10f);
        g.FillPath(gradient, shape);
        var state = g.Save();
        g.SetClip(shape);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        int artW = b.Height * _art.Width / _art.Height;
        g.DrawImage(_art, new Rectangle(b.Width - artW, 0, artW, b.Height));
        g.Restore(state);
        using var edge = new Pen(Theme.Blend(Theme.HeroStart, Theme.Blue, .18));
        g.DrawPath(edge, shape);

        int x = b.Px(28), y = (b.Height - b.Px(114)) / 2;
        var width = b.Width - b.Px(58) - artW / 2;
        g.Label(Environment.MachineName, Theme.TitleFont, Theme.Text, new Rectangle(x, y, width, b.Px(36)));
        g.Label(_os, Theme.BodyFont, Theme.SubtleText, new Rectangle(x, y + b.Px(39), width, b.Px(22)));
        var action = new Rectangle(x, y + b.Px(78), TextRenderer.MeasureText(b.Text, Theme.SemiboldFont).Width + b.Px(48), b.Px(36));
        g.Tile(action, b.Px(8), b.Highlighted ? Theme.AccentHover : Theme.Accent);
        g.Label(b.Text, Theme.SemiboldFont, Theme.TextOnAccent, new Rectangle(x + b.Px(15), action.Top, action.Width - b.Px(40), action.Height));
        g.Glyph("\uE72A", Theme.TextOnAccent, new Rectangle(action.Right - b.Px(35), action.Y, b.Px(30), action.Height));
    }

    private static void PaintMetric(ShellButton b, Graphics g)
    {
        ToolCatalog.DrawCard(b, g);
        if (b.Tag is not Metric data)
            return;
        bool compact = b.Width < b.Px(260);
        int pad = b.Px(compact ? 14 : 20);
        int y = (b.Height - b.Px(86)) / 2;
        int size = b.Px(compact ? 48 : 66);
        int right = b.Width - pad - size;
        var ring = new Rectangle(right, (b.Height - size) / 2, size, size);
        g.Glyph(data.Icon, data.Color, new Rectangle(pad, y, b.Px(18), b.Px(22)));
        g.Label(data.Title, Theme.SemiboldFont, Theme.SubtleText, new Rectangle(pad + b.Px(25), y, b.Width - pad * 2 - b.Px(25), b.Px(22)));
        int space = right - pad - b.Px(4);
        var font = compact ? Theme.HeadingFont : Theme.MetricFont;
        if (TextRenderer.MeasureText(g, data.Value, font, Size.Empty, TextFormatFlags.NoPadding).Width > space)
            font = Theme.TileFont;
        g.Label(data.Value, font, Theme.Text, new Rectangle(pad, y + b.Px(27), space, b.Px(34)));
        g.Label(data.Detail, Theme.SmallFont, Theme.SubtleText, new Rectangle(pad, y + b.Px(66), b.Width - pad * 2, b.Px(20)));
        using var stroke = new Pen(data.Color, b.Px(compact ? 4 : 6)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (data.Percent is double percent)
        {
            using var track = new Pen(Theme.Blend(Theme.Surface, data.Color, .14), stroke.Width);
            g.DrawEllipse(track, ring);
            if (percent > 0)
                g.DrawArc(stroke, ring, -90, (float)(3.6 * percent));
            g.Label(L.F("{0:0}%", percent), compact ? Theme.CaptionFont : Theme.TileFont, Theme.Text, ring, TextFormatFlags.HorizontalCenter);
        }
        else if (data.Icon == "\uE823")
        {
            using var face = new SolidBrush(Theme.Blend(Theme.Surface, data.Color, .10));
            g.FillEllipse(face, ring);
            stroke.Width = b.Px(3);
            g.DrawEllipse(stroke, ring);
            var center = new Point(ring.X + size / 2, ring.Y + size / 2);
            g.DrawLine(stroke, center, center with { Y = center.Y - size / 4 });
            g.DrawLine(stroke, center, new Point(center.X + size / 5, center.Y + size / 9));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _art.Dispose();
        }
        base.Dispose(disposing);
    }
}
