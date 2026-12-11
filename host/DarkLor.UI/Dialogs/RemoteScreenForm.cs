using DarkLor.Scrcpy;

namespace DarkLor.UI.Dialogs;

// Popup form hosting the embedded Scrcpy viewer for one device.
public class RemoteScreenForm : Form
{
    private readonly ScrcpyVideoControl _video;

    public RemoteScreenForm(ScrcpyDeviceSession session)
    {
        Text = $"{session.DeviceName} ({session.Serial})";
        Width = 420;
        Height = 860;
        StartPosition = FormStartPosition.CenterScreen;

        _video = new ScrcpyVideoControl { Dock = DockStyle.Fill };
        _video.AttachSession(session);
        Controls.Add(_video);
    }

    public ScrcpyVideoControl Video => _video;
}
