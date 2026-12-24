using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The members of a composition reach the parameters of the <c>into</c> type by name.</summary>
public sealed class IntoMappingTests
{
    private const string Schema = """
        module app;

        entity Person { id: Int { constraint primary; } first: String; last_name: String; }

        query names() {
          from p in Person
          select { last_name = p.last_name, first = p.first } into Names
        }
        """;

    [Test]
    public async Task Record_that_declares_the_members_in_another_order_compiles()
    {
        var errors = GeneratedCodeCompilation.Errors(
            Schema,
            "public sealed record Names(string First, string LastName);"
        );

        await Assert.That(errors).IsEmpty();
    }

    [Test]
    public async Task Member_that_the_type_does_not_declare_is_a_build_error()
    {
        var errors = GeneratedCodeCompilation.Errors(
            Schema,
            "public sealed record Names(string First, string Surname);"
        );

        await Assert.That(errors.Select(x => x.Id)).IsEquivalentTo(["CS1739"]);
    }
}
