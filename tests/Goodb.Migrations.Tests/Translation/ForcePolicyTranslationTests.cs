using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Files;
using Goodb.Migrations.Translation.PostgreSql;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Translation;

/// <summary>
/// Feature 082: SQL translation, destructive checks, data-statement wrapping, and script text for <c>force: true</c>.
/// </summary>
public sealed class ForcePolicyTranslationTests
{
    private const string UnforcedCreated = """
        create module app;
        create session tenant_id: Uuid;
        create
        entity Venue {
          id: Int @primary;
          tenant_id: Uuid @default(session::tenant_id);
          name: String?;

          rules {
            postgres::policy(tenant_id == session::tenant_id);
          }
        }
        """;

    private const string ForcedCreated = """
        create module app;
        create session tenant_id: Uuid;
        create
        entity Venue {
          id: Int @primary;
          tenant_id: Uuid @default(session::tenant_id);
          name: String?;

          rules {
            postgres::policy(tenant_id == session::tenant_id, force: true);
          }
        }
        """;

    [Test]
    public async Task Gaining_force_emits_only_FORCE_without_recreating_policy_and_is_not_destructive()
    {
        var migration = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            UnforcedCreated,
            """
            module app;
            alter entity Venue {
              remove postgres::policy(tenant_id == session::tenant_id);
              add postgres::policy(tenant_id == session::tenant_id, force: true);
            }
            """
        );

        var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

        await Assert.That(migration.Drops).IsEmpty();
        await Assert.That(migration.TouchesRows).IsFalse();
        await Assert.That(sql).IsEqualTo("ALTER TABLE \"app\".\"venue\" FORCE ROW LEVEL SECURITY");
        await Assert.That(sql).DoesNotContain("DROP POLICY").And.DoesNotContain("CREATE POLICY");
    }

    [Test]
    public async Task Losing_force_emits_only_NO_FORCE_without_recreating_policy_and_requires_allow_destructive()
    {
        var migration = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            ForcedCreated,
            """
            module app;
            alter entity Venue {
              remove postgres::policy(tenant_id == session::tenant_id, force: true);
              add postgres::policy(tenant_id == session::tenant_id);
            }
            """
        );

        var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

        await Assert.That(migration.Drops).IsNotEmpty();
        await Assert.That(migration.TouchesRows).IsFalse();

        await Assert
            .That(sql)
            .IsEqualTo("ALTER TABLE \"app\".\"venue\" NO FORCE ROW LEVEL SECURITY");

        await Assert.That(sql).DoesNotContain("DROP POLICY").And.DoesNotContain("CREATE POLICY");
    }

    [Test]
    public async Task Dropping_last_forced_policy_also_emits_NO_FORCE_before_DISABLE()
    {
        var migration = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            ForcedCreated,
            """
            module app;
            alter entity Venue {
              remove postgres::policy(tenant_id == session::tenant_id, force: true);
            }
            """
        );

        var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

        await Assert.That(migration.Drops).IsNotEmpty();

        await Assert
            .That(sql)
            .Contains("ALTER TABLE \"app\".\"venue\" NO FORCE ROW LEVEL SECURITY");

        await Assert
            .That(sql)
            .Contains("DROP POLICY IF EXISTS \"venue_policy\" ON \"app\".\"venue\"");

        await Assert.That(sql).Contains("DISABLE ROW LEVEL SECURITY");
    }

    [Test]
    public async Task Fill_and_data_statements_over_forced_table_wrap_in_conditional_NO_FORCE_and_FORCE_blocks()
    {
        var fill = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            ForcedCreated,
            """
            module app;
            alter entity Venue { alter name: String = "unnamed"; }
            """
        );

        var fillSql = fill.Statements.Select(x => x.Sql).ToList();

        await Assert.That(fill.TouchesRows).IsTrue();
        await Assert.That(fillSql.Count).IsEqualTo(4);

        await Assert
            .That(fillSql[0])
            .Contains("relforcerowsecurity")
            .And.Contains("rolbypassrls")
            .And.Contains("ALTER TABLE \"app\".\"venue\" NO FORCE ROW LEVEL SECURITY")
            .And.Contains("set_config('goodb.lifted_force'");

        await Assert
            .That(fillSql[1])
            .IsEqualTo("UPDATE \"app\".\"venue\" SET \"name\" = 'unnamed' WHERE \"name\" IS NULL");

        await Assert
            .That(fillSql[2])
            .Contains("current_setting('goodb.lifted_force'")
            .And.Contains("ALTER TABLE \"app\".\"venue\" FORCE ROW LEVEL SECURITY");

        await Assert
            .That(fillSql[3])
            .IsEqualTo("ALTER TABLE \"app\".\"venue\" ALTER COLUMN \"name\" SET NOT NULL");

        var update = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            ForcedCreated,
            """
            module app;
            update Venue v where v.id > 0 set { v.name = "updated" }
            """
        );

        var updateSql = update.Statements.Select(x => x.Sql).ToList();

        await Assert.That(update.TouchesRows).IsTrue();
        await Assert.That(updateSql.Count).IsEqualTo(3);

        await Assert
            .That(updateSql[0])
            .Contains("relforcerowsecurity")
            .And.Contains("ALTER TABLE \"app\".\"venue\" NO FORCE ROW LEVEL SECURITY");

        await Assert.That(updateSql[1]).Contains("UPDATE \"app\".\"venue\"");

        await Assert
            .That(updateSql[2])
            .Contains("current_setting('goodb.lifted_force'")
            .And.Contains("ALTER TABLE \"app\".\"venue\" FORCE ROW LEVEL SECURITY");
    }

    [Test]
    public async Task Script_emits_row_security_off_for_data_fills_and_sql_blocks_and_keeps_DDL_alone_unchanged()
    {
        var ddlOnlyForcedScript = ScriptOf(
            ForcedCreated,
            "module app; alter entity Venue { add extra: Int?; }"
        );

        await Assert.That(ddlOnlyForcedScript).DoesNotContain("row_security");

        var unforcedDataScript = ScriptOf(
            UnforcedCreated,
            "module app; update Venue v where v.id > 0 set { v.name = \"x\" }"
        );

        await Assert
            .That(unforcedDataScript)
            .Contains("SET LOCAL row_security = off;")
            .And.DoesNotContain("FORCE ROW LEVEL SECURITY");

        var unforcedFillScript = ScriptOf(
            UnforcedCreated,
            "module app; alter entity Venue { alter name: String? = \"filled\"; }"
        );

        await Assert
            .That(unforcedFillScript)
            .Contains("SET LOCAL row_security = off;")
            .And.DoesNotContain("FORCE ROW LEVEL SECURITY");

        var sqliteOnlySqlScript = ScriptOf(
            UnforcedCreated,
            "module app; sqlite::sql { SELECT 1; }"
        );

        await Assert.That(sqliteOnlySqlScript).DoesNotContain("row_security");

        var forcedScript = ScriptOf(
            ForcedCreated,
            "module app; postgres::sql { SELECT 1; }",
            "without transaction; postgres::sql { CREATE INDEX CONCURRENTLY idx_venue_name ON app.venue (name); }"
        );

        await Assert.That(forcedScript).Contains("SET LOCAL row_security = off;");

        await Assert
            .That(forcedScript)
            .Contains(
                "SELECT 1\n;\nSET standard_conforming_strings = on;\nSET LOCAL row_security = off;"
            );

        await Assert.That(forcedScript).Contains("SET row_security = off;");

        await Assert
            .That(forcedScript)
            .Contains("ALTER TABLE \"app\".\"venue\" FORCE ROW LEVEL SECURITY;");
    }

    [Test]
    public async Task Script_restores_row_security_off_only_at_end_of_multi_statement_sql_block()
    {
        var txScript = ScriptOf(
            ForcedCreated,
            """
            module app;
            postgres::sql {
              SET LOCAL row_security = on;
              UPDATE app.venue SET name = 'x';
            }
            postgres::sql {
              UPDATE app.venue SET name = 'y';
            }
            """
        );

        await Assert
            .That(txScript)
            .Contains(
                "SET LOCAL row_security = on\n;\nUPDATE app.venue SET name = 'x'\n;\n"
                    + "SET standard_conforming_strings = on;\nSET LOCAL row_security = off;\n"
                    + "UPDATE app.venue SET name = 'y'\n;\n"
                    + "SET standard_conforming_strings = on;\nSET LOCAL row_security = off;"
            );

        var noTxScript = ScriptOf(
            ForcedCreated,
            """
            without transaction;
            postgres::sql { SET row_security = on; }
            postgres::sql { UPDATE app.venue SET name = 'y'; }
            """
        );

        await Assert
            .That(noTxScript)
            .Contains(
                "SET row_security = on\n;\n"
                    + "SET standard_conforming_strings = on;\nSET row_security = off;\n"
                    + "UPDATE app.venue SET name = 'y'\n;\n"
                    + "SET standard_conforming_strings = on;\nSET row_security = off;"
            );
    }

    [Test]
    public async Task Call_default_and_sql_check_count_as_row_touching_while_literal_default_and_goodbql_check_do_not()
    {
        const string withFunction = """
            create module app;
            create session tenant_id: Uuid;
            create function next_tag(): String = postgres::"app.next_tag";
            create
            entity Venue {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);
              score: Int;

              rules {
                postgres::policy(tenant_id == session::tenant_id, force: true);
              }
            }
            """;

        var callDefault = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            withFunction,
            "module app; alter entity Venue { add tag: String @default(next_tag()); }"
        );

        await Assert.That(callDefault.TouchesRows).IsTrue();

        await Assert
            .That(
                ScriptOf(
                    withFunction,
                    "module app; alter entity Venue { add tag: String @default(next_tag()); }"
                )
            )
            .Contains("SET LOCAL row_security = off;");

        var literalDefault = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            withFunction,
            "module app; alter entity Venue { add tag: String @default(\"plain\"); }"
        );

        await Assert.That(literalDefault.TouchesRows).IsFalse();

        var sqlCheck = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            withFunction,
            """
            module app;
            alter entity Venue {
              add postgres::check("app.check_score(score)", language: "sql", name: "venue_score_fn");
            }
            """
        );

        await Assert.That(sqlCheck.TouchesRows).IsTrue();

        await Assert
            .That(
                ScriptOf(
                    withFunction,
                    """
                    module app;
                    alter entity Venue {
                      add postgres::check("app.check_score(score)", language: "sql", name: "venue_score_fn");
                    }
                    """
                )
            )
            .Contains("SET LOCAL row_security = off;");

        var goodbqlCheck = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            withFunction,
            "module app; alter entity Venue { add check(score >= 0, name: \"venue_score_pos\"); }"
        );

        await Assert.That(goodbqlCheck.TouchesRows).IsFalse();
    }

    [Test]
    public async Task Adopted_forced_entity_puts_FORCE_in_script_comments()
    {
        var script = ScriptOf(
            """
            create module app;
            create session tenant_id: Uuid;
            external entity Venue {
              id: Int @primary;
              tenant_id: Uuid;
            }
            """,
            """
            module app;
            adopt
            entity Venue {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);

              rules {
                postgres::policy(tenant_id == session::tenant_id, force: true);
              }
            }
            """
        );

        await Assert
            .That(script)
            .Contains("-- ALTER TABLE \"app\".\"venue\" FORCE ROW LEVEL SECURITY;");
    }

    [Test]
    public async Task Adding_foreign_key_between_forced_tables_wraps_in_conditional_NO_FORCE_and_FORCE_blocks()
    {
        var migration = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            """
            create module app;
            create session tenant_id: Uuid;
            create
            entity Venue {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);
              tags: Set<String>(table: "venue_tags");

              rules {
                postgres::policy(tenant_id == session::tenant_id, force: true);
              }
            }
            """
        );

        var sql = migration.Statements.Select(x => x.Sql).ToList();
        var fkIndex = sql.FindIndex(x => x.Contains("ADD CONSTRAINT \"venue_tags_venue_id_fkey\""));

        await Assert.That(fkIndex).IsGreaterThanOrEqualTo(1);

        await Assert
            .That(sql[fkIndex - 1])
            .Contains("relforcerowsecurity")
            .And.Contains("ALTER TABLE \"app\".\"venue\" NO FORCE ROW LEVEL SECURITY")
            .And.Contains("ALTER TABLE \"app\".\"venue_tags\" NO FORCE ROW LEVEL SECURITY");

        await Assert
            .That(sql[fkIndex + 1])
            .Contains("current_setting('goodb.lifted_force'")
            .And.Contains("ALTER TABLE \"app\".\"venue\" FORCE ROW LEVEL SECURITY")
            .And.Contains("ALTER TABLE \"app\".\"venue_tags\" FORCE ROW LEVEL SECURITY");
    }

    [Test]
    public async Task StatementTables_accepts_known_leaf_and_count_expressions_and_throws_for_unknown_expr()
    {
        var table = new TableRef("app", "venue");
        var owner = new TableRef("app", "owner");
        var intType = GoodbType.From("Int");
        var stored = new StoredType(intType, null);
        var column = new ColumnExpr("v", "id", stored);

        var leaves = new SqlExpr[]
        {
            column,
            new RowValueExpr(0, stored),
            new ParamExpr(1, intType),
            new LiteralExpr(LiteralKind.Number, "1"),
            new NullExpr(),
            new InstantExpr(0),
            new WallClockExpr(0),
            new NowExpr(),
            new SessionExpr("app.tenant_id", intType),
            new OneExpr(intType),
            new DateExpr(DateTime.UnixEpoch),
            new TimeExpr(0),
            new FilledExpr("1"),
            new AggregateExpr(AggregateFunction.Count, null, intType, intType),
            new CheckConditionExpr(
                new ExpressionCondition(new OwnerRowExpr(owner, table, new([])))
            ),
            new CheckConditionExpr(new BoundCondition(column, new([]))),
            new CheckConditionExpr(new OneOfCondition(column, new([]))),
            new CheckConditionExpr(new LengthCondition(column, new([]))),
            new CheckConditionExpr(new AllOrNoneCondition(new([]))),
            new CheckConditionExpr(new PatternCondition("^[a-z]+$")),
        };

        var statement = new DeleteStatement(table, leaves);
        var tables = StatementTables.Of(statement);

        await Assert.That(tables).IsEquivalentTo([table, owner]);

        var unknownExpr = new DeleteStatement(table, [new UnknownTestExpr()]);

        await Assert.That(() => StatementTables.Of(unknownExpr)).Throws<NotSupportedException>();

        var unknownCondition = new DeleteStatement(
            table,
            [new CheckConditionExpr(new UnknownTestCondition())]
        );

        await Assert
            .That(() => StatementTables.Of(unknownCondition))
            .Throws<NotSupportedException>();
    }

    // 083 refuses subqueries, aggregates and navigation to another entity inside 'else update if' (ORM093), so no
    // migration text can currently produce a ConflictUpdate.Condition referencing another table; the visit in
    // StatementTables is kept defensively and verified here directly over the IR.
    [Test]
    public async Task StatementTables_visits_ConflictUpdate_Condition()
    {
        var table = new TableRef("app", "venue");
        var other = new TableRef("app", "other");

        var condition = new ExistsBlockExpr(
            new SelectBlock(new TableSource(other, "o"), new([])),
            Negated: false
        );

        var insert = new InsertStatement(
            table,
            ["id"],
            [new FilledValue("1")],
            OnConflict: new ConflictResolution(
                ["id"],
                new ConflictUpdate("v", [], condition),
                PrimaryKey: null
            )
        );

        var tables = StatementTables.Of(insert);

        await Assert.That(tables).IsEquivalentTo([table, other]);
    }

    [Test]
    public async Task Sqlite_emits_nothing_for_force_true()
    {
        var migration = PrepareLast(
            SqliteMigrationDatabase.Instance,
            UnforcedCreated,
            """
            module app;
            alter entity Venue {
              remove postgres::policy(tenant_id == session::tenant_id);
              add postgres::policy(tenant_id == session::tenant_id, force: true);
            }
            """
        );

        await Assert.That(migration.Statements).IsEmpty();
        await Assert.That(migration.Drops).IsEmpty();
    }

    private static PreparedDirectory DirectoryOf(IMigrationDatabase database, params string[] texts)
    {
        var lines = texts.Select((x, i) => $"m{i + 1} {MigrationHash.Of(x).Value} 1\n");

        var files = texts
            .Select((x, i) => new MigrationDirectoryFile($"migrations/{i + 1:D4}_m{i + 1}.goml", x))
            .Append(
                new MigrationDirectoryFile(
                    "migrations/migrations.lock",
                    "goodb-migrations 1 naming=snake_case\n" + string.Concat(lines)
                )
            )
            .ToList();

        var reading = ReadableDirectory.From(files);

        return reading.Directory is { } readable
            ? PreparedDirectory.Of(readable, database)
            : throw new InvalidOperationException(
                string.Join('\n', reading.Diagnostics.Select(x => x.Message))
            );
    }

    private static PreparedMigration PrepareLast(IMigrationDatabase database, params string[] texts)
    {
        var replay = DirectoryOf(database, texts).InFileOrder;

        return replay.Migrations.Count == texts.Length && replay.Migrations[^1].Unwritable is null
            ? replay.Migrations[^1]
            : throw new InvalidOperationException(
                string.Join(
                    '\n',
                    replay
                        .Replay.Diagnostics.Select(x => x.Message)
                        .Concat(replay.Migrations.Select(x => x.Unwritable?.Message))
                )
            );
    }

    private static string ScriptOf(params string[] texts)
    {
        var directory = DirectoryOf(PostgreSqlMigrationDatabase.Instance, texts);
        var report = MigrationScript.Write(directory.Sequence, "1", allowDestructive: true);

        return report.Script
            ?? throw new InvalidOperationException(report.Refusal?.Message ?? "No script written.");
    }

    private sealed record UnknownTestExpr : SqlExpr;

    private sealed record UnknownTestCondition : CheckCondition;
}
