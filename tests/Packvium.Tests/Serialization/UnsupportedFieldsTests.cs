using Packvium.Serialization;
using Xunit;

namespace Packvium.Tests.Serialization;

/// <summary>The message is the reference engine's, with this engine's name in it.</summary>
public sealed class UnsupportedFieldsTests
{
    [Fact]
    public void NamesEachPalletCombinationOnceInCodePointOrder()
    {
        const string request = """
            {"items": [{"id": "a", "stop_index": 1}],
             "containers": [{"id": "b", "pallet_overhang_limit": {}, "obstacles": [{}]},
                            {"id": "c", "pallet_overhang_limit": {}, "axles": [], "obstacles": [{}]}]}
            """;
        Assert.Equal(
            "unsupported_feature: the .NET engine does not yet implement container.pallet_overhang_limit+axles, "
            + "container.pallet_overhang_limit+item.stop_index, container.pallet_overhang_limit+obstacles; "
            + "the request was rejected instead of silently ignoring public fields",
            Assert.Throws<UnsupportedFeatureException>(() => JsonApi.PackFromJson(JsonReader.Parse(request))).Message);
    }

    [Fact]
    public void LetsARequestWithoutReservedFieldsThrough() =>
        Assert.Null(Record.Exception(() =>
            UnsupportedFields.Reject((JsonObject)JsonReader.Parse("""{"items": [], "containers": [{"id": "b"}]}"""))));
}
