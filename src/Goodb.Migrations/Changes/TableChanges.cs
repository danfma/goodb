using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Changes;

/// <summary>
/// Creates a table, which is not there, with its columns and constraints. Its foreign keys are added apart, once every
/// table they refer to exists.
/// </summary>
internal sealed class CreateTable : DatabaseChange
{
    public CreateTable(CreateTableStatement table)
    {
        ArgumentNullException.ThrowIfNull(table);

        if (table.Columns.Count == 0)
        {
            throw new ArgumentException($"Table '{table.Table.Name}' has no column.");
        }

        if (table.ForeignKeys is { Count: > 0 })
        {
            throw new ArgumentException(
                $"The foreign keys of '{table.Table.Name}' are changes of their own."
            );
        }

        Table = table;
    }

    public CreateTableStatement Table { get; }

    public override IEnumerable<string> Schemas => Table.Table.Schema is { } schema ? [schema] : [];
}

internal sealed class DropTable : DatabaseChange
{
    public DropTable(TableRef table)
    {
        ArgumentNullException.ThrowIfNull(table);

        Table = table;
    }

    public TableRef Table { get; }

    public override string Deletes =>
        $"table {(Table.Schema is null ? "" : $"\"{Table.Schema}\".")}\"{Table.Name}\"";

    public override IEnumerable<string> Schemas => Table.Schema is { } schema ? [schema] : [];
}

/// <summary>Moves a table, with all it holds, to another database schema.</summary>
internal sealed class MoveTable : DatabaseChange
{
    public MoveTable(TableRef table, string schema)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);

        if (table.Schema == schema)
        {
            throw new ArgumentException($"Table '{table.Name}' is in '{schema}' already.");
        }

        Table = table;
        Schema = schema;
    }

    public TableRef Table { get; }

    public string Schema { get; }

    public override IEnumerable<string> Schemas =>
        Table.Schema is { } from ? [from, Schema] : [Schema];
}

/// <summary>
/// Renames a table. The names of its constraints stay: <see cref="PostgreSql.DerivedNames"/> gives the changes that rename those
/// that were derived from the name of the table.
/// </summary>
internal sealed class RenameTable : DatabaseChange
{
    public RenameTable(TableRef table, string name)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (table.Name == name)
        {
            throw new ArgumentException($"Table '{name}' cannot be renamed to itself.");
        }

        Table = table;
        Name = name;
    }

    public TableRef Table { get; }

    public string Name { get; }

    public override IEnumerable<string> Schemas => Table.Schema is { } schema ? [schema] : [];
}
