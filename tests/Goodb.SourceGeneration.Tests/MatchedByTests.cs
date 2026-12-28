using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>matched by … else</c> (083): removed <c>on conflict</c> (<c>ORM105</c>) and new-form rules.</summary>
public sealed class MatchedByTests
{
    private const string Schema = """
        module shop;

        @unique(owner, shelf)
        @unique(code, where: active == true, name: "item_active_code_idx")
        entity Item {
          id: Int @primary;
          code: String @unique;
          stock: Int;
          name: String;
          note: String?;
          active: Bool;
          owner: Owner;
          shelf: Int;
        }

        entity Owner { id: Int @primary; name: String; }

        record ItemRow {
          id: Int;
          code: String;
          stock: Int;
          name: String;
          active: Bool;
          owner: Int;
          shelf: Int;
        }

        @primary(tenant, code)
        entity Account {
          tenant: Int;
          code: String;
          email: String @unique;
          label: String;
        }
        """;

    private const string Parameters =
        "id: Int, code: String, stock: Int, name: String, active: Bool, owner: Int";

    private const string Block =
        "{ i.id = id i.code = code i.stock = stock i.name = name i.active = active i.owner = owner i.shelf = 1 }";

    private const string ListBlock =
        "{ i.id = row.id i.code = row.code i.stock = row.stock i.name = row.name i.active = row.active i.owner = row.owner i.shelf = row.shelf }";

    [Test]
    [Arguments("on conflict ignore", "'else discard'")]
    [Arguments("on conflict (i.id) ignore", "'matched by i.id'")]
    [Arguments("on conflict (i.id) ignore", "'else discard'")]
    [Arguments("on conflict (i.code) keep returning i", "'matched by i.code'")]
    [Arguments("on conflict (i.code) keep returning i", "'else keep'")]
    [Arguments(
        "on conflict (i.code) where i.active == true update { i.name = name }",
        "'matched by i.code where i.active == true'"
    )]
    [Arguments(
        "on conflict (i.code) where i.active == true update { i.name = name }",
        "'else update { … }'"
    )]
    [Arguments("returning i on conflict (i.id) ignore", "'matched by i.id'")]
    public async Task On_conflict_is_removed_with_ORM105_showing_the_new_form(
        string oldTail,
        string expected
    )
    {
        var unit = $"mutation m({Parameters}) {{ insert Item i {Block} {oldTail} }}";
        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM105 ");
        await Assert.That(diagnostics[0]).Contains(expected);
    }

    [Test]
    [Arguments("update Item i where i.id == id set { i.name = \"a\" } on conflict (i.id) ignore")]
    [Arguments("delete Item i where i.id == id on conflict (i.id) ignore")]
    public async Task On_conflict_after_update_or_delete_is_ORM105(string body)
    {
        var diagnostics = Diagnostics($"mutation m({Parameters}) {{ {body} }}");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM105 ");
    }

    [Test]
    [Arguments("", "else discard", "ON CONFLICT DO NOTHING")]
    [Arguments("matched by i.id", "else discard", "ON CONFLICT (\"id\") DO NOTHING")]
    [Arguments("matched by i.code", "else discard", "ON CONFLICT (\"code\") DO NOTHING")]
    [Arguments(
        "matched by i.owner, i.shelf",
        "else discard",
        "ON CONFLICT (\"owner_id\", \"shelf\") DO NOTHING"
    )]
    [Arguments(
        "matched by i.code where i.active == true",
        "else discard",
        "ON CONFLICT (\"code\") WHERE \"active\" = TRUE DO NOTHING"
    )]
    [Arguments("matched by i.id", "else keep returning i", "ON CONFLICT (\"id\") DO NOTHING")]
    [Arguments(
        "matched by i.id",
        "else update { i.name = name i.stock += stock }",
        "ON CONFLICT (\"id\") DO UPDATE SET \"name\" = $8, \"stock\" = \"i\".\"stock\" + $9"
    )]
    public async Task Plain_insert_with_matched_by_emits_expected_sql(
        string matchedBy,
        string tail,
        string expectedSql
    )
    {
        var prefix = matchedBy.Length == 0 ? string.Empty : matchedBy + " ";
        var unit = $"mutation m({Parameters}) {{ insert Item i {prefix}{Block} {tail} }}";

        await Assert.That(Diagnostics(unit)).IsEmpty();
        await Assert.That(Generated(unit)).Contains(expectedSql);
    }

    [Test]
    [Arguments("", "else discard", "ON CONFLICT DO NOTHING")]
    [Arguments("matched by i.id", "else discard returning i", "ON CONFLICT (\"id\") DO NOTHING")]
    [Arguments(
        "matched by i.id",
        "else keep returning i order by row",
        "ON CONFLICT (\"id\") DO NOTHING"
    )]
    [Arguments(
        "matched by i.code",
        "else update { i.name = row.name i.stock += row.stock } returning i order by row",
        "ON CONFLICT (\"code\") DO UPDATE SET"
    )]
    public async Task List_insert_with_matched_by_emits_expected_sql(
        string matchedBy,
        string tail,
        string expectedSql
    )
    {
        var prefix = matchedBy.Length == 0 ? string.Empty : matchedBy + " ";

        var unit =
            $"mutation m(rows: List<ItemRow>) {{ insert Item i from row in rows {prefix}{ListBlock} {tail} }}";

        await Assert.That(Diagnostics(unit)).IsEmpty();
        await Assert.That(Generated(unit)).Contains(expectedSql);
    }

    [Test]
    [Arguments(
        "insert Item i matched by i.id { i.id = id i.code = code i.stock = stock i.name = name i.active = active i.owner = owner i.shelf = 1 }"
    )]
    [Arguments(
        "insert Item i { i.id = id i.code = code i.stock = stock i.name = name i.active = active i.owner = owner i.shelf = 1 } else keep returning i"
    )]
    [Arguments(
        "insert Item i { i.id = id i.code = code i.stock = stock i.name = name i.active = active i.owner = owner i.shelf = 1 } else update { i.name = name }"
    )]
    [Arguments(
        "insert Item i { i.id = id i.code = code i.stock = stock i.name = name i.active = active i.owner = owner i.shelf = 1 } returning i else discard"
    )]
    [Arguments("delete Item i matched by i.id")]
    [Arguments("delete Item i where i.id == id else discard")]
    [Arguments("update Item i where i.id == id set { i.name = name } else discard")]
    public async Task Missing_or_misplaced_matched_by_or_else_is_ORM590(string body)
    {
        var diagnostics = Diagnostics($"mutation m({Parameters}) {{ {body} }}");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM590 ");
    }

    [Test]
    public async Task Assigning_primary_key_in_else_update_is_ORM592_when_not_in_matched_by()
    {
        var unit =
            $"mutation m({Parameters}) {{ insert Item i matched by i.code {Block} else update {{ i.id = id }} }}";

        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM592 ");
    }

    [Test]
    public async Task Assigning_part_of_composite_primary_key_in_else_update_is_ORM592()
    {
        var unit = """
            mutation m(tenant: Int, code: String, email: String, label: String) {
              insert Account a matched by a.email {
                a.tenant = tenant
                a.code = code
                a.email = email
                a.label = label
              } else update {
                a.code = code
              }
            }
            """;

        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM592 ");
    }

    [Test]
    public async Task Assigning_primary_key_when_it_is_matched_by_is_ORM091_not_ORM592()
    {
        var unit =
            $"mutation m({Parameters}) {{ insert Item i matched by i.id {Block} else update {{ i.id = id }} }}";

        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM091 ");
    }

    private static string[] Diagnostics(string unit) =>
        [
            .. Driver(unit)
                .Diagnostics.Select(x => $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}"),
        ];

    private static string Generated(string unit) =>
        Driver(unit)
            .GeneratedTrees.Single(x =>
                x.FilePath.EndsWith(".commands.g.cs", System.StringComparison.Ordinal)
            )
            .ToString();

    private static GeneratorDriverRunResult Driver(string unit) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/shop.goql", $"{Schema}\n{unit}"))
            .RunGenerators(CSharpCompilation.Create("Test"))
            .GetRunResult();
}
