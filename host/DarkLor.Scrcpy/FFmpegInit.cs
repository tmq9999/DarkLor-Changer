using FFmpeg.AutoGen.Abstractions;
using FFmpeg.AutoGen.Bindings.DynamicallyLoaded;

namespace DarkLor.Scrcpy;

public static class FFmpegInit
{
    private static readonly object Gate = new();
    private static bool _initialized;

    public static string DllDirectory { get; private set; } = string.Empty;

    public static void Initialize()
    {
        if (_initialized) return;
        lock (Gate)
        {
            if (_initialized) return;
            string dir = ResolveDllDir();
            DllDirectory = dir;
            DynamicallyLoadedBindings.LibrariesPath = dir;
            foreach (var (name, version) in new[] { ("avcodec", 62), ("avutil", 60), ("swresample", 6), ("swscale", 9) })
            {
                string path = Path.Combine(dir, $"{name}-{version}.dll");
                if (!File.Exists(path))
                    throw new FileNotFoundException($"The video decoder requires {path}.", path);
                DynamicallyLoadedBindings.LibraryVersionMap[name] = version;
            }
            try
            {
                DynamicallyLoadedBindings.Initialize();
                ffmpeg.avcodec_version();
                ffmpeg.avutil_version();
                ffmpeg.swresample_version();
                ffmpeg.swscale_version();
            }
            catch (Exception ex) when (ex is NotSupportedException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                throw new InvalidOperationException($"Could not load the packaged x64 FFmpeg libraries from {dir}.", ex);
            }
            _initialized = true;
        }
    }

    public static string ResolveDllDir()
    {
        if (!string.IsNullOrWhiteSpace(DynamicallyLoadedBindings.LibrariesPath) &&
            File.Exists(Path.Combine(DynamicallyLoadedBindings.LibrariesPath, "avcodec-62.dll")))
        {
            return DynamicallyLoadedBindings.LibrariesPath;
        }

        string baseDir = AppContext.BaseDirectory;
        foreach (var p in new[]
        {
            Path.Combine(baseDir, "Assets", "ffmpeg-x64"),
            Path.Combine(baseDir, "ffmpeg-x64"),
            Path.Combine(baseDir, "Assets"),
        })
        {
            if (File.Exists(Path.Combine(p, "avcodec-62.dll")))
                return p;
        }

        var dir = new DirectoryInfo(baseDir);
        while (dir != null)
        {
            foreach (var p in new[]
            {
                Path.Combine(dir.FullName, "host", "Assets", "ffmpeg-x64"),
                Path.Combine(dir.FullName, "Assets", "ffmpeg-x64"),
            })
            {
                if (File.Exists(Path.Combine(p, "avcodec-62.dll")))
                    return p;
            }
            dir = dir.Parent;
        }

        return Path.Combine(baseDir, "Assets", "ffmpeg-x64");
    }
}
