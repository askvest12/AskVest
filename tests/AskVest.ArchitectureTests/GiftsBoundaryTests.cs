using System.Reflection;
using Shouldly;
using Xunit;

namespace AskVest.ArchitectureTests;

public sealed class GiftsBoundaryTests
{
    private static readonly Assembly Gifts = typeof(AskVest.Modules.Gifts.GiftsModuleExtensions).Assembly;

    [Fact]
    public void Gifts_References_Only_Allowed_AskVest_Assemblies()
    {
        var askVestReferences = Gifts.GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(name => name.StartsWith("AskVest.", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        askVestReferences.ShouldBeSubsetOf(
            [
                "AskVest.SharedKernel",
                "AskVest.Platform",
                "AskVest.Modules.Identity",
                "AskVest.Modules.Ledger",
                "AskVest.Modules.Catalog",
                "AskVest.Modules.Compliance",
                "AskVest.Modules.Notifications",
            ]);
        Gifts.GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(name => !name.StartsWith("AskVest.", StringComparison.Ordinal))
            .ShouldAllBe(name =>
                name.StartsWith("Microsoft.", StringComparison.Ordinal)
                || name.StartsWith("System", StringComparison.Ordinal)
                || name.StartsWith("Npgsql", StringComparison.Ordinal)
                || name.StartsWith("EFCore.", StringComparison.Ordinal)
                || name.Equals("netstandard", StringComparison.Ordinal)
                || name.Equals("mscorlib", StringComparison.Ordinal));
    }

    [Fact]
    public void Gifts_Public_Surface_Stays_Within_Module_Namespaces()
    {
        var publicTypes = Gifts.GetExportedTypes()
            .Where(t => t.Namespace?.StartsWith("AskVest.Modules.Gifts", StringComparison.Ordinal) == true)
            .Select(t => t.FullName!)
            .ToList();
        publicTypes.ShouldAllBe(name =>
            name.Contains(".Contracts.", StringComparison.Ordinal)
            || name.Contains(".Persistence.", StringComparison.Ordinal)
            || name.Contains(".Domain.", StringComparison.Ordinal)
            || name.Contains(".Configuration.", StringComparison.Ordinal)
            || name.Contains(".Migrations.", StringComparison.Ordinal)
            || name.Contains(".Services.", StringComparison.Ordinal)
            || name.Contains(".Endpoints.", StringComparison.Ordinal)
            || name.EndsWith("GiftsModuleExtensions", StringComparison.Ordinal)
            || name.EndsWith("GiftsEndpointsExtensions", StringComparison.Ordinal));
    }

    [Fact]
    public void No_Code_Outside_Gifts_References_Gifts_Internals()
    {
        var srcDirectory = RepoDirectory("src");
        var violations = new List<string>();
        foreach (var file in SourceFiles(srcDirectory))
        {
            var relative = Path.GetRelativePath(srcDirectory, file);
            if (relative.StartsWith($"Modules{Path.DirectorySeparatorChar}AskVest.Modules.Gifts{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || relative.StartsWith($"AskVest.Migrator{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            var index = 0;
            const string marker = "AskVest.Modules.Gifts.";
            while ((index = text.IndexOf(marker, index, StringComparison.Ordinal)) >= 0)
            {
                var tail = text[(index + marker.Length)..];
                if (!(tail.StartsWith("Contracts", StringComparison.Ordinal)
                    || tail.StartsWith(';')
                    || tail.StartsWith("GiftsModuleExtensions", StringComparison.Ordinal)
                    || tail.StartsWith("GiftsEndpointsExtensions", StringComparison.Ordinal)))
                {
                    violations.Add($"{relative} references Gifts outside Contracts");
                    break;
                }

                index += marker.Length;
            }
        }

        violations.ShouldBeEmpty(string.Join("; ", violations));
    }

    private static string RepoDirectory(string relative)
        => Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", relative));

    private static IEnumerable<string> SourceFiles(string directory)
        => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
}
