using System.Text.RegularExpressions;
using Goodb.Abstractions.Migrations;
using Goodb.Migrations;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// The generator shortens a constraint name past the bytes PostgreSQL keeps, and the differ renames a recorded name
/// past them. Each states the limit itself, so both are asked about the same names.
/// </summary>
public sealed class NameLimitParityTests
{
    [Test]
    [Arguments(62, false)]
    [Arguments(63, false)]
    [Arguments(64, true)]
    [Arguments(65, true)]
    public async Task The_generator_and_the_differ_cut_names_at_the_same_length(
        int bytes,
        bool tooLong
    )
    {
        // Table `e`, so the name is `e_{column}_key`.
        var column = new string('c', bytes - "e__key".Length);
        var recorded = $"e_{column}_key";

        var diff = SchemaDiffer.Diff(Unique(recorded), Unique("short_key"));

        await Assert.That(GeneratedUniqueName(column) != recorded).IsEqualTo(tooLong);

        await Assert
            .That(diff.Operations.Any(x => x is RenameConstraintOperation))
            .IsEqualTo(tooLong);
    }

    private static string GeneratedUniqueName(string column)
    {
        var schema = $$"""module app; entity E { {{column}}: Int { constraint unique; } }""";

        var result = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", schema))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        var snapshot = result
            .Results[0]
            .GeneratedSources.Single(x => x.HintName == "__GoodbSchemaSnapshot.g.cs")
            .SourceText.ToString();

        return Regex.Match(snapshot, "ConstraintSnapshotKind.Unique, \"([^\"]+)\"").Groups[1].Value;
    }

    private static SchemaSnapshot Unique(string name) =>
        new(
            1,
            ["app"],
            [
                new TableSnapshot(
                    "app",
                    "e",
                    [new ColumnSnapshot("a", "Int", true, false, null)],
                    [new ConstraintSnapshot(ConstraintSnapshotKind.Unique, name, ["a"], null)]
                ),
            ]
        );
}
