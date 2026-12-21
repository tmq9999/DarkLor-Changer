using System.Drawing;
using System.Windows.Forms;
using DarkLor.Core.Catalog;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Forms;

public sealed class DeviceCatalogForm : Form
{
    private static bool IsVi => Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase);

    private readonly IReadOnlyList<DeviceCatalogEntry> _all;
    private readonly ComboBox _cboBrand = new();
    private readonly ComboBox _cboOs = new();
    private readonly TextBox _txtSearch = new();
    private readonly Label _lblCount = new();
    private readonly DataGridView _grid = new();
    private readonly Button _btnPick = new();
    private DeviceCatalogEntry[] _visible = [];

    public DeviceCatalogEntry? SelectedDevice { get; private set; }

    public DeviceCatalogForm(IReadOnlyList<DeviceCatalogEntry> devices, string? initialBrand = null)
    {
        _all = devices;
        var vi = IsVi;
        var all = vi ? "Tất cả" : "All";
        Text = vi ? "Danh mục thiết bị DarkLor" : "DarkLor device catalog";
        Icon = DarkLorTheme.AppIcon;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(980, 600);
        MinimumSize = new Size(760, 440);
        ShowInTaskbar = false;
        BackColor = DarkLorTheme.BgApp;
        ForeColor = DarkLorTheme.TextPrimary;
        Font = DarkLorTheme.UiFont;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(16),
        };
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 3,
            Margin = Padding.Empty,
            Padding = new Padding(16),
            BackColor = DarkLorTheme.BgSurface,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        void AddFilter(string title, Control input, int column)
        {
            var label = DarkLorTheme.CreateLabel(title, bold: true);
            label.Margin = new Padding(0, 0, 0, 4);
            input.AccessibleName = title;
            input.Dock = DockStyle.Fill;
            input.Margin = new Padding(0, 0, column < 2 ? 12 : 0, 16);
            layout.Controls.Add(label, column, 0);
            if (input is TextBox field)
            {
                var frame = new InputFrame(field) { Margin = new Padding(0, 0, 0, 16), Height = 26, MinimumSize = new Size(40, 26) };
                layout.Controls.Add(frame, column, 1);
            }
            else layout.Controls.Add(input, column, 1);
        }

        DarkLorTheme.StyleCombo(_cboBrand);
        var brands = _all.Select(d => d.Brand).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Prepend(all).ToArray();
        ComboSearchHelper.Attach(_cboBrand, () => brands, multiToken: true);
        _cboBrand.Text = IsAll(initialBrand) ? all : initialBrand!.Trim();
        _cboBrand.TextChanged += (_, _) => ApplyFilter();

        DarkLorTheme.StyleCombo(_cboOs);
        var oses = _all.Select(d => d.Release).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(x => int.TryParse(x, out var n) ? n : 0).Prepend(all).ToArray();
        ComboSearchHelper.Attach(_cboOs, () => oses, multiToken: false);
        _cboOs.Text = all;
        _cboOs.TextChanged += (_, _) => ApplyFilter();

        _txtSearch.PlaceholderText = vi ? "Tên máy, model, mã thiết bị, SoC hoặc GPU" : "Name, model, device code, SoC or GPU";
        DarkLorTheme.StyleTextBox(_txtSearch);
        _txtSearch.TextChanged += (_, _) => ApplyFilter();

        AddFilter(vi ? "Hãng sản xuất" : "Manufacturer", _cboBrand, 0);
        AddFilter("Android", _cboOs, 1);
        AddFilter(vi ? "Tìm thiết bị" : "Find a device", _txtSearch, 2);

        _grid.Dock = DockStyle.Fill;
        _grid.Margin = Padding.Empty;
        _grid.AccessibleName = vi ? "Danh sách thiết bị" : "Device list";
        _grid.VirtualMode = true;
        _grid.ReadOnly = true;
        _grid.MultiSelect = false;
        DarkLorTheme.StyleGrid(_grid);
        void AddColumn(string title, int weight, int minimumWidth) =>
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = title,
                FillWeight = weight,
                MinimumWidth = minimumWidth,
                SortMode = DataGridViewColumnSortMode.NotSortable,
            });

        AddColumn(vi ? "Hãng" : "Brand", 12, 80);
        AddColumn("Model", 17, 92);
        AddColumn(vi ? "Tên máy" : "Device name", 22, 128);
        AddColumn(vi ? "Mã thiết bị" : "Code", 13, 94);
        AddColumn("Android", 9, 78);
        AddColumn("SoC", 13, 92);
        AddColumn("GPU", 14, 92);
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

        var footer = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
        _lblCount.Dock = DockStyle.Fill;
        _lblCount.ForeColor = DarkLorTheme.TextMuted;
        _lblCount.TextAlign = ContentAlignment.MiddleLeft;
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
        };
        var cancel = new Button { Text = vi ? "Hủy" : "Cancel", DialogResult = DialogResult.Cancel, Margin = new Padding(0, 0, 8, 0) };
        DarkLorTheme.StyleButton(cancel, DarkLorTheme.BgElevated, 88, 36);
        CancelButton = cancel;
        _btnPick.Text = vi ? "Chọn thiết bị" : "Select device";
        _btnPick.Margin = Padding.Empty;
        DarkLorTheme.StyleButton(_btnPick, DarkLorTheme.AccentBlue, 136, 36);
        _btnPick.Click += (_, _) =>
        {
            if (_grid.CurrentRow != null && _grid.CurrentRow.Index >= 0 && _grid.CurrentRow.Index < _visible.Length)
            {
                SelectedDevice = _visible[_grid.CurrentRow.Index];
                DialogResult = DialogResult.OK;
                Close();
            }
        };
        actions.Controls.AddRange([cancel, _btnPick]);
        footer.Controls.Add(_lblCount);
        footer.Controls.Add(actions);
        root.Controls.Add(layout, 0, 0);
        root.Controls.Add(footer, 0, 1);

        Controls.Add(root);
        ApplyFilter();
    }

    private static bool IsAll(string? value) =>
        VietnameseTextMatcher.FoldAscii(value?.Trim()) is "" or "*" or "all" or "tat ca";

    private void ApplyFilter()
    {
        var brandTokens = _cboBrand.Text.Split([',', ';', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(token => !IsAll(token)).ToArray();
        var osRaw = _cboOs.Text.Trim();
        var osFilter = IsAll(osRaw) ? null : osRaw;
        var term = _txtSearch.Text.Trim();

        _visible = _all.Where(d =>
            (brandTokens.Length == 0 || brandTokens.Any(t => VietnameseTextMatcher.MatchesContains(d.Brand, t))) &&
            (osFilter == null || d.Release.Equals(osFilter, StringComparison.OrdinalIgnoreCase)) &&
            (term.Length == 0 ||
             VietnameseTextMatcher.MatchesContains(d.Brand, term) ||
             VietnameseTextMatcher.MatchesContains(d.Model, term) ||
             VietnameseTextMatcher.MatchesContains(d.MarketName, term) ||
             VietnameseTextMatcher.MatchesContains(d.Device, term) ||
             VietnameseTextMatcher.MatchesContains(d.SocModel, term) ||
             VietnameseTextMatcher.MatchesContains(d.GlRenderer, term))).ToArray();

        _grid.RowCount = _visible.Length;
        _grid.Invalidate();
        var brandCount = _visible.Select(d => d.Brand).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        _btnPick.Enabled = _visible.Length > 0;
        if (_visible.Length == 0)
        {
            _lblCount.Text = IsVi
                ? "Không tìm thấy thiết bị. Hãy thử từ khóa hoặc bộ lọc khác."
                : "No matching devices. Try a different search or filter.";
            return;
        }
        _lblCount.Text = IsVi
            ? $"{_visible.Length:N0} / {_all.Count:N0} thiết bị  ·  {brandCount} hãng  ·  Nhấp đúp để chọn"
            : $"{_visible.Length:N0} / {_all.Count:N0} {(_all.Count == 1 ? "device" : "devices")}  ·  {brandCount} {(brandCount == 1 ? "brand" : "brands")}  ·  Double-click to select";
    }
}
