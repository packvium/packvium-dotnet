using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Packvium.Tests.Architecture;

/// <summary>
/// Using directives between namespaces only point down the layers of docs/ARCHITECTURE.md.
/// The Java and Go ports hold the same line; the PHP port's LayerDirectionTest is the model.
/// Every <c>.cs</c> file under <c>src/Packvium</c> is read for its namespace and its
/// <c>using Packvium...</c> directives, and each edge is checked against <see cref="LayerTable"/>.
/// </summary>
public sealed class LayerDirectionTests
{
    private const string RootNamespace = "Packvium";

    private const int RankUnits = 0;
    private const int RankDomain = 1;
    private const int RankCore = 2;
    private const int RankPacker = 3;
    private const int RankSerialization = 4;
    private const int RankApplication = 5;
    private const int RankCommerce = 6;

    /// <summary>
    /// The one table that places namespaces in layers. A namespace belongs to the longest listed
    /// namespace that covers it; a higher rank may import a lower or equal one. Commerce is a second
    /// root: it may import only Units, and only Application may import it.
    /// </summary>
    private static readonly Layer[] LayerTable =
    {
        new("Units", RankUnits, "Packvium.Units"),
        new("Domain", RankDomain, "Packvium.Domain"),
        new("Core", RankCore, "Packvium.Constraints", "Packvium.Algorithms", "Packvium.Objectives", "Packvium.Validation"),
        new("Packer", RankPacker, "Packvium.Packing"),
        new("Serialization", RankSerialization, "Packvium.Serialization", "Packvium.Execution", "Packvium.Validation.ResultChecks"),
        new("Application", RankApplication, RootNamespace, "Packvium.Artifacts", "Packvium.Revisions", "Packvium.Locks", "Packvium.Intelligence"),
        new("Commerce", RankCommerce, "Packvium.Commerce"),
    };

    /// <summary>
    /// Upward edges that exist today, as "file => imported namespace". Each is listed because the
    /// code needs it, and the test fails when a listed edge disappears so the list can only shrink.
    /// </summary>
    private static readonly string[] KnownExceptions =
    {
        // ResultValidation is the Core-ranked facade: it takes Serialization's JsonValue and
        // delegates to the result checks, which sit at the Serialization rank.
        "Validation/ResultValidation.cs => Packvium.Serialization",
        "Validation/ResultValidation.cs => Packvium.Validation.ResultChecks",

        // Commerce is meant to import nothing from layers 1-9, but it reuses Serialization's
        // Python-compatible JSON and text helpers and its unsupported-predicate refusal.
        "Commerce/CommerceApi.cs => Packvium.Serialization",
        "Commerce/CommerceDocument.cs => Packvium.Serialization",
        "Commerce/CommerceJson.cs => Packvium.Serialization",
        "Commerce/Errors.cs => Packvium.Serialization",
        "Commerce/Policy.cs => Packvium.Serialization",
    };

    [Fact]
    public void SourceImportsPointDownTheLayersExceptTheKnownOnes()
    {
        var files = ReadSourceFiles();
        var violations = Violations(files);

        Assert.Equal(Array.Empty<string>(), violations.Except(KnownExceptions).ToArray());
        Assert.Equal(Array.Empty<string>(), KnownExceptions.Except(violations).ToArray());
    }

    [Fact]
    public void EveryNamespaceIsPlacedInTheLayerTable()
    {
        Assert.Equal(Array.Empty<string>(), Unplaced(ReadSourceFiles()));
    }

    [Fact]
    public void FlagsUpwardImportsInAFixture()
    {
        var files = new[]
        {
            Parse("Domain/Item.cs", "namespace Packvium.Domain;\nusing Packvium.Algorithms;\nusing Packvium.Units;\n"),
            Parse("Algorithms/Solver.cs", "namespace Packvium.Algorithms;\nusing Packvium.Domain;\n"),
        };

        var expected = new[] { "Domain/Item.cs => Packvium.Algorithms" };

        Assert.Equal(expected, Violations(files));
    }

    [Fact]
    public void FlagsCommerceEdgesInBothDirectionsInAFixture()
    {
        var files = new[]
        {
            Parse("Commerce/Rate.cs", "namespace Packvium.Commerce;\nusing Packvium.Domain;\nusing Packvium.Units;\n"),
            Parse("Domain/Item.cs", "namespace Packvium.Domain;\nusing Packvium.Commerce;\n"),
        };

        var expected = new[] { "Commerce/Rate.cs => Packvium.Domain", "Domain/Item.cs => Packvium.Commerce" };

        Assert.Equal(expected, Violations(files));
    }

    [Fact]
    public void FlagsAnUnplacedNamespaceInAFixture()
    {
        var files = new[] { Parse("NewArea/File.cs", "namespace Packvium.NewArea;\nusing Packvium.Units;\n") };

        var expected = new[] { "NewArea/File.cs: namespace Packvium.NewArea is in no layer of LayerTable" };

        Assert.Equal(expected, Unplaced(files));
    }

    [Fact]
    public void AcceptsDownwardSameLayerAndApplicationImportsInAFixture()
    {
        var files = new[]
        {
            Parse("Algorithms/Solver.cs", "namespace Packvium.Algorithms;\nusing Packvium.Domain;\nusing Packvium.Validation;\n"),
            Parse("Validation/Check.cs", "namespace Packvium.Validation;\nusing Packvium.Algorithms;\n"),
            Parse("Serialization/Encode.cs", "namespace Packvium.Serialization;\nusing Packvium.Packing;\n"),
            Parse("Intelligence/Recommend.cs", "namespace Packvium.Intelligence;\nusing Packvium.Commerce;\n"),
        };

        Assert.Equal(Array.Empty<string>(), Violations(files));
        Assert.Equal(Array.Empty<string>(), Unplaced(files));
    }

    /// <summary>Returns "file => namespace" for each using directive that points against the direction.</summary>
    private static string[] Violations(IEnumerable<SourceFile> files)
    {
        var found = new List<string>();
        foreach (var file in files)
        {
            var from = LayerOf(file.Namespace);
            if (from is null)
            {
                continue;
            }

            foreach (var imported in file.Imports)
            {
                var to = LayerOf(imported);
                if (to is not null && !AllowedEdge(from, to))
                {
                    found.Add($"{file.RelativePath} => {imported}");
                }
            }
        }

        found.Sort(StringComparer.Ordinal);
        return found.ToArray();
    }

    /// <summary>Returns one message per file whose namespace, or whose imported namespace, is in no layer.</summary>
    private static string[] Unplaced(IEnumerable<SourceFile> files)
    {
        var problems = new List<string>();
        foreach (var file in files)
        {
            if (LayerOf(file.Namespace) is null)
            {
                problems.Add($"{file.RelativePath}: namespace {file.Namespace} is in no layer of LayerTable");
            }

            foreach (var imported in file.Imports.Where(imported => LayerOf(imported) is null))
            {
                problems.Add($"{file.RelativePath} => {imported}: imported namespace is in no layer of LayerTable");
            }
        }

        problems.Sort(StringComparer.Ordinal);
        return problems.ToArray();
    }

    private static bool AllowedEdge(Layer from, Layer to)
    {
        if (from.Rank == RankCommerce)
        {
            return to.Rank is RankCommerce or RankUnits;
        }

        if (to.Rank == RankCommerce)
        {
            return from.Rank >= RankApplication;
        }

        return to.Rank <= from.Rank;
    }

    private static Layer? LayerOf(string namespaceName)
    {
        Layer? found = null;
        var longest = -1;
        foreach (var layer in LayerTable)
        {
            foreach (var listed in layer.Namespaces)
            {
                if (Covers(listed, namespaceName) && listed.Length > longest)
                {
                    found = layer;
                    longest = listed.Length;
                }
            }
        }

        return found;
    }

    /// <summary>The root namespace covers only itself; every other listed namespace also covers its children.</summary>
    private static bool Covers(string listed, string namespaceName)
    {
        if (listed == RootNamespace)
        {
            return namespaceName == RootNamespace;
        }

        return namespaceName == listed || namespaceName.StartsWith(listed + ".", StringComparison.Ordinal);
    }

    private static readonly Regex NamespacePattern = new(@"^\s*namespace\s+([\w.]+)", RegexOptions.Multiline);

    private static readonly Regex PackviumUsingPattern = new(
        @"^\s*(?:global\s+)?using\s+(?:static\s+)?(?:[\w.]+\s*=\s*)?(Packvium(?:\.\w+)*)\s*;",
        RegexOptions.Multiline);

    private static SourceFile Parse(string relativePath, string text)
    {
        var namespaceMatch = NamespacePattern.Match(text);
        var namespaceName = namespaceMatch.Success ? namespaceMatch.Groups[1].Value : RootNamespace;
        var imports = PackviumUsingPattern.Matches(text)
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        return new SourceFile(relativePath, namespaceName, imports);
    }

    private static SourceFile[] ReadSourceFiles()
    {
        var sourceRoot = Path.Combine(FindRepositoryRoot(), "src", "Packvium");
        return Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(sourceRoot, path).Replace('\\', '/'))
            .Where(relative => !relative.Split('/').Any(segment => segment is "obj" or "bin"))
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .Select(relative => Parse(relative, File.ReadAllText(Path.Combine(sourceRoot, relative))))
            .ToArray();
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "src", "Packvium", "Packvium.csproj")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("src/Packvium/Packvium.csproj not found above the test binaries");
    }

    private sealed record Layer(string Name, int Rank, params string[] Namespaces);

    private sealed record SourceFile(string RelativePath, string Namespace, IReadOnlyList<string> Imports);
}
