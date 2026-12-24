using Goodb.Abstractions.Migrations;

namespace Goodb.Migrations.MigrationDdl;

/// <summary>One statement of a rendered migration.</summary>
/// <param name="Sql">The DDL, or <see langword="null"/> when the dialect cannot express it.</param>
/// <param name="Operation">The operation the statement comes from.</param>
/// <param name="ForeignKey">The foreign key the statement adds to existing rows, if it adds one.</param>
public sealed record MigrationStatement(
    string? Sql,
    MigrationOperation Operation,
    ForeignKeyAddition? ForeignKey = null
);

/// <summary>A foreign key added to a table, which the rows of that table may break.</summary>
/// <param name="Table">The table, qualified and quoted for the dialect.</param>
/// <param name="Column">The referencing column.</param>
/// <param name="Constraint">The name of the constraint.</param>
/// <param name="ReferencedTable">The referenced table, qualified and quoted for the dialect.</param>
/// <param name="ReferencedColumn">The referenced column.</param>
public sealed record ForeignKeyAddition(
    string Table,
    string Column,
    string Constraint,
    string ReferencedTable,
    string ReferencedColumn
);
