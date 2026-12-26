using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Changes;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.AppliedDatabase;

namespace Goodb.Providers.ConformanceTests;

/// <summary>031, piece G: <c>script</c> for PostgreSQL, run with <c>psql</c>, which goes on after errors.</summary>
public sealed class MigrationScriptConformanceTests
{
    private const string Contents =
        "SELECT (SELECT count(*) FROM app.item), (SELECT count(*) FROM goodb.migration_history)";

    private const string History =
        "SELECT name, hash, position, tool_version, sql FROM goodb.migration_history ORDER BY position";

    [Test]
    public async Task A_script_gives_what_apply_gives_and_a_second_run_changes_nothing()
    {
        await using var scripted = await CreateAsync();
        await using var applied = await CreateAsync();
        var sequence = Sequence();

        var script = MigrationScript
            .Write(PostgreSqlMigrationDatabase.Instance, sequence, ToolVersion)
            .Script!;

        await Assert
            .That(script)
            .Contains(
                "the lock of the database is not held (a connection pooler in transaction mode"
            );

        await Assert.That(await scripted.RunWithPsqlAsync(script)).IsEqualTo(string.Empty);
        await applied.ApplyAsync([.. sequence.Migrations]);
        await SameAsync(scripted, applied);

        var errors = await scripted.RunWithPsqlAsync(script);

        await Assert.That(errors).Contains("duplicate key value");
        await Assert.That(errors).Contains("current transaction is aborted");
        await SameAsync(scripted, applied);

        // Apply finds nothing left to do after a script.
        await Assert.That((await scripted.ApplyAsync([.. sequence.Migrations])).Applied).IsEmpty();

        await Assert
            .That(await scripted.RowsAsync("SELECT DISTINCT how FROM goodb.migration_history"))
            .IsEquivalentTo(["script"]);
    }

    [Test]
    public async Task Without_the_one_before_it_nothing_of_a_block_takes_effect()
    {
        await using var database = await CreateAsync();
        var sequence = Sequence();
        await database.ApplyAsync(sequence.Migrations[0]);

        // The third, without the second.
        var script = MigrationScript
            .Write(PostgreSqlMigrationDatabase.Instance, sequence, ToolVersion, from: 3)
            .Script!;

        var errors = await database.RunWithPsqlAsync(script);

        await Assert.That(errors).Contains("fill has to be applied first");
        await Assert.That(await database.RowsAsync(Contents)).IsEquivalentTo(["0|1"]);

        await Assert
            .That(await database.RowsAsync("SELECT coalesce(to_regclass('app.third')::text, '')"))
            .IsEquivalentTo([""]);

        var rest = MigrationScript
            .Write(PostgreSqlMigrationDatabase.Instance, sequence, ToolVersion, from: 2, to: 2)
            .Script!;

        await Assert.That(await database.RunWithPsqlAsync(rest)).DoesNotContain("ERROR");
        await Assert.That(await database.RunWithPsqlAsync(script)).DoesNotContain("ERROR");
        await Assert.That(await database.RowsAsync(Contents)).IsEquivalentTo(["2|3"]);
    }

    [Test]
    public async Task A_drop_is_written_only_when_allowed()
    {
        var sequence = MigrationSequence.Of([
            Initial(),
            Migration(2, "drop_a", new DropColumn(Item, "a")),
        ]);

        var refused = MigrationScript.Write(
            PostgreSqlMigrationDatabase.Instance,
            sequence,
            ToolVersion
        );

        await Assert.That(refused.Script).IsNull();
        await Assert.That(refused.Refusal!.Code).IsEqualTo("ORM245");

        await Assert
            .That(
                MigrationScript
                    .Write(PostgreSqlMigrationDatabase.Instance, sequence, ToolVersion, to: 1)
                    .Refusal
            )
            .IsNull();

        await Assert
            .That(
                MigrationScript
                    .Write(
                        PostgreSqlMigrationDatabase.Instance,
                        sequence,
                        ToolVersion,
                        allowDestructive: true
                    )
                    .Script
            )
            .Contains("DROP COLUMN \"a\";");
    }

    [Test]
    public async Task A_migration_without_a_transaction_is_written_without_one()
    {
        await using var database = await CreateAsync();

        var sequence = MigrationSequence.Of([
            Initial(),
            Prepared(
                2,
                "index",
                "index",
                withoutTransaction: true,
                Sql("CREATE INDEX CONCURRENTLY item_a ON app.item (a) -- built beside writers")
            ),
        ]);

        var script = MigrationScript
            .Write(PostgreSqlMigrationDatabase.Instance, sequence, ToolVersion)
            .Script!;

        await Assert.That(await database.RunWithPsqlAsync(script)).IsEqualTo(string.Empty);

        await Assert
            .That(await database.RecordedAsync())
            .IsEquivalentTo(["create|1|script", "index|2|script"]);

        await Assert.That(script.Split("BEGIN;\n").Length).IsEqualTo(2);
    }

    [Test]
    public async Task Without_a_transaction_the_record_is_kept_where_the_history_is()
    {
        await using var database = await CreateAsync();

        var sequence = MigrationSequence.Of([
            Initial(),
            Prepared(2, "path", "path", withoutTransaction: true, Sql("SET search_path TO app")),
        ]);

        var script = MigrationScript
            .Write(PostgreSqlMigrationDatabase.Instance, sequence, ToolVersion)
            .Script!;

        await Assert.That(await database.RunWithPsqlAsync(script)).IsEqualTo(string.Empty);

        await Assert
            .That(await database.RecordedAsync())
            .IsEquivalentTo(["create|1|script", "path|2|script"]);
    }

    private static async Task SameAsync(AppliedDatabase scripted, AppliedDatabase applied)
    {
        await Assert
            .That(
                string.Join(
                    '\n',
                    await DatabaseCatalog.OfChangedPostgreSqlAsync(scripted.ConnectionString)
                )
            )
            .IsEqualTo(
                string.Join(
                    '\n',
                    await DatabaseCatalog.OfChangedPostgreSqlAsync(applied.ConnectionString)
                )
            );

        await Assert
            .That(await scripted.RowsAsync(Contents))
            .IsEquivalentTo(await applied.RowsAsync(Contents));

        await Assert
            .That(await scripted.RowsAsync(History))
            .IsEquivalentTo(await applied.RowsAsync(History));
    }

    // With what a script could get wrong: quotes, a comment at the end, a routine with a body, a changed search path.
    private static MigrationSequence Sequence() =>
        MigrationSequence.Of([
            Initial(),
            Migration(
                2,
                "fill",
                Sql(
                    "CREATE FUNCTION app.one(n int) RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT CASE WHEN n > 0 "
                        + "THEN n ELSE 0 END; END;\n"
                        + "INSERT INTO app.item VALUES (app.one(1), 1), (2, length('it''s; \\ $goodb$ :x'));\n"
                        + "SET search_path TO app -- the last"
                )
            ),
            Migration(
                3,
                "third",
                new CreateTable(
                    LoweredSchema
                        .Of("module app; entity Third { id: Int @primary; }")
                        .Entity("Third")
                )
            ),
        ]);
}
