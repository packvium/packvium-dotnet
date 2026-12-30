# Changelog

What changed in `Packvium` on NuGet, release by release. The format follows
[Keep a Changelog](https://keepachangelog.com/1.1.0/) and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.15.0]

Answers every request the way Packvium 1.15.0 does in the other languages. No API change.

- **Fixed:** an order whose `effort_budget` ran out is finished by one bounded step instead of left with units
  behind.
- **Fixed:** a fraction with more than 64 digits on a side is read as its value.
- **Fixed:** a made-to-measure box heavier than half the weight limit is accepted, and a light item beside a very
  heavy tare no longer raises an `OverflowException`.
- **Fixed:** commerce reads a `null` `tariffs`, `policy_rules` or `catalogs` as an absent section.
- **Changed:** an execution plan reads `12.0` as 12.
- **Changed:** the board of a made-to-measure box counts in the weight ceiling of 2^63 − 1 ticks. A
  request past it is refused by name.

## [1.14.1]

Answers every request the way Packvium 1.14.1 does in the other languages. No API change.

- **Fixed:** loads of one item type use fewer or cheaper boxes where a regular lattice leaves
  room.
- **Fixed:** an item turned no taller than its `nesting_height` no longer crashes the solver.
- **Fixed:** a `lowest_cost` plan cut by a limit is reported as cut.
- **The result validator also reports** `gross_weight_mismatch` and `duplicate_container_id`, and
  axles that are not one front and one rear axle inside the container are refused.

## [1.14.0]

Answers every request the way Packvium 1.14.0 does in the other languages, checked against the
1.14.0 conformance corpus.

Check these before upgrading:

- **Refused before any solve:** a seed outside plus or minus 2^53 − 1, more than 1,000,000
  units in all, and a billing objective whose boxes could bill past 2^63 − 1 ticks. The
  upgrade guide says what to send instead.
- **`lowest_cost` keeps the cheaper of two greedy plans,** so two cheap boxes can replace one
  dear one.
- **The result validator reports `policy_rule_broken`** for a result that breaks the request's
  policy.
- **Fixed:** the validator refuses an item id or tag that is not a string as `shape`.

## [1.13.0]

Matches Packvium 1.13.0, and from this release on ships with the other languages at the same
version: all 493 packing requests with a recorded answer and all 20 requests that must be
refused in the 1.13.0 conformance corpus, byte for byte in canonical form, all 88 commerce
cases, the execution plan of every one of those results, all 518 operational-artifact cases,
all 420 malformed-request cases, all 153 plan-revision cases, and the pinned
unsupported-placement and unpacked-reason scenes. No schema change; callers must check the two
behaviour changes under *Changed*.

### Added

- **Two new examples,** `Policy` and `StackingGroups`. `Constraints` adds `ground_contact_rule`
  and `max_stack_density`, `Objectives` adds `maximum_volume`, and `Shapes` adds a pouch
  standing on its bottom gusset.

### Changed

- **`Recommendations.Approve`, `ApproveCatalog` and `ApprovePolicy` refuse a negative time
  before they publish.** They used to append to the registry, or call the publisher, and then
  throw `approved_at cannot be negative`.
- **Commerce refuses fractional numbers.** A number with a fractional part in a policy
  predicate `value` or anywhere in `request.context`, lists and nested objects included, is
  refused with `expected an exact integer` at its path, such as `request.context['max_c']`. The
  keys of an object are checked in code-point order, so the first refusal is the same in every
  engine. A whole number written as a float reads as that integer everywhere in a commerce
  document or request: `2.0` in a predicate now equals `2` in the context, where 1.12.0 never
  matched them.
- **An execution plan refuses a value that is not an exact integer.** A coordinate in ticks or a
  score entry (the winner's or an alternative's) that is a fraction, a string, a boolean or null
  is refused with `<what> must be an exact integer, got <value>`. 1.12.0 truncated a fractional
  tick and checked a score entry only where two scores first differed. Only a malformed result
  reaches this path.
- **Building an execution plan from a malformed result names what is wrong:** a missing `position`, axis, `ticks`, `item_type` or `orientation` by its path (such
  as `'position.y'`), and a `score` that is not a list as `score must be a list of exact
  integers`. The port used to read `0`, `""`, `false` and `{}` as an
  empty score.

## [1.12.0]

Matches Packvium 1.12.0: all 489 packing requests with a recorded answer and all 21 requests
that must be refused in the 1.12.0 conformance corpus, byte for byte in canonical form, all 83
commerce cases, the execution plan of every one of those results, the six operator-lock cases,
all 514 operational-artifact cases, all 420 malformed-request cases, all 153 plan-revision
cases, the 3 cases that pin the unsupported-placements warning, the 13 that pin an unpacked
reason, every case of the shared objective-bound and nested-beam scenes, and every case of the
full result-validation suite. Every runner-up in `alternatives` is valid and equal to the
reference engine's, every request of the unit-spelling cover gets the same answer in ticks, and
every result numbers its containers per type. A contract release; callers must check the
behaviour changes under *Changed*.

### Added

- **The public API stays source- and binary-compatible with 1.11.0.** Nothing public was
  added, changed or removed apart from the version.

### Changed

- **The money ceiling covers sums.** Take the dearest containers a request can open, as many as
  it has items and no more of a type than its `quantity`: their `cost_minor`, or the price of a
  box cut to measure, must come to at most 9007199254740991 minor units in all, and so must the
  top brackets of their rate tables with the fuel surcharge. Otherwise the request is
  `invalid_request` / `above_maximum` at `/containers` (`must cost at most ...` or `must bill
  at most ... minor units in all across the containers the items can open`), on the JSON path
  and on objects.
- **Commerce integers are capped at plus or minus 9007199254740991.** Every integer field a
  commerce document reads must be a JSON integer within that range; anything else throws
  `CommerceInputException` (`expected an exact integer`) before any arithmetic runs.
- **The measure grammar is finished.** Only the six ASCII spaces are trimmed from either end of
  a measure, so one padded with U+00A0 or another non-ASCII space is `wrong_type`; inside the
  number U+00A0 reads as a space (`"2\u00a01/2 in"` is 2 1/2 inches), but not before a unit
  (`"100\u00a0mm"`, which this package read before). A unit suffix folds ASCII case only: the
  Kelvin sign no longer reads as `k` in `"7 \u212Ag"`, though a measure object whose `unit` is
  spelt that way still reads as kilograms.
- **One order for unplaced items.** `unpacked_items`, and `PackingResult.Unpacked`, list items
  in the order the request gives them and the instances of one item by their number, in the
  answer and in every alternative. Which instances a search leaves out is unchanged.

### Fixed

- **A container `quantity` past 2147483647** is read at its stated value instead of being
  refused with an arithmetic-overflow message; the objective bound and the money sum read the
  stated count.
- **The unloading checks run in O(n^2 * d)** for n boxes and d directions, in the engine's
  removal order and, separately, in `ResultValidation.Validate`, where a rescan after every
  removal cost O(n^3 * d). Every answer and every verdict is unchanged.

## [1.11.0]

Matches Packvium 1.11.0: all 488 packing requests with a recorded answer and all 20 requests
that must be refused in the 1.11.0 conformance corpus, byte for byte in canonical form, all 81
commerce cases, the execution plan of every one of those results, the six operator-lock cases,
all 513 operational-artifact cases, all 410 malformed-request cases, all 152 plan-revision
cases, the 3 cases that pin the unsupported-placements warning, the 12 that pin an unpacked
reason, every case of the shared objective-bound and nested-beam scenes, and every case of the
full result-validation suite. Every runner-up in `alternatives` is valid and equal to the
reference engine's, every request of the unit-spelling cover gets the same answer in ticks, and
every result numbers its containers per type. A feature release; callers must check the
behaviour changes under *Changed*.

### Added

- **Bottom gussets and standing pouches.** A `gusseted_bag` takes `bottom_gusset_depth` beside
  `side_gusset_depth` (either alone, or both; at most twice the flat length), which lengthens the
  loop along the bag to `2(a + c) <= 2L + K`, and `orientation: "standing"`, which packs a bag
  with a bottom gusset upright in a `W x H x L` frame. On objects: `Container(bottomGussetDepth,
  bagOrientation)`, `FlatBag.Flat`, `FlatBag.Standing` and `FlatBag.Orientations`,
  `Container.BottomGussetDepth`, `BagOrientation`, `UprightFrame` and `Girth`, the `Girth`
  record, and `FlatBag.GirthFor` and `StandingDimensions`. The validator holds both frames.
- **A certified lower bound under `shipping_cost` and `lowest_landed_cost`:** the summed billed
  weight and the summed landed charge, read with the request's `dimensional_weight_divisor`,
  stated in `optimality.lower_bound` with its gap, and checked by
  `ResultValidation.Validate`. It is withheld without a divisor, or when the inventory cannot
  carry, at a price it lists, a packing that attains the unpacked bound.
  `ObjectiveBounds.ForRequest(items, containers, objective, config)` gives it on objects.
- **`examples/Checkout.cs` and `examples/Fulfilment.cs`:** a cart mapped onto a request and
  read back as parcels, and an order taken from a policy decision through packing, validation
  and a quote.
- **The public API stays source- and binary-compatible with 1.10.0.** `Container` keeps its
  1.10 constructor as an overload beside the one with the two bag fields, and
  `FlatBag.GirthAdmits`, `FitsAlone` and `ObjectiveBounds.ForRequest` keep their 1.10
  signatures; everything else is an addition.

### Changed

- **One measure grammar.** A measure is an optional sign, ASCII digits, an optional fractional
  part with a digit on each side of the point, `n/d` or `w n/d`, then an optional unit. Newly
  refused as `wrong_type`: exponents (`1e3`), underscores (`1_000`), a bare `.5` or `5.`, and
  digits outside ASCII (`١٢`, full-width digits), which this package read before. A very long
  number in a packing request is refused in time linear in its length.
- **One money ceiling, 9007199254740991 minor units.** A `rate_table` whose top bracket, at the
  larger of its price and the minimum charge plus the fuel surcharge rounded up, passes it is
  `invalid_request` / `above_maximum` at the rate table, on the JSON path and on objects. A
  commerce quote throws `CommerceInputException` at the first amount past it (dimensional
  weight, billed weight, base charge, fuel, each accessorial, total) instead of answering with
  a number a double cannot hold, and a plan revision refuses a
  box already cut to measure that its machine prices past it (`invalid_revision`).
- **`hull_vertices` holds at most 32 points** (`above_maximum`, `must have at most 32
  vertices`), on the JSON path and on objects (`Hull.MaximumHullVertices`).
- **Code-point order.** A commerce document's zones are checked in code-point order of their
  names, so the first bad zone named is the same in every engine, and an id with a lone
  surrogate sorts by its own value rather than as U+FFFD.
- **The reason an item is reported unpacked no longer depends on a clock.** The support
  diagnosis behind `insufficient_support` ran under a 2-second budget, so a loaded machine could
  report `no_feasible_placement` instead; it is now a function of the request and the layout.
- **New refusals for bags:** `bottom_gusset_depth` or a non-flat `orientation` on anything but a
  `gusseted_bag` (`not_allowed`), an unknown `orientation`, a standing bag without a bottom
  gusset (`missing_field`), and a bottom gusset deeper than twice the flat length.

## [1.10.0]

Matches Packvium 1.10.0: all 486 packing requests with a recorded answer and all 19 requests
that must be refused in the 1.10.0 conformance corpus, byte for byte in canonical form, all 76
commerce cases, the execution plan of every one of those results, the six operator-lock cases,
all 511 operational-artifact cases, all 382 malformed-request cases, all 152 plan-revision
cases, the 3 cases that pin the unsupported-placements warning, the 12 that pin an unpacked
reason, every case of the shared objective-bound and nested-beam scenes, and every case of the
full result-validation suite. Every runner-up in `alternatives` is valid and equal to the
reference engine's, every request of the unit-spelling cover gets the same answer in ticks, and
every result numbers its containers per type. A feature release; callers must check the
behaviour changes under *Changed*.

### Added

- **Pallet overhang.** `Container(palletOverhangLimit: new OverhangLimit(length, width))`, or
  `container.pallet_overhang_limit`, lets a load pass the deck by that length at each end and
  width at each side. Only the deck bears weight; the packed pallet reports
  `achieved_dimensions` and is billed and handed up at the larger of its declared footprint and
  that size. A load the deck holds is never overhung. Refused beside access directions, axles,
  made-to-measure, obstacles, a void-fill reserve, any `stop_index` or a flat bag.
- **Made-to-measure boxes keep a void-fill reserve,** cut larger on the machine's grid when the
  tight cut would break it. A plan revision turns a box an approved plan already cut into a stock
  container `<type>@<revision>#<n>`, and `PlanRevision.VerifyChain` needs that revision's
  artifact (`artifact_required`).
- **Nested packing carries a beam across levels:** `NestedPacker.Pack(items, levels,
  levelBeamWidth)` keeps the K best chains from one level to the next; K = 1 is the greedy
  chain, answer for answer.
- **Certified optimality bounds for `maximum_value`, `open_dimension_height` and
  `maximum_volume`,** each with the key only that objective ranks by.
- **`currency`:** an optional ISO 4217 code on the request and on each `rate_table`, echoed on
  the result and every alternative and never scored. `Packer.Pack(items, containers,
  fixedPlacements, currency)` and `PackingResult.Currency` carry it on objects.
- **Gusseted bags:** `deformable_boundary.kind: "gusseted_bag"` with `side_gusset_depth`
  (`FlatBag.GussetedBag`, `sideGussetDepth`) widens the width girth to `b + c <= W + G`.
- **`placement_id` on every placement:** the canonical JSON of `[container id, x, y, z,
  item_type, orientation]`, from `PlacementId.Of`. Fixed placements, revision events, the
  execution plan and operator locks may quote it.
- **24 proper rotations for convex hulls:** signed codes such as `-L-W+H` in
  `allowed_rotations`, results, fixed placements and revision events (`Rotations.Every`); the
  default stays the six legacy codes.
- **The public API stays source- and binary-compatible with 1.9.0.** Every constructor and
  method that gained a parameter keeps its 1.9 signature as an overload: `Container`,
  `FixedPlacement`, `PlacementLock`, `RateTable`, `PackingRequest`, `PackingResult`,
  `FlatBag.GirthAdmits` and `FitsAlone`, and `FixedPlacementShapes.Read`. `PackingCall` keeps
  its eight-argument constructor and eight-element deconstruction beside the ones with
  `Currency`. `Rotation` gains 18 members, the signed codes, as additions; a `switch` over it
  should handle them.

### Changed

- **`units` refuses every key but `length`:** `{"length": "cm", "weight": "kg"}` used to read
  bare weights as grams; it is now `invalid_request` / `not_allowed` at `/units/weight`.
- **A result without `placement_id` no longer validates:** `ResultValidation.Validate` reports
  `placement_id_mismatch` on every placement of a result a 1.9 engine produced, and
  `duplicate_placement_id` on a repeated one. Re-pack, or validate it with the 1.9 package.
  A result must also echo the request's `currency` (`currency_mismatch`).
- **Operator locks resolve by `placement_id`:** a lock read from a plan carries the placement's
  id, and `OperatorLocks.ResolveWithLocks` checks it by that id rather than by the container's
  position in the emitted list, which the contract does not fix. A lock built without an id
  keeps the index rule.
- **Artifact exports refuse an integer past 2^53 - 1** with `number_out_of_range` instead of
  clamping it.
- **New refusals:** a signed rotation on anything but a convex hull (`invalid_value`); an item
  whose `keep_upright` leaves none of its `allowed_rotations`; a fixed placement whose
  `placement_id` does not name its own position (`invalid_fixed_placement`), and a revision
  event whose `placement_id` is not a string (`invalid_event`); a rate table
  whose `currency` differs from the request's, or names one the request does not; a pallet
  overhang beside the features above.

## [1.9.0]

Matches Packvium 1.9.0: all 473 packing requests with a recorded answer and all 12 requests
that must be refused in the 1.9.0 conformance corpus, byte for byte in canonical form, all 76
commerce cases, the execution plan of every one of those results, the six operator-lock cases,
all 494 operational-artifact cases, all 304 malformed-request cases, all 102 plan-revision
cases, the 3 cases that pin the unsupported-placements warning, the 12 that pin an unpacked
reason, every case of the shared objective-bound scene, and every case of the full
result-validation suite. Every runner-up in `alternatives` is valid and equal to the reference
engine's, and every request of the unit-spelling cover gets the same answer in ticks. A release
of fixes and parity with no schema change; callers must check the behaviour changes under
*Changed*.

### Changed

- **One admission ceiling.** A length past 2^53 - 1 ticks is `invalid_request` /
  `above_maximum`, `must be at most 9007199254740991 ticks`, and an item, container,
  cut-to-measure size or obstacle box enclosing more than 10^30 cubic ticks is `above_maximum`,
  `must enclose at most 10^30 cubic ticks`, at its pointer, on the JSON path and on objects.
- **One ceiling for weight.** Every item's weight times its quantity, plus the heaviest
  container tare, is at most 2^63 - 1 weight ticks, refused at `/items` past it; a weight
  written as a JSON number past 2^53 - 1 must be written as a string.
- **A side that reads as zero ticks is `invalid_value` / `must be positive`**, and an obstacle
  box, or one of its `additional_boxes`, outside its container `lies outside inner_dimensions`
  at that box's pointer. A wrong-type obstacle `origin` is refused; a null `origin` or coordinate
  is zero and a null `additional_boxes` is empty. An obstacle `id` is read as text, whatever its
  JSON type, as every engine reads it.
- **A compressible item bears its load on its own footprint.** Under a clearance the crush
  check and its occupied height take the item's own footprint and height, not its envelope's.
- **Nesting under a clearance shares the items' own overlap, and a deep column nests in
  pairs**: once twice the nesting height passes an item's height, the second copy sinks into the
  first and the third rests on the pair. `used_volume_ticks3` no longer goes negative for a
  narrow nesting item under a clearance.
- **A plan beam compares every container type:** a width above 1 runs at least
  `width x types` trials whatever the node limit.
- **Requests whose areas or volumes pass a 64-bit integer are answered exactly**, as the
  reference engine answers them, instead of overflowing in the grid and lattice layouts and the
  stack-load checks.
- **`ResultValidation.Validate` checks the centroid and the cumulative stack load.** Once a
  support ratio applies, a raised item on at most half its base with its centroid outside its
  contact hull is `centre_of_gravity_unsupported`. `max_top_load` is held against the whole
  stack an item bears, shared among its bearers by contact area, so a deck on piers that every
  engine returns is accepted and the overloaded bearer is named (`<id> bears <load> ticks
  (limit <limit>)`); the rule that held a resting item's whole weight against every bearer is
  gone. Crush, occupied volume and nesting volume follow the two changes above.
- **Policy membership follows the reference engine.** A value tested against a text, an
  object or a list answers as the reference engine's policy does, a test against anything else
  is refused, and a catalog version with a negative `resolved_at` is refused.

## [1.8.0]

Matches Packvium 1.8.0: all 457 packing requests with a recorded answer and all 12 requests
that must be refused in the 1.8.0 conformance corpus, byte for byte in canonical form, all 55
commerce cases, the execution plan of every one of those results, the six operator-lock cases,
all 478 operational-artifact cases, all 238 malformed-request cases, all 102 plan-revision
cases, the 3 cases that pin the unsupported-placements warning, the 12 that pin an unpacked
reason, every case of the shared objective-bound scene, and all 5554 pairs of the
result-validation suite. Results gain the optimality lower bound and gap, and three behaviours
a caller may depend on change (see *Changed*).

### Added

- **The optimality lower bound and gap in every packed result.** Under the `default` and
  `lowest_cost` objectives, the result and each entry of `alternatives` carry `optimality.lower_bound`: in the
  result's own score order, the least score any packing that obeys the request's rules can
  have, through the first position the result misses. On that position `gap_key` names it,
  `absolute_gap` is the score minus the bound, and `relative_gap` is
  `{"numerator": absolute_gap, "denominator": bound}`, unreduced, left out when the bound is 0.
  A result that attains the whole bound carries no gap. The bound is computed once per pack
  from the request alone, over every instance including fixed placements, so it never depends
  on which solver won or on the clock. It is withheld, and the pack still answers, for any other
  objective, a custom `ISolutionScorer`, a made-to-measure container, a request whose sums pass
  the declared ceiling, and an `infeasible` or `invalid_result` answer. In code the fields are
  attributes of `PackingResult.Optimality`: `lower_bound` is an `ImmutableArray<long>`,
  `gap_key` and `absolute_gap` are `long`, and `relative_gap` is the new
  `RelativeGap(Numerator, Denominator)`.
- **`ResultValidation.Validate` checks the bound.** It recomputes the bound from the request
  with its own copy of the formulas and reports `optimality_bound_mismatch`,
  `optimality_gap_mismatch`, `score_below_bound` and `unproven_optimality_claim`; `optimal` is
  accepted only for a complete result that attains the bound. A result without `lower_bound`
  stays valid.

### Changed

- **`optimal` comes only from attaining the bound.** A complete result whose score attains its
  `lower_bound` reports `status: optimal` and `optimality.code: proven_optimal`, where it
  reported `feasible` / `not_proven`; an exhaustive `exact_small` search alone no longer makes a
  result `optimal`. Code that treats only `feasible` as success must accept `optimal` too.
- **An effort budget names a stop, and no longer slices the clock.** `effort_limit_reached`,
  the `effort_limit` termination code and a start's `truncated` now mean the budget refused work
  the search still had; a start that finishes on exactly its budget is `complete`. No
  `algorithm.metrics` counter ends above its limit. Under an `effort_budget` every portfolio
  start may use all the time that is left, so the clock stops the search only as a whole and
  sets `time_limit_reached`. Read `termination.any_start_truncated` when an answer must not
  depend on the budget.
- **A boolean request field refuses anything but `true`, `false` or `null`.**
  `keep_upright`, `stackable`, `must_be_on_floor` and
  `configuration.require_placement_coordinates` are refused as `invalid_request` /
  `wrong_type`, `must be a boolean`, at their pointer; before, `"no"` was read as true.
  `ResultValidation.Validate` refuses such a request as `contract`, naming the field, and reads
  `null` as the default.
- **The axle check is O(1) per candidate**, summing the placed load once per scene instead of
  once per candidate. Answers and counters are unchanged.
- **Package tags** gain `box-packing` and `load-planning`.

### Fixed

- **`solvers: ["homogeneous_blocks"]` packs under `fast` and `balanced`.** The named solver
  read those profiles' node limit of one and stopped before its first block; it now carries the
  100 000-node bound the added block start already had. A stop at `container_plan_node_limit`
  is no longer reported as a time limit.
- **`units.length: null` means millimetres**, as `output.length_unit: null` and
  `output.weight_unit: null` already meant the default; it was refused as `unsupported length
  unit: None`. A `units` that is not an object is `wrong_type`, and an unknown `units.length` is
  `invalid_unit`, in requests and in operator-lock re-solves alike. `ResultValidation.Validate`
  reads `units: null` and `units.length: null` as millimetres, and refuses a non-object `units`
  or an unknown `units.length` as `contract`, naming the field.

## [1.7.0]

Matches Packvium 1.7.0: all 451 packing requests with a recorded answer and all 12 requests
that must be refused in the 1.7.0 conformance corpus, byte for byte in canonical form, all 55
commerce cases, the execution plan of every one of those results, the six operator-lock cases,
all 472 operational-artifact cases, all 207 malformed-request cases, all 102 plan-revision
cases, the 3 cases that pin the unsupported-placements warning, the 12 that pin an unpacked
reason, and all 5451 pairs of the result-validation suite. A valid request keeps its meaning;
`quality` may now answer better (see *Changed*).

### Added

- **`ResultValidation.Validate(request, result)`**, the reference validator, in
  `Packvium.Validation`. It judges a result of any Packvium engine from the request and result
  JSON alone and returns the same `ResultIssue` list, code and detail, as every other engine's
  validator. A result that is not the contract's shape throws `MalformedResultException`, whose
  `Kind` is `contract` or `shape`.

### Changed

- **`quality` looks ahead in the block solver.** Each round completes its four leading blocks
  on a copy and keeps the one whose completion ranks best, within 64 times
  `container_plan_node_limit` lattice nodes. The answer is never worse than before, and can be
  better. Under a tight effort budget it can now report `truncated` where 1.6.0 did not.
- **Every closed vocabulary of the request schema is refused by name.** An unknown rotation,
  `shape_type`, `ground_contact_rule`, solver, output unit, dimensional-weight unit or
  fixed-placement `orientation` is `invalid_request` / `not_allowed` at its pointer. `ticks` is
  no longer accepted as an output unit, and output and dimensional-weight units must be the
  lower-case codes.
- **`nesting_height` must be below the item's height**, refused as `invalid_value` at its
  pointer.
- **A result without an `output` block is written in the request's own length unit, spelt as
  its code**: `"Inches"` writes `in`, `tick` writes `mm`.
- **When a request breaks several rules, the first is named in a fixed order**: unsupported
  fields, units, output, configuration, each item, item ids, each container, container ids,
  fixed placements.
- **A request built from objects is refused as the JSON request is.** Constructors throw
  `ObjectRefusal`, an `InvalidRequestException` carrying the schema's reason and no field,
  instead of a bare `ArgumentException`; `Packer.Pack` refuses what the JSON rules refuse with
  the same reason, pointer and message. A `FixedPlacement` counting its container from 0 is no
  longer refused by its constructor but by `Pack`, as `invalid_fixed_placement`. A measure
  refused while it is read throws `UnitRefusal`, which carries the reason too.
- **The orientation refusal names the codes**: `orientation must be one of
  ["LWH","LHW","WLH","WHL","HLW","HWL"]`, in fixed placements and in plan revisions.

### Fixed

- **A `covered` item counts only boxes it really rests on.** A neighbour that touches a corner
  along an edge no longer counts as covering it.
- **The unloading-order violation names the lowest-index blocker**, the same one every engine
  names.
- **A tall stack no longer walks one call frame per level** when its stacking and route rules
  are checked.
- **An axle-balanced candidate point already offered is not scanned again**, which changed only
  the counted effort.
- **A non-integral number inside a `{"value": ...}` measure is refused** as `wrong_type`, as
  every other engine refuses it; it was read as a decimal before.
- **Python-style quoting in messages follows Unicode 14** on every .NET runtime, so a message
  that quotes an unusual character reads the same on .NET 8 and .NET 10.

## [1.6.0]

Matches Packvium 1.6.0: all 435 packing requests with a recorded answer and all 11 requests
that must be refused in the 1.6.0 conformance corpus, byte for byte in canonical form, all 55
commerce cases, the execution plan of every one of those results, the six operator-lock cases,
all 456 operational-artifact cases, all 177 malformed-request cases, all 102 plan-revision
cases, and the 3 cases that pin the unsupported-placements warning and the 9 that pin an
unpacked reason. A request that uses none of the new fields keeps its
meaning; `fast` and `balanced` may now answer better (see *Changed*).

### Added

- **Made-to-measure containers.** `Container.MadeToMeasure` turns a container into an on-demand
  box machine: `InnerDimensions` is the largest box it cuts, `MadeToMeasure` its smallest size,
  cut step, board prices and outer allowance. The packed container is the fabricated box, with
  `AchievedDimensions`, and the result reports `achieved_dimensions` and
  `made_to_measure.{cost_minor, tare_weight}`. A JSON request that gives such a container
  axles, obstacles or a void-fill reserve, or a fixed placement, is refused with
  `UnsupportedFeatureException`.
- **Flat bags.** `deformableBoundary: FlatBag.Kind` admits a packing only when length plus
  thickness and width plus thickness of the load fit the bag; the bag is billed on its
  `AchievedDimensions`.
- **Stacking groups.** `Item.StackingGroup` and `Item.AcceptsStackingGroups` say which items
  may rest directly on which; the refusal is `stacking_group_incompatible`.
- **The `maximum_volume` objective** (`MaximumVolumeSolutionScorer`): the share of the requested
  volume left behind ranks ahead of the number of pieces, in the beam, block, exact and plan
  searches too.
- **A warning for items that rest on nothing.** With the default `minimum_support_ratio` of 0,
  a result whose placements stand above the floor with nothing under them ends its `Warnings`
  with `unsupported_placements: N placement(s) rest on nothing above the container floor; set
  configuration.minimum_support_ratio above 0 to require support`. No answer changes.

### Changed

- **`fast` and `balanced` try the block solver as one more start** on multi-type loads, capped
  at 100,000 lattice nodes, and keep its answer only when it is strictly better than every
  start of their own. Answers can therefore change, never for the worse.
- **An unpacked item names the limit that left it out.** An item a fresh container would take,
  but none is left, reports `container_inventory_exhausted`; one that overloads an axle
  wherever it stands alone reports `axle_overloaded`. Both are `inferred`. Code that matched
  the old `no_feasible_placement` for these cases must match the new reason.
- **`quality` searches wider after a late-type neighbourhood wins.** The beam refinement of that
  ordering runs at the wider width again, with at most 4 candidates per item and 4 beam states,
  instead of repeating the greedy order. Its beam and container plan also count a `convex_hull`
  item by its own solid, not its box. A `quality` answer can therefore differ from 1.5.0.

## [1.5.0]

Matches Packvium 1.5.0: all 402 packing fixtures of the 1.5.0 conformance corpus, byte for
byte in canonical form, all 55 commerce cases, the execution plan of every golden result, the
six operator-lock scenarios, all 423 operational-artifact cases, all 131 malformed-request
cases and all 102 plan-revision cases of the release. Packing results are unchanged from 1.4.0
except where the block solver claimed support it did not have (see *Fixed*).

### Added

- **Weight rebalancing.** `Packvium.Packing.WeightRebalance.Rebalance` evens out the payload
  across the containers of a finished packing, one item at a time from the heaviest container
  to a lighter one, and keeps a move only if the item has a real place there and the whole
  packing still passes the independent validator. It never adds a container, drops an item or
  moves a fixed placement, and it refuses a packing its own tariff cannot price, as
  `Packer.Pack` does. `RebalanceResult` lists the moves as `WeightMove`s.
- **`OperationalArtifact.ReplayLevel(result)`**: `exact` or `not_guaranteed`, the replay
  promise an artifact of the result would make, without building it.
- **`RouteSequence.PlacementReachability`**: which placements can be reached right now, and
  which placements block each one by support, by every exit sweep or by the route.
- **Six examples:** `Errors`, `FixedPlacements`, `Limits`, `Rebalancing`, `Reproducibility` and
  `Trucking`, each checked against the output of the matching Python example.

### Changed

- **A misspelt `configuration` or `effort_budget` key is refused.** The schema closes both, so
  a key it does not declare (`profile` for `solver_profile`, `top_k` for `alternatives`, or
  `parallel`) throws `InvalidRequestException` with reason `not_allowed` and the key's pointer,
  `/configuration/profile`, instead of leaving the request on defaults. An unknown `objective`
  or access direction is `not_allowed` with its pointer too.
- **A fixed placement or point that names a key it may not have** is refused with
  `... cannot carry [...]`, the wording of every engine.
- **The `Serialization` and `Execution` examples** send `solver_profile` and `alternatives`.
- **Search does less work.** The spatial index keeps the answers an insertion cannot change
  (at most 128, and 1024 per generation), the single-container beam skips a candidate that
  cannot beat its incumbent and reads its resource bound from prefix sums, the maximal-space
  containment scan stops early, and the container-plan beam no longer re-scores a finished
  plan. Results are unchanged.

### Fixed

- **The block solver no longer claims support it does not have.** A block set on a smaller one
  overhangs it; the bottom layer of each block now reports the share of its base that rests on
  something, not 1.0. The block solver is skipped when the request sets
  `minimum_support_ratio`, and for compressible items, leaving them to the per-item search.

## [1.4.0]

Matches Packvium 1.4.0: all 400 packing fixtures of the 1.4.0 conformance corpus, byte for
byte in canonical form, all 55 commerce cases, the execution plan of every golden result, the
six operator-lock scenarios, all 421 operational-artifact cases, all 122 malformed-request
cases and all 102 plan-revision cases of the release. A request without fixed placements packs
exactly as in 1.3.0.

### Added

- **Fixed placements.** A request's `fixed_placements` name items already in a known place, by
  item type, container type and instance, position and orientation. They take the first
  instances of their type, their containers open first and are kept, and the solve packs
  around them with their weight, support and top load counted; they come back with
  `"fixed": true`. `Packer.Pack(items, containers, fixedPlacements)` takes them in code. A fixed
  set that cannot hold on its own is refused with `FixedPlacementException` before any search,
  and the independent validator refuses an answer that drops, moves or invents one.
- **Structured request errors.** A malformed request throws `InvalidRequestException`, an
  `ArgumentException` as before, with `Code` (`invalid_request`), `Reason` from a closed set,
  `Field` as an RFC 6901 pointer and the message every engine writes:
  `invalid_request: /items/0/quantity: must be at least 1`. Every schema `minimum` is a floor
  and no length or weight may be negative. A list or object among a tag set is refused with
  the reference's `unhashable type: 'list'` (or `'dict'`), as every engine refuses it.
- **Plan revisions.** `Packvium.Revisions.PlanRevision` builds `packvium-plan-revision/v1`
  documents: `Root`, `Derive`, `ApplyEvents`, `VerifyChain`, `CanonicalJson` and `Digest`
  (SHA-256 over RFC 8785 bytes), with the events `item_missing`, `container_substituted`,
  `placement_locked` and `placement_verified`. A refusal throws `PlanRevisionException` with
  the code every engine reports.
- **Revision outcomes.** `Packvium.Intelligence.RevisionOutcomes` appends a revision's events
  to an `OutcomeLedger` as `item_missing`, `actual_carton`, `operator_override` and
  `placement_verified` events, each named by the decision, the revision's digest and its
  sequence.
- **A `Revisions` example**, checked against the output of the matching Python example; only
  Python's spelling of null differs.

### Changed

- **A limit below its floor is refused.** `max_containers`, a container's `max_items` and every
  effort-budget limit below 1 throw instead of being read as a limit that stops everything.
- **An integral float is a whole number.** `100.0` is accepted as a measure or an integer field,
  as JavaScript cannot send anything else for `100`; a fractional float is still refused.
- **Search does less work.** The beam sorts the volumes and weights of later batches once per
  layer instead of once per ranked node, a point retires from the candidate list in one pass,
  and a one-cell spatial query skips its memo. Results are unchanged.

## [1.3.0]

Matches Packvium 1.3.0: all 398 packing fixtures of the 1.3.0 conformance corpus, byte for
byte in canonical form, all 55 commerce cases, the execution plan of every golden result, the
six operator-lock scenarios, and all 419 operational-artifact cases of the release. Packing
results are unchanged from 1.2.0.

### Added

- **Operational artifacts.** `Packvium.Artifacts.OperationalArtifact.Build` wraps a result's
  execution plan, unchanged, with what a warehouse or transport system needs to act without an
  engine: box and container geometry in ticks, the result's display values, and provenance
  (the request itself, the catalog versions used, the solver, and whether a replay can be
  exact). `ArtifactExports.Json`, `Csv` and `WorkOrderHtml` export it as canonical JSON, an
  RFC 4180 CSV and a self-contained HTML work order. Every export is the reference's bytes on
  every case of the release's artifact run; anything an artifact cannot carry throws
  `OperationalArtifactException` with the error code every engine reports.
- **RFC 8785 canonical JSON.** `Packvium.Serialization.CanonicalJsonWriter` writes keys in
  UTF-16 order and numbers as JavaScript writes them, and refuses a number beyond 2^53 - 1 or a
  lone surrogate with `CanonicalJsonException`.
- **Safe loading and removal orders.** `RouteSequence.SafeLoadingOrder` and
  `SafeRemovalOrder` compute an order boxes can be loaded or unloaded in without moving another
  box first, and `ReplayLoadingOrder` and `ReplayRemovalOrder` check one you supply.
- **An `Artifacts` example**, checked against the output of the matching Python example with
  no line allowed to differ.

### Changed

- **`ExecutionPlan.CanonicalJson` is RFC 8785.** It was `json.dumps(sort_keys=True)`, which gives
  the same bytes for every plan an engine emits, so no golden plan changed; a key outside the
  Basic Multilingual Plane or a float now has the spelling every engine shares.
- **The JSON reader keeps an escaped lone surrogate**, as Python's `json` does, so the canonical
  writer refuses it by name instead of the reader failing first.
- **Lookups do less work.** A pinned catalog or tariff version resolves in O(1), an effective
  date in one pass over the history, a two-axis Pareto report in O(n log n), and the beam keeps
  its incumbent's sort key instead of recomputing it. Results are unchanged.

## [1.2.0]

Matches Packvium 1.2.0: all 398 packing fixtures of the 1.2.0 conformance corpus, byte for
byte in canonical form, all 55 commerce cases, the execution plan of every golden result, and
the six operator-lock scenarios of the release. Packing results are unchanged from 1.1.0.

### Added

- **Execution plans.** `Packvium.Execution.ExecutionPlan.Build` derives a plan an operator can
  follow from a result document: the solver's facts kept apart from presentation text that
  cites the fields it was built from, placements referenced by container index, item type,
  orientation and position ticks, a numbered loading order only when you supply one, and the
  first score index at which each alternative differs from the winner. It calls no solver and
  no validator. `ExecutionPlan.CanonicalJson` is byte-identical to the reference adapter's on
  every golden result; a malformed result throws `ExecutionPlanException`.
- **Operator locks.** `Packvium.Locks.OperatorLocks.ResolveWithLocks` re-solves a request with
  some placements pinned by `(container index, item type, orientation, position ticks)`, read
  from an execution plan with `LocksFromPlan` or built as `PlacementLock`. A lock is an
  ordinary placement constraint added through `ExtensionRegistry`, so the re-solve runs the
  same solvers and the same independent validator; the approved result is left untouched.
  `LockedResolve.Preserved` and `Missing` report, measured on the new result, which locks held.
  A lock set that contradicts itself (overlapping boxes, the same slot twice, an item type the
  request does not carry) throws `LockSetException` before any solve.
- **`JsonApi.PackFromJson(request, extensions)`.** The caller's placement constraints are
  added after the ones the request's `policy` compiles to, never substituted for them; the
  caller's orderings, solvers and container selector are used as given.
- **Scenario comparison, recommendations and holdout replay** in `Packvium.Intelligence`:
  - `Scenarios.RunScenario` runs an order corpus through your evaluator under a
    `ScenarioVersionPin`, and `Scenarios.CompareScenarios` compares two runs order by order as
    a Pareto report (`Pareto.GenerateReport`, `Pareto.Dominates`), never as one blended score.
  - `Recommendations.Propose` builds a `Recommendation` from paired evidence, or returns `null`
    when the cohort or its confidence is below the floors you pass. Only `Approve`,
    `ApproveCatalog` and `ApprovePolicy` publish, through your callback or the commerce
    `CatalogRegistry` and `PolicyRegistry`.
  - `OutcomeLedger` is an append-only record of what happened to each decision, with a closed
    field list per event type, idempotent redelivery, corrections that supersede rather than
    overwrite, and `ViewAsOf` for what was known at a past instant.
  - `Holdout.EvaluateOnHistory` scores a recommendation on the decisions a time split holds
    out, refuses one that cites its own holdout, and counts an arm your validator rejects as a
    failure whatever it cost.
- **An `Execution` example** covering execution plans and operator locks, and an
  **`Intelligence` example** covering scenario comparison, recommendations and holdout replay,
  each checked against the output of the matching Python example.

### Changed

- **The examples set a 60-second time limit** as a safety fuse, so a busy machine cannot cut a
  solve short and change what an example prints.
- **Candidate search allocates less.** A bounded search keeps only the candidates it will
  return, a stack's load order is derived from the one before it instead of sorted again, and
  support edges are read from the contact graph instead of copied. Over the 398 corpus
  fixtures in one process, allocation fell from about 1110 MB to about 935 MB. Results,
  counters and alternatives are unchanged.

## [1.1.0]

Matches Packvium 1.1.0: all 398 packing fixtures of the 1.1.0 conformance corpus, byte for
byte in canonical form, and all 55 commerce cases.

### Added

- **Container doors.** `Container(accessDirections: ...)` and the request field
  `container.access_directions` name the walls a container is unloaded through, from
  `+x -x +y -y +z -z`. With doors stated, an item due at an earlier stop must keep a clear
  path to one of them. Without them, results are unchanged from 1.0.0.

### Changed

- **`container.pallet_overhang_limit` is refused.** The field is reserved in the 1.1.0 schema
  and not implemented by any engine, so a request that sets it throws
  `UnsupportedFeatureException` (`unsupported_feature`) instead of being packed as if it were
  absent.
- **Candidate search does less work.** Rules that cannot fire for an item are dropped once per
  search instead of being asked at every position, and point and surface lookups use the
  spatial index instead of scanning every placed box. Results are unchanged.

## [1.0.0]

The first release of Packvium for .NET: a full C# implementation of the Packvium engine, for
.NET 8 and .NET 10, with no runtime dependencies.

### Added

- **Packing.** `Packer` runs the same solver portfolio as the other engines: grid, layer,
  extreme-point, maximal-space, homogeneous-block and exact-small. It returns placements in
  exact integer ticks, a five-key objective vector and a reason for every item left behind.
  An independent validator checks every answer.
- **The JSON contract.** `JsonApi.PackFromJson` accepts a request in the shared format and
  returns the same result document as the Python and PHP engines, byte for byte in its
  canonical form, on all 396 packing fixtures of the 1.0.0 conformance corpus.
- **Commerce.** `CommerceApi.Quote`, `EvaluatePolicy` and `CatalogVersionInfo` price a
  shipment, decide an eligibility question and resolve a catalog version. They pass all 55
  commerce conformance cases.
- **Nine examples**, each checked against the output of the matching Python example.
