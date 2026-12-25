using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Schemas whose tables a database would refuse to create, or create without a constraint.</summary>
public sealed class SchemaKeyAndNameTests
{
    private const string Key = "id: Int { constraint primary; }";

    // A second index of one name is silently not created.
    [Test]
    [Arguments(
        "entity T { K a_b: Int; c: Int; b_c: Int; constraint unique on (a_b, c); constraint unique on (a, b_c); a: Int; }",
        "t_a_b_c_key"
    )]
    [Arguments(
        "entity A { K b_c: Int { constraint unique; } } entity A_b { K c: Int { constraint unique; } }",
        "a_b_c_key"
    )]
    [Arguments("entity A { K n: Int { constraint unique as a; } }", "a")]
    [Arguments("entity A { K n: Int { constraint unique as a_pkey; } }", "a_pkey")]
    [Arguments("entity A { K n: Int { constraint unique as B; } } entity B { K }", "b")]
    public async Task Two_tables_or_constraints_of_one_name_are_refused(string schema, string name)
    {
        var diagnostics = Diagnostics(schema);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM032"]);
        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture).ToLowerInvariant())
            .Contains($"'{name}'");
    }

    [Test]
    [Arguments(
        "entity A { K n: Int { constraint unique; constraint unique; } constraint unique on (n); }"
    )]
    [Arguments(
        "entity A { K n: Int; constraint check (n > 0); constraint check (n < 9) as n_small; }"
    )]
    [Arguments(
        "entity A { K n: Int; constraint check (n > 0); } entity B { K n: Int; constraint check (n > 0); }"
    )]
    public async Task Names_that_do_not_clash_are_accepted(string schema)
    {
        await Assert.That(Diagnostics(schema)).IsEmpty();
    }

    [Test]
    [Arguments("entity A { K n: Int { constraint primary; } }", "ORM036")]
    [Arguments("entity A { K n: Int; constraint primary on (n); }", "ORM036")]
    [Arguments(
        "entity A { a: Int; b: Int; constraint primary on (a); constraint primary on (b); }",
        "ORM036"
    )]
    [Arguments("entity A { n: Int; constraint primary on (n, n); }", "ORM036")]
    [Arguments("entity A { K n: Int; constraint unique on (n, n); }", "ORM036")]
    [Arguments("entity A { id: Int? { constraint primary; } n: Int; }", "ORM036")]
    [Arguments("entity A { a: Int; b: Int?; constraint primary on (a, b); }", "ORM036")]
    [Arguments("entity A { }", "ORM133")]
    [Arguments("entity A { bs: Set<B>; } entity B { K a: A?; }", "ORM133")]
    [Arguments("entity A { K v: Bool { constraint concurrency; } }", "ORM030")]
    [Arguments("entity A { K v: Uuid { constraint concurrency; } }", "ORM030")]
    [Arguments("entity A { K v: Date { constraint concurrency; } }", "ORM030")]
    [Arguments("entity A { K v: Time { constraint concurrency; } }", "ORM030")]
    [Arguments("entity A { K v: DateTime { constraint concurrency; } }", "ORM030")]
    [Arguments("entity A { K v: LocalDateTime { constraint concurrency; } }", "ORM030")]
    [Arguments("entity A { K n: Int { annotation column(\"x\ny\"); } }", "ORM036")]
    [Arguments("entity A db(\"x\ny\") { K }", "ORM036")]
    public async Task A_table_that_cannot_be_created_is_refused(string schema, string id)
    {
        await Assert.That(Diagnostics(schema).Select(x => x.Id)).Contains(id);
    }

    // A line break inside a literal of a constraint stays in the SQL, and the generated C# holds it.
    [Test]
    [Arguments("\n")]
    [Arguments("\r\n\n")]
    [Arguments("\r")]
    [Arguments("\u2028")]
    public async Task A_literal_over_two_lines_compiles(string lineBreak)
    {
        var errors = GeneratedCodeCompilation.Errors(
            Source(
                $"entity A {{ K s: String {{ constraint one_of(\"a{lineBreak}b\"); }} constraint check (s != \"c{lineBreak}d\"); }}"
            ),
            string.Empty
        );

        await Assert.That(errors).IsEmpty();
    }

    // The name is what a migration recorded, so the first keeps it and one added later changes no other.
    [Test]
    [Arguments("constraint check (n > 0); constraint check (n < 9);", "a_check,a_check_1")]
    [Arguments(
        "constraint check (n > 0); constraint check (n < 9); constraint check (n != 5);",
        "a_check,a_check_1,a_check_2"
    )]
    [Arguments("constraint check (n > 0); constraint check (n > 0);", "a_check")]
    [Arguments(
        "constraint check (n > 0) as a_check; constraint check (n < 9);",
        "a_check,a_check_1"
    )]
    [Arguments(
        "constraint check (n < 9); constraint check (n > 0) as A_CHECK;",
        "a_check_1,A_CHECK"
    )]
    public async Task Checks_of_one_entity_have_a_name_each(string checks, string names)
    {
        await Assert.That(CheckNames($"entity A {{ K n: Int; {checks} }}")).IsEqualTo(names);
    }

    // A name written on a key or a unique constraint is taken too.
    [Test]
    [Arguments("m: Int; constraint unique on (n, m) as a_check; constraint check (n > 0);")]
    [Arguments("m: Int; constraint check (n > 0); constraint primary on (m) as a_check;")]
    public async Task A_check_does_not_take_the_name_written_on_a_key(string members)
    {
        var schema = members.Contains("primary", StringComparison.Ordinal)
            ? $"entity A {{ n: Int; {members} }}"
            : $"entity A {{ K n: Int; {members} }}";

        await Assert.That(CheckNames(schema)).IsEqualTo("a_check_1");
    }

    [Test]
    [Arguments("constraint check (n > 0); constraint check (n < 9);", "a_n_check,a_n_check_1")]
    [Arguments("constraint min(1); constraint min(2);", "a_n_min,a_n_min_1")]
    public async Task Checks_of_one_member_have_a_name_each(string checks, string names)
    {
        await Assert.That(CheckNames($"entity A {{ K n: Int {{ {checks} }} }}")).IsEqualTo(names);
    }

    // Past the 63 bytes of PostgreSQL the names would be one again.
    [Test]
    public async Task A_numbered_check_name_stays_within_63_bytes()
    {
        var entity = "E" + new string('e', 70);

        var names = CheckNames(
                $"entity {entity} {{ K n: Int; constraint check (n > 0); constraint check (n < 9); }}"
            )
            .Split(',');

        await Assert.That(names.Distinct().Count()).IsEqualTo(2);
        await Assert.That(names.Max(x => x.Length)).IsLessThanOrEqualTo(63);
    }

    private static string CheckNames(string declarations)
    {
        var result = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Source(declarations)))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        var binding = result
            .Results[0]
            .GeneratedSources.Single(x =>
                x.HintName.EndsWith("Binding.g.cs", StringComparison.Ordinal)
            )
            .SourceText.ToString();

        // The DDL of PostgreSQL comes first.
        var createTable = binding[binding.IndexOf("CREATE TABLE", StringComparison.Ordinal)..]
            .Split("\"\"\"")[0];

        return string.Join(
            ',',
            System
                .Text.RegularExpressions.Regex.Matches(createTable, "CONSTRAINT \"([^\"]*)\" CHECK")
                .Select(x => x.Groups[1].Value)
        );
    }

    private static string Source(string declarations) =>
        "module app;\n" + declarations.Replace(" K ", " " + Key + " ", StringComparison.Ordinal);

    private static System.Collections.Immutable.ImmutableArray<Diagnostic> Diagnostics(
        string declarations
    ) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Source(declarations)))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;
}
