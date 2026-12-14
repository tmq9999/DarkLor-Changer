using System.Text.Json;

namespace DarkLor.UI;

public sealed class UiPreferences
{
    public List<string> WipePackages { get; set; } = new();
    public List<string> UninstallPackages { get; set; } = new();
    public Dictionary<string, string> DeviceProxies { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Admin-managed Keybox/PIF auto-provisioning (supports https:// server URL or local .xml path).
    public string KeyboxSource { get; set; } = string.Empty;
    public bool AutoApplyKeyboxOnChange { get; set; } = true;
    public bool AutoApplyPifOnChange { get; set; } = true;
    // When Keybox is active, align gms.unstable and Play Store with profile.kv instead of Pixel Beta split.
    public bool UseUnifiedIdentityWithKeybox { get; set; } = true;

    // Local / VPS Profile & Props Builder Server (audited real OTA catalog + auto Pixel Beta PIF + active Keybox).
    public string ProfileServerUrl { get; set; } = string.Empty;
    public string ProfileServerToken { get; set; } = string.Empty;

    // Optional folder of APK/XAPK files to auto-install after Change Device (MiChanger parity).
    public string AutoInstallApkFolder { get; set; } = string.Empty;

    // Hide Developer Options & ADB settings from apps (default ON; synced to ID_HIDE_DEV_OPTIONS).
    public bool HideDeveloperOptions { get; set; } = true;

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static string DefaultPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DarkLorChanger",
            "ui-prefs.json");

    public static UiPreferences Load(string? path = null)
    {
        var file = path ?? DefaultPath;
        try
        {
            if (File.Exists(file))
            {
                var loaded = JsonSerializer.Deserialize<UiPreferences>(File.ReadAllText(file), JsonOpts);
                if (loaded != null)
                {
                    loaded.WipePackages ??= new();
                    loaded.UninstallPackages ??= new();
                    loaded.DeviceProxies = new Dictionary<string, string>(
                        loaded.DeviceProxies ?? new(),
                        StringComparer.OrdinalIgnoreCase);
                    loaded.KeyboxSource ??= string.Empty;
                    loaded.ProfileServerUrl ??= string.Empty;
                    loaded.ProfileServerToken ??= string.Empty;
                    loaded.AutoInstallApkFolder ??= string.Empty;
                    return loaded;
                }
            }
        }
        catch
        {
        }
        return new UiPreferences();
    }

    public void Save(string? path = null)
    {
        var file = path ?? DefaultPath;
        try
        {
            var dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(file, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch
        {
        }
    }
}
