using System.Security.Cryptography;
using System.Text.Json;

namespace DarkLor.Tests;

// This independent reader is compiled only into the test assembly.
internal static class PhonePropsBundleReader
{
    private static readonly string[] Members =
        ["catalog.json", "coverage.json", "year-coverage.csv", "decisions.csv", "gaps.csv"];
    private static readonly string[] Required =
        ["brand", "manufacturer", "model", "market_name", "device", "product", "release", "sdk", "build_id", "incremental"];

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }

    private static string Text(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()! : throw new InvalidDataException("Expected nonempty string");

    private static string Field(JsonElement row, string key) => Text(row.GetProperty(key));

    public static JsonDocument Read(string directory)
    {
        JsonDocument? document = null;
        try
        {
            using var metadata = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "manifest.json")));
            var manifest = metadata.RootElement;
            var files = manifest.GetProperty("files");
            Require(files.EnumerateObject().Count() == Members.Length, "Unexpected member count");
            var bytes = new Dictionary<string, byte[]>();
            foreach (var name in Members)
            {
                // Read only known names and parse the exact bytes that passed the digest check.
                var raw = File.ReadAllBytes(Path.Combine(directory, name));
                Require(Convert.ToHexStringLower(SHA256.HashData(raw)) == Field(files, name), $"Bad hash for {name}");
                if (name.EndsWith(".json", StringComparison.Ordinal)) bytes[name] = raw;
            }
            document = JsonDocument.Parse(bytes["catalog.json"]);
            using var coverage = JsonDocument.Parse(bytes["coverage.json"]);
            var catalog = document.RootElement;
            var inventory = catalog.GetProperty("inventory");
            Require(manifest.GetProperty("schema_version").GetInt32() == 1 &&
                    catalog.GetProperty("schema_version").GetInt32() == 1, "Unexpected schema");
            Require(Field(manifest, "snapshot") == Field(catalog, "snapshot") &&
                    Field(manifest, "snapshot") == Field(inventory, "snapshot") &&
                    Field(manifest, "cutoff_date") == Field(inventory, "cutoff_date"), "Inconsistent snapshot");
            var counts = manifest.GetProperty("counts");
            void Count(JsonElement container, string key) =>
                Require(container.GetProperty(key).GetArrayLength() == counts.GetProperty(key).GetInt32(),
                    $"Wrong count for {key}");
            foreach (var key in new[] { "families", "generations", "phones", "variants", "decisions", "years", "markets" })
                Count(inventory, key);
            foreach (var key in new[] { "partial", "conflicts", "gaps" })
                Count(coverage.RootElement, key);
            Count(catalog, "stable");
            Count(catalog, "beta");
            var variants = ValidateInventory(inventory);
            ValidateBuilds(catalog, variants);
            var result = document;
            document = null;
            return result;
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or JsonException
                                   or FormatException or IOException or ArgumentException)
        {
            throw new InvalidDataException("Unreadable phone bundle", e);
        }
        finally
        {
            document?.Dispose();
        }
    }

    private static void Sources(JsonElement ids, HashSet<string> known) =>
        Require(ids.GetArrayLength() > 0 && ids.EnumerateArray().All(id => known.Contains(Text(id))),
            "Missing evidence");

    private static HashSet<string> ValidateInventory(JsonElement inventory)
    {
        var known = inventory.GetProperty("evidence").EnumerateObject().Select(e => e.Name).ToHashSet();
        known.UnionWith(inventory.GetProperty("source_ids").EnumerateArray().Select(Text));
        Dictionary<string, JsonElement> Index(string list, string key) =>
            inventory.GetProperty(list).EnumerateArray().ToDictionary(item => Field(item, key));
        var families = Index("families", "family_id");
        var generations = Index("generations", "generation_id");
        var phones = Index("phones", "phone_id");
        var variants = Index("variants", "variant_id");
        foreach (var generation in generations.Values)
            Require(families.ContainsKey(Field(generation, "family_id")), "Missing family");
        foreach (var (pid, phone) in phones)
        {
            var generation = generations[Field(phone, "generation_id")];
            Require(Field(phone, "family_id") == Field(generation, "family_id"), "Wrong generation");
            Sources(phone.GetProperty("evidence_ids"), known);
            foreach (var id in phone.GetProperty("variant_ids").EnumerateArray())
                Require(Field(variants[Text(id)], "phone_id") == pid, "Wrong variant link");
        }
        foreach (var (vid, variant) in variants)
        {
            var parent = phones[Field(variant, "phone_id")];
            Require(parent.GetProperty("variant_ids").EnumerateArray().Any(v => Text(v) == vid), "Missing variant link");
        }
        foreach (var entity in phones.Values.Concat(variants.Values))
            foreach (var sale in entity.GetProperty("sale_windows").EnumerateArray())
                Sources(sale.GetProperty("evidence_ids"), known);
        foreach (var decision in Index("decisions", "row_id").Values)
        {
            Sources(decision.GetProperty("evidence_ids"), known);
            var phone = decision.GetProperty("phone_id").GetString();
            Require(phone is null || phones.ContainsKey(phone), "Unknown phone");
            foreach (var id in decision.GetProperty("variant_ids").EnumerateArray())
                Require(Field(variants[Text(id)], "phone_id") == phone, "Invalid decision link");
        }
        return variants.Keys.ToHashSet();
    }

    private static void ValidateBuilds(JsonElement catalog, HashSet<string> variants)
    {
        var known = catalog.GetProperty("evidence").EnumerateObject().Select(e => e.Name).ToHashSet();
        var seen = new HashSet<(string, string, string, string)>();
        foreach (var channel in new[] { "stable", "beta" })
        foreach (var row in catalog.GetProperty(channel).EnumerateArray())
        {
            var variant = Field(row, "variant_id");
            Require(variants.Contains(variant) && Field(row, "channel") == channel, "Bad variant or channel");
            var props = row.GetProperty("props");
            var sources = row.GetProperty("field_sources");
            var id = Field(props, "build_id");
            var number = Field(props, "incremental");
            Require(row.GetProperty("build_key").EnumerateArray().Select(Text)
                .SequenceEqual(new[] { variant, channel, id, number }), "Mismatched build key");
            Require(seen.Add((variant, channel, id, number)), "Duplicate build key");
            Sources(row.GetProperty("release_evidence_ids"), known);
            foreach (var field in Required)
            {
                if (field == "sdk") Require(props.GetProperty(field).GetInt32() > 0, "Invalid SDK");
                else _ = Field(props, field);
            }
            foreach (var field in props.EnumerateObject())
                if (field.Value.ValueKind != JsonValueKind.Null)
                    Sources(sources.GetProperty(field.Name), known);
        }
    }

    public static JsonElement FindBuild(JsonElement catalog, string variantId, string channel,
        string buildId, string incremental)
    {
        if (channel is not ("stable" or "beta")) throw new KeyNotFoundException("Unknown channel");
        var key = new[] { variantId, channel, buildId, incremental };
        var matches = catalog.GetProperty(channel).EnumerateArray()
            .Where(row => row.GetProperty("build_key").EnumerateArray().Select(Text).SequenceEqual(key))
            .Take(2).ToArray();
        return matches.Length switch {
            0 => throw new KeyNotFoundException("Unknown build"),
            1 => matches[0],
            _ => throw new InvalidDataException("Ambiguous build")
        };
    }
}
