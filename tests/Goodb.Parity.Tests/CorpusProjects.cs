using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;

namespace Goodb.Parity.Tests;

/// <summary>The projects of the corpus: one for each rule of a schema, of a unit or of the settings.</summary>
internal static class CorpusProjects
{
    // Not '.goql', so that what reads every schema of the repository does not take these for schemas of it.
    private const string Suffix = ".corpus";

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "Corpus");

    public static IEnumerable<string> Rules() =>
        Directory
            .GetDirectories(Folder)
            .Select(x => Path.GetFileName(x))
            .Order(StringComparer.Ordinal);

    public static IReadOnlyList<(string Path, string Text)> FilesOf(string rule)
    {
        var folder = Path.Combine(Folder, rule);

        return
        [
            .. Directory
                .GetFiles(folder, "*.goql" + Suffix, SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(x =>
                    (
                        Path.GetRelativePath(folder, x).Replace('\\', '/')[..^Suffix.Length],
                        File.ReadAllText(x)
                    )
                ),
        ];
    }

    /// <summary>The settings under which the project breaks its rule.</summary>
    public static ProjectSettings SettingsOf(string rule) =>
        new("", "", NamingConvention.SnakeCase, default)
        {
            // Only a project of SQLite alone is told that it cannot lock rows (059), use skip locked or hold a policy.
            Database = rule is "ORM494" or "ORM654" or "ORM696"
                ? TargetDatabase.Sqlite
                : TargetDatabase.Every,

            Accessibility =
                rule == "ORM495" ? TypeAccessibility.Unrecognized : TypeAccessibility.Public,

            DatabasesProblem = rule switch
            {
                "ORM564" => DatabasesProblem.Unrecognized,
                "ORM680" => DatabasesProblem.Missing,
                "ORM681" => DatabasesProblem.Renamed,
                _ => DatabasesProblem.None,
            },
        };
}
