using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A message about the schema as a whole names a rule of an entity as it is written in <c>rules</c>, and an annotation of
/// a member with its <c>@</c> (085).
/// </summary>
public sealed class RuleNamingTests
{
    [Test]
    public async Task A_second_key_is_advised_as_a_rule_that_is_taken()
    {
        var message = MessagesOf("entity E { a: Int @primary; b: Int @primary; }");
        var advised = MessagesOf("entity E { a: Int; b: Int; rules { primary(a, b) } }");

        await Assert
            .That(message)
            .Contains("is written 'primary(a, b)' in the 'rules' block of the entity")
            .And.DoesNotContain("@primary");

        await Assert.That(advised).IsEmpty();
    }

    [Test]
    [Arguments(
        "entity R { x: Int; y: Int; rules { primary(x, y) } } entity E { id: Int @primary; r: R; rules { index(r.x) } }",
        "as 'unique' with 'where:' is"
    )]
    [Arguments(
        "entity E { id: Int @primary; a: Int; b: Int; rules { index(a, b, using: \"gin\") } }",
        "write 'postgres::index(…)'"
    )]
    [Arguments(
        "entity E { id: Int @primary; flag: Bool; n: Int; rules { check(flag == 1 || n > 0) } }",
        "write check(flag) or check(!flag)"
    )]
    [Arguments(
        "entity E { id: Int @primary; flag: Bool @check(flag == 1); }",
        "write @check(flag) or @check(!flag)"
    )]
    [Arguments(
        "external entity E { id: Int @primary; code: Int @index }",
        "A partial 'unique' is taken"
    )]
    [Arguments(
        "entity E { id: Int @primary; tags: Set<Int>; n: Int; rules { unique(tags, n) } }",
        "'unique' is about one value, and 'tags' is a collection of values"
    )]
    [Arguments(
        "entity E { id: Int @primary; flag: Bool; n: Int; rules { index(n, where: flag == 1) } }",
        "write flag or !flag"
    )]
    [Arguments(
        "session t: Uuid\nentity E { id: Int @primary; t: Uuid; flag: Bool; rules { postgres::policy(t == session::t && flag == 1) } }",
        "write flag or !flag"
    )]
    [Arguments(
        "entity E { id: Int @primary; rules { check(name: \"c\") } }",
        "takes an expression, such as check(a < b)"
    )]
    [Arguments("entity E { id: Int @primary; n: Int @check; }", "expected '(' after '@check'")]
    public async Task A_message_about_the_model_names_it_as_it_is_written(
        string declarations,
        string expected
    )
    {
        await Assert.That(MessagesOf(declarations)).Contains(expected);
    }

    [Test]
    [Arguments(
        "email: String; n: Int; rules { postgres::policy(t == session::t); unique(email, n) }",
        "'unique' of"
    )]
    [Arguments(
        "email: String; n: Int; rules { postgres::policy(t == session::t); unique(email, where: n > 0) }",
        "'unique' of"
    )]
    [Arguments(
        "email: String @unique; rules { postgres::policy(t == session::t) }",
        "'@unique' of"
    )]
    public async Task A_unique_value_across_tenants_is_named_as_it_is_written(
        string members,
        string expected
    )
    {
        var message = MessagesOf(
            $"session t: Uuid\nentity E {{ id: Uuid @primary; t: Uuid; {members} }}"
        );

        await Assert.That(message).Contains(expected);
    }

    [Test]
    public async Task A_policy_of_roles_alone_is_advised_as_a_rule()
    {
        var message = MessagesOf(
            "session t: Uuid\nentity E { id: Uuid @primary; t: Uuid; rules { postgres::policy(t == session::t, to: \"r\") } }"
        );

        await Assert.That(message).Contains("write 'postgres::policy(…)' without 'to:'");
    }

    private static string MessagesOf(string declarations) =>
        string.Join(
            "\n",
            GeneratedOutput
                .Run($"module school\n{declarations}")
                .Diagnostics.Select(x => x.GetMessage(CultureInfo.InvariantCulture))
        );
}
