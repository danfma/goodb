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
