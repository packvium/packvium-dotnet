using System;
using System.Collections.Generic;
using System.Linq;
using Packvium.Domain;
using Packvium.Packing;
using Packvium.Units;

namespace Packvium.Examples;

/// <summary>
/// Objectives: the same items, different answers, depending on what "best" means.
///
/// Run it:
///
///     dotnet run --project examples -- objectives
///
/// Every objective is an exact integer vector compared lexicographically, lower first. Six of
/// the seven put "how many items were left behind" first, so no objective leaves an item behind
/// to save money; the one exception is <c>maximum_volume</c>, which puts the share of the
/// requested volume left behind first, ahead of the count. Ratios are parts per million.
/// </summary>
public static class Objectives
{
    /// <summary>
    /// An example must not change answer merely because the host was busy. These solves need
    /// a fraction of the budget; the generous wall-clock value is only a safety fuse, so a
    /// loaded machine cannot cut the multi-start portfolio short and let a different start win.
    /// </summary>
    private const long SafetyFuseMs = 60_000;

    private static readonly Item[] Widgets = [new("widget", Dimensions.Mm("100", "100", "100"), Weight.Parse("500 g"), quantity: 8)];

    public static void Run()
    {
        // default: fewest containers, then the tightest fit.
        var snug = new Container("snug", Dimensions.Mm("300", "300", "300"), maxPayload: Weight.Parse("20 kg"), costMinor: 500);
        var roomy = new Container("roomy", Dimensions.Mm("400", "400", "400"), maxPayload: Weight.Parse("20 kg"), costMinor: 150);
        Console.WriteLine($"default           {Solve(PackingConfig.Balanced(timeLimitMs: SafetyFuseMs), [snug, roomy])}");

        // lowest_cost: the cheapest packaging, which is why the roomy box wins here.
        Console.WriteLine($"lowest_cost       {Solve(new PackingConfig(objective: "lowest_cost", timeLimitMs: SafetyFuseMs), [snug, roomy])}");

        // shipping_cost: carrier-billable weight, the greater of gross and dimensional. It needs a
        // divisor, and refuses rather than guessing one.
        var byWeight = new PackingConfig(objective: "shipping_cost", dimensionalWeightDivisor: 5000,
            dimensionalWeightLengthUnit: "cm", dimensionalWeightWeightUnit: "kg", timeLimitMs: SafetyFuseMs);
        Console.WriteLine($"shipping_cost     {Solve(byWeight, [snug, roomy])}");

        // lowest_landed_cost: carrier-billable money, from a rate card carried in the request. A
        // steep first bracket makes the lighter shipment the dearer one.
        var dearPerGram = new Container("snug", Dimensions.Mm("300", "300", "300"), maxPayload: Weight.Parse("20 kg"),
            rateTable: new RateTable([6_000, 20_000], [2_400, 3_100]));
        var cheapPerGram = new Container("roomy", Dimensions.Mm("400", "400", "400"), maxPayload: Weight.Parse("20 kg"),
            rateTable: new RateTable([6_000, 20_000], [900, 1_500]));
        var byMoney = new PackingConfig(objective: "lowest_landed_cost", dimensionalWeightDivisor: 5000,
            dimensionalWeightLengthUnit: "cm", dimensionalWeightWeightUnit: "kg", timeLimitMs: SafetyFuseMs);
        Console.WriteLine($"landed_cost       {Solve(byMoney, [dearPerGram, cheapPerGram])}");

        // A rate card that stops short of the shipment is a refusal, never a silent clamp.
        var tooNarrow = new Container("roomy", Dimensions.Mm("400", "400", "400"), maxPayload: Weight.Parse("20 kg"),
            rateTable: new RateTable([2_000], [900]));
        try
        {
            Solve(byMoney, [tooNarrow]);
        }
        catch (UnratedWeightException refusal)
        {
            Console.WriteLine($"landed_cost*      refused: {refusal.Message}");
        }

        // A price means nothing without its currency, so a rate card may say which one it is in,
        // and the request must then say the same: the result echoes it as currency. The engine
        // never converts and never ranks by it -- it refuses a card priced in another currency
        // rather than add euros to dollars.
        var inEuros = new Container("roomy", Dimensions.Mm("400", "400", "400"), maxPayload: Weight.Parse("20 kg"),
            rateTable: new RateTable([6_000, 20_000], [900, 1_500], currency: "EUR"));
        var quoted = new Packer(byMoney).Pack(Widgets, [inEuros], [], "EUR");
        Console.WriteLine($"landed_cost EUR   {quoted.Score[1]} {quoted.Currency}");
        try
        {
            new Packer(byMoney).Pack(Widgets, [inEuros], [], "USD");
        }
        catch (InvalidRequestException refusal)
        {
            Console.WriteLine($"landed_cost USD   refused: {refusal.Reason} {refusal.Field}");
        }

        // open_dimension_height: the shortest stack, for a box with no lid or a doorway to clear.
        Console.WriteLine($"open_dimension    {Solve(new PackingConfig(objective: "open_dimension_height", timeLimitMs: SafetyFuseMs), [snug, roomy])}");

        // maximum_value: when not everything fits, leave the cheap things behind. One tiny box,
        // so there is a choice to make at all.
        Container[] tiny = [new("tiny", Dimensions.Mm("200", "100", "100"), maxPayload: Weight.Parse("20 kg"), quantity: 1)];
        Item[] mixed =
        [
            new("gold", Dimensions.Mm("100", "100", "100"), Weight.Parse("500 g"), quantity: 2, value: 90_000),
            new("gravel", Dimensions.Mm("100", "100", "100"), Weight.Parse("500 g"), quantity: 2, value: 10),
        ];
        var result = new Packer(new PackingConfig(objective: "maximum_value", timeLimitMs: SafetyFuseMs)).Pack(mixed, tiny);
        var kept = result.Containers.SelectMany(c => c.Placements).Select(p => p.Instance.Item.Id).Order(StringComparer.Ordinal);
        var left = result.Unpacked.Select(u => u.Instance.Item.Id).Order(StringComparer.Ordinal);
        Console.WriteLine($"maximum_value     packed: {Python.List(kept)} left behind: {Python.List(left)}");

        // Every objective above states a lower bound on its score: no packing that obeys the
        // request can score below it. Here the bound equals the
        // score, so no packing could leave less value behind. The status stays best_found rather
        // than optimal only because two items were left out; a result short of its bound carries
        // the gap instead (gap_key, absolute_gap, relative_gap).
        var bound = (IEnumerable<long>)result.Optimality.Attributes.First(attribute => attribute.Key == "lower_bound").Value;
        Console.WriteLine($"maximum_value     {result.Optimality.Code} bound: {Python.IntegerList(bound)} "
                          + $"score: {Python.IntegerList(result.Score)}");

        // maximum_volume: load the most cubic metres, even at the cost of more items left behind.
        // Its first key is the unpacked share of the volume, in parts per million, not the
        // unpacked count. The one crate holds either the long case or the three short ones:
        // default keeps the count of unpacked items lowest and leaves the long case;
        // maximum_volume keeps the unpacked volume lowest and leaves the three short ones.
        Item[] loads =
        [
            new("long", Dimensions.Mm("200", "100", "100"), Weight.Parse("1 kg")),
            new("short", Dimensions.Mm("100", "100", "50"), Weight.Parse("1 kg"), quantity: 3),
        ];
        Container[] oneCrate = [new("crate", Dimensions.Mm("200", "100", "100"), maxPayload: Weight.Parse("20 kg"), quantity: 1)];
        foreach (var objective in (string[])["default", "maximum_volume"])
        {
            var outcome = new Packer(new PackingConfig(objective: objective, timeLimitMs: SafetyFuseMs)).Pack(loads, oneCrate);
            var leftBehind = outcome.Unpacked.Select(u => u.Instance.Item.Id).Order(StringComparer.Ordinal);
            Console.WriteLine($"{objective,-17} left behind: {Python.List(leftBehind)} score: {Python.IntegerList(outcome.Score)}");
        }
    }

    private static string Solve(PackingConfig config, IEnumerable<Container> containers)
    {
        var result = new Packer(config).Pack(Widgets, containers);
        var first = result.Containers.IsEmpty ? "none" : result.Containers[0].Container.Id;
        return $"('{first}', {Python.Tuple(result.Score)})";
    }
}
