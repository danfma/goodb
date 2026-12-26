namespace Goodb.Provider.PostgreSql;

/// <summary>What a data source asks of the policies of the database (041).</summary>
public sealed record PostgreSqlPolicyOptions
{
    /// <summary>
    /// Runs units over policed tables with a role that no policy holds: a superuser, a role with
    /// <c>BYPASSRLS</c> or the owner of the table. Such a role sees and writes the rows of every tenant. It is refused
    /// unless this is set.
    /// </summary>
    public bool DangerouslyAllowRoleThatBypassesPolicies { get; init; }
}
