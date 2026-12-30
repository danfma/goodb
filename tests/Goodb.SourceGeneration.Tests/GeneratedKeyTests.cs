using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>@generated</c> and <c>overwrite</c> (029 P-A): what is refused and the SQL.</summary>
public sealed class GeneratedKeyTests
{
    private const string Schema = """
        module shop

        entity Order {
          id: Long @primary @generated
          total: Int
          code: String? @unique
        }

        entity Line { id: Int @primary @generated; order: Order; qty: Int }
        """;

    [Test]
    [Arguments("Short")]
    [Arguments("Int")]
    [Arguments("Long")]
    public async Task A_key_of_an_integer_type_takes_it(string type)
    {
        var schema = $"module d; entity E {{ id: {type} @primary @generated; n: Int }}";

        await Assert.That(Filled.Diagnostics(schema)).IsEmpty();
    }

    [Test]
    [Arguments("id: Uuid @primary @generated;")]
    [Arguments("id: String @primary @generated;")]
    [Arguments("id: Byte @primary @generated;")]
    [Arguments("id: Decimal @primary @generated;")]
    [Arguments("id: Int @primary; n: Int @generated;")]
    [Arguments("id: Int @generated;")]
    [Arguments("id: Int? @primary @generated;")]
    [Arguments("id: Int @primary @generated @concurrency;")]
    public async Task A_member_the_database_does_not_fill_is_refused(string members)
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {members} x: Int? }}");

        await Assert
            .That(diagnostics.Where(x => x.StartsWith("ORM155 ", StringComparison.Ordinal)))
            .Count()
            .IsEqualTo(1);
    }

    [Test]
    public async Task A_part_of_a_key_is_refused()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; entity E { a: Int @generated; b: Int; rules { primary(a, b) } }"
        );

        await Assert
            .That(diagnostics.Where(x => x.StartsWith("ORM155 ", StringComparison.Ordinal)))
            .Count()
            .IsEqualTo(1);
    }

    [Test]
    [Arguments("id: Int @generated(1);", "ORM109")]
    [Arguments("id: Int @generated(name: \"x\");", "ORM109")]
    [Arguments("id: Int @generated @generated;", "ORM107")]
    [Arguments("id: Int; items: Set<F>;\n@generated", "ORM108")]
    public async Task The_annotation_takes_no_argument(string member, string id)
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity E {{ @primary {member} }} entity F {{ id: Int @primary }}"
        );

        await Assert
            .That(diagnostics.Any(x => x.StartsWith(id + " ", StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    [Arguments("module d @generated; entity E { id: Int @primary }")]
    [Arguments("module d; scalar K extending Int @generated; entity E { id: K @primary }")]
    [Arguments("module d; @generated entity E { id: Int @primary }")]
    [Arguments("module d; entity E { id: Int @primary; other: E? @generated }")]
    public async Task It_stands_before_a_member_only(string schema)
    {
        var diagnostics = Filled.Diagnostics(schema);

        await Assert
            .That(diagnostics.Any(x => x.StartsWith("ORM036 ", StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task An_insert_leaves_it_out_and_returns_it()
    {
        var generated = Filled.Generated(
            Schema,
            "mutation place(total: Int) { insert Order o { o.total = total } returning o.id }"
        );

        await Assert
            .That(generated)
            .Contains("INSERT INTO \"shop\".\"order\" (\"total\") VALUES ($1) RETURNING \"id\"");
        await Assert.That(generated).Contains("ValueTask<long> Place(");
    }

    [Test]
    public async Task A_binding_without_returning_holds_it()
    {
        var unit =
            "mutation place(total: Int) { with o = (insert Order x { x.total = total }); insert Line l { l.order = o; l.qty = 1 } returning l }";

        await Assert.That(Filled.Diagnostics(Schema, unit)).IsEmpty();
        await Assert.That(Filled.Generated(Schema, unit)).Contains("RETURNING \"id\"");
        await Assert.That(Filled.CompileErrors(Schema, unit)).IsEmpty();
    }

    [Test]
    public async Task Overwrite_writes_it_over_the_identity_on_postgres_only()
    {
        var generated = Filled.Generated(
            Schema,
            "mutation import(id: Long, total: Int) { insert Order o { overwrite o.id = id; o.total = total } returning o }"
        );

        await Assert
            .That(generated)
            .Contains(
                "INSERT INTO \"shop\".\"order\" (\"id\", \"total\") OVERRIDING SYSTEM VALUE VALUES ($1, $2) RETURNING"
            );
        await Assert
            .That(generated)
            .Contains("INSERT INTO \"shop.order\" (\"id\", \"total\") VALUES (@p1, @p2)");
    }

    [Test]
    public async Task Overwrite_is_a_word_only_before_an_assignment()
    {
        const string schema = "module d; entity E { id: Int @primary @generated; overwrite: Int }";

        var units = """
            mutation a(overwrite: Int) { insert E e { e.overwrite = overwrite } }
            mutation b(overwrite: Int) { insert E e { overwrite e.id = overwrite;  e.overwrite = overwrite } }
            mutation c() { insert E overwrite { overwrite overwrite.id = 1; overwrite.overwrite = 2 } }
            """;

        await Assert.That(Filled.Diagnostics(schema, units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, units)).IsEmpty();
    }

    [Test]
    [Arguments("insert Order o { o.id = 1; o.total = 1 }", "ORM158", "overwrite o.id")]
    [Arguments("update Order o where o.id == 1 set { o.id = 2 }", "ORM158", "database")]
    [Arguments("insert Order o { overwrite o.total = 1 }", "ORM159", "plain assignment")]
    [Arguments(
        "update Order o where o.id == 1 set { overwrite o.id = 2 }",
        "ORM159",
        "only in an 'insert'"
    )]
    [Arguments(
        "insert Line l { overwrite; l.order.id = 1; l.qty = 1 }",
        "ORM159",
        "plain assignment"
    )]
    [Arguments(
        "insert Order o matched by o.code { o.total = 1 } else update { o.id = 2 }",
        "ORM158",
        "database"
    )]
    [Arguments(
        "insert Order o matched by o.code { o.total = 1 } else update { overwrite o.id = 2 }",
        "ORM159",
        "only in an 'insert'"
    )]
    [Arguments(
        "insert Order o matched by o.id { o.total = 1 } else update { o.total = 2 }",
        "ORM160",
        "never"
    )]
    [Arguments("insert Order o matched by o.id { o.total = 1 } else discard", "ORM160", "never")]
    public async Task A_write_the_rule_does_not_allow_is_refused(
        string body,
        string id,
        string text
    )
    {
        var diagnostics = Filled.Diagnostics(Schema, $"mutation m() {{ {body} }}");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(id + " ", StringComparison.Ordinal);
        await Assert.That(diagnostics[0]).Contains(text);
    }

    [Test]
    public async Task A_conflict_over_an_overwritten_key_or_another_key_is_allowed()
    {
        var units = """
            mutation a() { insert Order o matched by o.id { overwrite o.id = 1; o.total = 1 } else update { o.total = 2 } }
            mutation b() { insert Order o matched by o.code { o.total = 1; o.code = "x" } else update { o.total = 2 } returning o.id }
            """;

        await Assert.That(Filled.Diagnostics(Schema, units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, units)).IsEmpty();
    }

    [Test]
    public async Task Postgres_declares_an_identity_and_sqlite_an_autoincrement_key()
    {
        var generated = Filled.Generated(Schema, string.Empty);

        await Assert
            .That(generated)
            .Contains("\"id\" bigint NOT NULL PRIMARY KEY GENERATED ALWAYS AS IDENTITY");
        await Assert.That(generated).Contains("\"id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT");
        await Assert.That(generated).Contains("IsGenerated = true");
    }

    [Test]
    public async Task A_named_key_keeps_its_name_on_both_databases()
    {
        var generated = Filled.Generated(
            "module d; entity E { id: Int @primary(name: \"e_key\") @generated; n: Int }",
            string.Empty
        );

        await Assert.That(generated).Contains("CONSTRAINT \"e_key\" PRIMARY KEY (\"id\")");
        await Assert
            .That(generated)
            .Contains("\"id\" INTEGER NOT NULL CONSTRAINT \"e_key\" PRIMARY KEY AUTOINCREMENT");
    }
}
