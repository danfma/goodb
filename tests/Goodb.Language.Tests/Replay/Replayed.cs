using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Language.Tests.Replay;

// Migrations written as texts, replayed as files 0001, 0002, …
internal static class Replayed
{
    public static ReplayResult Run(params string[] migrations) =>
        Run(TargetDatabase.Every, migrations);

    public static ReplayResult Run(TargetDatabase database, params string[] migrations) =>
        MigrationReplay.Run(Files(migrations), NamingConvention.SnakeCase, database);

    public static MigrationFile[] Files(params string[] migrations) =>
        [
            .. migrations.Select(
                (text, i) => MigrationParser.Parse($"migrations/{i + 1:D4}_m{i + 1}.goml", text)
            ),
        ];

    /// <summary>A replay that has to be without errors.</summary>
    public static SchemaState State(params string[] migrations)
    {
        var result = Run(migrations);

        return result.Diagnostics.Count == 0
            ? result.Final
            : throw new System.InvalidOperationException(Said(result));
    }

    /// <summary>Each diagnostic as <c>ORM236 0002(3,5): message</c>.</summary>
    public static string Said(ReplayResult result) =>
        string.Join(
            "\n",
            result.Diagnostics.Select(x =>
                $"{x.Descriptor.Id} {x.Location!.FilePath.Substring(11, 4)}"
                + $"({x.Location.LineSpan.Start.Line + 1},{x.Location.LineSpan.Start.Character + 1}): {x.Message}"
            )
        );

    public static string Said(params string[] migrations) => Said(Run(migrations));

    /// <summary>The statements that create the live tables on PostgreSQL, one to a line.</summary>
    public static string Sql(SchemaState state)
    {
        var database = DatabaseLowering.Lower(state.Modules, NamingConvention.SnakeCase);

        return string.Join(
            "\n",
            database
                .Tables.Select(PostgreSqlRenderer.Instance.Render)
                .Concat(
                    database
                        .Tables.Where(x => x.ForeignKeys is { Count: > 0 })
                        .Select(x =>
                            PostgreSqlRenderer.Instance.Render(
                                new Goodb.SourceGeneration.Ir.AddForeignKeysStatement(
                                    x.Table,
                                    x.ForeignKeys!
                                )
                            )
                        )
                )
        );
    }
}
