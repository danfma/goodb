using System.Text;
using System.Text.RegularExpressions;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// The script of <see cref="IScriptText"/> for SQLite, which has to be run with <c>sqlite3 -bail</c>: a statement that
/// fails does not end the transaction there, so the shell has to stop. Each block records its migration first, and
/// guards what it cannot say in a statement with a check that fails.
/// </summary>
internal sealed class SqliteScriptText(HistorySchema schema) : IScriptText
{
    private const string Guards = "goodb_guard";

    private static readonly Regex OfTheProvider = new(
        $@"\bgoodb_\w+\s*\(|\b{SqliteRenderer.DecimalCollation}\b",
        RegexOptions.None,
        TimeSpan.FromSeconds(1)
    );

    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    public string Write(IReadOnlyList<ScriptedMigration> migrations, string toolVersion)
    {
        var history = new SqliteHistoryTable(schema);
        var script = new StringBuilder();

        Line(script, "-- Migrations of Goodb, for SQLite.");

        Line(
            script,
            "-- Run it with 'sqlite3 -bail': without it, the statements after one that fails run all the same."
        );

        if (migrations.Any(NeedsTheProvider))
        {
            Line(
                script,
                "-- It uses functions and the collation 'goodb_decimal' that the Goodb provider registers and the plain "
                    + "sqlite3 shell does not have."
            );
        }

        Line(script, ".bail on");
        Settings(script);
        Line(script, history.Creation + ";");

        foreach (var scripted in migrations)
        {
            Block(script, history, scripted, toolVersion);
        }

        Line(script, string.Empty);
        Line(script, "PRAGMA foreign_keys = ON;");

        return script.ToString();
    }

    private static void Block(
        StringBuilder script,
        SqliteHistoryTable history,
        ScriptedMigration scripted,
        string toolVersion
    )
    {
        var (migration, previous, externals) = scripted;

        var record =
            history.Insertion(
                Literal(migration.File.Name.Value),
                Literal(migration.Hash.Value),
                Literal(toolVersion),
                Literal(SqliteHistoryTable.NameOf(RecordedBy.Script)),
                Literal(migration.Sql)
            ) + ";";

        Line(script, string.Empty);
        Line(script, $"-- {migration.File.Label}  {migration.Hash.Value}");

        foreach (var note in migration.ScriptNotes)
        {
            Line(script, $"-- {note}");
        }

        // As apply runs it: off in a transaction, so that no drop deletes the rows of another table.
        Line(script, $"PRAGMA foreign_keys = {(migration.RunsInTransaction ? "OFF" : "ON")};");

        if (migration.RunsInTransaction)
        {
            Line(script, "BEGIN IMMEDIATE;");
        }

        Guard(script, OfItsShape(history), $"{history.Name} is of an earlier version");

        if (previous is not null)
        {
            var name = previous.File.Name.Value;

            Guard(
                script,
                $"EXISTS (SELECT 1 FROM {history.Qualified} WHERE \"name\" = {Literal(name)})",
                $"{name} has to be applied first"
            );
        }

        if (migration.RunsInTransaction)
        {
            Transaction(script, migration, externals, record);

            return;
        }

        // The record goes last, so the block guards its own name before its statements.
        var own = migration.File.Name.Value;

        Guard(
            script,
            $"NOT EXISTS (SELECT 1 FROM {history.Qualified} WHERE \"name\" = {Literal(own)})",
            $"{own} is applied already"
        );

        RefuseOtherExternals(script, migration, externals);
        Statements(script, migration);
        Line(script, record);
    }

    private static void Transaction(
        StringBuilder script,
        PreparedMigration migration,
        IReadOnlyList<AskedExternal> externals,
        string record
    )
    {
        const string Orphans = "goodb_orphans";

        Line(script, record);
        RefuseOtherExternals(script, migration, externals);
        Line(script, $"CREATE TEMP TABLE {Orphans} AS {SqliteForeignKeyCheck.Orphans};");
        Statements(script, migration);

        Guard(
            script,
            $"NOT EXISTS (SELECT 1 FROM ({SqliteForeignKeyCheck.Orphans}) AS o LEFT JOIN {Orphans} AS b "
                + "ON b.child = o.child AND b.parent = o.parent AND b.via = o.via AND b.number = o.number "
                + "WHERE b.child IS NULL)",
            $"{migration.File.Name.Value} leaves rows without the row they refer to"
        );

        Guard(
            script,
            $"NOT EXISTS ({SqliteForeignKeyCheck.MissingTables})",
            $"{migration.File.Name.Value} leaves a foreign key to a table that is not there"
        );

        Line(script, $"DROP TABLE temp.{Orphans};");
        Line(script, "COMMIT;");
    }

    // A guard says one text, so it names what differs, and 'apply' or 'status' says in what.
    private static void RefuseOtherExternals(
        StringBuilder script,
        PreparedMigration migration,
        IReadOnlyList<AskedExternal> externals
    )
    {
        foreach (var external in externals)
        {
            Guard(
                script,
                $"NOT EXISTS ({SqliteExternalQuestion.Of(external)})",
                $"{DiagnosticDescriptors.ExternalTableDiffers.Id}: {migration.File.Label} was not applied: the database does "
                    + $"not have what the external {external.Table.External!.Noun} {external.Table.Declared.Entity} declares; "
                    + "'goodb migration status' says what differs"
            );
        }
    }

    private static void Statements(StringBuilder script, PreparedMigration migration)
    {
        foreach (var statement in migration.Statements.Where(x => x is not SqliteReadOfView))
        {
            if (statement is SqliteDropViewStatement view)
            {
                RefuseDependents(script, view.View, ViewReaders(view));
            }

            if (statement is SqliteDropTableStatement drop)
            {
                RefuseUnknownColumns(script, drop);
                var table = SqliteRenderer.TableName(drop.Drop.Table.Table);
                RefuseDependents(script, table, $"lower(tbl_name) <> {Fold(table)}");
            }

            if (statement is SqliteAlterationStatement { Alteration: var alteration })
            {
                Alteration(script, alteration);
            }
            else
            {
                Line(script, statement.Terminated);
            }

            // As apply does after a block, before what counts on them.
            if (statement.IsAsWritten)
            {
                Settings(script);
            }
        }
    }

    // SQLite drops the first constraint of a name, which may be of another member: a reference that was renamed keeps the
    // name of its key, and a later one may have taken that name too.
    private static void Alteration(StringBuilder script, SqliteAlteration alteration)
    {
        foreach (var step in alteration.Steps)
        {
            if (step.Kind == SqliteStepKind.DropForeignKey)
            {
                Guard(
                    script,
                    $"EXISTS ({KeysOf(alteration.Table, step)})",
                    $"{alteration.Table} has no foreign key of {string.Join(", ", step.KeyColumns!)}"
                );
            }
            else if (step.Kind == SqliteStepKind.DropCheck)
            {
                Guard(
                    script,
                    ChecksNamed(alteration.Table, step.Name!) + " = 1",
                    $"{alteration.Table} has not one check {step.Name}"
                );
            }

            Line(script, step.Sql + ";");

            if (step.Kind == SqliteStepKind.DropForeignKey)
            {
                Guard(
                    script,
                    $"NOT EXISTS ({KeysOf(alteration.Table, step)})",
                    $"{step.Name} is not the foreign key of {string.Join(", ", step.KeyColumns!)} alone"
                );
            }
            else if (step.Kind == SqliteStepKind.DropCheck)
            {
                Guard(
                    script,
                    ChecksNamed(alteration.Table, step.Name!) + " = 0",
                    $"{step.Name} is not the check alone"
                );
            }
        }
    }

    // The keys that hold in those columns, and in no other, the columns of the target beside them. A key that was written
    // without the columns of its target has none here, and is over its primary key.
    private static string KeysOf(string table, SqliteStep step)
    {
        var pairs = step.KeyColumns!.Zip(
                step.TargetColumns!,
                static (own, referred) =>
                    $"lower(\"from\") = {Literal(SqliteNameComparer.Fold(own))} "
                    + $"AND coalesce(lower(\"to\") = {Literal(SqliteNameComparer.Fold(referred))}, 1)"
            )
            .ToList();

        var isOfTheKey = string.Join(" OR ", pairs);

        return $"SELECT 1 FROM pragma_foreign_key_list({Literal(table)}) WHERE lower(\"table\") = "
            + $"{Literal(SqliteNameComparer.Fold(step.Target!))} GROUP BY id "
            + $"HAVING count(*) = {pairs.Count} AND sum({isOfTheKey}) = {pairs.Count}";
    }

    // How many checks of a name there are, as Goodb writes them. One that is written in another way is not counted, so the
    // script stops; and so it does when what was dropped was not the one that was.
    private static string ChecksNamed(string table, string name)
    {
        var written = $"constraint {SqliteNameComparer.Fold(Renderer.Quote(name))} check";

        return $"(SELECT (length(sql) - length(replace(lower(sql), {Literal(written)}, ''))) / length({Literal(written)}) "
            + $"FROM sqlite_schema WHERE type = 'table' AND lower(name) = {Literal(SqliteNameComparer.Fold(table))})";
    }

    private static void Settings(StringBuilder script)
    {
        foreach (var setting in SqliteSessionReset.Guarded)
        {
            Line(script, setting + ";");
        }
    }

    // What a rebuild and a drop of apply refuse, as far as a statement can tell it.
    private static void RefuseUnknownColumns(StringBuilder script, SqliteDropTableStatement drop)
    {
        var table = SqliteRenderer.TableName(drop.Drop.Table.Table);

        var known = string.Join(
            ", ",
            drop.Drop.Table.Columns.Select(x => Literal(SqliteNameComparer.Fold(x.Name)))
        );

        Guard(
            script,
            $"NOT EXISTS (SELECT 1 FROM pragma_table_xinfo({Literal(table)}) WHERE lower(name) NOT IN ({known}))",
            $"{DiagnosticDescriptors.SqliteWouldLose.Id}: {table} has a column that no migration declares"
        );
    }

    // By the name as a statement writes it, which is in quotes where it has a point. A view that only holds the name in a
    // text is refused too.
    private static void RefuseDependents(StringBuilder script, string table, string others)
    {
        Guard(
            script,
            "NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE type IN ('view', 'trigger') "
                + $"AND {others} AND ({SqliteTableGuard.NamedInStatementCondition(table)}))",
            $"{DiagnosticDescriptors.SqliteWouldLose.Id}: a view or a trigger refers to {table}"
        );
    }

    // The triggers of the view are among them, and the views that the migrations keep are not.
    private static string ViewReaders(SqliteDropViewStatement drop) =>
        $"NOT (type = 'view' AND lower(name) IN ({string.Join(", ", drop.Others.Prepend(drop.View).Select(Fold))}))";

    private static string Fold(string name) => Literal(SqliteNameComparer.Fold(name));

    // A check that fails is an error, whose message holds its name.
    private static void Guard(StringBuilder script, string condition, string failure)
    {
        Line(
            script,
            $"CREATE TEMP TABLE {Guards} (ok INTEGER CONSTRAINT {Renderer.Quote(failure)} CHECK (ok));"
        );

        Line(script, $"INSERT INTO {Guards} SELECT {condition};");
        Line(script, $"DROP TABLE temp.{Guards};");
    }

    // A table of the name of the history without its columns was made by something else.
    private static string OfItsShape(SqliteHistoryTable history) =>
        $"EXISTS (SELECT 1 FROM pragma_table_info({Literal(history.Name)}) WHERE name = 'how')";

    // Not a name that a change goes through, as "goodb_aside_0": that one is of a table or a column.
    private static bool NeedsTheProvider(ScriptedMigration scripted) =>
        scripted.Migration.Statements.Any(x => OfTheProvider.IsMatch(x.Sql));

    private static string Literal(string value) => "'" + value.Replace("'", "''") + "'";

    // The line ends of a script are those of a migration file, whatever the system that writes it.
    private static void Line(StringBuilder script, string text) => script.Append(text).Append('\n');
}
