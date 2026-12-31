using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>
/// What <c>create</c> writes of a check and of the condition of an index that read one part of a reference (096, #290):
/// each change replays and leaves nothing for a second <c>create</c>.
/// </summary>
public class CreateReferencePartConditionTests
{
    private const string Keyed =
        "{ tenant_id: Int; id: Int; number: Int; rules { primary(tenant_id, id) } }";

    private const string SheetMembers =
        "code: Int @primary; tenant_id: Int; seat: Int; enrollment: Enrollment? by (tenant_id shared, id);";

    private static readonly string[] Rules =
    [
        "",
        "check(seat > 0, name: \"c\");",
        "check(enrollment.id > 0, name: \"c\");",
        "check(enrollment.tenant_id > 0, name: \"c\");",
        "check((seat > 0) == (enrollment.id is not null), name: \"c\");",
        "index(seat, where: enrollment.id is not null, name: \"i\");",
        "index(seat, where: enrollment.tenant_id is not null, name: \"i\");",
        "unique(seat, where: enrollment.id > 0, name: \"i\");",
        "index(enrollment.id, where: enrollment.id is not null, name: \"i\");",
    ];

    private static readonly string[] References =
    [
        "seat: Int; enrollment: Enrollment;",
        "seat: Int; enrollment: Enrollment?;",
        "seat: Int; tenant_id: Int; enrollment: Enrollment by (tenant_id shared, id);",
        "seat: Int; tenant_id: Int; enrollment: Enrollment? by (tenant_id shared, id);",
    ];

    // A second 'create' has nothing to say, whichever rule and reference comes after whichever.
    [Test]
    public async Task Each_change_of_a_condition_leaves_nothing_for_a_second_create()
    {
        var schemas = Rules.SelectMany(x => References.Select(y => Schema(y, x))).ToList();

        var problems = schemas
            .SelectMany(before =>
                schemas
                    .Select(after => (after, Problem: Problem(before, after)))
                    .Where(x => x.Problem is not null)
                    .Select(x => $"{before}\n=> {x.after}\n{x.Problem}")
            )
            .ToList();

        await Assert.That(string.Join("\n\n", problems.Take(4))).IsEqualTo(string.Empty);
    }

    // Two parts of one reference are two columns, although the reference is one member.
    [Test]
    [Arguments(
        "check(enrollment.id > 0, name: \"c\")",
        "check(enrollment.tenant_id > 0, name: \"c\")"
    )]
    [Arguments(
        "index(seat, where: enrollment.id > 0, name: \"i\")",
        "index(seat, where: enrollment.tenant_id > 0, name: \"i\")"
    )]
    public async Task A_condition_over_another_part_is_another_one(string was, string now)
    {
        const string members = "code: Int @primary; seat: Int; enrollment: Enrollment;";

        var created = Schemas.Created(
            [
                $"create module school; create entity Enrollment {Keyed}; create entity Sheet {{ {members} rules {{ {was} }} }}",
            ],
            $"module school; entity Enrollment {Keyed} entity Sheet {{ {members} rules {{ {now} }} }}"
        );

        await Assert.That(created).Contains("enrollment.tenant_id > 0");
    }

    [Test]
    [Arguments("check(enrollment.id > 0, name: \"c\");")]
    [Arguments("index(seat, where: enrollment.id is not null, name: \"i\");")]
    [Arguments("unique(seat, where: enrollment.id is not null, name: \"i\");")]
    public async Task A_rename_of_the_reference_or_of_its_part_carries_the_condition(string rule)
    {
        var first =
            $"create module school; create entity Enrollment {Keyed}; create entity Sheet {{ {SheetMembers} rules {{ {rule} }} }}";

        var renamedPart = Schemas.Created(
            [first, "module school; alter entity Enrollment { rename id to key }"],
            $"module school; entity Enrollment {Keyed.Replace(" id:", " key:").Replace(", id)", ", key)")} "
                + $"entity Sheet {{ {SheetMembers.Replace(", id)", ", key)")} rules {{ {rule.Replace("enrollment.id", "enrollment.key")} }} }}"
        );

        var renamedReference = Schemas.Created(
            [first, "module school; alter entity Sheet { rename enrollment to course }"],
            $"module school; entity Enrollment {Keyed} "
                + $"entity Sheet {{ {SheetMembers.Replace("enrollment:", "course:")} rules {{ {rule.Replace("enrollment.id", "course.id")} }} }}"
        );

        await Assert.That(renamedPart).IsEmpty();
        await Assert.That(renamedReference).IsEmpty();
    }

    // A check that is written on a member reads the others too, and follows them as one of 'rules' does.
    [Test]
    [Arguments(
        "alter entity Enrollment { rename id to key }",
        "id",
        "key",
        "enrollment",
        "enrollment"
    )]
    [Arguments(
        "alter entity Sheet { rename enrollment to course }",
        "id",
        "id",
        "enrollment",
        "course"
    )]
    public async Task A_rename_carries_a_check_that_is_written_on_a_member(
        string rename,
        string part,
        string partNow,
        string reference,
        string referenceNow
    )
    {
        string Sheet(string x, string y) =>
            $"entity Sheet {{ code: Int @primary; tenant_id: Int; seat: Int @check(seat > 0 || {x}.{y} is not null, name: \"c\"); "
            + $"{x}: Enrollment? by (tenant_id shared, {y}); }}";

        var renamed = Schemas.Created(
            [
                $"create module school; create entity Enrollment {Keyed}; create {Sheet(reference, part)}",
                $"module school; {rename}",
            ],
            $"module school; entity Enrollment {Keyed.Replace(" id:", $" {partNow}:").Replace(", id)", $", {partNow})")} "
                + Sheet(referenceNow, partNow)
        );

        await Assert.That(renamed).IsEmpty();
    }

    // A kept entity comes back with the rule under the name that the part has now.
    [Test]
    [Arguments("check(enrollment.id > 0, name: \"c\");")]
    [Arguments("index(seat, where: enrollment.id is not null, name: \"i\");")]
    public async Task A_kept_entity_comes_back_with_a_condition_over_a_part_that_was_renamed(
        string rule
    )
    {
        var migrations = new[]
        {
            $"create module school; create entity Enrollment {Keyed}; create entity Sheet {{ {SheetMembers} rules {{ {rule} }} }}",
            "module school; keep entity Sheet",
            "module school; alter entity Enrollment { rename id to key }",
        };

        var project = new[]
        {
            $"module school; entity Enrollment {Keyed.Replace(" id:", " key:").Replace(", id)", ", key)")} "
                + $"entity Sheet {{ {SheetMembers.Replace(", id)", ", key)")} rules {{ {rule.Replace("enrollment.id", "enrollment.key")} }} }}",
        };

        var restored = Schemas.Created(migrations, project).Replace("todo", "sql { SELECT 1 }");

        await Assert.That(restored).DoesNotContain("check(");
        await Assert.That(restored).DoesNotContain("index(");
        await Assert.That(Schemas.Created([.. migrations, restored], project)).IsEmpty();
    }

    // And without the rule when the part left the key meanwhile.
    [Test]
    [Arguments("check(enrollment.id > 0, name: \"c\");", "remove check(name: \"c\")")]
    [Arguments(
        "index(seat, where: enrollment.id is not null, name: \"i\");",
        "remove index(name: \"i\")"
    )]
    [Arguments(
        "unique(seat, where: enrollment.id is not null, name: \"i\");",
        "remove index(name: \"i\")"
    )]
    public async Task A_kept_entity_comes_back_without_a_condition_over_a_part_that_left(
        string rule,
        string removal
    )
    {
        var rekeyed = Keyed.Replace(", id)", ", number)");

        var migrations = new[]
        {
            $"create module school; create entity Enrollment {Keyed}; create entity Sheet {{ {SheetMembers} rules {{ {rule} }} }}",
            "module school; keep entity Sheet",
            "module school; declare { alter entity Enrollment { remove primary(tenant_id, id); "
                + "add primary(tenant_id, number) } } run { sql { SELECT 1 } }",
        };

        await Assert
            .That(Schemas.Created(migrations, $"module school; entity Enrollment {rekeyed}"))
            .IsEmpty();

        foreach (var next in new[] { "", rule.Replace("enrollment.id", "enrollment.number") })
        {
            var project = new[]
            {
                $"module school; entity Enrollment {rekeyed} "
                    + $"entity Sheet {{ {SheetMembers.Replace(", id)", ", number)")} rules {{ index(seat, tenant_id, name: \"other\"); {next} }} }}",
            };

            var restored = Schemas.Created(migrations, project).Replace("todo", "sql { SELECT 1 }");

            await Assert.That(restored).Contains(removal);
            await Assert.That(Schemas.Created([.. migrations, restored], project)).IsEmpty();
        }
    }

    private static string? Problem(params string[] schemas)
    {
        var rounds = new CreateRounds();

        return schemas
            .Select(x => rounds.Create(Schemas.Project(x)))
            .FirstOrDefault(x => x is not null);
    }

    private static string Schema(string members, string rule) =>
        $"module school; entity Enrollment {Keyed} "
        + $"entity Sheet {{ code: Int @primary; {members}{(rule.Length == 0 ? "" : $" rules {{ {rule} }}")} }}";
}
