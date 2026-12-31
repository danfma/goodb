using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>
/// What <c>create</c> writes of a key that names one part of a reference, <c>enrollment.id</c> (040): each change of the
/// key, alone and with a change of the members that it names, replays and leaves nothing for a second <c>create</c>.
/// </summary>
public class CreateKeyPartTests
{
    private static readonly string[] Uniques =
    [
        "",
        "@unique",
        "unique(enrollment.id);",
        "unique(enrollment.tenant_id);",
        "unique(enrollment.id, enrollment.tenant_id);",
        "unique(enrollment.tenant_id, enrollment.id);",
        "unique(enrollment.id, seat);",
        "unique(enrollment.id); unique(enrollment.id, seat);",
    ];

    private static readonly string[] PrimaryKeys =
    [
        "primary(enrollment, seat);",
        "primary(enrollment.id, seat);",
        "primary(enrollment.tenant_id, seat);",
        "primary(enrollment.id, enrollment.tenant_id);",
        "primary(enrollment.tenant_id, enrollment.id);",
        "primary(enrollment.id, seat, enrollment.tenant_id);",
    ];

    // The reference of its own columns, the one that shares, and both once they are optional.
    private static readonly string[] Own =
    [
        "seat: Int; enrollment: Enrollment;",
        "seat: Int; enrollment: Enrollment?;",
        "seat: Long; enrollment: Enrollment;",
    ];

    private static readonly string[] Shared =
    [
        "seat: Int; tenant_id: Int; enrollment: Enrollment by (tenant_id shared, id);",
        "seat: Int; tenant_id: Int; enrollment: Enrollment? by (tenant_id shared, id);",
        "seat: Int; tenant_id: Int @default(1); enrollment: Enrollment by (tenant_id shared, id);",
    ];

    private static readonly string[] Indexes =
    [
        "",
        "@index",
        "index(enrollment desc);",
        "index(enrollment.id);",
        "index(enrollment.id desc);",
        "index(enrollment.tenant_id);",
        "index(enrollment.id, enrollment.tenant_id);",
        "index(enrollment.tenant_id, enrollment.id);",
        "index(enrollment.tenant_id desc, enrollment.id);",
        "index(enrollment.id, seat, enrollment.tenant_id);",
        "unique(enrollment.id, where: seat > 0);",
        "unique(enrollment.id, seat, where: seat > 0, name: \"one_seat\");",
        "index(enrollment.id); postgres::index(enrollment.id, seat);",
    ];

    private const string Keyed =
        "{ tenant_id: Int; id: Int; number: Int; rules { primary(tenant_id, id) } }";

    private const string Rekeyed =
        "module school; declare { alter entity Enrollment { remove primary(tenant_id, id); "
        + "add primary(tenant_id, number) } } run { sql { SELECT 1 } }";

    private const string SheetMembers = "code: Int @primary; seat: Int; enrollment: Enrollment;";

    [Test]
    public async Task A_unique_that_changes_is_written_so_that_it_replays()
    {
        await Assert.That(Problems(Uniques, Own, "id: Int @primary; ")).IsEmpty();
        await Assert.That(Problems(Uniques, Shared, "id: Int @primary; ")).IsEmpty();
    }

    [Test]
    public async Task A_unique_stays_right_when_its_reference_starts_or_stops_sharing()
    {
        string[] members = [Own[0], "tenant_id: Int; " + Own[0], Shared[0]];

        await Assert.That(Problems(Uniques, members, "id: Int @primary; ")).IsEmpty();
    }

    [Test]
    public async Task A_primary_key_that_changes_is_written_so_that_it_replays()
    {
        await Assert.That(Problems(PrimaryKeys, [Own[0], Own[2]], "")).IsEmpty();
        await Assert.That(Problems(PrimaryKeys, [Shared[0], Shared[2]], "")).IsEmpty();
    }

    [Test]
    public async Task A_unique_goes_with_the_reference_that_it_names_a_part_of_and_comes_back_with_it()
    {
        string[] own = [.. Uniques.Select(x => Schema(x, "id: Int @primary; " + Own[0]))];
        string[] shared = [.. Uniques.Select(x => Schema(x, "id: Int @primary; " + Shared[0]))];

        string[] alone =
        [
            Schema("", "id: Int @primary; seat: Int; tenant_id: Int;"),
            Schema("", "id: Int @primary; seat: Int; tenant_id: Int @unique;"),
            Schema("unique(tenant_id, seat);", "id: Int @primary; seat: Int; tenant_id: Int;"),
        ];

        string[] with =
        [
            .. own,
            .. shared,
            Schema("unique(enrollment.tenant_id, seat);", "id: Int @primary; " + Shared[0]),
        ];

        var problems = with.SelectMany(before =>
                alone.SelectMany(kept =>
                    with.Select(after =>
                        (
                            Steps: (string[])[before, kept, after],
                            Problem: Problem(before, kept, after)
                        )
                    )
                )
            )
            .Where(x => x.Problem is not null)
            .Select(x => $"{string.Join("\n=> ", x.Steps)}\n{x.Problem}")
            .ToList();

        await Assert.That(problems).IsEmpty();
    }

    [Test]
    [Arguments("@unique", "enrollment: Enrollment;", 1)]
    [Arguments("unique(enrollment.id);", "enrollment: Enrollment;", 0)]
    [Arguments("unique(enrollment.id);", "enrollment: Enrollment by (tenant_id shared, id);", 1)]
    [Arguments(
        "unique(enrollment.tenant_id);",
        "enrollment: Enrollment by (tenant_id shared, id);",
        0
    )]
    [Arguments("@unique", "enrollment: Enrollment by (tenant_id shared, id);", 0)]
    public async Task A_kept_reference_keeps_the_unique_over_exactly_its_own_columns(
        string unique,
        string reference,
        int uniques
    )
    {
        const string members = "id: Int @primary; tenant_id: Int; ";

        var rounds = new CreateRounds();

        await Assert
            .That(rounds.Create(Schemas.Project(Schema(unique, members + reference))))
            .IsNull();
        await Assert.That(rounds.Create(Schemas.Project(Schema("", members)))).IsNull();
        await Assert.That(rounds.State.Columns.Single().Uniques.Count).IsEqualTo(uniques);
    }

    // The entity that refers is live: its key goes and comes with the columns of the reference, in the same 'declare'.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_part_that_leaves_the_key_of_a_live_reference_takes_the_unique_with_it(
        bool shared
    )
    {
        string School(string key, string part)
        {
            var reference = shared
                ? $"enrollment: Enrollment by (tenant_id shared, {key});"
                : "enrollment: Enrollment;";

            return $"module school; entity Enrollment {{ tenant_id: Int; id: Int; number: Int; rules {{ primary(tenant_id, {key}) }} }} "
                + $"entity Sheet {{ code: Int @primary; tenant_id: Int; seat: Int; {reference} rules {{ unique(enrollment.{part}, seat) }} }}";
        }

        foreach (var part in new[] { "number", "tenant_id" })
        {
            var rounds = new CreateRounds();

            await Assert.That(rounds.Create(Schemas.Project(School("id", "id")))).IsNull();
            await Assert.That(rounds.Create(Schemas.Project(School("number", part)))).IsNull();
            await Assert.That(rounds.Migrations[^1]).Contains("remove unique(enrollment.id, seat)");
            await Assert.That(rounds.Create(Schemas.Project(School("number", part)))).IsNull();
            await Assert.That(rounds.Migrations.Count).IsEqualTo(2);
        }
    }

    // The same of an index (096), which has the columns that it names and no constraint.
    [Test]
    public async Task An_index_that_changes_is_written_so_that_it_replays()
    {
        await Assert.That(Problems(Indexes, Own, "id: Int @primary; ")).IsEmpty();
        await Assert.That(Problems(Indexes, Shared, "id: Int @primary; ")).IsEmpty();
    }

    [Test]
    public async Task An_index_stays_right_when_its_reference_starts_or_stops_sharing()
    {
        string[] members = [Own[0], "tenant_id: Int; " + Own[0], Shared[0]];

        await Assert.That(Problems(Indexes, members, "id: Int @primary; ")).IsEmpty();
    }

    [Test]
    public async Task An_index_goes_with_the_reference_that_it_names_a_part_of()
    {
        var alone = Schema("", "id: Int @primary; seat: Int; tenant_id: Int;");

        string[] with =
        [
            .. Indexes.Select(x => Schema(x, "id: Int @primary; " + Own[0])),
            .. Indexes.Select(x => Schema(x, "id: Int @primary; " + Shared[0])),
        ];

        var problems = with.SelectMany(before => with.Select(after => (before, after)))
            .Select(x => (x.before, x.after, Problem: Problem(x.before, alone, x.after)))
            .Where(x => x.Problem is not null)
            .Select(x => $"{x.before}\n=> {x.after}\n{x.Problem}")
            .ToList();

        await Assert.That(problems).IsEmpty();
    }

    [Test]
    [Arguments("@index", "index(enrollment.id)")]
    [Arguments("index(enrollment.id)", "index(enrollment.tenant_id)")]
    [Arguments("index(enrollment.id, enrollment.tenant_id)", "@index")]
    [Arguments(
        "index(enrollment.id desc, enrollment.tenant_id)",
        "index(enrollment.id, enrollment.tenant_id desc)"
    )]
    public async Task Which_part_an_index_has_is_told(string before, string after)
    {
        var first = Schemas.Created([], [Schema(before, "id: Int @primary; " + Own[0])]);
        var second = Schemas.Created([first], [Schema(after, "id: Int @primary; " + Own[0])]);

        await Assert.That(second).Contains("remove index(name: \"sheet_");

        await Assert
            .That(second)
            .Contains("add " + (after == "@index" ? "index(enrollment)" : after));
    }

    // The names of all the parts are the whole reference in another way: the same index.
    [Test]
    public async Task An_index_over_every_part_in_order_is_that_of_the_reference()
    {
        var first = Schemas.Created([], [Schema("@index", "id: Int @primary; " + Own[0])]);

        await Assert
            .That(
                Schemas.Created(
                    [first],
                    [
                        Schema(
                            "index(enrollment.tenant_id, enrollment.id);",
                            "id: Int @primary; " + Own[0]
                        ),
                    ]
                )
            )
            .IsEmpty();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_part_that_leaves_the_key_of_a_live_reference_takes_the_index_with_it(
        bool shared
    )
    {
        string School(string key, string part)
        {
            var reference = shared
                ? $"enrollment: Enrollment by (tenant_id shared, {key});"
                : "enrollment: Enrollment;";

            return $"module school; entity Enrollment {{ tenant_id: Int; id: Int; number: Int; rules {{ primary(tenant_id, {key}) }} }} "
                + $"entity Sheet {{ code: Int @primary; tenant_id: Int; seat: Int; {reference} rules {{ index(enrollment.{part}, seat) }} }}";
        }

        foreach (var part in new[] { "number", "tenant_id" })
        {
            var rounds = new CreateRounds();

            await Assert.That(rounds.Create(Schemas.Project(School("id", "id")))).IsNull();
            await Assert.That(rounds.Create(Schemas.Project(School("number", part)))).IsNull();

            await Assert
                .That(rounds.Migrations[^1])
                .Contains("remove index(name: \"sheet_enrollment_id_seat_idx\")");

            await Assert.That(rounds.Create(Schemas.Project(School("number", part)))).IsNull();
            await Assert.That(rounds.Migrations.Count).IsEqualTo(2);
        }
    }

    // A kept entity comes back without the index over a part that left meanwhile: nothing is lost with an index.
    [Test]
    [Arguments("index(enrollment.id, seat);", "")]
    [Arguments("index(enrollment.id, seat);", "index(enrollment.number, seat);")]
    [Arguments("unique(enrollment.id, seat, where: seat > 0, name: \"one_seat\");", "")]
    public async Task A_kept_entity_comes_back_without_the_index_over_a_part_that_left(
        string was,
        string next
    )
    {
        const string enrollment =
            "entity Enrollment { tenant_id: Int; id: Int; number: Int; rules { primary(tenant_id, number) } }";

        var rules = next.Length == 0 ? "" : $" rules {{ {next} }}";

        var name = was.StartsWith("unique", System.StringComparison.Ordinal)
            ? "one_seat"
            : "sheet_enrollment_id_seat_idx";

        foreach (var shared in new[] { false, true })
        {
            string Members(string part) =>
                "code: Int @primary; tenant_id: Int; seat: Int; enrollment: Enrollment"
                + (shared ? $" by (tenant_id shared, {part});" : ";");

            string[] migrations =
            [
                "create module school; create entity Enrollment "
                    + "{ tenant_id: Int; id: Int; number: Int; rules { primary(tenant_id, id) } }; "
                    + $"create entity Sheet {{ {Members("id")} rules {{ {was} }} }}",
                "module school; keep entity Sheet",
                "module school; declare { alter entity Enrollment { remove primary(tenant_id, id); "
                    + "add primary(tenant_id, number) } } run { sql { SELECT 1 } }",
            ];

            await Assert
                .That(Schemas.Created(migrations, $"module school; {enrollment}"))
                .IsEmpty();

            string[] project =
            [
                $"module school; {enrollment} entity Sheet {{ {Members("number")}{rules} }}",
            ];

            var restored = Schemas.Created(migrations, project).Replace("todo", "sql { SELECT 1 }");

            await Assert.That(restored).Contains($"remove index(name: \"{name}\")");
            await Assert.That(Schemas.Created([.. migrations, restored], project)).IsEmpty();
        }
    }

    // The columns are the same, and the name is not: the index goes with the reference, and the project still has it.
    [Test]
    [Arguments("index(enrollment.tenant_id, seat);", "index(tenant_id, seat);")]
    [Arguments(
        "unique(enrollment.tenant_id, seat, where: seat > 0);",
        "unique(tenant_id, seat, where: seat > 0);"
    )]
    [Arguments(
        "index(enrollment.tenant_id, seat, name: \"by_seat\");",
        "index(tenant_id, seat, name: \"by_seat\");"
    )]
    public async Task An_index_that_goes_with_its_reference_is_added_under_the_name_that_stays(
        string before,
        string after
    )
    {
        var first = Schemas.Created([], [Schema(before, "id: Int @primary; " + Shared[0])]);

        string[] project = [Schema(after, "id: Int @primary; seat: Int; tenant_id: Int;")];

        var second = Schemas.Created([first], project);

        await Assert.That(second).Contains("keep enrollment");
        await Assert.That(second).Contains($"add {after[..^1]}");
        await Assert.That(second).DoesNotContain("remove index");
        await Assert.That(Schemas.Created([first, second], project)).IsEmpty();
    }

    // A reference with no column of its own is named whole, and leaves the column of a member under its index.
    [Test]
    public async Task An_index_over_a_reference_that_shares_every_part_is_added_once_the_reference_goes()
    {
        const string room = "module app; entity Room { id: Int @primary; code: String @unique } ";

        var first = Schemas.Created(
            [],
            [
                room
                    + "entity Booking { id: Int @primary; room_code: String; seat: Int; "
                    + "room: Room by (code shared with room_code); rules { index(room, seat) } }",
            ]
        );

        string[] project =
        [
            room
                + "entity Booking { id: Int @primary; room_code: String; seat: Int; rules { index(room_code, seat) } }",
        ];

        var second = Schemas.Created([first], project);

        await Assert.That(second).Contains("add index(room_code, seat)");
        await Assert.That(Schemas.Created([first, second], project)).IsEmpty();
    }

    // The reference stays and stops to name the part, under a key of one member and under one of two.
    [Test]
    [Arguments("index(student.tenant_id, seat);", "index(tenant_id, seat);")]
    [Arguments(
        "unique(student.tenant_id, seat, where: seat > 0);",
        "unique(tenant_id, seat, where: seat > 0);"
    )]
    [Arguments("unique(student.tenant_id, seat);", "unique(tenant_id, seat);")]
    [Arguments("unique(student.tenant_id);", "unique(tenant_id);")]
    public async Task What_names_a_shared_part_is_written_anew_when_its_reference_stops_sharing(
        string before,
        string after
    )
    {
        const string single =
            "module school; entity Student { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id) } } ";

        const string composite =
            "module school; entity Student { id: Int; tenant_id: Int; rules { primary(tenant_id, id) } } ";

        const string members = "entity Sheet { id: Int @primary; seat: Int; tenant_id: Int; ";

        foreach (var student in new[] { single, composite })
        {
            var shared =
                $"{student}{members}student: Student by (tenant_id shared, id); rules {{ {before} }} }}";

            var own = $"{student}{members}student: Student; rules {{ {after} }} }}";

            await Assert.That(Problem(shared, own)).IsNull();
            await Assert.That(Problem(own, shared, own)).IsNull();
        }
    }

    // The columns of a part are known at each statement, and not only where a file ends.
    [Test]
    public async Task An_index_of_the_same_file_is_removed_by_its_name_once_the_part_left()
    {
        await Assert
            .That(() =>
                Schemas.Replayed(
                    $"create module school; create entity Enrollment {Keyed}; create entity Sheet {{ {SheetMembers} rules {{ index(enrollment.id, seat) }} }}; "
                        + "declare { alter entity Enrollment { remove primary(tenant_id, id); add primary(tenant_id, number) }; "
                        + "alter entity Sheet { remove index(name: \"sheet_enrollment_id_seat_idx\") } } "
                        + "run { sql { SELECT 1 } }"
                )
            )
            .ThrowsNothing();
    }

    // Two names of one index: the one that names the part goes, and by the name that both have.
    [Test]
    [Arguments("index(enrollment.tenant_id, seat); index(tenant_id, seat)")]
    [Arguments("index(tenant_id, seat); index(enrollment.tenant_id, seat)")]
    public async Task An_index_that_shares_its_name_with_one_over_a_part_that_left_is_added_again(
        string indexes
    )
    {
        const string members =
            "code: Int @primary; tenant_id: Int; seat: Int; enrollment: Enrollment";

        string[] migrations =
        [
            $"create module school; create entity Enrollment {Keyed}; "
                + $"create entity Sheet {{ {members} by (tenant_id shared, id); rules {{ {indexes} }} }}",
            "module school; keep entity Sheet",
            "module school; declare { alter entity Enrollment { remove primary(tenant_id, id); add primary(id, number) } } "
                + "run { sql { SELECT 1 } }",
        ];

        string[] project =
        [
            $"module school; entity Enrollment {Keyed.Replace("primary(tenant_id, id)", "primary(id, number)")} "
                + $"entity Sheet {{ {members}; rules {{ index(tenant_id, seat) }} }}",
        ];

        var restored = Schemas.Created(migrations, project).Replace("todo", "sql { SELECT 1 }");

        await Assert.That(restored).Contains("remove index(name: \"sheet_tenant_id_seat_idx\")");
        await Assert.That(restored).Contains("add index(tenant_id, seat)");
        await Assert.That(Schemas.Created([.. migrations, restored], project)).IsEmpty();
    }

    // The column of another member is not what the index says of the parts.
    [Test]
    [Arguments("index(enrollment.id, seat);")]
    [Arguments("unique(enrollment.id, seat);")]
    public async Task What_names_a_part_stays_when_another_member_of_it_takes_another_column(
        string rule
    )
    {
        string Members(string column) =>
            $"id: Int @primary; seat: Int{column}; enrollment: Enrollment;";

        var first = Schemas.Created([], [Schema(rule, Members(""))]);

        string[] project = [Schema(rule, Members(" @column(\"place\")"))];

        var second = Schemas.Created([first], project);

        await Assert.That(second).Contains("alter seat: Int @column(\"place\")");
        await Assert.That(second).DoesNotContain(rule[..^1]);
        await Assert.That(second).DoesNotContain("remove");
        await Assert.That(Schemas.Created([first, second], project)).IsEmpty();
    }

    // One value for every row would meet the index, by whatever names it says that it is over the reference alone.
    [Test]
    [Arguments("unique(enrollment, where: seat > 0);")]
    [Arguments("unique(enrollment.id, where: seat > 0);")]
    [Arguments("unique(enrollment.id, enrollment.tenant_id, where: seat > 0);")]
    public async Task A_reference_that_a_partial_unique_index_is_over_is_not_filled_with_one_value(
        string rule
    )
    {
        var first = Schemas.Created(
            [],
            [Schema("", "id: Int @primary; seat: Int; tenant_id: Int;")]
        );

        var second = Schemas.Created([first], [Schema(rule, "id: Int @primary; " + Shared[0])]);

        await Assert.That(second).DoesNotContain("= todo");
    }

    // Who reads the schema after a migration sees what the replay itself holds.
    [Test]
    public async Task The_state_has_the_columns_that_an_index_holds_of_its_parts()
    {
        var state = Schemas.Replayed(
            $"create module school; create entity Enrollment {Keyed}; create entity Sheet {{ {SheetMembers} rules {{ index(enrollment.id, seat) }} }}"
        );

        var index = state.Modules.Single().Entities.Single(x => x.Name == "Sheet").Indexes.Single();

        await Assert.That(index.Members[0].HeldColumns).IsEquivalentTo(["enrollment_id"]);
    }

    // The name is that of the last rename, two references away and before the part left.
    [Test]
    public async Task An_index_over_a_part_that_is_a_reference_is_removed_by_the_name_that_a_rename_gave_it()
    {
        const string created =
            "create module school; "
            + "create entity Course { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } }; "
            + "create entity Enrollment { course: Course; year: Int; number: Int; rules { primary(course, year) } }; "
            + "create entity Sheet { code: Int @primary; seat: Int; entry: Enrollment; "
            + "rules { index(entry.course, seat) } }; ";

        const string changed =
            "alter entity Course { rename id to code }; "
            + "declare { alter entity Enrollment { remove primary(course, year); add primary(year, number) }; "
            + "alter entity Sheet { remove index(name: "
            + "\"sheet_entry_course_tenant_id_entry_course_code_seat_idx\") } } "
            + "run { sql { SELECT 1 } }";

        await Assert.That(() => Schemas.Replayed(created + changed)).ThrowsNothing();
    }

    [Test]
    [Arguments("index(enrollment.tenant_id, seat); index(tenant_id, seat);")]
    [Arguments("index(tenant_id, seat); index(enrollment.tenant_id, seat);")]
    public async Task An_index_that_is_named_in_two_ways_stays_under_the_name_that_is_left(
        string both
    )
    {
        const string one = "index(tenant_id, seat);";

        var before = Schema(both, "id: Int @primary; " + Shared[0]);
        var without = Schema(one, "id: Int @primary; seat: Int; tenant_id: Int;");
        var own = Schema(one, "id: Int @primary; tenant_id: Int; " + Own[0]);

        await Assert.That(Problem(before, without)).IsNull();
        await Assert.That(Problem(before, own)).IsNull();

        // Nothing has to be made again for a name that goes with the reference.
        var first = Schemas.Created([], [before]);

        await Assert.That(Schemas.Created([first], [without])).DoesNotContain("index(");
    }

    // Every way to name the column that a shared part has, with the reference sharing, not sharing and gone.
    [Test]
    [Arguments("index(", ");")]
    [Arguments("index(", " desc);")]
    [Arguments("unique(", ", where: seat > 0);")]
    [Arguments("unique(", ");")]
    public async Task What_names_a_shared_part_or_its_member_is_written_so_that_it_replays(
        string start,
        string end
    )
    {
        string Rule(string name) => $"{start}{name}, seat{end}";

        string[] ofMember = ["", Rule("tenant_id")];
        string[] ofPart = [.. ofMember, Rule("enrollment.tenant_id"), Rule("enrollment.id")];

        string[] ofBoth =
            start == "unique(" && end == ");"
                ? ofPart
                :
                [
                    .. ofPart,
                    Rule("tenant_id") + Rule("enrollment.tenant_id"),
                    Rule("enrollment.tenant_id") + Rule("tenant_id"),
                ];

        string[] schemas =
        [
            .. ofMember.Select(x => Schema(x, "id: Int @primary; seat: Int; tenant_id: Int;")),
            .. ofPart.Select(x => Schema(x, "id: Int @primary; tenant_id: Int; " + Own[0])),
            .. ofBoth.Select(x => Schema(x, "id: Int @primary; " + Shared[0])),
        ];

        var problems = schemas
            .SelectMany(before => schemas.Select(after => (before, after)))
            .Select(x => (x.before, x.after, Problem: Problem(x.before, x.after)))
            .Where(x => x.Problem is not null)
            .Select(x => $"{x.before}\n=> {x.after}\n{x.Problem}")
            .ToList();

        await Assert.That(problems).IsEmpty();
    }

    // An index that names no part follows the columns of its reference, and 'create' says nothing of it.
    [Test]
    public async Task An_index_that_names_no_part_is_not_written_anew_as_the_columns_of_the_key_move()
    {
        static string School(string key) =>
            "module school; entity Room { building: Int; number: Int; tenant_id: Int; "
            + $"rules {{ primary({key}) }} }} "
            + "entity Booking { id: Int @primary; tenant_id: Int; day: Int; "
            + "room: Room by (building, number, tenant_id shared); rules { index(room, day) } }";

        var rounds = new CreateRounds();

        await Assert
            .That(rounds.Create(Schemas.Project(School("building, number, tenant_id"))))
            .IsNull();

        await Assert
            .That(rounds.Create(Schemas.Project(School("building, tenant_id, number"))))
            .IsNull();

        await Assert.That(rounds.Migrations[^1]).DoesNotContain("index(");
    }

    // A shared part that moves to the front moves its member too: the index is written anew, and the file replays.
    [Test]
    public async Task An_index_that_is_written_anew_as_a_shared_part_moves_first_replays()
    {
        static string School(string key) =>
            "module school; entity Room { building: Int; number: Int; tenant_id: Int; "
            + $"rules {{ primary({key}) }} }} "
            + "entity Booking { id: Int @primary; tenant_id: Int; day: Int; "
            + "room: Room by (building, number, tenant_id shared); rules { index(room, day) } }";

        var rounds = new CreateRounds();

        await Assert
            .That(rounds.Create(Schemas.Project(School("building, number, tenant_id"))))
            .IsNull();

        await Assert
            .That(rounds.Create(Schemas.Project(School("tenant_id, building, number"))))
            .IsNull();

        await Assert.That(rounds.Migrations[^1]).Contains("remove index(name: \"booking_room_");
        await Assert.That(rounds.Migrations[^1]).Contains("add index(room, day)");
    }

    // The name of an index is that of its columns: it is removed before the key that names them changes (096).
    [Test]
    [Arguments("index(room.code, day)", "index(room.code, day)")]
    [Arguments("index(room, day)", "index(room, day desc)")]
    [Arguments(
        "index(room.code, day, name: \"by_room\")",
        "index(room.code, day, name: \"by_room\")"
    )]
    [Arguments("index(room.code, day, name: \"by_room\")", "index(room, day, name: \"by_room\")")]
    [Arguments("unique(room.code, day, where: day > 0)", "unique(room.code, day, where: day > 0)")]
    public async Task An_index_is_removed_before_the_key_that_gives_its_columns_changes(
        string before,
        string after
    )
    {
        const string booking = "entity Booking { id: Int @primary; day: Int; room: Room; rules { ";

        var room = "entity Room { code: Int @primary; tenant_id: Int; } ";

        var rekeyed =
            "entity Room { code: Int; tenant_id: Int; rules { primary(tenant_id, code) } } ";

        foreach (var isRoomFirst in new[] { true, false })
        {
            string School(string target, string rule)
            {
                var referring = booking + rule + " } } ";

                return "module school; " + (isRoomFirst ? target + referring : referring + target);
            }

            var rounds = new CreateRounds();

            await Assert.That(rounds.Create(Schemas.Project(School(room, before)))).IsNull();
            await Assert.That(rounds.Create(Schemas.Project(School(rekeyed, after)))).IsNull();
        }
    }

    // Two 'unique' that may be taken for each other are removed by their names, which are of the columns of the key (247).
    [Test]
    [Arguments(
        "tenant_id: Int; code: Int; rules { primary(tenant_id, code) }",
        "tenant_id: Int; code: Int @primary",
        "unique(room.code, day); unique(room.tenant_id, day)",
        ""
    )]
    [Arguments(
        "tenant_id: Int; code: Int; rules { primary(tenant_id, code) }",
        "tenant_id: Int; code: Int @primary",
        "unique(room.code, day); unique(room.tenant_id, day)",
        "unique(room.code, day)"
    )]
    [Arguments(
        "tenant_id: Int; code: Int; rules { primary(tenant_id, code) }",
        "tenant_id: Int; code: Int @primary",
        "unique(room.code, day); unique(room.tenant_id, day); unique(room, day)",
        "unique(room, day)"
    )]
    [Arguments(
        "tenant_id: Int; code: Int @primary",
        "tenant_id: Int; code: Int; rules { primary(tenant_id, code) }",
        "unique(room, day); unique(room.code, day, name: \"twin\")",
        ""
    )]
    [Arguments(
        "tenant_id: Int; code: Int; rules { primary(tenant_id, code) }",
        "tenant_id: Int; code: Int; rules { primary(code, tenant_id) }",
        "unique(room, day); unique(room, day, name: \"twin\")",
        "unique(room, day, name: \"twin\")"
    )]
    public async Task A_unique_with_a_twin_is_removed_before_the_key_that_gives_its_columns_changes(
        string key,
        string nextKey,
        string before,
        string after
    )
    {
        foreach (var isRoomFirst in new[] { true, false })
        {
            string School(string room, string rules)
            {
                var target = $"entity Room {{ {room} }} ";

                var referring =
                    "entity Booking { id: Int @primary; day: Int; room: Room; "
                    + (rules.Length == 0 ? "} " : $"rules {{ {rules} }} }} ");

                return "module school; " + (isRoomFirst ? target + referring : referring + target);
            }

            await Assert.That(Problem(School(key, before), School(nextKey, after))).IsNull();
        }
    }

    // The key that changes is that of the entity itself, in the block that removes them (247).
    [Test]
    [Arguments(
        "id: Int; rules { primary(tenant_id, id); RULES }",
        "id: Int @primary; rules { RULES }"
    )]
    [Arguments(
        "id: Int @primary; rules { RULES }",
        "id: Int; rules { primary(tenant_id, id); RULES }"
    )]
    [Arguments(
        "id: Int; rules { primary(tenant_id, id); RULES }",
        "id: Int; rules { primary(id, tenant_id); RULES }"
    )]
    public async Task A_unique_with_a_twin_over_a_reference_to_its_own_entity_is_removed(
        string key,
        string nextKey
    )
    {
        static string School(string written, string rules) =>
            "module school; entity Sheet { tenant_id: Int; seat: Int; parent: Sheet?; "
            + written.Replace("RULES", rules)
            + " }";

        const string twins = "unique(parent, seat); unique(parent.id, seat, name: \"twin\")";

        await Assert
            .That(Problem(School(key, twins), School(nextKey, "unique(seat, tenant_id)")))
            .IsNull();
    }

    // The reference that shares a part has the columns of another one, whose target has another key (248).
    [Test]
    [Arguments("index(room, day)", "index(room, day desc)")]
    [Arguments("index(room, day)", "")]
    [Arguments("index(room.site, day)", "index(room.site, day)")]
    [Arguments("index(room.site, day)", "index(site, day)")]
    [Arguments("unique(room, day, where: day > 0)", "unique(room, day, where: day > 1)")]
    [Arguments("unique(room, day); unique(room, day, name: \"twin\")", "")]
    public async Task What_is_over_a_shared_part_is_removed_before_the_key_of_the_other_reference_changes(
        string before,
        string after
    )
    {
        string[] entities =
        [
            "entity Site { SITE } ",
            "entity Room { id: Int @primary; site: Site; number: Int; rules { unique(site, number) } } ",
            "entity Booking { id: Int @primary; day: Int; site: Site; room: Room by (site shared, number); RULES } ",
        ];

        foreach (var isSiteFirst in new[] { true, false })
        {
            var written = string.Concat(isSiteFirst ? entities : entities.Reverse());

            string School(string site, string rules) =>
                "module school; "
                + written
                    .Replace("SITE", site)
                    .Replace("RULES", rules.Length == 0 ? "" : $"rules {{ {rules} }}");

            await Assert
                .That(
                    Problem(
                        School("code: Int @primary; zone: Int", before),
                        School("code: Int; zone: Int; rules { primary(code, zone) }", after)
                    )
                )
                .IsNull();
        }
    }

    // An external entity is declared anew before every 'declare' (248).
    [Test]
    [Arguments("index(room, day)", "index(room, day desc)")]
    [Arguments("index(room, day)", "")]
    [Arguments("index(room.code, day)", "index(room.code, day)")]
    [Arguments("unique(room, day, where: day > 0)", "unique(room, day, where: day > 1)")]
    [Arguments(
        "unique(room, day); unique(room.code, day, name: \"twin\")",
        "unique(room.code, day)"
    )]
    public async Task What_is_over_a_reference_is_removed_before_its_external_target_has_another_key(
        string before,
        string after
    )
    {
        foreach (var isRoomFirst in new[] { true, false })
        {
            foreach (var table in new[] { "", "@table(\"stay\") " })
            {
                string School(string room, string named, string rules)
                {
                    var target = $"external entity Room {{ {room} }} ";

                    var referring =
                        $"{named}entity Booking {{ id: Int @primary; day: Int; room: Room; "
                        + (rules.Length == 0 ? "} " : $"rules {{ {rules} }} }} ");

                    return "module school; "
                        + (isRoomFirst ? target + referring : referring + target);
                }

                var first = School("code: Int @primary; tenant_id: Int", "", before);

                var second = School(
                    "code: Int; tenant_id: Int; rules { primary(tenant_id, code) }",
                    table,
                    after
                );

                await Assert.That(Problem(first, second)).IsNull();
                await Assert.That(Problem(second, first)).IsNull();
            }
        }
    }

    // A reference two steps away from the external entity has other columns too (248).
    [Test]
    public async Task An_index_is_removed_before_an_external_key_two_references_away_changes()
    {
        static string School(string site, string rule) =>
            $"module school; external entity Site {{ {site} }} "
            + "entity Room { site: Site; number: Int; rules { primary(site, number) } } "
            + $"entity Booking {{ id: Int @primary; day: Int; room: Room; rules {{ {rule} }} }}";

        await Assert
            .That(
                Problem(
                    School("code: Int @primary; zone: Int", "index(room, day)"),
                    School(
                        "code: Int; zone: Int; rules { primary(code, zone) }",
                        "index(room, day desc)"
                    )
                )
            )
            .IsNull();
    }

    // The key of the target of the target changes, and with it the columns of both references (096).
    [Test]
    [Arguments("index(room.site, day)", "index(room.site, day)")]
    [Arguments("index(room, day)", "index(room, day desc)")]
    [Arguments("unique(room.site, day, where: day > 0)", "unique(room.site, day, where: day > 0)")]
    public async Task An_index_is_removed_before_a_key_two_references_away_changes(
        string before,
        string after
    )
    {
        string[] entities =
        [
            "entity Site { code: Int; zone: Int; rules { primary(KEY) } } ",
            "entity Room { site: Site; number: Int; rules { primary(site, number) } } ",
            "entity Booking { id: Int @primary; day: Int; room: Room; rules { RULE } } ",
        ];

        foreach (var isSiteFirst in new[] { true, false })
        {
            var written = string.Concat(isSiteFirst ? entities : entities.Reverse());

            string School(string key, string rule) =>
                "module school; " + written.Replace("KEY", key).Replace("RULE", rule);

            var rounds = new CreateRounds();

            await Assert
                .That(rounds.Create(Schemas.Project(School("code, zone", before))))
                .IsNull();

            await Assert.That(rounds.Create(Schemas.Project(School("zone, code", after)))).IsNull();
        }
    }

    // A part that leaves the key of its target takes the name of its index with it, at a state between two statements.
    [Test]
    [Arguments("")]
    [Arguments("rules { index(room.number, day) }")]
    public async Task An_index_is_removed_before_its_part_leaves_the_key(string after)
    {
        const string booking = "entity Booking { id: Int @primary; day: Int; room: Room; ";

        foreach (var isRoomFirst in new[] { true, false })
        {
            string School(string room, string rules)
            {
                var referring = booking + rules + " } ";

                return "module school; " + (isRoomFirst ? room + referring : referring + room);
            }

            var rounds = new CreateRounds();

            await Assert
                .That(
                    rounds.Create(
                        Schemas.Project(
                            School(
                                "entity Room { number: Int; code: Int @primary } ",
                                "rules { index(room.code, day) }"
                            )
                        )
                    )
                )
                .IsNull();

            await Assert
                .That(
                    rounds.Create(
                        Schemas.Project(
                            School("entity Room { number: Int @primary; code: Int } ", after)
                        )
                    )
                )
                .IsNull();
        }
    }

    // The same two references away: the part that leaves is a reference whose own target has another key.
    [Test]
    public async Task An_index_is_removed_before_a_part_that_is_a_reference_leaves_the_key()
    {
        string[] entities =
        [
            "entity Site { SITE } ",
            "entity Room { ROOM } ",
            "entity Booking { id: Int @primary; day: Int; room: Room; RULES } ",
        ];

        foreach (var isSiteFirst in new[] { true, false })
        {
            var written = string.Concat(isSiteFirst ? entities : entities.Reverse());

            string School(string site, string room, string rules) =>
                "module school; "
                + written.Replace("SITE", site).Replace("ROOM", room).Replace("RULES", rules);

            var rounds = new CreateRounds();

            await Assert
                .That(
                    rounds.Create(
                        Schemas.Project(
                            School(
                                "code: Int @primary; zone: Int",
                                "site: Site; number: Int; rules { primary(site, number) }",
                                "rules { index(room.site, day) }"
                            )
                        )
                    )
                )
                .IsNull();

            await Assert
                .That(
                    rounds.Create(
                        Schemas.Project(
                            School(
                                "code: Int; zone: Int; rules { primary(code, zone) }",
                                "site: Site; number: Int @primary",
                                ""
                            )
                        )
                    )
                )
                .IsNull();
        }
    }

    // 'create' guesses no rename: the old reference is kept, and its index goes with it.
    [Test]
    [Arguments("code: Int @primary; tenant_id: Int;")]
    [Arguments("code: Int; tenant_id: Int; rules { primary(tenant_id, code) }")]
    public async Task An_index_that_changes_as_its_reference_is_renamed_replays(string rekeyed)
    {
        foreach (var isRoomFirst in new[] { true, false })
        {
            string School(string room, string member, string rule)
            {
                var target = "entity Room { " + room + " } ";

                var referring =
                    "entity Booking { id: Int @primary; day: Int; "
                    + $"{member}: Room?; rules {{ {rule} }} }} ";

                return "module school; " + (isRoomFirst ? target + referring : referring + target);
            }

            var rounds = new CreateRounds();

            await Assert
                .That(
                    rounds.Create(
                        Schemas.Project(
                            School(
                                "code: Int @primary; tenant_id: Int;",
                                "room",
                                "index(room.code, day)"
                            )
                        )
                    )
                )
                .IsNull();

            await Assert
                .That(
                    rounds.Create(
                        Schemas.Project(School(rekeyed, "chamber", "index(chamber.code, day desc)"))
                    )
                )
                .IsNull();
        }
    }

    // Two declarations of one index have one name until the key grows: then each derives its own, and all of them that
    // are dropped are removed by the name that the database has.
    [Test]
    [Arguments("index(room.a, room.b, day); index(room, day)", "")]
    [Arguments("index(room, day); index(room.a, room.b, day)", "")]
    [Arguments("index(room.a, room.b, day); index(room, day)", "index(room, day)")]
    [Arguments("index(room, day); index(room.a, room.b, day)", "index(room, day)")]
    [Arguments("index(room.a, room.b, day); index(room, day)", "index(room.a, room.b, day)")]
    [Arguments("index(room, day); index(room.a, room.b, day)", "index(room.a, room.b, day)")]
    public async Task An_index_that_is_declared_twice_is_removed_as_the_key_grows(
        string before,
        string after
    )
    {
        const string booking = "entity Booking { id: Int @primary; day: Int; room: Room; ";

        foreach (var isRoomFirst in new[] { true, false })
        {
            string School(string key, string indexes)
            {
                var room = $"entity Room {{ a: Int; b: Int; c: Int; rules {{ primary({key}) }} }} ";

                var rules = indexes.Length == 0 ? "" : $"rules {{ {indexes} }} ";
                var referring = booking + rules + "} ";

                return "module school; " + (isRoomFirst ? room + referring : referring + room);
            }

            var rounds = new CreateRounds();

            await Assert.That(rounds.Create(Schemas.Project(School("a, b", before)))).IsNull();
            await Assert.That(rounds.Create(Schemas.Project(School("a, b, c", after)))).IsNull();
        }
    }

    // A part that is renamed while the entity is kept is the same part, and its index comes back.
    [Test]
    public async Task A_kept_entity_comes_back_with_the_index_over_a_part_that_was_renamed()
    {
        string[] migrations =
        [
            $"create module school; create entity Enrollment {Keyed}; create entity Sheet {{ {SheetMembers} rules {{ index(enrollment.id, seat) }} }}",
            "module school; keep entity Sheet",
            "module school; alter entity Enrollment { rename id to code }",
        ];

        string[] project =
        [
            $"module school; entity Enrollment {Keyed.Replace(" id:", " code:").Replace(", id)", ", code)")} "
                + $"entity Sheet {{ {SheetMembers} rules {{ index(enrollment.code, seat) }} }}",
        ];

        var restored = Schemas.Created(migrations, project).Replace("todo", "sql { SELECT 1 }");

        await Assert.That(restored).DoesNotContain("index(");
        await Assert.That(Schemas.Created([.. migrations, restored], project)).IsEmpty();
    }

    // The part is not in the key any more, and the kept table still has what was named after it (225).
    [Test]
    [Arguments("index(enrollment.id, seat, name: \"taken\")", "taken", "an index")]
    [Arguments("unique(enrollment.id, seat, name: \"taken\")", "taken", "a constraint")]
    [Arguments("unique(enrollment.id, seat)", "sheet_enrollment_id_seat_key", "a constraint")]
    [Arguments("index(enrollment.id, seat)", "sheet_enrollment_id_seat_idx", "an index")]
    public async Task The_name_of_what_is_over_a_part_stays_taken_while_its_table_is_kept(
        string rule,
        string name,
        string kind
    )
    {
        const string sheet = "code: Int @primary; seat: Int; enrollment: Enrollment;";

        string[] changes =
        [
            "declare { alter entity Enrollment { remove primary(tenant_id, id); "
                + "add primary(tenant_id, number) } } run { sql { SELECT 1 } }",
            "alter entity Enrollment { rename id to other }",
        ];

        foreach (var change in changes)
        {
            string[] migrations =
            [
                $"create module school; create entity Enrollment {Keyed}; "
                    + $"create entity Sheet {{ {sheet} rules {{ {rule} }} }}",
                "module school; keep entity Sheet",
                $"module school; {change}",
            ];

            var enrollment = change.StartsWith("declare", System.StringComparison.Ordinal)
                ? "entity Enrollment { tenant_id: Int; id: Int; number: Int; rules { primary(tenant_id, number) } }"
                : "entity Enrollment { tenant_id: Int; other: Int; number: Int; rules { primary(tenant_id, other) } }";

            var project =
                $"module school; {enrollment} "
                + $"entity Page {{ id: Int @primary; seat: Int @index(name: \"{name}\") }}";

            await Assert
                .That(Schemas.Created(migrations, project))
                .Contains($"\"{name}\" is the name of {kind} that `school.Sheet` keeps");
        }
    }

    // The migration that keeps the entity is the one that gave it the index.
    [Test]
    public async Task An_index_that_was_added_as_its_entity_was_kept_goes_with_the_part()
    {
        string[] migrations =
        [
            $"create module school; create entity Enrollment {Keyed}; create entity Sheet {{ {SheetMembers} }}",
            "module school; alter entity Sheet { add index(enrollment.id, seat) }; keep entity Sheet",
            Rekeyed,
        ];

        string[] project =
        [
            $"module school; entity Enrollment {Keyed.Replace(", id)", ", number)")} entity Sheet {{ {SheetMembers} }}",
        ];

        var restored = Schemas.Created(migrations, project).Replace("todo", "sql { SELECT 1 }");

        await Assert
            .That(restored)
            .Contains("remove index(name: \"sheet_enrollment_id_seat_idx\")");

        await Assert.That(Schemas.Created([.. migrations, restored], project)).IsEmpty();
    }

    // The name is made of the names that the migration has given by then.
    [Test]
    [Arguments("alter entity Sheet { rename seat to place }", "sheet_enrollment_id_place_idx")]
    [Arguments("alter entity Sheet { rename enrollment to course }", "sheet_course_id_seat_idx")]
    [Arguments("rename entity Sheet to Page", "page_enrollment_id_seat_idx")]
    public async Task An_index_over_a_part_that_left_is_removed_by_its_name_after_a_rename(
        string rename,
        string name
    )
    {
        var entity = rename.EndsWith("Page", System.StringComparison.Ordinal) ? "Page" : "Sheet";

        await Assert
            .That(() =>
                Schemas.Replayed(
                    $"create module school; create entity Enrollment {Keyed}; create entity Sheet {{ {SheetMembers} rules {{ index(enrollment.id, seat) }} }}",
                    $"module school; {rename}; declare {{ alter entity Enrollment {{ remove primary(tenant_id, id); "
                        + $"add primary(tenant_id, number) }}; alter entity {entity} {{ remove index(name: \"{name}\") }} }} "
                        + "run { sql { SELECT 1 } }"
                )
            )
            .ThrowsNothing();
    }

    // The new key of the target can be held, but it has not the part that the key of the kept entity names.
    [Test]
    [Arguments("unique(enrollment.id, seat);", "")]
    [Arguments("unique(enrollment.id, seat);", "unique(enrollment.number, seat);")]
    [Arguments("unique(enrollment.id, seat, name: \"one_seat\");", "")]
    [Arguments("unique(enrollment.id, seat); unique(enrollment.id, seat, name: \"twin\");", "")]
    [Arguments("primary(enrollment.id, seat);", "primary(enrollment.number, seat);")]
    public async Task A_kept_entity_comes_back_without_the_key_over_a_part_that_left(
        string was,
        string next
    )
    {
        const string enrollment =
            "entity Enrollment { tenant_id: Int; id: Int; number: Int; rules { primary(tenant_id, number) } }";

        var id = was.StartsWith("primary", System.StringComparison.Ordinal)
            ? ""
            : "code: Int @primary; ";

        foreach (var shared in new[] { false, true })
        {
            var oldRef = shared ? " by (tenant_id shared, id)" : "";
            var newRef = shared ? " by (tenant_id shared, number)" : "";
            var oldMembers = $"{id}tenant_id: Int; seat: Int; enrollment: Enrollment{oldRef};";
            var newMembers = $"{id}tenant_id: Int; seat: Int; enrollment: Enrollment{newRef};";
            var nextRules = string.IsNullOrEmpty(next) ? "" : $" rules {{ {next} }}";

            string[] migrations =
            [
                "create module school; create entity Enrollment "
                    + $"{{ tenant_id: Int; id: Int; number: Int; rules {{ primary(tenant_id, id) }} }}; create entity Sheet {{ {oldMembers} rules {{ {was} }} }}",
                "module school; keep entity Sheet",
                "module school; declare { alter entity Enrollment { remove primary(tenant_id, id); "
                    + "add primary(tenant_id, number) } } run { sql { SELECT 1 } }",
            ];

            await Assert
                .That(Schemas.Created(migrations, $"module school; {enrollment}"))
                .IsEmpty();

            string[] project =
            [
                $"module school; {enrollment} entity Sheet {{ {newMembers}{nextRules} }}",
            ];
            var restored = Schemas.Created(migrations, project);

            foreach (var key in was.Split(';', System.StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = key.Trim();
                var head = trimmed.Split(',')[0];

                await Assert.That(restored).Contains($"remove {head}");
            }

            var written = restored.Replace("todo", "sql { SELECT 1 }");

            await Assert.That(Schemas.Created([.. migrations, written], project)).IsEmpty();
        }
    }

    [Test]
    [Arguments(
        "entity Room { id: Int @primary; code: String @unique }",
        "entity Booking { id: Int @primary; room: Room by (code) }"
    )]
    [Arguments(
        "entity Room { code: String @unique }",
        "entity Booking { id: Int @primary; room: Room by (code) }"
    )]
    public async Task Restoring_by_unique_reference_whose_type_differs_from_target_pk_needs_no_declare(
        string room,
        string bookingWithRef
    )
    {
        const string bookingWithoutRef = "entity Booking { id: Int @primary }";
        var withRef = $"module app; {room} {bookingWithRef}";
        var withoutRef = $"module app; {room} {bookingWithoutRef}";

        var m1 = Schemas.Created([], [withRef]);
        var m2 = Schemas.Created([m1], [withoutRef]);
        var m3 = Schemas.Created([m1, m2], [withRef]);

        await Assert.That(m2).Contains("keep room");
        await Assert.That(m3).Contains("restore room: Room by (code) = todo");
        await Assert.That(m3).DoesNotContain("declare");

        var rounds = new CreateRounds();

        await Assert.That(rounds.Create(Schemas.Project(withRef))).IsNull();
        await Assert.That(rounds.Create(Schemas.Project(withoutRef))).IsNull();
        await Assert.That(rounds.Create(Schemas.Project(withRef))).IsNull();
    }

    [Test]
    [Arguments(
        "student: Student by (tenant_id shared, id);",
        "student: Student? by (tenant_id shared, id)"
    )]
    [Arguments("student: Student;", "student: Student?")]
    [Arguments("note: String(8);", "note: String(8)?")]
    public async Task A_required_member_that_is_added_is_offered_as_optional_as_it_is_declared(
        string declared,
        string offered
    )
    {
        const string student =
            "module app; entity Student { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id) } }";

        var before = $"{student} entity Booking {{ id: Int @primary; tenant_id: Int; }}";
        var after = $"{student} entity Booking {{ id: Int @primary; tenant_id: Int; {declared} }}";

        var first = Schemas.Created([], [before]);
        var second = Schemas.Created([first], [after]);

        await Assert.That(second).Contains($"or make it optional: `{offered}`.");
    }

    [Test]
    public async Task Restoring_kept_reference_as_all_shared_requires_declare()
    {
        const string room = "entity Room { id: Int @primary; code: String @unique }";
        const string withPlainRef = "entity Booking { id: Int @primary; room: Room }";
        const string withoutRef = "entity Booking { id: Int @primary }";
        const string withAllShared =
            "entity Booking { id: Int @primary; room_code: String; room: Room by (code shared with room_code) }";

        var m1 = Schemas.Created([], [$"module app; {room} {withPlainRef}"]);
        var m2 = Schemas.Created([m1], [$"module app; {room} {withoutRef}"]);
        var m3 = Schemas.Created([m1, m2], [$"module app; {room} {withAllShared}"]);

        await Assert.That(m2).Contains("keep room");
        await Assert.That(m3).Contains("declare");
    }

    [Test]
    public async Task Restoring_nested_by_reference_tracks_target_size_and_requires_declare_on_narrowing()
    {
        const string leaf20 = "entity Leaf { code: String(20) @primary }";
        const string leaf10 = "entity Leaf { code: String(10) @primary }";
        const string mid = "entity Mid { id: Int @primary; leaf: Leaf @unique }";
        const string bookingWithRef = "entity Booking { id: Int @primary; mid: Mid by (leaf) }";
        const string bookingWithoutRef = "entity Booking { id: Int @primary }";

        var m1 = Schemas.Created([], [$"module app; {leaf20} {mid} {bookingWithRef}"]);
        var m2 = Schemas.Created([m1], [$"module app; {leaf20} {mid} {bookingWithoutRef}"]);
        var m3 = Schemas.Created([m1, m2], [$"module app; {leaf10} {mid} {bookingWithRef}"]);

        await Assert.That(m2).Contains("keep mid");
        await Assert.That(m3).Contains("declare");
    }

    [Test]
    public async Task Adding_required_single_column_by_unique_on_composite_pk_target_writes_fill_and_restores_without_declare()
    {
        const string room =
            "entity Room { tenant_id: Int; id: Int; code: String @unique; rules { primary(tenant_id, id) } }";

        const string withoutRef = "entity Booking { id: Int @primary }";
        const string withRef = "entity Booking { id: Int @primary; room: Room by (code) }";

        var baseSchema = $"module app; {room} {withoutRef}";
        var refSchema = $"module app; {room} {withRef}";

        var m1 = Schemas.Created([], [baseSchema]);
        var m2 = Schemas.Created([m1], [refSchema]);
        var m2Filled = m2.Replace("= todo", "= \"A1\"");
        var m3 = Schemas.Created([m1, m2Filled], [baseSchema]);
        var m4 = Schemas.Created([m1, m2Filled, m3], [refSchema]);

        await Assert.That(m2).Contains("add room: Room by (code) = todo");
        await Assert.That(m3).Contains("keep room");
        await Assert.That(m4).Contains("restore room: Room by (code) = todo");
        await Assert.That(m4).DoesNotContain("declare");

        var rounds = new CreateRounds();

        await Assert.That(rounds.Create(Schemas.Project(baseSchema))).IsNull();
        await Assert.That(rounds.Create(Schemas.Project(refSchema))).IsNull();
        await Assert.That(rounds.Create(Schemas.Project(baseSchema))).IsNull();
        await Assert.That(rounds.Create(Schemas.Project(refSchema))).IsNull();
    }

    [Test]
    public async Task Keeping_and_restoring_shared_by_unique_on_single_pk_target_needs_no_declare()
    {
        const string room =
            "entity Room { id: Int @primary; tenant_id: Int; code: String; rules { unique(tenant_id, code) } }";

        const string withoutRef = "entity Booking { id: Int @primary; tenant_id: Int }";
        const string withRef =
            "entity Booking { id: Int @primary; tenant_id: Int; room: Room by (tenant_id shared, code) }";

        var baseSchema = $"module app; {room} {withoutRef}";
        var refSchema = $"module app; {room} {withRef}";

        var m1 = Schemas.Created([], [baseSchema]);
        var m2 = Schemas.Created([m1], [refSchema]);
        var m2Filled = m2.Replace("= todo", "= \"A1\"");
        var m3 = Schemas.Created([m1, m2Filled], [baseSchema]);
        var m4 = Schemas.Created([m1, m2Filled, m3], [refSchema]);

        await Assert.That(m2).Contains("add room: Room by (tenant_id shared, code) = todo");
        await Assert.That(m3).Contains("keep room");
        await Assert.That(m4).Contains("restore room: Room by (tenant_id shared, code) = todo");
        await Assert.That(m4).DoesNotContain("declare");

        var rounds = new CreateRounds();

        await Assert.That(rounds.Create(Schemas.Project(baseSchema))).IsNull();
        await Assert.That(rounds.Create(Schemas.Project(refSchema))).IsNull();
        await Assert.That(rounds.Create(Schemas.Project(baseSchema))).IsNull();
        await Assert.That(rounds.Create(Schemas.Project(refSchema))).IsNull();
    }

    [Test]
    public async Task Toggling_shared_part_on_single_pk_target_alters_and_restores_without_declare()
    {
        const string student =
            "entity Student { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id) } }";

        const string plain =
            "entity Enrollment { id: Int @primary; tenant_id: Int; student: Student }";

        const string shared =
            "entity Enrollment { id: Int @primary; tenant_id: Int; student: Student by (tenant_id shared, id) }";

        const string withoutRef = "entity Enrollment { id: Int @primary; tenant_id: Int }";

        var plainSchema = $"module school; {student} {plain}";
        var sharedSchema = $"module school; {student} {shared}";
        var withoutSchema = $"module school; {student} {withoutRef}";

        // Altering plain <-> shared on single-PK target with unique(tenant_id, id) needs no declare.
        var m1 = Schemas.Created([], [plainSchema]);
        var m2 = Schemas.Created([m1], [sharedSchema]);
        var m3 = Schemas.Created([m1, m2], [plainSchema]);

        await Assert.That(m2).Contains("alter student: Student by (tenant_id shared, id)");
        await Assert.That(m2).DoesNotContain("declare");
        await Assert.That(m3).Contains("alter student: Student");
        await Assert.That(m3).DoesNotContain("declare");

        // Keep plain -> restore shared, and keep shared -> restore plain, both need no declare.
        var keptPlain = Schemas.Created([m1], [withoutSchema]);
        var restoredAsShared = Schemas.Created([m1, keptPlain], [sharedSchema]);

        await Assert
            .That(restoredAsShared)
            .Contains("restore student: Student by (tenant_id shared, id) = todo");

        await Assert.That(restoredAsShared).DoesNotContain("declare");

        var keptShared = Schemas.Created([m1, m2], [withoutSchema]);
        var restoredAsPlain = Schemas.Created([m1, m2, keptShared], [plainSchema]);

        await Assert.That(restoredAsPlain).Contains("restore student: Student = todo");
        await Assert.That(restoredAsPlain).DoesNotContain("declare");

        var rounds = new CreateRounds();

        await Assert.That(rounds.Create(Schemas.Project(plainSchema))).IsNull();
        await Assert.That(rounds.Create(Schemas.Project(sharedSchema))).IsNull();
        await Assert.That(rounds.Create(Schemas.Project(plainSchema))).IsNull();
        await Assert.That(rounds.Create(Schemas.Project(withoutSchema))).IsNull();
        await Assert.That(rounds.Create(Schemas.Project(sharedSchema))).IsNull();
        await Assert.That(rounds.Create(Schemas.Project(withoutSchema))).IsNull();
        await Assert.That(rounds.Create(Schemas.Project(plainSchema))).IsNull();
    }

    private static List<string> Problems(string[] keys, string[] members, string id)
    {
        var schemas = keys.SelectMany(x => members.Select(y => Schema(x, id + y))).ToList();

        return
        [
            .. schemas.SelectMany(before =>
                schemas
                    .Select(after => (after, Problem: Problem(before, after)))
                    .Where(x => x.Problem is not null)
                    .Select(x => $"{before}\n=> {x.after}\n{x.Problem}")
            ),
        ];
    }

    private static string? Problem(params string[] schemas)
    {
        var rounds = new CreateRounds();

        return schemas
            .Select(x => rounds.Create(Schemas.Project(x)))
            .FirstOrDefault(x => x is not null);
    }

    private static string Schema(string key, string members)
    {
        if (key.StartsWith('@'))
        {
            var annotated = members.EndsWith(';') ? $"{members[..^1]} {key};" : $"{members} {key};";

            return "module school; entity Enrollment { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } } "
                + $"entity Sheet {{ {annotated} }}";
        }

        var rules = string.IsNullOrEmpty(key) ? string.Empty : $" rules {{ {key} }}";

        return "module school; entity Enrollment { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } } "
            + $"entity Sheet {{ {members}{rules} }}";
    }
}
