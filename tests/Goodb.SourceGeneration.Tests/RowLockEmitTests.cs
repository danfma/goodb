using Microsoft.CodeAnalysis;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The SQL and the C# of a query that locks its rows (059).</summary>
public sealed class RowLockEmitTests
{
    [Test]
    [Arguments("for update", "FOR UPDATE OF \"a\"")]
    [Arguments("for no key update", "FOR NO KEY UPDATE OF \"a\"")]
    [Arguments("for share", "FOR SHARE OF \"a\"")]
    [Arguments("for key share", "FOR KEY SHARE OF \"a\"")]
    [Arguments("for update skip locked", "FOR UPDATE OF \"a\" SKIP LOCKED")]
    [Arguments("for share nowait", "FOR SHARE OF \"a\" NOWAIT")]
    public async Task The_clause_locks_the_row_of_from(string clause, string sql)
    {
        var generated = Generated($"from a in Article {clause} select a");

        await Assert.That(generated).Contains(sql + "\n");
    }

    [Test]
    public async Task The_lock_follows_the_page_and_names_what_of_names()
    {
        var generated = Generated(
            "from a in Article join w in Author on w.id == a.writer.id order by a.title take 2 for update of w, a select a"
        );

        await Assert.That(generated).Contains("LIMIT 2 FOR UPDATE OF \"w\", \"a\"\n");
    }

    [Test]
    public async Task The_page_of_a_shape_with_a_collection_is_locked_in_its_own_block()
    {
        var generated = Generated(
            "from a in Article order by a.title take 2 for update skip locked select a { id, tags: { id } }"
        );

        await Assert.That(generated).Contains("LIMIT 2 FOR UPDATE OF \"a\" SKIP LOCKED) \"a\"");
        await Assert.That(Occurrences(generated, "FOR UPDATE")).IsEqualTo(1);
    }

    [Test]
    public async Task The_method_asks_for_a_transaction_and_refuses_SQLite()
    {
        var generated = Generated("from a in Article for update select a");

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
            module app;

            entity Article { id: Uuid @primary; title: String; }

            query first(take: Int) {
              from a in Article order by a.title take take for update skip locked select a
            }
            """,
            "class UserCode;"
        );

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    private static string Generated(string body) => UnitRun.Generated($"query q() {{ {body} }}");

    private static int Occurrences(string text, string part) => text.Split(part).Length - 1;
}
