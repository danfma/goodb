using Goodb.Migrations.Applying;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Why two foreign keys of one name are ORM032 only where PostgreSQL may run: it takes one of a name in a table, and
/// SQLite takes both, so a history of SQLite that has them stays valid. The same holds for one key written twice.
/// </summary>
public sealed class ForeignKeyNameConformanceTests
{
    private const string Targets = """
        create module app
        create entity Student { id: Int @primary; serial: Int @unique }
        create entity Teacher { id: Int @primary }
        create entity Booking { id: Int @primary; n: Int;
        """;

    private const string TwoColumnsOfOneTarget =
        "a: Student by (id shared with n); b: Student by (serial shared with n) }";

    private const string TwoTargets =
        "a: Student by (id shared with n); b: Teacher by (id shared with n) }";

    private const string OneTargetTwice =
        "a: Student by (id shared with n); b: Student by (id shared with n) }";

    [Test]
    [Arguments(TwoColumnsOfOneTarget)]
    [Arguments(TwoTargets)]
    [Arguments(OneTargetTwice)]
    public async Task PostgreSQL_refuses_the_second_foreign_key_of_a_name(string references)
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory($"{Targets} {references}"),
            allowDestructive: true
        );

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert.That(report.Refusal.Message).Contains("42710");
        await Assert.That(report.Refusal.Message).Contains("booking_n_fkey");
    }

    [Test]
    public async Task PostgreSQL_takes_both_once_one_is_named()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(
                $"{Targets} a: Student by (id shared with n); "
                    + "b: Teacher by (id shared with n) @foreign_key(name: \"booking_teacher\") }"
            ),
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    [Test]
    [Arguments(TwoColumnsOfOneTarget)]
    [Arguments(TwoTargets)]
    [Arguments(OneTargetTwice)]
    public async Task SQLite_takes_both(string references)
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.AppliesAsync($"{Targets} {references}");
    }
}
