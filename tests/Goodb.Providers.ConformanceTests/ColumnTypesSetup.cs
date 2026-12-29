using Goodb.Testing.PostgreSql;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The types that <c>schema/column_types.goql</c> names and Goodb does not create (044): every database of the assembly
/// has them.
/// </summary>
public static class ColumnTypesSetup
{
    public const string Sql = """
        CREATE EXTENSION IF NOT EXISTS citext;
        CREATE TYPE mood AS ENUM ('calm', 'angry', 'bored');
        CREATE DOMAIN quantity AS integer CHECK (VALUE >= 0);
        CREATE FUNCTION public.goodb_reverse(value text) RETURNS text LANGUAGE sql AS 'SELECT reverse(value)';
        """;

    [Before(HookType.TestDiscovery)]
    public static void Prepare() => PostgresServer.PrepareDatabasesWith(Sql);
}
