using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Packvium.Validation.ResultChecks;

/// <summary>
/// Whether a raised entry's base centroid lies in the convex hull of its contact areas. Written
/// apart from the engine's own support polygon so a shared mistake cannot pass both.
/// </summary>
internal static class SupportHull
{
    /// <summary>
    /// The contact corners, doubled so the centroid of an odd extent is an integer, through
    /// Andrew's monotone chain; the centroid is in when it lies on or left of every hull edge. A
    /// positive-area overlap gives four corners, so the hull is empty or has at least three
    /// vertices. O(s log s) time and O(s) space for s supporters.
    /// </summary>
    public static bool HoldsCentroid(Cuboid envelope, IEnumerable<Cuboid> surfaces)
    {
        var points = surfaces
            .SelectMany(surface => Corners(envelope, surface))
            .Distinct()
            .Order(PointOrder.Instance)
            .ToList();
        var hull = Hull(points);
        var centroid = (envelope.X + envelope.X2, envelope.Y + envelope.Y2);
        return hull.Count > 0
               && Enumerable.Range(0, hull.Count).All(index => Cross(hull[index], hull[(index + 1) % hull.Count], centroid) >= 0);
    }

    private static IEnumerable<(BigInteger X, BigInteger Y)> Corners(Cuboid envelope, Cuboid surface)
    {
        foreach (var x in new[] { BigInteger.Max(envelope.X, surface.X), BigInteger.Min(envelope.X2, surface.X2) })
        {
            foreach (var y in new[] { BigInteger.Max(envelope.Y, surface.Y), BigInteger.Min(envelope.Y2, surface.Y2) })
            {
                yield return (2 * x, 2 * y);
            }
        }
    }

    private static List<(BigInteger X, BigInteger Y)> Hull(List<(BigInteger X, BigInteger Y)> sorted)
    {
        var lower = Chain(sorted);
        var upper = Chain(Enumerable.Reverse(sorted));
        return [.. lower.Take(lower.Count - 1), .. upper.Take(upper.Count - 1)];
    }

    private static List<(BigInteger X, BigInteger Y)> Chain(IEnumerable<(BigInteger X, BigInteger Y)> points)
    {
        var chain = new List<(BigInteger X, BigInteger Y)>();
        foreach (var point in points)
        {
            while (chain.Count >= 2 && Cross(chain[^2], chain[^1], point) <= 0)
            {
                chain.RemoveAt(chain.Count - 1);
            }
            chain.Add(point);
        }
        return chain;
    }

    private static BigInteger Cross((BigInteger X, BigInteger Y) origin, (BigInteger X, BigInteger Y) a, (BigInteger X, BigInteger Y) b) =>
        (a.X - origin.X) * (b.Y - origin.Y) - (a.Y - origin.Y) * (b.X - origin.X);

    private sealed class PointOrder : IComparer<(BigInteger X, BigInteger Y)>
    {
        public static PointOrder Instance { get; } = new();

        public int Compare((BigInteger X, BigInteger Y) left, (BigInteger X, BigInteger Y) right)
        {
            var byX = left.X.CompareTo(right.X);
            return byX != 0 ? byX : left.Y.CompareTo(right.Y);
        }
    }
}
