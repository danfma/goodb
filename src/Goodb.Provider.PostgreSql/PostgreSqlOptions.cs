using Goodb.Core.Persistence;

namespace Goodb.Provider.PostgreSql;

/// <summary>What an application turns on in the configuration of PostgreSQL.</summary>
public sealed record PostgreSqlOptions : GoodbOptions
{
    /// <summary>
    /// Runs units over policed tables (041) with a role that no policy holds: a superuser, a role with
    /// <c>BYPASSRLS</c> or the owner of the table. Such a role sees and writes the rows of every tenant. It is refused
    /// unless this is set.
    /// </summary>
    public bool DangerouslyAllowRoleThatBypassesPolicies { get; init; }
}
