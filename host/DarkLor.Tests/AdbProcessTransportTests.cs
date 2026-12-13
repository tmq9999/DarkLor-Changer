using DarkLor.Core.Adb;
using DarkLor.Core.Devices;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;
using DarkLor.Tests.Harness;
using Xunit;

namespace DarkLor.Tests;

public class AdbProcessTransportTests
{
    private const string Secret = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

    [Fact]
    public void BuildArguments_OmitsSerialFlag_WhenSerialIsEmpty_AndIncludesItWhenPresent()
    {
        Assert.Equal("devices", AdbProcessTransport.BuildArguments("", "devices"));
        Assert.Equal("devices", AdbProcessTransport.BuildArguments("   ", "devices"));
        Assert.Equal("-s SERIAL123 get-state", AdbProcessTransport.BuildArguments("SERIAL123", "get-state"));
    }

    [Fact]
    public async Task WaitForDevice_ReturnsImmediately_WhenAlreadyBootedAndDarklordRunning()
    {
        int calls = 0;
        var transport = new AdbProcessTransport(
            adbPath: "adb.exe",
            commandRunner: (_, args, _) =>
            {
                calls++;
                return Task.FromResult(args switch
                {
                    "get-state" => new AdbCommandResult(0, "device\r\n", ""),
                    "shell getprop sys.boot_completed" => new AdbCommandResult(0, "1\r\n", ""),
                    "shell getprop init.svc.darklord" => new AdbCommandResult(0, "running\r\n", ""),
                    _ => new AdbCommandResult(1, "", "unexpected"),
                });
            },
            pollInterval: TimeSpan.FromMilliseconds(5));

        var state = await transport.WaitForDeviceAsync("DEV1", TimeSpan.FromSeconds(2), CancellationToken.None);
        Assert.Equal("device", state);
        Assert.Equal(3, calls); // exactly 1 poll cycle: get-state + boot_completed + init.svc.darklord
    }

    [Fact]
    public async Task WaitForDevice_ToleratesTransientNonZeroExits_AndWaitsForBootCompletedAndDarklordRunning()
    {
        var getStateSeq = new Queue<AdbCommandResult>(new[]
        {
            new AdbCommandResult(1, "", "error: device 'DEV1' not found"),
            new AdbCommandResult(1, "", "error: device offline"),
            new AdbCommandResult(0, "unauthorized\n", ""),
            new AdbCommandResult(0, "device\r\n", ""),
        });
        var bootSeq = new Queue<AdbCommandResult>(new[]
        {
            new AdbCommandResult(1, "", "error: closed"),
            new AdbCommandResult(0, "\r\n", ""),
            new AdbCommandResult(0, "0\n", ""),
            new AdbCommandResult(0, "1\r\n", ""),
        });
        var svcSeq = new Queue<AdbCommandResult>(new[]
        {
            new AdbCommandResult(0, "stopped\n", ""),
            new AdbCommandResult(0, "restarting\r\n", ""),
            new AdbCommandResult(0, "running\r\n", ""),
        });

        var transport = new AdbProcessTransport(
            adbPath: "adb.exe",
            commandRunner: (_, args, _) =>
            {
                var res = args switch
                {
                    "get-state" => getStateSeq.Count > 1 ? getStateSeq.Dequeue() : getStateSeq.Peek(),
                    "shell getprop sys.boot_completed" => bootSeq.Count > 1 ? bootSeq.Dequeue() : bootSeq.Peek(),
                    "shell getprop init.svc.darklord" => svcSeq.Count > 1 ? svcSeq.Dequeue() : svcSeq.Peek(),
                    _ => new AdbCommandResult(1, "", "unexpected"),
                };
                return Task.FromResult(res);
            },
            pollInterval: TimeSpan.FromMilliseconds(5));

        var state = await transport.WaitForDeviceAsync("DEV1", TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal("device", state);
        Assert.Single(getStateSeq);
        Assert.Single(bootSeq);
        Assert.Single(svcSeq);
    }

    [Fact]
    public async Task WaitForReboot_IgnoresShuttingDownOldOs_UntilBootIdChanges_AndServicesReady()
    {
        const string oldBootId = "11111111-1111-1111-1111-111111111111";
        const string newBootId = "22222222-2222-2222-2222-222222222222";

        // Phases simulate a live SM-G965N reboot:
        // 0..2: shutting-down OS still reports device + oldBootId + boot_completed=1 + darklord=running
        // 3..4: USB dropped (adb exits 1: device not found, then offline)
        // 5: transient reconnect still reporting oldBootId (must NOT satisfy transition!)
        // 6: new kernel boot_id online, boot_completed=0
        // 7: new kernel boot_id online, boot_completed=1, darklord=starting
        // 8+: new kernel boot_id online, boot_completed=1, darklord=running
        int phase = 0;
        bool reachedReadyPhase = false;

        var transport = new AdbProcessTransport(
            adbPath: "adb.exe",
            commandRunner: (_, args, _) =>
            {
                if (args == "get-state")
                {
                    var p = phase++;
                    return Task.FromResult(p switch
                    {
                        3 => new AdbCommandResult(1, "", "error: device 'DEV1' not found"),
                        4 => new AdbCommandResult(0, "offline\n", ""),
                        _ => new AdbCommandResult(0, "device\n", ""),
                    });
                }

                var currentPhase = phase - 1;
                if (args == "shell cat /proc/sys/kernel/random/boot_id")
                {
                    return Task.FromResult(currentPhase <= 5
                        ? new AdbCommandResult(0, oldBootId + "\r\n", "")
                        : new AdbCommandResult(0, newBootId + "\r\n", ""));
                }

                if (args == "shell getprop sys.boot_completed")
                {
                    return Task.FromResult(currentPhase == 6
                        ? new AdbCommandResult(0, "0\n", "")
                        : new AdbCommandResult(0, "1\n", ""));
                }

                if (args == "shell getprop init.svc.darklord")
                {
                    if (currentPhase >= 8)
                    {
                        reachedReadyPhase = true;
                        return Task.FromResult(new AdbCommandResult(0, "running\n", ""));
                    }
                    return Task.FromResult(currentPhase == 7
                        ? new AdbCommandResult(0, "starting\n", "")
                        : new AdbCommandResult(0, "running\n", ""));
                }

                return Task.FromResult(new AdbCommandResult(1, "", "unexpected"));
            },
            pollInterval: TimeSpan.FromMilliseconds(5));

        var state = await transport.WaitForRebootAsync("DEV1", oldBootId, TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal("device", state);
        Assert.True(reachedReadyPhase, $"Returned prematurely at phase {phase - 1} before new boot_id + services ready.");
    }

    [Fact]
    public async Task WaitForReboot_WithNullPreviousBootId_HandlesDisconnectAndAlreadyBootedDevice()
    {
        // Case A: device drops during grace window, then boots fresh.
        int pollA = 0;
        var transportA = new AdbProcessTransport(
            adbPath: "adb.exe",
            commandRunner: (_, args, _) =>
            {
                if (args == "get-state")
                {
                    var p = pollA++;
                    return Task.FromResult(p switch
                    {
                        0 => new AdbCommandResult(0, "device\n", ""),
                        1 => new AdbCommandResult(1, "", "error: device not found"),
                        _ => new AdbCommandResult(0, "device\n", ""),
                    });
                }
                if (args == "shell cat /proc/sys/kernel/random/boot_id")
                    return Task.FromResult(new AdbCommandResult(0, pollA <= 1 ? "boot-old\n" : "boot-new\n", ""));
                if (args == "shell getprop sys.boot_completed")
                    return Task.FromResult(new AdbCommandResult(0, pollA <= 2 ? "0\n" : "1\n", ""));
                if (args == "shell getprop init.svc.darklord")
                    return Task.FromResult(new AdbCommandResult(0, "running\n", ""));
                return Task.FromResult(new AdbCommandResult(1, "", "unexpected"));
            },
            pollInterval: TimeSpan.FromMilliseconds(5),
            disconnectGrace: TimeSpan.FromMilliseconds(80));

        Assert.Equal("device", await transportA.WaitForRebootAsync("DEV1", null, TimeSpan.FromSeconds(3), CancellationToken.None));
        Assert.True(pollA >= 3);

        // Case B: caller attached when device was already freshly booted and ready (no drop occurs).
        var transportB = new AdbProcessTransport(
            adbPath: "adb.exe",
            commandRunner: (_, args, _) => Task.FromResult(args switch
            {
                "get-state" => new AdbCommandResult(0, "device\n", ""),
                "shell cat /proc/sys/kernel/random/boot_id" => new AdbCommandResult(0, "boot-fresh\n", ""),
                "shell getprop sys.boot_completed" => new AdbCommandResult(0, "1\n", ""),
                "shell getprop init.svc.darklord" => new AdbCommandResult(0, "running\n", ""),
                _ => new AdbCommandResult(1, "", "unexpected"),
            }),
            pollInterval: TimeSpan.FromMilliseconds(5),
            disconnectGrace: TimeSpan.FromMilliseconds(30));

        Assert.Equal("device", await transportB.WaitForRebootAsync("DEV1", null, TimeSpan.FromSeconds(2), CancellationToken.None));
    }

    [Fact]
    public async Task WaitForRebootAndDevice_ReturnOfflineOnTimeout_AcrossAllStuckStates()
    {
        // 1) Device stuck on old boot_id (never actually rebooted) -> timeout -> "offline"
        var stuckOldBoot = new AdbProcessTransport(
            adbPath: "adb.exe",
            commandRunner: (_, args, _) => Task.FromResult(args switch
            {
                "get-state" => new AdbCommandResult(0, "device\n", ""),
                "shell cat /proc/sys/kernel/random/boot_id" => new AdbCommandResult(0, "same-boot-id\n", ""),
                "shell getprop sys.boot_completed" => new AdbCommandResult(0, "1\n", ""),
                "shell getprop init.svc.darklord" => new AdbCommandResult(0, "running\n", ""),
                _ => new AdbCommandResult(1, "", ""),
            }),
            pollInterval: TimeSpan.FromMilliseconds(10));
        Assert.Equal("offline", await stuckOldBoot.WaitForRebootAsync("DEV1", "same-boot-id", TimeSpan.FromMilliseconds(80), CancellationToken.None));

        // 2) Device stays disconnected (non-zero adb exit) -> timeout -> "offline" (must NOT throw)
        var stuckDisconnected = new AdbProcessTransport(
            adbPath: "adb.exe",
            commandRunner: (_, _, _) => Task.FromResult(new AdbCommandResult(1, "", "error: device not found")),
            pollInterval: TimeSpan.FromMilliseconds(10));
        Assert.Equal("offline", await stuckDisconnected.WaitForDeviceAsync("DEV1", TimeSpan.FromMilliseconds(80), CancellationToken.None));

        // 3) Device online, boot_completed stays "0" -> timeout -> "offline"
        var stuckBoot = new AdbProcessTransport(
            adbPath: "adb.exe",
            commandRunner: (_, args, _) => Task.FromResult(args switch
            {
                "get-state" => new AdbCommandResult(0, "device\n", ""),
                "shell getprop sys.boot_completed" => new AdbCommandResult(0, "0\n", ""),
                "shell getprop init.svc.darklord" => new AdbCommandResult(0, "running\n", ""),
                _ => new AdbCommandResult(1, "", ""),
            }),
            pollInterval: TimeSpan.FromMilliseconds(10));
        Assert.Equal("offline", await stuckBoot.WaitForDeviceAsync("DEV1", TimeSpan.FromMilliseconds(80), CancellationToken.None));

        // 4) Device booted, init.svc.darklord stays "stopped" -> timeout -> "offline"
        var stuckDaemon = new AdbProcessTransport(
            adbPath: "adb.exe",
            commandRunner: (_, args, _) => Task.FromResult(args switch
            {
                "get-state" => new AdbCommandResult(0, "device\n", ""),
                "shell getprop sys.boot_completed" => new AdbCommandResult(0, "1\n", ""),
                "shell getprop init.svc.darklord" => new AdbCommandResult(0, "stopped\n", ""),
                _ => new AdbCommandResult(1, "", ""),
            }),
            pollInterval: TimeSpan.FromMilliseconds(10));
        Assert.Equal("offline", await stuckDaemon.WaitForDeviceAsync("DEV1", TimeSpan.FromMilliseconds(80), CancellationToken.None));

        // 5) Individual adb probe hangs past probeTimeout -> cleanly bounded and returns "offline"
        var stalledProbe = new AdbProcessTransport(
            adbPath: "adb.exe",
            commandRunner: async (_, _, token) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), token);
                return new AdbCommandResult(0, "device\n", "");
            },
            pollInterval: TimeSpan.FromMilliseconds(10),
            probeTimeout: TimeSpan.FromMilliseconds(40));
        Assert.Equal("offline", await stalledProbe.WaitForDeviceAsync("DEV1", TimeSpan.FromMilliseconds(100), CancellationToken.None));
    }

    [Fact]
    public async Task WaitForDevice_HonorsCancellationToken()
    {
        var transport = new AdbProcessTransport(
            adbPath: "adb.exe",
            commandRunner: (_, _, _) => Task.FromResult(new AdbCommandResult(1, "", "error: device not found")),
            pollInterval: TimeSpan.FromMilliseconds(50));

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            transport.WaitForDeviceAsync("DEV1", TimeSpan.FromSeconds(10), cts.Token));
    }

    [Fact]
    public async Task ChangeAndVerify_WithAdbProcessTransport_CapturesPreRebootBootId_SurvivesDisconnect_AndVerifies()
    {
        await using var daemon = new MockDarkLordServer(Secret) { CloseOnApplyAndReboot = true };
        await daemon.StartAsync();

        const string preBootId = "aaaa0000-1111-2222-3333-444455556666";
        const string postBootId = "bbbb0000-1111-2222-3333-444455556666";
        int rebootPoll = 0;
        bool applySeen = false;
        int bootIdPreReads = 0;

        var transport = new AdbProcessTransport(
            adbPath: "adb.exe",
            commandRunner: (_, args, _) =>
            {
                if (args.StartsWith("forward tcp:0 ", StringComparison.Ordinal))
                    return Task.FromResult(new AdbCommandResult(0, daemon.Port.ToString() + "\n", ""));
                if (args.StartsWith("forward --remove ", StringComparison.Ordinal))
                {
                    applySeen = true;
                    return Task.FromResult(new AdbCommandResult(1, "", "error: device not found"));
                }
                if (args == "shell cat /proc/sys/kernel/random/boot_id")
                {
                    if (!applySeen)
                    {
                        bootIdPreReads++;
                        return Task.FromResult(new AdbCommandResult(0, preBootId + "\r\n", ""));
                    }
                    return Task.FromResult(rebootPoll <= 2
                        ? new AdbCommandResult(0, preBootId + "\r\n", "")
                        : new AdbCommandResult(0, postBootId + "\r\n", ""));
                }
                if (args == "get-state")
                {
                    var p = rebootPoll++;
                    return Task.FromResult(p switch
                    {
                        0 or 1 => new AdbCommandResult(0, "device\n", ""), // still shutting down old OS
                        2 => new AdbCommandResult(1, "", "error: device not found"), // USB dropped
                        _ => new AdbCommandResult(0, "device\n", ""),
                    });
                }
                if (args == "shell getprop sys.boot_completed")
                    return Task.FromResult(new AdbCommandResult(0, rebootPoll <= 4 ? "0\n" : "1\n", ""));
                if (args == "shell getprop init.svc.darklord")
                    return Task.FromResult(new AdbCommandResult(0, rebootPoll <= 5 ? "starting\n" : "running\n", ""));

                return Task.FromResult(new AdbCommandResult(1, "", $"unexpected: {args}"));
            },
            pollInterval: TimeSpan.FromMilliseconds(5));

        var backend = new DeviceBackend(_ => transport, Secret);
        var profile = new ProfileCoherenceGenerator().Generate(new ProfileFilter { CountryIso = "us" }, new Random(19));

        var result = await backend.ChangeAndVerifyAsync(
            "DEV_LIVE_SIM",
            profile,
            new WipeSpec { Mode = "standard" },
            ProxyAction.Keep,
            null,
            TimeSpan.FromSeconds(5));

        Assert.Equal(OperationOutcome.Verified, result.Outcome);
        Assert.Equal(1, bootIdPreReads);
        Assert.Equal(1, daemon.CountCommands("APPLY_AND_REBOOT"));
        Assert.True(rebootPoll >= 6, $"Expected full reboot/boot_completed/darklord wait, got {rebootPoll} polls.");
    }
}
