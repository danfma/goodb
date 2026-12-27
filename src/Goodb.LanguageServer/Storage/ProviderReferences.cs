using System.Text.RegularExpressions;
using Goodb.SourceGeneration;

namespace Goodb.LanguageServer.Storage;

/// <summary>
/// The providers of Goodb that a project references, as far as its own file and the Directory.Build files above it tell
/// (059). MSBuild is not run, so the project is taken to run on SQLite alone only where the reference to its provider is
/// written in the plainest way, and nothing beside it could take it away or bring the provider of PostgreSQL.
/// </summary>
internal static partial class ProviderReferences
{
    private const string GoodbPrefix = "Goodb.";

    private const string ItemGroup = "<ItemGroup";

    /// <summary>Those of Goodb that do not depend on the provider of PostgreSQL.</summary>
    public static readonly IReadOnlySet<string> BringNoOtherProvider = new HashSet<string>(
        [
            ReferencedProviders.Sqlite,
            "Goodb.Abstractions",
            "Goodb.Core",
            "Goodb.Migrations",
            "Goodb.SourceGeneration",
        ],
        StringComparer.OrdinalIgnoreCase
    );

    /// <summary>Whether they are known to name the provider of SQLite and not that of PostgreSQL.</summary>
    /// <param name="texts">The texts of the files of the project.</param>
    public static bool NameSqliteAlone(IReadOnlyList<string> texts)
    {
        var read = texts.Select(XmlComments.RemovedFrom).ToList();

        return !read.Any(TakesFromElsewhere)
            && !read.SelectMany(ReferencesIn).Any(LeavesProviderOpen)
            && ReferencedProviders.AreSqliteAlone(read.SelectMany(CertainIn));
    }

    // An import, an SDK that is not one of .NET, what every reference is given, or the path of an assembly of Goodb says
    // what is not read here.
    private static bool TakesFromElsewhere(string text) =>
        Elsewhere().IsMatch(text)
        || ProjectSdks()
            .Matches(text)
            .SelectMany(x => x.Groups["sdks"].Value.Split(';'))
            .Any(x =>
                !x.Trim().StartsWith("Microsoft.NET.Sdk", StringComparison.OrdinalIgnoreCase)
            );

    private static IEnumerable<Reference> ReferencesIn(string text) =>
        from tag in ReferenceTag().Matches(text)
        from name in NamesIn().Matches(tag.Groups["attributes"].Value)
        from item in name.Groups["items"].Value.Split(';')
        select new Reference(
            NameOf(item.Trim()),
            IsProject: IsWord(tag.Groups["kind"], "ProjectReference"),
            IsAdded: IsWord(name.Groups["change"], "Include")
        );

    private static bool LeavesProviderOpen(Reference reference)
    {
        // A name that MSBuild computes, or a pattern, may be any.
        if (reference.Name.AsSpan().ContainsAny('(', '*', '?'))
        {
            return true;
        }

        var isOfGoodb = reference.Name.StartsWith(GoodbPrefix, StringComparison.OrdinalIgnoreCase);

        return reference.IsAdded
            ? (reference.IsProject || isOfGoodb) && !BringNoOtherProvider.Contains(reference.Name)
            : isOfGoodb;
    }

    // With a condition, inside a target or with its assets chosen, it may not be referenced at all.
    private static IEnumerable<string> CertainIn(string text)
    {
        var always = Target().Replace(BuildProperties.Unconditional(text), string.Empty);

        return PlainReference()
            .Matches(always)
            .Where(x => IsInPlainGroup(always.AsSpan(0, x.Index)))
            .Select(x => NameOf(x.Groups["include"].Value));
    }

    private static bool IsInPlainGroup(ReadOnlySpan<char> before)
    {
        var start = before.LastIndexOf(ItemGroup, StringComparison.OrdinalIgnoreCase);

        return start >= 0 && before[(start + ItemGroup.Length)..].StartsWith('>');
    }

    private static bool IsWord(Group group, string word) =>
        group.Value.Equals(word, StringComparison.OrdinalIgnoreCase);

    // A project is referenced by its path, with either separator; a package by its name.
    private static string NameOf(string include)
    {
        var file = include[(include.LastIndexOfAny(['/', '\\']) + 1)..];

        return file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            ? file[..^".csproj".Length]
            : file;
    }

    // A value in quotes may hold a '>'.
    [GeneratedRegex(
        """<(?<kind>PackageReference|ProjectReference|Reference)\s(?<attributes>(?:[^>"']|"[^"]*"|'[^']*')*)>""",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex ReferenceTag();

    [GeneratedRegex(
        """\b(?<change>Include|Remove|Update)\s*=\s*(?:"(?<items>[^"]*)"|'(?<items>[^']*)')""",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex NamesIn();

    [GeneratedRegex(
        """<(?:PackageReference|ProjectReference)\s+Include\s*=\s*"(?<include>[^"]*)"(?:\s+Version\s*=\s*"[^"]*")?\s*/>""",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex PlainReference();

    [GeneratedRegex(
        """<Target\s.*?</Target\s*>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline
    )]
    private static partial Regex Target();

    [GeneratedRegex(
        """<(?:Import|Sdk|ItemDefinitionGroup)[\s>]|\bHintPath\b[^<]*Goodb\.""",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex Elsewhere();

    [GeneratedRegex(
        """<Project\s[^>]*?\bSdk\s*=\s*["'](?<sdks>[^"']*)["']""",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex ProjectSdks();

    private readonly record struct Reference(string Name, bool IsProject, bool IsAdded);
}
