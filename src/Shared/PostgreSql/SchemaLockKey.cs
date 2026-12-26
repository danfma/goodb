namespace Goodb.PostgreSql;

/// <summary>
/// The key of the advisory lock that whoever changes a schema of a PostgreSQL database takes: the provider for one
/// transaction, a run of migrations for its session. It is compiled into both, which have no assembly in common for it.
/// Every version has to take the same key, so it must not change.
/// </summary>
internal static class SchemaLockKey
{
    // "goodb" in ASCII.
    public const string Value = "444234163298";
}
