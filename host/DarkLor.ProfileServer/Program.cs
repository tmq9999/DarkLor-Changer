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

var repoRoot = FindRepoRoot();
var bindUrl = GetArg(args, "--urls")
    ?? Environment.GetEnvironmentVariable("DARKLOR_PROFILE_SERVER_URL")
    ?? "http://127.0.0.1:8910";
var token = GetArg(args, "--token")
    ?? Environment.GetEnvironmentVariable("DARKLOR_PROFILE_SERVER_TOKEN")
    ?? string.Empty;
var catalogPath = GetArg(args, "--catalog")
    ?? Path.Combine(repoRoot, "shared", "catalogs", "audited-profiles.json");
var pifPath = GetArg(args, "--pif")
    ?? Path.Combine(repoRoot, "shared", "pif", "pixel_beta_latest.json");
var keyboxPath = GetArg(args, "--keybox")
    ?? Environment.GetEnvironmentVariable("DARKLOR_ACTIVE_KEYBOX_PATH");

var options = new ProfileServerOptions
{
    BindUrl = bindUrl,
    BearerToken = token,
    CatalogPath = catalogPath,
    PifPath = pifPath,
    ActiveKeyboxPath = keyboxPath,
    EnableLivePifRefresh = true,
    CheckKeyboxOnlineCrl = true,
};

var app = ProfileServerApp.Build(options, args);
Console.WriteLine($"DarkLor.ProfileServer listening on {options.BindUrl} (catalog={options.CatalogPath}, pif={options.PifPath}, auth={(string.IsNullOrEmpty(options.BearerToken) ? "none" : "bearer")})");
await app.RunAsync();
