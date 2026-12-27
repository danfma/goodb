using System.Text.RegularExpressions;
using Goodb.SourceGeneration;

namespace Goodb.LanguageServer.Storage;

/// <summary>
/// The providers of Goodb that a project references, as far as its own file and the Directory.Build.props above it tell
/// (059). MSBuild is not run, so what another project or package brings along is not known: the project is taken to run
/// on SQLite alone only where nothing that the files name could bring the provider of PostgreSQL.
/// </summary>
internal static partial class ProviderReferences
{
    private const string Project = "ProjectReference";

    private const string GoodbPrefix = "Goodb.";

    private const string Condition = "Condition";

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
        var all = read.SelectMany(ReferencesOf).ToList();
        var isWhole = !read.Any(x => Import().IsMatch(x)) && !all.Any(x => x.CouldBringMore);

        // What has a condition may not be referenced at all.
        var sure = read.Select(BuildProperties.Unconditional)
            .SelectMany(ReferencesOf)
            .Where(x => !x.IsConditional)
            .Select(x => x.Name);

        return isWhole && ReferencedProviders.AreSqliteAlone(sure);
    }

    private static IEnumerable<Reference> ReferencesOf(string text) =>
        ReferenceTag().Matches(text).Cast<Match>().Select(x => ReferenceOf(text, x));

    private static Reference ReferenceOf(string text, Match tag)
    {
        var name = NameOf(tag.Groups["include"].Value);

        var isProject = tag.Groups["kind"]
            .Value.Equals(Project, StringComparison.OrdinalIgnoreCase);

        var isOfGoodb = name.StartsWith(GoodbPrefix, StringComparison.OrdinalIgnoreCase);

        var group = text[..tag.Index].LastIndexOf("<ItemGroup", StringComparison.OrdinalIgnoreCase);
        var groupTag = group < 0 ? string.Empty : text[group..].Split('>')[0];
        var ownTag = text[tag.Index..].Split('>')[0];

        return new Reference(
            name,
            IsConditional: groupTag.Contains(Condition, StringComparison.OrdinalIgnoreCase)
                || ownTag.Contains(Condition, StringComparison.OrdinalIgnoreCase),
            CouldBringMore: (isProject || isOfGoodb) && !BringNoOtherProvider.Contains(name)
        );
    }

    // A project is referenced by its path, with either separator; a package by its name.
    private static string NameOf(string include)
    {
        var file = include[(include.LastIndexOfAny(['/', '\\']) + 1)..];

        return file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            ? file[..^".csproj".Length]
            : file;
    }

    [GeneratedRegex(
        @"<(?<kind>PackageReference|ProjectReference)\s[^>]*?\bInclude\s*=\s*[""'](?<include>[^""']*)[""']",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex ReferenceTag();

    [GeneratedRegex(@"<Import\s", RegexOptions.IgnoreCase)]
    private static partial Regex Import();

    private readonly record struct Reference(string Name, bool IsConditional, bool CouldBringMore);
}
