using DarkLor.Core;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

// 5-layer visual self-audit pass/fail grid + Keybox/PIF loader.
public class IntegrityAuditTab : UserControl
{
    private readonly HostServices? _services;

    public IntegrityAuditTab() : this(null) { }

    public IntegrityAuditTab(HostServices? services)
    {
        _services = services;
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AutoGenerateColumns = false,
            ReadOnly = true,
            AllowUserToAddRows = false,
        };
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Layer", Name = "Layer" });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Expected", Name = "Expected" });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Observed", Name = "Observed" });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Pass", Name = "Pass" });
        foreach (var layer in new[] { "1 build_props", "2 settings", "3 telephony", "4 runtime_services", "5 hardware_signalling" })
            grid.Rows.Add(layer, "—", "—", "—");

        var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48 };
        var auditBtn = new Button { Text = Strings.Get("Btn_Audit"), Width = 170 };
        auditBtn.Click += async (_, _) => await AuditAsync();
        var pifBtn = new Button { Text = Strings.Get("Btn_LoadPif"), Width = 150 };
        pifBtn.Click += async (_, _) => await LoadPifAsync();
        panel.Controls.Add(auditBtn);
        panel.Controls.Add(pifBtn);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(grid, 0, 0);
        layout.Controls.Add(panel, 0, 1);
        Controls.Add(layout);
    }

    private async Task AuditAsync()
    {
        if (_services == null) return;
        var serial = (await _services.DeviceManager.ScanDevicesAsync()).FirstOrDefault();
        if (serial == null) return;
        await _services.Backend.WriteAsync(serial, "audit", async (client, ct) =>
        {
            var audit = await client.RunSelfAuditAsync(ct);
            if (audit == null) throw new InvalidOperationException("no audit result");
        }, CancellationToken.None);
    }

    private async Task LoadPifAsync()
    {
        if (_services == null) return;
        using var dlg = new OpenFileDialog { Filter = "PIF/Keybox|*.json;*.xml" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        var serial = (await _services.DeviceManager.ScanDevicesAsync()).FirstOrDefault();
        if (serial == null) return;
        var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
        await _services.Backend.WriteAsync(serial, "loadpif", async (client, ct) =>
        {
            if (ext == ".xml")
            {
                await using var fs = File.OpenRead(dlg.FileName);
                await client.SetKeyboxAsync(fs, ct);
            }
            else
            {
                await client.SetPifAsync(await File.ReadAllTextAsync(dlg.FileName, ct), ct);
            }
        }, CancellationToken.None);
    }
}
