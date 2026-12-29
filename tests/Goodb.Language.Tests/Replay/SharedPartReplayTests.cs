using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

/// <summary>
/// Feature 040: a reference that shares a member of its owner is judged again when a migration changes what it refers
/// to, though nothing touches the reference itself.
/// </summary>
public sealed class SharedPartReplayTests
{
    private const string Beside = """
        create module school;
        create entity Tenant { id: Int @primary; }
        create entity Region { id: Int @primary; }
        create entity Student { id: Int @primary; tenant: Tenant; rules { unique(tenant, id); } }
        create entity Enrollment { id: Int @primary; tenant: Tenant; student: Student by (tenant shared, id); }
        """;

    private const string InTheKey = """
        create module school;
        create entity Tenant { id: Int @primary; }
        create entity Region { id: Int @primary; }
        create entity Student { id: Int; tenant: Tenant; rules { primary(tenant, id); } }
        create entity Enrollment { id: Int @primary; tenant: Tenant; student: Student by (tenant shared, id); }
        """;

    [Test]
    [Arguments(Beside, "Tenant?", "ORM629")]
    [Arguments(Beside, "Region", "ORM351")]
    [Arguments(InTheKey, "Region", "ORM351")]
    public async Task A_shared_part_that_becomes_another_reference_is_refused(
        string school,
        string type,
        string code
    )
    {
        var said = Replayed.Said(
            school,
            $"module school; alter entity Student {{ alter tenant: {type}; }}"
        );

        await Assert.That(said).StartsWith($"{code} 0002(1,");
    }

    [Test]
    [Arguments(Beside)]
    [Arguments(InTheKey)]
    public async Task A_shared_part_that_changes_on_both_sides_is_taken(string school)
    {
        var said = Replayed.Said(
            school,
            "module school; alter entity Student { alter tenant: Region; } "
                + "alter entity Enrollment { alter tenant: Region; }"
        );

        await Assert.That(said).IsEmpty();
    }

    // The column of the tenant would come or go with nothing said of what is in it.
    [Test]
    [Arguments("Student by (tenant shared, id)", "Student")]
    [Arguments("Student", "Student by (tenant shared, id)")]
    public async Task A_part_of_the_key_is_shared_or_not_only_in_declare(string was, string next)
    {
        var school = InTheKey.Replace("student: Student by (tenant shared, id)", $"student: {was}");
        var change = $"alter entity Enrollment {{ alter student: {next}; }}";

        await Assert
            .That(Replayed.Said(school, $"module school; {change}"))
            .Contains("Enrollment.student would be held by other columns than it is");

        await Assert
            .That(
                Replayed.Said(
                    school,
                    $"module school; declare {{ {change} }} run {{ sql {{ SELECT 1 }} }}"
                )
            )
            .IsEmpty();
    }

    // Beside the key, the reference has the same column whether it shares the tenant or not.
    [Test]
    public async Task A_part_beside_the_key_is_shared_without_declare()
    {
        var said = Replayed.Said(
            Beside,
            "module school; alter entity Enrollment { alter student: Student; }",
            "module school; alter entity Enrollment { alter student: Student by (tenant shared, id); }"
        );

        await Assert.That(said).IsEmpty();
    }

    // The kept column is that of the part under its old name.
    [Test]
    [Arguments("alter entity Student { rename id to number; }")]
    public async Task A_kept_entity_does_not_come_back_to_another_part_of_the_key(string change)
    {
        const string Restore = "restore entity Enrollment;";

        string[] kept =
        [
            InTheKey,
            "module school; keep entity Enrollment;",
            $"module school; {change}",
        ];

        await Assert.That(Replayed.Said(kept)).IsEmpty();

        await Assert
            .That(Replayed.Said([.. kept, $"module school; {Restore}"]))
            .Contains(
                "Enrollment.student was kept with the columns 'student_id', and parts of the key of Student"
            );

        await Assert
            .That(
                Replayed.Said([
                    .. kept,
                    $"module school; declare {{ {Restore} }} run {{ sql {{ SELECT 1 }} }}",
                ])
            )
            .IsEmpty();
    }

    [Test]
    public async Task Restoring_a_kept_reference_as_all_shared_is_refused_outside_declare()
    {
        const string initial =
            "create module app; "
            + "create entity Room { id: Int @primary; code: String @unique; } "
            + "create entity Booking { id: Int @primary; room_code: String; room: Room; }";

        const string keep = "module app; alter entity Booking { keep room; }";
        const string restore =
            "alter entity Booking { restore room: Room by (code shared with room_code); }";

        await Assert
            .That(Replayed.Said(initial, keep, $"module app; {restore}"))
            .Contains("shares every part of its key and has no column of its own to restore");

        await Assert
            .That(
                Replayed.Said(
                    initial,
                    keep,
                    $"module app; declare {{ {restore} }} run {{ sql {{ SELECT 1 }} }}"
                )
            )
            .IsEmpty();
    }
}
