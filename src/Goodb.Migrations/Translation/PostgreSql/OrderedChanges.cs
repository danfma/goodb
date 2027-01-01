using Goodb.Migrations.Changes;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <summary>The places of the changes of one unit, in the order in which they run.</summary>
internal enum ChangePhase
{
    NewSchemas,
    RenamedSchemas,
    DroppedPolicies,
    DroppedForeignKeys,
    DroppedConstraints,
    DroppedColumns,
    DroppedTables,
    MovedTables,
    RenamedColumns,
    AlteredColumns,
    AddedColumns,
    FilledColumns,
    AddedComputedColumns,
    RenamedConstraints,
    NewTables,
    AddedConstraints,
    AddedPolicies,
    DroppedSchemas,
}

/// <summary>Changes that are found in any order and run in that of their <see cref="ChangePhase"/>.</summary>
internal sealed class OrderedChanges
{
    private readonly List<(ChangePhase Phase, DatabaseChange Change)> _changes = [];

    public void Add(ChangePhase phase, DatabaseChange change) => _changes.Add((phase, change));

    // The order within a phase is that in which they were added.
    public IEnumerable<DatabaseChange> InOrder() =>
        _changes.OrderBy(x => x.Phase).Select(x => x.Change);
}
