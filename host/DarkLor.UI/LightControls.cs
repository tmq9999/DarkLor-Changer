using System.Drawing.Drawing2D;

namespace DarkLor.UI;

// Keep the GroupBox accessibility role, child tab order and native layout.
internal sealed class SectionBox : GroupBox
{
    [System.ComponentModel.DefaultValue(true)]
    internal bool HasHeader { get; init; } = true;

    // Native GroupBox reserves a line of text even with an empty caption.
    public override Rectangle DisplayRectangle => HasHeader ? base.DisplayRectangle
        : new Rectangle(Padding.Left, Padding.Top, Math.Max(0, ClientSize.Width - Padding.Horizontal),
            Math.Max(0, ClientSize.Height - Padding.Vertical));

    public SectionBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint, true);
        BackColor = DarkLorTheme.BgSurface;
        ForeColor = DarkLorTheme.TextPrimary;
        Font = DarkLorTheme.UiFont;
        Padding = new Padding(14, 22, 14, 12);
        Margin = Padding.Empty;
        Dock = DockStyle.Fill;
    }

    // Header accessories live outside the GroupBox display rectangle.
    public void AddAccessory(Control item, int width, int height = 28)
    {
        item.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        item.Dock = DockStyle.None;
        item.AutoSize = false;
        Controls.Add(item);
        void Place()
        {
            int w = LogicalToDeviceUnits(width), h = LogicalToDeviceUnits(height);
            item.SetBounds(Width - LogicalToDeviceUnits(16) - w, (LogicalToDeviceUnits(40) - h) / 2, w, h);
        }
        Resize += (_, _) => Place();
        Place();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Width < 8 || Height < 8) return;
        var bounds = new RectangleF(.5f, .5f, Width - 1.1f, Height - 1.1f);
        g.Clear(Parent?.BackColor ?? DarkLorTheme.BgApp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = new GraphicsPath();
        path.AddRoundedRectangle(bounds, new SizeF(LogicalToDeviceUnits(7), LogicalToDeviceUnits(7)));
        using var surface = new SolidBrush(BackColor);
        using var line = new Pen(DarkLorTheme.Border);
        g.FillPath(surface, path);
        g.DrawPath(line, path);
        if (!HasHeader) return;
        var inset = LogicalToDeviceUnits(16);
        TextRenderer.DrawText(g, Text, DarkLorTheme.FontSection,
            new Rectangle(inset, 0, Math.Max(0, Width - 2 * inset), LogicalToDeviceUnits(40)),
            ForeColor, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }
}

// A real text box stays inside the frame for IME, text selection, copy and keyboard focus.
internal sealed class InputFrame : Panel
{
    private readonly TextBox _field;
    private readonly int _inset;
    public InputFrame(TextBox field, int horizontalInset = 8)
    {
        _field = field;
        _inset = horizontalInset;
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = field.ReadOnly ? DarkLorTheme.BgReadOnly : DarkLorTheme.BgInput;
        field.BackColor = BackColor;
        field.BorderStyle = BorderStyle.None;
        field.Dock = DockStyle.None;
        field.Margin = Padding.Empty;
        field.GotFocus += (_, _) => Invalidate();
        field.LostFocus += (_, _) => Invalidate();
        Controls.Add(field);
        Dock = DockStyle.Fill;
        Margin = new Padding(0, 2, 0, 2);
        Click += (_, _) => field.Focus();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_field == null) return;
        var inset = LogicalToDeviceUnits(_inset);
        _field.SetBounds(inset, Math.Max(0, (Height - _field.PreferredHeight) / 2),
            Math.Max(1, Width - 2 * inset), _field.PreferredHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 6 || Height < 6 || (_field.ReadOnly && !ContainsFocus)) return;
        using var pen = new Pen(ContainsFocus ? DarkLorTheme.AccentBlue : DarkLorTheme.InputBorder);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}

internal sealed class NavigationButton : Button
{
    private readonly string _glyph;
    private static readonly Font IconFont = new("Segoe MDL2 Assets", 12f);
    private bool _hover;
    private bool _selected;
    public NavigationButton(string glyph)
    {
        _glyph = glyph;
        Cursor = Cursors.Hand;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseMnemonic = false;
        Font = DarkLorTheme.BoldFont;
        ForeColor = DarkLorTheme.TextPrimary;
        BackColor = DarkLorTheme.BgHeader;
        AccessibleRole = AccessibleRole.PageTab;
    }
    public void MarkSelected(bool selected)
    {
        _selected = selected;
        AccessibleDescription = selected ? (Localization.Strings.CurrentCulture.StartsWith("vi") ? "Đang mở" : "Selected") : "";
        Invalidate();
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_hover ? DarkLorTheme.BgElevated : BackColor);
        var color = _selected ? DarkLorTheme.AccentBlue : DarkLorTheme.TextMuted;
        const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
        var glyphSpace = LogicalToDeviceUnits(25);
        var labelWidth = TextRenderer.MeasureText(g, Text, Font, Size.Empty, flags).Width;
        int x = Math.Max(LogicalToDeviceUnits(4), (Width - labelWidth - glyphSpace) / 2);
        TextRenderer.DrawText(g, _glyph, IconFont, new Rectangle(x, 0, glyphSpace, Height), color, flags);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(x + glyphSpace, 0, Math.Max(1, Width - x - glyphSpace), Height),
            color, flags | TextFormatFlags.EndEllipsis);
        if (_selected)
        {
            using var b = new SolidBrush(color);
            int line = LogicalToDeviceUnits(3);
            g.FillRectangle(b, x, Height - line, Math.Max(1, Width - x * 2), line);
        }
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -4, -6));
    }
}
