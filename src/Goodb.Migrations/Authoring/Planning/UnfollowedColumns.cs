using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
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
        var stated = AtStatements(migration, convention, target);

        if (stated.Count == 0)
        {
            return [];
        }

        var live = migration[^1].After.Identities.Select(x => x.Id).ToHashSet();
        var last = TablesAroundStep.Of(migration, migration.Count - 1, convention).After;

        return
        [
            .. stated.Where(x =>
                live.Contains(x.Table.EntityId)
                && last.FirstOrDefault(y => y.Id == x.Table.Id)
                    ?.Columns.FirstOrDefault(y => y.Definition.Name == x.Pair.After.Definition.Name)
                    is { } now
                && DialectRenderers
                    .Of(target)
                    .All(y =>
                        y.ColumnTypeName(now.Definition)
                        == y.ColumnTypeName(x.Pair.After.Definition)
                    )
            ),
        ];
    }

    /// <summary>All those that such a statement retypes, whatever becomes of them.</summary>
    /// <inheritdoc cref="Of"/>
    public static IReadOnlyList<RetypedColumn> AtStatements(
        IReadOnlyList<ReplayStep> migration,
        NamingConvention convention,
        TargetDatabase target
    ) =>
        [
            .. migration
                .Index()
                .Where(x => x.Item.Statement is CreateEntity { MakesTheTable: false })
                .SelectMany(x => RetypedColumn.AtStep(migration, x.Index, convention, target)),
        ];
}
