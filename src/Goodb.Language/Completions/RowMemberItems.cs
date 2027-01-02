using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>The members of a row that a body, a key or a list of them may name.</summary>
internal static class RowMemberItems
{
    public static IEnumerable<Completion> RowMembers(
        ExpectedRowMember expected,
        CompletionSubject subject
    )
    {
        var types = new ScopeTypes(expected.Scope, subject.Catalog, subject.Module);

        if (types.RowOf(expected.Alias) is not { } entity)
        {
            return [];
        }

        // The query of a view reads none (106).
        var computed = expected.IsOfView ? [] : MemberItems.Computed(entity, subject);

        var members = expected.Use switch
        {
            RowMemberUse.Selection => MemberItems
                .Properties(entity, subject)
                .Concat(MemberItems.ToOneReferences(entity, subject))
                .Concat(computed),
            RowMemberUse.Projection => MemberItems
                .Properties(entity, subject)
                .Concat(MemberItems.SelectedReferences(entity, subject))
                .Concat(computed),
            RowMemberUse.NestedProjection => MemberItems
                .Properties(entity, subject)
                .Concat(MemberItems.ToOneReferences(entity, subject))
                .Concat(computed),
            RowMemberUse.ColumnProjection => MemberItems
                .SingleValueProperties(entity, subject)
                .Concat(MemberItems.ToOneReferences(entity, subject))
                .Concat(computed),
            RowMemberUse.ValueProjection => MemberItems
                .Properties(entity, subject)
                .Concat(computed),
            RowMemberUse.DistinctValueProjection => MemberItems
                .SingleValueProperties(entity, subject)
                .Concat(computed),
            RowMemberUse.LoneSelection => MemberItems
                .Properties(entity, subject)
                .Where(x => !entity.Model.Properties.First(p => p.Name == x.Label).IsNullable)
                .Concat(
                    MemberItems
                        .ToOneReferences(entity, subject)
                        .Where(x =>
                            entity.Model.References.First(r => r.Name == x.Label).IsRequired
                        )
                ),
            RowMemberUse.ConflictKey => MemberItems
                .Properties(entity, subject)
                .Concat(MemberItems.References(entity, subject))
                .Concat(PartItems.OfKeys(entity.Model))
                .Where(x => MayConflict(entity.Model, x.Label, expected, subject.Catalog.Database)),
            RowMemberUse.Overwrite => MemberItems
                .Properties(entity, subject)
                .Where(x => entity.Model.Properties.First(p => p.Name == x.Label).IsFilledByOthers),
            RowMemberUse.MisplacedOverwrite => [],
            RowMemberUse.ConflictUpdate => UpdatedOnConflict(entity, expected, subject),
            _ => Assignable(entity, expected.Use, subject),
        };

        var written = members
            .Where(x => !expected.Written.Contains(x.Label))
            .Select(x =>
                expected.IsQualified ? x : x with { Label = expected.Alias + "." + x.Label }
            );

        // What looks like a list of members of the row may go on to be a result of named values.
        return
            expected.Use
                is RowMemberUse.Selection
                    or RowMemberUse.Projection
                    or RowMemberUse.NestedProjection
                    or RowMemberUse.ColumnProjection
                    or RowMemberUse.ValueProjection
                    or RowMemberUse.DistinctValueProjection
            && !expected.IsQualified
            ? written.Concat(OtherNames(expected))
            : written;
    }

    /// <summary>Own key parts of a to-one reference in a dotted assignment, as <c>b.room.|</c> (086).</summary>
    public static IEnumerable<Completion> ReferenceParts(
        ExpectedReferenceAssignmentPart expected,
        CompletionSubject subject
    )
    {
        var types = new ScopeTypes(expected.Scope, subject.Catalog, subject.Module);

        if (types.RowOf(expected.Alias) is not { } entity)
        {
            return [];
        }

        var reference = EntityColumns
            .ToOne(entity.Model)
            .FirstOrDefault(x => x.Name == expected.Reference);

        // One that the schema refuses has no part to write.
        if (reference is null or { IsRefused: true })
        {
            return [];
        }

        // One written whole, as by 'matched by' before an insert, is not written by parts too (ORM636).
        if (expected.Written.Contains(reference.Name))
        {
            return [];
        }

        var naming = subject.Catalog.Naming;

        if (expected.Key is { } key)
        {
            var columns = new WrittenColumns(entity, subject.Catalog, naming);

            // A reference is of the key as a whole, whichever part of it is written.
            if (columns.Writes(reference.Name, columns.OfKeys(key)))
            {
                return [];
            }
        }

        if (subject.Catalog.Target(entity, reference) is not { } target)
        {
            return [];
        }

        var ownParts = subject
            .Catalog.ColumnsOf(entity, reference, naming)
            .Own()
            .Select(x => x.Part)
            .OfType<string>()
            .Distinct(System.StringComparer.Ordinal)
            .Where(part => !expected.Written.Contains($"{reference.Name}.{part}"))
            .ToList();

        if (ownParts.Count == 0)
        {
            return [];
        }

        var targetItems = MemberItems
            .Properties(target, subject)
            .Concat(MemberItems.References(target, subject))
            .ToDictionary(x => x.Label, x => x, System.StringComparer.Ordinal);

        return ownParts.Select(part =>
            targetItems.TryGetValue(part, out var item)
                ? item
                : new Completion(part, CompletionKind.Member)
        );
    }

    private static IEnumerable<Completion> OtherNames(ExpectedRowMember expected) =>
        expected
            .Scope.Names.Where(x =>
                x.Text != expected.Alias && x.Origin is NameOrigin.Row or NameOrigin.Let
            )
            .Select(x => new Completion(x.Text, UnitItems.KindOf(x.Origin))
            {
                Detail = x.Entity ?? UnitItems.DetailOf(x.Origin),
            });

    public static IEnumerable<Completion> InsertBody(
        ExpectedInsertBody expected,
        CompletionSubject subject
    )
    {
        var types = new ScopeTypes(expected.Scope, subject.Catalog, subject.Module);

        if (types.RowOf(expected.Alias) is not { } entity)
        {
            return [];
        }

        var required = RequiredBy(entity, subject);

        var lines = required.Select(x => $"    {expected.Alias}.{x} = ").ToList();
        var stops = lines.Select((x, i) => x + "${" + (i + 1) + "}");

        return
        [
            new Completion("{ … }", CompletionKind.Body)
            {
                Detail = "the body, with every required member",
                Rank = CompletionRank.Likely,
                Written = Block(lines),
                Snippet = Block(stops),
            },
        ];
    }

    public static IEnumerable<Completion> Null(ExpectedNull expected, CompletionSubject subject)
    {
        var types = new ScopeTypes(expected.Scope, subject.Catalog, subject.Module);

        return
            types.RowOf(expected.Alias) is { } entity
            && !entity.Model.Requires(expected.Member)
            && !entity.Model.References.Any(x =>
                x.Name == expected.Member && x.CollectionTable is not null
            )
            && Assignable(entity, RowMemberUse.Update, subject).Any(x => x.Label == expected.Member)
            ? UnitItems.Words(["null"])
            : [];
    }

    private static string Block(IEnumerable<string> lines) =>
        "{\n" + string.Join(string.Empty, lines.Select(x => x + "\n")) + "}";

    private static IReadOnlyList<string> RequiredBy(CatalogEntity entity, CompletionSubject subject)
    {
        var insert = new CommandModel(
            string.Empty,
            CommandKind.Insert,
            entity.Model.Name,
            string.Empty,
            new EquatableArray<QueryParameter>([]),
            new EquatableArray<Assignment>([]),
            new EquatableArray<WhereClause>([]),
            Returning: null
        );

        return InsertOmissions.Of(insert, entity, subject.Catalog, subject.Catalog.Naming).ByNobody;
    }

    // What an assignment may write: neither what the database or Goodb fills nor a collection of entities.
    private static IEnumerable<Completion> Assignable(
        CatalogEntity entity,
        RowMemberUse use,
        CompletionSubject subject
    )
    {
        var required = use == RowMemberUse.Insert ? RequiredBy(entity, subject) : [];

        var properties = MemberItems
            .Properties(entity, subject)
            .Where(x => !entity.Model.Properties.First(p => p.Name == x.Label).IsFilledByOthers);

        var naming = subject.Catalog.Naming;

        var references = MemberItems
            .References(entity, subject)
            .Where(x =>
                entity.Model.References.Any(r =>
                    r.Name == x.Label
                    && (
                        (
                            AssignmentTargetValidator.IsSingle(r)
                            && subject.Catalog.ColumnsOf(entity, r, naming).Own().Count > 0
                        )
                        // A command writes a collection that has a table (048), and no conflict does.
                        || r.CollectionTable is not null && use != RowMemberUse.ConflictUpdate
                    )
                )
            );

        return properties
            .Concat(references)
            .Select(x =>
                x with
                {
                    Rank =
                        use != RowMemberUse.Insert || required.Contains(x.Label)
                            ? CompletionRank.Likely
                            : CompletionRank.Possible,
                }
            );
    }

    // Neither the key of a row that is there nor the one that it was found by is written (083), whatever member gives a
    // column of it.
    private static IEnumerable<Completion> UpdatedOnConflict(
        CatalogEntity entity,
        ExpectedRowMember expected,
        CompletionSubject subject
    )
    {
        var columns = new WrittenColumns(entity, subject.Catalog, subject.Catalog.Naming);
        var ofKeys = columns.OfKeys(expected.Key);

        return Assignable(entity, expected.Use, subject)
            .Where(x => !columns.Writes(x.Label, ofKeys));
    }

    // A key of the conflict is one of the entity, or the members of a unique index (063, 101): a member goes with
    // those that are written.
    private static bool MayConflict(
        EntityModel entity,
        string member,
        ExpectedRowMember expected,
        TargetDatabase database
    ) =>
        UniqueKeys
            .Of(entity)
            .Concat(
                entity
                    .UniqueIndexesOverMembers.Select(x =>
                        (IReadOnlyList<string>)[.. x.Members.Select(y => y.Name)]
                    )
                    // No target of SQLite names the number of the row with others (ORM093).
                    .Where(x =>
                        database.IsPostgreSqlAlone()
                        || RowIdKey.Of(entity) is not { } rowId
                        || !x.Contains(rowId.Name)
                    )
            )
            .Any(x => x.Contains(member) && expected.Written.All(x.Contains))
        && (
            expected.Overwritten is null
            || FilledMemberValidator.ChosenByTheDatabase(entity, [member], expected.Overwritten)
                is null
        );
}
