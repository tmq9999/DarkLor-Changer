namespace DarkLor.Scrcpy;

public sealed class ScrcpyServerOptions
{
    public string LogLevel { get; set; } = "warn";
    public bool TunnelForward { get; set; } = true;
    public bool Audio { get; set; }
    public bool Control { get; set; } = true;
    public int MaxSize { get; set; } = 1280;
    public int MaxFps { get; set; } = 30;
    public int VideoBitRate { get; set; } = 4000000;
    public bool PowerOn { get; set; } = true;
    public bool StayAwake { get; set; } = true;
    public bool ClipboardAutosync { get; set; } = true;
}
