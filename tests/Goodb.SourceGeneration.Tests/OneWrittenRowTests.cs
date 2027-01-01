using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What an <c>update</c> and a <c>delete</c> return: every row, or one at most with <c>one</c> (114).</summary>
public sealed class OneWrittenRowTests
{
    private const string Schema = """
        module shop

        entity Item {
            id: Int @primary
            code: String @unique
            name: String
            note: String?
            tags: Bag<Tag>
            words: Set<String>(table: "item_words")
        }

        entity Tag { id: Int @primary; item: Item; text: String }

        entity Log { id: Int @primary; text: String }
        """;

    [Test]
    [Arguments("update Item i where i.name == name set { i.note = name }")]
    [Arguments("update Item i where i.id == id set { i.note = name }")]
    [Arguments("update Item i where i.name == name order by i.id take 2 set { i.note = name }")]
    [Arguments("update Item i where i.id == id set { i.words = several }")]
    [Arguments("delete Item i where i.name == name")]
    public async Task Without_the_word_every_row_is_given(string write)
    {
        var units = $$"""
            mutation whole(id: Int, name: String, several: Set<String>) { {{write}} returning i }
            mutation key(id: Int, name: String, several: Set<String>) { {{write}} returning i.id }
            mutation note(id: Int, name: String, several: Set<String>) { {{write}} returning i.note }
            mutation part(id: Int, name: String, several: Set<String>) { {{write}} returning { i.id; i.note } }
            """;

        var run = Driver(units);
        var code = Code(run);

        await Assert.That(string.Join("\n", run.Diagnostics.Select(Text))).IsEqualTo("");

        await Assert
            .That(code)
            .Contains("ValueTask<global::System.Collections.Generic.IReadOnlyList<Item>> Whole(");
        await Assert.That(code).Contains("IReadOnlyList<int>> Key(");
        await Assert.That(code).Contains("IReadOnlyList<string?>> Note(");
        await Assert.That(code).Contains("IReadOnlyList<PartResult>> Part(");
        // The method that reads a row by its key has it.
        await Assert.That(code).DoesNotContain("QuerySingleOrDefaultAsync(__query");
        await Assert.That(GeneratedCodeCompilation.Errors($"{Schema}\n{units}", "")).IsEmpty();
    }

    [Test]
    [Arguments("update Item i where i.id == id set { i.note = name }")]
    [Arguments("update Item i where i.code == name && i.id > 3 set { i.note = name }")]
    [Arguments("update Item i where i.name == name order by i.id take 1 set { i.note = name }")]
    [Arguments("update Item i where i.id == id set { i.words = several }")]
    [Arguments("delete Item i where i.code == name")]
    public async Task With_the_word_the_row_or_null_is_given(string write)
    {
        var units = $$"""
            mutation whole(id: Int, name: String, several: Set<String>) { {{write}} returning one i }
            mutation key(id: Int, name: String, several: Set<String>) { {{write}} returning one i.id }
            mutation part(id: Int, name: String, several: Set<String>) { {{write}} returning one { i.id; i.note } }
            """;

        var run = Driver(units);
        var code = Code(run);

        await Assert.That(string.Join("\n", run.Diagnostics.Select(Text))).IsEqualTo("");

        await Assert.That(code).Contains("ValueTask<Item?> Whole(");
        await Assert.That(code).Contains("ValueTask<int?> Key(");
        await Assert.That(code).Contains("ValueTask<PartResult?> Part(");
        await Assert.That(GeneratedCodeCompilation.Errors($"{Schema}\n{units}", "")).IsEmpty();
    }

    [Test]
    [Arguments(
        "update Item i where i.name == name set { i.note = name } returning one i",
        "write 'order by … take 1'"
    )]
    [Arguments("update Item i where i.id > 3 set { i.note = name } returning one i", "take 1")]
    [Arguments(
        "update Item i where i.name == name order by i.id take 2 set { i.note = name } returning one i",
        "take 1"
    )]
    [Arguments("delete Item i where i.name == name returning one i", "or leave 'one' out")]
    [Arguments(
        "delete Item i where i.id == id || i.code == name returning one i",
        "or leave 'one' out"
    )]
    public async Task A_write_that_may_change_several_is_refused_at_the_word(
        string write,
        string advice
    )
    {
        var units = $"mutation m(id: Int, name: String) {{ {write} }}";
        var found = Driver(units).Diagnostics;

        await Assert
            .That(string.Join("\n", found.Select(Text)))
            .StartsWith(
                "ORM707 Mutation 'm' may give several rows of 'Item', and 'one' takes one at most; "
            );
        await Assert.That(found.Length).IsEqualTo(1);
        await Assert.That(Text(found[0])).Contains(advice);
        await Assert.That(Written(units, found[0])).IsEqualTo("one");
    }

    [Test]
    public async Task A_delete_is_not_advised_a_take_that_it_does_not_have()
    {
        var found = Driver(
            "mutation m(name: String) { delete Item i where i.name == name returning one i }"
        ).Diagnostics;

        await Assert.That(Text(found[0])).DoesNotContain("take 1");
    }

    [Test]
    public async Task The_word_is_proved_also_where_nobody_reads_the_row()
    {
        var found = Driver(
            """
            mutation m(id: Int, name: String) {
                atomic {
                    update Item i where i.name == name set { i.note = name } returning one i.id
                    insert Log l { l.id = id; l.text = name }
                }
            }
            """
        ).Diagnostics;

        await Assert.That(string.Join("\n", found.Select(Text))).StartsWith("ORM707");
    }

    [Test]
    [Arguments("update Item i where i.id == id set { i.note = name }", "i.name")]
    [Arguments("delete Item i where i.id == id", "i.name")]
    public async Task A_binding_needs_the_word(string write, string member)
    {
        var units = (string word) =>
            $$"""
                mutation m(id: Int, name: String) {
                    atomic {
                        with a = ({{write}} returning {{word}}{{member}})
                        insert Log l { l.id = id; l.text = a }
                    }
                }
                """;

        var found = Driver(units("")).Diagnostics;

        await Assert
            .That(string.Join("\n", found.Select(Text)))
            .IsEqualTo(
                "ORM045 Mutation 'm' binds 'a' to a list of rows, but a binding holds one value; write 'returning one i.name'"
            );

        await Assert.That(Written(units(""), found[0])).IsEqualTo("a");
        await Assert.That(Driver(units("one ")).Diagnostics).IsEmpty();

        await Assert
            .That(GeneratedCodeCompilation.Errors($"{Schema}\n{units("one ")}", ""))
            .IsEmpty();
    }

    [Test]
    public async Task Every_row_of_a_statement_that_travels_with_others_is_read()
    {
        const string units = """
            mutation m(id: Int, name: String) {
                atomic {
                    insert Log l { l.id = id; l.text = name }
                    update Item i where i.name == name set { i.note = name } returning { i.id; i.note }
                }
            }
            """;

        var run = Driver(units);
        var code = Code(run);

        await Assert.That(string.Join("\n", run.Diagnostics.Select(Text))).IsEqualTo("");

        await Assert.That(code).Contains(".AddRows<MResult>(");
        await Assert.That(code).Contains("IReadOnlyList<MResult>> M(");
        await Assert.That(GeneratedCodeCompilation.Errors($"{Schema}\n{units}", "")).IsEmpty();
    }

    private static GeneratorDriverRunResult Driver(string units) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/shop.goql", $"{Schema}\n{units}"))
            .RunGenerators(CSharpCompilation.Create("Test"))
            .GetRunResult();

    private static string Code(GeneratorDriverRunResult run) =>
        string.Join("\n", run.GeneratedTrees.Select(x => x.ToString()));

    private static string Text(Diagnostic diagnostic) =>
        $"{diagnostic.Id} {diagnostic.GetMessage(CultureInfo.InvariantCulture)}";

    private static string Written(string units, Diagnostic diagnostic)
    {
        var span = diagnostic.Location.SourceSpan;

        return $"{Schema}\n{units}".Substring(span.Start, span.Length);
    }
}
