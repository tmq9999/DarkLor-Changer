using System.Drawing;
using System.Windows.Forms;

namespace DarkLor.UI;

/// <summary>
/// Clean, bright, familiar Windows / MiChanger-inspired light theme for DarkLor Changer.
/// Neutral surfaces and buttons by default; blue reserved for primary CTA, red only for destructive wipe.
/// </summary>
public static class DarkLorTheme
{
    public static readonly Color BgWindow = Color.FromArgb(243, 245, 248);     // #F3F5F8
    public static readonly Color BgApp = BgWindow;
    public static readonly Color BgHeader = Color.FromArgb(255, 255, 255);     // #FFFFFF
    public static readonly Color BgSurface = Color.FromArgb(255, 255, 255);    // #FFFFFF
    public static readonly Color BgElevated = Color.FromArgb(246, 248, 250);   // #F6F8FA
    public static readonly Color BgInput = Color.FromArgb(255, 255, 255);      // #FFFFFF
    public static readonly Color BgReadOnly = Color.FromArgb(248, 250, 252);   // #F8FAFC
    public static readonly Color Border = Color.FromArgb(208, 215, 222);       // #D0D7DE
    public static readonly Color TextPrimary = Color.FromArgb(31, 35, 40);     // #1F2328
    public static readonly Color TextMuted = Color.FromArgb(87, 96, 106);      // #57606A
    public static readonly Color AccentBlue = Color.FromArgb(9, 105, 218);     // #0969DA
    public static readonly Color AccentBlueHover = Color.FromArgb(5, 80, 174); // #0550AE
    public static readonly Color AccentTeal = Color.FromArgb(15, 118, 110);    // #0F766E
    public static readonly Color Success = Color.FromArgb(26, 127, 55);        // #1A7F37
    public static readonly Color AccentGreen = Success;
    public static readonly Color Warning = Color.FromArgb(154, 103, 0);        // #9A6700
    public static readonly Color AccentAmber = Warning;
    public static readonly Color Danger = Color.FromArgb(207, 34, 46);         // #CF222E
    public static readonly Color AccentRed = Danger;
    public static readonly Color GridAlt = Color.FromArgb(248, 250, 252);      // #F8FAFC
    public static readonly Color GridSelection = Color.FromArgb(219, 234, 254);// #DBEAFE

    public static readonly Font FontUi = new("Segoe UI", 9.25f, FontStyle.Regular);
    public static readonly Font UiFont = FontUi;
    public static readonly Font FontUiBold = new("Segoe UI", 9.25f, FontStyle.Bold);
    public static readonly Font BoldFont = FontUiBold;
    public static readonly Font FontSection = new("Segoe UI", 9.25f, FontStyle.Bold);
    public static readonly Font FontTitle = new("Segoe UI", 12f, FontStyle.Bold);
    public static readonly Font TitleFont = FontTitle;
    public static readonly Font SmallFont = new("Segoe UI", 8.5f, FontStyle.Regular);
    public static readonly Font FontMono = new("Consolas", 9f, FontStyle.Regular);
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
        btn.BackColor = bg;
        btn.ForeColor = darkFill ? Color.White : TextPrimary;
        btn.Font = darkFill ? FontUiBold : FontUi;
        btn.Height = height;
        if (width > 0) btn.Width = width;
        btn.Cursor = Cursors.Hand;
        btn.FlatAppearance.BorderColor = darkFill ? ControlPaint.Dark(bg, 0.08f) : Border;
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.MouseOverBackColor = darkFill
            ? ControlPaint.Dark(bg, 0.06f)
            : Color.FromArgb(234, 238, 242);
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
        box.Font = FontSection;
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

    public static GroupBox CreateGroup(string title) => new()
    {
        Text = title,
        BackColor = BgSurface,
        ForeColor = TextPrimary,
        Font = FontSection,
        Padding = new Padding(8, 6, 8, 8),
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
            Padding = new Padding(10, 0, 10, 0),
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
        grid.BorderStyle = BorderStyle.FixedSingle;
        grid.GridColor = Color.FromArgb(226, 232, 240);
        grid.EnableHeadersVisualStyles = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.RowHeadersVisible = false;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.RowTemplate.Height = 28;
        grid.ColumnHeadersHeight = 30;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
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
}
