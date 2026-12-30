namespace Goodb.SourceGeneration.Completions;

/// <summary>Where a key is written, the <c>reference.part</c> that names one part of a reference is offered (040).</summary>
public sealed class KeyPartCompletionTests
{
    private const string School = """
        module school

        entity Enrollment { id: Uuid; tenant_id: Uuid; student_id: Uuid; rules { unique(tenant_id, id, student_id); primary(tenant_id, id) } }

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
    public async Task A_partial_unique_where_condition_is_not_offered_a_reference_part()
    {
        var labels = Asked.Labels(SheetWithRule("unique(tenant_id, where: |);"));

        await Assert.That(labels).DoesNotContain("enrollment.id");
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
