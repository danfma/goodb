using System.Linq;
using System.Threading.Tasks;
using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Files;
using Goodb.Migrations.Status;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Status;

// 'status' tells drift by what 'create' would write, so that it never tells of a migration that 'create' refuses.
public sealed class DriftTests
{
    private const string Created =
        "create module shop\ncreate entity Item {\n  id: Int @primary\n}\n";

    private const string Changed = "module shop; entity Item { id: Int @primary; code: Int? }";

    [Test]
    public async Task What_create_would_write_is_drift()
    {
        var status = await StatusOf(Changed, "snake_case");

        await Assert.That(status.IsDriftLookedAt).IsTrue();
        await Assert.That(status.Standing).IsEqualTo(Standing.Drift);
        await Assert.That(status.ProjectProblems).IsEmpty();
    }

    [Test]
    public async Task A_project_under_another_convention_than_the_lock_has_no_drift_but_a_problem()
    {
        var status = await StatusOf(Changed, "verbatim");

        await Assert.That(status.IsDriftLookedAt).IsFalse();
        await Assert.That(status.Drift).IsEmpty();
        await Assert.That(status.ProjectProblems.Where(x => x.IsError)).IsNotEmpty();
    }

    [Test]
    public async Task A_project_that_does_not_build_has_no_drift_but_its_diagnostics()
    {
        var status = await StatusOf(
            "module shop; entity Item { id: Int @primary; other: Missing }",
            "snake_case"
        );

        await Assert.That(status.IsDriftLookedAt).IsFalse();
        await Assert.That(status.Drift).IsEmpty();
        await Assert.That(status.ProjectProblems.Where(x => x.IsError)).IsNotEmpty();
    }

    [Test]
    public async Task A_computed_member_is_no_drift()
    {
        var status = await StatusOf(
            "module shop; entity Item { id: Int @primary }\nextension Item { next { this.id + 1 } }",
            "snake_case"
        );

        await Assert.That(status.ProjectProblems).IsEmpty();
        await Assert.That(status.Drift).IsEmpty();
        await Assert.That(status.Standing).IsNotEqualTo(Standing.Drift);
    }

    // What 'create' refuses of a view keeps the rest from being listed (#346).
    [Test]
    public async Task A_view_that_create_refuses_has_no_drift_but_its_diagnostic()
    {
        var status = await StatusOf(
            Changed
                + "\nview Codes { from i in Item select { n = count(from o in Item select distinct (o.id)) } }",
            "snake_case",
            created: Created + "create function distinct(value: Int): Int = \"abs\"\n"
        );

        await Assert.That(status.IsDriftLookedAt).IsFalse();
        await Assert.That(status.Drift).IsEmpty();

        await Assert
            .That(status.ProjectProblems.Select(x => x.Descriptor.Id))
            .IsEquivalentTo(["ORM688"]);
    }

    [Test]
    public async Task A_migration_named_as_status_reads_does_not_hide_the_drift()
    {
        var status = await StatusOf(Changed, "snake_case", "status");

        await Assert.That(status.Standing).IsEqualTo(Standing.Drift);
    }

    // A sequence has no files, so it cannot say whether the order of a database still replays.
    [Test]
    public async Task A_sequence_of_migrations_is_not_what_may_be_applied() =>
        await Assert
            .That(typeof(IMigrationSource).IsAssignableFrom(typeof(MigrationSequence)))
            .IsFalse();

    private static async Task<MigrationStatus> StatusOf(
        string schema,
        string convention,
        string name = "one",
        string created = Created
    )
    {
        var directory = ReadableDirectory
            .From([
                new MigrationDirectoryFile($"migrations/0001_{name}.goml", created),
                new MigrationDirectoryFile(
                    "migrations/migrations.lock",
                    $"goodb-migrations 1 naming=snake_case\n{name} {MigrationHash.Of(created).Value} 1\n"
                ),
            ])
            .Directory!;

        return await new MigrationStatusReader(
            directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(null, [new SchemaSource("app.goql", schema, convention)]);
    }
}
