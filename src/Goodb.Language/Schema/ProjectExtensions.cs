using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The extensions that the files of a project declare together (043): they are of the database, whatever module declares
/// them.
/// </summary>
internal static class ProjectExtensions
{
    /// <summary>
    /// Each extension once, in the order of the declarations: the files by path, then as written. A name declared with
    /// two schemas has that of the first, and is reported by <see cref="Clashes"/>.
    /// </summary>
    public static IReadOnlyList<DatabaseExtension> Of(IEnumerable<SchemaModel> schemas) =>
        [.. Declarations(schemas).GroupBy(x => x.Name).Select(x => x.First())];

    /// <summary>ORM387 for each extension that is declared with two schemas, naming both places.</summary>
    public static IEnumerable<DiagnosticInfo> Clashes(IEnumerable<SchemaModel> schemas)
    {
        foreach (var declared in Declarations(schemas).GroupBy(x => x.Name))
        {
            var first = declared.First();

            if (declared.FirstOrDefault(x => x.Schema != first.Schema) is not { } other)
            {
                continue;
            }

            yield return new DiagnosticInfo(
                DiagnosticDescriptors.ExtensionSchemaDisagreement,
                other.Location,
                new EquatableArray<string>([
                    declared.Key.Value,
                    $"{PlaceOf(first)} and {PlaceOf(other)}",
                ])
            );
        }
    }

    private static string PlaceOf(DatabaseExtension extension) =>
        $"'{extension.Schema.Value}' at {extension.Location.FilePath}({extension.Location.LineSpan.Start.Line + 1})";

    private static IEnumerable<DatabaseExtension> Declarations(IEnumerable<SchemaModel> schemas) =>
        schemas
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .SelectMany(x => x.Extensions);
}
