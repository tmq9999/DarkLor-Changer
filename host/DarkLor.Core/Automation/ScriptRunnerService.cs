using DarkLor.Core.Adb;

namespace DarkLor.Core.Automation;

public sealed class ScriptRunnerService
{
    private static readonly Dictionary<string, int> KeyCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BACK"] = 4, ["HOME"] = 3, ["ENTER"] = 66, ["MENU"] = 82,
        ["POWER"] = 26, ["APP_SWITCH"] = 187, ["VOLUME_UP"] = 24, ["VOLUME_DOWN"] = 25,
    };

    private readonly IAdbTransport _transport;
    public ScriptRunnerService(IAdbTransport transport) => _transport = transport;

    public async Task ExecuteAsync(string hwSerial, string scriptText, CancellationToken ct)
    {
        foreach (var rawLine in (scriptText ?? "").Replace("\r", "").Split('\n'))
        {
            ct.ThrowIfCancellationRequested();
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//")) continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var verb = parts[0].ToLowerInvariant();
            switch (verb)
            {
                case "tap" when parts.Length >= 3:
                    await _transport.ShellAsync(hwSerial, $"input tap {parts[1]} {parts[2]}", ct);
                    break;
                case "swipe" when parts.Length >= 6:
                    await _transport.ShellAsync(hwSerial, $"input swipe {parts[1]} {parts[2]} {parts[3]} {parts[4]} {parts[5]}", ct);
                    break;
                case "swipe" when parts.Length >= 5:
                    await _transport.ShellAsync(hwSerial, $"input swipe {parts[1]} {parts[2]} {parts[3]} {parts[4]}", ct);
                    break;
                case "text" when parts.Length >= 2:
                    {
                        var text = string.Join(' ', parts.Skip(1)).Replace(" ", "%s");
                        await _transport.ShellAsync(hwSerial, $"input text \"{text}\"", ct);
                        break;
                    }
                case "key" when parts.Length >= 2:
                    {
                        var code = KeyCodes.TryGetValue(parts[1], out var k) ? k.ToString() : parts[1];
                        await _transport.ShellAsync(hwSerial, $"input keyevent {code}", ct);
                        break;
                    }
                case "open" when parts.Length >= 2:
                    await _transport.ShellAsync(hwSerial, $"monkey -p {parts[1]} -c android.intent.category.LAUNCHER 1", ct);
                    break;
                case "sleep" when parts.Length >= 2:
                    await Task.Delay((int)(double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) * 1000), ct);
                    break;
                case "shell" when parts.Length >= 2:
                    await _transport.ShellAsync(hwSerial, string.Join(' ', parts.Skip(1)), ct);
                    break;
                default:
                    throw new InvalidOperationException($"Unknown script command: {line}");
            }
        }
    }
}
