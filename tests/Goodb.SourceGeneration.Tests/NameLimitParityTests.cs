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

    // The differ names the key a column declares as the generator names one declared on the entity.
    [Test]
    [Arguments("t", 58)]
    [Arguments("t", 59)]
    [Arguments("t", 63)]
    [Arguments("é", 29)]
    [Arguments("é", 31)]
    [Arguments("é", 40)]
    [Arguments("λ", 33)]
    [Arguments("名", 19)]
    [Arguments("名", 30)]
    [Arguments("😀", 14)]
    [Arguments("😀", 20)]
    public async Task The_generator_and_the_differ_name_the_key_of_a_column_alike(
        string letter,
        int count
    )
    {
        var table = string.Concat(Enumerable.Repeat(letter, count));
        var listed = Generated(
            $$"""module app; @table("{{table}}") @primary(a) entity E { a: Int; }""",
            "ConstraintSnapshotKind.PrimaryKey"
        );

        var diff = SchemaDiffer.Diff(
            Table(table, true),
            Table(
                table,
                false,
                new ConstraintSnapshot(ConstraintSnapshotKind.PrimaryKey, listed, ["a"], null)
            )
        );

        await Assert.That(diff.Operations).IsEmpty();
    }

    // What a database holds of a name of more than one byte to a character: the differ renames one past 63 bytes,
    // however few its characters are.
    [Test]
    [Arguments("é", 28, false)]
    [Arguments("é", 29, true)]
    [Arguments("名", 19, false)]
    [Arguments("名", 20, true)]
    [Arguments("😀", 14, false)]
    [Arguments("😀", 15, true)]
    public async Task The_generator_and_the_differ_count_the_bytes_of_a_name(
        string letter,
        int count,
        bool tooLong
    )
    {
        var column = string.Concat(Enumerable.Repeat(letter, count));
        var recorded = $"e_{column}_key";

        var diff = SchemaDiffer.Diff(Unique(recorded), Unique("short_key"));

        await Assert.That(MappedUniqueName(column) != recorded).IsEqualTo(tooLong);

        await Assert
            .That(diff.Operations.Any(x => x is RenameConstraintOperation))
            .IsEqualTo(tooLong);
    }

    private static SchemaSnapshot Table(
        string name,
        bool keyed,
        params ConstraintSnapshot[] constraints
    ) =>
        new(
            1,
            ["app"],
            [
                new TableSnapshot(
                    "app",
                    name,
                    [new ColumnSnapshot("a", "Int", true, keyed, null)],
                    constraints
                ),
            ]
        );

    private static string GeneratedUniqueName(string column)
    {
        var schema = $$"""module app; entity E { @unique {{column}}: Int; }""";

        return Generated(schema, "ConstraintSnapshotKind.Unique");
    }

    private static string MappedUniqueName(string column) =>
        Generated(
            $$"""module app; entity E { @unique @column("{{column}}") c: Int; }""",
            "ConstraintSnapshotKind.Unique"
        );

    // The name the generated snapshot gives the constraint of that kind.
    private static string Generated(string schema, string kind)
    {
        var result = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", schema))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        var snapshot = result
            .Results[0]
            .GeneratedSources.Single(x => x.HintName == "__GoodbSchemaSnapshot.g.cs")
            .SourceText.ToString();

        return Regex.Match(snapshot, Regex.Escape(kind) + ", \"([^\"]+)\"").Groups[1].Value;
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
