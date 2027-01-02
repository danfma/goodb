using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>Translated <c>order by</c> and <c>take</c> clauses of a bounded <c>update</c>.</summary>
internal sealed record TranslatedUpdateSelection(
    IReadOnlyList<SqlOrderExpr> OrderBy,
    IReadOnlyList<SqlJoin> OrderJoins,
    SqlLimit Take
);

/// <summary>What a command writes and filters by, with the values it binds.</summary>
/// <param name="Assignments">What it assigns.</param>
/// <param name="OnConflict">What its <c>on conflict … update</c> assigns.</param>
/// <param name="Where">The conditions it filters by.</param>
/// <param name="Binds">The values it binds, besides those of its <c>returning</c>.</param>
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
    /// <summary>What a command translates to that writes no value and filters by none, as a <c>refresh</c> (099).</summary>
    public static TranslatedCommand OfNoValues { get; } =
        new([], [], [], [], [], InsertOmissions.None, [], []);

    /// <summary>What it does to the collections with a table (048).</summary>
    public IReadOnlyList<CollectionWrite> Collections { get; init; } = [];

    /// <summary>The lists that an insert takes its rows from (055); null for one row.</summary>
    public InsertedRows? Rows { get; init; }

    /// <summary>What its <c>matched by</c> names, or null without one.</summary>
    public ConflictTarget? Target { get; init; }

    /// <summary>The <c>if</c> condition of <c>else update</c> (083 FR-010..FR-012), or null.</summary>
    public SqlExpr? ConflictCondition { get; init; }

    /// <summary>What it gives back where that is more than members of the row as they are, or null.</summary>
    public ReturnedRow? Returned { get; init; }

    /// <summary>The values it binds, those of its <c>returning</c> last, in the order of the parameter numbers.</summary>
    public IReadOnlyList<SqlBind> BindsWithReturned =>
        Returned is { Binds.Count: > 0 } returned ? [.. Binds, .. returned.Binds] : Binds;

    /// <summary>The call, where the command is one (110), or null.</summary>
    public DatabaseCallExpr? Call { get; init; }

    /// <summary>The <c>order by</c> and <c>take</c> selection of a bounded <c>update</c>, or null.</summary>
    public TranslatedUpdateSelection? Selection { get; init; }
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
        if (translated.Call is { } call)
        {
            return new CallStatement(call);
        }

        var entity = root.Model;
        var table = EntityTables.Of(entity, root.DefaultSchema, convention);

        if (cmd.Kind == CommandKind.Refresh)
        {
            return new RefreshStatement(table, IsConcurrent: cmd.Concurrently is not null);
        }

        if (cmd.Kind == CommandKind.Insert)
        {
            var written = translated.Assignments.Concat(translated.Filled).ToList();

            // Without 'returning' (or a binding), an insert counts its rows and emits no RETURNING (081).
            // With 'else keep' over a list (080), statement 1 inserts with DO NOTHING and statement 2 selects the rows.
            var returned =
                ReturnsApart(cmd) ? []
                : shape is not null
                    ? ReturningColumns(shape, translated.Returned, root, entities, convention)
                : [];

            List<SqlExpr> handedBack =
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

        // A subquery, in a condition or in a value, is correlated with the row through its alias.
        var rowAlias =
            translated.Selection is not null
            || translated.Where.Any(SqlInspect.ContainsSubquery)
            || translated.Assignments.Any(x => SqlInspect.ContainsSubquery(x.Value))
                ? cmd.Alias
                : null;

        var returning = shape is null
            ? null
            : ReturningColumns(shape, translated.Returned, root, entities, convention);

        if (cmd.Kind != CommandKind.Update)
        {
            return new DeleteStatement(table, translated.Where, returning, rowAlias);
        }

        List<SqlAssignment> assignments =
        [
            .. translated.Assignments,
            .. SchemaFill.OfUpdate(entity, convention, rowAlias: null),
        ];

        if (translated.Selection is { } selection)
        {
            var keyColumns = entities
                .KeyOf(root, convention)
                .Columns.Select(x => x.Column)
                .ToList();

            return new UpdateStatement(table, assignments, translated.Where, returning, rowAlias)
            {
                Selection = new UpdateSelection(
                    keyColumns,
                    selection.OrderBy,
                    selection.OrderJoins,
                    selection.Take,
                    cmd.SkipLocked is not null
                ),
            };
        }

        var key = OwnerKeyOf(root, entities, convention, translated);

        if (key.Count == 0)
        {
            return new UpdateStatement(table, assignments, translated.Where, returning, rowAlias);
        }

        List<SqlExpr> columns =
        [
            .. returning ?? [],
            .. key.Select(x => new ColumnExpr(Alias: null, x.Referenced, x.Stored)),
        ];

        // Where nothing of the row itself changes, the rows are locked for what follows, as the update would do.
        return assignments.Count > 0
            ? new UpdateStatement(table, assignments, translated.Where, columns, rowAlias)
            : LockedRows(table, returning ?? [], key, translated.Where, cmd.Alias);
    }

    /// <summary>The values that the statement of a command binds.</summary>
    public static IReadOnlyList<SqlBind> BindsOf(
        CommandModel command,
        TranslatedCommand translated
    ) => ReturnsApart(command) ? translated.Binds : translated.BindsWithReturned;

    // The rows that an insert from a list keeps are read by a statement of their own (080), which alone returns and binds
    // what the 'returning' has.
    private static bool ReturnsApart(CommandModel command) =>
        command is { Rows: not null, Conflict.KeepsRefusedRow: true };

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
        IReadOnlyList<SqlExpr> returning,
        IReadOnlyList<ReferenceColumn> key,
        IReadOnlyList<SqlExpr> where,
        string alias
    )
    {
        List<SqlSelectItem> items =
        [
            .. returning.Select(x => new ExpressionItem(ReturnedValues.From(alias, x))),
            .. key.Select(x => new ExpressionItem(new ColumnExpr(alias, x.Referenced, x.Stored))),
        ];

        // Not FOR UPDATE: the items that refer to the owner are inserted under this lock.
        return new SelectBlock(new TableSource(table, alias), [.. items])
        {
            Where = [.. where],
            Locks =
            [
                new SqlRowLock(
                    RowLockPurpose.Update,
                    new EquatableArray<string>([alias]),
                    RowLockWait.Waits
                ),
            ],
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

        var update = conflict.IsUpdate
            ? new ConflictUpdate(
                command.Alias,
                [
                    .. translated.OnConflict,
                    .. SchemaFill.OfUpdate(entity, convention, command.Alias),
                ],
                translated.ConflictCondition
            )
            : null;

        var primaryKey = EntityColumns.SingleKey(entity) is { } single
            ? new PrimaryKeyColumn(EntityColumns.ValueColumn(single, convention), single.DslType)
            : null;

        return new ConflictResolution(translated.ConflictKey, update, primaryKey)
        {
            Condition = (translated.Target as ConflictTarget.PartialIndex)?.Condition,
            SameNulls = translated.Target?.SameNulls ?? [],
            Columns = command.Rows is null ? [] : ColumnsOfTheTable(root, entities, convention),
            ListTarget =
                command.Rows is { } rows && conflict.IsUpdate
                    ? new ListUpsertTarget(
                        root.Module + "." + root.Model.Name,
                        conflict.Key,
                        rows.Parameter
                    )
                    : null,
        };
    }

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
    public static List<SqlExpr> ReturningColumns(
        ReturningShape shape,
        ReturnedRow? returned,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    ) =>
        shape.Kind switch
        {
            _ when returned is not null => [.. returned.Columns],
            ReturningKind.Entity => [.. ColumnsOfTheTable(root, entities, convention)],
            ReturningKind.Key =>
            [
                .. entities
                    .KeyOf(root, convention)
                    .Columns.Select(x => new ColumnExpr(Alias: null, x.Column, x.Stored)),
            ],
            _ =>
            [
                .. shape.Members.Select(m =>
                    Returned(root.Model.Properties.First(x => x.Name == m.Name), convention)
                ),
            ],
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

    /// <summary>
    /// The follow-up SELECT statement of <c>on conflict (…) keep</c> (080) with only the binds it references,
    /// or null for every other command.
    /// </summary>
    public static KeptLookup? KeepLookupOf(
        CommandModel cmd,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        ReturningShape? shape,
        TranslatedCommand translated
    )
    {
        if (
            cmd.Kind != CommandKind.Insert
            || cmd.Conflict is not { KeepsRefusedRow: true }
            || shape is null
        )
        {
            return null;
        }

        var table = EntityTables.Of(root.Model, root.DefaultSchema, convention);
        var written = translated.Assignments.Concat(translated.Filled).ToList();

        var tableColumns = ColumnsOfTheTable(root, entities, convention)
            .ToDictionary(x => x.Column, StringComparer.Ordinal);

        var conflictCols = translated.ConflictKey.Select(x => tableColumns[x]).ToList();
        var returned = ReturningColumns(shape, translated.Returned, root, entities, convention);

        // Only 'else discard' goes without 'matched by'.
        var target = translated.Target!;

        return cmd.Rows is null
            ? PlainKeepLookup(target, table, written, conflictCols, returned, translated)
            : ListKeepLookup(cmd, target, table, written, conflictCols, returned, translated);
    }

    private static KeptLookup PlainKeepLookup(
        ConflictTarget target,
        TableRef table,
        IReadOnlyList<SqlAssignment> written,
        IReadOnlyList<ColumnExpr> conflictCols,
        IReadOnlyList<SqlExpr> returned,
        TranslatedCommand translated
    )
    {
        var predicates = new List<SqlExpr>();

        foreach (var col in conflictCols)
        {
            var given = written.FirstOrDefault(x => x.Column == col.Column)?.Value;
            var unwrapped = given is null ? null : UnwrapSharedPart(given);

            var rhs = unwrapped is null
                ? new NullExpr()
                : SchemaFill.Expression(unwrapped, col.Type);

            predicates.Add(
                target.SameNulls.Any(x => x.Column == col.Column)
                    ? new SameKeyValueExpr(col, rhs)
                    : new ComparisonExpr(col, ComparisonOperator.Equal, rhs, col.Type)
            );
        }

        if (target is ConflictTarget.PartialIndex { Condition: var condition })
        {
            predicates.Add(new CheckConditionExpr(condition));
        }

        var paramMap = new Dictionary<int, int>();
        var selectBinds = new List<SqlBind>();
        var binds = translated.BindsWithReturned;

        var rewriter = new SqlRewriter(
            static x => x,
            replaceParam: p =>
            {
                if (!paramMap.TryGetValue(p.Index, out var mapped))
                {
                    mapped = selectBinds.Count + 1;
                    paramMap[p.Index] = mapped;
                    selectBinds.Add(binds[p.Index - 1]);
                }

                return p with
                {
                    Index = mapped,
                };
            }
        );

        var renumbered = predicates.Select(rewriter.Rewrite).ToList();

        var selectItems = returned
            .Select(x => (SqlSelectItem)new ExpressionItem(rewriter.Rewrite(x)))
            .ToList();

        var select = new SelectBlock(new TableSource(table, Alias: null), [.. selectItems])
        {
            Where = [.. renumbered],
        };

        return new KeptLookup(select, selectBinds);
    }

    private static KeptLookup ListKeepLookup(
        CommandModel cmd,
        ConflictTarget target,
        TableRef table,
        IReadOnlyList<SqlAssignment> written,
        IReadOnlyList<ColumnExpr> conflictCols,
        IReadOnlyList<SqlExpr> returned,
        TranslatedCommand translated
    )
    {
        var rows = translated.Rows!;
        var paramMap = new Dictionary<int, int>();
        var rowColMap = new Dictionary<int, int>();
        var selectBinds = new List<SqlBind>();
        var binds = translated.BindsWithReturned;
        var subsetRowBinds = new List<int>();

        int MapBind(int oldIndex)
        {
            if (!paramMap.TryGetValue(oldIndex, out var mapped))
            {
                mapped = selectBinds.Count + 1;
                paramMap[oldIndex] = mapped;
                selectBinds.Add(binds[oldIndex - 1]);
            }

            return mapped;
        }

        var rewriter = new SqlRewriter(
            static x => x,
            replaceRow: r =>
            {
                if (!rowColMap.TryGetValue(r.Column, out var newCol))
                {
                    var newBind = MapBind(rows.Binds[r.Column]);
                    newCol = subsetRowBinds.Count;
                    rowColMap[r.Column] = newCol;
                    subsetRowBinds.Add(newBind);
                }

                return r with
                {
                    Column = newCol,
                };
            },
            replaceParam: p => p with { Index = MapBind(p.Index) }
        );

        SqlValue RewriteValue(SqlValue value) =>
            UnwrapSharedPart(value) switch
            {
                ParamValue p => p with { Index = MapBind(p.Index) },
                ComputedValue c => c with { Expr = rewriter.Rewrite(c.Expr) },
                var other => other,
            };

        var keyValues = conflictCols
            .Select(col => RewriteValue(written.First(x => x.Column == col.Column).Value))
            .ToList();

        // A conflict target with no member of the item still needs one list to produce list.Count rows.
        if (subsetRowBinds.Count == 0)
        {
            subsetRowBinds.Add(MapBind(rows.Binds[0]));
        }

        var select = new SelectKeptRowsStatement(
            table,
            new InsertedRows(new EquatableArray<int>([.. subsetRowBinds])),
            [.. returned.Select(rewriter.Rewrite)],
            new EquatableArray<ColumnExpr>([.. conflictCols]),
            new EquatableArray<SqlValue>([.. keyValues]),
            cmd.OrderByItem is not null
        )
        {
            SameNulls = new EquatableArray<string>([.. target.SameNulls.Select(x => x.Column!)]),
        };

        return new KeptLookup(select, selectBinds);
    }

    private static SqlValue UnwrapSharedPart(SqlValue value) =>
        value is SharedPartValue shared ? UnwrapSharedPart(shared.Value) : value;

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
        if (
            command.OrderByItem is null
            || shape is null
            || command.Conflict is { KeepsRefusedRow: true }
        )
        {
            return null;
        }

        var writtenColumns = new HashSet<string>(
            written.Select(x => x.Column),
            StringComparer.Ordinal
        );

        var tableColumns = ColumnsOfTheTable(root, entities, convention)
            .ToDictionary(x => x.Column, StringComparer.Ordinal);

        if (command.Conflict is { IsUpdate: true })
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

        var toldApartBy = new List<ColumnExpr>();

        if (command.Conflict is { IsIgnore: true })
        {
            var seen = new HashSet<string>(keyCols.Select(x => x.Column), StringComparer.Ordinal);

            var extraColumns = IgnoreDisambiguationColumns(
                root,
                entities,
                convention,
                translated,
                writtenColumns
            );

            foreach (var colName in extraColumns)
            {
                if (
                    writtenColumns.Contains(colName)
                    && tableColumns.TryGetValue(colName, out var column)
                    && seen.Add(colName)
                )
                {
                    toldApartBy.Add(column);
                }
            }
        }

        return new OrderedInsert(GeneratedKey: null, new EquatableArray<ColumnExpr>([.. keyCols]))
        {
            ToldApartBy = new EquatableArray<ColumnExpr>([.. toldApartBy]),
        };
    }

    // An earlier item ignored on another unique key (or partial unique index condition) must not lend its ordinality
    // to a later item that shares the PK.
    private static IEnumerable<string> IgnoreDisambiguationColumns(
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        TranslatedCommand translated,
        HashSet<string> writtenColumns
    )
    {
        var columnsByMember = EntityColumns.ColumnsByMember(
            root.Model,
            x => entities.ColumnsOf(root, x, convention),
            convention
        );

        if (translated.Target is { PartialIndexesOverKey: var partials })
        {
            return partials.Any(x => x.Sql is not null)
                ? writtenColumns
                : translated.ConflictKey.Concat(
                    partials.SelectMany(x => x.WrittenNames).SelectMany(ColumnsOf)
                );
        }

        var uniqueIndexes = root.Model.Indexes.Where(x => x.IsUnique).ToList();

        if (uniqueIndexes.Any(x => x.Sql is not null))
        {
            return writtenColumns;
        }

        return UniqueKeys
            .Of(root.Model)
            .SelectMany(x => x)
            .Concat(uniqueIndexes.SelectMany(x => x.WrittenNames))
            .SelectMany(ColumnsOf);

        IReadOnlyList<string> ColumnsOf(string name) =>
            columnsByMember.TryGetValue(name, out var columns) ? columns
            // An expression may read a part of the date or of the time that a member holds (106).
            : columnsByMember.TryGetValue(PartName.MemberOf(name), out var held) ? held
            : [];
    }

    private static ColumnExpr Returned(PropertyModel property, NamingConvention convention) =>
        new(Alias: null, EntityColumns.ValueColumn(property, convention), property.Stored);
}
