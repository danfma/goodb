using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.Sqlite;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>What one statement of an alteration in place does, as far as the database has to be asked about it.</summary>
internal enum SqliteStepKind
{
    Other,

    /// <summary><c>DROP CONSTRAINT</c> of a foreign key, which SQLite does not document.</summary>
    DropForeignKey,

    DropCheck,

    DropColumn,
}

/// <summary>One statement of an alteration in place.</summary>
/// <param name="Sql">As a script writes it.</param>
/// <param name="Kind">What the database is asked about it.</param>
/// <param name="Refusal">What it means when the rows that are there refuse it.</param>
/// <param name="Column">The column that is dropped.</param>
/// <param name="KeyColumns">The columns that a foreign key is over.</param>
/// <param name="Target">The table that a foreign key refers to.</param>
/// <param name="Name">The name of the constraint that is dropped.</param>
/// <param name="TargetColumns">The referenced columns of a foreign key, paired with <paramref name="KeyColumns"/>.</param>
/// <param name="DeleteRule">The <c>ON DELETE</c> rule of a foreign key that is dropped.</param>
internal sealed record SqliteStep(
    string Sql,
    SqliteStepKind Kind = SqliteStepKind.Other,
    RowsThatRefuse? Refusal = null,
    string? Column = null,
    IReadOnlyList<string>? KeyColumns = null,
    string? Target = null,
    string? Name = null,
    IReadOnlyList<string>? TargetColumns = null,
    ForeignKeyDeleteRule DeleteRule = ForeignKeyDeleteRule.None
)
{
    /// <summary>The statement that drops a constraint in place, as the history records it.</summary>
    public static string DropOfConstraint(string table, string name) =>
        $"ALTER TABLE {SqliteRenderer.Instance.Quote(table)} DROP CONSTRAINT {SqliteRenderer.Instance.Quote(name)}";
}

/// <summary>
/// The alteration of one table: the statements of <c>ALTER TABLE</c> that make it, and what a rebuild needs when they
/// cannot.
/// </summary>
/// <param name="Table">The name of the table in the database.</param>
/// <param name="Change">The table as it is and as it is to be.</param>
/// <param name="Steps">The statements in place; of no use when the table has to be rebuilt.</param>
/// <param name="MustRebuild">Whether no statement in place gives the table that is asked for.</param>
/// <param name="AddedWithComputedDefault">
/// The columns that the statements add with a default that each row computes, the instant of the statement or a function,
/// which SQLite takes only for a table without rows.
/// </param>
internal sealed record SqliteAlteration(
    string Table,
    AlterSqliteTable Change,
    IReadOnlyList<SqliteStep> Steps,
    bool MustRebuild,
    IReadOnlyList<string> AddedWithComputedDefault
);
