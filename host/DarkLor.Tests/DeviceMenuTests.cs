using System.ComponentModel;
using System.Reflection;
using DarkLor.UI;
using DarkLor.UI.Controls;
using Xunit;

namespace DarkLor.Tests;

[Collection("STA")]
public class DeviceMenuTests
{
    private static void Raise(object control, string method, EventArgs args) =>
        control.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic,
            null, [args.GetType()], null)!.Invoke(control, [args]);

    [Fact]
    public void MenuOnlyActsOnTheValidRowThatOpenedIt()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new Form { ShowInTaskbar = false, Opacity = 0, Size = new Size(1120, 350) };
                var fleet = new DeviceFleetPanel(null, new UiPreferences());
                form.Controls.Add(fleet);
                form.Show();
                var grid = Assert.Single(fleet.Controls.OfType<DataGridView>());
                var menu = Assert.IsType<ContextMenuStrip>(grid.ContextMenuStrip);
                var opened = new List<string>();
                fleet.ScrcpyRequested += opened.Add;
                grid.Rows.Add(true, 1, "A", "S9+", "USB", "", "", "", "", "");
                grid.Rows.Add(false, 2, "B", "S9+", "USB", "", "", "", "", "");

                bool Open()
                {
                    var args = new CancelEventArgs();
                    Raise(menu, "OnOpening", args);
                    return !args.Cancel;
                }
                bool RightClick(int x, int y)
                {
                    Raise(grid, "OnMouseDown", new MouseEventArgs(MouseButtons.Right, 1, x, y, 0));
                    Raise(grid, "OnMouseUp", new MouseEventArgs(MouseButtons.Right, 1, x, y, 0));
                    return Open();
                }
                bool Keyboard(Keys keys)
                {
                    Raise(grid, "OnKeyDown", new KeyEventArgs(keys));
                    return Open();
                }
                var second = grid.GetCellDisplayRectangle(2, 1, false);
                Assert.True(RightClick(second.Left + 4, second.Top + 4));
                Assert.Equal("B", menu.Items[0].Text);
                grid.CurrentCell = grid.Rows[0].Cells[2];
                menu.Items[2].PerformClick();
                Assert.Equal(new[] { "B" }, opened);
                Assert.Equal(new[] { "A" }, fleet.CheckedSerials);
                Assert.False(RightClick(second.Left + 4, 5));
                Assert.False(RightClick(second.Left + 4, second.Bottom + 15));
                menu.Items[2].PerformClick();
                Assert.Single(opened);

                grid.CurrentCell = grid.Rows[0].Cells[2];
                Assert.True(Keyboard(Keys.Shift | Keys.F10));
                Assert.Equal("A", menu.Items[0].Text);
                grid.Rows.RemoveAt(0);
                menu.Items[2].PerformClick();
                Assert.Single(opened);
                grid.CurrentCell = grid.Rows[0].Cells[2];
                Assert.True(Keyboard(Keys.Apps));
                fleet.SetOperationLocked(true);
                Assert.False(Keyboard(Keys.Apps));
                fleet.SetOperationLocked(false);
                menu.Items[2].PerformClick();
                Assert.Single(opened);
                grid.CurrentCell = null;
                Assert.False(Keyboard(Keys.Apps));

                grid.CurrentCell = grid.Rows[0].Cells[2];
                fleet.SelectAllRows(true);
                Assert.Equal("B", fleet.SingleTarget);
                Assert.True(Keyboard(Keys.Apps));
                // An unavailable host must clear both a checked target and an already-open row menu.
                Assert.True(fleet.RefreshDevicesAsync().IsCompletedSuccessfully);
                Assert.Empty(fleet.CheckedSerials);
                Assert.Empty(fleet.DeviceRows);
                Assert.Null(fleet.SelectedSerial);
                menu.Items[2].PerformClick();
                Assert.Single(opened);
            }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        Assert.Null(failure);
    }
}
