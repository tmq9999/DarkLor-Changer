using DarkLor.Core.Models;
using DarkLor.Core.Profiles;
using Xunit;
using Xunit.Abstractions;

namespace DarkLor.Tests;

public class KvDumpTest
{
    private readonly ITestOutputHelper _out;
    public KvDumpTest(ITestOutputHelper o) => _out = o;

    [Fact]
    public void DumpKv()
    {
        var generator = new ProfileCoherenceGenerator();
        var profile = generator.Generate(new ProfileFilter { Brand = "Xiaomi", CountryIso = "us" }, new Random(7));
        var kv = ProfileKvEncoder.Encode(profile);
        System.IO.File.WriteAllText(@"C:\Users\tranm\AppData\Local\Temp\test.kv", kv);
        var gen = generator.Generate(new ProfileFilter { Brand = "Xiaomi", CountryIso = "us" }, new Random(7));
        System.IO.File.WriteAllText(@"C:\Users\tranm\AppData\Local\Temp\gen.kv", ProfileKvEncoder.Encode(gen));
        _out.WriteLine("len=" + kv.Length);
    }
}
