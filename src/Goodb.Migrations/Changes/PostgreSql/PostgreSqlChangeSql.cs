using Goodb.PostgreSql;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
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
            AddPolicy x => Add(x, source),
            RestatePolicy x => [Restate(x, source)],
            DropPolicy x => Drop(x, source),
            ForceRowSecurity x => [One(Renderer.ForceRowSecurity(x.Table), source)],
            UnforceRowSecurity x => [One(Renderer.UnforceRowSecurity(x.Table), source)],
            DropView x => ViewSql.Of(x, source),
            MakeView x => ViewSql.Of(x, source),
            RefuseRowSecurity x => [ViewSql.Of(x, source)],
            RefreshView x => [ViewSql.Of(x, source)],
            DropTable x => [One($"DROP TABLE {Renderer.QualifyTable(x.Table)}", source)],
            MoveTable x => [One($"{Alter(x.Table)} SET SCHEMA {Renderer.Quote(x.Schema)}", source)],
            RenameTable x => [One($"{Alter(x.Table)} RENAME TO {Renderer.Quote(x.Name)}", source)],
            ColumnChange x => Column(x, source),
            AddConstraint x => [ConstraintSql.Add(x, source)],
            DropConstraint x => [ConstraintSql.Drop(x, source)],
            DropConstraintByName x => [ConstraintSql.Drop(x, source)],
            RenameConstraint x => [ConstraintSql.Rename(x, source)],
            AddForeignKey x => AddKey(x, source),
            DropForeignKey x => [ConstraintSql.Drop(x, source)],
            RetimeForeignKey x => [ConstraintSql.Retime(x, source)],
            RenameForeignKey x => [ConstraintSql.Rename(x, source)],
            ForeignKeyCheckChange x => [One(CheckForeignKeys(x.Time), source)],
            RunSql x => AsWritten(x, source),
            DropIndex { Index.AreNullsSame: true } x => IndexSql.DropOfSameNulls(x, source),
            IndexChange x => [IndexSql.Of(x, source)],
            WriteRows x => Write(x, source),
            DropStated or StatedPolicy or StatedIndex or StatedColumn or StatedView => [],
            ExtensionChange x => [ExtensionChangeSql.Of(x, source)],
            _ => throw new NotSupportedException($"Unknown change: {change.GetType().Name}"),
        };

    private static string CheckForeignKeys(ForeignKeyCheckTime time) =>
        "SET CONSTRAINTS ALL " + (time == ForeignKeyCheckTime.Commit ? "DEFERRED" : "IMMEDIATE");

    private static ChangeSql Restate(RestatePolicy change, StatementSource source)
    {
        var (table, policy) = (change.Policy.Table, change.Policy.Policy);
        var comment = Renderer.CommentOnPolicy(table, policy);

        var found =
            $"SELECT 1 FROM pg_policy p WHERE p.polrelid = {PostgreSqlText.Literal(Renderer.QualifyTable(table))}::regclass "
            + $"AND p.polname = {PostgreSqlText.Literal(policy.Name)}";

        var wrote = PolicyCatalog.IsWritten(
            PostgreSqlText.Literal(PostgreSqlRenderer.PolicyComment(change.Was)),
            PostgreSqlText.Literal(PolicyCatalog.CommandOf(change.Was.Commands()))
        );

        var force = policy.IsForced ? $"\n        {Renderer.ForceRowSecurity(table)};" : "";

        return Making(
            policy,
            PostgreSqlText.Block(
                $"""
                BEGIN
                    IF NOT EXISTS ({found}) THEN
                        {Renderer.EnableRowSecurity(table)};{force}
                        {Renderer.CreatePolicy(table, policy)};
                        {comment};
                    ELSIF EXISTS ({found} AND {wrote}) THEN
                        {comment};
                    END IF;
                END
                """
            ),
            source
        );
    }

    private static IEnumerable<ChangeSql> Add(AddPolicy change, StatementSource source)
    {
        yield return One(Renderer.EnableRowSecurity(change.Table), source);

        if (change.Policy.IsForced)
        {
            yield return One(Renderer.ForceRowSecurity(change.Table), source);
        }

        yield return Making(
            change.Policy,
            Renderer.CreatePolicy(change.Table, change.Policy),
            source
        );

        yield return One(Renderer.CommentOnPolicy(change.Table, change.Policy), source);
    }

    private static IEnumerable<ChangeSql> AddKey(AddForeignKey change, StatementSource source) =>
        WithoutForce(change.ForcedTables, source, ConstraintSql.Add(change, source));

    private static IEnumerable<ChangeSql> Write(WriteRows change, StatementSource source) =>
        WithoutForce(
            change.ForcedTables,
            source,
            new DataSql(Renderer.RenderWritten(change.Statement, change.Binds), source)
        );

    private static IEnumerable<ChangeSql> WithoutForce(
        IReadOnlyList<TableRef> tables,
        StatementSource source,
        ChangeSql statement
    ) => ForceRowSecuritySql.Wrap(tables, source, statement);

    // A statement that makes a policy: one of roles is refused, before anything runs, while a role is not there.
    private static ChangeSql Making(PolicyDef policy, string statement, StatementSource source) =>
        policy.IsOfRoles
            ? new RolePolicyChangeSql(policy.Roles, statement, source)
            : One(statement, source);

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
            ChangeStandingDefault x => [One(StandingDefault(alterColumn, x.Definition), source)],
            RequireColumn x => Require(x, source),
            FillColumn x => Fill(x, x.ExistingRows, x.IsForced, source),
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
                CallDefault = null,
            };

        // A default of a session value has none here: 'apply' sets no value of the session.
        var refusal =
            definition is { NotNull: true, Kept: null }
            && (
                definition.SessionDefault is not null
                || Renderer.ColumnDefaultOf(definition) is null
            )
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

    // The default that the column is left with.
    private static string StandingDefault(string alterColumn, ColumnDef definition) =>
        Renderer.ColumnDefaultOf(definition) is { } value
            ? $"{alterColumn} SET DEFAULT {value}"
            : $"{alterColumn} DROP DEFAULT";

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
        if (before.HasDefault)
        {
            yield return One($"{alterColumn} DROP DEFAULT", source);
        }

        // A longer text or a larger number takes the values as they are: with 'USING' the table would be written anew
        // (079).
        if (IsOfOneKind(before, after))
        {
            yield return One($"{alterColumn} TYPE {type}", source);
            yield break;
        }

        var cast = after.ColumnType?.Unlimited ?? Renderer.TypeName(after.DslType);
        var column = Renderer.Quote(change.Column);

        yield return One($"{alterColumn} TYPE {type} USING {column}::{cast}", source);
    }

    // 'varchar' and 'text', or 'numeric' and 'numeric', of any size.
    private static bool IsOfOneKind(ColumnDef before, ColumnDef after)
    {
        var (from, to) = (KindOf(before), KindOf(after));

        return from is not null && from == to;
    }

    private static string? KindOf(ColumnDef column) =>
        (column.ColumnType?.Name ?? Renderer.TypeName(column.DslType)) switch
        {
            "text" or "varchar" => "text",
            "numeric" or "decimal" => "numeric",
            _ => null,
        };

    private static IEnumerable<ChangeSql> Require(RequireColumn change, StatementSource source)
    {
        var table = Renderer.QualifyTable(change.Table);
        var column = Renderer.Quote(change.Column);

        if (change.ExistingRows is { } value)
        {
            foreach (var statement in Fill(change, value, change.IsForced, source))
            {
                yield return statement;
            }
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

    private static IEnumerable<ChangeSql> Fill(
        ColumnChange change,
        ColumnLiteral value,
        bool isForced,
        StatementSource source
    )
    {
        var column = Renderer.Quote(change.Column);

        var update = One(
            $"UPDATE {Renderer.QualifyTable(change.Table)} SET {column} = {Renderer.DefaultExpression(value)} "
                + $"WHERE {column} IS NULL",
            source
        );

        return WithoutForce(isForced ? [change.Table] : [], source, update);
    }

    // One statement at a time, each as written: a driver sends one, and PostgreSQL takes no more of one that it binds.
    private static IEnumerable<ChangeSql> AsWritten(RunSql change, StatementSource source)
    {
        var statements = change.StatementsFor(SqlDialects.PostgreSql);

        for (var i = 0; i < statements.Count; i++)
        {
            yield return new ChangeSql(
                statements[i],
                source,
                IsAsWritten: true,
                EndsSqlBlock: i == statements.Count - 1
            );
        }
    }
}
