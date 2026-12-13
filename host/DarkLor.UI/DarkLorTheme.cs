using System.Drawing;
using System.Windows.Forms;

namespace DarkLor.UI;

/// <summary>
/// Centralized dark engineering theme for DarkLor Changer desktop UI.
/// </summary>
public static class DarkLorTheme
{
    public static readonly Color BgWindow = Color.FromArgb(15, 20, 27);
    public static readonly Color BgApp = BgWindow;
    public static readonly Color BgHeader = Color.FromArgb(19, 25, 34);
    public static readonly Color BgSurface = Color.FromArgb(22, 29, 39);
    public static readonly Color BgElevated = Color.FromArgb(30, 40, 54);
    public static readonly Color BgInput = Color.FromArgb(18, 24, 33);
    public static readonly Color Border = Color.FromArgb(46, 60, 79);
    public static readonly Color TextPrimary = Color.FromArgb(232, 238, 245);
    public static readonly Color TextMuted = Color.FromArgb(148, 163, 184);
    public static readonly Color AccentBlue = Color.FromArgb(37, 99, 235);
    public static readonly Color AccentBlueHover = Color.FromArgb(29, 78, 216);
    public static readonly Color AccentTeal = Color.FromArgb(13, 148, 136);
    public static readonly Color Success = Color.FromArgb(22, 163, 74);
    public static readonly Color AccentGreen = Success;
    public static readonly Color Warning = Color.FromArgb(217, 119, 6);
    public static readonly Color AccentAmber = Warning;
    public static readonly Color Danger = Color.FromArgb(220, 38, 38);
    public static readonly Color AccentRed = Danger;
    public static readonly Color GridAlt = Color.FromArgb(26, 35, 47);
    public static readonly Color GridSelection = Color.FromArgb(37, 74, 132);

    public static readonly Font FontUi = new("Segoe UI", 9.25f, FontStyle.Regular);
    public static readonly Font UiFont = FontUi;
    public static readonly Font FontUiBold = new("Segoe UI", 9.25f, FontStyle.Bold);
    public static readonly Font BoldFont = FontUiBold;
    public static readonly Font FontSection = new("Segoe UI", 9.5f, FontStyle.Bold);
    public static readonly Font FontTitle = new("Segoe UI", 12.5f, FontStyle.Bold);
    public static readonly Font TitleFont = FontTitle;
    public static readonly Font SmallFont = new("Segoe UI", 8.5f, FontStyle.Regular);
    public static readonly Font FontMono = new("Consolas", 9f, FontStyle.Regular);
    public static readonly Font MonoFont = FontMono;

    public static void StyleButton(Button btn, Color bg, int width = 0, int height = 30)
    {
        btn.UseMnemonic = false;
        btn.FlatStyle = FlatStyle.Flat;
        btn.BackColor = bg;
        btn.ForeColor = TextPrimary;
        btn.Font = bg != BgElevated ? FontUiBold : FontUi;
        btn.Height = height;
        if (width > 0) btn.Width = width;
        btn.Cursor = Cursors.Hand;
        btn.FlatAppearance.BorderColor = bg != BgElevated ? bg : Border;
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.MouseOverBackColor = ControlPaint.Light(bg, 0.12f);
    }

    public static void StyleTextBox(TextBox tb)
    {
        tb.BackColor = BgInput;
        tb.ForeColor = TextPrimary;
        tb.BorderStyle = BorderStyle.FixedSingle;
        tb.Font = FontUi;
    }

    public static void StyleCombo(ComboBox cb)
    {
        cb.BackColor = BgInput;
        cb.ForeColor = TextPrimary;
        cb.FlatStyle = FlatStyle.Flat;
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
        box.ForeColor = Color.FromArgb(125, 211, 252);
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
                ForeColor = Color.FromArgb(125, 211, 252),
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
        ForeColor = Color.FromArgb(125, 211, 252),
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
            UseMnemonic = false,
            FlatStyle = FlatStyle.Flat,
            BackColor = fill,
            ForeColor = TextPrimary,
            Font = bg.HasValue ? FontUiBold : FontUi,
            Height = height,
            AutoSize = width <= 0,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = width > 0 ? new Size(width, height) : new Size(0, height),
            Padding = new Padding(10, 0, 10, 0),
            Cursor = Cursors.Hand,
            Margin = new Padding(3),
        };
        if (width > 0) btn.Width = width;
        btn.FlatAppearance.BorderColor = bg.HasValue ? fill : Border;
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.MouseOverBackColor = ControlPaint.Light(fill, 0.12f);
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
        BackColor = readOnly ? BgSurface : BgInput,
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
        FlatStyle = FlatStyle.Flat,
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
        grid.BackgroundColor = BgWindow;
        grid.BorderStyle = BorderStyle.None;
        grid.GridColor = Border;
        grid.EnableHeadersVisualStyles = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.RowHeadersVisible = false;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.RowTemplate.Height = 28;
        grid.ColumnHeadersHeight = 32;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;

        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = BgElevated,
            ForeColor = TextPrimary,
            Font = FontUiBold,
            Alignment = DataGridViewContentAlignment.MiddleLeft,
            Padding = new Padding(6, 0, 6, 0),
        };
        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = BgSurface,
            ForeColor = TextPrimary,
            SelectionBackColor = GridSelection,
            SelectionForeColor = Color.White,
            Font = FontUi,
            Padding = new Padding(6, 0, 6, 0),
        };
        grid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = GridAlt,
            ForeColor = TextPrimary,
            SelectionBackColor = GridSelection,
            SelectionForeColor = Color.White,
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
