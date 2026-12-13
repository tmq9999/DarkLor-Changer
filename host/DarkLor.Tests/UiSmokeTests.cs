using DarkLor.UI;
using DarkLor.UI.Localization;
using Xunit;

namespace DarkLor.Tests;

public class UiSmokeTests
{
    private static readonly string[] TabKeys =
    {
        "Tab_Devices", "Tab_Backup", "Tab_Integrity", "Tab_Apps", "Tab_Api",
    };

    private static readonly string[] ButtonKeys =
    {
        "Btn_Change", "Btn_Backup", "Btn_Restore", "Btn_Audit", "Btn_Install",
        "Btn_RunScript", "Btn_ClearProxy", "Btn_StartApi", "Btn_StopApi", "Btn_LoadPif",
        "Outcome_Verified", "Outcome_Unverified", "Outcome_Accepted", "Outcome_Failed",
        "Msg_BackupDisabled",
    };

    [Fact]
    public void Strings_AllKeys_NonEmpty_InViVn_AndEnUs()
    {
        foreach (var culture in new[] { "vi-VN", "en-US" })
        {
            foreach (var key in TabKeys.Concat(ButtonKeys))
            {
                var value = Strings.Get(key, culture);
                Assert.False(string.IsNullOrWhiteSpace(value), $"Missing {key} in {culture}");
                Assert.NotEqual(key, value); // must be translated, not echo the key
            }
        }
    }

    [Fact]
    public void MainForm_Constructs_ThreeFocusedTabs_AndDisposesCleanly()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new MainForm();
                form.CreateControl();
                Assert.Equal(3, form.TabCount);
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "STA thread hung");
        Assert.Null(error);
    }
}
