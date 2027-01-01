using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A scalar without <c>@csharp</c> is a parameter type, of the C# type of its base (045).</summary>
public sealed class ScalarParameterTests
{
    private const string Schema = """
        module app

        alias Text = String

        scalar AccountId extending Uuid
        scalar Name extending Text @max_length(3)
        scalar Rank extending Int @min(0)
        alias Title = Name

        entity Account { id: AccountId @primary; name: Name; rank: Rank?; tags: List<String> }
        """;

    private const string Units = """
        module app

        stream query by_id(id: AccountId) { from a in Account where a.id == id select a }

        stream query by_name(name: Title, rank: Rank? = null) {
          from a in Account
          where a.name == name
          where a.rank == rank when rank
          select a
        }

        stream query by_names(names: List<Name>, ranks: List<Rank>) {
          from a in Account
          where a.name in names || a.rank in ranks
          select a
        }

        stream query page(rank: Rank) { from a in Account order by a.id take rank select a }

        mutation retag(id: AccountId, tags: List<Name>) {
          update Account a where a.id == id set { a.tags = tags } returning one a
        }
        """;

    private const string Use = """
        namespace Use
        {
            using Schema.App;

            public static class Uses
            {
                public static async System.Threading.Tasks.Task All(Goodb.Abstractions.Sessions.ISession session)
                {
                    await foreach (var a in session.ById(System.Guid.NewGuid())) { }
                    await foreach (var a in session.ByName("a", (int?)1)) { }
                    await foreach (var a in session.ByNames(["a"], [1])) { }
                    await foreach (var a in session.Page(1)) { }
                    await session.Retag(System.Guid.NewGuid(), ["a"]);
                }
            }
        }
        """;

    [Test]
    public async Task Parameter_is_of_the_type_of_the_base_in_any_file_of_the_module()
    {
        var errors = GeneratedCodeCompilation.Errors(
            [
                new TestAdditionalText("schema/app0.goql", Schema),
                new TestAdditionalText("schema/app1.goql", Units),
            ],
            Use
        );

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    // Which of the two bases the parameter would have is nothing that the build can choose.
    [Test]
    public async Task Scalar_that_two_files_declare_over_two_bases_is_no_parameter_type()
    {
        var driver = GeneratorTestHarness.CreateDriver([
            new TestAdditionalText("schema/app0.goql", "module app\nscalar Key extending Int"),
            new TestAdditionalText("schema/app1.goql", "module app\nscalar Key extending Long"),
            new TestAdditionalText(
                "schema/app2.goql",
                "module app\nentity A { id: Int @primary }\nstream query q(key: Key) { from a in A select a }"
            ),
        ]);

        var diagnostics = driver
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;

        await Assert
            .That(diagnostics.Select(x => x.Id).SequenceEqual(["ORM660", "ORM660"]))
            .IsTrue();
    }

    // What is refused is told where it is declared, and the unit that uses it is given up, not read as one of the base.
    [Test]
    public async Task Scalar_whose_csharp_type_is_refused_is_no_parameter_of_its_base()
    {
        var driver = GeneratorTestHarness.CreateDriver([
            new TestAdditionalText(
                "schema/app0.goql",
                "module app\nscalar Key extending Int @csharp(\"Domain.class\")"
            ),
            new TestAdditionalText(
                "schema/app1.goql",
                "module app\nentity A { id: Int @primary }\nstream query picked(key: Key) { from a in A where a.id == key select a }"
            ),
        ]);

        var result = driver.RunGenerators(CSharpCompilation.Create("Tests")).GetRunResult();
        var written = string.Join('\n', result.GeneratedTrees.Select(x => x.ToString()));

        await Assert.That(result.Diagnostics.Select(x => x.Id).SequenceEqual(["ORM395"])).IsTrue();
        await Assert.That(written).DoesNotContain("Picked(");
    }

    // A parameter would be of the base of the scalar where a member of another file is of the type of the language.
    [Test]
    [Arguments("scalar Int extending String", "Int")]
    [Arguments("scalar List extending String", "List")]
    [Arguments("scalar A extending String", "A")]
    [Arguments(
        "scalar Int extending String @csharp(\"Domain.Number\", converter: \"App.NumberConverter\")",
        "Int"
    )]
    public async Task Scalar_of_a_name_that_something_else_has_is_refused(
        string scalar,
        string name
    )
    {
        var diagnostics = Diagnostics(
            "module app\n" + scalar,
            "module app\nentity A { id: Int @primary; code: String }\nstream query q(id: Int) { from a in A where a.id == id select a }"
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM323"]);
        await Assert.That(diagnostics[0].ToString()).Contains($"'{name}'");
    }

    // The scalar is told where it is declared, and the units that do not use it stay.
    [Test]
    [Arguments("alias Broken = Missing\nscalar Key extending Broken", "ORM320")]
    [Arguments("scalar Key extending Missing", "ORM033")]
    public async Task Scalar_without_a_base_is_told_once(string declarations, string told)
    {
        var files = new[]
        {
            "module app\n" + declarations,
            "module app\nentity A { id: Int @primary }\nstream query picked(key: Key) { from a in A where a.id == key select a }\nstream query kept() { from a in A select a }",
        };

        await Assert.That(Diagnostics(files).Select(x => x.Id)).IsEquivalentTo([told]);
    }

    [Test]
    public async Task Scalar_that_one_file_declares_without_a_base_has_that_of_the_other()
    {
        var diagnostics = Diagnostics(
            "module app\nscalar Key extending Missing",
            "module app\nscalar Key extending Int",
            "module app\nentity A { id: Int @primary }\nstream query picked(key: Key) { from a in A where a.id == key select a }"
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM033"]);
    }

    private static Diagnostic[] Diagnostics(params string[] files) =>
        [
            .. GeneratorTestHarness
                .CreateDriver([
                    .. files.Select((x, i) => new TestAdditionalText($"schema/app{i}.goql", x)),
                ])
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .Diagnostics,
        ];
}
