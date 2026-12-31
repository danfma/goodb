using Microsoft.CodeAnalysis;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A key says every column it has (040): a reference that shares parts puts all of them in a key that names it, which is a
/// warning when the key does not name one, and <c>reference.part</c> names the column of one part alone.
/// </summary>
public sealed class KeyPartNameTests
{
    private const string Enrollment = """
        module school

        entity Enrollment { id: Uuid; tenant_id: Uuid; student_id: Uuid; rules { unique(tenant_id, id, student_id); primary(tenant_id, id) } }

        """;

    private const string Members = """
        id: Uuid @primary;
        tenant_id: Uuid;
        student_id: Uuid;
        sheet_date: Date;
        enrollment: Enrollment by (tenant_id shared, id, student_id shared);
        """;

    [Test]
    public async Task A_shared_member_that_the_key_does_not_name_is_a_warning()
    {
        var result = Run(Sheet("unique(tenant_id, enrollment, sheet_date);"));

        var warning = result.Diagnostics.Single();

        await Assert.That(warning.Id).IsEqualTo("ORM345");
        await Assert.That(warning.Severity).IsEqualTo(DiagnosticSeverity.Warning);

        await Assert
            .That(warning.GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .IsEqualTo(
                "'unique' of 'Sheet' names 'enrollment', which brings the column 'student_id' that it does not name: "
                    + "name 'student_id' too, or write 'enrollment.id' in place of 'enrollment' for a key without 'student_id'"
            );
    }

    [Test]
    public async Task A_key_that_names_the_reference_has_the_columns_that_it_had()
    {
        var sources = GeneratedOutput.Sources(
            Run(Sheet("unique(tenant_id, enrollment, sheet_date);"))
        );

        await Assert
            .That(sources)
            .Contains("(\"tenant_id\", \"enrollment_id\", \"student_id\", \"sheet_date\")");
    }

    [Test]
    [Arguments("@unique")]
    [Arguments("primary(enrollment, sheet_date);")]
    public async Task The_columns_of_a_reference_are_not_dropped_for_it(string key)
    {
        var members = key.StartsWith("primary", System.StringComparison.Ordinal)
            ? Members.Replace("id: Uuid @primary;", "id: Uuid;")
            : Members;

        var result = Run(Sheet(key, members));

        await Assert.That(GeneratedOutput.Ids(result)).Contains("ORM345");
        await Assert
            .That(GeneratedOutput.Sources(result))
            .Contains("(\"tenant_id\", \"enrollment_id\", \"student_id\"");
    }

    [Test]
    [Arguments(
        "unique(tenant_id, enrollment.id, sheet_date);",
        "(\"tenant_id\", \"enrollment_id\", \"sheet_date\")"
    )]
    [Arguments("unique(enrollment.id);", "UNIQUE (\"enrollment_id\")")]
    [Arguments("unique(enrollment.tenant_id, sheet_date);", "(\"tenant_id\", \"sheet_date\")")]
    [Arguments(
        "unique(student_id, tenant_id, enrollment, sheet_date);",
        "(\"student_id\", \"tenant_id\", \"enrollment_id\", \"sheet_date\")"
    )]
    public async Task A_key_that_says_its_columns_has_those(string key, string columns)
    {
        var result = Run(Sheet(key));

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(GeneratedOutput.Sources(result)).Contains(columns);
    }

    [Test]
    [Arguments("unique(tenant_id, enrollment.sheet_date);", "enrollment.sheet_date")]
    [Arguments("unique(tenant_id, enrollment.id.value);", "enrollment.id.value")]
    [Arguments("unique(tenant_id, tenant_id.id);", "tenant_id.id")]
    [Arguments("unique(tenant_id, nothing.id);", "nothing.id")]
    public async Task A_part_that_the_reference_does_not_have_is_an_error(string key, string named)
    {
        var result = Run(Sheet(key));

        await Assert.That(GeneratedOutput.Ids(result)).Contains("ORM031");
        await Assert
            .That(GeneratedOutput.Messages(result).Where(x => x.Contains(named)))
            .IsNotEmpty();
    }

    [Test]
    public async Task A_part_of_a_reference_that_shares_nothing_is_its_column()
    {
        var result = Run(
            "module school; entity Writer { id: Int @primary } "
                + "entity Note { id: Int @primary; writer: Writer; day: Date; rules { unique(writer.id, day) } }"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(GeneratedOutput.Sources(result)).Contains("(\"writer_id\", \"day\")");
    }

    [Test]
    public async Task A_primary_key_of_parts_is_what_is_referred_to()
    {
        var result = Run(
            Enrollment
                + "entity Sheet { "
                + Members.Replace("id: Uuid @primary;", "note: String;")
                + " rules { primary(tenant_id, enrollment.id, sheet_date); } } entity Line { id: Uuid @primary; sheet: Sheet; }"
        );

        var sources = GeneratedOutput.Sources(result);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert
            .That(sources)
            .Contains(
                "record struct SheetKey(global::System.Guid TenantId, global::System.Guid EnrollmentId, "
                    + "global::System.DateOnly SheetDate)"
            );
        await Assert
            .That(sources)
            .Contains("PRIMARY KEY (\"tenant_id\", \"enrollment_id\", \"sheet_date\")");
        await Assert.That(sources).DoesNotContain("sheet_student_id");
    }

    [Test]
    [Arguments("s.tenant_id, s.enrollment.id, s.sheet_date", true)]
    [Arguments("s.tenant_id, s.enrollment, s.sheet_date", false)]
    [Arguments("s.tenant_id, s.enrollment.sheet_date", false)]
    [Arguments("s.tenant_id, s.enrollment.id.value, s.sheet_date", false)]
    public async Task A_conflict_is_on_the_columns_of_a_key(string target, bool isKey)
    {
        var result = Run(
            Sheet("unique(tenant_id, enrollment.id, sheet_date);")
                + $" mutation m(i: Uuid, e: Enrollment, t: Uuid, u: Uuid, d: Date) {{ insert Sheet s matched by {target} "
                + "{ s.id = i; s.tenant_id = t; s.student_id = u; s.sheet_date = d; s.enrollment = e } "
                + "else discard }"
        );

        await Assert.That(result.Diagnostics.IsEmpty).IsEqualTo(isKey);

        if (isKey)
        {
            await Assert
                .That(GeneratedOutput.Sources(result))
                .Contains("ON CONFLICT (\"tenant_id\", \"enrollment_id\", \"sheet_date\")");
        }
    }

    [Test]
    [Arguments("unique(tenant_id, enrollment.tenant_id);", "tenant_id")]
    [Arguments("unique(enrollment.student_id, student_id);", "student_id")]
    [Arguments("primary(tenant_id, enrollment.tenant_id);", "tenant_id")]
    [Arguments("unique(enrollment.id, enrollment);", "enrollment")]
    public async Task One_column_is_not_named_twice_by_two_names(string key, string repeated)
    {
        var members = key.StartsWith("primary", System.StringComparison.Ordinal)
            ? Members.Replace("id: Uuid @primary;", "id: Uuid;")
            : Members;

        var result = Run(Sheet(key, members));

        await Assert
            .That(
                result.Diagnostics.Select(x =>
                    x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)
                )
            )
            .Contains(x => x.Contains($"'{repeated}' is named more than once"));
    }

    // 'grade.enrollment' is the whole of 'enrollment', which holds that part.
    [Test]
    [Arguments("unique(grade.enrollment, enrollment.id);", true)]
    [Arguments("unique(enrollment.id, grade.enrollment);", true)]
    [Arguments("unique(grade.enrollment, grade.number);", false)]
    public async Task A_part_held_by_a_whole_reference_has_its_columns(string key, bool isTwice)
    {
        var result = Run(
            "module school; entity Enrollment { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } } "
                + "entity Grade { enrollment: Enrollment; number: Int; rules { primary(enrollment, number) } } "
                + $"entity Note {{ id: Int @primary; enrollment: Enrollment; grade: Grade by (enrollment shared, number); rules {{ {key} }} }}"
        );

        var said = result.Diagnostics.Select(x =>
            x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)
        );

        await Assert
            .That(said.Any(x => x.Contains("'enrollment' is named more than once")))
            .IsEqualTo(isTwice);
    }

    // One that the part shares is of the member that holds it, which the key names for itself.
    [Test]
    [Arguments("unique(grade.enrollment);", "UNIQUE (\"grade_enrollment_id\")")]
    [Arguments(
        "unique(grade.tenant_id, grade.enrollment);",
        "UNIQUE (\"grade_tenant_id\", \"grade_enrollment_id\")"
    )]
    public async Task A_part_that_is_a_reference_has_the_columns_of_its_own(
        string key,
        string constraint
    )
    {
        var result = Run(
            "module school; entity Enrollment { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } } "
                + "entity Grade { tenant_id: Int; number: Int; "
                + "enrollment: Enrollment by (tenant_id shared, id); rules { primary(tenant_id, enrollment, number) } } "
                + $"entity Note {{ id: Int @primary; grade: Grade; rules {{ {key} }} }}"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(GeneratedOutput.Sources(result)).Contains(constraint);
    }

    // The function gives another value at each insert, by whichever name the target has the column.
    [Test]
    [Arguments("s.code")]
    [Arguments("s.enrollment.id")]
    public async Task A_conflict_over_a_key_that_a_function_fills_is_refused_by_the_name_of_a_part(
        string target
    )
    {
        var result = Run(
            "module m; function next(): Int = postgres::\"public.next\", sqlite::\"next\"; "
                + "entity Enrollment { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } } "
                + "entity Sheet { code: Int @primary @default(next()); marks: Int; enrollment: Enrollment by (tenant_id, id shared with code) } "
                + $"mutation save(tenant: Enrollment, marks: Int) {{ insert Sheet s matched by {target} {{ s.enrollment = tenant; s.marks = marks }} "
                + "else update { s.marks = marks } }"
        );

        await Assert.That(GeneratedOutput.Ids(result)).Contains("ORM526");
    }

    // Both parts lead to the tenant, which is that of the member that holds it in the target, in any order.
    [Test]
    [Arguments("tenant_id shared, school shared, id")]
    [Arguments("school shared, tenant_id shared, id")]
    [Arguments("school shared, id")]
    public async Task The_order_of_the_shared_parts_does_not_say_which_one_a_column_is(string parts)
    {
        string Sources(string key) =>
            GeneratedOutput.Sources(
                Run(
                    "module m; entity School { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } } "
                        + "entity Student { tenant_id: Int; id: Int; "
                        + "school: School by (tenant_id shared, id); rules { unique(tenant_id, school, id); unique(school, id); primary(tenant_id, id) } } "
                        + $"entity Seat {{ id: Int @primary; row: Int; tenant_id: Int; "
                        + $"school: School by (tenant_id shared, id); s: Student by ({parts}); rules {{ {key} }} }}"
                )
            );

        await Assert
            .That(Sources("unique(s.tenant_id, row);"))
            .Contains("UNIQUE (\"tenant_id\", \"row\")");
        await Assert
            .That(Sources("unique(s.school, row);"))
            .Contains("UNIQUE (\"school_id\", \"row\")");
    }

    // The column of the part and no other (096); that of a shared one is the column of the member that holds it.
    [Test]
    [Arguments(
        "index(enrollment.id);",
        "CREATE INDEX IF NOT EXISTS \"sheet_enrollment_id_idx\" ON \"school\".\"sheet\" (\"enrollment_id\")"
    )]
    [Arguments(
        "index(sheet_date, enrollment.id desc);",
        "\"sheet_sheet_date_enrollment_id_idx\" ON \"school\".\"sheet\" (\"sheet_date\", \"enrollment_id\" DESC)"
    )]
    [Arguments(
        "index(enrollment.student_id, sheet_date);",
        "\"sheet_student_id_sheet_date_idx\" ON \"school\".\"sheet\" (\"student_id\", \"sheet_date\")"
    )]
    [Arguments(
        "index(enrollment.id, enrollment);",
        "ON \"school\".\"sheet\" (\"enrollment_id\", \"tenant_id\", \"student_id\")"
    )]
    [Arguments(
        "postgres::index(enrollment.id, using: \"hash\");",
        "ON \"school\".\"sheet\" USING hash (\"enrollment_id\")"
    )]
    [Arguments(
        "unique(tenant_id, enrollment.id, where: sheet_date is null);",
        "CREATE UNIQUE INDEX IF NOT EXISTS \"sheet_tenant_id_enrollment_id_key\" ON \"school\".\"sheet\" (\"tenant_id\", \"enrollment_id\") WHERE"
    )]
    public async Task An_index_takes_a_part_of_a_reference(string index, string statement)
    {
        var result = Run(Sheet(index));

        await Assert.That(result.Diagnostics.Select(x => x.ToString())).IsEmpty();
        await Assert.That(GeneratedOutput.Sources(result)).Contains(statement);
    }

    [Test]
    [Arguments("index(enrollment.missing);", "ORM031", "enrollment.missing")]
    [Arguments("index(enrollment.id.id);", "ORM031", "enrollment.id.id")]
    [Arguments("index(sheet_date.year);", "ORM031", "sheet_date.year")]
    [Arguments("unique(enrollment.missing, where: id == id);", "ORM031", "enrollment.missing")]
    [Arguments("index(enrollment, enrollment.id);", "ORM508", "leave 'enrollment.id' out")]
    [Arguments(
        "index(tenant_id, enrollment.tenant_id);",
        "ORM508",
        "already brought by 'tenant_id'"
    )]
    [Arguments("index(enrollment.id, enrollment.id);", "ORM508", "named twice")]
    [Arguments(
        "postgres::index(sheet_date, include: \"enrollment.id\");",
        "ORM109",
        "takes a member"
    )]
    [Arguments(
        "postgres::index(sheet_date, include: enrollment.id);",
        "ORM510",
        "'include:' takes whole members"
    )]
    [Arguments(
        "postgres::index(sheet_date, include: (tenant_id, enrollment.id));",
        "ORM510",
        "'include:' takes whole members"
    )]
    [Arguments(
        "postgres::index(sheet_date, include: (enrollment.id.id));",
        "ORM510",
        "'include:' takes whole members"
    )]
    [Arguments(
        "postgres::index(enrollment.id, tenant_id, using: \"hash\");",
        "ORM510",
        "one column"
    )]
    public async Task An_index_of_a_part_that_names_nothing_new_is_refused(
        string index,
        string id,
        string message
    )
    {
        var result = Run(Sheet(index));

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo([id]);
        await Assert.That(GeneratedOutput.Messages(result)).Contains(x => x.Contains(message));
    }

    // A part that is a composite reference has its columns, and the direction is of each.
    [Test]
    public async Task An_index_takes_a_part_that_is_a_reference_of_several_columns()
    {
        var result = Run(
            "module m; entity School { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } } "
                + "entity Student { school: School; id: Int; rules { primary(school, id) } } "
                + "entity Seat { id: Int @primary; student: Student; rules { index(student.school desc, student.id) } }"
        );

        await Assert.That(result.Diagnostics.Select(x => x.ToString())).IsEmpty();

        await Assert
            .That(GeneratedOutput.Sources(result))
            .Contains(
                "(\"student_school_tenant_id\" DESC, \"student_school_id\" DESC, \"student_id\")"
            );
    }

    // By other names than those of the index it is still the index: a row that met it is told from the rows that did not.
    [Test]
    public async Task The_rows_that_an_index_of_a_part_discards_are_found_by_its_columns()
    {
        string Placed(string target) =>
            GeneratedOutput.Sources(
                Run(
                    "module m; entity Room { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } } "
                        + "entity Seating { id: Int @primary; tenant_id: Int; day: Int; is_cancelled: Bool; "
                        + "room: Room by (tenant_id shared, id); "
                        + "rules { unique(tenant_id, room.id, day, where: is_cancelled == false) } } "
                        + "record NewSeating { id: Int; day: Int; is_cancelled: Bool; room: Room } "
                        + "mutation place(tenant: Int, seatings: List<NewSeating>) { "
                        + $"insert Seating s from item in seatings matched by {target} "
                        + "{ s.id = item.id; s.tenant_id = tenant; s.day = item.day; s.room = item.room; s.is_cancelled = item.is_cancelled } "
                        + "else discard returning s order by item }"
                )
            );

        var byMember = Placed("s.tenant_id, s.room.id, s.day");

        await Assert.That(byMember).Contains("ON CONFLICT (\"tenant_id\", \"room_id\", \"day\")");
        await Assert.That(Placed("s.room.tenant_id, s.room.id, s.day")).IsEqualTo(byMember);
    }

    // The unique that ORM352 asks for, once it is written, is taken.
    [Test]
    public async Task What_is_asked_for_names_no_column_twice()
    {
        const string asked = "unique(tenant_id, student_id, enrollment.id)";

        string School(string unique) =>
            "module school; entity Enrollment { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } } "
            + "entity Grade { tenant_id: Int; "
            + $"student_id: Int; enrollment: Enrollment by (tenant_id shared, id); rules {{ primary(enrollment.id, enrollment.tenant_id); {(string.IsNullOrEmpty(unique) ? "" : unique + ";")} }} }} "
            + "entity Note { id: Int @primary; tenant_id: Int; student_id: Int; "
            + "grade: Grade by (tenant_id shared, student_id shared, enrollment.id, enrollment.tenant_id) }";

        var said = Run(School(""))
            .Diagnostics.Select(x =>
                x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)
            );

        await Assert.That(said).Contains(x => x.Contains(asked));
        await Assert.That(Run(School(asked)).Diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_key_that_a_trait_gives_is_told_of_once()
    {
        var result = Run(
            Enrollment
                + "trait Enrolled { tenant_id: Uuid; "
                + "enrollment: Enrollment by (tenant_id shared, id) @unique } "
                + "entity Grade extending Enrolled { id: Uuid @primary } "
                + "entity Remark extending Enrolled { id: Uuid @primary }"
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM345"]);
    }

    // Found by its columns, so the shared one goes by either name (096).
    [Test]
    [Arguments("s.tenant_id, s.enrollment.id", null)]
    [Arguments("s.enrollment.tenant_id, s.enrollment.id", null)]
    [Arguments("s.enrollment", "ORM090")]
    public async Task A_conflict_finds_a_partial_unique_index_over_a_part(string target, string? id)
    {
        var result = Run(
            Sheet("unique(tenant_id, enrollment.id, where: id == tenant_id);")
                + " mutation put(id: Uuid, t: Uuid, st: Uuid, day: Date, en: Enrollment) { "
                + $"insert Sheet s matched by {target} {{ s.id = id; s.tenant_id = t; s.student_id = st; "
                + "s.sheet_date = day; s.enrollment = en } else discard }"
        );

        await Assert
            .That(GeneratedOutput.Ids(result))
            .IsEquivalentTo(id is null ? [] : new[] { id });

        if (id is null)
        {
            await Assert
                .That(GeneratedOutput.Sources(result))
                .Contains("ON CONFLICT (\"tenant_id\", \"enrollment_id\") WHERE");
        }
    }

    [Test]
    public async Task The_unique_that_a_reference_asks_for_is_one_that_is_taken()
    {
        const string Added = "unique(enrollment, tenant_id)";

        static string School(string extra) =>
            Enrollment
            + $"entity Grade {{ tenant_id: Uuid; enrollment: Enrollment; rules {{ primary(tenant_id, enrollment.id); {extra} }} }} "
            + "entity Remark { id: Uuid @primary; enrollment: Enrollment; grade: Grade by (enrollment shared, tenant_id, enrollment.id) }";

        var asked = Run(School(""));

        await Assert.That(GeneratedOutput.Ids(asked)).IsEquivalentTo(["ORM352"]);
        await Assert
            .That(GeneratedOutput.Messages(asked).Single())
            .Contains($"add {Added} to 'Grade'");
        await Assert.That(Run(School($"{Added};")).Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("primary(id, tenant_id);")]
    [Arguments("primary(id, enrollment.tenant_id);")]
    [Arguments("primary(id, enrollment);")]
    public async Task A_member_that_the_key_names_as_a_part_has_no_default_as_any_of_a_key(
        string key
    )
    {
        var members = Members
            .Replace("id: Uuid @primary;", "id: Uuid;")
            .Replace(
                "\ntenant_id: Uuid;",
                "\ntenant_id: Uuid @default(\"5b0c6f0e-7f0c-4a58-9d3e-0d4f3f0d8a11\");"
            );

        await Assert.That(GeneratedOutput.Ids(Run(Sheet(key, members)))).Contains("ORM156");
    }

    [Test]
    public async Task Two_parts_of_one_reference_are_a_key_of_several_for_a_table_of_a_collection()
    {
        var result = Run(
            Enrollment
                + ""
                + "entity Grade { enrollment: Enrollment; tags: Set<String>(table: \"grade_tags\", owner: \"grade\"); rules { primary(enrollment.id, enrollment.tenant_id) } }"
        );

        await Assert
            .That(GeneratedOutput.Messages(result))
            .Contains(x => x.Contains("the key of 'Grade' is several"));
    }

    // The type of the key is generated for the two columns, which one member alone holds.
    [Test]
    public async Task A_key_of_parts_of_one_reference_has_the_names_of_a_composite_key()
    {
        const string Grade = """
            module school

            entity Course { key: Uuid; seat: Uuid; rules { primary(key, seat) } }

            entity Grade { grade: Course; rules { primary(grade.key, grade.seat) } }
            """;

        var errors = Run(Grade)
            .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)
            .Select(x => x.GetMessage(System.Globalization.CultureInfo.InvariantCulture));

        await Assert.That(errors).Contains(x => x.Contains("GradeKey"));
    }

    [Test]
    public async Task A_transitively_shared_part_cannot_be_named_twice_nor_take_a_key_default()
    {
        const string duplicate = """
            module school

            entity School { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } }

            entity Student {
              tenant_id: Int
              id: Int
              school: School by (tenant_id shared, id)

              rules {
                unique(tenant_id, school, id)
                primary(tenant_id, id)
              }
            }

            entity Seat {
              id: Int @primary
              tenant_id: Int
              school: School by (tenant_id shared, id)
              student: Student by (tenant_id, school shared, id)

              rules {
                unique(tenant_id, student.tenant_id)
              }
            }
            """;

        await Assert.That(GeneratedOutput.Ids(Run(duplicate))).Contains("ORM036");

        const string withDefault = """
            module school

            entity School { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } }

            entity Student {
              tenant_id: Int
              id: Int
              school: School by (tenant_id shared, id)

              rules {
                unique(tenant_id, school, id)
                primary(tenant_id, id)
              }
            }

            entity Seat {
              id: Int
              tenant_id: Int @default(1)
              school: School by (tenant_id shared, id)
              student: Student by (tenant_id, school shared, id)

              rules {
                primary(student.tenant_id, id)
              }
            }
            """;

        await Assert.That(GeneratedOutput.Ids(Run(withDefault))).Contains("ORM156");
    }

    private static string Sheet(string key, string members = Members)
    {
        if (key == "@unique")
        {
            var annotated = members.Replace(
                "enrollment: Enrollment by (tenant_id shared, id, student_id shared);",
                "enrollment: Enrollment by (tenant_id shared, id, student_id shared) @unique;"
            );

            return $"{Enrollment}entity Sheet {{ {annotated} }}";
        }

        var rules = string.IsNullOrWhiteSpace(key) ? "" : $" rules {{ {key} }}";

        return $"{Enrollment}entity Sheet {{ {members}{rules} }}";
    }

    private static GeneratorDriverRunResult Run(string goql) => GeneratedOutput.Run(goql);
}
