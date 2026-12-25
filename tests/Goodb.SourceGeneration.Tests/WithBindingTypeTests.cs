using System.Globalization;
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
        module app;

        entity Author { id: Int { constraint primary; } name: String; nickname: String?; age: Long; }
        entity Editor { id: Int { constraint primary; } name: String; }
        entity Article { id: Int { constraint primary; } title: String; writer: Author; hits: Int; }

        """;

    private const string InsertAuthor = "insert Author x { x.id = @id x.name = @name x.age = @id }";

    // The value of the binding `a`, and the assignment that uses it.
    [Test]
    [Arguments("returning x.name", "r.writer = a", "String", "a reference to 'Author' (Int)")]
    [Arguments("returning x.name", "r.hits = a", "String", "Int")]
    [Arguments("", "r.title = a", "the key of 'Author' (Int)", "String")]
    [Arguments("returning x.age", "r.writer = a", "Long", "a reference to 'Author' (Int)")]
    [Arguments("returning x.nickname", "r.title = a", "String?", "String")]
    public async Task Binding_of_another_type_reports_ORM044(
        string returning,
        string assignment,
        string bound,
        string member
    )
    {
        var result = Run(
            $$"""
            mutation m(@id: Int, @name: String) {
              with a = ({{InsertAuthor}} {{returning}})
              update Article r where r.id == @id set { {{assignment}} }
            }
            """
        );

        await AssertRefused(result, "ORM044", $"binds 'a', {bound}, to '", $"', {member}");
    }

    [Test]
    public async Task Key_of_another_entity_reports_ORM044()
    {
        var result = Run(
            """
            mutation m(@id: Int, @name: String) {
              with e = (insert Editor x { x.id = @id x.name = @name })
              insert Article r { r.id = @id r.title = @name r.writer = e r.hits = @id }
            }
            """
        );

        await AssertRefused(
            result,
            "ORM044",
            "the key of 'Editor' (Int)",
            "a reference to 'Author'"
        );
    }

    [Test]
    public async Task Affected_row_count_assigned_to_a_reference_reports_ORM044()
    {
        var result = Run(
            """
            mutation m(@id: Int) {
              with n = (delete Editor x where x.id == @id)
              update Article r where r.id == @id set { r.writer = n }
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
            mutation m(@id: Int, @name: String) {
              with a = (insert Author x { x.id = @id x.name = @name x.age = @id } returning x.name)
              with b = (insert Article y { y.id = @id y.title = @name y.writer = a y.hits = @id })
              delete Editor e where e.id == @id
            }
            """
        );

        await AssertRefused(result, "ORM044", "binds 'a', String, to 'writer'", "a reference");
    }

    [Test]
    [Arguments("returning x")]
    [Arguments("returning { x.id, x.name }")]
    public async Task Binding_that_is_not_one_value_reports_ORM045(string returning)
    {
        var result = Run(
            $$"""
            mutation m(@id: Int, @name: String) {
              with a = ({{InsertAuthor}} {{returning}})
              insert Article r { r.id = @id r.title = @name r.writer = a r.hits = @id }
            }
            """
        );

        await AssertRefused(result, "ORM045", "Mutation 'm' binds 'a' to ", "returning x.<member>");
    }

    [Test]
    [Arguments("", "r.writer = a r.title = @name r.hits = @id")]
    [Arguments("returning x.id", "r.writer = a r.title = @name r.hits = @id")]
    [Arguments("returning x.id", "r.writer = @id r.title = @name r.hits = a")]
    [Arguments("returning x.name", "r.writer = @id r.title = a r.hits = @id")]
    public async Task Binding_of_the_type_of_the_member_is_accepted(
        string returning,
        string assignments
    )
    {
        var result = Run(
            $$"""
            mutation m(@id: Int, @name: String) {
              with a = ({{InsertAuthor}} {{returning}})
              insert Article r { r.id = @id {{assignments}} }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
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
