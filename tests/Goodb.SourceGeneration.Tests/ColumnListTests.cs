using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The columns of a statement are named one by one, whatever the table of the database holds.</summary>
public sealed partial class ColumnListTests
{
    private static readonly string[] SchemaDirectories =
    [
        "samples/Goodb.Sample.Quickstart/schema",
        "tests/Goodb.Aot.SmokeTests/schema",
        "tests/Goodb.Benchmarks/schema",
        "tests/Goodb.Benchmarks.PostgreSql/schema",
        "tests/Goodb.FunctionalTests/Domain",
        "tests/Goodb.Provider.PostgreSql.Tests/schema",
        "tests/Goodb.Providers.ConformanceTests/schema",
    ];

    [Test]
    public async Task No_statement_of_the_test_schemas_stands_for_columns_with_a_star()
    {
        var root = RepositoryRoot();

        var statements = SchemaDirectories
            .SelectMany(x => StringLiterals(Path.Combine(root, x)))
            .ToList();

        // Without a paged read of a collection, the derived table that could hold a star is not there.
        await Assert.That(statements.Any(x => x.Contains("FROM (SELECT "))).IsTrue();
        await Assert.That(statements.Where(HasColumnStar)).IsEmpty();
    }

    [Test]
    public async Task The_derived_table_of_a_page_names_every_column_the_entity_declares()
    {
        var generated = UnitRun.Generated(
            "query q() { from a in Article order by a.words take 2 select a { title, tags: { id, label } } }"
        );

        await Assert
            .That(generated)
            .Contains(
                "FROM (SELECT \"a\".\"id\", \"a\".\"title\", \"a\".\"words\", \"a\".\"rating\", \"a\".\"price\", "
                    + "\"a\".\"done\", \"a\".\"created\", \"a\".\"order\", \"a\".\"writer_id\", \"a\".\"editor_id\" FROM "
            );
    }

    // A star after 'SELECT', 'RETURNING', a comma or the dot of an alias; a product has an operand before it.
    [GeneratedRegex(@"\.\*|(\bSELECT|\bRETURNING|,)\s*\*", RegexOptions.IgnoreCase)]
    private static partial Regex ColumnStar();

    // What a text of the schema says, such as a pattern, is not SQL.
    [GeneratedRegex("'(?:[^']|'')*'")]
    private static partial Regex QuotedText();

    private static bool HasColumnStar(string statement) =>
        ColumnStar().IsMatch(QuotedText().Replace(statement, "''"));

    private static IEnumerable<string> StringLiterals(string directory)
    {
        var files = Directory
            .GetFiles(directory, "*.goql")
            .Order(StringComparer.Ordinal)
            .Select(x => new TestAdditionalText(x, File.ReadAllText(x)))
            .ToArray<AdditionalText>();

        var result = GeneratorTestHarness
            .CreateDriver(files)
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        var errors = result.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error).ToList();

        if (files.Length == 0 || errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"'{directory}' does not generate: {string.Join("\n", errors)}"
            );
        }

        return result
            .GeneratedTrees.SelectMany(x => x.GetRoot().DescendantTokens())
            .Select(x => x.Value)
            .OfType<string>();
    }

    private static string RepositoryRoot([CallerFilePath] string testFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testFile)!, "..", ".."));
}
