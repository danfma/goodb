using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The declaration of an extension of PostgreSQL (043).</summary>
public sealed class ExtensionDeclarationTests
{
    private const string Schema = """
        module app;

        entity E { id: Int @primary; extension: String; }
        """;

    [Test]
    public async Task The_snapshot_carries_each_extension_once()
    {
        var result = Run(
            """
            postgres::extension unaccent @schema("public");
            postgres::extension "uuid-ossp";
            postgres::extension unaccent;
            postgres::extension pg_trgm @schema("ext");

            query q() { from extension in E select { extension.extension } }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var snapshot = SnapshotOf(result);

        await Assert.That(snapshot).Contains("new(\"unaccent\", \"public\")");
        await Assert.That(snapshot).Contains("new(\"uuid-ossp\", \"public\")");
        await Assert.That(snapshot).Contains("new(\"pg_trgm\", \"ext\")");
        await Assert.That(snapshot.Split("\"unaccent\"").Length).IsEqualTo(2);
    }

    [Test]
    [Arguments("extension unaccent;")]
    [Arguments("sqlite::extension unaccent;")]
    public async Task Without_postgres_it_says_what_to_write(string declaration)
    {
        var result = Run(declaration);

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM385"]);
        await Assert.That(Messages(result)).Contains("'postgres::extension'");
    }

    [Test]
    public async Task A_word_that_is_no_database_is_reported()
    {
        var result = Run("mysql::extension unaccent;");

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM380"]);
    }

    [Test]
    [Arguments("postgres::extension \"\";")]
    [Arguments("postgres::extension \"a\tb\";")]
    [Arguments(
        "postgres::extension \"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\";"
    )]
    [Arguments("postgres::extension a @schema(\"a	b\");")]
    [Arguments("postgres::extension \" \";")]
    [Arguments("postgres::extension a @schema(\"  \");")]
    public async Task A_name_that_cannot_be_used_is_reported(string declaration)
    {
        var result = Run(declaration);

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM386"]);
    }

    [Test]
    public async Task Two_schemas_are_one_error_that_names_both_places()
    {
        var result = Run(
            """
            postgres::extension unaccent;
            postgres::extension unaccent @schema("ext");
            """
        );

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM387"]);
        await Assert.That(Messages(result)).Contains("'public' at schema/app.goql(4)");
        await Assert.That(Messages(result)).Contains("'ext' at schema/app.goql(5)");
    }

    [Test]
    public async Task Another_annotation_is_refused()
    {
        var result = Run("postgres::extension unaccent @unique;");

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM036"]);
    }

    private static string SnapshotOf(GeneratorDriverRunResult result) =>
        result
            .Results[0]
            .GeneratedSources.Single(x => x.HintName == "__GoodbSchemaSnapshot.g.cs")
            .SourceText.ToString();

    private static string[] Ids(GeneratorDriverRunResult result) =>
        [.. result.Diagnostics.Select(x => x.Id)];

    private static string Messages(GeneratorDriverRunResult result) =>
        string.Join(
            '\n',
            result.Diagnostics.Select(x =>
                x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)
            )
        );

    private static GeneratorDriverRunResult Run(string rest) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", $"{Schema}\n{rest}"))
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult();
}
