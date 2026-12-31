using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning.Blocking;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>What takes the views of the migrations to those of the schema (099).</summary>
/// <param name="before">Those that the migrations give.</param>
/// <param name="after">Those that the schema declares, each after the ones that it reads.</param>
/// <param name="entities">The entities that the schema declares, one of which may have the name of a view that left.</param>
/// <param name="replaced">The entities that the schema has no more, kept ones too, whose name one of its views has.</param>
internal sealed class ViewLines(
    IReadOnlyList<ViewShape> before,
    IReadOnlyList<ViewShape> after,
    IReadOnlyList<EntityShape> entities,
    IReadOnlyList<EntityShape> replaced
)
{
    // A raw text over several lines holds the indentation of its lines.
    private const string RawText = "\"\"\"";

    private const string Create = "create";

    /// <summary>
    /// Those that the schema has no more, those that read before those that are read. An external one that is now an
    /// external entity is declared as that, and not forgotten first.
    /// </summary>
    public IEnumerable<ViewShape> Dropped =>
        before
            .Where(x => !after.Any(y => IsSame(x, y)))
            .Where(x => x.External is null || !IsExternalEntity(x))
            .Reverse();

    /// <summary>Those that are new, or say something else, each with its statement.</summary>
    public IEnumerable<(ViewShape View, IReadOnlyList<string> Lines)> Declared =>
        from view in after
        let known = before.FirstOrDefault(x => IsSame(x, view))
        where known is null || !known.Says(view)
        select (
            view,
            view.External is { } external ? ExternalLines(external)
            : known is null ? NewLines(view)
            : LinesOf(view, VerbOver(known))
        );

    /// <summary>Whether a view has the name of that entity now, so that its statement says what becomes of the entity.</summary>
    public bool TakesTheNameOf(EntityShape entity) => replaced.Contains(entity);

    /// <summary>
    /// What makes way for the views, each before those that it refers to: the entities whose name one has, and those of
    /// <paramref name="leaving"/> that refer to one of them, themselves or through another.
    /// </summary>
    public IReadOnlyList<EntityShape> MakingWay(IReadOnlyList<EntityShape> leaving)
    {
        var reached = replaced.ToList();

        for (var i = 0; i < reached.Count; i++)
        {
            var target = reached[i].QualifiedName;
            reached.AddRange(leaving.Where(x => x.RefersTo(target)).Except(reached).ToList());
        }

        return KeepOrder.ReferrersFirst(reached);
    }

    /// <summary>
    /// Whether an external entity is forgotten before the view of its name is made, which has another name in the database.
    /// </summary>
    public bool IsForgotten(EntityShape entity) =>
        entity.Model.IsExternal
        && after.Any(x => x.External is null && HasNameOf(x, entity) && !NamesTheSame(entity, x));

    public static bool HasNameOf(ViewShape view, EntityShape entity) =>
        view.Module == entity.Module && view.Name == entity.Name;

    // What an external entity names in the database is what the view takes as it is.
    private IReadOnlyList<string> NewLines(ViewShape view) =>
        LinesOf(
            view,
            replaced.Any(x => x.Model.IsExternal && HasNameOf(view, x) && NamesTheSame(x, view))
                ? ExternalEntityStatements.Adopt
                : Create
        );

    private bool IsExternalEntity(ViewShape view) =>
        entities.Any(x => x.Model.IsExternal && HasNameOf(view, x));

    private static string VerbOver(ViewShape known) =>
        known.External is null ? "alter" : ExternalEntityStatements.Adopt;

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

    // On either database, where the one could not be made beside the other.
    private static bool NamesTheSame(EntityShape entity, ViewShape view) =>
        entity.Keys([entity.Table]).Intersect(entity.Keys([view.Table])).Any();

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
