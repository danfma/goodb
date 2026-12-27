using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;

namespace Goodb.PostgreSql;

/// <summary>What the catalogue says of an extension, and of what the role may do with it.</summary>
/// <param name="ActiveIn">The schema it is active in, or null.</param>
/// <param name="IsOnTheServer">Whether it can be created at all.</param>
/// <param name="IsTrusted">Whether a role with CREATE on the database may create it.</param>
/// <param name="NeedsSuperuser">Whether, when it is not trusted, only a superuser may create it.</param>
/// <param name="IsRelocatable">Whether it can be moved to another schema.</param>
/// <param name="Requires">The extensions that have to be active before it is created.</param>
/// <param name="IsOwned">Whether the role owns the extension that is active.</param>
/// <param name="HasForeignFunctions">Whether functions of it belong to a role that this one is not.</param>
internal sealed record ExtensionFacts(
    string? ActiveIn,
    bool IsOnTheServer,
    bool IsTrusted,
    bool NeedsSuperuser,
    bool IsRelocatable,
    IReadOnlyList<string> Requires,
    bool IsOwned,
    bool HasForeignFunctions
);

/// <summary>What the role of a session may do in its database.</summary>
internal sealed record RoleFacts(bool IsSuperuser, bool CreatesSchemas);

/// <summary>A database schema, as the role of a session finds it.</summary>
internal sealed record SchemaFacts(bool Exists, bool TakesObjects);

/// <summary>Reads the catalogue of PostgreSQL about extensions.</summary>
internal sealed class ExtensionCatalog(IDbSession session)
{
    private const string Extension =
        "SELECT n.nspname::text, "
        + "a.name IS NOT NULL, "
        + "coalesce(v.trusted, false), "
        + "coalesce(v.superuser, true), "
        + "coalesce(e.extrelocatable, v.relocatable, false), "
        + "coalesce(array_to_string(v.requires, chr(10)), ''), "
        + "coalesce(pg_catalog.pg_has_role(e.extowner, 'USAGE'), false), "
        + "EXISTS (SELECT 1 FROM pg_catalog.pg_depend d JOIN pg_catalog.pg_proc p ON p.oid = d.objid "
        + "WHERE d.classid = 'pg_catalog.pg_proc'::regclass AND d.refclassid = 'pg_catalog.pg_extension'::regclass "
        + "AND d.refobjid = e.oid AND d.deptype = 'e' AND NOT pg_catalog.pg_has_role(p.proowner, 'USAGE')) "
        + "FROM (SELECT $1::name AS wanted) w "
        + "LEFT JOIN pg_catalog.pg_extension e ON e.extname = w.wanted "
        + "LEFT JOIN pg_catalog.pg_namespace n ON n.oid = e.extnamespace "
        + "LEFT JOIN pg_catalog.pg_available_extensions a ON a.name = w.wanted "
        + "LEFT JOIN pg_catalog.pg_available_extension_versions v "
        + "ON v.name = a.name AND v.version = a.default_version";

    private const string Role =
        "SELECT r.rolsuper, pg_catalog.has_database_privilege(current_database(), 'CREATE') "
        + "FROM pg_catalog.pg_roles r WHERE r.rolname = current_user";

    private const string Schema =
        "SELECT pg_catalog.has_schema_privilege(n.oid, 'CREATE') "
        + "FROM pg_catalog.pg_namespace n WHERE n.nspname = $1::name";

    public async ValueTask<ExtensionFacts> ExtensionAsync(
        string name,
        CancellationToken cancellationToken
    )
    {
        var statement = new PreparedStatement(Extension, writer => writer.Write(1, name));

        return await OneAsync(
                    statement,
                    static reader => new ExtensionFacts(
                        reader.IsNull(0) ? null : reader.GetValue<string>(0),
                        reader.GetValue<bool>(1),
                        reader.GetValue<bool>(2),
                        reader.GetValue<bool>(3),
                        reader.GetValue<bool>(4),
                        reader
                            .GetValue<string>(5)
                            .Split('\n', StringSplitOptions.RemoveEmptyEntries),
                        reader.GetValue<bool>(6),
                        reader.GetValue<bool>(7)
                    ),
                    cancellationToken
                )
                .ConfigureAwait(false)
            ?? throw new InvalidOperationException("The catalogue said nothing of an extension.");
    }

    public async ValueTask<RoleFacts> RoleAsync(CancellationToken cancellationToken) =>
        await OneAsync(
                new PreparedStatement(Role),
                static reader => new RoleFacts(reader.GetValue<bool>(0), reader.GetValue<bool>(1)),
                cancellationToken
            )
            .ConfigureAwait(false)
        ?? throw new InvalidOperationException("The catalogue said nothing of the role.");

    public async ValueTask<SchemaFacts> SchemaAsync(
        string name,
        CancellationToken cancellationToken
    )
    {
        var statement = new PreparedStatement(Schema, writer => writer.Write(1, name));

        return await OneAsync(
                    statement,
                    static reader => new SchemaFacts(true, reader.GetValue<bool>(0)),
                    cancellationToken
                )
                .ConfigureAwait(false)
            ?? new SchemaFacts(false, false);
    }

    private async ValueTask<T?> OneAsync<T>(
        PreparedStatement statement,
        RowMaterializer<T> materialize,
        CancellationToken cancellationToken
    )
        where T : class
    {
        var found = default(T);

        var rows = session.QueryAsync(
            new AdmittedStatement(statement),
            materialize,
            cancellationToken
        );

        await foreach (var row in rows.ConfigureAwait(false))
        {
            found = row;
        }

        return found;
    }
}
