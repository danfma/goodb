using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Applying;

/// <summary>The <c>ON DELETE</c> action read from a database catalog (084).</summary>
internal enum DatabaseDeleteAction
{
    NoAction,
    Cascade,
    SetNull,
    SetDefault,
    Restrict,
}

/// <summary>One foreign key read from a database catalog (084).</summary>
internal sealed record FoundForeignKey(
    string? Name,
    TableRef Target,
    IReadOnlyList<ForeignKeyColumn> Columns,
    DatabaseDeleteAction Action,
    IReadOnlyList<string> SetNullColumns
);

/// <summary>What a database has of the foreign key delete rules of one table (084).</summary>
/// <param name="Table">The table, as a message names it.</param>
/// <param name="Mismatched">
/// Foreign keys where the schema declares a delete rule (<c>@when_deleted</c> or a collection table cascade) and
/// the database has another rule or lacks the foreign key.
/// </param>
/// <param name="Warnings">
/// Foreign keys where the schema declares no delete rule and the database has a non-default one (remark only, never
/// a failure).
/// </param>
internal sealed record ForeignKeyFindings(
    string Table,
    IReadOnlyList<string> Mismatched,
    IReadOnlyList<string> Warnings
);
