using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation;

/// <summary>
/// The checks and indexes in SQL of one table that a unit removes by their names and adds again, which are made again
/// although their text is the same. SQL is not read (061), and the database may have such a rule over a column that was
/// renamed since, in this migration or before it, under the name that column has now.
/// </summary>
internal sealed class SqlWrittenAgain
{
    private readonly IReadOnlyList<string> _checks;
    private readonly IReadOnlyList<string> _indexes;

    private SqlWrittenAgain(IReadOnlyList<string> checks, IReadOnlyList<string> indexes)
    {
        _checks = checks;
        _indexes = indexes;
    }

    public bool Holds(ConstraintDef check) => IsOneOf(check.Name, _checks, check.Condition);

    public bool Holds(IndexDef index) => IsOneOf(index.Name, _indexes, index.Condition);

    public static SqlWrittenAgain Of(PhysicalTable table, MemberOrigins origins) =>
        new(
            NamesOf(origins.RemovedByName.Concat(origins.RemovedChecks), table.Id),
            NamesOf(origins.RemovedIndexes, table.Id)
        );

    private static bool IsOneOf(
        string name,
        IReadOnlyList<string> removed,
        CheckCondition? condition
    ) =>
        condition is SqlCondition
        && removed.Any(x => ConstraintNames.AsStored(x) == ConstraintNames.AsStored(name));

    private static IReadOnlyList<string> NamesOf(
        IEnumerable<(int Entity, string Name)> removed,
        int entity
    ) => [.. removed.Where(x => x.Entity == entity).Select(x => x.Name)];
}
