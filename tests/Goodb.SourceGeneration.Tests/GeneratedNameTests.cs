using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A name that C# cannot take where the generator writes it is a build error at the line that declares it.</summary>
public sealed class GeneratedNameTests
{
    private const string Schema = """
        module app;

        entity A { id: Int { constraint primary; } name: String; }
        """;

    [Test]
    [Arguments("query q() { from a in A select {\n a_b = a.id, aB = a.name } }", "ORM028", "'a_b'")]
    [Arguments("query q() { from a in A select {\n x = a.id, x = a.name } }", "ORM028", "'x'")]
    [Arguments("query q() { from a in A select {\n a.name, a.name } }", "ORM028", "'name'")]
    [Arguments("query q() { from a in A select a {\n name name } }", "ORM028", "'name'")]
    [Arguments(
        "mutation u() { delete A a where a.id == @id returning {\n a.name, a.name } }",
        "ORM028",
        "'name'"
    )]
    [Arguments("query q() { from a in A select {\n equals = a.id } }", "ORM115", "'equals'")]
    [Arguments("query q() { from a in A select {\n to_string = a.id } }", "ORM115", "'to_string'")]
    [Arguments(
        "query q() { from a in A select {\n get_hash_code = a.id } }",
        "ORM115",
        "'get_hash_code'"
    )]
    [Arguments("query q() { from a in A select {\n get_type = a.id } }", "ORM115", "'get_type'")]
    [Arguments(
        "query q() { from a in A select {\n equality_contract = a.id } }",
        "ORM115",
        "'equality_contract'"
    )]
    [Arguments(
        "query q() { from a in A select {\n print_members = a.id } }",
        "ORM115",
        "'print_members'"
    )]
    [Arguments(
        "query q() { from a in A select {\n deconstruct = a.id } }",
        "ORM115",
        "'deconstruct'"
    )]
    [Arguments(
        "query q() { from a in A select {\n reference_equals = a.id } }",
        "ORM115",
        "'reference_equals'"
    )]
    [Arguments(
        "query q() { from a in A select {\n memberwise_clone = a.id } }",
        "ORM115",
        "'memberwise_clone'"
    )]
    [Arguments("query q() { from a in A select {\n clone = a.id } }", "ORM115", "'clone'")]
    [Arguments("query q() { from a in A select {\n q_result = a.id } }", "ORM115", "'q_result'")]
    [Arguments("query q() { from a in A select {\n _ = a.id } }", "ORM115", "'_'")]
    [Arguments("query q() { from a in A select {\n _1 = a.id } }", "ORM115", "'_1'")]
    public async Task Result_member_that_C_sharp_cannot_take_is_refused(
        string unit,
        string id,
        string named
    )
    {
        var goql = $"{Schema}\n{unit}".Replace(
            "mutation u()",
            "mutation u(@id: Int)",
            StringComparison.Ordinal
        );

        await AssertRefused(goql, id, named, Lines(Schema) + 2);
    }

    [Test]
    [Arguments("equals", "ORM115")]
    [Arguments("to_string", "ORM115")]
    [Arguments("get_hash_code", "ORM115")]
    [Arguments("get_type", "ORM115")]
    [Arguments("clone", "ORM115")]
    [Arguments("deconstruct", "ORM115")]
    [Arguments("_", "ORM115")]
    [Arguments("a", "ORM115")]
    public async Task Entity_member_that_C_sharp_cannot_take_is_refused(string member, string id)
    {
        var goql =
            $"module app;\nentity A {{ id: Int {{ constraint primary; }}\n {member}: String; }}\n"
            + "query q() { from a in A select a }";

        var diagnostic = await AssertRefused(goql, id, $"'{member}'", 3);

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .Contains($"annotation column(\"{member}\")");
    }

    [Test]
    [Arguments(
        "entity Status { id: Int { constraint primary; }\n status: String; }",
        "ORM115",
        "'status'"
    )]
    [Arguments(
        "entity A { id: Int { constraint primary; } a_b: String;\n aB: String; }",
        "ORM028",
        "'aB'"
    )]
    [Arguments(
        "entity O { id: Int { constraint primary; } }\nentity A { id: Int { constraint primary; } owner: O; owner_id: Int; }",
        "ORM028",
        "'owner_id'"
    )]
    [Arguments(
        "entity O { id: Int { constraint primary; } }\nentity A { id: Int { constraint primary; } ownerId: Int; owner: O; }",
        "ORM028",
        "'owner'"
    )]
    [Arguments(
        "entity O { id: Int { constraint primary; } }  entity A { id: Int { constraint primary; }\n equals: O; }",
        "ORM115",
        "'equals'"
    )]
    [Arguments(
        "abstract entity B {\n clone: Int; }\nentity A extending B { id: Int { constraint primary; } }",
        "ORM115",
        "'clone'"
    )]
    public async Task Entity_whose_members_cannot_be_written_is_refused(
        string entities,
        string id,
        string named
    )
    {
        await AssertRefused($"module app;\n{entities}", id, named, 3);
    }

    [Test]
    public async Task Member_renamed_with_its_column_kept_compiles()
    {
        const string goql = """
            module app;
            entity Status {
              id: Int { constraint primary; }
              label: String { annotation column("status"); }
              same: String { annotation column("equals"); }
            }
            query q() { from s in Status select { is_equal = s.same, label = s.label } }
            query shaped() { from s in Status select s { label same } }
            """;

        await Assert.That(Diagnostics(goql)).IsEmpty();
        await Assert.That(GeneratedCodeCompilation.Errors(goql, "")).IsEmpty();
    }

    [Test]
    [Arguments("query q() { from a in A select a }\nquery q() { from a in A select a }", "ORM057")]
    [Arguments("query q() { from a in A select a }\nquery Q() { from a in A select a }", "ORM057")]
    [Arguments(
        "query a_b() { from a in A select a }\nquery aB() { from a in A select a }",
        "ORM057"
    )]
    [Arguments(
        "mutation m() { insert A a { a.id = 1 a.name = \"a\" } }\nmutation m() { insert A a { a.id = 1 a.name = \"a\" } }",
        "ORM057"
    )]
    [Arguments(
        "query q() { from a in A select a }\nmutation q() { insert A a { a.id = 1 a.name = \"a\" } }",
        "ORM057"
    )]
    [Arguments("\nquery _() { from a in A select a }", "ORM115")]
    [Arguments("\nmutation _() { insert A a { a.id = 1 a.name = \"a\" } }", "ORM115")]
    [Arguments("group g {\n query _() { from a in A select a } }", "ORM115")]
    [Arguments("\nquery app_queries() { from a in A select a }", "ORM115")]
    public async Task Unit_name_that_C_sharp_cannot_take_is_refused(string units, string id)
    {
        var diagnostic = Diagnostics($"{Schema}\n{units}");

        await Assert.That(diagnostic.Select(x => x.Id)).IsEquivalentTo([id]);

        await Assert
            .That(diagnostic[0].Location.GetLineSpan().StartLinePosition.Line)
            .IsEqualTo(Lines(Schema) + 1);

        await Assert
            .That(diagnostic[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("rename");
    }

    [Test]
    public async Task Units_of_one_name_in_two_files_are_refused()
    {
        const string unit = "query q() { from a in A select a }";

        var diagnostics = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText("schema/app.goql", $"{Schema}\n{unit}"),
                new TestAdditionalText("schema/more.goql", $"module app;\n{unit}")
            )
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult()
            .Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).Contains("ORM057");
    }

    [Test]
    [Arguments("ctid: Int;", "'ctid'")]
    [Arguments("xmin: Int;", "'xmin'")]
    [Arguments("xmax: Int;", "'xmax'")]
    [Arguments("cmin: Int;", "'cmin'")]
    [Arguments("cmax: Int;", "'cmax'")]
    [Arguments("tableoid: Int;", "'tableoid'")]
    [Arguments("first: Int { annotation column(\"tableoid\"); }", "'tableoid'")]
    [Arguments("first: A? { annotation column(\"tableoid\"); }", "'tableoid'")]
    public async Task Column_named_like_a_system_column_of_PostgreSQL_is_refused(
        string member,
        string column
    )
    {
        var goql = $"module app;\nentity A {{ id: Int {{ constraint primary; }}\n {member} }}";

        var diagnostic = await AssertRefused(goql, "ORM116", column, 3);

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .Contains("annotation column(");
    }

    [Test]
    [Arguments("toString: String;", "to_string")]
    [Arguments("toString: A?;", "to_string_id")]
    [Arguments("toString: A? { annotation column(\"other\"); }", "other")]
    public async Task A_member_that_has_to_be_renamed_is_told_how_to_keep_its_column(
        string member,
        string column
    )
    {
        var diagnostic = await AssertRefused(
            $"module app;\nentity A {{ id: Int {{ constraint primary; }}\n {member} }}",
            "ORM115",
            "'toString'",
            3
        );

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .Contains($"annotation column(\"{column}\")");
    }

    [Test]
    public async Task Member_named_like_a_system_column_may_have_another_column()
    {
        var goql = """
            module app;
            entity A { id: Int { constraint primary; } xmin: Int { annotation column("version"); } }
            """;

        await Assert.That(Diagnostics(goql)).IsEmpty();
    }

    private static int Lines(string text) => text.Split('\n').Length;

    private static async Task<Diagnostic> AssertRefused(
        string goql,
        string id,
        string named,
        int line
    )
    {
        var diagnostics = Diagnostics(goql);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);
        await Assert.That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture)).Contains(named);

        await Assert
            .That(diagnostics[0].Location.GetLineSpan().StartLinePosition.Line + 1)
            .IsEqualTo(line);

        return diagnostics[0];
    }

    private static ImmutableArray<Diagnostic> Diagnostics(string goql) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", goql))
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult()
            .Diagnostics;
}
