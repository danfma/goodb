using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Parsing.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Migrations;

// Where the body of a 'sql' block ends. Each body below ends at the '}' written after it, unless said otherwise.
public sealed class SqlBlockScannerTests
{
    private const SqlDialects Postgres = SqlDialects.PostgreSql;
    private const SqlDialects Sqlite = SqlDialects.Sqlite;
    private const SqlDialects Both = Postgres | Sqlite;

    // The cases of where a body ends are those of the grammar of migrations too: its corpus is made from the same list,
    // by tooling/grammar/validate-grammar.sh.
    [Test]
    [MethodDataSource(nameof(Cases))]
    public async Task Ends_each_listed_case_where_the_list_says(SqlBlockCase listed)
    {
        var dialects = listed.Databases switch
        {
            "postgres" => Postgres,
            "sqlite" => Sqlite,
            "both" => Both,
            _ => throw new ArgumentException(
                $"'{listed.Databases}' names no databases of a case.",
                nameof(listed)
            ),
        };

        var end = Find(listed.Body, dialects);
        var written = listed.Body.Length + 1;

        switch (listed.Result)
        {
            case "closes":
                await Assert.That(end.Problem).IsNull();
                await Assert.That(end.CloseBrace).IsEqualTo(written);

                break;
            case "closes-elsewhere":
                await Assert.That(end.CloseBrace == written && end.Problem is null).IsFalse();

                break;
            case "databases-differ":
                await Assert
                    .That(end.Problem)
                    .IsEqualTo(
                        "postgres and sqlite read this block to different ends. Write postgres::sql and sqlite::sql."
                    );

                await Assert.That(end.ProblemStart).IsEqualTo(0);

                break;
            case "not-closed":
                await Assert.That(end.CloseBrace).IsNull();

                await Assert
                    .That(end.Problem)
                    .IsEqualTo($"the {listed.Unclosed} that starts here is not closed.");

                // The body starts after "{" at 0.
                await Assert.That(end.ProblemStart).IsEqualTo(listed.At + 1);

                break;
            default:
                Assert.Fail($"'{listed.Result}' is no result of a case.");

                break;
        }
    }

    // '$$' is no quote for SQLite, so 'END' starts a statement there: the author looks for one that PostgreSQL has not.
    [Test]
    public async Task Names_the_database_that_alone_finds_a_mistake()
    {
        var end = Find("DO $$ BEGIN PERFORM 1; END $$;", Both);

        await Assert
            .That(end.Problem)
            .IsEqualTo(
                "as sqlite reads this block, 'END' is not allowed in a 'sql' block: the migration runs in a transaction of "
                    + "its own. Write postgres::sql and sqlite::sql."
            );
    }

    [Test]
    public async Task Reads_a_block_for_both_when_they_agree()
    {
        var end = Find("SELECT '}';", Both);

        await Assert.That(end.Problem).IsNull();
        await Assert.That(end.StatementCount).IsEqualTo(1);
    }

    [Test]
    public async Task Says_that_a_brace_is_missing()
    {
        var end = SqlBlockScanner.FindEnd("{ SELECT 1; { }", 0, Both);

        await Assert.That(end.CloseBrace).IsNull();
        await Assert
            .That(end.Problem)
            .IsEqualTo("the 'sql' block is not closed: a '}' is missing.");
    }

    [Test]
    [Arguments("BEGIN;", 3, "BEGIN")]
    [Arguments("SELECT 1; commit", 3, "COMMIT")]
    [Arguments("  -- x\n  Rollback to a;", 3, "ROLLBACK")]
    [Arguments("/* x */ SAVEPOINT a;", 3, "SAVEPOINT")]
    [Arguments("END;", 3, "END")]
    [Arguments("ABORT;", 1, "ABORT")]
    [Arguments("START TRANSACTION;", 1, "START")]
    [Arguments("RELEASE a;", 2, "RELEASE")]
    [Arguments("PREPARE TRANSACTION 'x';", 1, "PREPARE TRANSACTION")]
    [Arguments("CREATE TABLE t (x int); COMMIT;", 3, "COMMIT")]
    [Arguments("CREATE TRIGGER g AFTER INSERT ON t BEGIN SELECT 1; END; COMMIT;", 2, "COMMIT")]
    [Arguments(
        "CREATE FUNCTION f() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT 1; END; COMMIT;",
        1,
        "COMMIT"
    )]
    public async Task Refuses_a_transaction_statement(string body, int dialects, string word)
    {
        var end = Find(body, (SqlDialects)dialects);

        await Assert
            .That(end.Problem)
            .IsEqualTo(
                $"'{word}' is not allowed in a 'sql' block: the migration runs in a transaction of its own."
            );
        await Assert.That(end.CloseBrace).IsEqualTo(body.Length + 1);
    }

    [Test]
    [Arguments("", 3, 0)]
    [Arguments(" -- nothing\n /* at all */ ", 3, 0)]
    [Arguments(";;", 3, 0)]
    [Arguments("SELECT 1", 3, 1)]
    [Arguments("SELECT 1; SELECT 2;", 3, 2)]
    [Arguments("SELECT ';', \";\" -- ;\n;", 3, 1)]
    [Arguments("DO $$ BEGIN COMMIT; END $$;", 1, 1)]
    [Arguments("CREATE RULE r AS ON INSERT TO t DO (SELECT 1; SELECT 2);", 1, 1)]
    [Arguments(
        "CREATE TRIGGER g AFTER INSERT ON t BEGIN UPDATE t SET a = CASE WHEN 1 THEN 2 END; DELETE FROM t; END;",
        2,
        1
    )]
    [Arguments(
        "CREATE TEMP TRIGGER g AFTER INSERT ON t WHEN new.begin > 0 BEGIN SELECT 1; END",
        2,
        1
    )]
    [Arguments("CREATE OR REPLACE FUNCTION f() RETURNS void BEGIN ATOMIC END; SELECT 1", 1, 2)]
    [Arguments("CREATE TABLE begin_t (\"begin\" int); SELECT 1", 3, 2)]
    [Arguments("SELECT CASE WHEN 1 THEN 2 END; SELECT commit, begin FROM t", 3, 2)]
    [Arguments("CREATE VIEW v AS SELECT begin atomic FROM t; SELECT 1", 3, 2)]
    public async Task Counts_the_statements(string body, int dialects, int statements)
    {
        var end = Find(body, (SqlDialects)dialects);

        await Assert.That(end.Problem).IsNull();
        await Assert.That(end.StatementCount).IsEqualTo(statements);
    }

    // Bodies put together from pieces, each closed in itself for the database: the scanner has to find the brace
    // that follows them, whatever they hold.
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    public async Task Finds_the_brace_after_generated_bodies(int dialect)
    {
        var random = new System.Random(31 + dialect);
        var pieces = Pieces((SqlDialects)dialect);

        for (var run = 0; run < 20_000; run++)
        {
            var body = new StringBuilder();

            for (var i = random.Next(12); i > 0; i--)
            {
                // A blank after each, so that no two make another: '-' '-', '/' '*' or 'E' and a quote.
                body.Append(pieces[random.Next(pieces.Length)])
                    .Append(random.Next(4) == 0 ? '\n' : ' ');
            }

            var text = body.ToString();
            var end = SqlBlockScanner.FindEnd(
                "{" + text + "} trailing } '",
                0,
                (SqlDialects)dialect
            );

            await Assert.That(end.CloseBrace).IsEqualTo(text.Length + 1).Because(text);
        }
    }

    // Any text: the scanner gives an end inside it or a problem, and never fails.
    [Test]
    public async Task Never_fails_on_any_text()
    {
        const string Alphabet = "{}'\"`[]$-/*\\;()Ee1a_ \r\n:@#.é";
        var random = new System.Random(7);
        var failures = 0;

        for (var run = 0; run < 100_000; run++)
        {
            var text =
                "{"
                + new string([
                    .. Enumerable
                        .Range(0, random.Next(40))
                        .Select(_ => Alphabet[random.Next(Alphabet.Length)]),
                ]);

            foreach (var dialects in new[] { Postgres, Sqlite, Both })
            {
                var end = SqlBlockScanner.FindEnd(text, 0, dialects);

                var isSound = end.CloseBrace is { } close
                    ? close < text.Length && text[close] == '}'
                    : end.Problem is not null;

                failures += isSound && end.ProblemStart < text.Length ? 0 : 1;
            }
        }

        await Assert.That(failures).IsEqualTo(0);
    }

    public static IEnumerable<SqlBlockCase> Cases() =>
        JsonSerializer.Deserialize<SqlBlockCase[]>(
            File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, "Migrations", "sql-block-cases.json")
            ),
            JsonSerializerOptions.Web
        )!;

    private static string[] Pieces(SqlDialects dialect)
    {
        string[] shared =
        [
            "SELECT",
            "x",
            "1",
            ";",
            ",",
            "(",
            ")",
            "{ }",
            "'}'",
            "'{'",
            "''",
            "'a''}'",
            "\"}\"",
            "\"{\"\"\"",
            "-- } ' \" $$ /*\n",
            "/* } ' \" $$ -- */",
            "-",
            "/",
            "*",
            "+",
            "=",
            "é",
            "\\",
        ];

        string[] own =
            dialect == Postgres
                ?
                [
                    "$$ } ' \" -- /* $$",
                    "$t$ $$ } $t$",
                    "E'\\' }'",
                    "E'\\\\'",
                    "/* /* } */ { */",
                    "$1",
                    "[",
                    "]",
                    "`",
                    "a$$",
                ]
                : ["`}`", "`a``{`", "[}]", "[{'\"]", "$v", "$v(})", "/* /* } */", "$$"];

        return [.. shared, .. own];
    }

    private static SqlBlockEnd Find(string body, SqlDialects dialects) =>
        SqlBlockScanner.FindEnd("{" + body + "}", 0, dialects);
}

public sealed record SqlBlockCase(
    string Body,
    string Databases,
    string Result,
    string? Unclosed = null,
    int At = 0
);
