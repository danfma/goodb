using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

/// <summary>
/// Feature 040: a key of a migration that names one part of a reference, <c>enrollment.id</c>, follows the renames of the
/// reference and of the part, and has no other column.
/// </summary>
public sealed class KeyPartReplayTests
{
    private const string School = """
        create module school;
        create entity Enrollment { tenant_id: Int; id: Int; student_id: Int; rules { unique(tenant_id, id, student_id); primary(tenant_id, id); } }
        create entity Sheet { id: Int @primary; tenant_id: Int; student_id: Int; sheet_date: Date; enrollment: Enrollment(tenant_id: tenant_id, student_id: student_id); }
        """;

    private const string Keyed =
        "module school; alter entity Sheet { add unique(tenant_id, enrollment.id, sheet_date); }";

    [Test]
    public async Task A_key_of_a_part_has_the_column_of_that_part_alone()
    {
        var sql = Replayed.Sql(Replayed.State(School, Keyed));

        await Assert.That(sql).Contains("(\"tenant_id\", \"enrollment_id\", \"sheet_date\")");
    }

    [Test]
    [Arguments("alter entity Sheet { rename enrollment to course; }", "course.id", "course_id")]
    [Arguments(
        "alter entity Enrollment { rename id to number; }",
        "enrollment.number",
        "enrollment_number"
    )]
    public async Task A_renamed_name_is_the_name_of_the_key(
        string rename,
        string named,
        string column
    )
    {
        var renamed = $"module school; {rename}";

        var sql = Replayed.Sql(Replayed.State(School, Keyed, renamed));

        await Assert.That(sql).Contains($"(\"tenant_id\", \"{column}\", \"sheet_date\")");

        await Assert
            .That(
                Replayed.Said(
                    School,
                    Keyed,
                    renamed,
                    $"module school; alter entity Sheet {{ remove unique(tenant_id, {named}, sheet_date); }}"
                )
            )
            .IsEmpty();
    }

    // A migration written by hand is held to it as the schema is.
    [Test]
    [Arguments("alter entity Sheet { add unique(tenant_id, enrollment.tenant_id); }", "tenant_id")]
    [Arguments(
        "create entity Note { id: Int @primary; enrollment: Enrollment; rules { unique(enrollment, enrollment.id); } }",
        "enrollment"
    )]
    public async Task A_column_named_by_two_names_is_refused(string statement, string named)
    {
        var said = Replayed.Said(School, $"module school; {statement}");

        await Assert.That(said).Contains($"'{named}' is named more than once");
    }

    [Test]
    [Arguments("enrollment.sheet_date")]
    [Arguments("enrollment.id.value")]
    public async Task A_part_that_the_reference_does_not_have_is_refused(string named)
    {
        var said = Replayed.Said(
            School,
            $"module school; alter entity Sheet {{ add unique(tenant_id, {named}); }}"
        );

        await Assert.That(said).Contains(named);
    }
}
