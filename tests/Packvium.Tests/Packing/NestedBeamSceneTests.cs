using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Packvium.Packing;
using Packvium.Serialization;
using Xunit;

namespace Packvium.Tests.Packing;

/// <summary>
/// The nested packer's level beam against the shared scene <c>conformance/scene/nested-beam.json</c>,
/// generated from the reference's nested packer. Each level is compared in the scene's multiset
/// view: container types with their placements (item kind, position in ticks, orientation),
/// completeness, score and unpacked item kinds, instance numbers dropped. The scene's full-request
/// cases with fixed placements are for engines whose nested levels carry them; this one's do not.
/// </summary>
public sealed class NestedBeamSceneTests
{
    [Fact]
    public void EveryCaseChainsAsTheReferenceDoes()
    {
        var cases = Scene().Require("cases") is JsonArray array ? array.Items.Cast<JsonObject>().ToList() : [];
        Assert.True(cases.Count >= 8, "the scene quietly emptied itself");
        foreach (var entry in cases)
        {
            var name = ((JsonString)entry.Require("name")).Value;
            var levels = ((JsonArray)entry.Require("levels")).Items.Cast<JsonObject>().ToList();
            var width = (int)((JsonInteger)entry.Require("level_beam_width")).Value;
            var calls = levels.Select(level => RequestReader.Read(level.Require("request"))).ToList();
            var packingLevels = levels.Zip(calls, (level, call) =>
                new PackingLevel(((JsonString)level.Require("name")).Value, call.Containers, call.Configuration));
            var result = NestedPacker.Pack(calls.Count > 0 ? calls[0].Items : [], packingLevels, width);
            var expected = ((JsonArray)entry.Require("expected")).Items.Cast<JsonObject>().Select(Normalised).ToList();
            var actual = levels.Zip(result.Levels, (level, packed) =>
                Projection(((JsonString)level.Require("name")).Value, ResultWriter.Write(packed))).ToList();
            Assert.True(expected.SequenceEqual(actual), $"{name}: expected {string.Join(" | ", expected)}, got {string.Join(" | ", actual)}");
        }
    }

    [Fact]
    public void AWidthBelowOneIsRefused() =>
        Assert.Throws<System.ArgumentException>(() => NestedPacker.Pack([], [], 0));

    private static string Projection(string name, JsonObject result)
    {
        var containers = ((JsonArray)result.Require("containers")).Items.Cast<JsonObject>().Select(container =>
            (JsonValue)Object(
                ("container_type", container.Require("container_type")),
                ("placements", new JsonArray([.. ((JsonArray)container.Require("placements")).Items.Cast<JsonObject>()
                    .Select(placement => (JsonValue)new JsonArray(
                    [
                        new JsonString(Kind(((JsonString)placement.Require("item_type")).Value)),
                        Ticks(placement, "x"), Ticks(placement, "y"), Ticks(placement, "z"),
                        placement.Require("orientation"),
                    ]))]))));
        var unpacked = ((JsonArray)result.Require("unpacked_items")).Items.Cast<JsonObject>()
            .Select(item => (JsonValue)new JsonString(Kind(((JsonString)item.Require("item_type")).Value)));
        return Normalised(Object(
            ("name", new JsonString(name)),
            ("complete", result.Require("complete")),
            ("score", result.Require("score")),
            ("containers", new JsonArray([.. containers])),
            ("unpacked", new JsonArray([.. unpacked]))));
    }

    /// <summary>One level as canonical text with every list but the score in one fixed order, so two multisets compare equal.</summary>
    private static string Normalised(JsonObject level)
    {
        var containers = ((JsonArray)level.Require("containers")).Items.Cast<JsonObject>().Select(container =>
            CanonicalJsonWriter.Write(container.With("placements", Sorted((JsonArray)container.Require("placements")))));
        return CanonicalJsonWriter.Write(level
            .With("containers", new JsonArray([.. containers.Order(System.StringComparer.Ordinal)
                .Select(text => (JsonValue)new JsonString(text))]))
            .With("unpacked", Sorted((JsonArray)level.Require("unpacked"))));
    }

    private static JsonArray Sorted(JsonArray array) => new([.. array.Items
        .OrderBy(CanonicalJsonWriter.Write, System.StringComparer.Ordinal)]);

    private static JsonValue Ticks(JsonObject placement, string axis) =>
        ((JsonObject)((JsonObject)placement.Require("position")).Require(axis)).Require("ticks");

    /// <summary>A handed-up item is named after its packed container, <c>quad#2</c>; only the type is contract.</summary>
    private static string Kind(string itemType) => itemType.Split('#', 2)[0];

    private static JsonObject Object(params (string Key, JsonValue Value)[] members) =>
        new(members.Select(member => new KeyValuePair<string, JsonValue>(member.Key, member.Value)));

    private static JsonObject Scene()
    {
        var path = Path.Combine(Conformance.ConformanceTests.CorpusDirectory(), "conformance", "scene", "nested-beam.json");
        if (!File.Exists(path))
        {
            Assert.Skip(Conformance.ConformanceTests.CorpusAbsent(path));
        }
        return (JsonObject)JsonReader.Parse(File.ReadAllBytes(path));
    }
}
