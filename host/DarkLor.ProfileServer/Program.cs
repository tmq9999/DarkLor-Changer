using System.Text.Json;
using DarkLor.ProfileServer;

static string? GetArg(string[] args, string name)
{
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            return args[i + 1];
    }
    return null;
}

static string FindRepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null)
    {
        if (Directory.Exists(Path.Combine(dir.FullName, "shared", "catalogs")))
            return dir.FullName;
        dir = dir.Parent;
    }
    return Directory.GetCurrentDirectory();
}

static ProfileServerOptions? TryLoadFileConfig()
{
    var cfgPath = Path.Combine(AppContext.BaseDirectory, "server-config.json");
    if (!File.Exists(cfgPath)) return null;
    try
    {
        return JsonSerializer.Deserialize<ProfileServerOptions>(
            File.ReadAllText(cfgPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }
    catch
    {
        return null;
    }
}

var fileCfg = TryLoadFileConfig();
var repoRoot = FindRepoRoot();
var bindUrl = GetArg(args, "--urls")
    ?? Environment.GetEnvironmentVariable("DARKLOR_PROFILE_SERVER_URL")
    ?? (!string.IsNullOrWhiteSpace(fileCfg?.BindUrl) ? fileCfg.BindUrl : null)
    ?? "http://127.0.0.1:8910";
var token = GetArg(args, "--token")
    ?? Environment.GetEnvironmentVariable("DARKLOR_PROFILE_SERVER_TOKEN")
    ?? fileCfg?.BearerToken
    ?? string.Empty;
var adminToken = GetArg(args, "--admin-token")
    ?? Environment.GetEnvironmentVariable("DARKLOR_PROFILE_SERVER_ADMIN_TOKEN")
    ?? fileCfg?.AdminToken
    ?? string.Empty;
var catalogPath = GetArg(args, "--catalog")
    ?? (!string.IsNullOrWhiteSpace(fileCfg?.CatalogPath) ? fileCfg.CatalogPath : null)
    ?? Path.Combine(repoRoot, "shared", "catalogs", "audited-profiles.json");
var pifPath = GetArg(args, "--pif")
    ?? (!string.IsNullOrWhiteSpace(fileCfg?.PifPath) ? fileCfg.PifPath : null)
    ?? Path.Combine(repoRoot, "shared", "pif", "pixel_beta_latest.json");
var pifPoolPath = GetArg(args, "--pif-pool")
    ?? (!string.IsNullOrWhiteSpace(fileCfg?.PifPoolPath) ? fileCfg.PifPoolPath : null)
    ?? Path.Combine(repoRoot, "shared", "pif", "pixel_beta_pool.json");
var dataDir = GetArg(args, "--data-dir")
    ?? Environment.GetEnvironmentVariable("DARKLOR_PROFILE_SERVER_DATA_DIR")
    ?? (!string.IsNullOrWhiteSpace(fileCfg?.DataDir) ? fileCfg.DataDir : null)
    ?? Path.Combine(AppContext.BaseDirectory, "server-data");
var keyboxPath = GetArg(args, "--keybox")
    ?? Environment.GetEnvironmentVariable("DARKLOR_ACTIVE_KEYBOX_PATH")
    ?? fileCfg?.ActiveKeyboxPath;

var options = new ProfileServerOptions
{
    BindUrl = bindUrl,
    BearerToken = token,
    AdminToken = adminToken,
    CatalogPath = catalogPath,
    PifPath = pifPath,
    PifPoolPath = pifPoolPath,
    DataDir = dataDir,
    ActiveKeyboxPath = keyboxPath,
    EnableLivePifRefresh = fileCfg?.EnableLivePifRefresh ?? true,
    CheckKeyboxOnlineCrl = fileCfg?.CheckKeyboxOnlineCrl ?? true,
};

var app = ProfileServerApp.Build(options, args);
var resolvedKb = !string.IsNullOrWhiteSpace(options.ActiveKeyboxPath)
    ? options.ActiveKeyboxPath
    : Path.Combine(options.DataDir!, "keybox.xml");
Console.WriteLine($"DarkLor.ProfileServer listening on {options.BindUrl}");
Console.WriteLine($"  Admin Keybox UI : {options.BindUrl.TrimEnd('/')}/admin");
Console.WriteLine($"  Keybox store    : {resolvedKb} (exists={File.Exists(resolvedKb)})");
Console.WriteLine($"  Catalog / PIF   : {options.CatalogPath} | {options.PifPath}");
Console.WriteLine($"  Auth            : client={(string.IsNullOrEmpty(options.BearerToken) ? "none" : "bearer")}, admin={(string.IsNullOrEmpty(options.AdminToken) ? (string.IsNullOrEmpty(options.BearerToken) ? "none" : "shared-bearer") : "dedicated-admin")}");
await app.RunAsync();
