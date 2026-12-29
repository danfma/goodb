using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Tests.Changes;

/// <summary>Two declared keys over the same columns are told apart by what each refers to (076).</summary>
public sealed class DeclaredKeyRenameTests
{
    private static readonly TableRef Owner = new("school", "booking");

    private static readonly TableRef Room = new("school", "room");

    [Test]
    public async Task Each_key_takes_the_name_of_the_one_that_refers_to_the_same_columns()
    {
        var before = Table(
            Key("booking_room_id_fkey", "room_id", "id"),
            Key("of_the_code", "room_id", "code")
        );

        // Written in the other order, which says nothing about which is which.
        var after = Table(
            Key("of_the_code", "hall_id", "code"),
            Key("booking_hall_id_fkey", "hall_id", "id")
        );

        var changes = DerivedNames.Between([
            new RenamedTable(
                before,
                after,
                new Dictionary<string, string> { ["room_id"] = "hall_id" }
            ),
        ]);

        await Assert
            .That(
                changes.OfType<RenameForeignKey>().Select(x => $"{x.ForeignKey.Name} -> {x.Name}")
            )
            .IsEquivalentTo(["booking_room_id_fkey -> booking_hall_id_fkey"]);
    }

    private static CreateTableStatement Table(params ForeignKeyDef[] keys) =>
        new(Owner, [], ForeignKeys: keys);

    private static ForeignKeyDef Key(string name, string column, string referenced) =>
        new(name, new([new ForeignKeyColumn(column, referenced)]), Room) { IsDeclared = true };
}
