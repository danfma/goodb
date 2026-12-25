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

    // Two checks of one derived name fail on PostgreSQL; a second index of one name is silently not created.
    [Test]
    [Arguments(
        "entity A { K n: Int; constraint check (n > 0); constraint check (n < 9); }",
        "a_check"
    )]
    [Arguments(
        "entity A { K n: Int { constraint check (n > 0); constraint check (n < 9); } }",
        "a_n_check"
    )]
    [Arguments("entity A { K n: Int { constraint min(1); constraint min(2); } }", "a_n_min")]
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
