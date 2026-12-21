using System.Drawing;
using System.Windows.Forms;

namespace DarkLor.UI;

public static class DarkLorTheme
{
    public static readonly Color BgWindow = Color.FromArgb(244, 246, 249);
    public static readonly Color BgApp = BgWindow;
    public static readonly Color BgHeader = Color.White;
    public static readonly Color BgSurface = Color.White;
    public static readonly Color BgElevated = Color.FromArgb(246, 248, 251);
    public static readonly Color BgInput = Color.White;
    public static readonly Color BgReadOnly = Color.FromArgb(246, 248, 250);
    public static readonly Color Border = Color.FromArgb(219, 225, 233);
    public static readonly Color InputBorder = Color.FromArgb(194, 204, 216);
    public static readonly Color TextPrimary = Color.FromArgb(29, 41, 60);
    public static readonly Color TextMuted = Color.FromArgb(81, 98, 119);
    public static readonly Color AccentBlue = Color.FromArgb(35, 91, 193);
    public static readonly Color AccentBlueHover = Color.FromArgb(26, 71, 157);
    public static readonly Color AccentTeal = AccentBlue;
    public static readonly Color Success = Color.FromArgb(29, 112, 82);
    public static readonly Color AccentGreen = Success;
    public static readonly Color Warning = Color.FromArgb(140, 87, 14);
    public static readonly Color AccentAmber = Warning;
    public static readonly Color Danger = Color.FromArgb(168, 49, 49);
    public static readonly Color AccentRed = Danger;
    public static readonly Color GridAlt = Color.FromArgb(250, 251, 253);
    public static readonly Color GridSelection = Color.FromArgb(230, 239, 254);

    public static readonly Font FontUi = new("Segoe UI", 9.5f);
    public static readonly Font UiFont = FontUi;
    public static readonly Font FontUiBold = new("Segoe UI Semibold", 9.5f);
    public static readonly Font BoldFont = FontUiBold;
    public static readonly Font FontSection = new("Segoe UI Semibold", 10.5f);
    public static readonly Font FontTitle = new("Segoe UI Semibold", 13f);
    public static readonly Font TitleFont = FontTitle;
    public static readonly Font SmallFont = new("Segoe UI", 9f);
    public static readonly Font FontMono = new("Consolas", 9.5f);
    public static readonly Font MonoFont = FontMono;

    public static bool IsDarkFill(Color c)
    {
        double lum = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
        return lum < 155.0;
    }

    public static void StyleButton(Button btn, Color bg, int width = 0, int height = 30)
    {
        bool darkFill = IsDarkFill(bg);
        btn.UseMnemonic = false;
        btn.FlatStyle = FlatStyle.Flat;
        btn.BackColor = bg == BgElevated ? BgSurface : bg;
        btn.UseVisualStyleBackColor = false;
        btn.ForeColor = darkFill ? Color.White : TextPrimary;
        btn.Font = darkFill ? FontUiBold : FontUi;
        btn.Height = height;
        if (width > 0) btn.Width = width;
        btn.Cursor = Cursors.Hand;
        btn.FlatAppearance.BorderColor = darkFill ? bg : InputBorder;
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.MouseOverBackColor = darkFill ? AccentBlueHover : BgElevated;
        btn.FlatAppearance.MouseDownBackColor = darkFill ? ControlPaint.Dark(bg, 0.14f) : GridSelection;
        btn.Paint -= PaintInactiveButton;
        btn.Paint += PaintInactiveButton;
    }

    private static void PaintInactiveButton(object? sender, PaintEventArgs e)
    {
        if (sender is not Button { Enabled: false } button || button.Width < 3 || button.Height < 3) return;
        e.Graphics.Clear(BgReadOnly);
        using var border = new Pen(Border);
        e.Graphics.DrawRectangle(border, 0, 0, button.Width - 1, button.Height - 1);
        TextRenderer.DrawText(e.Graphics, button.Text, button.Font, button.ClientRectangle,
            TextMuted, TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter |
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    public static void StyleDestructive(Button btn)
    {
        btn.BackColor = BgSurface;
        btn.ForeColor = Danger;
        btn.FlatAppearance.BorderColor = Color.FromArgb(230, 205, 205);
        btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(255, 245, 245);
        btn.FlatAppearance.MouseDownBackColor = Color.FromArgb(253, 232, 232);
    }

    public static void StyleTextBox(TextBox tb)
    {
        tb.BackColor = tb.ReadOnly ? BgReadOnly : BgInput;
        tb.ForeColor = TextPrimary;
        tb.BorderStyle = BorderStyle.FixedSingle;
        tb.Font = FontUi;
    }

    public static void StyleCombo(ComboBox cb)
    {
        cb.BackColor = BgInput;
        cb.ForeColor = TextPrimary;
        cb.FlatStyle = FlatStyle.Standard;
        cb.Font = FontUi;
        cb.Resize += (_, _) =>
        {
            if (cb.IsHandleCreated && cb.DropDownStyle != ComboBoxStyle.DropDownList && !cb.Focused)
                cb.Select(0, 0);
        };
        cb.HandleCreated += (_, _) =>
        {
            if (cb.DropDownStyle == ComboBoxStyle.DropDownList) return;
            cb.BeginInvoke(() =>
            {
                if (!cb.IsDisposed && cb.IsHandleCreated && !cb.Focused)
                    cb.Select(0, 0);
            });
        };
    }

    public static void StyleCheckBox(CheckBox chk)
    {
        chk.AutoSize = true;
        chk.ForeColor = TextPrimary;
        chk.BackColor = Color.Transparent;
        chk.Font = FontUi;
    }

    public static void StyleGroupBox(GroupBox box)
    {
        box.BackColor = BgSurface;
        box.ForeColor = TextPrimary;
        box.Font = box is SectionBox ? FontUi : FontSection;
    }

    public static Label MakeMutedLabel(string text) => new()
    {
        Text = text,
        UseMnemonic = false,
        AutoSize = true,
        ForeColor = TextMuted,
        BackColor = Color.Transparent,
        Font = FontUi,
    };

    public static void StyleControl(Control control)
    {
        control.BackColor = BgWindow;
        control.ForeColor = TextPrimary;
        control.Font = FontUi;
    }

    public static Panel CreateCard(string? title = null, Padding? padding = null)
    {
        var card = new Panel
        {
            BackColor = BgSurface,
            ForeColor = TextPrimary,
            Padding = padding ?? new Padding(10),
            Margin = new Padding(4),
        };
        if (!string.IsNullOrWhiteSpace(title))
        {
            var header = new Label
            {
                Text = title,
                Dock = DockStyle.Top,
                Height = 24,
                Font = FontSection,
                ForeColor = TextPrimary,
                TextAlign = ContentAlignment.MiddleLeft,
            };
            card.Controls.Add(header);
        }
        return card;
    }

    public static GroupBox CreateGroup(string title) => new SectionBox()
    {
        Text = title,
        BackColor = BgSurface,
        ForeColor = TextPrimary,
        Font = FontUi,
        Margin = new Padding(4),
    };

    public static Button CreateButton(string text, Color? bg = null, int width = 0, int height = 32)
    {
        var fill = bg ?? BgElevated;
        var btn = new Button
        {
            Text = text,
            AutoSize = width <= 0,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = width > 0 ? new Size(width, height) : new Size(0, height),
            Padding = width <= 0 ? new Padding(10, 0, 10, 0) : Padding.Empty,
            Margin = new Padding(3),
        };
        StyleButton(btn, fill, width, height);
        return btn;
    }

    public static Label CreateLabel(string text, bool muted = false, bool bold = false) => new()
    {
        Text = text,
        UseMnemonic = false,
        AutoSize = true,
        ForeColor = muted ? TextMuted : TextPrimary,
        Font = bold ? FontUiBold : FontUi,
        BackColor = Color.Transparent,
        Margin = new Padding(4, 6, 4, 2),
    };

    public static TextBox CreateTextBox(string placeholder = "", int width = 180, bool readOnly = false, bool mono = false) => new()
    {
        PlaceholderText = placeholder,
        Width = width,
        ReadOnly = readOnly,
        BackColor = readOnly ? BgReadOnly : BgInput,
        ForeColor = TextPrimary,
        BorderStyle = BorderStyle.FixedSingle,
        Font = mono ? FontMono : FontUi,
        Margin = new Padding(3, 4, 6, 4),
    };

    public static ComboBox CreateCombo(int width = 150, ComboBoxStyle style = ComboBoxStyle.DropDownList) => new()
    {
        DropDownStyle = style,
        Width = width,
        BackColor = BgInput,
        ForeColor = TextPrimary,
        FlatStyle = FlatStyle.Standard,
        Font = FontUi,
        Margin = new Padding(3, 4, 8, 4),
    };

    public static CheckBox CreateCheckBox(string text, bool isChecked = false) => new()
    {
        Text = text,
        Checked = isChecked,
        AutoSize = true,
        ForeColor = TextPrimary,
        BackColor = Color.Transparent,
        Font = FontUi,
        Margin = new Padding(4, 6, 8, 4),
    };

    public static NumericUpDown CreateNumeric(decimal min, decimal max, decimal val, int width = 72) => new()
    {
        Minimum = min,
        Maximum = max,
        Value = Math.Clamp(val, min, max),
        Width = width,
        BackColor = BgInput,
        ForeColor = TextPrimary,
        BorderStyle = BorderStyle.FixedSingle,
        Font = FontUi,
        Margin = new Padding(3, 4, 8, 4),
    };

    public static void StyleGrid(DataGridView grid)
    {
        grid.BackgroundColor = BgSurface;
        grid.BorderStyle = BorderStyle.None;
        grid.GridColor = Border;
        grid.EnableHeadersVisualStyles = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.RowHeadersVisible = false;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.RowTemplate.Height = 34;
        grid.ColumnHeadersHeight = 33;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;

        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = BgElevated,
            ForeColor = TextPrimary,
            SelectionBackColor = BgElevated,
            SelectionForeColor = TextPrimary,
            Font = FontUiBold,
            Alignment = DataGridViewContentAlignment.MiddleLeft,
            Padding = new Padding(6, 0, 6, 0),
        };
        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = BgSurface,
            ForeColor = TextPrimary,
            SelectionBackColor = GridSelection,
            SelectionForeColor = TextPrimary,
            Font = FontUi,
            Padding = new Padding(6, 0, 6, 0),
        };
        grid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = GridAlt,
            ForeColor = TextPrimary,
            SelectionBackColor = GridSelection,
            SelectionForeColor = TextPrimary,
            Font = FontUi,
            Padding = new Padding(6, 0, 6, 0),
        };
    }

    public static void StyleListBox(ListBox box)
    {
        box.BackColor = BgInput;
        box.ForeColor = TextPrimary;
        box.BorderStyle = BorderStyle.FixedSingle;
        box.Font = FontMono;
    }

    public static string? ResolveAssetPath(string relativePath)
    {
        var local = Path.Combine(AppContext.BaseDirectory, "Assets", relativePath);
        if (File.Exists(local)) return local;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var repo = Path.Combine(dir.FullName, "host", "Assets", relativePath);
            if (File.Exists(repo)) return repo;
            var direct = Path.Combine(dir.FullName, "Assets", relativePath);
            if (File.Exists(direct)) return direct;
            dir = dir.Parent;
        }
        return null;
    }

    private static readonly Lazy<Icon?> s_appIcon = new(LoadEmbeddedIcon);
    private static readonly Lazy<Image?> s_appLogo = new(LoadEmbeddedLogo);

    public static Icon? AppIcon => s_appIcon.Value;
    public static Image? AppLogo => s_appLogo.Value;

    private static Stream? OpenEmbeddedResource(string suffix)
    {
        var asm = typeof(DarkLorTheme).Assembly;
        var name = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        return name == null ? null : asm.GetManifestResourceStream(name);
    }

    private static Icon? LoadEmbeddedIcon()
    {
        try
        {
            using var stream = OpenEmbeddedResource("darklor.ico");
            if (stream != null)
                return new Icon(stream);
            var file = ResolveAssetPath(Path.Combine("..", "DarkLor.UI", "Resources", "darklor.ico"));
            return file != null ? new Icon(file) : null;
        }
        catch
        {
            return null;
        }
    }

    private static Image? LoadEmbeddedLogo()
    {
        try
        {
            using var stream = OpenEmbeddedResource("darklor-logo.png");
            if (stream != null)
            {
                using var decoded = Image.FromStream(stream);
                return new Bitmap(decoded);
            }
            var file = ResolveAssetPath(Path.Combine("..", "DarkLor.UI", "Resources", "darklor-logo.png"));
            if (file == null) return null;
            using var fileDecoded = Image.FromFile(file);
            return new Bitmap(fileDecoded);
        }
        catch
        {
            return null;
        }
    }
}
