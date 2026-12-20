using System.Drawing.Drawing2D;

namespace WindowsUtils;

/// <summary>A native, keyboard-accessible button with custom content for the navigation and overview.</summary>
internal sealed class ShellButton : Button
{
    private readonly Action<ShellButton, Graphics> _draw;
    private bool _hover;
    private bool _pressed;

    public ShellButton(string name, Action<ShellButton, Graphics> draw, Action click)
    {
        Text = AccessibleName = name;
        _draw = draw;
        Click += (_, _) => click();
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        ResizeRedraw = true;
        Margin = Padding.Empty;
    }

    public bool Highlighted => _hover || (Focused && ShowFocusCues);
    public int Px(int value) => LogicalToDeviceUnits(value);

    protected override void OnMouseEnter(EventArgs e) { _hover = true; base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _pressed = false; base.OnMouseLeave(e); Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { _pressed = e.Button == MouseButtons.Left; base.OnMouseDown(e); Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; base.OnMouseUp(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        _draw(this, g);
        if (_pressed || (Focused && ShowFocusCues))
        {
            using var ring = Theme.RoundedRect(Rectangle.Inflate(ClientRectangle, -Px(2), -Px(2)), Px(7));
            using var pen = new Pen(Theme.Accent, Px(2));
            g.DrawPath(pen, ring);
        }
    }
}

internal static class Drawing
{
    private const TextFormatFlags Line = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
        TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;

    public static void Label(this Graphics g, string text, Font font, Color color, Rectangle box,
        TextFormatFlags alignment = TextFormatFlags.Left)
    {
        if (box.Width > 0 && box.Height > 0)
            TextRenderer.DrawText(g, text, font, box, color, Line | alignment);
    }

    public static void Glyph(this Graphics g, string glyph, Color color, Rectangle box, Font? font = null) =>
        g.Label(glyph, font ?? Theme.IconFont, color, box, TextFormatFlags.HorizontalCenter);

    public static void Tile(this Graphics g, Rectangle rect, int radius, Color fill, Color? border = null)
    {
        if (rect.Width < radius * 2 || rect.Height < radius * 2)
            return;
        using var path = Theme.RoundedRect(new RectangleF(rect.X + .5f, rect.Y + .5f, rect.Width - 1, rect.Height - 1), radius);
        using var brush = new SolidBrush(fill);
        g.FillPath(brush, path);
        if (border is Color color)
        {
            using var pen = new Pen(color);
            g.DrawPath(pen, path);
        }
    }
}
