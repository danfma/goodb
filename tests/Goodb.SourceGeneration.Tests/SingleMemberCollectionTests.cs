using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>One member of the elements instead of an object for each (034).</summary>
public sealed class SingleMemberCollectionTests
{
    private const string Schema = """
        module app;
        entity Owner {
          id: Long @primary;
          lines: List<Line>(order: id);
          titles: Map<String, Line>(key: code);
          marks: Bag<Line>;
          notes: Set<Line>;
          codes: Set<Line>(key: code);
          spot: Owner?;
        }
        entity Line {
          id: Long @primary;
          owner: Owner;
          product: Product;
          gift: Product?;
          code: String;
          amount: Decimal;
          text: String?;
          count: Int?;

          rules {
            unique(owner, code);
          }
        }
        entity Product { id: Uuid @primary; name: String; lines: Set<Line>(owner: product); }
        """;

    private const string Object = "o";

    [Test]
    [Arguments("lines: amount", "IReadOnlyList<decimal> Lines")]
    [Arguments("lines: text", "IReadOnlyList<string?> Lines")]
    [Arguments("marks: count", "IReadOnlyList<int?> Marks")]
    [Arguments("lines: product.id", "IReadOnlyList<global::System.Guid> Lines")]
    [Arguments("lines: gift.id", "IReadOnlyList<global::System.Guid?> Lines")]
    [Arguments("titles: text", "IReadOnlyDictionary<string, string?> Titles")]
    [Arguments("titles: code", "IReadOnlyDictionary<string, string> Titles")]
    [Arguments("notes: id", "IReadOnlySet<long> Notes")]
    [Arguments("codes: code", "IReadOnlySet<string> Codes")]
    public async Task A_member_stands_for_the_elements(string member, string type)
    {
        var units = Read(member);
        var generated = Filled.Generated(Schema, units);

        await Assert.That(Filled.Diagnostics(Schema, units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, units)).IsEmpty();
        await Assert.That(generated).Contains("global::System.Collections.Generic." + type);
        await Assert.That(generated).DoesNotContain("record ReadResultLines");
    }

    [Test]
    public async Task A_member_stands_for_a_collection_below_a_reference()
    {
        const string Units =
            "query read() { from o in Owner select o { spot: { lines: amount } } }";

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();
    }

    [Test]
    [Arguments("lines: product", "'product.id'")]
    [Arguments("lines: product.name", "only the id")]
    [Arguments("lines: product.id.name", "only the id")]
    [Arguments("lines: amount.value", "has no members")]
    [Arguments("spot: id", "elements of a collection")]
    [Arguments("notes: code", "whole key")]
    [Arguments("notes: product.id", "whole key")]
    [Arguments("codes: id", "whole key")]
    public async Task What_cannot_stand_alone_is_refused(string member, string says)
    {
        var diagnostics = Filled.Diagnostics(Schema, Read(member));

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM304 ");
        await Assert.That(diagnostics[0]).Contains(says);
    }

    [Test]
    [Arguments("lines: missing")]
    [Arguments("lines: missing.id")]
    public async Task A_member_that_does_not_exist_is_refused(string member)
    {
        var diagnostics = Filled.Diagnostics(Schema, Read(member));

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM011 ");
    }

    [Test]
    public async Task A_collection_inside_a_collection_is_still_refused()
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            "query read() { from p in Product select p { lines: { id, owner: { lines: amount } } } }"
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM037 ");
    }

    [Test]
    [Arguments("lines: amount.")]
    [Arguments("lines: 1")]
    public async Task What_is_no_name_is_a_syntax_error(string member)
    {
        var diagnostics = Filled.Diagnostics(Schema, Read(member));

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).StartsWith("ORM001 ");
    }

    [Test]
    public async Task A_member_after_what_is_no_collection_says_that_it_cannot_stand_there()
    {
        var diagnostics = Filled.Diagnostics(Schema, Read("id: text"));

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM304 ");
        await Assert.That(diagnostics[0]).Contains("collection");
    }

    private static string Read(string member) =>
        $"query read() {{ from {Object} in Owner select {Object} {{ {member} }} }}";
}
