# Packvium for .NET

Deterministic 3D cartonization and rectangular bin packing for .NET, with exact integer
geometry and no runtime dependencies.

Packvium for .NET is a full C# implementation of Packvium, not a binding over another
engine. It accepts the same requests as every Packvium engine. Python, PHP, Java, .NET and Go
return identical results at the same version; Rust and JavaScript return a valid answer at or
above the objective floor. Every release is checked against the reference engine, the Python
package `packvium`, byte for byte.

> **Version 1.13.0.** This release corresponds to Packvium 1.13.0 in the other languages, and
> it was checked against the 1.13.0 conformance corpus: every packing request, every commerce
> case, every execution plan, every operator-lock scenario, every operational-artifact case,
> every malformed-request case, every plan-revision case, every case that pins the
> unsupported-placements warning or an unpacked reason, every objective-bound case, and every
> result-validation case.
> Field names, status codes and the objective vector stay the same for all of 1.x. A release can
> still change what an answer reports: 1.13.0 refuses a fractional number in a commerce policy
> value or request context, and an execution plan whose ticks or scores are not exact integers,
> so read the [changelog](https://github.com/packvium/packvium-dotnet/blob/main/CHANGELOG.md) before you upgrade.
> Read [Packvium's guarantees](https://github.com/packvium/packvium-python/blob/v1.13.0/docs/GUARANTEES.md)
> before relying on a result.

## Contents

- [Install](#install)
- [Quick start](#quick-start)
- [Packing with domain objects](#packing-with-domain-objects)
- [The JSON request API](#the-json-request-api)
- [Errors](#errors)
- [Constraints and objectives](#constraints-and-objectives)
- [Optimality: the lower bound and the gap](#optimality-the-lower-bound-and-the-gap)
- [Boxes cut to measure, flat bags and stacking groups](#boxes-cut-to-measure-flat-bags-and-stacking-groups)
- [Pallets with an overhanging load](#pallets-with-an-overhanging-load)
- [Nested packing](#nested-packing)
- [Placement ids](#placement-ids)
- [Validating a result](#validating-a-result)
- [Solver profiles](#solver-profiles)
- [Commerce](#commerce)
- [Execution plans](#execution-plans)
- [Operational artifacts](#operational-artifacts)
- [Fixed placements and plan revisions](#fixed-placements-and-plan-revisions)
- [Weight rebalancing](#weight-rebalancing)
- [Operator locks](#operator-locks)
- [Scenario comparison, recommendations and holdout replay](#scenario-comparison-recommendations-and-holdout-replay)
- [Command line](#command-line)
- [Examples](#examples)
- [Determinism](#determinism)
- [Guarantees](#guarantees)
- [Differences from the reference engine](#differences-from-the-reference-engine)
- [Versioning](#versioning)
- [The Packvium family](#the-packvium-family)

## Install

```bash
dotnet add package Packvium --version 1.13.0
```

The package targets **.NET 8** (`net8.0`) and **.NET 10** (`net10.0`), and has no runtime
dependencies.

## Quick start

```csharp
using Packvium.Domain;
using Packvium.Packing;

var result = new Packer(PackingConfig.Balanced()).Pack(
    [new Item("book", Dimensions.Mm("210", "140", "30"), quantity: 4)],
    [new Container("box", Dimensions.Mm("400", "300", "250"))]);

Console.WriteLine(result.Status.Value());               // feasible
foreach (var container in result.Containers)
{
    foreach (var placement in container.Placements)
    {
        Console.WriteLine($"{placement.Instance.Id} {placement.Position} {placement.Rotation}");
    }
}
```

Every length is a string so that it can be exact. Fractional inches are not approximated:

```csharp
Dimensions.Inches("12 3/8", "8 1/2", "3/4");
```

## Packing with domain objects

`Packer.Pack` takes items and containers and returns a `PackingResult`: the containers it
opened with their placements, every item it left out with a reason, and the objective score.

```csharp
using Packvium.Domain;
using Packvium.Packing;
using Packvium.Units;

var result = new Packer(PackingConfig.Balanced(timeLimitMs: 60_000)).Pack(
    [
        new Item("book", Dimensions.Mm("210", "140", "30"), Weight.Parse("450 g"), quantity: 4),
        new Item("mug", Dimensions.Inches("4", "4", "5"), Weight.Parse("12 oz"), quantity: 2, keepUpright: true),
    ],
    [
        new Container("box-m", Dimensions.Mm("400", "300", "250"), maxPayload: Weight.Parse("20 kg"), costMinor: 180),
        new Container("box-l", Dimensions.Mm("500", "400", "350"), maxPayload: Weight.Parse("30 kg"), costMinor: 250),
    ]);

foreach (var unpacked in result.Unpacked)
{
    // A reason code, and the level of proof behind it: proven, observed, inferred or unknown_due_to_limit.
    Console.WriteLine($"{unpacked.Instance.Item.Id}: {unpacked.Reason} ({unpacked.Proof.Level})");
}
```

Positions are `Point`s in ticks of 1/16000 mm. `ResultWriter.Write(result)` turns a result
into the shared JSON result document.

A request built from objects is held to the same rules as the JSON request below. A constructor
that refuses its own value throws `ObjectRefusal`, an `InvalidRequestException` with the schema's
`Reason` (`below_minimum`, `not_allowed`, `invalid_value`, ...), an empty `Field` and the
constructor's text as its message. `Packer.Pack` then walks the objects in the JSON rules' order
and refuses a value the JSON path would refuse with the same reason, pointer and message: a
container's `TagLimits` entry past 2^53 - 1, two items with one id, or a `FixedPlacement` whose
container instance counts from 0 (`FixedPlacementException`, `invalid_fixed_placement`).

## The JSON request API

A request is a JSON document and so is the result. `JsonApi.PackFromJson` takes the same
request every Packvium engine takes and returns a result in the same format:

```csharp
using Packvium.Serialization;

var request = JsonReader.Parse("""
    {"items": [{"id": "box", "quantity": 8, "dimensions": {"length": "50", "width": "50", "height": "50"}}],
     "containers": [{"id": "carton", "inner_dimensions": {"length": "100", "width": "100", "height": "100"}}]}
    """);
var result = JsonApi.PackFromJson(request);

Console.WriteLine(PythonJson.Dumps(result, sortKeys: true, indent: 2));
```

A request that breaks one of the rules below is refused before any search runs;
[Errors](#errors) shows what you catch and how to read it. Every `minimum` of the request schema
is a floor, and no length or weight may be negative.

Every request is held to the same ceilings in every engine, on the JSON path and on objects:
a length of at most 2^53 - 1 ticks (`above_maximum`, `must be at most 9007199254740991
ticks`), a box, container or cut-to-measure step enclosing at most 10^30 cubic ticks (`must
enclose at most 10^30 cubic ticks`), and a shipment whose weight times quantity, with the
heaviest container tare, stays within 2^63 - 1 weight ticks (at `/items`, `must weigh at most
9223372036854775807 ticks in all, with the heaviest tare`). A weight written as a JSON number
past 2^53 - 1 must be written as a string. A side of zero is `invalid_value`, `must be positive`;
cut-to-measure sizes keep their own rules, and `outer_allowance` may be zero. An obstacle box, or one of its
`additional_boxes`, that does not lie inside its container is refused at that box's pointer as
`lies outside inner_dimensions`; a null `origin` or coordinate is zero and a null
`additional_boxes` is empty. Inside the ceilings, areas, volumes and moments are exact. A
convex hull lists at most 32 `hull_vertices` (`above_maximum`, `must have at most 32 vertices`).

Every measure is read by one grammar, the same in every engine: an optional sign, ASCII digits,
an optional fractional part with a digit on each side of the point, a fraction `n/d` or a mixed
number `w n/d`, then an optional unit. Leading zeros are fine; an exponent (`1e3`), an underscore
(`1_000`), a bare `.5` or `5.`, `nan`, `inf` and digits outside ASCII are `wrong_type`, whatever
.NET's own number parser would accept. `Length.Parse` and `Weight.Parse` follow the same rule
and throw `UnitRefusal`:

```csharp
using Packvium.Units;

foreach (var text in new[] { "12 3/8 in", "+5 mm", "0012.50 cm", "1e3 mm", ".5 in" })
{
    try
    {
        Console.WriteLine($"\"{text}\": {Length.Parse(text).Ticks} ticks");
    }
    catch (UnitRefusal refusal)
    {
        Console.WriteLine($"\"{text}\": {refusal.Reason}, {refusal.Message}");
    }
}
// "12 3/8 in": 5029200 ticks
// "+5 mm": 80000 ticks
// "0012.50 cm": 2000000 ticks
// "1e3 mm": wrong_type, invalid decimal or fraction: 1e3
// ".5 in": wrong_type, invalid decimal or fraction: .5
```

A unit belongs to its kind. A length takes `mm`, `cm`, `m`, `in`, `inch`, `inches`, `ft`,
`tick` or `ticks`, a weight `mg`, `g`, `kg`, `oz`, `lb`, `lbs`, `tick` or `ticks`, in any ASCII case, and a weight
unit on a length, or a length unit on a weight, is `wrong_type`. Only the six ASCII spaces
(space, tab, line feed, vertical tab, form feed and carriage return) are trimmed from either end
of a measure, so one padded with U+00A0 or another non-ASCII space is `wrong_type`; inside the
number U+00A0 reads as a space, so `"2\u00a01/2 in"` is 2 1/2 inches, but it does not separate a
number from its unit (`"100\u00a0mm"` is `wrong_type`). A fraction's numerator
and denominator are read exactly up to 64 significant digits each, past any 64- or 128-bit
integer, and only the tick count it rounds to must fit the ceilings:

```csharp
using Packvium.Units;

foreach (var (label, text) in new[] { ("mixed number", "2\u00a01/2 in"), ("padded", "\u00a0100 mm"), ("weight unit", "100 kg") })
{
    try
    {
        Console.WriteLine($"{label}: {Length.Parse(text).Ticks} ticks");
    }
    catch (UnitRefusal refusal)
    {
        Console.WriteLine($"{label}: {refusal.Reason}");
    }
}
// mixed number: 1016000 ticks
// padded: wrong_type
// weight unit: wrong_type
```

Money has one ceiling too, 2^53 - 1 minor units, the largest integer every binding holds
exactly. A `rate_table` whose top bracket, at the larger of its price and the minimum charge
with the fuel surcharge rounded up, passes it is refused as `above_maximum` at the rate table,
on the JSON path and on objects. A commerce quote refuses the first amount past it instead of
answering, and a plan revision refuses a box already cut to measure that its machine would price
past it:

```csharp
using Packvium.Domain;
using Packvium.Serialization;

try
{
    JsonApi.PackFromJson(JsonReader.Parse("""
        {"configuration": {"objective": "lowest_landed_cost", "dimensional_weight_divisor": 5000},
         "items": [{"id": "box", "dimensions": {"length": "50", "width": "50", "height": "50"}}],
         "containers": [{"id": "carton", "inner_dimensions": {"length": "100", "width": "100", "height": "100"},
                         "rate_table": {"weight_brackets_g": [1000], "prices_minor": [9007199254740000],
                                        "fuel_surcharge_permille": 100}}]}
        """));
}
catch (InvalidRequestException refusal)
{
    Console.WriteLine($"{refusal.Reason} {refusal.Field}");   // above_maximum /containers/0/rate_table
    Console.WriteLine(refusal.Message);
    // invalid_request: /containers/0/rate_table: must price its top bracket at most 9007199254740991 minor units with the fuel surcharge
}
```

The ceiling holds for sums too. Take the dearest containers the request can open, as many as it
has items and no more of a type than its `quantity`: their `cost_minor`, or the price of a box
cut to measure, must come to at most 2^53 - 1 in all, and so must the top brackets of their
rate tables. Otherwise the request is `above_maximum` at `/containers`, on the JSON path and on
objects alike:

```csharp
using Packvium.Domain;
using Packvium.Packing;

try
{
    new Packer().Pack(
        [new Item("cube", Dimensions.Mm("50", "50", "50"), quantity: 2)],
        [new Container("box", Dimensions.Mm("100", "100", "100"), costMinor: 5_000_000_000_000_000)]);
}
catch (InvalidRequestException refusal)
{
    Console.WriteLine($"{refusal.Reason} {refusal.Field}");   // above_maximum /containers
    Console.WriteLine(refusal.Message);
    // invalid_request: /containers: must cost at most 9007199254740991 minor units in all across the containers the items can open
}
```

Every integer field a commerce document reads, quantities and amounts alike, must lie within
plus or minus 2^53 - 1 and be written as a JSON integer; anything else is refused as
`expected an exact integer` before any arithmetic runs.

Every closed vocabulary of the schema is refused as `not_allowed` at its pointer: rotations,
`shape_type`, `ground_contact_rule`, `configuration.solvers`, the output and dimensional-weight
units (only the codes `mm`, `cm`, `m`, `in`, `ft` and `mg`, `g`, `kg`, `oz`, `lb`; `ticks` is not
an output unit) and a fixed placement's `orientation`. A `nesting_height` not below the item's
height is `invalid_value`. Without an `output` block the result is written in the request's own
`units.length`, spelt as its code (`" Inches "` writes `in`, `tick` writes `mm`). `units` is
closed too: `length` is its only key, so `{"length": "cm", "weight": "kg"}`, which used to read
bare weights as grams, is refused as `not_allowed` at `/units/weight`.

`configuration` and its `effort_budget` are closed: a key the schema does not declare, such as
`profile` for `solver_profile` or `top_k` for `alternatives`, is refused as `not_allowed` with
its pointer rather than ignored, and so is `parallel`. When several are unknown, the first in
code-point order is named. An unknown `objective` or access direction is refused the same way:

```csharp
using Packvium.Domain;
using Packvium.Serialization;

try
{
    JsonApi.PackFromJson(JsonReader.Parse("""
        {"configuration": {"profile": "fast"},
         "items": [{"id": "box", "dimensions": {"length": "50", "width": "50", "height": "50"}}],
         "containers": [{"id": "carton", "inner_dimensions": {"length": "100", "width": "100", "height": "100"}}]}
        """));
}
catch (InvalidRequestException refusal)
{
    Console.WriteLine($"{refusal.Reason} {refusal.Field}");   // not_allowed /configuration/profile
    Console.WriteLine(refusal.Message);   // invalid_request: /configuration/profile: is not a known field
}
```

A key the reader does not recognise on an item or a container is still ignored.

A request may declare its `currency`, an ISO 4217 code such as `"EUR"`, and so may each
container's `rate_table`. The result and every alternative echo the request's code; it is never
converted, priced or ranked by. A rate table that names a currency needs the request to name
the same one: one in another currency is refused, and so is one beside a request that names
none. On objects the code is the last argument of `Packer.Pack`
and the result's `Currency`:

```csharp
using Packvium.Domain;
using Packvium.Packing;
using Packvium.Units;

var quoted = new Packer(new PackingConfig(objective: "lowest_landed_cost", dimensionalWeightDivisor: 5000, timeLimitMs: 60_000)).Pack(
    [new Item("mug", Dimensions.Mm("100", "100", "100"), Weight.Parse("400 g"), quantity: 2)],
    [new Container("box", Dimensions.Mm("300", "200", "150"),
        rateTable: new RateTable([6_000, 20_000], [900, 1_500], currency: "EUR"))],
    [], currency: "EUR");
Console.WriteLine($"{quoted.Score[1]} {quoted.Currency}");   // 900 EUR
```

`JsonApi.PackFromJson(request, extensions)` also takes an `ExtensionRegistry` of your own
rules. They are added after the rules the request's `policy` block compiles to, never put in
their place, so code of yours cannot switch off a policy the request carries.

## Errors

A request that no engine may answer throws `InvalidRequestException` (`Packvium.Domain`), an
`ArgumentException`, before anything is solved. It names the problem instead of describing it:

```csharp
using Packvium.Domain;
using Packvium.Serialization;

try
{
    JsonApi.PackFromJson(JsonReader.Parse("""
        {"items": [{"id": "box", "quantity": 0, "dimensions": {"length": "50", "width": "50", "height": "50"}}],
         "containers": [{"id": "carton", "inner_dimensions": {"length": "100", "width": "100", "height": "100"}}]}
        """));
}
catch (InvalidRequestException refusal)
{
    Console.WriteLine(refusal.Code);      // invalid_request
    Console.WriteLine(refusal.Reason);    // below_minimum
    Console.WriteLine(refusal.Field);     // /items/0/quantity -- a JSON Pointer into your request
    Console.WriteLine(refusal.Message);   // invalid_request: /items/0/quantity: must be at least 1
}
```

`Reason` is one of `missing_field`, `wrong_type`, `below_minimum`, `above_maximum`,
`negative_measure`, `invalid_unit`, `duplicate_id`, `not_allowed` or `invalid_value`, the list
`InvalidRequestException.Reasons` holds. `Field` is an RFC 6901 JSON Pointer: `~1` stands for
`/` and `~0` for `~` inside a key, and an empty string means the request as a whole, whose
message is then `invalid_request: <detail>`. `Detail` is the rule in words. The message is the
same in every Packvium engine. Branch on `Reason` and `Field`, and show the message to a person.

`FixedPlacementException` (`Packvium.Domain`) is a subclass, so one `catch` covers both. Its
`Code` is `invalid_fixed_placement` and its message `invalid_fixed_placement: <detail>`, without
the field. The reason is `malformed` (`Field` points at the bad value), `invalid_value` (a
`placement_id` that is not the one the entry's own fields spell, or a signed orientation on an
item that is not a `convex_hull`) or `cannot_hold` (the fixed items are not a valid packing on
their own, and `Field` is `/fixed_placements`).

A request that breaks several rules reports the first one, in a fixed order that does not
depend on how the request was written: an unsupported field, then `units`, `output`,
`currency`, `configuration`, each item, the item ids, each container, the container ids and
the fixed placements. A field or combination this engine does not implement throws
`UnsupportedFeatureException` (`Packvium.Serialization`) before any request error. It is an
`ArgumentException` but not an `InvalidRequestException`, and has no reason or field: its
message starts `unsupported_feature:`, the constant `UnsupportedFeatureException.Code`, and
names what is refused. Every field the schema names is implemented, so only combinations no
engine answers reach it, such as a `pallet_overhang_limit` beside axles
(`container.pallet_overhang_limit+axles`).

An unknown `objective`, access direction or `configuration.solvers` entry in a JSON request is
refused with reason `not_allowed` and the JSON Pointer of the bad value. Built in C#, the same
mistakes keep their own types: `UnknownObjectiveException`, `InvalidDirectionException` (code
`invalid_direction`) and `UnknownSolverException`. `PolicyException` is a policy the engine
cannot honour exactly as written. A constructor's own refusal is an `ObjectRefusal`, as
[Packing with domain objects](#packing-with-domain-objects) shows.

The commerce API throws `CommerceInputException` (`Packvium.Commerce`) for a tariff document or
quote request that is not well formed; see [Commerce](#commerce). Unlike the request errors it
derives from `Exception`, not `ArgumentException`.
[docs/ERRORS.md](https://github.com/packvium/packvium-python/blob/v1.13.0/docs/ERRORS.md)
lists every reason, the order and how to handle each case.

A request that is valid but does not fit completely is not an error: the result lists what
was left out, and why, in `unpacked_items`.
[`Errors.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Errors.cs) turns
all of these into a useful answer, the way a web handler would.

## Constraints and objectives

Most rules are fields on `Item` and `Container`:

- weight and payload limits, allowed rotations, keep-upright, floor-only, non-stackable;
- top-load, stack-count and stack-density limits, minimum support ratio;
- incompatible tags, clearance and obstacles;
- axle loads, route order, convex-hull items and compressible items;
- container doors (`accessDirections`): an item due at an earlier stop must keep a clear
  path to one of them;
- versioned policy rules in the request's `policy` block.

```csharp
Item[] items =
[
    new("paint", Dimensions.Mm("200", "200", "250"), Weight.Parse("5 kg"), quantity: 2, keepUpright: true),
    new("glass-panel", Dimensions.Mm("400", "300", "40"), Weight.Parse("8 kg"), quantity: 1, mustBeOnFloor: true,
        maxTopLoad: Weight.Parse("2 kg")),
    new("bleach", Dimensions.Mm("120", "120", "300"), Weight.Parse("2 kg"), quantity: 2, tags: ["hazmat"],
        incompatibleTags: ["food"]),
    new("flour", Dimensions.Mm("200", "150", "100"), Weight.Parse("1500 g"), quantity: 3, tags: ["food"]),
];
```

The objective decides what "best" means. Every objective is an exact integer vector compared
lexicographically, lower first. Six of the seven put the number of items left behind first;
`maximum_volume` puts the share of the requested volume left behind first:

```csharp
var cheapest = new PackingConfig(objective: "lowest_cost", timeLimitMs: 60_000);
var byWeight = new PackingConfig(objective: "shipping_cost", dimensionalWeightDivisor: 5000, timeLimitMs: 60_000);
```

`default`, `lowest_cost`, `shipping_cost`, `lowest_landed_cost`, `open_dimension_height`,
`maximum_value` and `maximum_volume` are available; `Objectives.cs` shows six of the seven
objectives (all but `maximum_volume`) choosing differently. `maximum_volume` ranks the share of
the requested volume left behind ahead of the number of pieces, the way container-loading
benchmarks are scored, so one large item can beat two small ones:

```csharp
var fillTheSpace = new PackingConfig(objective: "maximum_volume", timeLimitMs: 60_000);
```

A box can be turned six ways, and those six codes (`LWH`, `LHW`, `WLH`, `WHL`, `HLW`, `HWL`) stay
every item's default. A `convex_hull` item may also list the 18 signed codes that complete the
24 proper rotations, such as `-L-W+H`, the half-turn about the vertical: which of the item's
edges lies along x, y and z, and in which direction. No rotation ever mirrors a hull. A signed
code on anything but a hull is refused as `invalid_value`, and rotation ties break by the
table's order, never by the text of a code:

```csharp
using Packvium.Serialization;

var result = JsonApi.PackFromJson(JsonReader.Parse("""
    {"items": [{"id": "wedge", "quantity": 2, "shape_type": "convex_hull",
                "allowed_rotations": ["LWH", "-L-W+H"],
                "dimensions": {"length": "100", "width": "100", "height": "100"},
                "hull_vertices": [{"x": "0", "y": "0", "z": "0"}, {"x": "100", "y": "0", "z": "0"},
                                  {"x": "0", "y": "100", "z": "0"}, {"x": "0", "y": "0", "z": "100"},
                                  {"x": "100", "y": "0", "z": "100"}, {"x": "0", "y": "100", "z": "100"}]}],
     "containers": [{"id": "crate", "inner_dimensions": {"length": "100", "width": "100", "height": "100"}}]}
    """));
var placements = ((JsonArray)((JsonObject)((JsonArray)result.Require("containers")).Items[0]).Require("placements")).Items;
Console.WriteLine(string.Join(", ", placements.Select(placement => ((JsonString)((JsonObject)placement).Require("orientation")).Value)));
// LWH, -L-W+H: two halves of one cube
```

`Rotations.Every` lists all 24 in table order, and `Rotations.All` the six legacy ones. An item
whose `keep_upright` leaves none of its listed rotations is refused at its `allowed_rotations`.

With the default `minimumSupportRatio` of 0 an item may stand above the floor with nothing
under it. Such a result ends its `Warnings` with
`unsupported_placements: N placement(s) rest on nothing above the container floor; set
configuration.minimum_support_ratio above 0 to require support`, the same line in every engine.
No answer changes.

A rule the request has no field for is an `IPlacementConstraint`. It answers about one
candidate position and never searches; it can refuse a candidate, never force one:

```csharp
using Packvium.Constraints;

sealed class FragileHeightLimit(Length limit) : IPlacementConstraint
{
    public ConstraintResult Evaluate(ConstraintContext context) =>
        !context.Item.Item.Tags.Contains("fragile") || context.Point.Z <= limit.Ticks
            ? ConstraintResult.Allow()
            : ConstraintResult.Reject("fragile_too_high");
}

var restricted = new Packer(PackingConfig.Balanced(timeLimitMs: 60_000),
    new ExtensionRegistry([new FragileHeightLimit(Length.Parse("400 mm"))])).Pack(items, containers);
```

## Optimality: the lower bound and the gap

Every packed result, and every entry of its `alternatives`, states a lower bound on its score
in `optimality.lower_bound`: in the result's
own score order, the least score any packing that obeys the request's rules can have. It is
worked out from the request alone (counts, volumes, weights, payloads, item limits, inventory
and costs, with the geometry relaxed away), once per pack and before any solver runs, over
every instance including fixed placements, so it never depends on which solver won or on the
clock.

- A result whose score equals the whole bound is **proven optimal** for the rules this library
  models: `status` is `optimal` and `optimality.code` is `proven_optimal`. This is the only way a
  result becomes `optimal`.
- Otherwise `lower_bound` runs through the first position the score misses, and three more
  fields describe the miss: `gap_key` is that position, `absolute_gap` the score minus the
  bound there, and `relative_gap` `{"numerator": absolute_gap, "denominator": bound}`, unreduced,
  left out when the bound there is 0. The gap is an upper limit on what a longer search could
  gain on that key, not a claim that the gain exists.
- `maximum_value`, `open_dimension_height` and `maximum_volume` each rank by one key the other
  objectives do not: the least value left behind, the least summed height of the load, and the
  least share of the requested volume left behind. Their bound states that key too, in the
  objective's own score order.
- `shipping_cost` and `lowest_landed_cost` rank by what a carrier bills: the summed billed
  weight, and the summed landed charge from each container's `rate_table`. Their bound reads the
  request's `dimensional_weight_divisor` and units: every opened container bills at least the
  larger of its tare and its declared size's dimensional weight (0 for a bag, whose package can
  be smaller), and at least its tare plus what it carries; a rate-table bracket is reachable only
  from a weight within it.
- The bound is **withheld**, and the result carries only `optimality.code`, for a custom
  `ISolutionScorer`, a request with a made-to-measure container, one whose sums pass the bound's
  declared ceiling, a billed objective whose inventory cannot carry, at a price it lists, a
  packing that leaves no more behind than the bound, and on an `infeasible` or `invalid_result`
  answer. The pack still answers.

```csharp
using Packvium.Serialization;

var request = JsonReader.Parse("""
    {"items": [{"id": "box", "quantity": 8, "dimensions": {"length": "50", "width": "50", "height": "50"}}],
     "containers": [{"id": "carton", "inner_dimensions": {"length": "100", "width": "100", "height": "100"}}]}
    """);
var result = JsonApi.PackFromJson(request);

Console.WriteLine(PythonJson.Dumps(result.Require("status"), sortKeys: true));      // "optimal"
Console.WriteLine(PythonJson.Dumps(result.Require("optimality"), sortKeys: true));
// {"code":"proven_optimal","lower_bound":[0,1,0,0,1000000]}
```

On a `PackingResult` the same fields are attributes of `Optimality`, present only when stated:
`lower_bound` is an `ImmutableArray<long>`, `gap_key` and `absolute_gap` are `long`, and
`relative_gap` is a `RelativeGap(Numerator, Denominator)`:

```csharp
using System.Collections.Immutable;

var packed = new Packer(PackingConfig.Balanced()).Pack(
    [new Item("book", Dimensions.Mm("210", "140", "30"), quantity: 4)],
    [new Container("box", Dimensions.Mm("400", "300", "250"))]);
var stated = packed.Optimality.Attributes.ToDictionary(attribute => attribute.Key, attribute => attribute.Value);

Console.WriteLine($"{packed.Status.Value()} {packed.Optimality.Code}");           // feasible not_proven
if (stated.TryGetValue("lower_bound", out var bound))
{
    Console.WriteLine($"lower bound [{string.Join(", ", (ImmutableArray<long>)bound)}]");
}                                                                                  // lower bound [0, 1, 0, 882400, 117600]
if (stated.TryGetValue("gap_key", out var key))
{
    Console.WriteLine($"misses score[{key}] by {stated["absolute_gap"]}");         // misses score[4] by 722400
}
if (stated.TryGetValue("relative_gap", out var gap) && gap is RelativeGap ratio)
{
    Console.WriteLine($"relative gap {ratio.Numerator}/{ratio.Denominator}");      // relative gap 722400/117600
}
```

Here the four books fill the box's volume as well as any packing can, so the score meets the
bound on every key up to the stack height, the fifth: the books stand 722400 ppm of the box's
height taller than their volume spread over its floor would. Under `maximum_volume` the same
pack is proven optimal, because that objective ranks the share of volume left behind first and
reads the stack height only as its last key:

```csharp
var byVolume = new Packer(new PackingConfig(objective: "maximum_volume")).Pack(
    [new Item("book", Dimensions.Mm("210", "140", "30"), quantity: 4)],
    [new Container("box", Dimensions.Mm("400", "300", "250"))]);
var stated = byVolume.Optimality.Attributes.ToDictionary(attribute => attribute.Key, attribute => attribute.Value);
Console.WriteLine($"{byVolume.Status.Value()} {byVolume.Optimality.Code} [{string.Join(", ", (ImmutableArray<long>)stated["lower_bound"])}]");
// optimal proven_optimal [0, 0, 1, 0, 882400]
```

Under `shipping_cost` the second key is billed weight in ticks. Four books in a 30 x 20 x 20 cm
carton bill on its dimensional weight, 2.4 kg at a divisor of 5000, more than the 2.15 kg of
tare and books, so the bound meets the score there and the gap lies in the stack height:

```csharp
using Packvium.Serialization;

var result = JsonApi.PackFromJson(JsonReader.Parse("""
    {"units": {"length": "cm"},
     "configuration": {"objective": "shipping_cost", "dimensional_weight_divisor": 5000,
                       "dimensional_weight_length_unit": "cm", "dimensional_weight_weight_unit": "kg"},
     "items": [{"id": "book", "quantity": 4, "weight": "500 g", "dimensions": {"length": "20", "width": "15", "height": "4"}}],
     "containers": [{"id": "carton", "tare_weight": "150 g", "inner_dimensions": {"length": "30", "width": "20", "height": "20"}}]}
    """));
Console.WriteLine(PythonJson.Dumps(result.Require("score"), sortKeys: true));        // [0,19200000000,1,600000,1000000]
Console.WriteLine(PythonJson.Dumps(result.Require("optimality"), sortKeys: true));
// {"absolute_gap":600000,"code":"not_proven","gap_key":4,"lower_bound":[0,19200000000,1,600000,400000],"relative_gap":{"denominator":400000,"numerator":600000}}
```

On objects, `ObjectiveBounds.ForRequest(items, containers, objective, config)` gives the same
bound; its 1.10 overload without the configuration states none for the two billed objectives.

## Boxes cut to measure, flat bags and stacking groups

A **made-to-measure** container is an on-demand box machine. Its `InnerDimensions` is the
largest box it cuts; `MadeToMeasure` adds the smallest size and the cut step per axis, in
ticks, and the prices. The packed container is the box that ships: `AchievedDimensions` is the
extent of its load, and its inner size, outer size, cost and tare are the fabricated box's.

```csharp
var machine = new Container("machine", Dimensions.Mm("1510", "1510", "1510"), costMinor: 40,
    madeToMeasure: new MadeToMeasure(
        minimum: new Triple(Length.Parse("60 mm").Ticks, Length.Parse("60 mm").Ticks, Length.Parse("60 mm").Ticks),
        increment: new Triple(Length.Parse("25 mm").Ticks, Length.Parse("25 mm").Ticks, Length.Parse("25 mm").Ticks),
        costPerSquareMetreMinor: 1000));
var cubes = new Item("cube", Dimensions.Mm("100", "100", "100"), Weight.Parse("100 g"), quantity: 8);
var box = new Packer(new PackingConfig(SolverProfile.Fast, 60_000)).Pack([cubes], [machine]).Containers[0];
Console.WriteLine($"{box.Container.InnerDimensions.Length.Ticks / Length.TicksPerMm} mm for {box.Container.CostMinor}");
// 210 mm for 305
```

A machine may keep a void-fill reserve (`voidFillReserveRatio`): the share of the box that ships
left for dunnage. When the tight cut around the load would break it, the machine cuts a larger
box on its grid instead, up to its largest size. Two 100 mm cubes cut tight make a 210 x 110 x
110 mm box; with a quarter reserved, the machine cuts 210 x 210 x 110 mm:

```csharp
Triple Sides(string length) => new(Length.Mm(length).Ticks, Length.Mm(length).Ticks, Length.Mm(length).Ticks);
var reserving = new Container("machine", Dimensions.Mm("610", "610", "610"), costMinor: 40, voidFillReserveRatio: 0.25,
    madeToMeasure: new MadeToMeasure(minimum: Sides("60"), increment: Sides("25"), costPerSquareMetreMinor: 1000));
var pair = new Item("cube", Dimensions.Mm("100", "100", "100"), Weight.Parse("1 kg"), quantity: 2);
var cut = new Packer(new PackingConfig(SolverProfile.Fast, 60_000)).Pack([pair], [reserving]).Containers[0];
var inner = cut.Container.InnerDimensions;
Console.WriteLine($"{inner.Length.Ticks / Length.TicksPerMm} x {inner.Width.Ticks / Length.TicksPerMm} x {inner.Height.Ticks / Length.TicksPerMm} mm");
// 210 x 210 x 110 mm
```

A JSON request that gives such a container axles or obstacles, or a fixed placement, is refused
with `UnsupportedFeatureException`. A plan revision treats a box an approved plan already cut as
stock (see [Fixed placements and plan revisions](#fixed-placements-and-plan-revisions)).

A **flat bag** (`deformableBoundary: FlatBag.Kind`, or `"deformable_boundary": {"kind":
"flat_bag"}`) reads `InnerDimensions` as a poly mailer's flat length, flat width and largest
filled thickness. A packing is admitted only when length plus thickness and width plus
thickness of the load fit the bag, and the bag is billed on its `AchievedDimensions`:

```csharp
var mailer = new Container("mailer", Dimensions.Mm("240", "140", "100"), deformableBoundary: FlatBag.Kind);
var books = new Item("book", Dimensions.Mm("200", "100", "20"), Weight.Parse("300 g"), quantity: 3,
    allowedRotations: [Rotation.LWH]);
var bags = new Packer(new PackingConfig(SolverProfile.Fast, 60_000)).Pack([books], [mailer]);
Console.WriteLine(string.Join(", ", bags.Containers.Select(bag => bag.AchievedDimensions!.Height.Ticks / Length.TicksPerMm)));
// 40, 20
```

A **gusseted bag** (`deformableBoundary: FlatBag.GussetedBag` with `sideGussetDepth`, or
`"deformable_boundary": {"kind": "gusseted_bag", "side_gusset_depth": "25"}`) folds that much
extra material into each long side, so the width rule becomes width plus thickness at most the
flat width plus the gusset. The 150 mm pouch below holds two 20 mm books flat and three with a
25 mm gusset:

```csharp
var pouch = new Container("pouch", Dimensions.Mm("300", "150", "100"), deformableBoundary: FlatBag.GussetedBag,
    sideGussetDepth: Length.Mm("25"));
var thinBooks = new Item("book", Dimensions.Mm("200", "100", "20"), Weight.Parse("300 g"), quantity: 4,
    allowedRotations: [Rotation.LWH]);
var bagged = new Packer(new PackingConfig(SolverProfile.Fast, 60_000)).Pack([thinBooks], [pouch]);
Console.WriteLine($"{bagged.Containers[0].Placements.Length} books in the pouch");   // 3 books in the pouch
```

A gusseted bag may have a **bottom gusset** too (`bottomGussetDepth`, or `"bottom_gusset_depth"`),
one panel of depth K folded into its closed end, at most twice the flat length. It lengthens the
loop of film along the bag, so the length rule becomes 2(length + thickness) at most 2L + K.
Either depth may be given alone; a bag with neither is refused at `side_gusset_depth` as before.
A bag with a bottom gusset may also **stand** on it (`bagOrientation: FlatBag.Standing`, or
`"orientation": "standing"`): it is then packed upright in a W x H x L frame (its flat width
across, its thickness deep, its flat length tall), and the two loops are 2(depth + height) at
most 2L + K and width plus depth at most W + G. `Container.Girth` gives the two loops of the
frame a container is packed in. A 150 x 80 x 60 mm box is too long for a 200 x 150 mm mailer,
fits once a 60 mm bottom gusset is folded in, and stands 150 mm tall in the same bag standing:

```csharp
var box = new Item("box", Dimensions.Mm("150", "80", "60"), Weight.Parse("400 g"));
var plain = new Container("plain", Dimensions.Mm("200", "150", "100"), deformableBoundary: FlatBag.Kind);
var gusseted = new Container("gusseted", Dimensions.Mm("200", "150", "100"), deformableBoundary: FlatBag.GussetedBag,
    bottomGussetDepth: Length.Mm("60"));
var standing = new Container("standing", Dimensions.Mm("200", "150", "100"), deformableBoundary: FlatBag.GussetedBag,
    bottomGussetDepth: Length.Mm("60"), bagOrientation: FlatBag.Standing);
foreach (var bag in new[] { plain, gusseted, standing })
{
    var packed = new Packer(new PackingConfig(SolverProfile.Fast, 60_000)).Pack([box], [bag]);
    if (packed.Containers.IsEmpty)
    {
        Console.WriteLine($"{bag.Id}: {packed.Unpacked[0].Reason}");
        continue;
    }
    var size = packed.Containers[0].AchievedDimensions!;
    Console.WriteLine($"{bag.Id}: {size.Length.Ticks / Length.TicksPerMm} x {size.Width.Ticks / Length.TicksPerMm} x {size.Height.Ticks / Length.TicksPerMm} mm");
}
// plain: no_compatible_container_dimensions
// gusseted: 150 x 80 x 60 mm
// standing: 60 x 80 x 150 mm
```

**Stacking groups** say which items may rest directly on which: `stackingGroup` names an
item's class and `acceptsStackingGroups` the classes it may carry. An empty list carries
anything; a non-empty one is closed, so an item with no class rests on no constrained item, and
`stackable: false` still wins.

```csharp
var drum = new Item("drum", Dimensions.Mm("400", "400", "400"), Weight.Parse("5 kg"), quantity: 2,
    stackingGroup: "drum", acceptsStackingGroups: ["carton"]);
var crate = new Item("crate", Dimensions.Mm("400", "400", "400"), Weight.Parse("1 kg"), quantity: 2,
    stackingGroup: "crate");
```

## Pallets with an overhanging load

Goods may stand a little past a pallet's deck. `palletOverhangLimit` (`pallet_overhang_limit`)
says how far: a length past each end and a width past each side, with zero forbidding it on that
axis. Every solver packs the solving frame, the deck grown by the limit on every side, whose
origin is the corner of the overhang zone, so the deck starts at the limit and no coordinate is
negative. Only the deck bears weight: a placement on the floor rests on its overlap with the
deck, judged by the same support ratio and centre-of-gravity rule as a supporting box. A load the
deck holds is never overhung. The packed pallet reports `achieved_dimensions`, the deck grown by
the overhang actually used, and is billed and handed to the next nesting level at the larger of
that and its declared footprint.

```csharp
var euro = new Container("euro", Dimensions.Mm("1200", "800", "1000"), maxPayload: Weight.Parse("1000 kg"),
    palletOverhangLimit: new OverhangLimit(Length.Mm("50"), Length.Mm("50")));
var oversized = new Item("crate", Dimensions.Mm("1250", "850", "400"), Weight.Parse("10 kg"));
var loaded = new Packer(new PackingConfig(SolverProfile.Balanced, timeLimitMs: 60_000, minimumSupportRatio: 0.75))
    .Pack([oversized], [euro]);
var corner = loaded.Containers[0].Placements[0].Position;
Console.WriteLine($"{corner.X / Length.TicksPerMm}, {corner.Y / Length.TicksPerMm} mm");   // 25, 25 mm: 25 mm past every deck edge
```

Without the limit the crate fits nowhere. A pallet overhang beside access directions, axles,
made-to-measure, obstacles, a void-fill reserve, a flat bag or any `stop_index` is refused.

## Nested packing

`NestedPacker.Pack(items, levels)` packs units into cartons and cartons onto pallets in one
call: every container a level opens becomes an item of the next level, at its outer size and
gross weight. By default each level keeps its own best answer and hands it up. A level beam
width K keeps the K best chains from one level to the next and lets the outermost level's score
pick the winner; K = 1 is the greedy chain, answer for answer:

```csharp
Item[] goods =
[
    new("mug", Dimensions.Mm("120", "120", "100"), Weight.Parse("400 g"), quantity: 24),
    new("plate", Dimensions.Mm("260", "260", "20"), Weight.Parse("600 g"), quantity: 16),
];
PackingLevel[] levels =
[
    new("carton",
    [
        new Container("box-s", Dimensions.Mm("300", "300", "300"), outerDimensions: Dimensions.Mm("310", "310", "310"),
            tareWeight: Weight.Parse("300 g"), maxPayload: Weight.Parse("15 kg"), costMinor: 120),
        new Container("box-l", Dimensions.Mm("400", "400", "400"), outerDimensions: Dimensions.Mm("412", "412", "412"),
            tareWeight: Weight.Parse("500 g"), maxPayload: Weight.Parse("25 kg"), costMinor: 180),
    ], PackingConfig.Fast(timeLimitMs: 60_000)),
    new("pallet",
    [
        new Container("euro", Dimensions.Mm("1200", "800", "1400"), tareWeight: Weight.Parse("25 kg"),
            maxPayload: Weight.Parse("700 kg"), costMinor: 1500),
    ]),
];
foreach (var width in (int[])[1, 3])
{
    var chain = NestedPacker.Pack(goods, levels, levelBeamWidth: width);
    Console.WriteLine($"width {width}: {string.Join(", ", chain.Levels[0].Containers.Select(packed => packed.Container.Id))}, "
                      + $"pallet unused {chain.Levels[^1].Score[3]} ppm");
}
// width 1: box-l, box-s, pallet unused 925799 ppm
// width 3: box-l, box-l, pallet unused 895930 ppm
```

A width below 1 is refused.

## Placement ids

Every placement in a result, and in every alternative, starts with its `placement_id`: the RFC
8785 canonical JSON of `[container id, x, y, z, item type, orientation]`, with the position in
ticks. It is a pure function of the placement, so every engine derives the same text and every
validator recomputes it. A fixed placement, a plan revision's events and the execution plan may
quote it; a fixed placement whose id does not name its own position is refused as
`invalid_fixed_placement`.
`PlacementId.Of` spells it:

```csharp
var request = JsonReader.Parse("""
    {"items": [{"id": "box", "quantity": 2, "dimensions": {"length": "50", "width": "50", "height": "50"}}],
     "containers": [{"id": "carton", "inner_dimensions": {"length": "100", "width": "50", "height": "50"}}]}
    """);
var packedResult = JsonApi.PackFromJson(request);
var first = (JsonObject)((JsonArray)((JsonObject)((JsonArray)packedResult.Require("containers")).Items[0]).Require("placements")).Items[0];
Console.WriteLine(((JsonString)first.Require("placement_id")).Value);   // ["carton#1",0,0,0,"box","LWH"]
Console.WriteLine(PlacementId.Of("carton#1", 0, 0, 0, "box", "LWH"));   // the same text
```

## Validating a result

`ResultValidation.Validate(request, result)` is the reference validator every Packvium package
ships. It takes a request and a result as JSON documents, from this package or any other
engine, recomputes units, geometry, support and load from first principles, and returns the
issues it finds, each a `ResultIssue` with a `Code` and a `Detail` the same in every engine. An
empty list means the result is valid. A result that is not the contract's shape is refused with
`MalformedResultException`, whose `Kind` is `contract` or `shape`; a request whose boolean field
holds anything but `true`, `false` or `null`, or whose `units` is not an object, has a key
other than `length` or names an unknown length unit, is a `contract` refusal naming the field.

Support and load are judged as the engines enforce them. Once a support ratio applies, a raised
item resting on at most half its base must have its base centroid inside the convex hull of
its contact areas (`centre_of_gravity_unsupported`). `max_top_load` is held against the whole
stack an item bears, each item's weight shared among its bearers by contact area, so a deck
heavier than each pier's limit is valid when the piers share it (`top_load_exceeded`, `<id>
bears <load> ticks (limit <limit>)`). Crush and a compressible item's occupied volume use the
item's own footprint, not the clearance around it, and a nesting pair under a clearance shares
twice the clearance less of its height.

The validator recomputes the optimality lower bound from the request with its own copy of the
formulas. A stated `lower_bound` or gap that disagrees is `optimality_bound_mismatch` or
`optimality_gap_mismatch`, a score below the bound is `score_below_bound`, and
`proven_optimal` without an attained bound is `unproven_optimality_claim`; `status: optimal` is
accepted only for a complete result that attains the bound. A result that states no
`lower_bound` makes no claim and stays valid.

Every placement must carry the `placement_id` its own fields give, and no two may share one
(`placement_id_mismatch`, `duplicate_placement_id`), so a result a 1.9 engine produced no
longer validates: re-pack it. A result must echo the request's `currency` and state none the
request did not declare (`currency_mismatch`). A floor placement on a pallet is judged on its
overlap with the deck, a gusseted bag's girth on its flat width plus its gusset, and a reserving
machine's larger box is accepted when the tight one would break the reserve.

```csharp
using Packvium.Serialization;
using Packvium.Validation;

var request = JsonReader.Parse("""
    {"items": [{"id": "box", "quantity": 8, "dimensions": {"length": "50", "width": "50", "height": "50"}}],
     "containers": [{"id": "carton", "inner_dimensions": {"length": "100", "width": "100", "height": "100"}}]}
    """);
var result = JsonApi.PackFromJson(request);

foreach (var issue in ResultValidation.Validate(request, result))
{
    Console.WriteLine(issue);   // nothing: the result is valid
}
```

## Solver profiles

`solver_profile` in JSON, or the `SolverProfile` on a `PackingConfig`, picks how hard the
search tries:

| Profile | What it runs |
| --- | --- |
| `fast` | One ordering and one solver, plus one homogeneous-block start when the order has more than one item type. |
| `balanced` (default) | The extreme-point and layer searches over several item orderings, plus a homogeneous-block start. |
| `quality` | More orderings, more searches (homogeneous blocks, extreme points, maximal spaces, layers), a beam over container plans, and exact search for small orders. Slower. |
| `exact_small` | Bounded exact search when the order has at most `exact_item_limit` items (7, counting quantity). Above that, the `balanced` searches without its block start. |

Over JSON every profile defaults to `time_limit_ms` 1000, eight orderings (one under `fast`)
and `alternatives: 3`, the winner included. JSON `quality` also raises the candidates per item
and the beam width to 16, and the container-plan node limit to 100,000.

The factory methods set more per profile. `PackingConfig.Fast()`, `.Balanced()`, `.Quality()`
and `.ExactSmall()` default to 200, 1000, 5000 and 10000 ms (`timeLimitMs`). `Fast()` keeps 1
ranked answer, and `Quality()` runs 24 orderings and keeps 5 (`topK`), with the JSON `quality`
breadth. `new PackingConfig(...)` starts from the JSON defaults without that breadth, so
`new PackingConfig(SolverProfile.Quality)` searches with one candidate per item and no beam
unless you set `maxCandidatesPerItem`, `containerPlanBeamWidth` and `containerPlanNodeLimit`.
So `"solver_profile": "quality"` in JSON searches less than `PackingConfig.Quality()` unless you
set `multi_start_orders`, `alternatives` and `time_limit_ms` to match.

An `effort_budget` (`new PackingConfig(effortBudget: new EffortBudget(MaxSearchNodes: 20_000))`
in C#) makes any profile reproducible; see [Determinism](#determinism). The cross-engine detail
is in
[docs/GUIDE.md](https://github.com/packvium/packvium-python/blob/v1.13.0/docs/GUIDE.md#choosing-a-solver-profile).

## Commerce

`Packvium.Commerce.CommerceApi` prices a shipment, evaluates an eligibility policy and
resolves catalog versions from a document you supply. These are deterministic functions of
that document: they do not read the clock, use the network or keep hidden state.

```csharp
using Packvium.Commerce;
using Packvium.Serialization;

var document = JsonReader.Parse(File.ReadAllText("commerce.json"));
var quote = CommerceApi.Quote(document, JsonReader.Parse("""
    {"carrier_id": "acme", "service_id": "ground", "tariff_version": 1, "zone": "zone-a",
     "actual_weight_g": 1200, "volume_mm3": 6000000, "requested_accessorials": ["liftgate"]}
    """));
var decision = CommerceApi.EvaluatePolicy(document,
    JsonReader.Parse("""{"scope": "hazmat", "context": {"un_class": "1.4"}, "as_of": 0}"""));

Console.WriteLine(CommerceApi.CanonicalJson(quote));     // what you store, log and compare
```

A request the model cannot answer, such as a zone the tariff does not price, is a result
with a status and a code, not an exception. Only a malformed input throws
`CommerceInputException`. `Commerce.cs` holds a complete document.

## Execution plans

`Packvium.Execution.ExecutionPlan.Build` turns a result document into a plan an operator can
follow. What the solver decided is under `facts`; the sentences a screen shows are under
`presentation`, each with the fields it `cites`. It calls no solver and no validator.

```csharp
using Packvium.Execution;
using Packvium.Serialization;

var request = (JsonObject)JsonReader.Parse(requestJson);
var result = JsonApi.PackFromJson(request);
var plan = ExecutionPlan.Build(request, result);

// Steps are numbered only when you supply a loading order; otherwise the order is "unavailable".
var ordered = ExecutionPlan.Build(request, result, new Dictionary<int, IReadOnlyList<int>> { [0] = [1, 0] });

string canonical = ExecutionPlan.CanonicalJson(plan);   // the same bytes every Packvium engine emits
```

A loading order must be a permutation of the container's steps; anything else, or a result
that is not a result, throws `ExecutionPlanException`. Each alternative carries the first
score index at which it differs from the chosen answer.

`CanonicalJson` is RFC 8785: keys in UTF-16 order, numbers as JavaScript writes them, no
whitespace. A value that has no such spelling (a number beyond 2^53 - 1, a lone surrogate)
throws `CanonicalJsonException`.

## Operational artifacts

An operational artifact is the one document a warehouse or transport system needs to act
without calling an engine. It wraps the execution plan unchanged and adds geometry in ticks,
the result's display values, and provenance: the request itself, the catalog versions used,
the solver, and whether a replay can be exact. `ArtifactExports` turns it into canonical JSON,
an RFC 4180 CSV with one row per step and one per unpacked item, and a self-contained HTML work
order to print. Building and exporting call no solver, renderer or clock, and every Packvium
engine emits the same bytes.

```csharp
using Packvium.Artifacts;
using Packvium.Serialization;

var request = (JsonObject)JsonReader.Parse(requestJson);
var result = JsonApi.PackFromJson(request);
var orders = new Dictionary<int, IReadOnlyList<int>> { [0] = loadingOrder };   // optional

JsonObject artifact = OperationalArtifact.Build(request, result, orders);
string json = ArtifactExports.Json(artifact);            // RFC 8785, the bytes every engine builds
string csv = ArtifactExports.Csv(artifact);              // CRLF rows, quoted only where needed
string html = ArtifactExports.WorkOrderHtml(artifact);   // no script, no external resource

JsonValue stored = OperationalArtifact.Parse(json);      // a stored artifact exports the same way
```

`RouteSequence.SafeLoadingOrder` in `Packvium.Validation` computes a loading order from the
result's boxes; the artifact never invents one. Anything an artifact cannot carry throws
`OperationalArtifactException`, whose `Code` is the one every engine reports: `invalid_request`,
`invalid_result`, `invalid_plan_input`, `mixed_units`, `number_out_of_range`, `invalid_string`,
`invalid_value`, `unknown_format` or `invalid_json`. An integer past 2^53 - 1 in a printed field is
`number_out_of_range` rather than clamped. An export refuses a document of another
format by name, and a value with more than one spelling across languages (a boolean or a float
in a printed field) instead of guessing.

## Fixed placements and plan revisions

A request's `fixed_placements` are items already in a known place: loaded, or locked there by an
operator. Each names an item type, a container type and instance (from 1), a position and an
orientation. Fixed items take the first instances of their type, their containers open first
and are kept, and the solve packs the rest around them, with their weight, support and top load
counted. They come back with `"fixed": true`. A fixed set that cannot hold on its own is refused
with `FixedPlacementException` (a subclass of `InvalidRequestException`, code
`invalid_fixed_placement`) before any search, and the independent validator refuses an answer
that drops, moves or invents one.

A plan revision (`packvium-plan-revision/v1`) records what differed from an approved plan, as an
append-only chain hashed with SHA-256 over RFC 8785 bytes. Its events are `item_missing`,
`container_substituted`, `placement_locked` and `placement_verified`; locks and verified
placements become fixed placements of the derived request, and the replan is an ordinary solve
of it. Building a revision calls no solver, validator or clock, so every engine emits the same
bytes:

```csharp
using Packvium.Artifacts;
using Packvium.Revisions;
using Packvium.Serialization;

var root = PlanRevision.Root(JsonReader.Parse(requestJson));
var approved = OperationalArtifact.Build(root.Require("request"), JsonApi.PackFromJson(root.Require("request")));
var revision = PlanRevision.Derive(root, approved, JsonReader.Parse("""
    [{"sequence": 1, "type": "item_missing", "item_type": "slab", "quantity": 1}]
    """));
var replanned = JsonApi.PackFromJson(revision.Require("request"));        // an ordinary solve
var issues = PlanRevision.VerifyChain(new JsonArray([root, revision]));   // empty for an intact chain
string digest = PlanRevision.Digest(revision);                            // "sha256:..."
```

A box that an approved plan already cut to measure cannot be cut again. When a revision locks or
verifies an item in one, the derived request turns that box into a stock container named
`<type>@<revision>#<instance>`, at the size, price and tare the approved artifact records, takes
it from the machine's quantity and fixes the item inside it; new boxes are still cut to measure.
That size comes from the artifact, so `PlanRevision.VerifyChain(revisions, artifacts)` needs it,
and without it reports `artifact_required`. Events may quote a placement's `placement_id`, and
a signed rotation is accepted wherever the item is a hull.

`OperationalArtifact.ReplayLevel(result)` answers the replay promise an artifact of a result would
make, `exact` or `not_guaranteed`, without building the artifact.

A revision that cannot be built throws `PlanRevisionException`, whose `Code` is one every engine
reports: `invalid_revision`, `invalid_event`, `event_conflict`, `invalid_artifact`, or a
canonical-form code. `RevisionOutcomes.Record` in `Packvium.Intelligence` appends a revision's
events to an `OutcomeLedger`, where holdout replay already reads them.

## Weight rebalancing

`WeightRebalance.Rebalance` evens out the payload across the containers of a finished packing. It
is a separate step you call after `Packer.Pack`, never part of a solve: each round moves one item
from the heaviest container to a lighter one, and keeps the move only if the item has a real place
there and the whole packing still passes the independent validator. It never adds a container,
drops an item or moves a fixed placement, and it stops when no single move narrows the spread, or
after `maxMoves`:

```csharp
using Packvium.Domain;
using Packvium.Packing;
using Packvium.Units;

Item[] items = [new("paint", Dimensions.Mm("300", "300", "380"), Weight.Parse("24 kg"), 16, keepUpright: true)];
Container[] pallets = [new("pallet", Dimensions.Mm("1200", "800", "1000"), maxPayload: Weight.Parse("300 kg"))];
var packed = new Packer().Pack(items, pallets);
var rebalanced = WeightRebalance.Rebalance(new PackingRequest(items, pallets), packed.Containers, packed.Unpacked);
foreach (var move in rebalanced.Moves)
{
    Console.WriteLine($"{move.ItemId}: {move.FromContainerId} -> {move.ToContainerId}");
}
```

It is greedy, so the result is more even, not necessarily the most even split possible. Its time
limit (`timeLimitMs`, one second by default) is a wall clock, so a move search the clock cuts short
can differ between machines; give it a generous limit when the answer is stored or compared.

## Operator locks

An operator who is standing at the dock can pin a placement: *this printer stays here*.
`Packvium.Locks.OperatorLocks` re-solves the request with the lock applied and hands back a
second result beside the approved one, never an edited copy of it.

```csharp
using Packvium.Locks;

var locks = OperatorLocks.LocksFromPlan(plan, containerIndex: 0, itemTypes: ["printer"]);
var resolved = OperatorLocks.ResolveWithLocks(request, locks);

Console.WriteLine(resolved.Preserved);                  // True: every lock is in resolved.Result

var unreachable = new PlacementLock(containerIndex: 0, itemType: "printer", orientation: "LWH",
    positionTicks: (99_000_000, 0, 0));
var outcome = OperatorLocks.ResolveWithLocks(request, [unreachable]);
Console.WriteLine(outcome.Missing.Length);              // 1: the solve answered, the lock did not hold
```

A lock is addressed the way the execution plan addresses a placement: container index, item
type, orientation and position ticks, never an item id. A lock read from a plan also carries the
placement's `placement_id`, and whether it held is then checked by that id, so a re-solve that
opens the same containers in another order still preserves it; a lock built without an id keeps
the index rule. It becomes an ordinary placement
constraint in the `ExtensionRegistry`, so the re-solve runs the same solvers and the same
independent validator as any other: a lock can reserve its own slot, and cannot make the
engine accept a placement it would otherwise refuse. Two kinds of failure are kept apart:

- **A lock the solve cannot honour** (it would float a box, overload one below it, block a
  route) comes back as a result with `Preserved == false` and the lock in `Missing`.
- **A lock set that contradicts itself** (two locks whose boxes overlap, the same slot twice,
  an item type the request does not carry) throws `LockSetException` before any solve.

Locks have no field in the JSON request, so they exist only in code.

## Scenario comparison, recommendations and holdout replay

`Packvium.Intelligence` answers a different question from packing: is a proposed change,
such as a new carton set, actually an improvement? None of it returns a single blended score.
Two runs are compared order by order as a Pareto report, so you see which orders improved,
which regressed and which traded one axis for another.

```csharp
using Packvium.Intelligence;

var higherIsBetter = new Dictionary<string, bool> { ["cost_minor"] = false, ["utilisation"] = true };
var baselinePin = new ScenarioVersionPin(catalogVersion: 1);
var treatmentPin = new ScenarioVersionPin(catalogVersion: 2);

// Your evaluator packs one order under one pin and reports its metrics.
OrderRunResult Evaluate(string orderId, ScenarioVersionPin pin) =>
    new(orderId, succeeded: true, metrics: Measure(orderId, pin));

var baseline = Scenarios.RunScenario("current-cartons", baselinePin, orderIds, Evaluate);
var treatment = Scenarios.RunScenario("proposed-cartons", treatmentPin, orderIds, Evaluate);
foreach (var report in Scenarios.CompareScenarios(baseline, treatment, higherIsBetter))
{
    Console.WriteLine($"{report.Profile}: {report.Winner ?? "no winner"}");
}

// null when the paired evidence is below the floors you set; never a proposal with a caveat.
var recommendation = Recommendations.Propose("rec-cartons-2024", "adopt the proposed carton set",
    baseline, treatment, constraints: ["no placement the validator would reject"],
    rollbackPlan: "republish catalog version 1", minimumCohortSize: 4, minimumConfidence: 0.75);
```

- **`Recommendations.Propose`** averages only orders both arms packed, and has no access to
  any registry. Publishing is a separate call: `Approve` with your own callback, or
  `ApproveCatalog` and `ApprovePolicy` through the commerce `CatalogRegistry` and
  `PolicyRegistry`, which are append-only.
- **`OutcomeLedger`** records what really happened to each decision: the carton that shipped,
  measured weight, damage, returns. Each event type accepts a closed list of fields, a
  redelivered event is idempotent, a correction supersedes rather than overwrites, and
  `ViewAsOf` answers what was known at a past instant.
- **`Holdout.EvaluateOnHistory`** replays a recommendation on the decisions a time split holds
  out. It refuses a recommendation that cites its own holdout, runs your independent
  validator before any metric is compared, counts an arm the validator rejects as a failure
  whatever it cost, and reports recorded damage against the carton that actually shipped.

`Intelligence.cs` runs the whole story end to end.

## Command line

The NuGet package is the library only. The command-line program in `src/Packvium.Cli` is not
packed; build it from source. It keeps the same contract as every Packvium command line:
- It reads a JSON packing request on standard input and writes the result JSON to standard
  output.
- When a request is refused, it exits with status 1 and prints the reason on standard error.

```bash
dotnet build Packvium.slnx -c Release
echo '{"items":[{"id":"box","quantity":8,"dimensions":{"length":"50","width":"50","height":"50"}}],
       "containers":[{"id":"carton","inner_dimensions":{"length":"100","width":"100","height":"100"}}]}' \
  | src/Packvium.Cli/bin/Release/net10.0/Packvium.Cli
```

`Packvium.Cli commerce` reads one commerce case (`operation`, `document`, `request`) the same
way and prints the canonical result document. A malformed case exits 1 with `input error:` on
standard error. A rejection is a normal answer and exits 0.

`Packvium.Cli artifacts`, `Packvium.Cli revisions` and `Packvium.Cli validate` are test-only
subcommands: each reads a JSON list of cases on standard input and writes one JSON line per case
on standard output. `validate` takes `{"request", "result"}` pairs of JSON text and answers
`{"issues": [...]}` or `{"refusal": {"kind", "message"}}` for each.

## Examples

[`examples/`](https://github.com/packvium/packvium-dotnet/tree/main/examples) has twenty-three
examples, one file each, that you can read from top to bottom. Run one by name, or all of
them in turn:

```bash
dotnet run --project examples -- objectives
dotnet run --project examples
```

New here? Read `Basic.cs`, then `Objectives.cs`, which between them cover what most callers
need, and `Checkout.cs` shows the same call inside a project. `Units.cs` and `Serialization.cs` explain the two design choices that surprise people.
`Extensions.cs` comes late on purpose: reach for it only after the fields in `Constraints.cs`
have failed you.

| File | Run it with | What it shows |
| --- | --- | --- |
| [`Basic.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Basic.cs) | `-- basic` | The smallest useful call: items go in, placements come out. |
| [`Checkout.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Checkout.cs) | `-- checkout` | A shop's checkout: a cart mapped onto a request and the parcels read back, with the cheapest cartons chosen. Two methods hold everything Packvium-specific. |
| [`Fulfilment.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Fulfilment.cs) | `-- fulfilment` | An order from paid to labelled: a policy rule picks the service, the order is packed under its constraints, `ResultValidation.Validate` checks the plan, and each parcel is priced from a pinned tariff. |
| [`Objectives.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Objectives.cs) | `-- objectives` | All seven objectives, on loads where they choose differently, including the rate card that makes the heavier shipment the cheaper one, a rate card's `currency`, the lower bound that proves the value left behind is the least possible, and `maximum_volume` leaving more items behind to load more volume. |
| [`Constraints.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Constraints.cs) | `-- constraints` | Upright-only, floor-only, non-stackable, top-load limits and tags that keep two items apart, plus how to read why an item was refused, a crate allowed past the pallet deck by `pallet_overhang_limit`, a plank held to one supporter by `ground_contact_rule`, and a floor-loading limit set by `max_stack_density`. |
| [`StackingGroups.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/StackingGroups.cs) | `-- stacking_groups` | Which goods may rest directly on which: `stacking_group` and `accepts_stacking_groups` keeping a drum off a glass crate, the `stacking_group_incompatible` issue `ResultValidation.Validate` reports, an unclassified item refused, and a carton in between that makes the stack legal. |
| [`Policy.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Policy.cs) | `-- policy` | Named, versioned eligibility rules in the request's `policy`: `separate_tags` everywhere, `require_container_tag` only at one `facility`, a facility left unstated, and a refusal that cites its rule as `id@version`. |
| [`Units.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Units.cs) | `-- units` | Why there are no floats: fractional inches, exact ticks, and the one tick between a fit and a refusal. |
| [`Serialization.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Serialization.cs) | `-- serialization` | The request as JSON, the result in full, and which mistakes are refused and which are ignored. |
| [`Shapes.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Shapes.cs) | `-- shapes` | Items that do not fill their box: wedges sharing a crate as `convex_hull`, two copies of one wedge that need a signed rotation such as `-L-W+H`, a cushion that compresses until the crush limit refuses it, a gusseted bag that holds a layer more than a flat one, and a pouch standing on its `bottom_gusset_depth`, with its `achieved_dimensions` in the standing frame. |
| [`Nested.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Nested.cs) | `-- nested` | Units go into cartons and cartons go onto a pallet, in one call, and `level_beam_width` letting the pallet pick a dearer carton set that packs better. |
| [`Commerce.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Commerce.cs) | `-- commerce` | Rate a shipment, apply an eligibility rule and pin a catalog version. |
| [`Extensions.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Extensions.cs) | `-- extensions` | A rule the request has no field for, a ranking of your own, and what you give up by writing them. |
| [`Execution.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Execution.cs) | `-- execution` | A result turned into a work order: facts kept apart from screen text, a step order that is supplied or honestly absent, the same bytes in every engine, and an operator lock that is honoured, refused, or rejected as a contradiction. |
| [`Intelligence.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Intelligence.cs) | `-- intelligence` | Prove a carton change is better before publishing it: two scenarios compared order by order, a proposal or an explicit refusal to make one, and a replay on history the proposal has never seen. |
| [`Artifacts.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Artifacts.cs) | `-- artifacts` | Hand a result to a warehouse system with no engine: one document with the request and solver inside, a CSV to import, a work order to print, and a refusal of a format it does not know. |
| [`Revisions.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Revisions.cs) | `-- revisions` | Replan a half-loaded job: a missing slab and a locked cube recorded against the approved plan, a replan that keeps the cube where it is, an audit that notices an edited chain, and a box already cut to measure (with a void-fill reserve) stocked for the replan. |
| [`Rebalancing.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Rebalancing.cs) | `-- rebalancing` | Even out two pallets after packing: the moves made, the packing still valid, and a single pallet left as it is. |
| [`Reproducibility.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Reproducibility.cs) | `-- reproducibility` | The same answer on every machine: a clock-limited search on four simulated hosts, an effort budget that answers alike on all of them, and how to read `termination`. |
| [`FixedPlacements.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/FixedPlacements.cs) | `-- fixed_placements` | A trailer already partly loaded: packed around what is on board, the cost of a pallet left in the middle, a record that cannot be true, and a loaded pallet fixed by quoting its `placement_id`. |
| [`Limits.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Limits.cs) | `-- limits` | A van and cargo bikes: obstacles, `max_items`, tag limits, container eligibility and `max_containers`, and what each refusal proves. |
| [`Trucking.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Trucking.cs) | `-- trucking` | A van on a three-stop route within its axle ratings: the axle reactions, the unloading and loading orders, and what the driver can reach. |
| [`Errors.cs`](https://github.com/packvium/packvium-dotnet/blob/main/examples/Errors.cs) | `-- errors` | A refused request turned into a useful answer, the way a web handler would: reason, pointer and message, items in place that cannot be there, and a short load that is not an error. |

The test suite runs every example and checks its output against a recorded copy; the output
uses the notation shared by every Packvium language.

## Determinism

The same input and seed always give the same result, on every machine and every run:

- **No floating-point geometry.** Length is counted in ticks of 1/16000 mm and weight in ticks
  of 1/8 µg, so rounding cannot change where an item is placed.
- **No hidden inputs.** Nothing reads the culture, the random number generator or the order of
  a hash table. Names are ordered by Unicode code point, as in every Packvium engine.
- **The clock only stops a search.** Its only effect is the time limit you set. When you need
  byte-identical results under truncation too, set an effort budget instead
  (`configuration.effort_budget`); the examples set a generous 60-second limit as a safety
  fuse, so a busy machine cannot cut a solve short. Under an effort budget the time limit is
  only that fuse: every portfolio start may use all the time left, and
  `effort_limit_reached` means the budget refused work the search still had, so a start that
  finishes on exactly its budget is `complete`. No `algorithm.metrics` counter ends above its
  limit. Read `termination.any_start_truncated` when an answer must not depend on the budget.
- **Checked answers.** An independent validator checks every solution again, with logic
  separate from the search, and every item that was not placed comes back with a reason code
  and the level of proof behind it.
- **One order for what is left out.** `unpacked_items`, and `PackingResult.Unpacked`, list
  items in the order the request gives them and the instances of one item by their number, in
  the answer and in every alternative. Which instances a search leaves out is its own choice;
  the order it reports them in is not:

```csharp
using Packvium.Domain;
using Packvium.Packing;

var leftOver = new Packer().Pack(
    [new Item("wide", Dimensions.Mm("300", "50", "50")),
     new Item("cube", Dimensions.Mm("50", "50", "50"), quantity: 2),
     new Item("tall", Dimensions.Mm("50", "50", "300"), quantity: 2)],
    [new Container("box", Dimensions.Mm("100", "100", "100"), quantity: 1)]);
foreach (var unpacked in leftOver.Unpacked)
{
    Console.WriteLine(unpacked.Instance.Id);   // wide#1, then tall#1, then tall#2
}
```

## Guarantees

The guarantees are the same as in every Packvium engine, and
[Packvium's guarantees](https://github.com/packvium/packvium-python/blob/v1.13.0/docs/GUARANTEES.md)
states them. Every release of this package is checked against the shared Packvium conformance
corpus for that version, which lives outside this repository:

- **Packing.** All 489 packing requests with a recorded answer give the reference engine's
  result byte for byte in canonical form, the optimality bound and gap included, and all 21
  requests that must be refused are refused with the expected message. Every case of the shared
  objective-bound and nested-beam scenes gives its answer.
- **Everything built from a result.** The execution plan of every one of those 489 results,
  all 514 operational-artifact cases (JSON, CSV and HTML, or the expected error code), all 153
  plan-revision cases and all six operator-lock cases give the reference engine's bytes.
- **Requests and commerce.** All 420 malformed requests are refused with the reference engine's
  code, reason, field and message, built as JSON and, wherever objects can hold them, as
  objects, and all 83 commerce cases give its answer.
- **Warnings and reasons.** The 3 cases that pin the unsupported-placements warning and the 13
  that pin an unpacked reason give the expected warning and reasons.
- **Result validation.** `ResultValidation.Validate` gives the reference validator's issues, or
  its refusal, on every case of the shared full result-validation suite. Every
  runner-up in `alternatives` is valid and equal to the reference engine's, and a request
  respelled in other units gets the same answer in ticks. Every result numbers its containers
  per type, as every engine does.

In this repository, `dotnet test` runs the unit tests, the CLI tests and every example; the
tests that need the conformance corpus skip and say why.

## Differences from the reference engine

Valid requests get identical results. This package differs in a few places, none of which the
conformance corpus reaches:

- **64-bit ticks.** Lengths and weights are stored as 64-bit ticks, as in PHP. The shared
  ceilings refuse every larger measure a request can carry, at the same pointer and with the same
  message as Python. What remains is a fixed-placement position or a `seed` past the 64-bit
  range, a domain object built with a side or weight past it, and a dimensional weight past it
  under `shipping_cost` or `lowest_landed_cost`: this package refuses or stops on them, whereas
  Python would keep calculating with larger integers.
- **Schema-invalid input is refused.** A few such values are refused where Python would happen
  to coerce them, for example a non-string tag.
- **No parallel portfolio.** It can only be enabled programmatically, never from a request, so
  it is not included. Every start runs one after another, which is how the reference engine
  runs them.

## Versioning

The package follows [Semantic Versioning](https://semver.org/spec/v2.0.0.html), and each
version matches the Packvium release of the same number: 1.13.0 here passes the 1.13.0
conformance corpus. The request and result formats, status codes and the objective vector are
frozen for all of 1.x. What changed in each release is in the
[changelog](https://github.com/packvium/packvium-dotnet/blob/main/CHANGELOG.md).

## The Packvium family

There are packages for Python (`pip install packvium`), PHP (`composer require
packvium/packvium`), Java, Go, Rust, Node.js and the browser. They all accept the same requests,
so you can mix them in one system. Python, PHP, Java, .NET and Go return identical results at
the same version; Rust and JavaScript return a valid answer at or above the objective floor.
Documentation, the constraint reference and benchmarks are at [packvium.com](https://packvium.com).

## License

MIT.
