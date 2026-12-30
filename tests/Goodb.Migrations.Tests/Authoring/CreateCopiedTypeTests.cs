using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

// What the comment over a 'declare' says of the columns that the person's SQL has to give a new type.
public class CreateCopiedTypeTests
{
    [Test]
    public async Task A_reference_by_another_key_is_named_with_what_copies_it()
    {
        var named = Named(Rooms("String"), Rooms("String(8)"));

        await Assert
            .That(named)
            .IsEquivalentTo([
                "postgres: app.room.code varchar(8)",
                "postgres: app.visit.room_code varchar(8)",
                "postgres: app.note.visit_room_code varchar(8)",
                "sqlite: app.room.code TEXT CHECK (length(\"code\") <= 8)",
            ]);
    }

    [Test]
    public async Task A_primary_key_is_named_with_what_copies_it()
    {
        var named = Named(Halls("String"), Halls("String(8)"));

        await Assert.That(named).Contains("postgres: app.hall.code varchar(8)");
        await Assert.That(named).Contains("postgres: app.seat.hall_id varchar(8)");
        await Assert.That(named).Contains("postgres: app.ticket.seat_hall_id varchar(8)");
        await Assert.That(named).Contains("postgres: app.hall_tag.hall_id varchar(8)");
    }

    [Test]
    [Arguments("scalar")]
    [Arguments("alias")]
    public async Task A_type_of_several_members_names_each_of_them(string kind)
    {
        var declaration = kind == "scalar" ? "scalar Code extending " : "alias Code = ";

        var named = Named(Coded(declaration + "String"), Coded(declaration + "String(8)"));

        await Assert.That(named).Contains("postgres: app.room.code varchar(8)");
        await Assert.That(named).Contains("postgres: app.room.previous varchar(8)");
        await Assert.That(named).Contains("postgres: app.badge.code varchar(8)");
        await Assert.That(named).Contains("postgres: app.visit.room_code varchar(8)");
    }

    // What 'create' writes itself takes its copies along, and asks nothing of a person.
    [Test]
    public async Task A_change_that_is_written_names_nothing()
    {
        var written = Created([Created([], Rooms("Int"))], Rooms("Long"));

        await Assert.That(written).DoesNotContain("postgres:");
        await Assert.That(written).DoesNotContain("declare {");
    }

    private static string Rooms(string code) =>
        "module app; "
        + $"entity Room {{ tenant_id: Uuid; id: Uuid; code: {code}; "
        + "rules { primary(tenant_id, id); unique(tenant_id, code) } } "
        + "entity Visit { tenant_id: Uuid; id: Uuid; room: Room by (tenant_id shared, code); "
        + "rules { primary(tenant_id, id); unique(tenant_id, room.code) } } "
        + "entity Note { tenant_id: Uuid; id: Uuid; visit: Visit by (tenant_id shared, room.code); "
        + "rules { primary(tenant_id, id) } }";

    private static string Halls(string code) =>
        "module app; "
        + $"entity Hall {{ code: {code} @primary; tags: Set<String>(table: \"hall_tag\") }} "
        + "entity Seat { hall: Hall; number: Int; rules { primary(hall, number) } } "
        + "entity Ticket { id: Int @primary; seat: Seat }";

    private static string Coded(string declaration) =>
        "module app; "
        + declaration
        + "; "
        + "entity Room { id: Int @primary; code: Code @unique; previous: Code? } "
        + "entity Badge { id: Int @primary; code: Code } "
        + "entity Visit { id: Int @primary; room: Room by (code) }";

    // The lines of the comment over the 'declare' of the migration that takes the one schema to the other.
    private static string[] Named(string from, string to) =>
        [
            .. Created([Created([], from)], to)
                .Split('\n')
                .Where(x => x.StartsWith("#   ", System.StringComparison.Ordinal))
                .Select(x => x[4..]),
        ];
}
