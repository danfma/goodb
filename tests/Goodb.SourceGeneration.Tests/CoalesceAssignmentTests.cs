using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// <c>a.x ??= value</c> is <c>a.x = a.x ?? value</c> and nothing else (078): the same SQL byte for byte, and what the
/// long form refuses it refuses, speaking of <c>??=</c>.
/// </summary>
public sealed class CoalesceAssignmentTests
{
    private const string Schema = """
        module app;

        scalar Code extending String @max_length(8);
        scalar Email extending String @csharp("Domain.Email", converter: "Domain.EmailConverter");

        entity Owner { id: Uuid @primary; name: String; }

        entity Shop { tenant: Int; id: Int; name: String; rules { primary(tenant, id); } }

        entity Lease {
          id: Uuid @primary;
          name: String;
          note: String?;
          nick: String?;
          level: Int?;
          count: Int;
          ratio: Double?;
          touched_at: DateTime?;
          status: String? @one_of("open", "closed");
          code: Code?;
          email: Email?;
          zip: String? @postgres::column_type("citext");
          tags: Set<String>;
          titles: Map<String, String>;
          owner: Owner?;
          shop: Shop?;
          version: Int @concurrency;
        }

        record NewLease { id: Uuid; name: String; note: String?; email: Email?; zip: String; level: Int?; }
        """;

    private const string Parameters =
        "id: Uuid, note: String?, p: String, n: Int, when: DateTime, owner: Uuid, e: String, b: Bool, mail: Email";

    [Test]
    [Arguments("l.note ??= note ?? \"none\"", "l.note = l.note ?? note ?? \"none\"")]
    [Arguments("l.note ??= p", "l.note = l.note ?? p")]
    [Arguments("l.note ??= \"x\"", "l.note = l.note ?? \"x\"")]
    [Arguments("l.note ??= l.nick", "l.note = l.note ?? l.nick")]
    [Arguments("l.note ??= b ? p : \"z\"", "l.note = l.note ?? (b ? p : \"z\")")]
    [Arguments("l.note ??= p + \"!\"", "l.note = l.note ?? p + \"!\"")]
    [Arguments("l.name ??= p", "l.name = l.name ?? p")]
    [Arguments("l.level ??= n + 1", "l.level = l.level ?? n + 1")]
    [Arguments("l.ratio ??= n", "l.ratio = l.ratio ?? n")]
    [Arguments("l.touched_at ??= std::now()", "l.touched_at = l.touched_at ?? std::now()")]
    [Arguments("l.status ??= \"open\"", "l.status = l.status ?? \"open\"")]
    [Arguments("l.code ??= p", "l.code = l.code ?? p")]
    [Arguments("l.zip ??= p", "l.zip = l.zip ?? p")]
    [Arguments("l.email ??= mail", "l.email = l.email ?? mail")]
    [Arguments("l.email ??= \"a@b.c\"", "l.email = l.email ?? \"a@b.c\"")]
    public async Task Writes_what_the_long_form_writes(string shorthand, string longForm)
    {
        await Assert.That(Diagnostics(Set(shorthand))).IsEmpty();
        await Assert.That(Generated(Set(shorthand))).IsEqualTo(Generated(Set(longForm)));
    }

    [Test]
    public async Task Writes_what_the_long_form_writes_in_the_update_of_a_conflict()
    {
        var shorthand = Upsert("l.note ??= note ?? \"none\"");
        var longForm = Upsert("l.note = l.note ?? note ?? \"none\"");

        await Assert.That(Diagnostics(shorthand)).IsEmpty();
        await Assert.That(Generated(shorthand)).IsEqualTo(Generated(longForm));
    }

    // A member of an item is of the type of a column, and not of a parameter (055).
    [Test]
    [Arguments("l.note ??= row.note", "l.note = l.note ?? row.note")]
    [Arguments("l.zip ??= row.zip", "l.zip = l.zip ?? row.zip")]
    [Arguments("l.email ??= row.email", "l.email = l.email ?? row.email")]
    [Arguments("l.ratio ??= row.level", "l.ratio = l.ratio ?? row.level")]
    public async Task Writes_what_the_long_form_writes_from_the_item_of_a_list(
        string shorthand,
        string longForm
    )
    {
        await Assert.That(Diagnostics(UpsertAll(shorthand))).IsEmpty();

        await Assert
            .That(Generated(UpsertAll(shorthand)))
            .IsEqualTo(Generated(UpsertAll(longForm)));
    }

    [Test]
    [Arguments("l.count ??= n", "ORM065")]
    [Arguments("l.version ??= n", "ORM")]
    [Arguments("l.note ??= null", "ORM065")]
    [Arguments("l.note ??= b ? p : null", "ORM001")]
    [Arguments("l.status ??= \"gone\"", "ORM425")]
    [Arguments("l.level ??= p", "ORM065")]
    [Arguments("l.titles[p] ??= p", "ORM065")]
    [Arguments("l.tags ??= p", "ORM")]
    [Arguments("l.shop ??= l.shop", "ORM065")]
    [Arguments("l.owner ??= owner", "ORM065")]
    public async Task Is_refused_where_the_long_form_is(string shorthand, string expected)
    {
        var diagnostics = Diagnostics(Set(shorthand));

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).StartsWith(expected);
    }

    [Test]
    [Arguments("l.count ??= n", "'??=' takes a value that can be null")]
    [Arguments("l.note ??= null", "'??=' takes no 'null'")]
    [Arguments("l.titles[p] ??= p", "an item of a Map is set with '=', and takes no '??='")]
    [Arguments("l.owner ??= owner", "'owner' is a reference, and takes no '??='")]
    [Arguments("l.shop ??= l.shop", "'shop' is a reference, and takes no '??='")]
    public async Task Speaks_of_the_shorthand_where_the_long_form_would_confuse(
        string shorthand,
        string expected
    )
    {
        await Assert.That(Diagnostics(Set(shorthand))[0]).Contains(expected);
    }

    [Test]
    [Arguments("insert Lease l { l.id = id l.note ??= p l.count = n }")]
    [Arguments("insert Lease l { l.id = id overwrite l.note ??= p l.count = n }")]
    public async Task An_insert_refuses_it_as_it_refuses_an_addition(string mutation)
    {
        var shorthand = Diagnostics($"mutation m({Parameters}) {{ {mutation} }}");

        var addition = Diagnostics(
            $"mutation m({Parameters}) {{ {mutation.Replace("??=", "+=")} }}"
        );

        await Assert.That(shorthand).IsNotEmpty();
        await Assert.That(shorthand.Select(Id)).IsEquivalentTo(addition.Select(Id));
    }

    [Test]
    [Arguments("l.note ? ?= p")]
    [Arguments("l.note ?? = p")]
    [Arguments("l?.note ??= p")]
    public async Task Is_one_token_after_a_member_of_the_row(string assignment)
    {
        await Assert.That(Diagnostics(Set(assignment))).IsNotEmpty();
    }

    [Test]
    public async Task Is_not_an_expression()
    {
        var diagnostics = Diagnostics(
            $"mutation m({Parameters}) {{ update Lease l where l.note ??= p set {{ l.name = p }} }}"
        );

        await Assert.That(diagnostics).IsNotEmpty();
    }

    // Feature 056 + 078: '??' works inside a query without 'from', while '??=' stays refused there.
    [Test]
    public async Task Coalesce_works_inside_a_query_without_from()
    {
        var diagnostics = Diagnostics(
            """
            query fallback_note(note: String?) {
              select note ?? "none"
            }

            query highest_level() {
              select (from l in Lease select l.level).Max() ?? 0
            }

            query lease_summary(note: String?) {
              let label = note ?? "none"
              select {
                label = label,
                highest = (from l in Lease select l.level).Max() ?? 0,
                matching = (from l in Lease where (l.note ?? "none") == label order by l.id select l { id, name })
              }
            }
            """
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("query bad(note: String?) { select note ??= \"none\" }")]
    [Arguments("query bad(note: String?) { select { label ??= note } }")]
    [Arguments("query bad(note: String?) { let label ??= note select label }")]
    public async Task Coalesce_assignment_is_refused_inside_a_query_without_from(string query)
    {
        await Assert.That(Diagnostics(query)).IsNotEmpty();
    }

    private static string Id(string diagnostic) => diagnostic.Split(' ')[0];

    private static string Set(string assignment) =>
        $"mutation m({Parameters}) {{ update Lease l where l.id == id set {{ {assignment} }} }}";

    private static string Upsert(string assignment) =>
        $"mutation m({Parameters}) {{ insert Lease l matched by l.id {{ l.id = id l.name = p l.count = n }} "
        + $"else update {{ {assignment} }} }}";

    private static string UpsertAll(string assignment) =>
        "mutation m(rows: List<NewLease>) { insert Lease l from row in rows matched by l.id "
        + "{ l.id = row.id l.name = row.name l.note = row.note l.email = row.email l.zip = row.zip l.level = row.level "
        + "l.count = 1 } "
        + $"else update {{ {assignment} }} }}";

    private static GeneratorDriverRunResult Run(string units) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", $"{Schema}\n\n{units}"))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

    // Without the file that keeps the text of the schema files for migrations, which holds the spelling itself.
    private static string Generated(string units) =>
        string.Join(
            "\n",
            Run(units)
                .GeneratedTrees.Select(x => x.ToString())
                .Where(x => !x.Contains("entity Lease {"))
        );

    private static string[] Diagnostics(string units) =>
        [
            .. Run(units)
                .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)
                .Select(x => $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}"),
        ];
}
