using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A <c>with</c> binding is one value, and it reaches only a member of its type.</summary>
public sealed class WithBindingTypeTests
{
    private const string Schema = """
        module app

        entity Author { id: Int @primary; name: String; nickname: String?; age: Long }
        entity Editor { id: Int @primary; name: String }
        entity Article { id: Int @primary; title: String; writer: Author; hits: Int }

        """;

    private const string InsertAuthor = "insert Author x { x.id = id; x.name = name; x.age = id }";

    // The value of the binding `a`, and the assignment that uses it.
    [Test]
    [Arguments(
        "returning x.name",
        "r.writer = a",
        "ORM635",
        "'writer' expects a key of type 'AuthorKey'",
        "plain 'String' binding 'a'"
    )]
    [Arguments("returning x.name", "r.hits = a", "ORM044", "binds 'a', String, to '", "', Int")]
    [Arguments(
        "",
        "r.title = a",
        "ORM044",
        "binds 'a', the primary key of 'Author' ('AuthorKey'), to '",
        "', String"
    )]
    [Arguments(
        "returning x.age",
        "r.writer = a",
        "ORM635",
        "'writer' expects a key of type 'AuthorKey'",
        "plain 'Long' binding 'a'"
    )]
    [Arguments(
        "returning x.nickname",
        "r.title = a",
        "ORM044",
        "binds 'a', String?, to '",
        "', String"
    )]
    public async Task Binding_of_another_type_reports_mismatch(
        string returning,
        string assignment,
        string id,
        string firstPart,
        string secondPart
    )
    {
        var result = Run(
            $$"""
            mutation m(id: Int, name: String) {
              with a = ({{InsertAuthor}} {{returning}})
              update Article r where r.id == id set { {{assignment}} }
            }
            """
        );

        await AssertRefused(result, id, firstPart, secondPart);
    }

    [Test]
    public async Task Key_of_another_entity_reports_ORM635()
    {
        var result = Run(
            """
            mutation m(id: Int, name: String) {
              with e = (insert Editor x { x.id = id; x.name = name })
              insert Article r { r.id = id; r.title = name; r.writer = e; r.hits = id }
            }
            """
        );

        await AssertRefused(result, "ORM635", "EditorKey", "AuthorKey");
    }

    [Test]
    public async Task Affected_row_count_assigned_to_a_reference_reports_ORM044()
    {
        var result = Run(
            """
            mutation m(id: Int) {
              with n = (delete Editor x where x.id == id)
              update Article r where r.id == id set { r.writer = n }
            }
            """
        );

        await AssertRefused(
            result,
            "ORM044",
            "an affected-row count (Int)",
            "a reference to 'Author'"
        );
    }

    [Test]
    public async Task Binding_used_by_a_later_binding_is_checked()
    {
        var result = Run(
            """
            mutation m(id: Int, name: String) {
              with a = (insert Author x { x.id = id; x.name = name; x.age = id } returning x.name)
              with b = (insert Article y { y.id = id; y.title = name; y.writer = a; y.hits = id })
              delete Editor e where e.id == id
            }
            """
        );

        await AssertRefused(result, "ORM635", "'writer' expects a key of type 'AuthorKey'", "'a'");
    }

    [Test]
    [Arguments("returning x")]
    [Arguments("returning { x.id; x.name }")]
    public async Task Binding_that_is_not_one_value_reports_ORM045(string returning)
    {
        var result = Run(
            $$"""
            mutation m(id: Int, name: String) {
              with a = ({{InsertAuthor}} {{returning}})
              insert Article r { r.id = id; r.title = name; r.writer = a; r.hits = id }
            }
            """
        );

        await AssertRefused(result, "ORM045", "Mutation 'm' binds 'a' to ", "returning x.<member>");
    }

    [Test]
    [Arguments("", "r.writer = a; r.title = name; r.hits = id")]
    [Arguments("returning x.id", "r.writer.id = a; r.title = name; r.hits = id")]
    [Arguments("returning x.id", "r.writer.id = id; r.title = name; r.hits = a")]
    [Arguments("returning x.name", "r.writer.id = id; r.title = a; r.hits = id")]
    public async Task Binding_of_the_type_of_the_member_is_accepted(
        string returning,
        string assignments
    )
    {
        var result = Run(
            $$"""
            mutation m(id: Int, name: String) {
              with a = ({{InsertAuthor}} {{returning}})
              insert Article r { r.id = id; {{assignments}} }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // Each statement is written on a line of its own, and what is wrong is told as 'line: code'.
    [Test]
    [Arguments(
        "with a = (insert Article x { x.id = id; x.title = name; x.writer = id; x.hits = 1 } returning x.id)",
        "insert Article r { r.id = a; r.title = name; r.writer = id; r.hits = 1 }",
        "1: ORM635, 2: ORM635"
    )]
    [Arguments(
        "with a = (insert Article x { x.id = id; x.title = name; x.writer = id; x.hits = 1 } returning x.id)",
        "insert Article r { r.id = a; r.title = name; r.writer.id = id; r.hits = 1 }",
        "1: ORM635"
    )]
    [Arguments(
        "with a = (insert Article x { x.id = id; x.title = name; x.writer.id = id; x.hits = 1 } returning x.id)",
        "insert Article r { r.id = a; r.title = name; r.writer = id; r.hits = 1 }",
        "2: ORM635"
    )]
    // The value of a binding that is refused is not judged where it is written.
    [Arguments(
        "with a = (insert Article x { x.id = id; x.title = name; x.writer = id; x.hits = 1 } returning x.title)",
        "insert Article r { r.id = id; r.title = name; r.writer.id = id; r.hits = a }",
        "1: ORM635"
    )]
    // A binding that is no value, beside a main statement that is wrong and one that is right.
    [Arguments(
        "with a = (insert Author x { x.id = id; x.name = name; x.age = 1 } returning x)",
        "insert Article r { r.id = id; r.title = name; r.writer = id; r.hits = 1 }",
        "1: ORM045, 2: ORM635"
    )]
    [Arguments(
        "with a = (insert Author x { x.id = id; x.name = name; x.age = 1 } returning x)",
        "insert Article r { r.id = id; r.title = name; r.writer.id = id; r.hits = 1 }",
        "1: ORM045"
    )]
    [Arguments(
        "with a = (insert Nobody x { x.id = id })",
        "insert Article r { r.id = id; r.title = name; r.writer = id; r.hits = 1 }",
        "1: ORM010, 2: ORM635"
    )]
    // The main statement gives a missing value and no row alike.
    [Arguments(
        "with a = (insert Article x { x.id = id; x.title = name; x.writer = id; x.hits = 1 } returning x.id)",
        "update Author r where r.id == a set { r.name = name } returning one r.nickname",
        "1: ORM635, 2: ORM150"
    )]
    // The value of a binding is not judged in a main statement that is refused, as by a member that does not exist.
    [Arguments(
        "with a = (insert Author x { x.id = id; x.name = name; x.age = 1 } returning x.name)",
        "insert Article r { r.id = id; r.title = name; r.writer.id = id; r.hits = 1; r.nope = a }",
        "2: ORM011"
    )]
    [Arguments(
        "with a = (insert Author x { x.id = id; x.name = name; x.age = 1 } returning x.name)",
        "insert Article r matched by r.id { r.id = id; r.title = name; r.writer.id = id; r.hits = 1 } else update { r.nope = a }",
        "2: ORM011"
    )]
    // What 'same' cannot copy is said of each statement in its place.
    [Arguments(
        "with a = (insert Author x matched by x.id { x.id = id; x.name = name; x.age = 1 } else update same except x.nickname returning x.id)",
        "insert Author r matched by r.id { r.id = id; r.name = name; r.age = 1 } else update same except r.nickname",
        "1: ORM591, 2: ORM591"
    )]
    public async Task Errors_of_a_binding_and_of_the_main_statement_are_told_together_in_order(
        string binding,
        string main,
        string expected
    )
    {
        var result = Run($"mutation m(id: Int, name: String) {{\n{binding}\n{main}\n}}");

        var start = Schema.Count(x => x == '\n');

        var told = result.Diagnostics.Select(x =>
            $"{x.Location.GetLineSpan().StartLinePosition.Line - start}: {x.Id}"
        );

        await Assert.That(string.Join(", ", told)).IsEqualTo(expected);
    }

    [Test]
    public async Task Errors_of_several_bindings_and_of_the_main_statement_are_told_in_order()
    {
        var result = Run(
            """
            mutation m(id: Int, name: String) {
              with a = (insert Article x { x.id = id; x.title = name; x.writer = id; x.hits = 1 } returning x.id)
              with b = (insert Article y { y.id = a; y.title = name; y.writer = id; y.hits = 1 } returning y.id)
              insert Article r { r.id = b; r.title = name; r.writer = id; r.hits = 1 }
            }
            """
        );

        await Assert
            .That(string.Join(", ", result.Diagnostics.Select(x => x.Id)))
            .IsEqualTo("ORM635, ORM635, ORM635");

        var starts = result.Diagnostics.Select(x => x.Location.SourceSpan.Start).ToList();

        await Assert.That(starts).IsInOrder();
        await Assert.That(starts.Distinct().Count()).IsEqualTo(3);
    }

    // The bindings are right by themselves, and one is written where another type goes.
    [Test]
    public async Task A_value_of_another_type_in_a_binding_is_told_beside_the_error_of_the_main_statement()
    {
        var result = Run(
            """
            mutation m(id: Int, name: String) {
              with a = (insert Author x { x.id = id; x.name = name; x.age = 1 } returning x.name)
              with b = (insert Article y { y.id = id; y.title = name; y.writer.id = id; y.hits = a } returning y.id)
              insert Article r { r.id = b; r.title = name; r.writer = id; r.hits = a }
            }
            """
        );

        await Assert
            .That(string.Join(", ", result.Diagnostics.Select(x => x.Id)))
            .IsEqualTo("ORM044, ORM635");
    }

    private static async Task AssertRefused(
        GeneratorDriverRunResult result,
        string id,
        string firstPart,
        string secondPart
    )
    {
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);

        var message = result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(message).Contains(firstPart);
        await Assert.That(message).Contains(secondPart);

        await Assert
            .That(result.GeneratedTrees.Any(x => x.ToString().Contains("AppCommands")))
            .IsFalse();
    }

    private static GeneratorDriverRunResult Run(string mutation) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + mutation))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
