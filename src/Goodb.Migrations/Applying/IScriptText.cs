namespace Goodb.Migrations.Applying;

/// <summary>A migration of a script, and the one before it in the directory, which has to be applied first.</summary>
internal sealed record ScriptedMigration(PreparedMigration Migration, PreparedMigration? Previous);

/// <summary>Writes migrations as a script that another tool can run.</summary>
internal interface IScriptText
{
    /// <summary>
    /// A script that takes the lock of the database, refuses to run a migration a second time or out of order, and
    /// records each one.
    /// </summary>
    string Write(IReadOnlyList<ScriptedMigration> migrations, string toolVersion);
}
