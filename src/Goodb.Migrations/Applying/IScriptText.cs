using Goodb.Migrations.Translation;

namespace Goodb.Migrations.Applying;

/// <summary>A migration of a script, and the one before it in the directory, which has to be applied first.</summary>
/// <param name="Migration">The migration.</param>
/// <param name="Previous">The one before it, or null for the first of the directory.</param>
/// <param name="Externals">What is external that the database has to have before anything of it runs (049, 099).</param>
internal sealed record ScriptedMigration(
    PreparedMigration Migration,
    PreparedMigration? Previous,
    IReadOnlyList<PhysicalTable> Externals
);

/// <summary>Writes migrations as a script that another tool can run.</summary>
internal interface IScriptText
{
    /// <summary>
    /// A script that takes the lock of the database, refuses to run a migration a second time or out of order, and
    /// records each one.
    /// </summary>
    string Write(IReadOnlyList<ScriptedMigration> migrations, string toolVersion);
}
