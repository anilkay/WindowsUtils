using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

/// <summary>The same tool cards are used in Quick access and the complete, grouped list.</summary>
internal sealed class ToolCatalog : UtilityControl
{
    private readonly List<(Label Heading, ShellButton[] Cards)> _sections = [];
    private readonly Panel _list = new() { Dock = DockStyle.Top };

    public ToolCatalog(Action<string> navigate)
    {
        BackColor = Theme.Background;
        var header = new Panel { Dock = DockStyle.Top, Height = 50 };
        var back = new ShellButton(MainForm.Home, (b, g) =>
        {
            g.Tile(b.ClientRectangle, b.Px(9), b.Highlighted ? Theme.ControlHover : Theme.Surface, Theme.Border);
            g.Glyph("\uE72B", Theme.Text, b.ClientRectangle);
        }, () => navigate(MainForm.Home)) { Location = new Point(0, 4), Size = new Size(36, 36) };
        header.Controls.Add(back);
        header.Controls.Add(new Label { Text = MainForm.Catalog, Font = Theme.TitleFont, Location = new Point(48, 0), AutoSize = true });

        Color[] colors = [Theme.Amber, Theme.Blue, Theme.Teal, Theme.Violet];
        foreach (var (title, tools) in MainForm.Groups)
        {
            var heading = new Label { Text = title, Font = Theme.HeadingFont, TextAlign = ContentAlignment.MiddleLeft };
            var color = colors[_sections.Count % colors.Length];
            var cards = tools.Select(t => Card(t.Name, color, navigate)).ToArray();
            _sections.Add((heading, cards));
            _list.Controls.Add(heading);
            _list.Controls.AddRange(cards);
        }
        // AI Chat is a top-level action in the sidebar and is also reachable here.
        var assistant = new Label { Text = L.T("Assistant"), Font = Theme.HeadingFont, TextAlign = ContentAlignment.MiddleLeft };
        var chat = Card(MainForm.Assistant.Name, Theme.Violet, navigate);
        _sections.Add((assistant, [chat]));
        _list.Controls.AddRange([assistant, chat]);
        var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        viewport.Controls.Add(_list);
        Controls.Add(viewport);
        Controls.Add(header);
        _list.ClientSizeChanged += (_, _) => Arrange();
        Arrange();
    }

    private void Arrange()
    {
        int Px(int n) => LogicalToDeviceUnits(n);
        var w = _list.ClientSize.Width - Px(6);
        var columns = Math.Clamp(w / Px(270), 2, 4);
        var gap = Px(12);
        int y = 0, height = Px(116);
        _list.SuspendLayout();
        foreach (var (heading, cards) in _sections)
        {
            heading.SetBounds(0, y, w, Px(48));
            y += heading.Height;
            for (var i = 0; i < cards.Length; i++)
            {
                var x = i % columns * (w + gap) / columns;
                cards[i].SetBounds(x, y, (w + gap) / columns - gap, height);
                if ((i + 1) % columns == 0 || i == cards.Length - 1)
                    y += height + gap;
            }
        }
        _list.Height = y;
        _list.ResumeLayout(true);
    }

    internal static void DrawCard(ShellButton b, Graphics g)
    {
        var edge = b.Highlighted ? Theme.Blend(Theme.Border, Theme.Accent, .6) : Theme.Border;
        var fill = b.Highlighted ? Theme.ControlHover : Theme.Surface;
        g.Tile(b.ClientRectangle, b.Px(13), fill, edge);
    }

    internal static ShellButton Card(string name, Color color, Action<string> navigate)
    {
        var tool = MainForm.Utilities.First(t => t.Name == name);
        return new ShellButton(name, (b, g) =>
        {
            DrawCard(b, g);
            var pad = b.Px(b.Width < b.Px(280) ? 14 : 18);
            var icon = new Rectangle(pad, (b.Height - b.Px(44)) / 2, b.Px(44), b.Px(44));
            g.Tile(icon, b.Px(12), Theme.Blend(Theme.Surface, color, Theme.IsDark ? .18 : .11));
            g.Glyph(tool.Icon, color, icon, Theme.LargeIconFont);
            int x = icon.Right + b.Px(14), width = b.Width - x - b.Px(29);
            if (width <= 0)
                return;
            const TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding |
                TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl | TextFormatFlags.EndEllipsis;
            var size = new Size(width, int.MaxValue);
            var titleHeight = Math.Min(2 * Theme.TileFont.Height, TextRenderer.MeasureText(g, tool.Name, Theme.TileFont, size, flags).Height);
            var room = b.Height - titleHeight - b.Px(22);
            var detailHeight = Math.Min(room, TextRenderer.MeasureText(g, tool.Description, Theme.SmallFont, size, flags).Height);
            var y = (b.Height - titleHeight - detailHeight - b.Px(5)) / 2;
            TextRenderer.DrawText(g, tool.Name, Theme.TileFont, new Rectangle(x, y, width, titleHeight), Theme.Text, flags);
            TextRenderer.DrawText(g, tool.Description, Theme.SmallFont,
                new Rectangle(x, y + titleHeight + b.Px(5), width, detailHeight), Theme.SubtleText, flags);
            g.Glyph("\uE76C", b.Highlighted ? Theme.Accent : Theme.SubtleText,
                new Rectangle(b.Width - b.Px(30), 0, b.Px(24), b.Height), Theme.SmallIconFont);
        }, () => navigate(name)) { AccessibleDescription = tool.Description };
    }
}
