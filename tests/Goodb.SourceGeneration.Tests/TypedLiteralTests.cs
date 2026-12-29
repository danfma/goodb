using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A text is a value of a Uuid, a date or a time where it is written as one is (033).</summary>
public sealed class TypedLiteralTests
{
    private const string Schema = """
        module app;

        scalar Ticket extending Uuid;

        entity Moment {
          id: Int @primary;
          key: Uuid;
          ticket: Ticket;
          at: DateTime;
          wall: LocalDateTime;
          day: Date;
          hour: Time;
          seen: DateTime?;
          title: String;
          letter: Char;
        }
        """;

    [Test]
    [Arguments("m.key == \"0F8FAD5B-d9cb-469f-a165-70867728950e\"")]
    [Arguments("m.ticket != \"0f8fad5b-d9cb-469f-a165-70867728950e\"")]
    [Arguments("m.at > \"2024-01-31T13:45:00Z\"")]
    [Arguments("m.at <= \"2024-01-31 10:45:00.1234567-03:00\"")]
    [Arguments("\"2024-01-31T13:45Z\" < m.seen")]
    [Arguments("m.wall >= \"2024-01-31T13:45:00\"")]
    [Arguments("m.day == \"2024-02-29\"")]
    [Arguments("m.hour < \"00:00\"")]
    [Arguments("m.day in [\"2024-01-01\", \"2024-01-02\"]")]
    [Arguments("m.day == (m.id == 1 ? \"2024-01-01\" : \"2024-01-02\")")]
    [Arguments("(m.seen ?? \"2024-01-01T00:00:00Z\") > m.at")]
    [Arguments("m.title == \"2024-01-01\" && m.letter == \"x\"")]
    public async Task A_text_of_the_form_of_the_type_compiles(string predicate)
    {
        var run = RunOf(Query(predicate));

        await Assert.That(run.Diagnostics).IsEmpty();
        await Assert.That(run.CompilationErrors).IsEmpty();
    }

    [Test]
    [Arguments("m.key == \"nope\"", "ORM270", "\"nope\"", "0f8fad5b-d9cb-469f-a165-70867728950e")]
    [Arguments("m.ticket == \"1\"", "ORM270", "\"1\"", "0f8fad5b-d9cb-469f-a165-70867728950e")]
    [Arguments("m.at == \"2024-01-31T13:45:00\"", "ORM271", "\"2024-01-31T13:45:00\"", "offset")]
    [Arguments("m.at == \"2024-01-31\"", "ORM271", "\"2024-01-31\"", "offset")]
    [Arguments(
        "m.wall == \"2024-01-31T13:45:00Z\"",
        "ORM272",
        "\"2024-01-31T13:45:00Z\"",
        "without an offset"
    )]
    [Arguments(
        "m.wall == \"2024-01-31T13:45:00-03:00\"",
        "ORM272",
        "\"2024-01-31T13:45:00-03:00\"",
        "without an offset"
    )]
    [Arguments("m.day == \"2023-02-29\"", "ORM273", "\"2023-02-29\"", "yyyy-MM-dd")]
    [Arguments(
        "m.day in [\"2024-01-01\", \"01/02/2024\"]",
        "ORM273",
        "\"01/02/2024\"",
        "yyyy-MM-dd"
    )]
    [Arguments("\"24:00\" == m.hour", "ORM274", "\"24:00\"", "HH:mm:ss")]
    [Arguments("m.hour == \"24:00:00\"", "ORM274", "\"24:00:00\"", "HH:mm:ss")]
    [Arguments("m.at == \"2024-12-31T24:00:00Z\"", "ORM271", "\"2024-12-31T24:00:00Z\"", "offset")]
    [Arguments(
        "m.wall == \"2024-12-31 24:00\"",
        "ORM272",
        "\"2024-12-31 24:00\"",
        "without an offset"
    )]
    public async Task A_text_of_another_form_is_refused_where_it_is_written(
        string predicate,
        string id,
        string at,
        string form
    )
    {
        var source = Schema + "\n\n" + Query(predicate);
        var run = RunOf(Query(predicate));

        var diagnostic = await Assert.That(run.Diagnostics).HasSingleItem();
        var span = diagnostic!.Location.SourceSpan;

        await Assert.That(diagnostic.Id).IsEqualTo(id);
        await Assert.That(source.Substring(span.Start, span.Length)).IsEqualTo(at);
        await Assert.That(diagnostic.GetMessage(CultureInfo.InvariantCulture)).Contains(form);
    }

    [Test]
    [Arguments(
        "update Moment m where m.id == 1 set { m.day = m.id == 1 ? \"2024-01-01\" : \"2024-01-02\" }"
    )]
    [Arguments(
        "update Moment m where m.id == 1 set { m.seen = m.seen ?? \"2024-01-01T00:00:00Z\" }"
    )]
    [Arguments(
        "update Moment m where m.wall < \"2024-01-01T00:00\" set { m.wall = (\"2024-01-01T00:00\") }"
    )]
    [Arguments("delete Moment m where m.hour == \"10:00\"")]
    public async Task A_mutation_takes_the_literals_in_its_values_and_its_filter(string statement)
    {
        var run = RunOf($"mutation m() {{ {statement} }}");

        await Assert.That(run.Diagnostics).IsEmpty();
        await Assert.That(run.CompilationErrors).IsEmpty();
    }

    [Test]
    public async Task An_insert_takes_a_literal_that_it_computes_with()
    {
        var run = RunOf(
            "mutation m() { insert Moment m { m.id = 1 m.key = \"0f8fad5b-d9cb-469f-a165-70867728950e\" "
                + "m.ticket = (\"0f8fad5b-d9cb-469f-a165-70867728950e\") m.at = (\"2024-01-01T00:00:00Z\") "
                + "m.wall = 1 < 2 ? \"2024-01-01T00:00\" : \"2025-01-01T00:00\" m.day = (\"2024-01-01\") "
                + "m.hour = (\"10:00\") m.title = \"t\" m.letter = \"l\" } }"
        );

        await Assert.That(run.Diagnostics).IsEmpty();
        await Assert.That(run.CompilationErrors).IsEmpty();
    }

    [Test]
    public async Task A_computed_value_of_another_form_is_refused()
    {
        var run = RunOf(
            "mutation m() { update Moment m where m.id == 1 set { m.day = m.id == 1 ? \"soon\" : m.day } }"
        );

        await Assert.That(run.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM273"]);
    }

    private static string Query(string predicate) =>
        $"query q() {{ from m in Moment where {predicate} select m }}";

    private static Run RunOf(string units)
    {
        var source = Schema + "\n\n" + units;

        var generation = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        return new Run(
            [.. generation.Diagnostics],
            [.. GeneratedCodeCompilation.Errors(source, string.Empty)]
        );
    }

    private sealed record Run(Diagnostic[] Diagnostics, Diagnostic[] CompilationErrors);
}
