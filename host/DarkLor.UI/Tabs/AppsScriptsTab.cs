using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

public class AppsScriptsTab : UserControl
{
    public AppsScriptsTab()
    {
        var scriptBox = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 10) };
        var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48 };
        panel.Controls.Add(new Button { Text = Strings.Get("Btn_Install"), Width = 170 });
        panel.Controls.Add(new Button { Text = Strings.Get("Btn_RunScript"), Width = 140 });

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(scriptBox, 0, 0);
        layout.Controls.Add(panel, 0, 1);
        Controls.Add(layout);
    }
}
