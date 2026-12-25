namespace Goodb.Migrations.Changes;

/// <summary>Creates a database schema that is not there.</summary>
internal sealed class CreateSchema : DatabaseChange
{
    public CreateSchema(string schema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);

        Schema = schema;
    }

    public string Schema { get; }

    public override IEnumerable<string> Schemas => [Schema];
}

/// <summary>Drops a database schema, which the database refuses while anything is in it.</summary>
internal sealed class DropSchema : DatabaseChange
{
    public DropSchema(string schema)
    {
        SchemaNames.RefusePublic(schema);

        Schema = schema;
    }

    public string Schema { get; }

    public override string Deletes => $"schema \"{Schema}\"";

    public override IEnumerable<string> Schemas => [Schema];
}

internal sealed class RenameSchema : DatabaseChange
{
    public RenameSchema(string from, string to)
    {
        SchemaNames.RefusePublic(from);
        SchemaNames.RefusePublic(to);
        SchemaNames.RefuseSame(from, to);

        From = from;
        To = to;
    }

    public string From { get; }

    public string To { get; }

    public override IEnumerable<string> Schemas => [From, To];
}

file static class SchemaNames
{
    // Every database has 'public', and it holds what no migration made.
    public static void RefusePublic(string schema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);

        if (schema == "public")
        {
            throw new ArgumentException("The schema 'public' is not one to drop or rename.");
        }
    }

    public static void RefuseSame(string from, string to)
    {
        if (from == to)
        {
            throw new ArgumentException($"'{from}' cannot be renamed to itself.");
        }
    }
}
