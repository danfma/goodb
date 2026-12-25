using System.Linq;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Language.Tests.Migrations;

internal static class ParsedMigrations
{
    public const string Path = "migrations/0001_test.goml";

    public static MigrationFile Parse(string text) => MigrationParser.Parse(Path, text);

    /// <summary>Each diagnostic as <c>ORM230(line,column)</c>, one-based.</summary>
    public static string Places(MigrationFile file) =>
        string.Join(
            " ",
            file.Diagnostics.Select(x =>
                $"{x.Descriptor.Id}({x.Location!.LineSpan.Start.Line + 1},{x.Location.LineSpan.Start.Character + 1})"
            )
        );

    public static string Messages(MigrationFile file) =>
        string.Join("\n", file.Diagnostics.Select(x => x.Message));

    public static string Kinds(MigrationFile file) =>
        string.Join(",", file.Statements.Select(x => x.GetType().Name));
}
