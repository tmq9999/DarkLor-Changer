using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

// 5-layer visual self-audit pass/fail grid + Keybox/PIF loader.
public class IntegrityAuditTab : UserControl
{
    public IntegrityAuditTab()
    {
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
        panel.Controls.Add(new Button { Text = Strings.Get("Btn_Audit"), Width = 170 });
        panel.Controls.Add(new Button { Text = Strings.Get("Btn_LoadPif"), Width = 150 });

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(grid, 0, 0);
        layout.Controls.Add(panel, 0, 1);
        Controls.Add(layout);
    }
}
