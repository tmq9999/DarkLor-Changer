using DarkLor.Core;
using DarkLor.Core.Models;
using DarkLor.UI;
using DarkLor.UI.Controls;
using DarkLor.UI.Localization;
using DarkLor.UI.Tabs;
using Xunit;

namespace DarkLor.Tests;

[Collection("STA")]
public class LightWorkspaceTests
{
    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var culture = Strings.CurrentCulture;
            try { action(); }
            catch (Exception ex) { failure = ex; }
            finally { Strings.CurrentCulture = culture; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(failure);
    }

    private static IEnumerable<Control> Children(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var inner in Children(child)) yield return inner;
        }
    }

    [Theory]
    [InlineData("vi-VN", 1000, 592)]
    [InlineData("en-US", 1000, 592)]
    [InlineData("vi-VN", 1140, 592)]
    [InlineData("vi-VN", 1000, 636)]
    [InlineData("en-US", 1000, 636)]
    [InlineData("vi-VN", 1000, 660)]
    [InlineData("en-US", 1200, 750)]
    [InlineData("vi-VN", 1340, 840)]
    public void NavigationAndLayoutRetainState(string language, int width, int height) => RunOnSta(() =>
    {
        Strings.CurrentCulture = language;
        using var form = new MainForm
        {
            ShowInTaskbar = false, Opacity = 0, StartPosition = FormStartPosition.Manual,
            Location = new Point(-16000, -16000), Size = new Size(width, height),
        };
        form.Show();
        Application.DoEvents();
        var controls = Children(form).ToList();
        Button FindButton(string name) => Assert.IsAssignableFrom<Button>(controls.Single(c => c.Name == name));
        var main = Assert.Single(controls.OfType<DevicesChangeTab>());
        var backup = Assert.Single(controls.OfType<BackupRestoreTab>());
        var api = Assert.Single(controls.OfType<ApiSettingsTab>());
        Assert.True(main.Visible);
        Assert.False(backup.Visible || api.Visible);
        Assert.Equal("none", main.SelectedWipeMode);
        Assert.Equal("strict_match", main.SelectedSdkMode);
        Assert.False(FindButton("applyProfile").Enabled);
        Assert.DoesNotContain(controls, c => c.Name == "moreActions");
        Assert.DoesNotContain(controls, c => c.Name == "showAdvanced");
        var settings = controls.Single(c => c.Name == "deviceSettings");
        var send = controls.Single(c => c.Name == "quickSend");
        Assert.Equal(new Size(width, height), form.Size);
        Assert.True(send.Height <= send.LogicalToDeviceUnits(48));
        Assert.True(settings.Height <= settings.LogicalToDeviceUnits(140));
        Assert.False(main.VerticalScroll.Visible || main.HorizontalScroll.Visible);
        // NumericUpDown also contains its own native text editor.
        var fields = Children(settings).Where(c => c is CheckBox or Button or NumericUpDown or ComboBox
            || c is TextBox { Parent: not NumericUpDown }).ToList();
        Assert.Equal(4, fields.OfType<ComboBox>().Count());
        Assert.Equal(3, fields.OfType<TextBox>().Count());
        Assert.Equal(2, fields.OfType<NumericUpDown>().Count());
        Assert.Equal(6, fields.OfType<CheckBox>().Count());
        Assert.Equal("btnPackageManager", Assert.Single(fields.OfType<Button>()).Name);
        var coords = fields.OfType<TextBox>().ToArray();
        string[] samples = ["-89.99876", "-179.99876", "Asia/Ho_Chi_Minh"];
        for (int i = 0; i < coords.Length; i++)
        {
            var needed = TextRenderer.MeasureText(samples[i], coords[i].Font, Size.Empty,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            Assert.True(coords[i].ClientSize.Width >= needed.Width, $"{coords[i].AccessibleName}: {coords[i].ClientSize.Width} < {needed.Width}");
        }
        foreach (var field in fields)
        {
            Assert.True(field.Visible, field.Name);
            var rect = field.RectangleToScreen(field.ClientRectangle);
            Assert.True(settings.RectangleToScreen(settings.ClientRectangle).Contains(rect), field.Name);
            Assert.True(field.Parent!.RectangleToScreen(field.Parent.ClientRectangle).Contains(rect), field.Text);
            Assert.DoesNotContain(fields, other => other != field && other.RectangleToScreen(other.ClientRectangle).IntersectsWith(rect));
            if (field is CheckBox check) Assert.True(check.Width >= check.PreferredSize.Width, check.Text);
        }
        var filter = controls.Single(c => c.Name == "deviceFilter");
        var actions = controls.Single(c => c.Name == "actionBar");
        var filterRect = filter.RectangleToScreen(filter.ClientRectangle);
        var actionRect = actions.RectangleToScreen(actions.ClientRectangle);
        Assert.True(filterRect.Right <= actionRect.Left);
        Assert.Equal(filterRect.Top, actionRect.Top);
        Assert.InRange(filter.Width / (double)(filter.Width + actions.Width), .30, .40);
        Assert.Equal(3, Children(filter).OfType<ComboBox>().Count());
        var fleet = Assert.Single(controls.OfType<DeviceFleetPanel>());
        var deviceList = Assert.Single(Children(fleet).OfType<DataGridView>());
        Assert.True(deviceList.ClientSize.Height >= deviceList.ColumnHeadersHeight + 2 * deviceList.RowTemplate.Height);
        var shortcuts = new[] { "openCatalog", "previewProfile", "applyProfile", "randomChange",
            "changeWipe", "changeFactory" }.Select(FindButton).ToList();
        Assert.Equal(2, shortcuts.Select(b => b.Top).Distinct().Count());
        Assert.Equal(3, shortcuts.Select(b => b.Left).Distinct().Count());
        foreach (var button in shortcuts)
        {
            Assert.True(button.Visible);
            Assert.True(actionRect.Contains(button.RectangleToScreen(button.ClientRectangle)));
            Assert.True(button.Width >= TextRenderer.MeasureText(button.Text, button.Font).Width, button.Text);
            Assert.True(button.Height >= button.LogicalToDeviceUnits(30));
        }
        Assert.All(shortcuts.Skip(2), button => Assert.False(button.Enabled));
        Assert.True(FindButton("previewProfile").Enabled);
        Assert.Equal(language == "vi-VN" ? "Đổi thông tin" : "Change info", FindButton("nav0").Text);
        Assert.True(main.RectangleToScreen(main.ClientRectangle).Contains(
            FindButton("applyProfile").RectangleToScreen(FindButton("applyProfile").ClientRectangle)));
        main.SelectedWipeMode = "lite";
        main.SelectedSdkMode = "pin_a13";
        var battery = fields.OfType<NumericUpDown>().First();
        battery.Value = 40;
        Assert.All(shortcuts, button => Assert.True(button.Visible));
        FindButton("nav1").PerformClick();
        Assert.True(backup.Visible);
        Assert.False(main.Visible || api.Visible);
        FindButton("nav2").PerformClick();
        Assert.True(api.Visible);
        Assert.False(backup.Visible || main.Visible);
        FindButton("nav0").PerformClick();
        Assert.Equal("lite", main.SelectedWipeMode);
        Assert.Equal("pin_a13", main.SelectedSdkMode);
        Assert.True(main.Visible);
        Assert.True(battery.Visible);
        Assert.Equal(40m, battery.Value);
    });

    [Fact]
    public void DirectChangeButtonsTrackCheckedDevices() => RunOnSta(() =>
    {
        using var window = new Form { Opacity = 0, ShowInTaskbar = false, Size = new Size(1020, 660) };
        var services = new HostServices(new HostConfig { DarklorAuthSecret = new string('a', 64) });
        var prefs = new UiPreferences();
        var fleet = new DeviceFleetPanel(services, prefs) { Dock = DockStyle.Top, Height = 160 };
        var tab = new DevicesChangeTab(services, fleet, prefs);
        window.Controls.AddRange([tab, fleet]);
        window.Show();
        var grid = Assert.Single(Children(fleet).OfType<DataGridView>());
        foreach (var serial in new[] { "S9-DEMO-01", "B" })
            grid.Rows.Add(false, 1, serial, "Galaxy S9+", "USB", "", "", "", "", "");
        var actions = Children(tab).OfType<Button>().Where(b =>
            b.Name is "applyProfile" or "randomChange" or "changeWipe" or "changeFactory").ToList();
        Assert.Equal(4, actions.Count);
        Assert.All(actions, b => Assert.False(b.Enabled));
        var send = Children(tab).Single(c => c.Name == "quickSend");
        var target = Assert.Single(Children(send).OfType<Label>());
        var sendButtons = Children(send).OfType<Button>().ToList();
        Assert.Equal(2, sendButtons.Count);
        Assert.Single(Children(send).OfType<TextBox>()).Text = "demo";
        Assert.All(sendButtons, b => Assert.False(b.Enabled));
        grid.Rows[0].Cells[0].Value = true;
        Assert.All(actions, b => Assert.True(b.Visible && b.Enabled));
        Assert.Contains("S9-DEMO-01", target.Text);
        Assert.True(target.Width >= TextRenderer.MeasureText(target.Text, target.Font).Width);
        Assert.All(sendButtons, b => Assert.True(b.Enabled));
        fleet.SelectAllRows(true);
        Assert.All(actions, b => Assert.True(b.Enabled));
        Assert.All(sendButtons, b => Assert.False(b.Enabled));
        fleet.SelectAllRows(false);
        Assert.All(actions, b => Assert.False(b.Enabled));
    });

    [Fact]
    public void LanguageSwitchKeepsFilterAndModeValues() => RunOnSta(() =>
    {
        Strings.CurrentCulture = "vi-VN";
        using var form = new MainForm { ShowInTaskbar = false, Opacity = 0 };
        form.Show();
        var controls = Children(form).ToList();
        var tab = Assert.Single(controls.OfType<DevicesChangeTab>());
        var language = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Ngôn ngữ");
        var sdk = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Chế độ SDK");
        var wipe = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Xóa dữ liệu");
        var brand = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Hãng");
        Assert.Equal("Tất cả", brand.Text);
        Assert.Empty(tab.SelectedBrand);
        controls.OfType<Button>().Single(b => b.Name == "nav2").PerformClick();
        language.SelectedIndex = 1;
        controls.OfType<Button>().Single(b => b.Name == "nav0").PerformClick();
        Assert.Equal("All", brand.Text);
        Assert.Equal("All", brand.Items[0]);
        Assert.Empty(tab.SelectedBrand);
        language.SelectedIndex = 0;
        Assert.Equal("Tất cả", brand.Text);
        tab.SelectedBrand = "Samsung";
        var selectedBrand = tab.SelectedBrand;
        Assert.Equal("Samsung", selectedBrand, ignoreCase: true);
        tab.SelectedWipeMode = "deep";
        tab.SelectedSdkMode = "upward_safe";
        language.SelectedIndex = 1;
        Assert.Equal("Deep wipe", wipe.Text);
        Assert.Equal("Compatible", sdk.Text);
        Assert.Equal(selectedBrand, tab.SelectedBrand);
        tab.SelectedWipeMode = "lite";
        tab.SelectedSdkMode = "pin_a13";
        language.SelectedIndex = 0;
        Assert.Equal("Xóa nhẹ", wipe.Text);
        Assert.Equal("Cố định Android 13", sdk.Text);
        Assert.Equal("lite", tab.SelectedWipeMode);
        Assert.Equal("pin_a13", tab.SelectedSdkMode);
        Assert.Equal(selectedBrand, tab.SelectedBrand);
        Assert.Empty(tab.SelectedOs);
    });

    [Fact]
    public void CheckingAndFocusingAreSeparateAndNoCheckMeansNoTarget() => RunOnSta(() =>
    {
        using var form = new Form { Opacity = 0, ShowInTaskbar = false, Size = new Size(1100, 320) };
        var fleet = new DeviceFleetPanel(null, new UiPreferences());
        form.Controls.Add(fleet);
        form.Show();
        var grid = Assert.Single(Children(fleet).OfType<DataGridView>());
        foreach (var id in new[] { "A", "B" })
            grid.Rows.Add(false, 1, id, "S9+", "LAN", "", "", "", "", "");
        grid.CurrentCell = grid.Rows[1].Cells[2];
        Assert.Equal("B", fleet.SelectedSerial);
        Assert.Empty(fleet.CheckedSerials);
        grid.Rows[0].Cells[0].Value = true;
        Assert.Equal("A", fleet.SingleTarget);
        fleet.SelectAllRows(true);
        Assert.Null(fleet.SingleTarget);
        Assert.Equal(new[] { "A", "B" }, fleet.CheckedSerials);
        fleet.SelectAllRows(false);
        Assert.Null(fleet.SingleTarget);
        Assert.Empty(fleet.CheckedSerials);
    });

    [Fact]
    public void BackupRequiresOneTargetAndRestoreAlsoRequiresAFile() => RunOnSta(() =>
    {
        var temp = Directory.CreateTempSubdirectory("darklor-empty-");
        try
        {
            var service = new HostServices(new HostConfig
            {
                BackupRoot = temp.FullName, DarklorAuthSecret = new string('a', 64),
            });
            using var backup = new BackupRestoreTab(service, enableVerifiedBackupRestore: true);
            Assert.False(backup.IsBackupButtonEnabled);
            Assert.False(backup.IsRestoreButtonEnabled);
            backup.SetTargetDevice("TEST-A");
            Assert.True(backup.IsBackupButtonEnabled);
            Assert.False(backup.IsRestoreButtonEnabled);
            backup.SetTargetDevice(null);
            Assert.False(backup.IsBackupButtonEnabled);
        }
        finally { temp.Delete(); }
    });

    [Fact]
    public void TextContrastMeetsFourPointFiveToOne()
    {
        static double Light(Color c)
        {
            static double Component(double channel)
            {
                channel /= 255;
                return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
            }
            return .2126 * Component(c.R) + .7152 * Component(c.G) + .0722 * Component(c.B);
        }
        foreach (var color in new[] { DarkLorTheme.TextPrimary, DarkLorTheme.TextMuted, DarkLorTheme.Danger,
                     DarkLorTheme.AccentBlue, DarkLorTheme.Success, DarkLorTheme.Warning })
            foreach (var bg in new[] { DarkLorTheme.BgSurface, DarkLorTheme.BgElevated, DarkLorTheme.BgWindow })
                Assert.True((Light(bg) + .05) / (Light(color) + .05) >= 4.5, $"{color} on {bg}");
    }
}
