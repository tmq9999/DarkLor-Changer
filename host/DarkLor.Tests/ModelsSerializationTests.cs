using DarkLor.Core.Models;
using Xunit;

namespace DarkLor.Tests;

public class ModelsSerializationTests
{
    [Fact]
    public void ProfileV1_RoundTrips_SnakeCase_MatchingSharedSchema()
    {
        var profile = ProfileV1.CreateSample();
        var json = ProfileJson.Serialize(profile);
        Assert.Contains("\"sdk_spoof_mode\":\"strict_match\"", json);
        Assert.Contains("\"widevine_seed\":", json);
        var parsed = ProfileJson.Deserialize(json);
        Assert.Equal(profile.Meta.ProfileId, parsed.Meta.ProfileId);
        Assert.Equal(profile.Build.SdkSpoofMode, parsed.Build.SdkSpoofMode);
    }
}
