using Goodb.Abstractions.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>A snapshot written before <c>Regex</c> had its own kind holds the pattern in a <c>Check</c>.</summary>
public sealed class RegexMigrationTests
{
    private const string Pattern = "^a+$";

    [Test]
    public async Task A_regex_recorded_as_a_check_is_no_change()
    {
        var diff = SchemaDiffer.Diff(
            Contacts(ConstraintSnapshotKind.Check),
            Contacts(ConstraintSnapshotKind.Regex)
        );

        await Assert.That(diff.IsEmpty).IsTrue();
    }

    // The artifact was written by the release before the fix.
    [Test]
    public async Task A_migration_written_before_keeps_its_content_hash()
    {
        var chain = MigrationChain.Load(Path.Combine(AppContext.BaseDirectory, "Artifacts"));

        await Assert.That(chain.Migrations.Count).IsEqualTo(1);
        await Assert.That(chain.Validate()).IsEmpty();
    }

    private static SchemaSnapshot Contacts(ConstraintSnapshotKind kind) =>
        Fixtures.Snapshot(
            Fixtures.Table(
                "crm",
                "contact",
                [Fixtures.Col("mail")],
                [new ConstraintSnapshot(kind, "contact_mail_regex", ["mail"], Pattern)]
            )
        );
}
