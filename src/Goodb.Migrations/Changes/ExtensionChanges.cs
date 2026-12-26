namespace Goodb.Migrations.Changes;

/// <summary>A change of an extension of the database (043), which only PostgreSQL has.</summary>
internal abstract class ExtensionChange : DatabaseChange
{
    protected ExtensionChange(string name, string schema, IReadOnlyList<string> laterSchemas)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);

        Name = name;
        Schema = schema;
        LaterSchemas = laterSchemas;
    }

    public string Name { get; }

    /// <summary>The schema it is to be in; for one that is dropped, the one it was declared in.</summary>
    public string Schema { get; }

    /// <summary>Those that the migrations after this change move it to, in their order.</summary>
    public IReadOnlyList<string> LaterSchemas { get; }

    public override IEnumerable<string> Schemas => [Schema];
}

/// <summary>Makes an extension active in its schema.</summary>
internal sealed class ActivateExtension(
    string name,
    string schema,
    IReadOnlyList<string> laterSchemas
) : ExtensionChange(name, schema, laterSchemas);

/// <summary>Takes an extension to its schema, wherever it is.</summary>
internal sealed class MoveExtension(string name, string schema, IReadOnlyList<string> laterSchemas)
    : ExtensionChange(name, schema, laterSchemas);

/// <summary>Drops an extension, which the database refuses while anything depends on it.</summary>
internal sealed class RemoveExtension(string name, string schema)
    : ExtensionChange(name, schema, [])
{
    public override string Deletes => $"extension \"{Name}\"";
}
