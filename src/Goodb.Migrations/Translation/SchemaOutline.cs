using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Translation;

/// <summary>
/// What a state says of a database, one thing to a line and in no order, so that two schemas can be compared (031,
/// "What is compared"). What has no column of its own is not in it.
/// </summary>
internal static class SchemaOutline
{
    /// <summary>The live schema, and what is kept when the state has it.</summary>
    public static IReadOnlySet<string> Of(
        SchemaState state,
        NamingConvention convention,
        IDatabaseTranslation database
    )
    {
        var tables = PhysicalLowering.TablesOf(state, [], convention, earlier: []);

        // A module of other declarations alone leaves an empty schema in a database, at most, and 'create' may write none
        // for it. The functions that a default calls (072) are compared by that default.
        var modules = state.Modules.Where(x => x.Entities.Any(y => !y.IsTemplate)).ToList();

        var counted = modules.SelectMany(module =>
            module
                .Entities.Where(x => !x.IsTemplate)
                .SelectMany(entity =>
                    entity
                        .Properties.Where(x => x.IsConcurrency)
                        .Select(x => $"@concurrency {module.ModuleName}.{entity.Name}.{x.Name}")
                )
        );

        return new SortedSet<string>(
            modules
                .Select(x => $"module {x.ModuleName}")
                .Concat(counted)
                .Concat(
                    modules.SelectMany(module =>
                        module.Sessions.Select(x =>
                            $"session {module.ModuleName}.{x.Name}: {x.DslType}, "
                            + $"setting {database.SettingOf(x.Setting) ?? "none"}"
                        )
                    )
                )
                .Concat(
                    state.Extensions.Select(x =>
                        $"{(x.KeptSince is null ? "" : "kept ")}extension {x.Name} in {x.Schema}"
                    )
                )
                .Concat(state.Entities.Select(x => $"kept entity {x.Module}.{x.Entity.Name}"))
                .Concat(state.Columns.Select(x => $"kept member {x.Module}.{x.Entity}.{x.Member}"))
                .Concat(tables.SelectMany(x => LinesOf(x, database))),
            StringComparer.Ordinal
        );
    }

    /// <summary>What one of the two has and the other has not.</summary>
    /// <param name="expected">The outline that is meant.</param>
    /// <param name="actual">The outline that is there.</param>
    public static IReadOnlyList<string> Differences(
        IReadOnlySet<string> expected,
        IReadOnlySet<string> actual
    ) =>
        [
            .. expected.Where(x => !actual.Contains(x)).Select(x => "lacks " + x),
            .. actual.Where(x => !expected.Contains(x)).Select(x => "has " + x),
        ];

    private static IEnumerable<string> LinesOf(PhysicalTable table, IDatabaseTranslation database)
    {
        var entity = table.Declared.Entity;

        yield return $"entity {entity}, table {table.Table.Schema}.{table.Table.Name}";

        foreach (var (member, column, _) in table.Columns)
        {
            var optionality = column.NotNull ? "required" : "optional";

            yield return $"member {entity}.{member}: column {column.Name}, {column.DslType}, {optionality}, "
                + $"default {DefaultOf(column, database)}{(column.IsGenerated ? ", generated" : "")}{(column.ColumnType is { } type ? $", as {type.Sql}" : "")}";
        }

        foreach (var constraint in database.ConstraintsKept(table))
        {
            yield return $"constraint of {entity}: {database.Written(table.Table, constraint)}";
        }

        foreach (var key in table.ForeignKeys)
        {
            var (name, pairs, target) = key.Definition;
            var column = string.Join(", ", pairs.Select(x => x.Column));
            var referenced = string.Join(", ", pairs.Select(x => x.Referenced));

            var onDelete =
                key.Definition.DeleteRule != ForeignKeyDeleteRule.None
                    ? $", on delete {key.Definition.DeleteRule}"
                    : "";

            var checkedAt =
                key.Definition.CheckTime == ForeignKeyCheckTime.Commit
                    ? ", checked at the commit"
                    : "";

            yield return $"foreign key of {entity}: {name}, {column} to {target.Schema}.{target.Name}.{referenced}"
                + onDelete
                + checkedAt;
        }

        foreach (var index in table.Declared.Indexes)
        {
            if (database.Written(table.Table, index) is { } written)
            {
                yield return $"index of {entity}: {written}";
            }
        }

        foreach (var policy in table.Declared.Policies)
        {
            if (database.Written(policy) is { } written)
            {
                var roles = policy.IsOfRoles ? $", to {string.Join(", ", policy.Roles)}" : "";

                var command = policy.Command is { } one
                    ? $", for {PolicyCommandWords.WordOf(one)}"
                    : "";

                yield return $"policy of {entity}: {policy.Name}, {written}{roles}{command}";
            }
        }
    }

    private static string DefaultOf(ColumnDef column, IDatabaseTranslation database) =>
        column.SessionDefault is { } session && database.SettingOf(session.Setting) is { } setting
            ? $"the setting {setting}"
        : column.CallDefault is { } call ? CallOf(call)
        : column.Default ?? "none";

    // By what it calls and gives, which says nothing of where the function was declared.
    private static string CallOf(DatabaseCallExpr call)
    {
        var names = call.Function.Targets.Select(TargetOf);
        var arguments = call.Arguments.OfType<FilledExpr>().Select(x => x.Literal);

        return $"a call of {string.Join(", ", names)} with ({string.Join(", ", arguments)})";
    }

    private static string TargetOf(FunctionTarget target) =>
        target.Database is { } database
            ? $"{database.Value}::{target.Name}"
            : target.Name.ToString();
}
