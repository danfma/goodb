namespace Goodb.Testing.PostgreSql;

/// <summary>
/// A schema that is created once in the <see cref="PostgresServer"/>, when a database with it is first asked for, and
/// that every <see cref="PostgresDatabase"/> asked of it is a copy of.
/// </summary>
/// <remarks>
/// A copy has all that is in the database: tables, owners, grants, policies and extensions. It does not have what
/// PostgreSQL keeps about the database itself, which is what <c>ALTER DATABASE … SET</c> and <c>GRANT … ON DATABASE</c>
/// say.
/// </remarks>
public sealed class PostgresTemplate
{
    // A creation that failed is kept as well: every test that asks for a copy fails with its reason, at once.
    private readonly Lazy<Task<PostgresDatabase>> _created;

    /// <param name="createSchema">Creates the schema in the database of the connection string that it is given.</param>
    public PostgresTemplate(Func<string, Task> createSchema)
    {
        ArgumentNullException.ThrowIfNull(createSchema);

        _created = new Lazy<Task<PostgresDatabase>>(() => CreateAsync(createSchema));
    }

    /// <summary>A database of its own with the schema, dropped when disposed.</summary>
    public async Task<PostgresDatabase> CopyAsync()
    {
        var template = await _created.Value;

        return await template.CopyAsync();
    }

    // Not dropped on its own once it is made: it goes away with the server.
    private static async Task<PostgresDatabase> CreateAsync(Func<string, Task> createSchema)
    {
        var database = await PostgresDatabase.CreateAsync();

        try
        {
            await createSchema(database.ConnectionString);
            await database.CloseToConnectionsAsync();

            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }
}
