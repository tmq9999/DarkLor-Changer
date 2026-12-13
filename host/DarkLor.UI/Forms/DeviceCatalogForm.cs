using System.Drawing;
using System.Windows.Forms;
using DarkLor.Core.Catalog;

namespace DarkLor.UI.Forms;

// Fast virtualized searchable browser over all 4,091 device profiles (modeled after MiChangerPro's
// PublicDeviceCatalogForm, upgraded with OS filter, SoC/GPU columns, and double-click select).
public sealed class DeviceCatalogForm : Form
{
    private readonly IReadOnlyList<DeviceCatalogEntry> _all;
    private readonly ComboBox _cboBrand = new();
    private readonly ComboBox _cboOs = new();
    private readonly TextBox _txtSearch = new();
    private readonly Label _lblCount = new();
    private readonly DataGridView _grid = new();
    private DeviceCatalogEntry[] _visible = [];

    public DeviceCatalogEntry? SelectedDevice { get; private set; }

    public DeviceCatalogForm(IReadOnlyList<DeviceCatalogEntry> devices, string? initialBrand = null)
    {
        _all = devices;
        Text = $"Danh mục thiết bị DarkLor ({devices.Count:N0} máy)";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(980, 600);
        MinimumSize = new Size(760, 440);
        ShowInTaskbar = false;
        BackColor = DarkLorTheme.BgApp;
        ForeColor = DarkLorTheme.TextPrimary;
        Font = DarkLorTheme.UiFont;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 4,
            Padding = new Padding(12),
            BackColor = DarkLorTheme.BgApp,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60f));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

        layout.Controls.Add(DarkLorTheme.MakeMutedLabel("Hãng (gõ để lọc)"), 0, 0);
        layout.Controls.Add(DarkLorTheme.MakeMutedLabel("Android OS"), 1, 0);
        layout.Controls.Add(DarkLorTheme.MakeMutedLabel("Tìm theo Model, Tên máy, Code, SoC, GPU"), 2, 0);

        _cboBrand.Dock = DockStyle.Fill;
        DarkLorTheme.StyleCombo(_cboBrand);
        var brands = _all.Select(d => d.Brand).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Prepend("All").ToArray();
        ComboSearchHelper.Attach(_cboBrand, () => brands, multiToken: true);
        _cboBrand.Text = string.IsNullOrWhiteSpace(initialBrand) ? "All" : initialBrand;
        _cboBrand.TextChanged += (_, _) => ApplyFilter();

        _cboOs.Dock = DockStyle.Fill;
        DarkLorTheme.StyleCombo(_cboOs);
        var oses = _all.Select(d => d.Release).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(x => int.TryParse(x, out var n) ? n : 0).Prepend("All").ToArray();
        ComboSearchHelper.Attach(_cboOs, () => oses, multiToken: false);
        _cboOs.Text = "All";
        _cboOs.TextChanged += (_, _) => ApplyFilter();

        _txtSearch.Dock = DockStyle.Fill;
        _txtSearch.PlaceholderText = "Vd: Xiaomi 15, 24129PN74G, Galaxy S24, Pixel 9, Adreno 750...";
        DarkLorTheme.StyleTextBox(_txtSearch);
        _txtSearch.TextChanged += (_, _) => ApplyFilter();

        layout.Controls.Add(_cboBrand, 0, 1);
        layout.Controls.Add(_cboOs, 1, 1);
        layout.Controls.Add(_txtSearch, 2, 1);

        _grid.Dock = DockStyle.Fill;
        _grid.VirtualMode = true;
        _grid.ReadOnly = true;
        _grid.MultiSelect = false;
        DarkLorTheme.StyleGrid(_grid);
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Brand", FillWeight = 13, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Model", FillWeight = 18, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Market Name", FillWeight = 22, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Device", FillWeight = 12, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "OS", FillWeight = 7, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "SoC", FillWeight = 14, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "GPU", FillWeight = 14, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _visible.Length) return;
            var d = _visible[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => d.Brand,
                1 => d.Model,
                2 => d.MarketName,
                3 => d.Device,
                4 => d.Release,
                5 => d.SocModel,
                _ => d.GlRenderer,
            };
        };
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.RowIndex < _visible.Length)
            {
                SelectedDevice = _visible[e.RowIndex];
                DialogResult = DialogResult.OK;
                Close();
            }
        };
        layout.Controls.Add(_grid, 0, 2);
        layout.SetColumnSpan(_grid, 3);

        var footer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 0) };
        _lblCount.Dock = DockStyle.Fill;
        _lblCount.ForeColor = DarkLorTheme.TextMuted;
        _lblCount.TextAlign = ContentAlignment.MiddleLeft;
        var btnPick = new Button { Text = "Chọn thiết bị này", Dock = DockStyle.Right };
        DarkLorTheme.StyleButton(btnPick, DarkLorTheme.AccentBlue, 140, 30);
        btnPick.Click += (_, _) =>
        {
            if (_grid.CurrentRow != null && _grid.CurrentRow.Index >= 0 && _grid.CurrentRow.Index < _visible.Length)
            {
                SelectedDevice = _visible[_grid.CurrentRow.Index];
                DialogResult = DialogResult.OK;
                Close();
            }
        };
        footer.Controls.Add(_lblCount);
        footer.Controls.Add(btnPick);
        layout.Controls.Add(footer, 0, 3);
        layout.SetColumnSpan(footer, 3);

        Controls.Add(layout);
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var brandRaw = _cboBrand.Text.Trim();
        var brandTokens = (string.IsNullOrEmpty(brandRaw) || brandRaw.Equals("All", StringComparison.OrdinalIgnoreCase))
            ? Array.Empty<string>()
            : brandRaw.Split([',', ';', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var osRaw = _cboOs.Text.Trim();
        var osFilter = (string.IsNullOrEmpty(osRaw) || osRaw.Equals("All", StringComparison.OrdinalIgnoreCase)) ? null : osRaw;
        var term = _txtSearch.Text.Trim();

        _visible = _all.Where(d =>
            (brandTokens.Length == 0 || brandTokens.Any(t => d.Brand.Contains(t, StringComparison.OrdinalIgnoreCase))) &&
            (osFilter == null || d.Release.Equals(osFilter, StringComparison.OrdinalIgnoreCase)) &&
            (term.Length == 0 ||
             d.Brand.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             d.Model.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             d.MarketName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             d.Device.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             d.SocModel.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             d.GlRenderer.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();

        _grid.RowCount = _visible.Length;
        _grid.Invalidate();
        var brandCount = _visible.Select(d => d.Brand).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        _lblCount.Text = $"Hiển thị {_visible.Length:N0} / {_all.Count:N0} máy · {brandCount} hãng (Double-click dòng để chọn)";
    }
}
