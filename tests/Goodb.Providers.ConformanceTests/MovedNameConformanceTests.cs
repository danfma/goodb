using Goodb.Abstractions.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A constraint name that leaves one table is free when another takes it.</summary>
public sealed class MovedNameConformanceTests
{
    private const string Names =
        "SELECT conrelid::regclass::text || ' ' || conname FROM pg_constraint "
        + "WHERE connamespace = 'app'::regnamespace ORDER BY 1";

    [Test]
    public async Task A_name_moves_to_a_table_that_is_there()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Schema(Table("alpha"), Table("beta", Named("one_of_a_kind"))));
        await database.ApplyAsync();

        database.Capture(Schema(Table("alpha", Named("one_of_a_kind")), Table("beta")));
        var result = await database.ApplyAsync(allowDestructive: true);

        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Names))
            .IsEquivalentTo(["app.alpha one_of_a_kind"]);
    }

    [Test]
    public async Task A_name_stays_with_an_entity_that_is_renamed()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Schema(Table("alpha", Named("one_of_a_kind"))));
        await database.ApplyAsync();

        database.Capture(Schema(Table("beta", Named("one_of_a_kind"))));
        var result = await database.ApplyAsync(allowDestructive: true);

        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Names))
            .IsEquivalentTo(["app.beta one_of_a_kind"]);
    }

    private static ConstraintSnapshot Named(string name) =>
        new(ConstraintSnapshotKind.Unique, name, ["code"], null);

    private static TableSnapshot Table(string name, params ConstraintSnapshot[] constraints) =>
        new("app", name, [new ColumnSnapshot("code", "Int", false, false, null)], constraints);

    private static SchemaSnapshot Schema(params TableSnapshot[] tables) => new(1, ["app"], tables);
}
