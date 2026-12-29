using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Parsing.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Language.Tests.Migrations.ParsedMigrations;

namespace Goodb.Language.Tests.Migrations;

// 'database::thing' exists in that database only: 'postgres::sql { … }' and 'sqlite::sql { … }'.
public sealed class DatabaseSqlBlockTests
{
    [Test]
    [Arguments("sql { SELECT 1; }", "PostgreSql, Sqlite")]
    [Arguments("postgres::sql { SELECT 1; }", "PostgreSql")]
    [Arguments("sqlite::sql { SELECT 1; }", "Sqlite")]
    [Arguments("postgres :: sql { SELECT 1; }", "PostgreSql")]
    [Arguments("postgres::sql { SELECT $$ } $$; }", "PostgreSql")]
    [Arguments("sqlite::sql { SELECT [}]; }", "Sqlite")]
    [Arguments("drop entity A; postgres::sql { SELECT '}'; }", "PostgreSql")]
    [Arguments("declare { } run { sqlite::sql { SELECT `}`; } }", "Sqlite")]
    [Arguments("without transaction;\npostgres::sql { SELECT $$ } $$; }", "PostgreSql")]
    public async Task Reads_the_block_of_the_database_before_it(string text, string databases)
    {
        var file = Parse(text);

        await Assert.That(Places(file)).IsEqualTo("");
        await Assert.That(Blocks(file)).IsEqualTo(databases);
    }

    [Test]
    [Arguments("sql(postgres) { SELECT $$ } $$; }", "'sql(postgres)'", "'postgres::sql'")]
    [Arguments("sql(sqlite) { SELECT [}]; }", "'sql(sqlite)'", "'sqlite::sql'")]
    [Arguments("sql(postgres, sqlite) { SELECT 1; }", "'sql(postgres, sqlite)'", "'sql'")]
    [Arguments("sql(sqlite, postgres) { SELECT 1; }", "'sql(sqlite, postgres)'", "'sql'")]
    [Arguments("sql postgres { SELECT '}' }", "'sql postgres'", "'postgres::sql'")]
    [Arguments("sql(postgres { SELECT '}' }", "'sql(postgres'", "'postgres::sql'")]
    [Arguments(
        "sql(mysql) { SELECT 1 }",
        "'sql(mysql)'",
        "'sql', 'postgres::sql' or 'sqlite::sql'"
    )]
    public async Task Refuses_the_old_form_once_with_the_new_text(
        string text,
        string old,
        string written
    )
    {
        var file = Parse(text + "\ntodo;");

        await Assert.That(Places(file)).IsEqualTo("ORM105(1,1)");
        await Assert.That(Messages(file)).IsEqualTo($"{old} was removed; write {written}");
        await Assert.That(Kinds(file)).IsEqualTo("Todo");
    }

    [Test]
    [Arguments("declare { } run { sql(postgres) { SELECT 1 } }")]
    [Arguments("without transaction;\nsql(postgres) { SELECT 1; SELECT 2 }")]
    public async Task Says_only_that_the_old_form_was_removed(string text)
    {
        var file = Parse(text);

        await Assert
            .That(file.Diagnostics.Select(x => x.Descriptor.Id).Single())
            .IsEqualTo("ORM105");
    }

    [Test]
    [Arguments("mysql::sql { SELECT 1 }\ntodo;", "ORM380(1,1)")]
    [Arguments("declare { } run { mysql::sql { SELECT 1 } }", "ORM380(1,19)")]
    public async Task Lists_the_databases_there_are_for_an_unknown_one(string text, string places)
    {
        var file = Parse(text);

        await Assert.That(Places(file)).IsEqualTo(places);

        await Assert
            .That(Messages(file))
            .IsEqualTo("Unknown database 'mysql'; the databases are 'postgres' and 'sqlite'");
    }

    [Test]
    [Arguments("postgres::drop entity A;\ntodo;", "ORM230(1,11)")]
    [Arguments("postgres::sql SELECT 1;\ntodo;", "ORM230(1,15)")]
    [Arguments(
        "drop entity A postgres::sql { SELECT $$ \" $$ }\ndrop;",
        "ORM655(1,14) ORM230(2,5)"
    )]
    [Arguments("drop entity A sqlite::sql { SELECT [}] }\ndrop;", "ORM655(1,14) ORM230(2,5)")]
    public async Task Says_what_is_wrong_and_where(string text, string places)
    {
        await Assert.That(Places(Parse(text))).IsEqualTo(places);
    }

    [Test]
    [Arguments("create entity postgres { sqlite: String; sql: Int; }")]
    [Arguments("create entity sqlite { postgres: String; }")]
    [Arguments("create entity sql { sql: String; }")]
    [Arguments("create module postgres; create module sqlite; create module sql;")]
    [Arguments("module postgres; module sqlite; module sql; drop entity sql;")]
    [Arguments("alter entity postgres.sqlite { add sql: Int; rename postgres to sqlite; }")]
    [Arguments("rename entity sql to postgres; rename module sqlite to sql;")]
    [Arguments("alter entity postgres { drop sql; keep sqlite; }")]
    public async Task Reserves_neither_word(string text)
    {
        await Assert.That(Places(Parse(text))).IsEqualTo("");
    }

    [Test]
    [Arguments("create module postgres sql { SELECT '}' }", "PostgreSql, Sqlite")]
    [Arguments("drop entity sqlite sql { SELECT '}' }", "PostgreSql, Sqlite")]
    [Arguments("drop entity A sqlite::sql { SELECT '}' }", "Sqlite")]
    public async Task Reads_a_block_after_a_missing_semicolon(string text, string databases)
    {
        var file = Parse(text);

        await Assert
            .That(file.Diagnostics.Select(x => x.Descriptor.Id).Single())
            .IsEqualTo("ORM655");

        await Assert.That(Blocks(file)).IsEqualTo(databases);
    }

    [Test]
    public async Task Reads_a_block_on_the_next_line_without_a_semicolon()
    {
        var file = Parse("drop entity A\nsqlite::sql { SELECT '}' }");

        await Assert.That(file.Diagnostics).IsEmpty();
        await Assert.That(Blocks(file)).IsEqualTo("Sqlite");
    }

    [Test]
    public async Task Says_at_remove_that_a_module_removes_its_schema_alone()
    {
        var file = Parse("alter module m { remove @table; }");

        await Assert.That(Places(file)).IsEqualTo("ORM230(1,18)");

        await Assert
            .That(Messages(file))
            .IsEqualTo("expected 'remove @schema;' but found 'remove'");
    }

    private static string Blocks(MigrationFile file) =>
        string.Join(
            " ",
            file.Statements.Concat(file.Statements.OfType<Declare>().SelectMany(x => x.Run))
                .OfType<SqlBlock>()
                .Select(x => x.Dialects.ToString())
        );
}
