using System;
using System.Linq;
using Packvium.Units;

namespace Packvium.Domain;

/// <summary>
/// Request rules both admission paths share: the JSON rules and the object path refuse alike, with
/// the same reason, field and detail. Each check is O(1) but for the length of the ids it quotes.
/// </summary>
internal static class RequestFieldRules
{
    /// <summary>The largest coordinate that has a canonical spelling.</summary>
    private const long MaxExactMagnitude = (1L << 53) - 1;

    /// <summary>
    /// An ISO 4217 shape, three capital ASCII letters, with no code list: the engines never convert,
    /// so a code they do not know is still one they can echo.
    /// </summary>
    public static void CurrencyText(string text, string field)
    {
        if (text.Length != 3 || text.Any(letter => letter is < 'A' or > 'Z'))
        {
            throw new InvalidRequestException("invalid_value", field, "must be three capital letters (ISO 4217)");
        }
    }

    /// <summary>
    /// A rate table prices in the request's currency or says nothing: a table in another one would be
    /// ranked as though its minor units were the request's.
    /// </summary>
    public static void RateTableCurrency(string code, string field, string? currency)
    {
        CurrencyText(code, field);
        if (currency is null)
        {
            throw new InvalidRequestException("missing_field", "/currency", "is required when a rate_table declares a currency");
        }
        if (code != currency)
        {
            throw new InvalidRequestException("not_allowed", field,
                $"must equal the request currency {CanonicalText.Spelling(currency)}");
        }
    }

    /// <summary>
    /// The dearest bracket's landed cost, minimum charge and fuel surcharge included, held to
    /// 2^53 - 1 minor units: the same arithmetic as <see cref="RateTable.ChargeMinorOrNull"/>, so
    /// no bracket the table can bill passes it. Computed exactly, so a surcharge product past 64
    /// bits is refused rather than wrapped. A table with no prices is left to the other rules.
    /// O(prices).
    /// </summary>
    public static void TopBracketLanded(System.Collections.Generic.IReadOnlyCollection<long> prices, long minimumCharge,
        long surchargePermille, string where)
    {
        if (TopBracketLandedMinor(prices, minimumCharge, surchargePermille) > MaxExactMagnitude)
        {
            throw new InvalidRequestException("above_maximum", where,
                $"must price its top bracket at most {MaxExactMagnitude} minor units with the fuel surcharge");
        }
    }

    /// <summary>
    /// The most one container on this table can be billed, fuel surcharge included, exactly; zero
    /// for a table with no prices. O(prices).
    /// </summary>
    public static System.Numerics.BigInteger TopBracketLandedMinor(System.Collections.Generic.IReadOnlyCollection<long> prices,
        long minimumCharge, long surchargePermille)
    {
        if (prices.Count == 0)
        {
            return System.Numerics.BigInteger.Zero;
        }
        var basePrice = (System.Numerics.BigInteger)Math.Max(prices.Max(), minimumCharge);
        return basePrice + (basePrice * surchargePermille + 999) / 1000;
    }

    /// <summary>The widened frame a pallet is packed in, held to the same ceiling as any box.</summary>
    public static void PalletFrame(Triple inner, long overhangX, long overhangY, string field) =>
        AdmissionCeiling.BoxTicks(new Triple(inner[0] + 2 * overhangX, inner[1] + 2 * overhangY, inner[2]), field);

    /// <summary>
    /// Throws <paramref name="error"/>(reason, field, detail) when <paramref name="value"/> cannot
    /// orient an item of this shape. <paramref name="where"/> names the value inside the detail, the
    /// way a fixed placement or a revision event words its own refusals.
    /// </summary>
    public static void RefuseOrientation(string? value, bool hull, string field,
        Func<string, string, string, Exception> error, string where = "")
    {
        var reason = Rotations.RefusalReason(value, hull);
        if (reason == "invalid_value")
        {
            throw error(reason, field, where.Length > 0 ? $"{where}: {Rotations.SignedCodeNeedsAHull}" : Rotations.SignedCodeNeedsAHull);
        }
        if (reason is not null)
        {
            var rule = Rotations.VocabularyRuleFor(hull);
            throw error(reason, field, where.Length > 0 ? $"{where} {rule}" : rule);
        }
    }

    /// <summary>
    /// A fixed orientation from its item's vocabulary: an unknown code is <c>malformed</c> with the
    /// vocabulary listed, and a signed code fixing a non-hull is <c>invalid_value</c>.
    /// </summary>
    public static void FixedOrientation(string? value, bool hull, string where, string field) =>
        RefuseOrientation(value, hull, field,
            (reason, at, detail) => new FixedPlacementException(detail, reason == "not_allowed" ? "malformed" : reason, at),
            $"{where}.orientation");

    /// <summary>
    /// A stated <c>placement_id</c> names the placement it sits on: the canonical JSON of
    /// <c>[&lt;container_type&gt;#&lt;container_instance&gt;, x, y, z, &lt;item_type&gt;, &lt;orientation&gt;]</c>
    /// with the position in ticks, else <c>invalid_value</c>. A coordinate past 2^53 - 1 has no
    /// canonical spelling and lies in no container, so the admission refuses it instead.
    /// </summary>
    public static void PlacementIdNames(string identifier, string containerId, Point position, string itemType,
        string orientation, string where, string field)
    {
        if (Math.Max(position.X, Math.Max(position.Y, position.Z)) > MaxExactMagnitude)
        {
            return;
        }
        var expected = PlacementId.Of(containerId, position.X, position.Y, position.Z, itemType, orientation);
        if (identifier != expected)
        {
            throw new FixedPlacementException($"{where}.placement_id must be {CanonicalText.Spelling(expected)}",
                "invalid_value", field + "/placement_id");
        }
    }
}
