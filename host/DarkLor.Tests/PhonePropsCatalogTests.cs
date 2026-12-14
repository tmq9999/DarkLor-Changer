using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace DarkLor.Tests;

public sealed class PhonePropsCatalogTests
{
    [Fact]
    public void ReadsAllRowsAndEvidence()
    {
        using var sample = new Fixture();
        var folder = Environment.GetEnvironmentVariable("PHONE_CATALOG_BUNDLE") ?? sample.Folder;
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "manifest.json")));
        using var document = PhonePropsBundleReader.Read(folder);
        var catalog = document.RootElement;
        var counts = manifest.RootElement.GetProperty("counts");
        foreach (var channel in new[] { "stable", "beta" })
        {
            var builds = catalog.GetProperty(channel);
            Assert.Equal(counts.GetProperty(channel).GetInt32(), builds.GetArrayLength());
            foreach (var build in builds.EnumerateArray())
            {
                var props = build.GetProperty("props");
                var selected = PhonePropsBundleReader.FindBuild(catalog,
                    build.GetProperty("variant_id").GetString()!, channel,
                    props.GetProperty("build_id").GetString()!, props.GetProperty("incremental").GetString()!);
                Assert.Equal(build.GetRawText(), selected.GetRawText());
                foreach (var field in selected.GetProperty("field_sources").EnumerateObject())
                    foreach (var source in field.Value.EnumerateArray())
                        Assert.True(catalog.GetProperty("evidence").TryGetProperty(source.GetString()!, out _));
            }
        }
    }

    [Fact]
    public void SameModelDifferentBuildsStayDistinct()
    {
        using var sample = new Fixture();
        using var document = PhonePropsBundleReader.Read(sample.Folder);
        foreach (var key in new[] {
                     new[] { "example.a", "stable", "B", "1" },
                     new[] { "example.a", "stable", "B", "10" },
                     new[] { "example.a", "stable", "B2", "1" },
                     new[] { "example.a", "beta", "B", "1" },
                     new[] { "example.b", "stable", "B", "1" } })
        {
            var found = PhonePropsBundleReader.FindBuild(document.RootElement, key[0], key[1], key[2], key[3]);
            Assert.Equal(key, found.GetProperty("build_key").EnumerateArray().Select(x => x.GetString()).ToArray());
        }
    }

    [Theory]
    [InlineData("absent", "stable", "B", "1")]
    [InlineData("example.a", "Stable", "B", "1")]
    [InlineData("example.a", "stable", "B", "01")]
    public void UnknownVariantThrows(string variant, string channel, string build, string incremental)
    {
        using var sample = new Fixture();
        using var document = PhonePropsBundleReader.Read(sample.Folder);
        Assert.Throws<KeyNotFoundException>(() =>
            PhonePropsBundleReader.FindBuild(document.RootElement, variant, channel, build, incremental));
    }

    [Fact]
    public void RejectsWrongCountOrHash()
    {
        using var sample = new Fixture();
        File.AppendAllText(Path.Combine(sample.Folder, "catalog.json"), " ");
        var hashError = Assert.Throws<InvalidDataException>(() => PhonePropsBundleReader.Read(sample.Folder));
        Assert.Contains("hash", hashError.Message);
        sample.Manifest["counts"]!["stable"] = 1;
        sample.Write();
        var countError = Assert.Throws<InvalidDataException>(() => PhonePropsBundleReader.Read(sample.Folder));
        Assert.Contains("count", countError.Message);
    }

    [Theory]
    [InlineData("invalid_field")]
    [InlineData("missing_source")]
    [InlineData("duplicate_build")]
    [InlineData("wrong_parent")]
    [InlineData("wrong_key")]
    [InlineData("missing_evidence")]
    public void RejectsInvalidRowsEvenWithUpdatedHashes(string problem)
    {
        using var sample = new Fixture();
        var builds = sample.Catalog["stable"]!;
        var first = builds[0]!;
        switch (problem)
        {
            case "invalid_field": first["props"]!["sdk"] = "31"; break;
            case "missing_source": first["field_sources"]!["product"] = new JsonArray("missing"); break;
            case "duplicate_build": builds[1] = first.DeepClone(); break;
            case "wrong_parent": sample.Catalog["inventory"]!["variants"]![0]!["phone_id"] = "absent"; break;
            case "wrong_key": first["build_key"]![3] = "2"; break;
            case "missing_evidence": first["release_evidence_ids"] = new JsonArray(); break;
        }
        sample.Write();
        Assert.Throws<InvalidDataException>(() => PhonePropsBundleReader.Read(sample.Folder));
    }

    // Embedded data keeps tests independent of the live catalogs and local source downloads.
    private sealed class Fixture : IDisposable
    {
        public string Folder { get; } = Directory.CreateTempSubdirectory("phone-catalog-").FullName;
        public JsonNode Catalog { get; }
        public JsonNode Manifest { get; }

        private static object Build(string variant, string channel, string id, string incremental)
        {
            var props = new Dictionary<string, object> {
                ["brand"] = "Fixture", ["manufacturer"] = "Example", ["model"] = "TEST",
                ["market_name"] = "Example Test", ["device"] = "fixture", ["product"] = "fixture",
                ["release"] = "12", ["sdk"] = 31, ["build_id"] = id, ["incremental"] = incremental
            };
            return new {
                variant_id = variant, channel, build_key = new[] { variant, channel, id, incremental },
                props, field_sources = props.Keys.ToDictionary(key => key, _ => new[] { "fixture" }),
                released_on = "2024-02-29", release_evidence_ids = new[] { "fixture" }
            };
        }

        public Fixture()
        {
            const string snapshot = "test-snapshot";
            const string cutoff = "2026-12-14";
            var evidence = new { fixture = new { url = "https://example.org/fixture", sha256 = new string('0', 64) } };
            var empty = Array.Empty<object>();
            var inventory = new {
                snapshot, cutoff_date = cutoff, evidence, source_ids = new[] { "fixture" },
                families = new[] { new { family_id = "family" } },
                generations = new[] { new { generation_id = "generation", family_id = "family" } },
                phones = new[] { new { phone_id = "phone", family_id = "family", generation_id = "generation",
                    evidence_ids = new[] { "fixture" }, variant_ids = new[] { "example.a", "example.b" },
                    sale_windows = empty } },
                variants = new[] { "example.a", "example.b" }.Select(id =>
                    new { variant_id = id, phone_id = "phone", model = "TEST", sale_windows = empty }),
                decisions = empty, markets = empty, years = empty
            };
            Catalog = JsonSerializer.SerializeToNode(new {
                schema_version = 1, snapshot, inventory, evidence,
                stable = new[] { Build("example.a", "stable", "B", "1"), Build("example.a", "stable", "B", "10"),
                    Build("example.a", "stable", "B2", "1"), Build("example.b", "stable", "B", "1") },
                beta = new[] { Build("example.a", "beta", "B", "1") }
            })!;
            Manifest = JsonSerializer.SerializeToNode(new {
                schema_version = 1, snapshot, cutoff_date = cutoff, lock_sha256 = new string('1', 64),
                counts = new { families = 1, generations = 1, phones = 1, variants = 2, decisions = 0,
                    years = 0, markets = 0, stable = 4, beta = 1, partial = 0, conflicts = 0, gaps = 0 }
            })!;
            File.WriteAllText(Path.Combine(Folder, "coverage.json"), """{"gaps":[],"partial":[],"conflicts":[]}""");
            foreach (var name in new[] { "year-coverage.csv", "gaps.csv", "decisions.csv" })
                File.WriteAllText(Path.Combine(Folder, name), "fixture\n");
            Write();
        }

        public void Write()
        {
            File.WriteAllText(Path.Combine(Folder, "catalog.json"),
                Catalog.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            var hashes = new JsonObject();
            foreach (var path in Directory.GetFiles(Folder).Where(path => Path.GetFileName(path) != "manifest.json"))
                hashes[Path.GetFileName(path)] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
            Manifest["files"] = hashes;
            File.WriteAllText(Path.Combine(Folder, "manifest.json"), Manifest.ToJsonString());
        }

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }
}
