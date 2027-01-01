using System.Linq;
using Goodb.SourceGeneration.Emit;

namespace Goodb.Language.Tests.Replay;

/// <summary>A warning about SQLite in a migration is of no use where PostgreSQL runs alone (#368).</summary>
public class SqliteWarningReplayTests
{
    private const string Created = """
        create module app

        create entity A {
          id: Int @primary
          s: String
        }

        """;

    [Test]
    public async Task A_data_statement_that_changes_case_is_told_where_SQLite_may_run()
    {
        const string statement = "update A a where a.id == 1 set { a.s = lower(a.s) }";

        foreach (var database in new[] { TargetDatabase.Every, TargetDatabase.Sqlite })
        {
            var told = Replayed.Run(database, Created + statement);

            await Assert
                .That(told.Diagnostics.Select(x => x.Descriptor.Id))
                .IsEquivalentTo(["ORM066"])
                .Because(Replayed.Said(told));
        }

        var alone = Replayed.Run(TargetDatabase.PostgreSql, Created + statement);

        await Assert.That(Replayed.Said(alone)).IsEqualTo("");
    }

    // The schema that the migration was written from has said it.
    [Test]
    public async Task A_view_of_a_migration_warns_of_nothing()
    {
        const string view = "create view V { from a in A select { a.id; t = lower(a.s) } }";

        foreach (
            var database in new[]
            {
                TargetDatabase.Every,
                TargetDatabase.Sqlite,
                TargetDatabase.PostgreSql,
            }
        )
        {
            await Assert.That(Replayed.Said(Replayed.Run(database, Created + view))).IsEqualTo("");
        }
    }
}
