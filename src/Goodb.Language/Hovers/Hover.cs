using System.Collections.Generic;
using Goodb.SourceGeneration.Names;

namespace Goodb.SourceGeneration.Hovers;

/// <summary>What there is to show of the name at a place: what declares it and what it is in C# and in the database.</summary>
/// <param name="Kind">What it is the name of.</param>
/// <param name="Name">The name.</param>
/// <param name="Declaration">The text that declares it, as written; null when no parser said which it is.</param>
/// <param name="Comment">The comments directly above the declaration, without their marks.</param>
/// <param name="Type">The type of a parameter, a <c>let</c>, a <c>with</c> or the entity of a row.</param>
/// <param name="Signature">The method of a unit in C#.</param>
/// <param name="Places">The columns of a member.</param>
internal sealed record Hover(
    NameKind Kind,
    string Name,
    string? Declaration,
    string? Comment,
    string? Type,
    string? Signature,
    IReadOnlyList<MemberPlace> Places
);

/// <summary>The columns that hold a member in one table: a reference to a composite key has several (040).</summary>
/// <param name="Owner">The entity, or the entity and the member of it, whose table it is.</param>
/// <param name="Schema">The database schema of the table.</param>
/// <param name="Table">The table.</param>
/// <param name="Columns">The columns, in the order of the key that they hold.</param>
/// <param name="IsOfElements">
/// Whether they are in the table of the elements of a collection, which point back through them.
/// </param>
/// <param name="ForeignKeyClause">
/// The SQL of <c>@when_deleted</c> (084) and <c>@checked_at</c> (097) on a reference, or null where it has neither.
/// </param>
/// <param name="ColumnType">
/// The type that a size or '@postgres::column_type' gives the column on PostgreSQL, or null for that of the values.
/// </param>
internal sealed record MemberPlace(
    string Owner,
    string Schema,
    string Table,
    IReadOnlyList<string> Columns,
    bool IsOfElements = false,
    string? ForeignKeyClause = null,
    string? ColumnType = null
);
