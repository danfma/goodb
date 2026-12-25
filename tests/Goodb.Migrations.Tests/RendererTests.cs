using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.MigrationDdl;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>
/// Runtime DDL renderer: per-dialect SQL for each operation, SQLite unsupported reporting, and the
/// C2 parity guard — a CreateTable op renders the exact CREATE TABLE shape the generator emits at build
/// time, so a migration-created table matches a from-scratch one (SC-002).
/// </summary>
public sealed class RendererTests
{
    private static readonly IMigrationDdlRenderer Pg = MigrationDdlRenderers.For(
        DialectId.PostgreSql
    );
    private static readonly IMigrationDdlRenderer Sqlite = MigrationDdlRenderers.For(
        DialectId.Sqlite
    );

    [Test]
    public async Task Postgres_create_table_matches_generator_shape()
    {
        var table = Fixtures.Table(
            "app",
            "user",
            new[] { Fixtures.Col("id", "Uuid", pk: true), Fixtures.Col("email", "String") }
        );
        var sql = Pg.Render(new CreateTableOperation(table));
        // Parity with src/Goodb.SourceGeneration/Ir/Dialects build-time output (feature 013 verified shape).
        await Assert
            .That(sql)
            .IsEqualTo(
                "CREATE TABLE IF NOT EXISTS \"app\".\"user\" (\"id\" uuid NOT NULL PRIMARY KEY, \"email\" text NOT NULL)"
            );
    }

    [Test]
    public async Task Type_map_covers_every_goodbql_type_matching_the_generator()
    {
        // Pins the runtime type map for ALL 16 GoodbQL value types to the generator's documented SQL
        // types. Combined with feature 013's real-PostgreSQL DDL tests (which lock the generator side),
        // a silent drift between the runtime renderer and the generator would require changing both this
        // test and the generator — guarding SC-002 (a migration-added column == a from-scratch one).
        (string Dsl, string Pg, string Sqlite)[] types =
        [
            ("String", "text", "TEXT"),
            ("Char", "text", "TEXT"),
            ("Byte", "smallint", "INTEGER"),
            ("Short", "smallint", "INTEGER"),
            ("Int", "integer", "INTEGER"),
            ("Long", "bigint", "INTEGER"),
            ("Float", "real", "REAL"),
            ("Double", "double precision", "REAL"),
            ("Decimal", "numeric", "TEXT COLLATE goodb_decimal"),
            ("Bool", "boolean", "INTEGER"),
            ("Uuid", "uuid", "TEXT"),
            ("DateTime", "timestamptz", "TEXT"),
            ("LocalDateTime", "timestamp", "TEXT"),
            ("Date", "date", "TEXT"),
            ("Time", "time", "TEXT"),
            ("Json", "jsonb", "TEXT"),
            ("JsonText", "json", "TEXT"),
        ];

        foreach (var (dsl, pg, sqlite) in types)
        {
            var col = Fixtures.Col("c", dsl, notNull: false);
            await Assert
                .That(Pg.Render(new AddColumnOperation("s", "t", col)))
                .IsEqualTo($"ALTER TABLE \"s\".\"t\" ADD COLUMN \"c\" {pg}");
            await Assert
                .That(Sqlite.Render(new AddColumnOperation("s", "t", col)))
                .IsEqualTo($"ALTER TABLE \"s.t\" ADD COLUMN \"c\" {sqlite}");
        }
    }

    [Test]
    public async Task Postgres_add_column_and_constraint()
    {
        var add = Pg.Render(new AddColumnOperation("todo", "todo", Fixtures.Col("done", "Bool")));
        await Assert
            .That(add)
            .IsEqualTo("ALTER TABLE \"todo\".\"todo\" ADD COLUMN \"done\" boolean NOT NULL");

        var con = Pg.Render(
            new AddConstraintOperation(
                "todo",
                "todo_list",
                Fixtures.Unique("todo_list_name_key", "name")
            )
        );
        await Assert
            .That(con)
            .IsEqualTo(
                "ALTER TABLE \"todo\".\"todo_list\" ADD CONSTRAINT \"todo_list_name_key\" UNIQUE (\"name\")"
            );
    }

    [Test]
    public async Task Postgres_drops_render()
    {
        await Assert
            .That(Pg.Render(new DropColumnOperation("todo", "todo", "done")))
            .IsEqualTo("ALTER TABLE \"todo\".\"todo\" DROP COLUMN \"done\"");
        await Assert
            .That(Pg.Render(new DropTableOperation("todo", "todo_list")))
            .IsEqualTo("DROP TABLE \"todo\".\"todo_list\"");
    }

    [Test]
    public async Task Sqlite_folds_schema_and_reports_unsupported_drops()
    {
        await Assert
            .That(
                Sqlite.Render(new AddColumnOperation("todo", "todo", Fixtures.Col("done", "Bool")))
            )
            .IsEqualTo("ALTER TABLE \"todo.todo\" ADD COLUMN \"done\" INTEGER NOT NULL");
        // SQLite cannot drop a column/constraint via ALTER → reported unsupported (null).
        await Assert.That(Sqlite.Render(new DropColumnOperation("todo", "todo", "done"))).IsNull();
        await Assert.That(Sqlite.Render(new DropConstraintOperation("todo", "todo", "x"))).IsNull();
        // SQLite has no CREATE SCHEMA.
        await Assert.That(Sqlite.Render(new CreateSchemaOperation("todo"))).IsNull();
    }

    [Test]
    public async Task Sqlite_check_literal_of_a_local_time_is_the_text_it_is_stored_as()
    {
        var constraint = new ConstraintSnapshot(
            ConstraintSnapshotKind.Check,
            "t_at_check",
            ["at"],
            "\"at\" > TIMESTAMP '2024-01-01 09:30:00.000000'"
        );

        var sql = Sqlite.Render(
            new CreateTableOperation(Fixtures.Table("s", "t", [], [constraint]))
        );

        await Assert.That(sql).Contains("\"at\" > '2024-01-01 09:30:00.000000')");
    }

    [Test]
    public async Task Sqlite_check_literal_of_infinity_is_the_last_microsecond()
    {
        var constraint = new ConstraintSnapshot(
            ConstraintSnapshotKind.Check,
            "t_at_check",
            ["at"],
            "\"at\" <= TIMESTAMP WITH TIME ZONE 'infinity' AND \"note\" <> 'infinity'"
        );

        var sql = Sqlite.Render(
            new CreateTableOperation(Fixtures.Table("s", "t", [], [constraint]))
        );

        await Assert.That(sql).Contains("\"at\" <= '9999-12-31 23:59:59.999999'");
        await Assert.That(sql).Contains("\"note\" <> 'infinity'");
    }

    [Test]
    [Arguments("DATE '2024-01-31'", "'2024-01-31'")]
    [Arguments("TIME '08:00:00'", "'08:00:00'")]
    [Arguments("TIME '18:00:00.500000'", "'18:00:00.5000000'")]
    public async Task Sqlite_check_literal_of_a_date_or_a_time_is_the_text_it_is_stored_as(
        string literal,
        string stored
    )
    {
        var constraint = new ConstraintSnapshot(
            ConstraintSnapshotKind.Check,
            "t_at_check",
            ["at"],
            $"\"at\" > {literal} AND \"note\" <> 'DATE ''2024-01-31'''"
        );

        var sql = Sqlite.Render(
            new CreateTableOperation(Fixtures.Table("s", "t", [], [constraint]))
        );

        await Assert.That(sql).Contains($"\"at\" > {stored} AND");
        await Assert.That(sql).Contains("\"note\" <> 'DATE ''2024-01-31'''");
    }

    [Test]
    [Arguments("TIMESTAMP WITH TIME ZONE '-infinity'", "'0001-01-01 00:00:00.000000'")]
    [Arguments("TIMESTAMP '-infinity'", "'0001-01-01 00:00:00.000000'")]
    [Arguments("DATE '-infinity'", "'0001-01-01'")]
    [Arguments("DATE 'infinity'", "'9999-12-31'")]
    public async Task Sqlite_check_literal_of_an_infinity_is_the_value_it_stands_for(
        string literal,
        string stored
    )
    {
        var constraint = new ConstraintSnapshot(
            ConstraintSnapshotKind.Check,
            "t_at_check",
            ["at"],
            $"\"at\" >= {literal}"
        );

        var sql = Sqlite.Render(
            new CreateTableOperation(Fixtures.Table("s", "t", [], [constraint]))
        );

        await Assert.That(sql).Contains($"\"at\" >= {stored})");
    }

    [Test]
    public async Task Sqlite_check_compares_a_whole_number_with_a_decimal_as_text()
    {
        var constraint = new ConstraintSnapshot(
            ConstraintSnapshotKind.Check,
            "t_d_check",
            ["d"],
            "\"d\" > CAST(\"n\" AS numeric) AND \"s\" <> 'CAST(\"n\" AS numeric)'"
        );

        var sql = Sqlite.Render(
            new CreateTableOperation(Fixtures.Table("s", "t", [], [constraint]))
        );

        await Assert
            .That(sql)
            .Contains(
                "\"d\" > CAST(\"n\" AS TEXT) COLLATE goodb_decimal AND \"s\" <> 'CAST(\"n\" AS numeric)')"
            );
    }

    [Test]
    public async Task Sqlite_check_compares_two_literals_as_decimal_texts()
    {
        var constraint = new ConstraintSnapshot(
            ConstraintSnapshotKind.Check,
            "t_check",
            [],
            "CAST('-99999999999999999999' AS numeric) < CAST(- 1 AS numeric)"
        );

        var sql = Sqlite.Render(
            new CreateTableOperation(Fixtures.Table("s", "t", [], [constraint]))
        );

        await Assert
            .That(sql)
            .Contains(
                "CAST('-99999999999999999999' AS TEXT) COLLATE goodb_decimal < CAST(- 1 AS TEXT) COLLATE goodb_decimal)"
            );
    }
}
