using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>@order_by</c> and <c>@key</c>, which the options of a collection replaced (034).</summary>
public sealed class RemovedCollectionAnnotationTests
{
    private const string Line = """
        entity Line {
          id: Long @primary;
          order: Order;
          group: Int;
          position: Int;
          code: String;

          rules {
            unique(order, code);
          }
        }
        """;

    [Test]
    [Arguments("@order_by(position) items: List<Line>;", "'items: List<Line>(order: position);'")]
    [Arguments(
        "@order_by(position desc) items: List<Line>;",
        "'items: List<Line>(order: position desc);'"
    )]
    [Arguments(
        "@order_by(group desc, position) items: List<Line>;",
        "'items: List<Line>(order: [group desc, position]);'"
    )]
    [Arguments("@key(code) items: Map<String, Line>;", "'items: Map<String, Line>(key: code);'")]
    public async Task The_error_shows_the_whole_declaration_and_it_builds(
        string member,
        string written
    )
    {
        var diagnostics = Of(member);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM105 ");
        await Assert.That(diagnostics[0]).Contains(written);
        await Assert.That(Of(written.Trim('\''))).IsEmpty();
    }

    [Test]
    [Arguments("@order_by(position) items: Set<Line>;", "'items: Set<Line>;'")]
    [Arguments("@key(code) items: Bag<Line>;", "'items: Bag<Line>;'")]
    public async Task On_another_kind_the_declaration_is_shown_without_it(
        string member,
        string written
    )
    {
        var diagnostics = Of(member);

        await Assert
            .That(diagnostics.Count(x => x.StartsWith("ORM105 ", System.StringComparison.Ordinal)))
            .IsEqualTo(1);
        await Assert
            .That(diagnostics.First(x => x.StartsWith("ORM105 ", System.StringComparison.Ordinal)))
            .Contains(written);
    }

    [Test]
    [Arguments("@key(code) name: String;")]
    [Arguments("@order_by(code) name: String;")]
    [Arguments("@key(code) owner: Line;")]
    public async Task On_what_is_no_collection_it_says_where_the_option_goes(string member)
    {
        var diagnostics = Of(member);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM105 ");
        await Assert.That(diagnostics[0]).Contains("in parentheses after the type");
    }

    [Test]
    [Arguments("@order_by items: List<Line>;")]
    [Arguments("@order_by() items: List<Line>;")]
    [Arguments("@key(\"code\") items: Map<String, Line>;")]
    public async Task What_cannot_be_rewritten_still_says_the_new_form(string member)
    {
        var diagnostics = Of(member);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM105 ");
    }

    private static string[] Of(string member) =>
        Filled.Diagnostics($"module app;\nentity Order {{ id: Long @primary; {member} }}\n{Line}");
}
