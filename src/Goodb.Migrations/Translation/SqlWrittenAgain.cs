using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation;

/// <summary>
/// The checks and indexes in SQL of one table that a unit removes by their names and adds again, which are made again
/// although their text is the same. SQL is not read (061), and the database may have such a rule over a column that was
/// renamed since, in this migration or before it, under the name that column has now.
/// </summary>
internal sealed class SqlWrittenAgain
{
    private readonly IReadOnlyList<(string Name, DatabaseName? Database)> _checks;
    private readonly IReadOnlyList<string> _indexes;

    private SqlWrittenAgain(
        IReadOnlyList<(string Name, DatabaseName? Database)> checks,
        IReadOnlyList<string> indexes
    )
    {
        _checks = checks;
        _indexes = indexes;
    }

    // The other database may have a check of the same name, which stays.
    public bool Holds(ConstraintDef check) =>
        check.Condition is SqlCondition
        && _checks.Any(x =>
            (x.Database is null || x.Database == check.Database) && IsOneName(x.Name, check.Name)
        );

    public bool Holds(IndexDef index) =>
        index.Condition is SqlCondition && _indexes.Any(x => IsOneName(x, index.Name));

    public static SqlWrittenAgain Of(PhysicalTable table, MemberOrigins origins) =>
        new(
            [
                .. origins
                    .RemovedByName.Select(x => (x.Entity, x.Name, Database: (DatabaseName?)null))
                    .Concat(origins.RemovedChecks)
                    .Where(x => x.Entity == table.Id)
                    .Select(x => (x.Name, x.Database)),
            ],
            [.. origins.RemovedIndexes.Where(x => x.Entity == table.Id).Select(x => x.Name)]
        );

    private static bool IsOneName(string first, string second) =>
        ConstraintNames.AsStored(first) == ConstraintNames.AsStored(second);
}
