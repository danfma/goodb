using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A <c>check</c> and the <c>where:</c> of an index read <c>reference.part</c> (096, #290): the column that the entity
/// holds for that part of the key of its target, and nothing else of the target.
/// </summary>
public sealed class ReferencePartConditionTests
{
    [Test]
    [Arguments(
        "check((kind == \"Class\") == (room.id is not null), name: \"b\")",
        "( \\\"kind\\\" = 'Class' ) = ( \\\"room_id\\\" IS NOT NULL )"
    )]
    [Arguments("check(room.code != \"\", name: \"b\")", "\\\"room_code\\\" <> ''")]
    [Arguments("check(owner.id > 0, name: \"b\")", "\\\"owner_id\\\" > 0")]
    [Arguments("check(desk.tenant_id > 0, name: \"b\")", "CHECK (\\\"tenant_id\\\" > 0)")]
    [Arguments(
        "index(room.id, tenant_id, where: room.id is not null, name: \"c\")",
        "(\\\"room_id\\\", \\\"tenant_id\\\") WHERE \\\"room_id\\\" IS NOT NULL"
    )]
    [Arguments(
        "unique(room.id, tenant_id, where: room.id is not null, name: \"c\")",
        "(\\\"room_id\\\", \\\"tenant_id\\\") WHERE \\\"room_id\\\" IS NOT NULL"
    )]
    public async Task A_condition_reads_the_column_of_the_part(string rule, string sql)
    {
        var result = GeneratedOutput.Run(Seat(rule));

        await Assert.That(GeneratedOutput.Messages(result)).IsEmpty();

        await Assert
            .That(GeneratedOutput.Sources(result).Replace("\\\"", "\"").Replace("\"\"", "\""))
            .Contains(sql.Replace("\\\"", "\""));
    }

    // The owner has a value in the column of a shared part when there is no reference too: the part has none then, as in
    // a query.
    [Test]
    [Arguments("check(room.tenant_id is not null, name: \"b\")")]
    [Arguments("index(kind, where: room.tenant_id is not null, name: \"c\")")]
    public async Task A_shared_part_of_an_optional_reference_is_missing_without_the_reference(
        string rule
    )
    {
        var result = GeneratedOutput.Run(Seat(rule));

        await Assert.That(GeneratedOutput.Messages(result)).IsEmpty();

        await Assert
            .That(GeneratedOutput.Sources(result).Replace("\\\"", "\"").Replace("\"\"", "\""))
            .Contains("CASE WHEN \"room_id\" IS NOT NULL THEN \"tenant_id\" END IS NOT NULL");
    }

    [Test]
    [Arguments("check(room.name != \"\", name: \"b\")", "ORM132", "relationship navigation")]
    [Arguments("check(room.id.id > 0, name: \"b\")", "ORM132", "relationship navigation")]
    [Arguments("check(owner.age > 0, name: \"b\")", "ORM132", "'owner' alone is the key")]
    [Arguments("check(seats.id > 0, name: \"b\")", "ORM132", "relationship navigation")]
    [Arguments("check(room.id == \"x\", name: \"b\")", "ORM058", "room.id")]
    [Arguments("index(kind, where: room.name != \"\")", "ORM509", "relationship navigation")]
    [Arguments("check(room is not null, name: \"a\")", "ORM342", "'room.id is not null'")]
    [Arguments("index(kind, where: room is null)", "ORM342", "'room.id is not null'")]
    public async Task What_is_no_part_of_the_key_stays_refused(
        string rule,
        string id,
        string message
    )
    {
        var result = GeneratedOutput.Run(Seat(rule));

        await Assert.That(GeneratedOutput.Ids(result)).Contains(id);
        await Assert.That(GeneratedOutput.Messages(result)).Contains(x => x.Contains(message));
    }

    [Test]
    public async Task A_policy_reads_no_part_and_is_not_told_to_write_one()
    {
        var part = GeneratedOutput.Run(
            Seat("postgres::policy(room.id == session::room)", "session room: Int")
        );

        var whole = GeneratedOutput.Run(
            Seat("postgres::policy(room is null || session::room > 0)", "session room: Int")
        );

        await Assert
            .That(GeneratedOutput.Messages(part))
            .Contains(x => x.Contains("relationship navigation is not allowed"));

        await Assert.That(GeneratedOutput.Ids(whole)).Contains("ORM342");

        await Assert
            .That(GeneratedOutput.Messages(whole))
            .DoesNotContain(x => x.Contains("room.id"));
    }

    [Test]
    public async Task A_matched_by_picks_the_index_by_a_condition_over_the_part()
    {
        var result = GeneratedOutput.Run(
            Seat(
                "unique(kind, where: room.id is not null, name: \"c\"); unique(kind, where: room.id is null, name: \"d\")"
            )
                + " mutation put(id: Int, t: Int, kind: String, room: Room?, desk: Desk, owner: Person) { "
                + "insert Seat s matched by s.kind where s.room.id is not null "
                + "{ s.id = id; s.tenant_id = t; s.kind = kind; s.room = room; s.desk = desk; s.owner = owner } else discard }"
        );

        await Assert.That(GeneratedOutput.Messages(result)).IsEmpty();

        await Assert
            .That(GeneratedOutput.Sources(result).Replace("\\\"", "\"").Replace("\"\"", "\""))
            .Contains("ON CONFLICT (\"kind\") WHERE \"room_id\" IS NOT NULL");
    }

    // A part of the target that is itself a reference is one step, and what the message says to write builds.
    [Test]
    public async Task A_reference_over_a_part_that_is_a_reference_is_told_a_name_that_builds()
    {
        const string advised = "grade.course is not null";

        var refused = GeneratedOutput.Run(Remark("grade is not null"));
        var taken = GeneratedOutput.Run(Remark(advised));

        await Assert.That(GeneratedOutput.Ids(refused)).Contains("ORM342");

        await Assert
            .That(GeneratedOutput.Messages(refused))
            .Contains(x => x.Contains($"'{advised}'"));

        await Assert.That(GeneratedOutput.Messages(taken)).IsEmpty();

        await Assert
            .That(GeneratedOutput.Sources(taken).Replace("\\\"", "\"").Replace("\"\"", "\""))
            .Contains("CHECK (\"grade_course_id\" IS NOT NULL)");
    }

    private static string Remark(string condition) =>
        $$"""
            module school
            entity Course { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } }
            entity Grade { tenant_id: Int; course: Course by (tenant_id shared, id); rules { primary(tenant_id, course.id) } }
            entity Remark {
              id: Int @primary
              tenant_id: Int
              grade: Grade? by (tenant_id shared, course.id)
              rules { check({{condition}}, name: "a") }
            }

            """;

    private static string Seat(string rules, string session = "") =>
        $$"""
            module school
            {{session}}
            entity Person { id: Int @primary; age: Int }
            entity Room { id: Int; tenant_id: Int; code: String; name: String; rules { primary(tenant_id, id, code) } }
            entity Desk { id: Int; tenant_id: Int; rules { primary(tenant_id, id) } }
            entity Note { id: Int @primary; seat: Seat }
            entity Seat {
              id: Int @primary
              tenant_id: Int
              kind: String
              room: Room? by (tenant_id shared, id, code)
              desk: Desk by (tenant_id shared, id)
              owner: Person
              seats: Set<Note>(owner: seat)
              rules { {{rules}} }
            }

            """;
}
