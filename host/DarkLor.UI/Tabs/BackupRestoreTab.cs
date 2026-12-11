using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

public class BackupRestoreTab : UserControl
{
    public BackupRestoreTab()
    {
        var list = new ListBox { Dock = DockStyle.Fill };
        var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48 };
        panel.Controls.Add(new Button { Text = Strings.Get("Btn_Backup"), Width = 130 });
        panel.Controls.Add(new Button { Text = Strings.Get("Btn_Restore"), Width = 130 });

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(list, 0, 0);
        layout.Controls.Add(panel, 0, 1);
        Controls.Add(layout);
    }
}
