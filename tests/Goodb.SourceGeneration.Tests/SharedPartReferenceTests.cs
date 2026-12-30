using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A reference with a <c>by (…)</c> key clause and shared parts, as <c>Student by (tenant_id shared, id)</c> (040, 086):
/// what is accepted, and what is a build error.
/// </summary>
public sealed class SharedPartReferenceTests
{
    private const string Targets =
        "entity Pair { tenant_id: Int; id: Int; name: String; rules { primary(tenant_id, id) } }\n"
        + "entity Single { id: Int @primary; tenant_id: Int; other: Int; rules { unique(tenant_id, id) } }\n"
        + "entity Tenant { id: Int @primary }\n"
        + "entity Owned { id: Int @primary; owner: Tenant; rules { unique(owner, id) } }\n";

    [Test]
    [Arguments("tenant_id: Int; p: Pair by (tenant_id shared, id);")]
    [Arguments("school: Int; p: Pair by (tenant_id shared with school, id);")]
    [Arguments("tenant_id: Int; p: Pair? by (tenant_id shared, id);")]
    [Arguments("tenant_id: Int; s: Single by (tenant_id shared, id);")]
    [Arguments(
        "tenant_id: Int; a: Pair by (tenant_id shared, id); b: Single? by (tenant_id shared, id);"
    )]
    [Arguments("owner: Tenant; o: Owned by (owner shared, id);")]
    [Arguments("tenant_id: Int; s: Single by (tenant_id shared, id) @column(\"its_single\");")]
    [Arguments("tenant_id: Int; n: Int; p: Pair by (tenant_id shared, id shared with n);")]
    [Arguments("tenant_id: Int; n: Int; s: Single by (id shared with n);")]
    public async Task A_shared_part_is_accepted(string members)
    {
        var result = Run($"{Targets}entity U {{ id: Int @primary; {members} }}");

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_part_is_held_by_a_member_of_a_trait_or_of_an_abstract_entity()
    {
        var result = Run(
            Targets
                + "trait Tenanted { tenant_id: Int }\n"
                + "abstract entity Row { p: Pair by (tenant_id shared, id) }\n"
                + "entity U extending Row, Tenanted { id: Int @primary }"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("tenant_id: Int; p: Pair by (nothing shared with tenant_id, id);", "ORM350")]
    [Arguments("tenant_id: Int; p: Pair by (tenant_id shared with nothing, id);", "ORM351")]
    [Arguments("tenant_id: Long; p: Pair by (tenant_id shared, id);", "ORM351")]
    [Arguments("tenant_id: Int?; p: Pair by (tenant_id shared, id);", "ORM351")]
    [Arguments("tenant_id: Int @concurrency; p: Pair by (tenant_id shared, id);", "ORM351")]
    [Arguments("tenant_id: Tenant; p: Pair by (tenant_id shared, id);", "ORM351")]
    [Arguments("p: Pair by (tenant_id shared with p, id);", "ORM351")]
    [Arguments("owner: Int; o: Owned by (owner shared, id);", "ORM351")]
    [Arguments("tenant_id: Int; s: Single by (other shared with tenant_id, id);", "ORM352")]
    [Arguments(
        "tenant_id: Int; other: Int; s: Single by (tenant_id shared, other shared, id);",
        "ORM352"
    )]
    [Arguments("tenant_id: Int; p: Pair by (tenant_id shared, tenant_id shared);", "ORM628")]
    [Arguments("tenant_id: Int; p: Pair by ();", "ORM628")]
    [Arguments("tenant_id: Int; p: Pair by tenant_id;", "ORM628")]
    [Arguments("tenant_id: Int; p: Pair by (tenant_id shared, id)?;", "ORM628")]
    [Arguments("tenant_id: Int; p: Pair(tenant_id: tenant_id);", "ORM105")]
    [Arguments("tenant_id: Int; p: Pair(tenant_id: tenant_id)?;", "ORM105")]
    public async Task A_shared_part_that_cannot_be_held_is_a_build_error(
        string members,
        string code
    )
    {
        var result = Run($"{Targets}entity U {{ id: Int @primary; {members} }}");

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id).Distinct()).IsEquivalentTo([code]);
    }

    [Test]
    public async Task A_reference_part_shared_with_a_plain_member_suggests_the_dotted_part()
    {
        const string schema = """
            entity Year { id: Uuid @primary }

            entity Room {
              id: Uuid @primary
              year: Year

              rules {
                unique(year, id)
              }
            }

            entity Mark {
              id: Uuid @primary
              year_id: Uuid
              room_id: Uuid
              room: Room by (year shared with year_id, id shared with room_id)
            }
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM351"]);

        var message = result
            .Diagnostics[0]
            .GetMessage(System.Globalization.CultureInfo.InvariantCulture);

        await Assert
            .That(message)
            .Contains("'year_id' is no reference of the owner to the entity that 'year' refers to");

        await Assert.That(message).Contains("'year.id shared with year_id'");

        var bare = Run(
            $"{Targets}entity U {{ id: Int @primary; owner: Int; o: Owned by (owner shared, id); }}"
        );

        await Assert.That(bare.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM351"]);

        var bareMessage = bare.Diagnostics[0]
            .GetMessage(System.Globalization.CultureInfo.InvariantCulture);

        await Assert.That(bareMessage).Contains("'owner.id shared with owner'");
    }

    [Test]
    public async Task A_reference_part_shared_with_a_dotted_part_and_plain_member_builds_its_foreign_key()
    {
        const string schema = """
            entity Year { id: Uuid @primary }

            entity Room {
              id: Uuid @primary
              year: Year

              rules {
                unique(year, id)
              }
            }

            entity Mark {
              id: Uuid @primary
              year_id: Uuid
              room_id: Uuid
              room: Room by (year.id shared with year_id, id shared with room_id)
            }

            entity Note {
              id: Uuid @primary
              year_id: Uuid
              assigned_room: Room by (year.id shared with year_id, id)
            }
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();

        var sources = GeneratedOutput.Sources(result);

        await Assert
            .That(sources)
            .Contains(
                "FOREIGN KEY (\"year_id\", \"room_id\") REFERENCES \"app\".\"room\" (\"year_id\", \"id\")"
            );

        await Assert
            .That(sources)
            .Contains(
                "FOREIGN KEY (\"year_id\", \"assigned_room_id\") REFERENCES \"app\".\"room\" (\"year_id\", \"id\")"
            );
    }

    [Test]
    public async Task A_reference_part_shared_with_an_unfit_plain_member_does_not_suggest_a_dotted_part()
    {
        const string schema = """
            entity Year { id: Uuid @primary }

            entity Room {
              id: Uuid @primary
              year: Year

              rules {
                unique(year, id)
              }
            }

            entity WrongType {
              id: Uuid @primary
              year_id: Int
              room: Room by (year shared with year_id, id)
            }

            entity OptionalWithOwnColumn {
              id: Uuid @primary
              year_id: Uuid?
              room: Room? by (year shared with year_id, id)
            }

            entity Tenant { id: Int @primary }

            entity Owned {
              id: Int @primary
              owner: Tenant

              rules {
                unique(owner, id)
              }
            }

            entity ConcurrencyHolder {
              id: Int @primary
              owner_id: Int @concurrency
              owned: Owned by (owner shared with owner_id, id)
            }
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();

        await Assert
            .That(result.Diagnostics.Select(x => x.Id))
            .IsEquivalentTo(["ORM351", "ORM351", "ORM351"]);

        foreach (var diagnostic in result.Diagnostics)
        {
            var message = diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture);

            await Assert.That(message).DoesNotContain("shared with");
        }

        const string allSharedOptional = """
            entity Year { id: Uuid @primary }

            entity Room {
              id: Uuid @primary
              year: Year

              rules {
                unique(year, id)
              }
            }

            entity OptionalMark {
              id: Uuid @primary
              year_id: Uuid?
              room_id: Uuid?
              room: Room? by (year shared with year_id, id shared with room_id)
            }
            """;

        var optionalResult = Run(allSharedOptional);

        await Assert.That(optionalResult.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM351"]);

        var optionalMessage = optionalResult
            .Diagnostics[0]
            .GetMessage(System.Globalization.CultureInfo.InvariantCulture);

        await Assert.That(optionalMessage).Contains("'year.id shared with year_id'");
    }

    [Test]
    public async Task A_reference_part_shared_with_another_reference_or_missing_member_does_not_suggest_a_dotted_part()
    {
        const string schema = """
            entity Year { id: Uuid @primary }
            entity Other { id: Uuid @primary }

            entity Room {
              id: Uuid @primary
              year: Year

              rules {
                unique(year, id)
              }
            }

            entity WrongRef {
              id: Uuid @primary
              other: Other
              room: Room by (year shared with other, id)
            }

            entity MissingMember {
              id: Uuid @primary
              room: Room by (year shared with nothing, id)
            }
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();

        await Assert
            .That(result.Diagnostics.Select(x => x.Id))
            .IsEquivalentTo(["ORM351", "ORM351"]);

        foreach (var diagnostic in result.Diagnostics)
        {
            var message = diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture);

            await Assert.That(message).DoesNotContain("year.id");
        }
    }

    [Test]
    public async Task A_composite_reference_part_shared_with_a_plain_member_suggests_its_parts()
    {
        const string baseSchema = """
            entity Year {
              tenant_id: Int
              id: Int

              rules {
                primary(tenant_id, id)
              }
            }

            entity Room {
              id: Int @primary
              year: Year

              rules {
                unique(year, id)
              }
            }
            """;

        var result = Run(
            baseSchema
                + "\nentity Mark { id: Int @primary; year_id: Int; room: Room by (year shared with year_id, id) }"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM351"]);

        var message = result
            .Diagnostics[0]
            .GetMessage(System.Globalization.CultureInfo.InvariantCulture);

        await Assert.That(message).Contains("'year.tenant_id', 'year.id'");
        await Assert.That(message).Contains("shared with <member>");

        var fixedResult = Run(
            baseSchema
                + "\nentity Mark { id: Int @primary; year_id: Int; room: Room by (year.tenant_id, year.id shared with year_id, id) }"
        );

        await Assert.That(fixedResult.Results[0].Exception).IsNull();
        await Assert.That(fixedResult.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task The_unique_to_add_is_written()
    {
        var result = Run(
            $"{Targets}entity U {{ id: Int @primary; o: Int; s: Single by (other shared with o, id); }}"
        );

        var message = result
            .Diagnostics[0]
            .GetMessage(System.Globalization.CultureInfo.InvariantCulture);

        await Assert.That(message).Contains("unique(other, id)");
    }

    [Test]
    public async Task Two_references_that_hold_each_other_are_refused()
    {
        var result = Run(
            "entity A { t: Int; id: Int; rules { primary(t, id) } }\n"
                + "entity B { t: Int; id: Int; rules { primary(t, id) } }\n"
                + "entity C { id: Int @primary; a: A; rules { unique(a, id) } }\n"
                + "entity U { id: Int @primary; x: C by (a shared with y, id); y: C by (a shared with x, id) }"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM351");
    }

    [Test]
    [Arguments("query q(p: Pair) { from u in U where u.p == p select u }")]
    [Arguments("query q() { from u in U where u.p is null || u.p != u.q select u }")]
    [Arguments(
        "query q(n: Int) { from u in U where u.p.tenant_id == n || u.s.tenant_id == n select u }"
    )]
    [Arguments("query q() { from u in U where u.s == u.t select u }")]
    [Arguments("query q() { from u in U order by u.p, u.s select u }")]
    [Arguments("query q() { from u in U select { x = u.p } }")]
    [Arguments(
        "mutation m(p: Pair, s: Single) { insert U u { u.id = 1; u.tenant_id = 2; u.p = p; u.s = s } returning u }"
    )]
    [Arguments("mutation m() { update U u where u.id == 1 set { u.q = u.p; u.t = u.s } }")]
    public async Task A_unit_over_a_shared_reference_is_accepted(string unit)
    {
        var result = Run(Referring + unit);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("query q(n: Int) { from u in U where u.s == n select u }")]
    [Arguments("query q(s: Int) { from u in U where u.p == u.s select u }")]
    public async Task A_shared_reference_where_one_value_is_expected_is_a_build_error(string unit)
    {
        var result = Run(Referring + unit);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsNotEmpty();
    }

    [Test]
    public async Task An_insert_that_leaves_the_shared_member_out_is_refused_as_for_any_required_member()
    {
        var result = Run(
            Referring + "mutation m(p: Pair, s: Int) { insert U u { u.id = 1; u.p = p; u.s = s } }"
        );

        var messages = result.Diagnostics.Select(x =>
            x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)
        );

        await Assert.That(string.Join(" ", messages)).Contains("tenant_id");
    }

    [Test]
    public async Task The_shared_member_has_no_second_property_and_the_reference_keeps_its_own()
    {
        var result = Run(Referring);

        var entity = result
            .Results[0]
            .GeneratedSources.Single(x =>
                x.HintName.EndsWith("App.U.g.cs", StringComparison.Ordinal)
            )
            .SourceText.ToString();

        await Assert.That(entity).Contains("public required PairKey P { get; init; }");
        await Assert.That(entity).Contains("public PairKey? Q { get; init; }");
        await Assert.That(entity).Contains("public required SingleKey S { get; init; }");
        await Assert.That(entity).Contains("public SingleKey? T { get; init; }");
        await Assert.That(entity).DoesNotContain("PId");
        await Assert.That(entity).DoesNotContain("SId");
        await Assert.That(entity).DoesNotContain("PTenantId");
        await Assert.That(entity).DoesNotContain("STenantId");
    }

    private const string Referring =
        Targets
        + "entity U { id: Int @primary; tenant_id: Int; p: Pair by (tenant_id shared, id); "
        + "q: Pair? by (tenant_id shared, id); s: Single by (tenant_id shared, id); "
        + "t: Single? by (tenant_id shared, id) }\n";

    // The key of 'Visit' holds a reference that shares a part, which each way of reaching it names the same.
    private const string Keyed =
        "entity Student { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } }\n"
        + "entity Visit { tenant_id: Int; student: Student by (tenant_id shared, id); code: Int; rules { primary(student, code) } }\n"
        + "entity Stamp { id: Int @primary; tenant_id: Int; student: Student by (tenant_id shared, id); "
        + "visit: Visit by (student shared, code); loose: Visit }\n";

    [Test]
    [Arguments("mutation m() { update Stamp p where p.id == 1 set { p.loose = p.visit } }")]
    [Arguments("query q(v: Visit) { from p in Stamp where p.visit == v select p }")]
    [Arguments("query q() { from p in Stamp where p.visit == p.loose select p }")]
    [Arguments("query q() { from p in Stamp where p.visit.student != p.loose.student select p }")]
    [Arguments("query q(s: Student) { from p in Stamp where p.visit.student == s select p }")]
    public async Task A_key_that_holds_a_shared_reference_is_compared_and_copied(string unit)
    {
        var result = Run(Keyed + unit);

        await Assert.That(result.Results[0].Exception).IsNull();
        // The key of 'Visit' has a column that it does not name, which is only a warning.
        await Assert.That(result.Diagnostics.Where(x => x.Id != "ORM345")).IsEmpty();
    }

    [Test]
    public async Task Two_parts_that_would_put_two_members_in_one_column_are_refused()
    {
        var result = Run(
            "entity School { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id) } }\n"
                + "entity Student { id: Int @primary; tenant_id: Int; "
                + "school: School by (tenant_id shared, id); rules { unique(tenant_id, school, id) } }\n"
                + "entity U { id: Int @primary; tenant_id: Int; a: Int; "
                + "school: School by (tenant_id shared, id); s: Student by (tenant_id shared with a, school shared, id) }"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM351"]);
    }

    [Test]
    public async Task What_is_wrong_with_another_reference_is_not_said_of_the_one_that_holds_through_it()
    {
        var result = Run(
            "entity Room { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } }\n"
                + "entity Seat { id: Int @primary; tenant_id: Int; "
                + "room: Room by (tenant_id shared, id); rules { unique(room, id) } }\n"
                + "entity U { id: Int @primary; room: Room by (nothing shared with id, id); seat: Seat by (room shared, id) }"
        );

        var said = result
            .Diagnostics.Select(x =>
                x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)
            )
            .ToList();

        await Assert.That(said.Where(x => x.Contains("'nothing'"))).Count().IsEqualTo(1);
        await Assert.That(said.Where(x => x.Contains("'nothing'")).Single()).Contains("'room'");
        await Assert
            .That(said.Where(x => x.Contains("'nothing'")).Single())
            .DoesNotContain("'seat'");
    }

    [Test]
    public async Task A_member_takes_one_question_mark()
    {
        var result = Run("entity U { id: Int @primary; x: Int? ? }");

        await Assert.That(result.Diagnostics).IsNotEmpty();
    }

    private static GeneratorDriverRunResult Run(string declarations) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", "module app\n" + declarations))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
