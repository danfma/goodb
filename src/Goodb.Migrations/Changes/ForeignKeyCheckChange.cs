using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Changes;

/// <summary>
/// When the transaction of a migration checks the foreign keys that are checked at the commit (097), from here on. With
/// <see cref="ForeignKeyCheckTime.Statement"/> what was written before is checked too.
/// </summary>
internal sealed class ForeignKeyCheckChange(ForeignKeyCheckTime time) : DatabaseChange
{
    public ForeignKeyCheckTime Time { get; } = time;

    // It is of every foreign key of the transaction, and names none.
    public override IEnumerable<string> Schemas => [];
}
