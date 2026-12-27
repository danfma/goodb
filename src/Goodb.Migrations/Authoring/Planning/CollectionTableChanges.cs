using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The changes of the collections of an entity that have a table of their own (048): a new one is added, a changed one
/// restated, and one that is gone is left to a person, since to drop its table destroys its rows. A member that goes
/// between a column and a table is refused, for that moves data.
/// </summary>
internal static class CollectionTableChanges
{
    public static void Write(EntityPair pair, NamingConvention convention, BlockChanges changes)
    {
        var before = pair.Source.Model.Collections.ToDictionary(x => x.Name);
        var after = pair.Target.Model.Collections.ToDictionary(x => x.Name);

        var moved = after
            .Keys.Where(x =>
                !before.ContainsKey(x)
                && (pair.Source.Member(x) is not null || pair.KeptColumn(x) is not null)
            )
            .Concat(before.Keys.Where(x => pair.Target.Member(x) is not null))
            .ToList();

        foreach (var name in moved)
        {
            changes.Refuse(MovesData(pair, name));
        }

        var gone = before.Keys.Where(x => !after.ContainsKey(x) && !moved.Contains(x)).ToList();

        var renamed = after
            .Values.Where(x => !before.ContainsKey(x.Name))
            .SelectMany(
                x => gone.Where(y => HaveOneTable(before[y], x)),
                (added, from) => (From: from, To: added.Name)
            )
            .ToList();

        foreach (
            var collection in pair.Target.Model.Collections.Where(x =>
                renamed.All(y => y.To != x.Name)
            )
        )
        {
            Write(pair, before.GetValueOrDefault(collection.Name), collection, convention, changes);
        }

        foreach (var (from, to) in renamed)
        {
            changes.LeaveUndecided([
                $"{pair.Name}.{from} is now {pair.Name}.{to}, with the same table. If it was renamed, a migration says",
                $"`alter entity {pair.Name} {{ rename {from} to {to}; }}`, which keeps the rows.",
            ]);
        }

        foreach (var name in gone.Where(x => renamed.All(y => y.From != x)))
        {
            changes.LeaveUndecided([
                $"{pair.Name}.{name} is no longer in the project. Its table and rows stay until a migration says",
                $"`alter entity {pair.Name} {{ drop {name}; }}`, which destroys them: apply then needs --allow-destructive.",
            ]);
        }
    }

    private static void Write(
        EntityPair pair,
        TableCollectionModel? before,
        TableCollectionModel after,
        NamingConvention convention,
        BlockChanges changes
    )
    {
        var written = DeclarationText.Collection(after);

        if (before is null)
        {
            changes.Add(BlockPosition.Addition, ChangeLine.Writing("add", written));

            return;
        }

        if (DeclarationText.Collection(before).Signature == written.Signature)
        {
            return;
        }

        if (IsRenamedOverItsColumns(before, after, convention))
        {
            changes.LeaveUndecided([
                $"{pair.Name}.{after.Name} has members of another name over the same columns, which an `alter` would",
                "drop and add empty. If they were renamed, this keeps the values:",
                $"`declare {{ alter entity {pair.Name} {{ alter {written.Signature}; }} }} run {{ sql {{ SELECT 1 }} }}`",
            ]);

            return;
        }

        if (ProblemOf(before, after) is not { } problem)
        {
            changes.Add(BlockPosition.Alteration, ChangeLine.Writing("alter", written));

            return;
        }

        changes.LeaveUndecided([
            $"{pair.Name}.{after.Name} {problem}",
            $"In the project it is now `alter entity {pair.Name} {{ alter {written.Signature}; }}`.",
        ]);
    }

    // Whether nothing but the names of members of the 'record' changed, each over the column that it had.
    private static bool IsRenamedOverItsColumns(
        TableCollectionModel before,
        TableCollectionModel after,
        NamingConvention convention
    )
    {
        if (before.Record is not { } old || after.Record is not { } element)
        {
            return false;
        }

        string ColumnOf(PropertyModel member) => EntityColumns.ValueColumn(member, convention);

        TableCollectionModel Named(
            TableCollectionModel collection,
            RecordModel item,
            System.Func<PropertyModel, string> name
        ) =>
            collection with
            {
                Record = item with
                {
                    Members = new EquatableArray<PropertyModel>([
                        .. item.Members.Select(x =>
                            x with
                            {
                                Name = name(x),
                                NameOverride = ColumnOf(x),
                            }
                        ),
                    ]),
                },
            };

        var formerNames = old
            .Members.GroupBy(ColumnOf)
            .ToDictionary(x => x.Key, x => x.First().Name);

        var restored = Named(
            after,
            element,
            x => formerNames.TryGetValue(ColumnOf(x), out var former) ? former : x.Name
        );

        return element.Members.Any(x => old.Members.All(y => y.Name != x.Name))
            && DeclarationText.Collection(Named(before, old, x => x.Name)).Signature
                == DeclarationText.Collection(restored).Signature;
    }

    private static bool HaveOneTable(TableCollectionModel before, TableCollectionModel after) =>
        before.Table.Name == after.Table.Name && before.Table.Schema == after.Table.Schema;

    // What replay refuses, and a column of a 'record' that would go, which 'create' never drops by itself.
    private static string? ProblemOf(TableCollectionModel before, TableCollectionModel after) =>
        TableCollectionAlteration.ProblemOf(before, after, isDeclared: false)
        ?? before
            .Record?.Members.Where(x => after.Record?.Members.All(y => y.Name != x.Name) == true)
            .Select(x =>
                $"no longer has '{x.Name}', whose column and values the `alter` below drops: "
                + "apply then needs --allow-destructive. A `declare` with the statements of the change keeps them."
            )
            .FirstOrDefault();

    private static DiagnosticInfo MovesData(EntityPair pair, string name) =>
        new(
            DiagnosticDescriptors.CollectionMovesData,
            Location: null,
            new EquatableArray<string>([$"{pair.QualifiedName}.{name}"])
        );
}
