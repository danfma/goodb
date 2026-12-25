using System.Linq;
using System.Text;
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

    // The rows of the table of the specification, for each database that reads them as one piece.
    [Test]
    [Arguments("SELECT '}' ;", 3)]
    [Arguments("SELECT 'it''s }' ;", 3)]
    [Arguments("SELECT '\\';", 3)]
    [Arguments("SELECT \"}\" FROM t;", 3)]
    [Arguments("SELECT \"a\"\"}\" FROM t;", 3)]
    [Arguments("SELECT 1 -- }\n;", 3)]
    [Arguments("SELECT 1 /* } */;", 3)]
    [Arguments("SELECT '{', '{';", 3)]
    [Arguments("SELECT E'\\'}';", 1)]
    [Arguments("SELECT e'\\\\', E'a''}' ;", 1)]
    [Arguments("SELECT E'a'\n  -- comment\n  '\\'}';", 1)]
    [Arguments("SELECT $$ } $$;", 1)]
    [Arguments("SELECT $tag$ } $$ } $tag$;", 1)]
    [Arguments("SELECT $_1$}$_1$, $é$}$é$;", 1)]
    [Arguments("SELECT 1$$}$$;", 1)]
    [Arguments("SELECT $1, a$$, é$$ FROM t;", 1)]
    [Arguments("/* /* } */ } */ SELECT 1;", 1)]
    [Arguments("SELECT `}` FROM t;", 2)]
    [Arguments("SELECT `a``}` FROM t;", 2)]
    [Arguments("SELECT [}] FROM t;", 2)]
    [Arguments("SELECT /* /* } */ 1;", 2)]
    [Arguments("SELECT $a(}), :b::c(}), @d(}), #e(});", 2)]
    public async Task Skips_what_the_database_reads_as_one_piece(string body, int dialects)
    {
        var end = Find(body, (SqlDialects)dialects);

        await Assert.That(end.Problem).IsNull();
        await Assert.That(end.CloseBrace).IsEqualTo(body.Length + 1);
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
                    + "its own. Write sql(postgres) and sql(sqlite)."
            );
    }

    // The same texts for a database that does not read them so end earlier, or not at all.
    [Test]
    [Arguments("SELECT E'\\'}';", 2)]
    [Arguments("SELECT $$ } $$;", 2)]
    [Arguments("SELECT `}` FROM t;", 1)]
    [Arguments("SELECT [}] FROM t;", 1)]
    [Arguments("/* /* } */ } */ SELECT 1;", 2)]
    public async Task Does_not_skip_it_for_the_other(string body, int dialect)
    {
        var end = Find(body, (SqlDialects)dialect);

        await Assert.That(end.CloseBrace == body.Length + 1 && end.Problem is null).IsFalse();
    }

    [Test]
    public async Task Counts_braces_that_nothing_quotes()
    {
        var end = Find("{ { } } {}", Both);

        await Assert.That(end.CloseBrace).IsEqualTo("{ { } } {}".Length + 1);
    }

    // PostgreSQL ends a '--' comment at a carriage return alone, SQLite does not.
    [Test]
    public async Task Ends_a_line_comment_as_each_database_does()
    {
        var body = "SELECT 1 -- x\r}\n";

        await Assert.That(Find(body, Postgres).CloseBrace).IsEqualTo(body.IndexOf('}') + 1);
        await Assert.That(Find(body, Sqlite).CloseBrace).IsEqualTo(body.Length + 1);
    }

    [Test]
    public async Task Reads_a_block_for_both_when_they_agree()
    {
        var end = Find("SELECT '}';", Both);

        await Assert.That(end.Problem).IsNull();
        await Assert.That(end.StatementCount).IsEqualTo(1);
    }

    // The two examples of the specification: one database would cut the body in the wrong place.
    [Test]
    [Arguments("SELECT $$ } $$;")]
    [Arguments("SELECT [}] FROM t;")]
    public async Task Refuses_a_block_the_databases_read_to_different_ends(string body)
    {
        var end = Find(body, Both);

        await Assert
            .That(end.Problem)
            .IsEqualTo(
                "postgres and sqlite read this block to different ends. Write sql(postgres) and sql(sqlite)."
            );
        await Assert.That(end.ProblemStart).IsEqualTo(0);
    }

    [Test]
    [Arguments("SELECT 'abc }", 1, "string", 7)]
    [Arguments("SELECT 'abc }", 2, "string", 7)]
    [Arguments("SELECT 'abc }", 3, "string", 7)]
    [Arguments("SELECT E'abc\\' }", 1, "string", 7)]
    [Arguments("SELECT \"abc }", 3, "quoted name", 7)]
    [Arguments("SELECT `abc }", 2, "quoted name", 7)]
    [Arguments("SELECT [abc }", 2, "quoted name", 7)]
    [Arguments("SELECT $a$ $b$ }", 1, "dollar quote", 7)]
    [Arguments("SELECT /* }", 1, "comment", 7)]
    [Arguments("SELECT /* }", 2, "comment", 7)]
    [Arguments("SELECT /* /* */ }", 1, "comment", 7)]
    public async Task Says_where_what_is_not_closed_starts(
        string body,
        int dialects,
        string what,
        int at
    )
    {
        var end = Find(body, (SqlDialects)dialects);

        await Assert.That(end.CloseBrace).IsNull();
        await Assert.That(end.Problem).IsEqualTo($"the {what} that starts here is not closed.");
        // The body starts after "{" at 0.
        await Assert.That(end.ProblemStart).IsEqualTo(at + 1);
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
