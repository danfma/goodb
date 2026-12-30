using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The columns, the checks and the refusals of <c>Bytes</c> (054).</summary>
public sealed class BytesTypeTests
{
    [Test]
    public async Task Each_database_has_its_column_its_length_and_its_list()
    {
        var generated = string.Join(
            "\n",
            Run(
                """
                entity Sized { id: Uuid @primary; data: Bytes @min_length(1) @max_length(9); seal: Bytes? @length(32, 32) }
                query sizes(all: List<Bytes>) {
                  from f in File where f.data in all select { size = f.data.Length; written = f.data.Length() }
                }
                """
            )
                .GeneratedTrees.Select(x => x.ToString())
        );

        await Assert.That(generated).Contains("bytea NOT NULL");
        await Assert.That(generated).Contains("BLOB NOT NULL");
        await Assert.That(generated).Contains("octet_length(\"data\") <= 9");
        await Assert.That(generated).Contains("octet_length(\"seal\") = 32");
        await Assert.That(generated).Contains("CHECK (length(\"data\") >= 1)");
        await Assert.That(generated).Contains("octet_length(\"f\".\"data\")");
        await Assert.That(generated).Contains("= ANY($1)");
        await Assert.That(generated).Contains("SELECT unhex(value) FROM json_each(@p1)");
    }

    [Test]
    [Arguments("query q(v: Bytes) { from f in File where f.data < v select f }", "ORM041")]
    [Arguments("query q(v: Bytes) { from f in File where f.data >= v select f }", "ORM041")]
    [Arguments("query q() { from f in File order by f.data ascending select f }", "ORM041")]
    public async Task An_order_is_refused(string unit, string id)
    {
        await Assert.That(DiagnosticIds(unit)).IsEquivalentTo([id]);
    }

    [Test]
    [Arguments("query q() { from f in File where f.data == \"00\" select f }")]
    [Arguments("query q() { from f in File where f.data != 0 select f }")]
    [Arguments("query q() { from f in File where f.data in [\"00\"] select f }")]
    [Arguments("query q(v: String) { from f in File where f.data == v select f }")]
    [Arguments("query q(v: Bytes) { from f in File where f.name == v select f }")]
    [Arguments("query q(v: Bytes) { from f in File where f.data.Contains(v) select f }")]
    [Arguments("query q(v: Bytes) { from f in File where f.data.StartsWith(v) select f }")]
    [Arguments("query q() { from f in File select { v = f.data.ToLower() } }")]
    [Arguments("query q() { from f in File select { v = f.data + 1 } }")]
    [Arguments("query q(v: Bytes) { from f in File select { v = f.data + v } }")]
    [Arguments("query q() { from f in File select { v = -f.data } }")]
    [Arguments("query q() { from f in File select { v = f.name.Length() } }")]
    [Arguments("query q() { from g in File select { m = max(from f in File select f.data) } }")]
    [Arguments("mutation m() { insert File f { f.id = 1; f.data = \"00\"; f.name = \"a\" } }")]
    [Arguments("mutation m() { insert File f { f.id = 1; f.data = 0; f.name = \"a\" } }")]
    public async Task What_bytes_do_not_do_is_refused_with_an_error(string unit)
    {
        var diagnostics = Run(unit).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Severity)).Contains(DiagnosticSeverity.Error);
        // Never a failure of the generator itself.
        await Assert.That(diagnostics.Select(x => x.Id)).DoesNotContain("CS8785");
    }

    [Test]
    [Arguments("", "v: Bytes @regex(\"a\");", "ORM030")]
    [Arguments("", "v: Bytes @one_of(\"a\");", "ORM030")]
    [Arguments("", "v: Bytes @min(1);", "ORM030")]
    [Arguments("", "v: Bytes @max(1);", "ORM030")]
    [Arguments("", "v: Bytes @range(1, 2);", "ORM030")]
    [Arguments("", "v: Bytes @primary;", "ORM030")]
    [Arguments("", "v: Bytes @concurrency;", "ORM030")]
    [Arguments("primary(id, v);", "v: Bytes;", "ORM030")]
    [Arguments("", "v: Bytes @default(\"00\");", "ORM058")]
    public async Task A_constraint_or_a_default_bytes_cannot_have_is_refused(
        string rule,
        string members,
        string id
    )
    {
        var key =
            rule.Contains("primary(", StringComparison.Ordinal) ? "id: Uuid;"
            : members.Contains("@primary", StringComparison.Ordinal) ? string.Empty
            : "id: Uuid @primary;";

        var rulesBlock = string.IsNullOrEmpty(rule)
            ? string.Empty
            : $"\n  rules {{\n    {rule}\n  }}";

        var ids = DiagnosticIds(
            $$"""
            entity Bad {
              {{key}}
              {{members}}{{rulesBlock}}
            }
            """
        );

        await Assert.That(ids).Contains(id).And.DoesNotContain("ORM105");
    }

    [Test]
    [Arguments("entity Bad { id: Uuid @primary; v: Set<Bytes> }")]
    [Arguments("entity Bad { id: Uuid @primary; v: List<Bytes> }")]
    [Arguments("entity Bad { id: Uuid @primary; v: Map<Bytes, Int> }")]
    [Arguments("entity Bad { id: Uuid @primary; v: Map<String, Bytes> }")]
    [Arguments(
        "entity Item { id: Uuid @primary; code: Bytes; bag: Bag } entity Bag { id: Uuid @primary; items: Set<Item>(key: code) }"
    )]
    [Arguments(
        "entity Item { id: Uuid @primary; code: Bytes; bag: Bag } entity Bag { id: Uuid @primary; items: Map<Bytes, Item>(key: code) }"
    )]
    [Arguments(
        "entity Item { id: Uuid @primary; code: Bytes; bag: Bag } entity Bag { id: Uuid @primary; items: List<Item>(order: code) }"
    )]
    public async Task A_place_that_compares_in_memory_or_in_json_is_refused(string declarations)
    {
        var diagnostics = Run(declarations).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Severity)).Contains(DiagnosticSeverity.Error);
        await Assert.That(diagnostics.Select(x => x.Id)).DoesNotContain("CS8785");
    }

    // A collection that only reads the values of an entity (047) takes the types of one that keeps them.
    [Test]
    [Arguments("all: Set<Bytes>(from: Page, value: data);")]
    [Arguments("all: List<Bytes>(from: Page, value: data, order: [number]);")]
    [Arguments("all: Map<Int, Bytes>(from: Page, key: number, value: data);")]
    [Arguments("all: Map<Bytes, Int>(from: Page, key: data, value: number);")]
    public async Task A_collection_read_from_an_entity_does_not_hold_it(string member)
    {
        var ids = DiagnosticIds(
            ""
                + "entity Page { id: Uuid @primary; book: Book; number: Int; data: Bytes; rules { unique(book, number); unique(book, data) } } "
                + $"entity Book {{ id: Uuid @primary; {member} }}"
        );

        await Assert.That(ids).IsEquivalentTo(["ORM330"]);
    }

    // A part that a reference shares would enter the key of what names the reference in its own.
    [Test]
    [Arguments("Bytes")]
    [Arguments("Json")]
    public async Task A_part_that_a_reference_shares_is_not_of_a_type_that_identifies_nothing(
        string type
    )
    {
        var diagnostics = Run(
            $$"""
            entity Bucket { id: Uuid @primary; digest: {{type}}; rules { unique(id, digest) } }

            entity Entry { digest: {{type}}; bucket: Bucket by (id, digest shared); code: String; rules { primary(bucket, code) } }
            """
        ).Diagnostics;

        var diagnostic = diagnostics.Single();
        await Assert.That(diagnostic.Id).IsEqualTo("ORM629");
        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .Contains("'Bucket', whose member 'digest'");
    }

    [Test]
    public async Task Unique_and_a_scalar_of_bytes_are_accepted()
    {
        var ids = DiagnosticIds(
            """
            scalar Digest extending Bytes @max_length(32)
            alias Content = Bytes
            entity Good { id: Uuid @primary; digest: Digest @unique; other: Content?; rules { unique(id, other) } }
            """
        );

        await Assert.That(ids).IsEmpty();
    }

    private static string[] DiagnosticIds(string units) =>
        [.. Run(units).Diagnostics.Select(x => x.Id)];

    private static GeneratorDriverRunResult Run(string units)
    {
        var source = $$"""
            module app

            entity File { id: Int @primary; name: String; data: Bytes }

            {{units}}
            """;

        return GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
    }
}
