using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>What a command writes and filters by, with the values it binds.</summary>
/// <param name="Assignments">What it assigns.</param>
/// <param name="OnConflict">What its <c>on conflict … update</c> assigns.</param>
/// <param name="Where">The conditions it filters by.</param>
/// <param name="Binds">The values it binds.</param>
/// <param name="Filled">What an insert writes besides its assignments, in the order of its columns.</param>
/// <param name="Omitted">What an insert leaves out; nothing for another command.</param>
/// <param name="Checks">The shared parts that C# compares, before the statement that writes them.</param>
/// <param name="ConflictKey">The columns of the key of its <c>on conflict</c>; empty without one.</param>
internal sealed record TranslatedCommand(
    IReadOnlyList<SqlAssignment> Assignments,
    IReadOnlyList<SqlAssignment> OnConflict,
    IReadOnlyList<SqlExpr> Where,
    IReadOnlyList<SqlBind> Binds,
    IReadOnlyList<SqlAssignment> Filled,
    InsertOmissions Omitted,
    IReadOnlyList<SharedPartCheck> Checks,
    IReadOnlyList<string> ConflictKey
)
{
    /// <summary>What it does to the collections with a table (048).</summary>
    public IReadOnlyList<CollectionWrite> Collections { get; init; } = [];

    /// <summary>The lists that an insert takes its rows from (055); null for one row.</summary>
    public InsertedRows? Rows { get; init; }
}

/// <summary>Builds the statement of a command that passed its rules.</summary>
internal static class CommandStatements
{
    // The statement of one command under a result shape, which an insert always has: the planner infers it where none
    // is written. An update or a delete without one counts the rows affected and has no RETURNING.
    public static SqlStatement Of(
        CommandModel cmd,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        ReturningShape? shape,
        TranslatedCommand translated
    )
    {
        var entity = root.Model;
        var table = EntityTables.Of(entity, root.DefaultSchema, convention);

        if (cmd.Kind == CommandKind.Insert)
        {
            var written = translated.Assignments.Concat(translated.Filled).ToList();

            // An insert from a list counts its rows where none is returned (055).
            var returned =
                shape is not null ? ReturningColumns(shape, root, entities, convention)
                : cmd.Rows is not null ? []
                : throw new System.InvalidOperationException(
                    "An insert returns a row, so its plan has a shape."
                );

            List<ColumnExpr> handedBack =
            [
                .. returned,
                .. OwnerKeyOf(root, entities, convention, translated)
                    .Select(x => new ColumnExpr(Alias: null, x.Referenced, x.Stored)),
            ];

            var overridesGeneratedKey = cmd.Assignments.Any(x =>
                x.Overwrite is not null
                && entity.Properties.Any(p => p.Name == x.Column && p.IsGenerated)
            );

            return new InsertStatement(
                table,
                written.Select(x => x.Column).ToList(),
                written.Select(x => x.Value).ToList(),
                handedBack.Count == 0 ? null : handedBack,
                Resolution(cmd, root, entities, convention, translated)
            )
            {
                Rows = translated.Rows,
                OverridesGeneratedKey = overridesGeneratedKey,
                OrderByItem = OrderByItemOf(
                    cmd,
                    root,
                    entities,
                    convention,
                    shape,
                    translated,
                    written,
                    overridesGeneratedKey
                ),
            };
        }

        // A subquery in the condition is correlated with the row through its alias.
        var rowAlias = translated.Where.Any(x => x is ExistsExpr) ? cmd.Alias : null;
        var returning = shape is null ? null : ReturningColumns(shape, root, entities, convention);

        if (cmd.Kind != CommandKind.Update)
        {
            return new DeleteStatement(table, translated.Where, returning, rowAlias);
        }

        List<SqlAssignment> assignments =
        [
            .. translated.Assignments,
            .. SchemaFill.OfUpdate(entity, convention, rowAlias: null),
        ];

        var key = OwnerKeyOf(root, entities, convention, translated);

        if (key.Count == 0)
        {
            return new UpdateStatement(table, assignments, translated.Where, returning, rowAlias);
        }

        List<ColumnExpr> columns =
        [
            .. returning ?? [],
            .. key.Select(x => new ColumnExpr(Alias: null, x.Referenced, x.Stored)),
        ];

        // Where nothing of the row itself changes, the rows are locked for what follows, as the update would do.
        return assignments.Count > 0
            ? new UpdateStatement(table, assignments, translated.Where, columns, rowAlias)
            : LockedRows(table, returning ?? [], key, translated.Where, cmd.Alias);
    }

    /// <summary>
    /// The columns of the key of the row that the statements over its collections are run for; none where the command
    /// writes no collection with a table.
    /// </summary>
    public static IReadOnlyList<ReferenceColumn> OwnerKeyOf(
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        TranslatedCommand translated
    )
    {
        if (translated.Collections.Count == 0)
        {
            return [];
        }

        // The reference of an item to its owner holds the key of the owner.
        var collection = root.Model.References.First(x => x.Place == CollectionStorage.Table);
        var table = entities.Target(root, collection)!;

        return entities.ColumnsOf(table, table.Model.References[0], convention);
    }

    // What an update would return without setting anything: the columns of the result, then those of the key.
    private static SelectBlock LockedRows(
        TableRef table,
        IReadOnlyList<ColumnExpr> returning,
        IReadOnlyList<ReferenceColumn> key,
        IReadOnlyList<SqlExpr> where,
        string alias
    )
    {
        List<SqlSelectItem> items =
        [
            .. returning.Select(x => new ExpressionItem(x with { Alias = alias })),
            .. key.Select(x => new ExpressionItem(new ColumnExpr(alias, x.Referenced, x.Stored))),
        ];

        // Not FOR UPDATE: the items that refer to the owner are inserted under this lock.
        return new SelectBlock(new TableSource(table, alias), [.. items])
        {
            Where = [.. where],
            Lock = new SqlRowLock(
                RowLockStrength.NoKeyUpdate,
                new EquatableArray<string>([alias]),
                RowLockWait.Waits
            ),
        };
    }

    private static ConflictResolution? Resolution(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        TranslatedCommand translated
    )
    {
        var entity = root.Model;

        if (command.Conflict is not { } conflict)
        {
            return null;
        }

        var update = conflict.IsIgnore
            ? null
            : new ConflictUpdate(
                command.Alias,
                [
                    .. translated.OnConflict,
                    .. SchemaFill.OfUpdate(entity, convention, command.Alias),
                ]
            );

        var primaryKey = EntityColumns.SingleKey(entity) is { } single
            ? new PrimaryKeyColumn(EntityColumns.ValueColumn(single, convention), single.DslType)
            : null;

        return new ConflictResolution(translated.ConflictKey, update, primaryKey)
        {
            Condition = conflict.IsForAnyKey
                ? null
                : IndexCondition(command, conflict, root, entities, convention),
            Columns = command.Rows is null ? [] : ColumnsOfTheTable(root, entities, convention),
        };
    }

    // That of the partial index that the target names; a constraint has none.
    private static CheckCondition? IndexCondition(
        CommandModel command,
        ConflictClause conflict,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    ) =>
        ConflictTarget.Of(command.Name, conflict, root, entities, convention) switch
        {
            ConflictTarget.PartialIndex index => index.Condition,
            ConflictTarget.Constraint => null,
            _ => throw new InvalidOperationException(
                $"Mutation '{command.Name}' reached its statement with a conflict target that names nothing."
            ),
        };

    /// <summary>The columns of the key of an <c>on conflict</c>.</summary>
    public static IReadOnlyList<string> ConflictKey(
        ConflictClause conflict,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        var columnsByMember = EntityColumns.ColumnsByMember(
            root.Model,
            x => entities.ColumnsOf(root, x, convention),
            convention
        );

        // A column that references share is one, however many of the names bring it.
        return [.. conflict.Key.SelectMany(x => columnsByMember[x]).Distinct()];
    }

    // The RETURNING column list (database names) for a result shape: Entity → all columns; Projection → the
    // projected members; Scalar → the single member; Key → the columns of the key.
    public static List<ColumnExpr> ReturningColumns(
        ReturningShape shape,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    ) =>
        shape.Kind switch
        {
            ReturningKind.Entity => ColumnsOfTheTable(root, entities, convention),
            ReturningKind.Key =>
            [
                .. entities
                    .KeyOf(root, convention)
                    .Columns.Select(x => new ColumnExpr(Alias: null, x.Column, x.Stored)),
            ],
            _ => shape
                .Members.Select(m =>
                    Returned(root.Model.Properties.First(x => x.Name == m.Name), convention)
                )
                .ToList(),
        };

    /// <summary>Every column of the table of an entity, with its type.</summary>
    public static List<ColumnExpr> ColumnsOfTheTable(
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    ) =>
        EntityColumns.InSelectOrder(
            root.Model,
            x => entities.ColumnsOf(root, x, convention),
            property => Returned(property, convention),
            (_, column) => new ColumnExpr(Alias: null, column.Column, column.Stored)
        );

    private static OrderedInsert? OrderByItemOf(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        ReturningShape? shape,
        TranslatedCommand translated,
        IReadOnlyList<SqlAssignment> written,
        bool overridesGeneratedKey
    )
    {
        if (command.OrderByItem is null || shape is null)
        {
            return null;
        }

        var writtenColumns = new HashSet<string>(
            written.Select(x => x.Column),
            StringComparer.Ordinal
        );

        var tableColumns = ColumnsOfTheTable(root, entities, convention)
            .ToDictionary(x => x.Column, StringComparer.Ordinal);

        if (command.Conflict is { IsIgnore: false })
        {
            var conflictCols = translated.ConflictKey.Select(x => tableColumns[x]).ToList();

            if (conflictCols.All(x => writtenColumns.Contains(x.Column)))
            {
                return new OrderedInsert(
                    GeneratedKey: null,
                    new EquatableArray<ColumnExpr>([.. conflictCols])
                );
            }
        }

        if (root.Key is { IsGenerated: true } generated && !overridesGeneratedKey)
        {
            return new OrderedInsert(
                EntityColumns.ValueColumn(generated, convention),
                new EquatableArray<ColumnExpr>([])
            );
        }

        var keyCols = entities
            .KeyOf(root, convention)
            .Columns.Select(x => new ColumnExpr(Alias: null, x.Column, x.Stored))
            .ToList();

        return new OrderedInsert(GeneratedKey: null, new EquatableArray<ColumnExpr>([.. keyCols]));
    }

    private static ColumnExpr Returned(PropertyModel property, NamingConvention convention) =>
        new(Alias: null, EntityColumns.ValueColumn(property, convention), property.Stored);
}
