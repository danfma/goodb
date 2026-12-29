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
    private const string Key = "id: Int @primary;";

    // A second index of one name is silently not created.
    [Test]
    [Arguments("entity A { K b_c: Int @unique; } entity A_b { K c: Int @unique; }", "a_b_c_key")]
    [Arguments("entity A { K n: Int; m: Int; rules { check(n > m); check(n < m); } }", "a_check")]
    [Arguments("entity A { K n: Int @check(n > 0) @check(n < 9); }", "a_n_check")]
    [Arguments("entity A { K n: Int @min(1, name: \"a_n_max\") @max(2); }", "a_n_max")]
    [Arguments(
        "entity T { K a_b: Int; c: Int; b_c: Int; a: Int; rules { unique(a_b, c); unique(a, b_c); } }",
        "t_a_b_c_key"
    )]
    [Arguments(
        "entity A { K n: Int; m: Int; rules { check(n > m); check(n < m, name: \"a_check\"); } }",
        "a_check"
    )]
    [Arguments("entity A { K n: Int @unique(name: \"a\"); }", "a")]
    [Arguments("entity A { K n: Int @unique(name: \"a_pkey\"); }", "a_pkey")]
    [Arguments("entity A { K n: Int @unique(name: \"B\"); } entity B { K }", "b")]
    public async Task Two_tables_or_constraints_of_one_name_are_refused(string schema, string name)
    {
        var diagnostics = Diagnostics(schema);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM032"]);
        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture).ToLowerInvariant())
            .Contains($"'{name}'");
    }

    // Moving a key of one member between the member and the entity is no change, however long the table name.
    [Test]
    [Arguments("entity A { a: Int @primary; }")]
    [Arguments(
        "abstract entity Base { a: Int; } @table(\"{0}\") entity A extending Base { rules { primary(a); } }"
    )]
    public async Task A_key_of_one_member_has_one_name_wherever_it_is_declared(string declaration)
    {
        var table = new string('t', 60);

        var source = declaration.Contains("{0}", StringComparison.Ordinal)
            ? $"module app; {declaration.Replace("{0}", table)}"
            : $$"""module app; @table("{{table}}") {{declaration}}""";

        var result = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        var generated = string.Concat(result.GeneratedTrees.Select(x => x.ToString()));

        await Assert.That(generated).DoesNotContain(table + "_");
    }

    // A constraint counts in the names of its table, whatever its kind, and a foreign key has one too.
    [Test]
    [Arguments("entity A { K n: Int @unique(name: \"x\") @check(n > 0, name: \"x\"); }", "x")]
    [Arguments(
        "entity B { K } entity A { K b: B; n: Int @check(n > 0, name: \"a_b_id_fkey\"); }",
        "a_b_id_fkey"
    )]
    [Arguments(
        "entity B { K } entity A { K b: B; n: Int @unique(name: \"a_b_id_fkey\"); }",
        "a_b_id_fkey"
    )]
    public async Task Constraints_of_a_table_share_its_names(string schema, string name)
    {
        var diagnostics = Diagnostics(schema);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM032"]);
        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains($"'{name}'");
    }

    // PostgreSQL cuts both tables to one name, so only another table name helps.
    [Test]
    public async Task Two_tables_that_are_one_once_cut_are_reported_as_one_table_and_nothing_else()
    {
        var stem = new string('t', 63);

        var diagnostics = Diagnostics(
            $$"""@table("{{stem}}a") entity A { K } @table("{{stem}}b") entity B { K }"""
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM013"]);
    }

    // PostgreSQL shortens the name it gives the key of a column, so it is not the name of the table.
    [Test]
    public async Task The_key_of_a_table_with_the_longest_name_is_not_the_table()
    {
        var name = new string('t', 63);

        await Assert.That(Diagnostics($$"""@table("{{name}}") entity A { K }""")).IsEmpty();
    }

    [Test]
    [Arguments("entity A { K n: Int @unique; }")]
    [Arguments("entity A { K n: Int @check(n > 0) @check(n < 9, name: \"n_small\"); }")]
    [Arguments("entity A { K n: Int @check(n > 0); } entity B { K n: Int @check(n > 0); }")]
    [Arguments(
        "entity A { K n: Int @check(n > 0, name: \"positive\"); } entity B { K n: Int @check(n > 0, name: \"positive\"); }"
    )]
    public async Task Names_that_do_not_clash_are_accepted(string schema)
    {
        await Assert.That(Diagnostics(schema)).IsEmpty();
    }

    [Test]
    [Arguments("entity A { K n: Int @primary; }", "ORM036")]
    [Arguments("entity A { K n: Int @primary; }", "ORM036")]
    [Arguments(
        "entity A { a: Int; b: Int; c: Int; rules { primary(a, b); primary(b, c); } }",
        "ORM107"
    )]
    [Arguments("entity A { n: Int; rules { primary(n, n); } }", "ORM036")]
    [Arguments("entity A { K n: Int; rules { unique(n, n); } }", "ORM036")]
    [Arguments("entity A { id: Int? @primary; n: Int; }", "ORM036")]
    [Arguments("entity A { a: Int; b: Int?; rules { primary(a, b); } }", "ORM036")]
    [Arguments("entity A { }", "ORM133")]
    [Arguments("entity A { bs: Set<B>; } entity B { K a: A?; }", "ORM133")]
    [Arguments("entity A { K v: Bool @concurrency; }", "ORM030")]
    [Arguments("entity A { K v: String @concurrency; }", "ORM030")]
    [Arguments("entity A { K v: Uuid @concurrency; }", "ORM030")]
    [Arguments("entity A { K v: Date @concurrency; }", "ORM030")]
    [Arguments("entity A { K v: Time @concurrency; }", "ORM030")]
    [Arguments("entity A { K v: DateTime @concurrency; }", "ORM030")]
    [Arguments("entity A { K v: LocalDateTime @concurrency; }", "ORM030")]
    [Arguments("entity A { K \nn: Int @column(\"x\ny\"); }", "ORM036")]
    [Arguments("@table(\"x\ny\") entity A { K }", "ORM036")]
    [Arguments("@table(\"x\", schema: \"x\ny\") entity A { K }", "ORM036")]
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
                $"entity A {{ K s: String @one_of(\"a{lineBreak}b\") @check(s != \"c{lineBreak}d\"); }}"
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
