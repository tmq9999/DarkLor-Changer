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
        var configPath = Path.Combine(AppContext.BaseDirectory, "appsettings.local.json");
        var examplePath = Path.Combine(AppContext.BaseDirectory, "appsettings.example.json");
        var secret = Environment.GetEnvironmentVariable("DARKLOR_AUTH_SECRET");
        try
        {
            var path = File.Exists(configPath) ? configPath : examplePath;
            HostConfig config;
            if (File.Exists(path))
            {
                config = HostConfig.Load(path);
                if (!string.IsNullOrWhiteSpace(secret))
                    config = config with { DarklorAuthSecret = secret };
            }
            else
            {
                config = new HostConfig { DarklorAuthSecret = secret };
            }
            if (!string.IsNullOrWhiteSpace(config.DarklorAuthSecret))
            {
                config = config with { BackupRoot = Path.Combine(AppContext.BaseDirectory, config.BackupRoot) };
                Directory.CreateDirectory(config.BackupRoot);
                services = new HostServices(config);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Host services unavailable: {ex.Message}\nUI will run read-only.", "DarkLor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        Application.Run(new MainForm(services));
    }
}
