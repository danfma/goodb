using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A member that no C# record can have is refused wherever a record is made of it, and is taken where <c>into</c> names a
/// type of the user, which may have it (#327).
/// </summary>
public sealed class NamesNoRecordCanHaveTests
{
    private const string Schema = """
        module app

        entity Customer { id: Int @primary; name: String; orders: Bag<Order>; by_id: Map<Int, Order>(key: id) }
        entity Order { id: Int @primary; total: Int; customer: Customer; lines: Bag<Line> }
        entity Line { id: Int @primary; total: Int; order: Order }

        """;

    private static readonly string[] Words =
    [
        "equals",
        "clone",
        "get_hash_code",
        "to_string",
        "get_type",
        "equality_contract",
        "deconstruct",
        "memberwise_clone",
        "print_members",
        "reference_equals",
    ];

    // '$named' is each word as 'word = o.id', '$owned' as 'word = c.id', '$listed' as 'e.word', '$alone' as 'word', and '$source' is a query that
    // selects each of them. Own is the name of the record itself, which is a word too; a view has
    // a test of its own for that.
    private static readonly (string Unit, string? Own)[] Records =
    [
        ("query q() { from o in Order select { $named } }", "q_result"),
        ("query q() { select { $numbers } }", "q_result"),
        ("query q() { select (from o in Order select { $named }) }", "q_result"),
        (
            "query q() { from r in Order group r by r.id, r.total into o select { $named } }",
            "q_result"
        ),
        ("query q() { from o in Order select o { id; $named } }", "q_result"),
        (
            "query q() { from o in Order select o { id; customer: { id; $named } } }",
            "q_result_customer"
        ),
        ("query q() { from o in Order select o { id; lines: { id; $named } } }", "q_result_lines"),
        (
            "query q() { from c in Customer select { c.id; list = (from o in c.orders select { $named }) } }",
            "q_result_list"
        ),
        (
            "query q() { from c in Customer select { c.id; list = (from o in c.orders select o { id; $named }) } }",
            "q_result_list"
        ),
        (
            "query q() { let list = (from o in Order select { $named }); select { a = list; b = list } }",
            "q_result_a"
        ),
        (
            "query q() { let list = (from o in Order select o { id; $named }); select { a = list; b = list } }",
            "q_result_a"
        ),
        (
            "query q() { from c in Customer select { c.id; item = c.by_id[1] { id; $owned } } }",
            "q_result_item"
        ),
        (
            "query q() { let list = (from c in Customer select { c.id; item = c.by_id[1] { id; $owned } }); select { a = list; b = list } }",
            "q_result_a_item"
        ),
        ("view V { from o in Order select { $named } }", null),
        ("view V { from o in Order select o { id; $named } }", null),
        ("view V { from e in $source select { $listed } }", null),
        ("query q() { from e in $source select { $listed } }", "q_result"),
        ("query q() { from e in $source select { $listed; x = e.total } }", "q_result"),
        ("query q() { from e in $source select e }", "q_result"),
        ("query q() { from e in $source also $source select e }", "q_result"),
        ("query q() { from e in $source select e { $alone } }", "q_result"),
        ("query q() { let rows = $source; from e in rows select { $listed } }", "q_result"),
        ("query q() { let rows = $source; from e in rows select e }", "q_result"),
        ("query q() { select (from e in $source select { $listed }) }", "q_result"),
        (
            "query q() { from c in Customer select { c.id; list = (from e in $source select { $listed }) } }",
            "q_result_list"
        ),
        (
            "query q() { from c in Customer select { c.id; list = (from e in $source select e) } }",
            "q_result_list"
        ),
        (
            "query q() { from c in Customer select { c.id; list = (from e in $source select e { $alone }) } }",
            "q_result_list"
        ),
    ];

    private static readonly (string Unit, string Own)[] TypesOfTheUser =
    [
        ("query q() { from o in Order select { $named } into My.Type }", "q_result"),
        ("query q() { select { $numbers } into My.Type }", "q_result"),
        ("query q() { select (from o in Order select { $named } into My.Type) }", "q_result"),
        (
            "query q() { from r in Order group r by r.id, r.total into o select { $named } into My.Type }",
            "q_result"
        ),
        ("query q() { from o in Order select o { id; $named } into My.Type }", "q_result"),
        (
            "query q() { from o in Order select o { id; customer: { id; $named } into My.Type } }",
            "q_result_customer"
        ),
        (
            "query q() { from o in Order select o { id; lines: { id; $named } into My.Type } }",
            "q_result_lines"
        ),
        (
            "query q() { from c in Customer select { c.id; list = (from o in c.orders select { $named } into My.Type) } }",
            "q_result_list"
        ),
        (
            "query q() { from c in Customer select { c.id; list = (from o in c.orders select o { id; $named } into My.Type) } }",
            "q_result_list"
        ),
        (
            "query q() { let list = (from o in Order select { $named } into My.Type); select { a = list; b = list } }",
            "q_result_a"
        ),
        (
            "query q() { from c in Customer select { c.id; item = c.by_id[1] { id; $owned } into My.Type } }",
            "q_result_item"
        ),
        (
            "query q() { from e in $source select { $listed; x = e.total } into My.Type }",
            "q_result"
        ),
        ("query q() { from e in $source select e { $alone } into My.Type }", "q_result"),
        (
            "query q() { from c in Customer select { c.id; list = (from e in $source select e { $alone } into My.Type) } }",
            "q_result_list"
        ),
    ];

    // The members of a source are of no record.
    private static readonly (string Unit, string Own)[] NoRecords =
    [
        ("query q() { from e in $source select { e.total } }", "q_result"),
        ("query q() { from e in $source select { x = e.equals } }", "q_result"),
        ("query q() { select count(from o in Order select { $named }) }", "q_result"),
        ("query q() { select count(from e in $source select { $listed }) }", "q_result"),
    ];

    public static IEnumerable<(string Unit, string? Own)> Refused() => Records;

    public static IEnumerable<(string Unit, string Own)> Taken() =>
        TypesOfTheUser.Concat(NoRecords);

    [Test]
    [MethodDataSource(nameof(Refused))]
    public async Task Each_name_that_no_record_can_have_is_refused_once(string unit, string? own)
    {
        string[] words = own is null ? Words : [.. Words, own];
        var diagnostics = Diagnostics(Schema + Written(unit, words));

        await Assert.That(diagnostics.Select(x => x.Id).Distinct()).IsEquivalentTo(["ORM115"]);

        var messages = diagnostics.Select(x => x.GetMessage(CultureInfo.InvariantCulture)).ToList();

        await Assert.That(messages).Count().IsEqualTo(words.Length);

        foreach (var word in words)
        {
            await Assert.That(messages.Count(x => x.Contains($"'{word}'"))).IsEqualTo(1);
        }
    }

    [Test]
    [MethodDataSource(nameof(Taken))]
    public async Task Each_of_them_is_taken_where_no_record_is_made(string unit, string own)
    {
        string[] words = [.. Words, own];
        var goql = Schema + Written(unit, words);

        await Assert.That(Diagnostics(goql)).IsEmpty();

        var parameters = words.Concat(["id", "x"]).Select(x => $"int {PascalCase(x)} = 0");

        var type =
            $"namespace My {{ public sealed class Type({string.Join(", ", parameters)}) {{ public int Sum => Id + X; }} }}";

        await Assert.That(GeneratedCodeCompilation.Errors(goql, type)).IsEmpty();
    }

    [Test]
    [Arguments("view V { from o in Order select { v = o.id } }")]
    [Arguments("view V { from o in Order select o { id; v = o.total } }")]
    [Arguments("view V { from e in (from o in Order select { v = o.id }) select { e.v } }")]
    public async Task Member_with_the_name_of_its_view_is_refused(string unit) =>
        await Assert.That(Diagnostics(Schema + unit).Select(x => x.Id)).IsEquivalentTo(["ORM115"]);

    // What is told says what to write: a query of another name would not help.
    [Test]
    [Arguments(
        "query q() { from e in (from o in Order select { equals = o.id }) select { e.equals } }"
    )]
    [Arguments("query q() { from o in Order select o { id; equals = o.total } }")]
    [Arguments(
        "query q() { select (from e in (from o in Order select { equals = o.id }) select { e.equals }) }"
    )]
    public async Task Refusal_says_to_write_another_name(string unit)
    {
        var message = Diagnostics(Schema + unit).Single().GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(message).Contains("write another name before '='");
        await Assert.That(message).DoesNotContain("once");
    }

    [Test]
    [Arguments("query q() { from o in Order select { $ } into My.Type }")]
    [Arguments("query q() { from o in Order select o { $ } into My.Type }")]
    [Arguments("query q() { from o in Order select o { id; customer: { $ } into My.Type } }")]
    [Arguments("query q() { select (from o in Order select { $ } into My.Type) }")]
    [Arguments("query q() { select (from o in Order select o { $ } into My.Type) }")]
    public async Task Type_of_the_user_takes_no_repeated_name_and_none_that_is_no_name(string unit)
    {
        var repeated = unit.Replace("$", "clone = o.id; clone = o.total", StringComparison.Ordinal);
        var nameless = unit.Replace("$", "_ = o.id", StringComparison.Ordinal);

        await Assert
            .That(Diagnostics(Schema + repeated).Select(x => x.Id))
            .IsEquivalentTo(["ORM028"]);

        await Assert
            .That(Diagnostics(Schema + nameless).Select(x => x.Id))
            .IsEquivalentTo(["ORM115"]);
    }

    // The name is wrong at the entity, for every unit, and is said there alone.
    [Test]
    [Arguments("query q() { from o in Named select { o.equals } }")]
    [Arguments("query q() { from o in Named select o { equals } }")]
    [Arguments("query q() { select (from o in Named select { o.equals }) }")]
    [Arguments("mutation m() { delete Named o where o.id == 1 returning one { o.equals; o.id } }")]
    public async Task Member_of_an_entity_is_refused_at_the_entity_alone(string unit)
    {
        var goql = $"{Schema}entity Named {{ id: Int @primary; equals: Int }}\n{unit}";
        var diagnostic = Diagnostics(goql).Single();

        await Assert.That(diagnostic.Id).IsEqualTo("ORM115");

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .Contains("entity 'Named'");
    }

    private static string Written(string unit, string[] words) =>
        unit.Replace(
                "$source",
                $"(from r in Order select {{ {Members(words, x => $"{x} = r.id")}; r.total }})",
                StringComparison.Ordinal
            )
            .Replace("$named", Members(words, x => $"{x} = o.id"), StringComparison.Ordinal)
            .Replace("$owned", Members(words, x => $"{x} = c.id"), StringComparison.Ordinal)
            .Replace("$numbers", Members(words, x => $"{x} = 1"), StringComparison.Ordinal)
            .Replace("$listed", Members(words, x => $"e.{x}"), StringComparison.Ordinal)
            .Replace("$alone", Members(words, x => x), StringComparison.Ordinal);

    private static string Members(string[] words, Func<string, string> member) =>
        string.Join("; ", words.Select(member));

    private static string PascalCase(string name) =>
        string.Concat(name.Split('_').Select(x => char.ToUpperInvariant(x[0]) + x[1..]));

    private static ImmutableArray<Diagnostic> Diagnostics(string goql) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", goql))
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult()
            .Diagnostics;
}
