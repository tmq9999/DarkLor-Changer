using System.Text.Json;
using System.Text.Json.Serialization;

namespace DarkLor.Core.Models;

public enum SdkSpoofMode
{
    StrictMatch,
    DownwardFull,
    UpwardSafe,
    PinA13
}

public sealed record ProfileV1
{
    public required ProfileMeta Meta { get; init; }
    public required BuildInfo Build { get; init; }
    public required HardwareInfo Hardware { get; init; }
    public required TelephonyInfo Telephony { get; init; }
    public required NetworkInfo Network { get; init; }
    public required LocationInfo Location { get; init; }
    public required IdentifierInfo Identifiers { get; init; }
    public required BatteryInfo Battery { get; init; }

    public static ProfileV1 CreateSample() => new()
    {
        Meta = new ProfileMeta { ProfileId = Guid.NewGuid().ToString(), WidevineSeed = new string('a', 64) },
        Build = new BuildInfo { SdkSpoofMode = SdkSpoofMode.StrictMatch },
        Hardware = new HardwareInfo(),
        Telephony = new TelephonyInfo(),
        Network = new NetworkInfo(),
        Location = new LocationInfo(),
        Identifiers = new IdentifierInfo(),
        Battery = new BatteryInfo()
    };
}

public sealed record ProfileMeta
{
    public required string ProfileId { get; init; }
    public required string WidevineSeed { get; init; }
}

public sealed record BuildInfo
{
    public required SdkSpoofMode SdkSpoofMode { get; init; }
}

public sealed record HardwareInfo;
public sealed record TelephonyInfo;
public sealed record NetworkInfo;
public sealed record LocationInfo;
public sealed record IdentifierInfo;
public sealed record BatteryInfo;

public static class ProfileJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) }
    };

    public static string Serialize(ProfileV1 profile) => JsonSerializer.Serialize(profile, Options);
    public static ProfileV1 Deserialize(string json) => JsonSerializer.Deserialize<ProfileV1>(json, Options)!;
}
