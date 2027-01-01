using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The columns that a migration gives another type in the replay alone. A statement that says what a table is,
/// <c>external</c> or <c>adopt</c>, runs nothing, so what refers to its key, also through the keys of others, keeps the
/// type that it has in the database.
/// </summary>
internal static class UnfollowedColumns
{
    /// <summary>Those of what is live after the migration, where nothing later in it gives them a type again.</summary>
    /// <param name="migration">The steps of the migration, in order.</param>
    /// <param name="convention">The naming convention of the project.</param>
    /// <param name="target">The databases that the project says its schema runs on (077).</param>
    public static IReadOnlyList<RetypedColumn> Of(
        IReadOnlyList<ReplayStep> migration,
        NamingConvention convention,
        TargetDatabase target
    )
    {
        var stated = ByStatement(migration, convention, target)
            .Where(x => x.Columns.Count > 0)
            .ToList();

        if (stated.Count == 0)
        {
            return [];
        }

        var live = migration[^1].After.Identities.Select(x => x.Id).ToHashSet();
        var last = TablesAroundStep.Of(migration, migration.Count - 1, convention).After;

        return
        [
            .. from statement in stated
            let origins = MemberOrigins.Of(migration.Skip(statement.At + 1))
            from column in statement.Columns
            where live.Contains(column.Table.EntityId)
            let now = column.In(last, origins)
            where
                now is not null
                && DialectRenderers.Of(target).All(x => !IsRetypedAgain(x, column, now))
            select now,
        ];
    }

    /// <summary>All those that such a statement retypes, whatever becomes of them.</summary>
    /// <inheritdoc cref="Of"/>
    public static IReadOnlyList<RetypedColumn> AtStatements(
        IReadOnlyList<ReplayStep> migration,
        NamingConvention convention,
        TargetDatabase target
    ) => [.. ByStatement(migration, convention, target).SelectMany(x => x.Columns)];

    private static IEnumerable<(int At, IReadOnlyList<RetypedColumn> Columns)> ByStatement(
        IReadOnlyList<ReplayStep> migration,
        NamingConvention convention,
        TargetDatabase target
    ) =>
        migration
            .Index()
            .Where(x => x.Item.Statement is CreateEntity { MakesTheTable: false })
            .Select(x => (x.Index, RetypedColumn.AtStep(migration, x.Index, convention, target)));

    private static bool IsRetypedAgain(
        ISqlDialectRenderer renderer,
        RetypedColumn stated,
        RetypedColumn now
    ) =>
        new RetypedColumn(
            stated.Table,
            now.Table,
            new ColumnPair(stated.Pair.After, now.Pair.After)
        ).IsAnotherIn(renderer);
}
