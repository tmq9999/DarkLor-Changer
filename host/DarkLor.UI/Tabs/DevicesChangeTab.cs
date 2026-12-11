using DarkLor.Core.Models;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

// Devices table + identity-change controls: SDK spoof mode, wipe mode, proxy guard, CLEAR_PROXY.
public class DevicesChangeTab : UserControl
{
    public DevicesChangeTab()
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AutoGenerateColumns = false,
            ReadOnly = true,
            AllowUserToAddRows = false,
        };
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Serial", Name = "Serial" });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Model", Name = "Model" });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Status", Name = "Status" });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Progress", Name = "Progress" });

        var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 90, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoScroll = true };

        var sdkLabel = new Label { Text = Strings.Get("Lbl_SdkMode"), AutoSize = true, Margin = new Padding(6, 10, 2, 2) };
        var sdkCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, Margin = new Padding(2, 7, 10, 2) };
        foreach (var mode in Enum.GetNames<SdkSpoofMode>()) sdkCombo.Items.Add(mode);
        sdkCombo.SelectedIndex = 0;

        var wipeLabel = new Label { Text = Strings.Get("Lbl_WipeMode"), AutoSize = true, Margin = new Padding(6, 10, 2, 2) };
        var wipeCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130, Margin = new Padding(2, 7, 10, 2) };
        wipeCombo.Items.AddRange(new object[] { "lite", "standard", "deep" });
        wipeCombo.SelectedIndex = 1;

        var changeBtn = new Button { Text = Strings.Get("Btn_Change"), Width = 150, Margin = new Padding(8, 6, 8, 2) };
        var clearProxyBtn = new Button { Text = Strings.Get("Btn_ClearProxy"), Width = 130, Margin = new Padding(8, 6, 8, 2) };
        var proxyBadge = new Label { Text = $"{Strings.Get("Lbl_ProxyStatus")}: —", AutoSize = true, Margin = new Padding(10, 10, 2, 2), ForeColor = Color.DarkGreen };

        panel.Controls.AddRange(new Control[] { sdkLabel, sdkCombo, wipeLabel, wipeCombo, changeBtn, clearProxyBtn, proxyBadge });

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(grid, 0, 0);
        layout.Controls.Add(panel, 0, 1);
        Controls.Add(layout);
    }
}
