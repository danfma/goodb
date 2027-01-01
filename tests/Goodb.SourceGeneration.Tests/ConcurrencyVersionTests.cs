using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>@concurrency</c> (029 P-B): Goodb writes the version, and a command cannot.</summary>
public sealed class ConcurrencyVersionTests
{
    private const string Schema = """
        module shop

        entity Page { id: Int @primary; slug: String @unique; body: String; version: Int @concurrency }
        """;

    [Test]
    [Arguments("Byte")]
    [Arguments("Short")]
    [Arguments("Int")]
    [Arguments("Long")]
    [Arguments("Float")]
    [Arguments("Double")]
    [Arguments("Decimal")]
    public async Task A_number_takes_it(string type)
    {
        var schema = $"module d; entity E {{ id: Int @primary; n: Int; v: {type} @concurrency }}";
        var units = "mutation m() { update E e where e.id == 1 set { e.n = 2 } returning one e.v }";

        await Assert.That(Filled.Diagnostics(schema, units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, units)).IsEmpty();
    }

    [Test]
    [Arguments("v: String @concurrency;", "ORM030")]
    [Arguments("v: Char @concurrency;", "ORM030")]
    [Arguments("v: Int? @concurrency;", "ORM157")]
    [Arguments("v: Int @primary @concurrency;", "ORM157")]
    public async Task A_member_that_cannot_count_every_update_is_refused(string member, string id)
    {
        var key = member.Contains("@primary", StringComparison.Ordinal) ? "" : "id: Int @primary;";

        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {key} {member} }}");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(id + " ");
    }

    [Test]
    public async Task An_insert_writes_zero()
    {
        var generated = Filled.Generated(
            Schema,
            "mutation add() { insert Page p { p.id = 1; p.slug = \"a\"; p.body = \"b\" } }"
        );

        await Assert
            .That(generated)
            .Contains("(\"id\", \"slug\", \"body\", \"version\") VALUES ($1, $2, $3, 0)");
    }

    [Test]
    public async Task Every_update_adds_one_in_the_same_statement()
    {
        var generated = Filled.Generated(
            Schema,
            "mutation edit(body: String, version: Int) { update Page p where p.id == 1 && p.version == version set { p.body = body } returning one p.version }"
        );

        await Assert
            .That(generated)
            .Contains(
                "UPDATE \"shop\".\"page\" SET \"body\" = $1, \"version\" = \"version\" + 1 WHERE \"id\" = $2 AND \"version\" = $3 RETURNING \"version\""
            );
    }

    [Test]
    public async Task The_update_of_a_conflict_adds_one_to_the_stored_version()
    {
        var generated = Filled.Generated(
            Schema,
            "mutation put(body: String) { insert Page p matched by p.slug { p.id = 1; p.slug = \"a\"; p.body = body } else update { p.body = body } }"
        );

        await Assert
            .That(generated)
            .Contains("DO UPDATE SET \"body\" = $4, \"version\" = \"p\".\"version\" + 1");
    }

    [Test]
    public async Task An_insert_may_overwrite_the_version()
    {
        var generated = Filled.Generated(
            Schema,
            "mutation import(version: Int) { insert Page p { p.id = 1; p.slug = \"a\"; p.body = \"b\"; overwrite p.version = version } }"
        );

        await Assert.That(generated).Contains("\"version\") VALUES ($1, $2, $3, $4)");
        await Assert.That(generated).DoesNotContain("OVERRIDING");
    }

    [Test]
    [Arguments(
        "insert Page p { p.id = 1; p.slug = \"a\"; p.body = \"b\"; p.version = 1 }",
        "ORM158"
    )]
    [Arguments("update Page p where p.id == 1 set { p.version = 1 }", "ORM158")]
    [Arguments("update Page p where p.id == 1 set { p.version += 1 }", "ORM158")]
    [Arguments(
        "insert Page p matched by p.id { p.id = 1; p.slug = \"a\"; p.body = \"b\" } else update { p.version += 1 }",
        "ORM158"
    )]
    [Arguments("update Page p where p.id == 1 set { overwrite p.version = 1 }", "ORM159")]
    [Arguments(
        "insert Page p matched by p.id { p.id = 1; p.slug = \"a\"; p.body = \"b\" } else update { overwrite p.version = 1 }",
        "ORM159"
    )]
    public async Task A_command_does_not_write_the_version(string body, string id)
    {
        var diagnostics = Filled.Diagnostics(Schema, $"mutation m() {{ {body} }}");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(id + " ");
    }
}
