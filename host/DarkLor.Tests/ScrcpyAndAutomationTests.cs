using System.IO.Compression;
using DarkLor.Core.Adb;
using DarkLor.Core.Automation;
using DarkLor.Scrcpy.Protocol;
using Xunit;

namespace DarkLor.Tests;

public class ScrcpyAndAutomationTests
{
    [Fact]
    public void ControlMessageSerializer_EncodesTouchAndKeyPackets_ExactScrcpyWireFormat()
    {
        var down = ControlMessageSerializer.InjectTouchEvent(0, -1, 100, 200, 1080, 2400, 1f, 1, 1);
        Assert.Equal(32, down.Length); // scrcpy v2+ wire format: type(1)+action(1)+pointerId(8)+x(4)+y(4)+w(2)+h(2)+pressure(2)+actionButton(4)+buttons(4)
        Assert.Equal(2, down[0]); // INJECT_TOUCH_EVENT
        Assert.Equal(0, down[1]); // ACTION_DOWN
        var key = ControlMessageSerializer.InjectKeycode(0, 4); // KEYCODE_BACK
        Assert.Equal(14, key.Length); // type(1)+action(1)+keycode(4)+repeat(4)+metaState(4)
        Assert.Equal(0, key[0]); // INJECT_KEYCODE
        Assert.Equal(0, key[1]); // ACTION_DOWN
        Assert.Equal(4, key[5]); // keycode 4 big-endian last byte
    }

    [Fact]
    public async Task AppInstaller_OrdersBaseApkFirst_ForXapkArchive()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var xapk = Path.Combine(dir, "app.xapk");
        using (var zip = ZipFile.Open(xapk, ZipArchiveMode.Create))
        {
            zip.CreateEntry("config.arm64_v8a.apk");
            zip.CreateEntry("base.apk");
        }
        var transport = new RecordingTransport();
        var svc = new AppInstallerService(transport);
        await svc.InstallAsync("SERIAL", xapk, CancellationToken.None);
        Assert.Contains("base.apk", transport.Commands[0]);
        Assert.Contains("install-multiple", transport.Commands[0]);
    }

    [Fact]
    public async Task AppInstaller_ReportsFalseOnFailure_TrueOnlyOnSuccess()
    {
        var fail = new RecordingTransport { NextResult = "Failure [INSTALL_FAILED_INVALID_APK]" };
        var svc = new AppInstallerService(fail);
        var apk = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".apk");
        File.WriteAllText(apk, "x");
        Assert.False(await svc.InstallAsync("SERIAL", apk, CancellationToken.None));

        var ok = new RecordingTransport { NextResult = "Performing Streamed Install\nSuccess" };
        Assert.True(await new AppInstallerService(ok).InstallAsync("SERIAL", apk, CancellationToken.None));

        // Ambiguous output (neither Success nor Failure keyword) must NOT report success.
        var empty = new RecordingTransport { NextResult = "" };
        Assert.False(await new AppInstallerService(empty).InstallAsync("SERIAL", apk, CancellationToken.None));
    }

    [Fact]
    public async Task ScriptRunner_ParsesAndExecutesOrderedCommands_RespectsCancellation()
    {
        var transport = new RecordingTransport();
        var svc = new ScriptRunnerService(transport);
        await svc.ExecuteAsync("SERIAL", "tap 100 200\nkey BACK\nsleep 1\ntext hello", CancellationToken.None);
        Assert.Equal(3, transport.Commands.Count); // sleep does not shell out
        Assert.Contains("tap", transport.Commands[0]);
        Assert.Contains("keyevent", transport.Commands[1]);
        Assert.Contains("text", transport.Commands[2]);
        var cts = new CancellationTokenSource();
        var script = string.Join("\n", Enumerable.Range(0, 100).Select(i => $"tap {i} 0\nsleep 0.02"));
        var task = svc.ExecuteAsync("SERIAL", script, cts.Token);
        cts.CancelAfter(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    private sealed class RecordingTransport : IAdbTransport
    {
        public string NextResult { get; set; } = "";
        public List<string> Commands { get; } = new();
        public Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct) { Commands.Add($"forward {remoteSpec}"); return Task.FromResult(0); }
        public Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct) => Task.CompletedTask;
        public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct) => Task.FromResult("device");
        public Task<string> ShellAsync(string hwSerial, string command, CancellationToken ct) { Commands.Add(command); return Task.FromResult(""); }
        public Task<string> RunAsync(string hwSerial, string args, CancellationToken ct) { Commands.Add(args); return Task.FromResult(NextResult); }
    }
}
