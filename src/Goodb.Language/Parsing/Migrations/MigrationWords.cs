using System.Collections.Generic;
using System.Linq;

namespace Goodb.SourceGeneration.Parsing.Migrations;

/// <summary>
/// The one table of the words that begin a statement or a change of a <c>.goml</c> file (031, 090). Those of a schema are in
/// <see cref="DeclarationWords"/>.
/// </summary>
internal static class MigrationWords
{
    private static readonly Dictionary<string, MigrationWord> Words = new MigrationWord[]
    {
        new("module") { IsStatement = true },
        new("create") { IsStatement = true, TakesAnnotations = true },
        new("external") { IsStatement = true, TakesAnnotations = true },
        new("adopt")
        {
            IsStatement = true,
            IsChange = true,
            TakesAnnotations = true,
        },
        new("alter")
        {
            IsStatement = true,
            IsChange = true,
            TakesAnnotations = true,
        },
        new("rename") { IsStatement = true, IsChange = true },
        new("keep") { IsStatement = true, IsChange = true },
        new("restore") { IsStatement = true, IsChange = true },
        new("drop") { IsStatement = true, IsChange = true },
        new("insert") { IsStatement = true },
        new("update") { IsStatement = true },
        new("delete") { IsStatement = true },
        new("without") { IsStatement = true },
        new("declare") { IsStatement = true, OpensBlock = true },
        new(SqlBlockHeader.Keyword) { IsStatement = true, OpensBlock = true },
        new("todo") { IsStatement = true, StandsAlone = true },
        // The second block of 'declare', which begins no statement of its own.
        new("run") { OpensBlock = true },
        new("add") { IsChange = true },
        new("remove") { IsChange = true },
    }.ToDictionary(x => x.Text, System.StringComparer.Ordinal);

    /// <summary>The word that <paramref name="token"/> is, or <see langword="null"/>.</summary>
    public static MigrationWord? Of(Token token) =>
        token.Kind == TokenKind.Identifier && Words.TryGetValue(token.Text, out var word)
            ? word
            : null;
}
