using DarkLor.Core.Audit;
using DarkLor.Core.Backup;
using DarkLor.Core.Models;
using Xunit;

namespace DarkLor.Tests;

public class BackupAndAuditTests
{
    [Fact]
    public async Task Backup_DeletesPartialFile_WhenStreamAbortsMidTransfer()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var manager = new BackupManager(dir);
        await Assert.ThrowsAsync<IOException>(() => manager.BackupAsync("SERIAL", new BackupOptions("bad", new ThrowingStream()), CancellationToken.None));
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        Assert.Empty(Directory.GetFiles(dir, "*.tar.zst"));

        // Existing archive must be preserved intact if a later backup fails mid-transfer.
        var existing = Path.Combine(dir, "keep.tar.zst");
        var original = new byte[] { 10, 20, 30, 40 };
        await File.WriteAllBytesAsync(existing, original);
        await Assert.ThrowsAsync<IOException>(() => manager.BackupAsync("SERIAL", new BackupOptions("keep", new ThrowingStream()), CancellationToken.None));
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        Assert.Equal(original, await File.ReadAllBytesAsync(existing));
    }

    [Fact]
    public async Task Restore_RejectsLegacyMiChangerFolder_RequiringDarklorV1Format()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "mi_info.json"), "{}");
        var manager = new BackupManager(dir);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => manager.RestoreAsync("SERIAL", dir, CancellationToken.None));
        Assert.Contains("UNSUPPORTED_BACKUP_FORMAT", ex.Message);
    }

    [Fact]
    public void AuditComparator_PassesClean5LayerReport_AndFlagsLeaksAndMissingKeybox()
    {
        var expected = ProfileV1.CreateSample();
        var clean = new AuditReportV1
        {
            Kernel = new LayerAudit { Passed = true, Findings = [] },
            Properties = new LayerAudit { Passed = true, Findings = [] },
            NativeGfxDrm = new LayerAudit { Passed = true, Findings = [] },
            Framework = new LayerAudit { Passed = true, Findings = [] },
            StealthIntegrity = new LayerAudit { Passed = true, Findings = [] },
            Observed = new AuditObserved { CpuInfo = "qcom", TransportVpn = false, AdbEnabledVisible = "0", WidevineUidChanged = true, KeyboxLoaded = true, Sdk = 35, Release = expected.Build.Release }
        };
        var ok = AuditComparator.Compare(expected, clean);
        Assert.True(ok.Passed);
        var dirty = clean with
        {
            Kernel = new LayerAudit { Passed = false, Findings = ["cpuinfo contains exynos9810"] },
            Framework = new LayerAudit { Passed = false, Findings = ["adb_enabled_visible=1", "transport_vpn=true"] },
            NativeGfxDrm = new LayerAudit { Passed = false, Findings = ["widevine_uid unchanged"] },
            Observed = clean.Observed with { KeyboxLoaded = false, Sdk = 33 }
        };
        var result = AuditComparator.Compare(expected with { Build = expected.Build with { SdkSpoofMode = SdkSpoofMode.UpwardSafe, Release = "15" } }, dirty);
        Assert.False(result.Passed);
        Assert.Contains(result.Findings, f => f.Contains("exynos9810"));
        Assert.Contains(result.Findings, f => f.Contains("transport_vpn"));
        Assert.Contains(result.Findings, f => f.Contains("adb_enabled_visible"));
        Assert.Contains(result.Findings, f => f.Contains("widevine_uid"));
        Assert.Contains(result.Warnings, w => w == "KEYBOX_MISSING");
    }

    private sealed class ThrowingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("aborted");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
