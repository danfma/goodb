namespace Goodb.Provider.Sqlite;

/// <summary>Which statement of a <see cref="UnitSql"/> is waited for.</summary>
internal enum UnitStep
{
    Begin,
    Commit,
}
