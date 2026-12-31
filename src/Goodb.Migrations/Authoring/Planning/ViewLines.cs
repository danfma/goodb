using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>What takes the views of the migrations to those of the schema (099).</summary>
/// <param name="before">Those that the migrations give.</param>
/// <param name="after">Those that the schema declares, each after the ones that it reads.</param>
/// <param name="entities">The entities that the schema declares, one of which may have the name of a view that left.</param>
internal sealed class ViewLines(
    IReadOnlyList<ViewShape> before,
    IReadOnlyList<ViewShape> after,
    IReadOnlyList<EntityShape> entities
)
{
    // A raw text over several lines holds the indentation of its lines.
    private const string RawText = "\"\"\"";

    /// <summary>
    /// Those that the schema has no more, those that read before those that are read. An external one that is now an
    /// external entity is declared as that, and not forgotten first.
    /// </summary>
    public IEnumerable<ViewShape> Dropped =>
        before
            .Where(x => !after.Any(y => IsSame(x, y)))
            .Where(x => x.External is null || !IsExternalEntity(x))
            .Reverse();

    /// <summary>Whether the external entity that the schema has no more is an external view now.</summary>
    public bool TakesThePlaceOf(EntityShape entity) =>
        entity.Model.IsExternal
        && after.Any(x =>
            x.External is not null && x.Module == entity.Module && x.Name == entity.Name
        );

    /// <summary>Those that are new, or say something else, each with its statement.</summary>
    public IEnumerable<(ViewShape View, IReadOnlyList<string> Lines)> Declared =>
        from view in after
        let known = Known(view)
        where known is null || !known.Says(view)
        select (
            view,
            view.External is { } external ? ExternalLines(external) : LinesOf(view, VerbOver(known))
        );

    /// <summary>Whether the migrations made the view, which one that they declare external they did not.</summary>
    public bool IsMade(ViewShape view) => Known(view) is { External: null };

    /// <summary>
    /// The statement that declares a view of the schema that is not one of the migrations: it is new, was dropped, or is
    /// external in them, and so in the database already.
    /// </summary>
    public IReadOnlyList<string> DeclarationAnewOf(ViewShape view) =>
        LinesOf(
            view,
            Known(view) is { External: not null } ? ExternalEntityStatements.Adopt : "create"
        );

    private ViewShape? Known(ViewShape view) => before.FirstOrDefault(x => IsSame(x, view));

    private bool IsExternalEntity(ViewShape view) =>
        entities.Any(x => x.Model.IsExternal && x.Module == view.Module && x.Name == view.Name);

    private static string VerbOver(ViewShape? known) =>
        known switch
        {
            null => "create",
            { External: not null } => ExternalEntityStatements.Adopt,
            _ => "alter",
        };

    private static IReadOnlyList<string> ExternalLines(EntityShape view)
    {
        var table = DeclarationText.Table(view.Model);
        var head = table is null ? "external" : $"external {table}";

        return
        [
            $"{head} view {view.Name} {{",
            .. view.Members.Select(x => "  " + Written(DeclarationText.Member(view.Model, x.Name))),
            "}",
        ];
    }

    private static string Written(MemberText member) =>
        string.Join(" ", member.Annotations.Prepend(member.Signature));

    private static bool IsSame(ViewShape one, ViewShape other) =>
        one.Module == other.Module && one.Name == other.Name;

    private static IReadOnlyList<string> LinesOf(ViewShape view, string verb)
    {
        string?[] words =
        [
            verb,
            view.IsMaterialized ? "@materialized" : null,
            DeclarationText.Table(view.Model),
        ];

        return
        [
            $"{string.Join(" ", words.OfType<string>())} view {view.Name} {{",
            .. Body(view.Text),
            "}",
        ];
    }

    // A text between two '"' may go over several lines too.
    private static bool HoldsLinesInAText(string text) =>
        text.Contains(RawText, StringComparison.Ordinal)
        || Lexer.Tokenize(text, out _).Any(x => x.Text.Contains('\n'));

    // As it stands in the schema, one step in from the statement, whatever its file indents it by.
    private static IEnumerable<string> Body(string text)
    {
        var lines = text.Split('\n').Select(x => x.TrimEnd('\r')).ToList();

        if (HoldsLinesInAText(text))
        {
            return lines.Select((x, i) => i == 0 ? "  " + x : x);
        }

        var indent = lines
            .Skip(1)
            .Where(x => x.Trim().Length > 0)
            .Select(x => x.Length - x.TrimStart().Length)
            .DefaultIfEmpty(0)
            .Min();

        return lines.Select(
            (x, i) => x.Trim().Length == 0 ? string.Empty : "  " + (i == 0 ? x : x[indent..])
        );
    }
}
