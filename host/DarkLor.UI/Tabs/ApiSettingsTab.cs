using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

// HTTP API toggle + host settings.
public class ApiSettingsTab : UserControl
{
    public ApiSettingsTab()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 120, FlowDirection = FlowDirection.TopDown };
        var status = new Label { Text = Strings.Get("Lbl_ApiStatus"), AutoSize = true };
        var portLabel = new Label { Text = "Port: 8710", AutoSize = true };
        var startBtn = new Button { Text = Strings.Get("Btn_StartApi"), Width = 130 };
        var stopBtn = new Button { Text = Strings.Get("Btn_StopApi"), Width = 130 };
        panel.Controls.AddRange(new Control[] { status, portLabel, startBtn, stopBtn });
        Controls.Add(panel);
    }
}
