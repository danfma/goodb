using Goodb.Migrations.Changes;

namespace Goodb.Migrations.Applying;

/// <summary>Writes the changes of a migration as the statements of a database.</summary>
internal interface IChangeWriter
{
    IReadOnlyList<ChangeSql> Write(IReadOnlyList<SourcedChange> changes);

    /// <summary>Whether a <c>sql</c> block runs as one statement at most on this database.</summary>
    bool IsOneStatement(RunSql block);
}
