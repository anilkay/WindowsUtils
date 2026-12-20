using System.Drawing.Drawing2D;
using System.Globalization;
using WindowsUtils.Localization;

namespace WindowsUtils;

internal sealed class Sidebar : Panel
{
    private readonly TextBox _search = new()
    {
        PlaceholderText = L.T("Search tools"),
        AccessibleName = L.T("Search tools"),
        BorderStyle = BorderStyle.None,
        BackColor = Theme.Background,
        ForeColor = Theme.Text,
        Font = Theme.BodyFont,
    };
    private readonly Panel _scroll = new() { Dock = DockStyle.Fill, AutoScroll = true, TabIndex = 2 };
    private readonly Panel _pinned = new() { Dock = DockStyle.Top, TabIndex = 1 };
    private readonly Panel _column = new() { Dock = DockStyle.Top };
    private readonly Dictionary<string, ShellButton> _links = [];
    private readonly Dictionary<string, ShellButton> _headings = [];
    private readonly HashSet<string> _expanded = [MainForm.Groups[0].Title];
    private readonly Label _empty = new()
    {
        Height = 44, Text = L.T("No matching tools"),
        TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.SubtleText,
    };
    private readonly Action<string> _navigate;
    private readonly Icon _logo = new(typeof(MainForm), "Assets.WindowsUtils.ico");
    private string _selected = "";

    public Sidebar(Action<string> navigate)
    {
        _navigate = navigate;
        BackColor = Theme.Surface;
        Padding = new Padding(12, 0, 13, 0);
        DoubleBuffered = true;
        ResizeRedraw = true;
        _pinned.Controls.Add(Link(MainForm.Home, "\uE80F", 42));
        _pinned.Controls.Add(Link(MainForm.Assistant.Name, MainForm.Assistant.Icon, 42));
        foreach (var (title, tools) in MainForm.Groups)
        {
            var heading = new ShellButton(title, (b, g) => DrawHeading(b, g, title), () =>
            {
                if (!_expanded.Remove(title))
                    _expanded.Add(title);
                Filter();
                if (_expanded.Contains(title))
                    _scroll.ScrollControlIntoView(_links[tools[^1].Name]);
                _scroll.ScrollControlIntoView(_headings[title]);
            }) { Height = 42 };
            _headings.Add(title, heading);
            _column.Controls.Add(heading);
            foreach (var tool in tools)
                _column.Controls.Add(Link(tool.Name, tool.Icon, 38));
        }
        _column.Controls.Add(_empty);
        for (var i = 0; i < _column.Controls.Count; i++)
            _column.Controls[i].TabIndex = i;
        _scroll.Controls.Add(_column);
        Controls.Add(_scroll);
        Controls.Add(_pinned);
        Controls.Add(CreateSearch());
        Controls.Add(CreateLanguagePicker());
        _pinned.Resize += (_, _) => Arrange(_pinned);
        _column.Resize += (_, _) => Arrange(_column);
        VisibleChanged += (_, _) => Filter();
        _search.TextChanged += (_, _) => Filter();
        _search.KeyDown += OnSearchKey;
        Filter();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var border = new Pen(Theme.Border);
        e.Graphics.DrawLine(border, Width - 1, 0, Width - 1, Height);
    }

    public void FocusSearch()
    {
        _search.Focus();
        _search.SelectAll();
    }

    public void FocusHome() => _links[MainForm.Home].Focus();

    public void SelectTool(string name)
    {
        if (_links.TryGetValue(_selected, out var old))
            old.Invalidate();
        _selected = name;
        foreach (var (title, tools) in MainForm.Groups)
            if (tools.Any(t => t.Name == name))
                _expanded.Add(title);

        _search.Clear();
        Filter();
        if (_links.TryGetValue(name, out var current))
        {
            current.Invalidate();
            if (current.Parent == _column)
                _scroll.ScrollControlIntoView(current);
            else
                _scroll.AutoScrollPosition = Point.Empty;
        }
    }

    private static void Arrange(Panel panel)
    {
        var y = 0;
        // When a hidden button first gets a handle, WinForms can change the z-order.
        // Keep the same reading and keyboard order after searching or expanding a group.
        foreach (var row in panel.Controls.Cast<Control>().OrderBy(row => row.TabIndex))
        {
            if (!row.Visible)
                continue;
            row.SetBounds(0, y, panel.Width, row.Height);
            y += row.Height;
        }
        panel.Height = y;
    }

    private Control CreateSearch()
    {
        var top = new Panel { Dock = DockStyle.Top, Height = 120, TabIndex = 0 };
        int Px(int value) => LogicalToDeviceUnits(value);
        var clear = new ShellButton(L.T("Clear search"), (b, g) =>
            g.Glyph("\uE711", b.Highlighted ? Theme.Accent : Theme.SubtleText, b.ClientRectangle, Theme.SmallIconFont),
            () => { _search.Clear(); FocusSearch(); }) { BackColor = Theme.Background, Visible = false, TabIndex = 1 };
        top.Controls.Add(_search);
        top.Controls.Add(clear);
        void LayoutSearch()
        {
            clear.SetBounds(top.Width - Px(35), Px(71), Px(30), Px(30));
            _search.SetBounds(Px(38), Px(86) - _search.PreferredHeight / 2,
                Math.Max(1, top.Width - Px(clear.Visible ? 76 : 100)), _search.PreferredHeight);
            top.Invalidate();
        }
        _search.TextChanged += (_, _) => { clear.Visible = _search.TextLength > 0; LayoutSearch(); };
        _search.GotFocus += (_, _) => top.Invalidate();
        _search.LostFocus += (_, _) => top.Invalidate();
        top.Resize += (_, _) => LayoutSearch();
        top.MouseDown += (_, e) => { if (e.Y >= Px(65)) FocusSearch(); };
        top.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.DrawIcon(_logo, new Rectangle(Px(8), Px(15), Px(37), Px(37)));
            g.Label(L.T("Windows Utils"), Theme.AppTitleFont, Theme.Text, new Rectangle(Px(55), 0, top.Width - Px(55), Px(66)));
            g.Tile(new Rectangle(1, Px(67), top.Width - 2, Px(38)), Px(9), Theme.Background,
                _search.Focused ? Theme.Accent : Theme.Border);
            g.Glyph("\uE721", Theme.SubtleText, new Rectangle(0, Px(67), Px(38), Px(38)));
            if (!clear.Visible)
            {
                var key = new Rectangle(top.Width - Px(55), Px(75), Px(46), Px(22));
                g.Tile(key, Px(5), Theme.Surface, Theme.Border);
                g.Label(L.T("Ctrl K"), Theme.CaptionFont, Theme.SubtleText, key, TextFormatFlags.HorizontalCenter);
            }
        };
        return top;
    }

    private ShellButton Link(string name, string icon, int height)
    {
        var link = new ShellButton(name, (b, g) =>
        {
            var selected = _selected == name;
            var bounds = Rectangle.Inflate(b.ClientRectangle, -1, -b.Px(1));
            if (selected || b.Highlighted)
                g.Tile(bounds, b.Px(8), selected ? Theme.NavSelected : Theme.NavHover);
            if (selected)
                g.Tile(new Rectangle(b.Px(1), (b.Height - b.Px(18)) / 2, b.Px(3), b.Px(18)), 1, Theme.Accent);

            var iconColor = name == MainForm.Assistant.Name ? Theme.Violet : Theme.SubtleText;
            g.Glyph(icon, selected ? Theme.Accent : iconColor, new Rectangle(0, 0, b.Px(45), b.Height));
            g.Label(name, selected ? Theme.SemiboldFont : Theme.BodyFont, selected ? Theme.Accent : Theme.Text,
                new Rectangle(b.Px(46), 0, b.Width - b.Px(49), b.Height));
        }, () => _navigate(name)) { Height = height };
        _links.Add(name, link);
        return link;
    }

    private void DrawHeading(ShellButton b, Graphics g, string title)
    {
        if (b.Highlighted)
            g.Tile(Rectangle.Inflate(b.ClientRectangle, -1, -3), b.Px(8), Theme.NavHover);
        g.Label(title.ToUpper(CultureInfo.CurrentUICulture), Theme.CaptionFont, Theme.SubtleText,
            new Rectangle(b.Px(13), 0, b.Width - b.Px(43), b.Height));
        g.Glyph(_expanded.Contains(title) ? "\uE70D" : "\uE76C", Theme.SubtleText,
            new Rectangle(b.Width - b.Px(33), 0, b.Px(25), b.Height), Theme.SmallIconFont);
    }

    private void Filter()
    {
        var query = _search.Text.Trim();
        var searching = query.Length > 0;
        bool Matches(string text) => CultureInfo.CurrentUICulture.CompareInfo.IndexOf(text, query,
            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
        var titleMatch = searching && _links.Keys.Any(Matches);
        _column.SuspendLayout();
        foreach (var (title, tools) in MainForm.Groups)
        {
            var open = _expanded.Contains(title);
            var heading = _headings[title];
            heading.Visible = !searching;
            heading.AccessibleDescription = open ? L.T("Expanded") : L.T("Collapsed");
            heading.Invalidate();
            foreach (var tool in tools)
                _links[tool.Name].Visible = searching ? Matches(tool.Name) || (!titleMatch && Matches(tool.Description)) : open;
        }
        _links[MainForm.Home].Visible = !searching || Matches(MainForm.Home);
        _links[MainForm.Assistant.Name].Visible = !searching || Matches(MainForm.Assistant.Name);
        _empty.Visible = searching && !_links.Values.Any(b => b.Visible);
        Arrange(_pinned);
        Arrange(_column);
        _column.ResumeLayout(true);
        if (searching)
            _scroll.AutoScrollPosition = Point.Empty;
    }

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode is not (Keys.Escape or Keys.Enter or Keys.Down))
            return;
        e.SuppressKeyPress = true;
        if (e.KeyCode == Keys.Escape)
            _search.Clear();
        else if (_links.Values.FirstOrDefault(b => b.Visible) is { } first)
        {
            first.Focus();
            if (e.KeyCode == Keys.Enter)
                first.PerformClick();
        }
    }

    private Control CreateLanguagePicker()
    {
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 62, TabIndex = 3, Padding = new Padding(0, 8, 0, 8) };
        var saved = LanguageSettings.Load().ValueOrDefault;
        var system = LanguageSettings.SystemUICulture;
        var systemName = system.IsNeutralCulture || system.Parent == CultureInfo.InvariantCulture
            ? system.NativeName : system.Parent.NativeName;
        var menu = new ContextMenuStrip { Font = Theme.BodyFont, BackColor = Theme.Surface, ForeColor = Theme.Text };
        footer.Disposed += (_, _) => menu.Dispose();
        var picker = new ShellButton(L.T("Language"), (b, g) =>
        {
            if (b.Highlighted)
                g.Tile(b.ClientRectangle, b.Px(8), Theme.NavHover);
            g.Glyph("\uE774", Theme.SubtleText, new Rectangle(0, 0, b.Px(45), b.Height));
            g.Label(b.Text, Theme.BodyFont, Theme.Text, new Rectangle(b.Px(46), 0, b.Width - b.Px(80), b.Height));
            g.Glyph("\uE70E", Theme.SubtleText, new Rectangle(b.Width - b.Px(33), 0, b.Px(25), b.Height), Theme.SmallIconFont);
        }, () => menu.Show(footer, new Point(0, 0), ToolStripDropDownDirection.AboveRight)) { Dock = DockStyle.Fill };
        void UpdatePicker()
        {
            var current = LanguageSettings.Effective(saved);
            picker.Text = LanguageSettings.Supported.First(s => s.Culture == current).NativeName;
            picker.AccessibleName = L.F("Language, {0}", picker.Text);
            foreach (ToolStripMenuItem item in menu.Items)
                item.Checked = (string?)item.Tag == saved;
        }
        void AddLanguage(string? culture, string title)
        {
            var item = new ToolStripMenuItem(title) { Tag = culture };
            item.Click += (_, _) =>
            {
                if (culture == saved)
                    return;
                var result = LanguageSettings.Save(culture);
                if (result.IsFailed)
                {
                    MessageBox.Show(result.Errors[0].Message, L.T("Language"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                saved = culture;
                UpdatePicker();
                if (MessageBox.Show(L.T("The new language is used after the app restarts. Restart now?"), L.T("Language"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    Application.Restart();
            };
            menu.Items.Add(item);
        }
        AddLanguage(null, L.F("Windows default ({0})", systemName));
        foreach (var (culture, nativeName) in LanguageSettings.Supported)
            AddLanguage(culture, nativeName);
        UpdatePicker();
        footer.Controls.Add(picker);
        footer.Paint += (_, e) =>
        {
            using var border = new Pen(Theme.Border);
            e.Graphics.DrawLine(border, 0, 0, footer.Width, 0);
        };
        return footer;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _logo.Dispose();
        base.Dispose(disposing);
    }
}
