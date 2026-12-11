using DarkLor.Core;
using DarkLor.UI.Localization;
using DarkLor.UI.Tabs;

namespace DarkLor.UI;

public class MainForm : Form
{
    private readonly TabControl _tabs;

    public int TabCount => _tabs.TabPages.Count;

    public MainForm() : this(null) { }

    public MainForm(HostServices? services)
    {
        Text = "DarkLor Changer";
        Width = 1100;
        Height = 760;
        StartPosition = FormStartPosition.CenterScreen;

        _tabs = new TabControl { Dock = DockStyle.Fill };
        _tabs.TabPages.Add(MakePage("Tab_Devices", new DevicesChangeTab(services)));
        _tabs.TabPages.Add(MakePage("Tab_Backup", new BackupRestoreTab(services)));
        _tabs.TabPages.Add(MakePage("Tab_Integrity", new IntegrityAuditTab(services)));
        _tabs.TabPages.Add(MakePage("Tab_Apps", new AppsScriptsTab(services)));
        _tabs.TabPages.Add(MakePage("Tab_Api", new ApiSettingsTab(services)));
        Controls.Add(_tabs);
    }

    private static TabPage MakePage(string key, Control content)
    {
        content.Dock = DockStyle.Fill;
        var page = new TabPage(Strings.Get(key));
        page.Controls.Add(content);
        return page;
    }
}
