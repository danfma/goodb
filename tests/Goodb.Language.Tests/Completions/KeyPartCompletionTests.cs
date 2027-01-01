using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Where a key is written, the <c>reference.part</c> that names one part of a reference is offered (040).</summary>
public sealed class KeyPartCompletionTests
{
    private const string School = """
        module school

        entity Enrollment { id: Uuid; tenant_id: Uuid; student_id: Uuid; rules { unique(tenant_id, id, student_id); primary(tenant_id, id) } }

        """;

    private const string CompositeYear = """
        module school

        entity Year { tenant_id: Uuid; id: Uuid; rules { primary(tenant_id, id) } }
        entity Classroom { id: Uuid @primary; year: Year; rules { unique(year, id) } }

        """;

    [Test]
    public async Task A_key_is_offered_the_part_of_a_reference_that_shares()
    {
        var labels = Asked.Labels(SheetWithRule("unique(tenant_id, |);"));

        await Assert.That(labels).Contains("enrollment");
        await Assert.That(labels).Contains("enrollment.id");
        await Assert.That(labels).DoesNotContain("enrollment.tenant_id");
    }

    [Test]
    public async Task A_conflict_is_offered_the_part_that_a_key_names()
    {
        var labels = Asked.Labels(
            SheetWithRule("unique(tenant_id, enrollment.id, sheet_date);")
                + "\nmutation m(t: Uuid) { insert Sheet s matched by s.tenant_id, | { s.tenant_id = t } else discard }"
        );

        await Assert.That(labels).Contains("s.enrollment.id");
        await Assert.That(labels).DoesNotContain("s.enrollment");
    }

    [Test]
    [Arguments("index(|);")]
    [Arguments("index(sheet_date desc, |);")]
    [Arguments("postgres::index(|, using: \"btree\");")]
    public async Task An_index_is_offered_the_part_of_a_reference_that_shares(string rule)
    {
        var labels = Asked.Labels(SheetWithRule(rule));

        await Assert.That(labels).Contains("enrollment");
        await Assert.That(labels).Contains("enrollment.id");
        await Assert.That(labels).DoesNotContain("enrollment.tenant_id");
    }

    [Test]
    [Arguments("postgres::index(sheet_date, include: |);")]
    [Arguments("postgres::policy(|);")]
    public async Task What_an_index_takes_beside_its_members_is_offered_no_part(string rule)
    {
        await Assert.That(Asked.Labels(SheetWithRule(rule))).DoesNotContain("enrollment.id");
    }

    // A reference that shares brings 'tenant_id' too, and an index takes no column twice (063).
    [Test]
    [Arguments("postgres::index(enrollment, include: (|));")]
    [Arguments("postgres::index(enrollment, include: (|sheet_date));")]
    [Arguments("postgres::index(sheet_date, include: (enrollment, |));")]
    [Arguments("index(enrollment, |);")]
    public async Task An_index_is_not_offered_a_member_whose_column_it_has(string rule)
    {
        var labels = Asked.Labels(SheetWithRule(rule));

        await Assert.That(labels).Contains("id");
        await Assert.That(labels).DoesNotContain("tenant_id");
    }

    [Test]
    [Arguments("postgres::index(tenant_id, include: (|));", "enrollment")]
    [Arguments("index(tenant_id, |);", "enrollment")]
    [Arguments("index(|, enrollment);", "tenant_id")]
    public async Task An_index_is_offered_a_member_that_adds_a_column(string rule, string expected)
    {
        await Assert.That(Asked.Labels(SheetWithRule(rule))).Contains(expected);
    }

    [Test]
    public async Task A_conflict_is_offered_the_part_that_a_partial_unique_names()
    {
        var labels = Asked.Labels(
            SheetWithRule("unique(tenant_id, enrollment.id, where: id == id);")
                + "\nmutation m(t: Uuid) { insert Sheet s matched by s.tenant_id, | { s.tenant_id = t } else discard }"
        );

        await Assert.That(labels).Contains("s.enrollment.id");
        await Assert.That(labels).DoesNotContain("s.enrollment");
    }

    [Test]
    [Arguments("check(|);")]
    [Arguments("index(sheet_date, where: |);")]
    [Arguments("unique(tenant_id, where: |);")]
    public async Task A_condition_of_a_check_and_of_an_index_is_offered_the_part_of_a_reference(
        string rule
    )
    {
        var labels = Asked.Labels(SheetWithRule(rule));

        await Assert.That(labels).Contains("enrollment.id");
        await Assert.That(labels).DoesNotContain("enrollment.tenant_id");
    }

    [Test]
    public async Task A_condition_is_not_offered_a_part_of_two_steps()
    {
        const string graded = """
            module school

            entity Course { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } }
            entity Grade { tenant_id: Int; course: Course by (tenant_id shared, id); rules { primary(tenant_id, course.id) } }

            entity Remark {
              id: Int @primary
              tenant_id: Int
              grade: Grade by (tenant_id shared, course.id)

              rules {
                check(|)
              }
            }
            """;

        await Assert.That(Asked.Labels(graded)).DoesNotContain("grade.course.id");
    }

    [Test]
    public async Task A_transitively_shared_part_is_not_offered_as_an_own_part_of_a_reference()
    {
        const string transitive = """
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
              student: Student by (school shared, id)

              rules {
                unique(tenant_id, |)
              }
            }
            """;

        var labels = Asked.Labels(transitive);

        await Assert.That(labels).Contains("student.id");
        await Assert.That(labels).DoesNotContain("student.tenant_id");
    }

    [Test]
    public async Task A_reference_without_a_valid_keyed_target_offers_no_synthetic_part()
    {
        const string broken = """
            module school

            entity Keyless { code: String }

            entity Seat {
              id: Int @primary
              tenant_id: Int
              missing: Missing by (tenant_id shared, id)
              keyless: Keyless by (code shared)

              rules {
                unique(tenant_id, |)
              }
            }
            """;

        var labels = Asked.Labels(broken);

        await Assert.That(labels).DoesNotContain("missing.id");
        await Assert.That(labels).DoesNotContain("keyless.id");
    }

    [Test]
    public async Task Refused_reference_offers_no_part_to_assign()
    {
        const string broken = """
            module school

            entity Seat {
              row: Int
              col: Int

              rules {
                primary(row, col)
              }
            }

            entity Booking {
              id: Uuid @primary
              seat: Seat by (missing, col)
            }

            mutation m(id: Uuid) { update Booking b where b.id == id set { b.seat.| = 1 } }
            """;

        await Assert.That(Asked.Labels(broken)).IsEmpty();
    }

    [Test]
    public async Task Parameter_and_record_by_clause_offer_target_parts_without_shared_or_with()
    {
        const string Schema = """
            module school

            entity Room {
            id: Uuid @primary;
            tenant_id: Uuid;
              code: String

              rules {
                unique(tenant_id, code)
              }
            }

            entity KeylessRoom {
              code: String @unique
            }

            """;

        var bareParam = Asked.Labels(Schema + "query q(r: |) { from x in Room select x }");
        var byParam = Asked.Labels(Schema + "query q(r: | by (code)) { from x in Room select x }");
        var paramParts = Asked.Labels(
            Schema + "query q(r: Room by (|)) { from x in Room select x }"
        );
        var afterParamPart = Asked.Labels(
            Schema + "query q(r: Room by (tenant_id |)) { from x in Room select x }"
        );
        var recordParts = Asked.Labels(Schema + "record BookingInput { room: Room by (|) }");
        var afterRecordPart = Asked.Labels(
            Schema + "record BookingInput { room: Room by (tenant_id |) }"
        );

        await Assert.That(bareParam).Contains("Room").And.DoesNotContain("KeylessRoom");
        await Assert.That(byParam).Contains("Room").And.Contains("KeylessRoom");
        await Assert.That(paramParts).Contains("tenant_id").And.Contains("code");
        await Assert.That(afterParamPart).DoesNotContain("shared").And.DoesNotContain("with");
        await Assert.That(recordParts).Contains("tenant_id").And.Contains("code");
        await Assert.That(afterRecordPart).DoesNotContain("shared").And.DoesNotContain("with");
    }

    [Test]
    public async Task Dotted_assignment_offers_only_unwritten_own_parts_and_omits_all_shared_references()
    {
        const string Schema = """
            module school

            entity Room {
            id: Uuid @primary;
            tenant_id: Uuid;
              code: String
              global_code: String @unique

              rules {
                unique(tenant_id, code)
              }
            }

            entity Seat {
              row: Int
              col: Int

              rules {
                primary(row, col)
              }
            }

            entity Booking {
            id: Uuid @primary;
            tenant_id: Uuid;
              room_code: String
              room: Room by (tenant_id shared, code)
              all_shared: Room by (global_code shared with room_code)
              seat: Seat
            }

            """;

        var roomParts = Asked.Labels(
            Schema
                + "mutation m(id: Uuid) { update Booking b where b.id == id set { b.room.| = \"A\" } }"
        );

        var secondSeatPart = Asked.Labels(
            Schema
                + "mutation m(id: Uuid) { update Booking b where b.id == id set { b.seat.row = 1; b.seat.| = 2 } }"
        );

        var insertLhs = Asked.Labels(Schema + "mutation m() { insert Booking b { | } }");

        await Assert.That(roomParts).Contains("code").And.DoesNotContain("tenant_id");
        await Assert.That(secondSeatPart).Contains("col").And.DoesNotContain("row");
        await Assert.That(insertLhs).Contains("b.room").And.DoesNotContain("b.all_shared");
    }

    [Test]
    public async Task A_by_clause_offers_a_reference_of_the_target_key_and_its_part()
    {
        var labels = Asked.Labels(MarkWith("|"));

        await Assert.That(labels).Contains("year").And.Contains("id").And.Contains("year.id");
    }

    [Test]
    [Arguments("year.|")]
    [Arguments("year.i|")]
    [Arguments("year.i|d shared with year_id, id shared with classroom_id")]
    public async Task The_dot_of_a_reference_of_the_target_offers_its_part(string clause)
    {
        var labels = Asked.Labels(MarkWith(clause));

        await Assert.That(labels).IsEquivalentTo(["id"]);
    }

    [Test]
    public async Task A_dotted_part_is_followed_by_shared_and_with()
    {
        await Assert.That(Asked.Labels(MarkWith("year.id |"))).IsEquivalentTo(["shared"]);
        await Assert.That(Asked.Labels(MarkWith("year.id shared |"))).IsEquivalentTo(["with"]);
    }

    [Test]
    public async Task A_shared_dotted_part_is_offered_the_members_that_can_hold_it()
    {
        var labels = Asked.Labels(MarkWith("year.id shared with |"));

        await Assert.That(labels).Contains("year_id");
        await Assert.That(labels).DoesNotContain("number").And.DoesNotContain("classroom");
    }

    [Test]
    [Arguments("year.id shared with year_id, |")]
    [Arguments("year.id shared with year_id, i|d")]
    [Arguments("year, |")]
    public async Task A_written_part_of_the_target_key_is_not_offered_by_its_other_name(
        string clause
    )
    {
        var labels = Asked.Labels(MarkWith(clause));

        await Assert.That(labels).IsEquivalentTo(["id"]);
    }

    [Test]
    public async Task A_composite_reference_of_the_target_key_keeps_the_parts_that_are_not_written()
    {
        var labels = Asked.Labels(
            CompositeYear + "entity Mark { classroom: Classroom by (year.tenant_id, |) }"
        );

        await Assert.That(labels).IsEquivalentTo(["id", "year.id"]);
    }

    [Test]
    [Arguments("query q(c: Classroom by (|)) { from x in Classroom select x }")]
    [Arguments("record Picked { classroom: Classroom by (|) }")]
    public async Task Parameter_and_record_by_clause_offer_a_dotted_part(string declaration)
    {
        var labels = Asked.Labels(CompositeYear + declaration);

        await Assert.That(labels).Contains("year.tenant_id").And.Contains("year.id");
    }

    [Test]
    [Arguments("query q(c: Classroom by (year.|, id)) { from x in Classroom select x }")]
    [Arguments("record Picked { classroom: Classroom by (year.|, id) }")]
    public async Task Parameter_and_record_by_clause_offer_a_part_after_the_dot(string declaration)
    {
        var labels = Asked.Labels(CompositeYear + declaration);

        await Assert.That(labels).IsEquivalentTo(["tenant_id", "id"]);
    }

    [Test]
    public async Task A_unique_with_an_optional_reference_offers_none_of_its_members()
    {
        const string Schema = """
            module school

            entity Year { id: Uuid @primary }
            entity Classroom { id: Uuid @primary; year: Year?; number: Int; rules { unique(year, number) } }

            """;

        var labels = Asked.Labels(Schema + "entity Mark { classroom: Classroom by (|) }");
        var parts = Asked.Labels(Schema + "entity Mark { classroom: Classroom by (year.|) }");

        await Assert.That(labels).IsEquivalentTo(["id"]);
        await Assert.That(parts).IsEmpty();
    }

    [Test]
    public async Task The_compiler_accepts_a_dotted_part_in_a_parameter_and_a_record()
    {
        const string Accepted = """
            entity Seat { id: Uuid @primary; classroom: Classroom by (year.tenant_id, year.id, id) }

            query q(c: Classroom by (year.tenant_id, year.id, id)) {
              from s in Seat where s.classroom == c select s
            }

            record Picked { classroom: Classroom by (year.tenant_id, year.id, id) }
            """;

        var project = ProjectCheck.Run(
            [new ProjectFile("/sample/a.goql", CompositeYear + Accepted)],
            RepositoryProjects.Settings
        );

        await Assert.That(project.Files.SelectMany(x => x.Diagnostics)).IsEmpty();
    }

    private static string MarkWith(string clause) =>
        $$"""
            module school

            entity Year { id: Uuid @primary }
            entity Classroom { id: Uuid @primary; year: Year; rules { unique(year, id) } }

            entity Mark {
                id: Uuid @primary
                year_id: Uuid
                classroom_id: Uuid
                number: Int
                classroom: Classroom by ({{clause}})
            }
            """;

    private static string SheetWithRule(string rule) =>
        $$"""
            {{School}}
            entity Sheet {
                id: Uuid @primary;
                tenant_id: Uuid;
                student_id: Uuid;
                sheet_date: Date;
                enrollment: Enrollment by (tenant_id shared, id, student_id shared);

                rules {
                    {{rule}}
                }
            }
            """;
}
