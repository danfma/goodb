using System.Globalization;
using Microsoft.CodeAnalysis;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A foreign key that no reference declares (076): <c>@foreign_key(…) -> Target(…)</c>.</summary>
public sealed class DeclaredForeignKeyTests
{
    private const string Targets = """
        module school;

        @primary(tenant_id, id)
        entity Student { tenant_id: Int; id: Int; name: String; }

        @unique(tenant_id, code)
        entity Room { id: Int @primary; tenant_id: Int; code: String @unique; }

        """;

    [Test]
    public async Task The_key_is_in_the_sql_of_both_databases()
    {
        var sources = Sources(
            "@foreign_key(tenant_id, student_id) -> Student(tenant_id, id)\n"
                + "entity Booking { id: Int @primary; tenant_id: Int; student_id: Int; }"
        );

        await Assert
            .That(sources)
            .Contains(
                "ADD CONSTRAINT \"booking_tenant_id_student_id_fkey\" FOREIGN KEY (\"tenant_id\", \"student_id\") "
                    + "REFERENCES \"school\".\"student\" (\"tenant_id\", \"id\")"
            );

        await Assert
            .That(sources)
            .Contains(
                "CONSTRAINT \"booking_tenant_id_student_id_fkey\" FOREIGN KEY (\"tenant_id\", \"student_id\") "
                    + "REFERENCES \"school.student\" (\"tenant_id\", \"id\")"
            );
    }

    [Test]
    public async Task No_member_and_nothing_in_the_csharp_of_the_entity_comes_of_it()
    {
        const string Entity = "entity Booking { id: Int @primary; room_code: String; }";

        var without = ClassOfBooking(Entity);
        var with = ClassOfBooking("@foreign_key(room_code) -> Room(code)\n" + Entity);

        await Assert.That(with).IsEqualTo(without);
    }

    [Test]
    [Arguments("cascade", " ON DELETE CASCADE")]
    [Arguments("set_null", " ON DELETE SET NULL")]
    [Arguments("restrict", " ON DELETE RESTRICT")]
    public async Task On_delete_is_written_with_the_key(string action, string clause)
    {
        var sources = Sources(
            $"@foreign_key(room_code, on_delete: \"{action}\", name: \"booking_room_fk\") -> Room(code)\n"
                + "entity Booking { id: Int @primary; room_code: String?; }"
        );

        await Assert
            .That(sources)
            .Contains(
                "CONSTRAINT \"booking_room_fk\" FOREIGN KEY (\"room_code\") REFERENCES \"school\".\"room\" (\"code\")"
                    + clause
            );
    }

    [Test]
    public async Task Without_parentheses_the_target_is_its_primary_key()
    {
        var sources = Sources(
            "@foreign_key(room_id) -> Room\nentity Booking { id: Int @primary; room_id: Int; }"
        );

        await Assert
            .That(sources)
            .Contains("FOREIGN KEY (\"room_id\") REFERENCES \"school\".\"room\" (\"id\")");
    }

    [Test]
    public async Task The_columns_of_the_target_are_in_the_order_written()
    {
        var sources = Sources(
            "@foreign_key(code, tenant_id) -> Room(code, tenant_id)\n"
                + "entity Booking { id: Int @primary; tenant_id: Int; code: String; }"
        );

        await Assert
            .That(sources)
            .Contains("REFERENCES \"school\".\"room\" (\"code\", \"tenant_id\")");
    }

    [Test]
    public async Task A_reference_and_a_part_of_one_stand_for_their_columns()
    {
        var sources = Sources(
            """
            @unique(student.tenant_id, student.id)
            entity Grade { id: Int @primary; student: Student; }

            @foreign_key(student_tenant, seat) -> Grade(student.tenant_id, student.id)
            entity Remark { id: Int @primary; student_tenant: Int; seat: Int; }

            @unique(student)
            entity Seat { id: Int @primary; student: Student; }

            @foreign_key(student, name: "visit_seat_fkey") -> Seat(student)
            entity Visit { id: Int @primary; student: Student; }
            """
        );

        await Assert
            .That(sources)
            .Contains(
                "FOREIGN KEY (\"student_tenant_id\", \"student_id\") REFERENCES \"school\".\"seat\" "
                    + "(\"student_tenant_id\", \"student_id\")"
            );
    }

    [Test]
    public async Task A_template_gives_the_key_to_each_table_that_extends_it()
    {
        var sources = Sources(
            """
            @foreign_key(room_id) -> Room
            trait InARoom { room_id: Int; }

            entity Booking extending InARoom { id: Int @primary; }

            entity Visit extending InARoom { id: Int @primary; }
            """
        );

        await Assert.That(sources).Contains("\"booking_room_id_fkey\"");
        await Assert.That(sources).Contains("\"visit_room_id_fkey\"");
    }

    [Test]
    public async Task An_abstract_entity_gives_the_key_to_each_table_that_extends_it()
    {
        var sources = Sources(
            """
            @foreign_key(room_id, on_delete: "cascade") -> Room
            abstract entity RoomEntry { id: Int @primary; room_id: Int; }

            entity Booking extending RoomEntry { note: String; }
            """
        );

        await Assert
            .That(sources)
            .Contains(
                "CONSTRAINT \"booking_room_id_fkey\" FOREIGN KEY (\"room_id\") REFERENCES \"school\".\"room\" (\"id\") ON DELETE CASCADE"
            );
    }

    [Test]
    public async Task A_target_of_another_module_is_in_its_database_schema()
    {
        var result = GeneratedOutput.Run(
            (
                "schema/catalog.goql",
                "module catalog; entity Category { id: Int @primary; name: String; }"
            ),
            (
                "schema/shop.goql",
                "module shop; @foreign_key(category_id) -> catalog.Category "
                    + "entity Item { id: Int @primary; category_id: Int; }"
            )
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        await Assert
            .That(GeneratedOutput.Sources(result))
            .Contains("REFERENCES \"catalog\".\"category\" (\"id\")");
    }

    [Test]
    public async Task Two_entities_may_refer_to_each_other()
    {
        var result = Run(
            "@foreign_key(peer_id) -> Right\nentity Left { id: Int @primary; peer_id: Int?; }\n"
                + "@foreign_key(peer_id) -> Left\nentity Right { id: Int @primary; peer_id: Int?; }"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Column_type_mismatch_is_ORM559()
    {
        var result = Run(
            """
            entity Tagged { id: Int @primary; code: String @unique @postgres::column_type("citext"); }
            @foreign_key(tag_code) -> Tagged(code)
            entity Item { id: Int @primary; tag_code: String; }
            """
        );

        await Assert.That(GeneratedOutput.Ids(result)).Contains("ORM559");
        await Assert.That(Messages(result, "ORM559")).Contains("citext");
    }

    [Test]
    public async Task A_key_without_the_tenant_under_policies_emits_no_warning()
    {
        var result = GeneratedOutput.Run(
            """
            module app;
            session tenant_id: Int;
            @postgres::policy(tenant_id == session::tenant_id)
            entity Vault { id: Int @primary; tenant_id: Int; }
            @postgres::policy(tenant_id == session::tenant_id)
            @foreign_key(vault_id, on_delete: "cascade") -> Vault
            entity Note { id: Int @primary; tenant_id: Int; vault_id: Int; }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("@foreign_key(nothing) -> Room", "ORM558", "names 'nothing'")]
    [Arguments("@foreign_key(room_id) -> Room(nothing)", "ORM558", "names 'nothing'")]
    [Arguments("@foreign_key(tags) -> Room", "ORM558", "collection of values")]
    [Arguments("@foreign_key(room_id) -> Nobody", "ORM002", "Nobody")]
    [Arguments("@foreign_key(room_id, tenant_id) -> Room", "ORM559", "are 2 columns")]
    [Arguments("@foreign_key(room_id, room_id) -> Student(tenant_id, id)", "ORM559", "named twice")]
    [Arguments("@foreign_key(room_code) -> Room", "ORM559", "is a String and 'id' a Int")]
    [Arguments(
        "@foreign_key(room_id) -> Room(tenant_id)",
        "ORM560",
        "add '@unique(tenant_id)' to 'school.Room'"
    )]
    [Arguments(
        "@foreign_key(tenant_id, room_id) -> Room(tenant_id, id)",
        "ORM560",
        "add '@unique(tenant_id, id)'"
    )]
    [Arguments("@foreign_key(room_id, on_delete: \"delete\") -> Room", "ORM561", "\"set_null\"")]
    [Arguments(
        "@foreign_key(tenant_id, maybe, on_delete: \"set_null\") -> Student",
        "ORM561",
        "'tenant_id' is required"
    )]
    [Arguments(
        "@foreign_key(room_id) -> Room(id)\n@foreign_key(room_id) -> Room",
        "ORM562",
        "another"
    )]
    [Arguments("@foreign_key(seat) -> Room", "ORM562", "the reference 'seat'")]
    public async Task What_is_wrong_is_said(string annotations, string id, string part)
    {
        var result = Run(
            $"{annotations}\nentity Booking {{ id: Int @primary; tenant_id: Int; room_id: Int; room_code: String; "
                + "maybe: Int?; tags: Set<String>; seat: Room; }"
        );

        await Assert.That(GeneratedOutput.Ids(result)).Contains(id);
        await Assert.That(Messages(result, id)).Contains(part);
    }

    [Test]
    public async Task What_a_trait_declares_wrong_is_told_once()
    {
        var result = Run(
            "@foreign_key(room_id) -> Room(tenant_id)\ntrait InARoom { room_id: Int; }\n"
                + "entity Booking extending InARoom { id: Int @primary; }\n"
                + "entity Visit extending InARoom { id: Int @primary; }"
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM560"]);
    }

    [Test]
    public async Task A_trait_targeting_another_trait_is_told_once()
    {
        var result = Run(
            "trait Other { id: Int @primary; }\n"
                + "@foreign_key(ref_id) -> Other\ntrait Broken { ref_id: Int; }\n"
                + "entity Booking extending Broken { id: Int @primary; }\n"
                + "entity Visit extending Broken { id: Int @primary; }"
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM558"]);
    }

    [Test]
    public async Task An_external_entity_takes_none_and_may_be_the_target()
    {
        const string External = "external entity Legacy { id: Int @primary; }\n";

        var refused = Run(
            "@foreign_key(room_id) -> Nobody\nexternal entity Old { id: Int @primary; room_id: Int; }"
        );

        var target = Run(
            External
                + "@foreign_key(legacy_id) -> Legacy entity Booking { id: Int @primary; legacy_id: Int; }"
        );

        await Assert.That(GeneratedOutput.Ids(refused)).IsEquivalentTo(["ORM563"]);
        await Assert.That(target.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_name_that_another_key_has_is_refused()
    {
        var result = Run(
            "@foreign_key(room_id, name: \"one\") -> Room\n@foreign_key(seat_id, name: \"one\") -> Room\n"
                + "entity Booking { id: Int @primary; room_id: Int; seat_id: Int; }"
        );

        await Assert.That(GeneratedOutput.Ids(result)).Contains("ORM032");
    }

    [Test]
    public async Task Two_keys_over_the_same_columns_need_two_names()
    {
        var result = Run(
            "entity Other { id: Int @primary; }\n"
                + "@foreign_key(room_id) -> Room\n@foreign_key(room_id) -> Other\n"
                + "entity Booking { id: Int @primary; room_id: Int; }"
        );

        await Assert.That(GeneratedOutput.Ids(result)).Contains("ORM032");
    }

    [Test]
    public async Task Two_keys_over_the_same_columns_with_distinct_names_compile_cleanly()
    {
        var result = Run(
            "entity Other { id: Int @primary; }\n"
                + "@foreign_key(room_id) -> Room\n@foreign_key(room_id, name: \"booking_other_fk\", on_delete: \"restrict\") -> Other\n"
                + "entity Booking { id: Int @primary; room_id: Int; }"
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var sources = GeneratedOutput.Sources(result);

        await Assert
            .That(sources)
            .Contains(
                "CONSTRAINT \"booking_room_id_fkey\" FOREIGN KEY (\"room_id\") REFERENCES \"school\".\"room\" (\"id\")"
            );

        await Assert
            .That(sources)
            .Contains(
                "CONSTRAINT \"booking_other_fk\" FOREIGN KEY (\"room_id\") REFERENCES \"school\".\"other\" (\"id\") ON DELETE RESTRICT"
            );
    }

    [Test]
    [Arguments(
        "trait Auditable { id: Int @primary; }",
        "Auditable",
        "'@foreign_key' of 'Booking' names 'school.Auditable', which is a trait and has no table"
    )]
    [Arguments(
        "abstract entity Base { id: Int @primary; }",
        "Base",
        "'@foreign_key' of 'Booking' names 'school.Base', which is an abstract entity and has no table"
    )]
    public async Task Targeting_a_trait_or_abstract_entity_names_the_owner_and_target(
        string targetDeclaration,
        string targetName,
        string expectedMessage
    )
    {
        var result = Run(
            $"{targetDeclaration}\n"
                + $"@foreign_key(ref_id) -> {targetName}\n"
                + "entity Booking { id: Int @primary; ref_id: Int; }"
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM558"]);
        await Assert.That(Messages(result, "ORM558")).IsEqualTo(expectedMessage);
    }

    [Test]
    [Arguments("@foreign_key(room_id) entity Booking { id: Int @primary; room_id: Int; }")]
    [Arguments("@foreign_key -> Room entity Booking { id: Int @primary; }")]
    [Arguments("@foreign_key(\"room_id\") -> Room entity Booking { id: Int @primary; }")]
    [Arguments("entity Booking { id: Int @primary; room_id: Int @foreign_key(room_id) -> Room; }")]
    public async Task What_is_not_written_as_one_is_refused(string declaration)
    {
        var result = Run(declaration);

        await Assert.That(result.Diagnostics).IsNotEmpty();
        await Assert.That(result.Results.Single().Exception).IsNull();
    }

    private static string ClassOfBooking(string declarations) =>
        Run(declarations)
            .Results.Single()
            .GeneratedSources.Single(x => x.HintName == "Schema.School.Booking.g.cs")
            .SourceText.ToString();

    private static string Messages(GeneratorDriverRunResult result, string id) =>
        string.Join(
            "\n",
            result
                .Diagnostics.Where(x => x.Id == id)
                .Select(x => x.GetMessage(CultureInfo.InvariantCulture))
        );

    private static string Sources(string declarations)
    {
        var result = Run(declarations);

        return result.Diagnostics.IsEmpty
            ? GeneratedOutput.Sources(result)
            : string.Join("\n", GeneratedOutput.Messages(result));
    }

    private static GeneratorDriverRunResult Run(string declarations) =>
        GeneratedOutput.Run(Targets + declarations);
}
