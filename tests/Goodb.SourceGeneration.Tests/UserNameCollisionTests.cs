using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A parameter or a <c>with</c> binding may have any name: none collides with what the generator writes.</summary>
public sealed class UserNameCollisionTests
{
    private const string Schema = """
        module app;

        entity A {
          id: Int { constraint primary; }
          name: String;
          at: DateTime;
          key: Uuid;
        }

        entity B {
          id: Int { constraint primary; }
          owner: A;
        }

        """;

    [Test]
    [MethodDataSource(nameof(Names))]
    public async Task A_parameter_of_any_name_compiles_in_every_kind_of_unit(string name)
    {
        var units = $$"""
            query fixed_text(@{{name}}: String) {
              from a in A where a.name == @{{name}} select a
            }

            query chosen_text(@other: Uuid, @{{name}}: optional String) {
              from a in A
              where a.name == @{{name}} when @{{name}}
              where a.key == @other
              order by a.name
              select a
            }

            query chosen_value(@{{name}}: optional Int) {
              from a in A where a.id == @{{name}} when @{{name}} select a
            }

            mutation add(@{{name}}: String, @at: DateTime, @key: Uuid) {
              insert A a { a.id = 1 a.name = @{{name}} a.at = @at a.key = @key }
            }

            mutation rename(@{{name}}: DateTime) {
              update A a where a.at == @{{name}} set { a.at = @{{name}} }
              returning a.id
            }

            mutation drop(@{{name}}: Int) {
              delete A a where a.id == @{{name}}
            }

            mutation both(@{{name}}: String, @at: DateTime, @key: Uuid) {
              with first = (insert A a { a.id = 1 a.name = @{{name}} a.at = @at a.key = @key })
              insert B b { b.id = 1 b.owner = first }
            }
            """;

        await Assert.That(Errors(units)).IsEmpty();
    }

    [Test]
    [MethodDataSource(nameof(BindingNames))]
    public async Task A_binding_of_any_name_compiles(string name)
    {
        var units = $$"""
            mutation both(@at: DateTime, @key: Uuid) {
              with {{name}} = (insert A a { a.id = 1 a.name = "x" a.at = @at a.key = @key })
              insert B b { b.id = 1 b.owner = {{name}} }
            }
            """;

        await Assert.That(Errors(units)).IsEmpty();
    }

    // `writer => writer.Write(1, writer)` compiles, and binds the wrong value.
    [Test]
    [Arguments("writer")]
    [Arguments("i")]
    public async Task A_parameter_is_bound_and_not_a_local_of_the_binder(string name)
    {
        var units = $$"""
            query q(@{{name}}: optional String) { from a in A where a.name == @{{name}} when @{{name}} select a }
            mutation u(@{{name}}: Int) { delete A a where a.id == @{{name}} }
            """;

        var generated = string.Concat(
            GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + units))
                .RunGenerators(CSharpCompilation.Create("Test"))
                .GetRunResult()
                .GeneratedTrees.Select(x => x.ToString())
        );

        await Assert.That(generated).Contains($"__writer.Write(1, {name});");
        await Assert.That(generated).Contains($"__writer.Write(++__i, {name});");
    }

    [Test]
    [Arguments("query q(@__session: String) { from a in A where a.name == @__session select a }")]
    [Arguments("query q(@__x: String) { from a in A where a.name == @__x select a }")]
    [Arguments(
        "mutation m() { with __x = (delete A a where a.id == 1) delete A a where a.id == 2 }"
    )]
    public async Task A_name_that_starts_with_two_underscores_is_kept_for_the_generator(string unit)
    {
        var diagnostics = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + unit))
            .RunGenerators(CSharpCompilation.Create("Test"))
            .GetRunResult()
            .Diagnostics;

        var diagnostic = await Assert.That(diagnostics).HasSingleItem();

        await Assert.That(diagnostic!.Id).IsEqualTo("ORM117");
        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .Contains("another name");
    }

    public static IEnumerable<string> Names() =>
        [
            "query",
            "statement",
            "command",
            "cancellationToken",
            "session",
            "sql",
            "conds",
            "p",
            "i",
            "n",
            "Ph",
            "writer",
            "reader",
            "rows",
            "castToUuid",
            "castToDateTime",
            "collateString",
            "statement_first",
            "command_first",
            "class",
            "int",
            "string",
            "default",
            "return",
            "static",
            "this",
            "base",
            "new",
            "null",
            "event",
            "object",
            "await",
            "var",
            "global",
            "_",
            "_x",
        ];

    // `query` and `null` are words of GoodbQL where a binding is named or read.
    public static IEnumerable<string> BindingNames() =>
        Names().Where(x => x is not ("query" or "null"));

    // The units are accepted, so that there is code to compile, and the C# compiler takes it.
    private static IReadOnlyList<Diagnostic> Errors(string units) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + units))
                .RunGenerators(CSharpCompilation.Create("Test"))
                .GetRunResult()
                .Diagnostics,
            .. GeneratedCodeCompilation.Errors(Schema + units, ""),
        ];
}
