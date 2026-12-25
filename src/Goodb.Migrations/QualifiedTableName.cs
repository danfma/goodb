using System;
using Goodb.Abstractions.Migrations;

namespace Goodb.Migrations;

/// <summary>What names a table: its schema, its name, and whether <c>@table</c> gave that name (027).</summary>
internal readonly record struct QualifiedTableName
{
    private QualifiedTableName(string? schema, string name, bool isExplicit)
    {
        Schema = schema;
        Name = name;
        IsExplicit = isExplicit;
    }

    /// <summary>The database schema, or <see langword="null"/> when there is none.</summary>
    public string? Schema { get; }

    public string Name { get; }

    /// <inheritdoc cref="TableSnapshot.IsNameExplicit" />
    public bool IsExplicit { get; }

    /// <summary>
    /// What makes it the same table: where <c>@table</c> gave the name does not, as a snapshot from before 027 does
    /// not say.
    /// </summary>
    public (string Schema, string Name) Identity => (Schema ?? "", Name);

    public static QualifiedTableName From(string? schema, string name, bool isExplicit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return new QualifiedTableName(schema, name, isExplicit);
    }

    public static QualifiedTableName Of(TableSnapshot table) =>
        From(table.Schema, table.Name, table.IsNameExplicit);

    public static QualifiedTableName Of(ForeignKeyTarget target) =>
        From(target.Schema, target.Table, target.IsNameExplicit);

    public static QualifiedTableName Of(DropTableOperation operation) =>
        From(operation.Schema, operation.Name, operation.IsNameExplicit);

    public static QualifiedTableName Of(AddColumnOperation operation) =>
        From(operation.Schema, operation.Table, operation.IsNameExplicit);

    public static QualifiedTableName Of(DropColumnOperation operation) =>
        From(operation.Schema, operation.Table, operation.IsNameExplicit);

    public static QualifiedTableName Of(AddConstraintOperation operation) =>
        From(operation.Schema, operation.Table, operation.IsNameExplicit);

    public static QualifiedTableName Of(DropConstraintOperation operation) =>
        From(operation.Schema, operation.Table, operation.IsNameExplicit);

    public static QualifiedTableName Of(RenameConstraintOperation operation) =>
        From(operation.Schema, operation.Table, operation.IsNameExplicit);

    public static QualifiedTableName Of(SetDefaultOperation operation) =>
        From(operation.Schema, operation.Table, operation.IsNameExplicit);
}
