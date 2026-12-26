using Goodb.PostgreSql;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Changes.PostgreSql;

/// <summary>
/// The statements that make each change on PostgreSQL, in the order in which the changes are given (031, piece G).
/// What a column, a constraint and a foreign key are is written by the renderer of the generated code.
/// </summary>
internal static class PostgreSqlChangeSql
{
    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    public static IReadOnlyList<ChangeSql> Write(IEnumerable<SourcedChange> changes) =>
        [.. changes.SelectMany(x => Write(x.Change, x.Source))];

    private static IEnumerable<ChangeSql> Write(DatabaseChange change, StatementSource source) =>
        change switch
        {
            CreateSchema x => [One(Renderer.Render(new CreateSchemaStatement(x.Schema)), source)],
            DropSchema x => [One($"DROP SCHEMA {Renderer.Quote(x.Schema)}", source)],
            RenameSchema x =>
            [
                One(
                    $"ALTER SCHEMA {Renderer.Quote(x.From)} RENAME TO {Renderer.Quote(x.To)}",
                    source
                ),
            ],
            CreateTable x => [Create(x, source)],
            AddPolicy x =>
            [
                One(Renderer.EnableRowSecurity(x.Table), source),
                One(Renderer.CreatePolicy(x.Table, x.Policy), source),
                One(Renderer.CommentOnPolicy(x.Table, x.Policy), source),
            ],
            DropPolicy x => Drop(x, source),
            DropTable x => [One($"DROP TABLE {Renderer.QualifyTable(x.Table)}", source)],
            MoveTable x => [One($"{Alter(x.Table)} SET SCHEMA {Renderer.Quote(x.Schema)}", source)],
            RenameTable x => [One($"{Alter(x.Table)} RENAME TO {Renderer.Quote(x.Name)}", source)],
            ColumnChange x => Column(x, source),
            AddConstraint x => [ConstraintSql.Add(x, source)],
            DropConstraint x => [ConstraintSql.Drop(x, source)],
            DropConstraintByName x => [ConstraintSql.Drop(x, source)],
            RenameConstraint x => [ConstraintSql.Rename(x, source)],
            AddForeignKey x => [ConstraintSql.Add(x, source)],
            DropForeignKey x => [ConstraintSql.Drop(x, source)],
            RenameForeignKey x => [ConstraintSql.Rename(x, source)],
            RunSql x => AsWritten(x, source),
            WriteRows x =>
            [
                new DataSql(
                    Renderer.RenderWritten(
                        x.Statement,
                        y => PostgreSqlBoundLiteral.Of(x.Binds[y - 1])
                    ),
                    source
                ),
            ],
            DropStated => [],
            ExtensionChange x => [ExtensionChangeSql.Of(x, source)],
            _ => throw new NotSupportedException($"Unknown change: {change.GetType().Name}"),
        };

    private static IEnumerable<ChangeSql> Drop(DropPolicy change, StatementSource source)
    {
        var table = Renderer.QualifyTable(change.Table);

        // A database taken over by 'baseline' or 'mark' may be without it. One of another name that it has stays, and holds.
        yield return One($"DROP POLICY IF EXISTS {Renderer.Quote(change.Name)} ON {table}", source);

        if (change.IsReplaced)
        {
            yield break;
        }

        // Row security stays while a policy that somebody else wrote still needs it.
        yield return One(
            PostgreSqlText.Block(
                $"""
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM pg_policy WHERE polrelid = {PostgreSqlText.Literal(
                    table
                )}::regclass) THEN
                        ALTER TABLE {table} DISABLE ROW LEVEL SECURITY;
                    END IF;
                END
                """
            ),
            source
        );
    }

    private static ChangeSql One(string sql, StatementSource source) => new(sql, source);

    private static string Alter(TableRef table) => "ALTER TABLE " + Renderer.QualifyTable(table);

    // The renderer of the generated code leaves the foreign keys out of a table, as it adds them once all exist. Those
    // that a change is given are part of the table it creates.
    private static ChangeSql Create(CreateTable change, StatementSource source)
    {
        var keys = (change.Table.ForeignKeys ?? []).Select(Renderer.ForeignKeyDefinition);
        var elements = keys.Prepend(Renderer.TableElements(change.Table));

        return One(
            $"CREATE TABLE {Renderer.QualifyTable(change.Table.Table)} ({string.Join(", ", elements.Where(x => x.Length > 0))})",
            source
        );
    }

    private static IEnumerable<ChangeSql> Column(ColumnChange change, StatementSource source)
    {
        var table = Renderer.QualifyTable(change.Table);
        var column = Renderer.Quote(change.Column);
        var alterColumn = $"ALTER TABLE {table} ALTER COLUMN {column}";

        return change switch
        {
            AddColumn x => Add(x, source),
            DropColumn => [One($"ALTER TABLE {table} DROP COLUMN {column}", source)],
            RenameColumn x =>
            [
                One(
                    $"ALTER TABLE {table} RENAME COLUMN {column} TO {Renderer.Quote(x.Name)}",
                    source
                ),
            ],
            ChangeColumnType x => Retype(alterColumn, x, source),
            ChangeColumnDefault x =>
            [
                One(
                    x.Default is null
                        ? $"{alterColumn} DROP DEFAULT"
                        : $"{alterColumn} SET DEFAULT {Renderer.DefaultExpression(x.Default)}",
                    source
                ),
            ],
            ChangeSessionDefault x =>
            [
                One(
                    x.Value is null
                        ? $"{alterColumn} DROP DEFAULT"
                        : $"{alterColumn} SET DEFAULT {DefaultOf(x.Definition, x.Value)}",
                    source
                ),
            ],
            RequireColumn x => Require(x, source),
            FillColumn x => [Fill(change, x.ExistingRows, source)],
            MakeColumnOptional => [One($"{alterColumn} DROP NOT NULL", source)],
            _ => throw new NotSupportedException($"Unknown change: {change.GetType().Name}"),
        };
    }

    // The value for the rows that are there is given as a default, which then makes way for that of the column.
    private static IEnumerable<ChangeSql> Add(AddColumn change, StatementSource source)
    {
        var table = Renderer.QualifyTable(change.Table);

        var definition = change.ExistingRows is null
            ? change.Definition
            : change.Definition with
            {
                Default = change.ExistingRows,
                SessionDefault = null,
            };

        var refusal = definition is { NotNull: true, Default: null }
            ? new RowsThatRefuse(
                "23502",
                $"{table} has rows, and they have no value for {Renderer.Quote(change.Column)}.",
                $"SELECT * FROM {table};"
            )
            : null;

        yield return new ChangeSql(
            $"ALTER TABLE {table} ADD COLUMN {Renderer.ColumnDefinition(definition, tableKey: null)}",
            source,
            refusal
        );

        if (change.ExistingRows is not null)
        {
            var alterColumn = $"ALTER TABLE {table} ALTER COLUMN {Renderer.Quote(change.Column)}";

            yield return One(StandingDefault(alterColumn, change.Definition), source);
        }
    }

    // What the column has once the rows that were there took their value.
    private static string StandingDefault(string alterColumn, ColumnDef definition) =>
        definition switch
        {
            { SessionDefault: { } session } =>
                $"{alterColumn} SET DEFAULT {DefaultOf(definition, session)}",
            { Default: not null } =>
                $"{alterColumn} SET DEFAULT {Renderer.ColumnDefaultOf(definition)}",
            _ => $"{alterColumn} DROP DEFAULT",
        };

    private static string DefaultOf(ColumnDef definition, SessionExpr session) =>
        PostgreSqlSetting.Default(
            session,
            ColumnCast.Of(definition.ColumnType, definition.DslType)
        );

    // Two types may be one of PostgreSQL, as 'Byte' and 'Short', and then nothing runs.
    private static IEnumerable<ChangeSql> Retype(
        string alterColumn,
        ChangeColumnType change,
        StatementSource source
    )
    {
        var (before, after) = (change.Before, change.After);
        var type = Renderer.ColumnTypeName(after);

        if (type == Renderer.ColumnTypeName(before))
        {
            yield break;
        }

        if (before.ColumnType == after.ColumnType)
        {
            yield return One($"{alterColumn} TYPE {type}", source);
            yield break;
        }

        // PostgreSQL does not convert a default with its column, and is told how to convert the values. The cast has no
        // length, so that a longer value is refused rather than cut.
        if (before.Default is not null)
        {
            yield return One($"{alterColumn} DROP DEFAULT", source);
        }

        var cast = after.ColumnType?.Unlimited ?? Renderer.TypeName(after.DslType);
        var column = Renderer.Quote(change.Column);

        yield return One($"{alterColumn} TYPE {type} USING {column}::{cast}", source);
    }

    private static IEnumerable<ChangeSql> Require(RequireColumn change, StatementSource source)
    {
        var table = Renderer.QualifyTable(change.Table);
        var column = Renderer.Quote(change.Column);

        if (change.ExistingRows is { } value)
        {
            yield return Fill(change, value, source);
        }

        yield return new ChangeSql(
            $"ALTER TABLE {table} ALTER COLUMN {column} SET NOT NULL",
            source,
            new RowsThatRefuse(
                "23502",
                $"{table} has rows with no {column}.",
                $"SELECT * FROM {table} WHERE {column} IS NULL;"
            )
        );
    }

    private static ChangeSql Fill(ColumnChange change, ColumnLiteral value, StatementSource source)
    {
        var column = Renderer.Quote(change.Column);

        return One(
            $"UPDATE {Renderer.QualifyTable(change.Table)} SET {column} = {Renderer.DefaultExpression(value)} "
                + $"WHERE {column} IS NULL",
            source
        );
    }

    // One statement at a time, each as written: a driver sends one, and PostgreSQL takes no more of one that it binds.
    private static IEnumerable<ChangeSql> AsWritten(RunSql change, StatementSource source) =>
        change
            .StatementsFor(SqlDialects.PostgreSql)
            .Select(x => new ChangeSql(x, source, IsAsWritten: true));
}
