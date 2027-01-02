using System.Linq;
using Microsoft.CodeAnalysis;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The SQL and the C# of a query that locks its rows (059).</summary>
public sealed class RowLockEmitTests
{
    [Test]
    [Arguments("lock a to delete", "FOR UPDATE OF \"a\"")]
    [Arguments("lock a to update", "FOR NO KEY UPDATE OF \"a\"")]
    [Arguments("lock a to read", "FOR SHARE OF \"a\"")]
    [Arguments("lock a to keep", "FOR KEY SHARE OF \"a\"")]
    [Arguments("lock a to delete skip locked", "FOR UPDATE OF \"a\" SKIP LOCKED")]
    [Arguments("lock a to read nowait", "FOR SHARE OF \"a\" NOWAIT")]
    public async Task Each_purpose_is_a_lock_of_PostgreSQL(string clause, string sql)
    {
        var generated = Generated($"from a in Article {clause} select a");

        await Assert.That(generated).Contains(sql + "\n");
    }

    [Test]
    public async Task Locks_that_differ_in_the_row_alone_are_one_clause_after_the_page()
    {
        var generated = Generated(
            "from a in Article join w in a.writer order by a.title take 2 lock w to delete lock a to delete select a"
        );

        await Assert.That(generated).Contains("LIMIT 2 FOR UPDATE OF \"w\", \"a\"\n");
    }

    [Test]
    [Arguments(
        "lock a to update skip locked lock a.writer to keep skip locked",
        "FOR NO KEY UPDATE OF \"a\" SKIP LOCKED FOR KEY SHARE OF \"writer\" SKIP LOCKED"
    )]
    [Arguments(
        "lock a to update nowait lock a.writer to update",
        "FOR NO KEY UPDATE OF \"a\" NOWAIT FOR NO KEY UPDATE OF \"writer\""
    )]
    [Arguments("lock a.writer to keep", "FOR KEY SHARE OF \"writer\"")]
    public async Task A_row_is_named_by_the_references_that_lead_to_it(string locks, string sql)
    {
        var generated = Generated($"from a in Article order by a.title take 1 {locks} select a");

        await Assert.That(generated).Contains($"LIMIT 1 {sql}\n");
        await Assert.That(Occurrences(generated, "JOIN \"app\".\"author\"")).IsEqualTo(1);
    }

    [Test]
    [Arguments("where a.writer.name == \"x\" lock a.writer to keep select a")]
    [Arguments("order by a.writer.name lock a.writer to keep select a")]
    [Arguments("lock a.writer to keep select { a.id; writer = a.writer.name }")]
    [Arguments("lock a.writer to keep select a { id; writer: { name } }")]
    [Arguments(
        "where a.writer.name == \"x\" order by a.writer.name take 1 lock a.writer to keep select a { id; writer: { name }; tags: { id } }"
    )]
    [Arguments(
        "where any(from t in a.tags where a.writer.name == \"x\") lock a.writer to keep select a"
    )]
    [Arguments(
        "where !any(from t in a.tags where a.writer.name == \"x\") lock a.writer to keep select a"
    )]
    [Arguments(
        "where all(from t in a.tags select a.writer.name != \"x\") lock a.writer to keep select a"
    )]
    public async Task What_a_path_locks_is_joined_once(string body)
    {
        var generated = Generated("from a in Article " + body);

        await Assert.That(Occurrences(generated, "JOIN \"app\".\"author\"")).IsEqualTo(1);
        await Assert.That(generated).Contains("FOR KEY SHARE OF \"writer\"");
    }

    [Test]
    public async Task A_two_step_locked_path_read_in_any_is_joined_once()
    {
        var generated = Generated(
            "from t in Tag where any(from u in Tag where u.article.id == t.article.id && t.article.writer.name == \"x\") lock t.article.writer to update select t"
        );

        await Assert.That(Occurrences(generated, "JOIN \"app\".\"article\"")).IsEqualTo(1);
        await Assert.That(Occurrences(generated, "JOIN \"app\".\"author\"")).IsEqualTo(1);
        await Assert.That(generated).Contains("FOR NO KEY UPDATE OF \"article.writer\"");
    }

    [Test]
    public async Task A_two_step_locked_path_followed_by_chained_joins_is_joined_once()
    {
        var generated = Generated(
            "from t in Tag join a in t.article join w in a.writer where any(from u in Tag where u.article.id == t.article.id && t.article.writer.name == \"x\") lock t.article.writer to update select t"
        );

        await Assert.That(Occurrences(generated, "JOIN \"app\".\"article\"")).IsEqualTo(1);
        await Assert.That(Occurrences(generated, "JOIN \"app\".\"author\"")).IsEqualTo(1);
        await Assert.That(generated).Contains("FOR NO KEY UPDATE OF \"w\"");
    }

    // A reference that a 'join' follows leads to the row of that 'join' (120).
    [Test]
    [Arguments("lock a.writer to keep select { a.id; w.name; same = a.writer.name }")]
    [Arguments("lock w to keep select { a.id; w.name; same = a.writer.name }")]
    [Arguments("lock a.writer to keep select a { id; writer: { name } }")]
    [Arguments(
        "where a.writer.name == \"x\" order by a.writer.name take 1 lock a.writer to keep select a { id; writer: { name }; tags: { id } }"
    )]
    public async Task The_path_that_a_join_follows_is_locked_as_the_row_of_the_join(string body)
    {
        var generated = Generated("from a in Article join w in a.writer " + body);

        await Assert.That(Occurrences(generated, "JOIN \"app\".\"author\"")).IsEqualTo(1);
        await Assert.That(generated).Contains("FOR KEY SHARE OF \"w\"");
    }

    // What a lock adds to a statement is its clause: the EXISTS is that of a query without one (#435).
    [Test]
    [Arguments("where any(a.tags)")]
    [Arguments("where !any(from t in a.tags where t.label == a.title)")]
    [Arguments("where all(from t in a.tags select t.label != a.title)")]
    [Arguments("where any(from t in a.tags where any(from u in a.tags where u.id != t.id))")]
    [Arguments("where any(a.tags) && a.writer.name == \"x\" order by a.title take 2")]
    public async Task A_lock_leaves_the_EXISTS_of_the_where_as_it_is(string body)
    {
        var plain = StatementOf(Generated($"from a in Article {body} select a"));

        var locked = StatementOf(
            Generated($"from a in Article {body} lock a to update skip locked select a")
        );

        await Assert.That(plain).Contains("EXISTS (");
        await Assert.That(locked).IsEqualTo(plain + " FOR NO KEY UPDATE OF \"a\" SKIP LOCKED");
    }

    [Test]
    public async Task The_page_of_a_shape_with_a_collection_is_locked_in_its_own_block()
    {
        var generated = Generated(
            "from a in Article order by a.title take 2 lock a to delete skip locked select a { id; tags: { id } }"
        );

        await Assert.That(generated).Contains("LIMIT 2 FOR UPDATE OF \"a\" SKIP LOCKED) \"a\"");
        await Assert.That(Occurrences(generated, "FOR UPDATE")).IsEqualTo(1);
    }

    [Test]
    public async Task The_method_asks_for_a_transaction_and_refuses_SQLite()
    {
        var generated = Generated("from a in Article lock a to delete select a");

        await Assert.That(generated).Contains("{ LocksRows = true };");

        await Assert
            .That(generated)
            .Contains(
                "if (__session.Dialect == global::Goodb.Abstractions.Providers.DialectId.Sqlite)"
            );

        await Assert.That(generated).Contains("throw new global::System.NotSupportedException(");
    }

    [Test]
    public async Task The_generated_code_compiles()
    {
        var errors = GeneratedCodeCompilation.Errors(
            """
            module app

            entity Article { id: Uuid @primary; title: String }

            query first(take: Int) {
              from a in Article order by a.title take take lock a to delete skip locked select a
            }
            """,
            "class UserCode;"
        );

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    private static string Generated(string body) => UnitRun.Generated($"query q() {{ {body} }}");

    // The one line of the generated code that holds the statement of the query, without what closes its literal.
    private static string StatementOf(string generated) =>
        generated
            .Split('\n')
            .Single(x => x.Contains("FROM \"app\".\"article\" \"a\""))
            .TrimEnd('\r', ';', '"');

    private static int Occurrences(string text, string part) => text.Split(part).Length - 1;
}
