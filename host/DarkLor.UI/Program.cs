using DarkLor.Core;
using DarkLor.Core.Models;

namespace DarkLor.UI;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        HostServices? services = null;
        string? loadedConfigPath = null;
        var envSecret = Environment.GetEnvironmentVariable("DARKLOR_AUTH_SECRET");
        try
        {
            var localPath = FindConfigFile("appsettings.local.json");
            var examplePath = FindConfigFile("appsettings.example.json");
            var path = localPath ?? examplePath;
            loadedConfigPath = path;

            HostConfig config;
            if (path != null && File.Exists(path))
            {
                config = HostConfig.Load(path);
                if (!string.IsNullOrWhiteSpace(envSecret))
                    config = config with { DarklorAuthSecret = envSecret };
            }
            else
            {
                config = new HostConfig { DarklorAuthSecret = envSecret };
            }

            if (!string.IsNullOrWhiteSpace(config.DarklorAuthSecret))
            {
                var backupRoot = Path.IsPathRooted(config.BackupRoot)
                    ? config.BackupRoot
                    : Path.Combine(AppContext.BaseDirectory, config.BackupRoot);
                config = config with { BackupRoot = backupRoot };
                Directory.CreateDirectory(config.BackupRoot);
                services = new HostServices(config);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Host services unavailable: {ex.Message}\nUI will run read-only.", "DarkLor Changer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        Application.Run(new MainForm(services, loadedConfigPath));
    }

    private static string? FindConfigFile(string fileName)
    {
        var baseDir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var dir = baseDir; dir != null; dir = dir.Parent)
        {
            var direct = Path.Combine(dir.FullName, fileName);
            if (File.Exists(direct)) return direct;
            var underHost = Path.Combine(dir.FullName, "host", fileName);
            if (File.Exists(underHost)) return underHost;
        }
        var cwdDirect = Path.Combine(Directory.GetCurrentDirectory(), fileName);
        if (File.Exists(cwdDirect)) return cwdDirect;
        var cwdHost = Path.Combine(Directory.GetCurrentDirectory(), "host", fileName);
        if (File.Exists(cwdHost)) return cwdHost;
        return null;
    }
}
