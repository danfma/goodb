using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <summary>
/// Has the foreign keys that are checked at the commit (097) checked before a table is altered. PostgreSQL refuses to
/// alter a table while a check of its rows waits for the commit (<c>55006</c>). The rows that the statements of a file
/// write one after another may still need each other: only a change of the schema among them ends that. A <c>sql</c>
/// block may set the time itself, until the end of the transaction, so the rows that come after one wait again.
/// </summary>
internal static class ForeignKeyCheckSwitches
{
    public static IReadOnlyList<TranslatedUnit> Between(IReadOnlyList<TranslatedUnit> units)
    {
        // Every other migration is left as it is.
        if (!units.Any(x => HasCheckAtCommit(x.Before) || HasCheckAtCommit(x.After)))
        {
            return units;
        }

        var switched = new List<TranslatedUnit>(units.Count);
        var (time, waits) = ((ForeignKeyCheckTime?)ForeignKeyCheckTime.Commit, false);

        foreach (var unit in units)
        {
            var changes = new List<SourcedChange>(unit.Changes.Count);

            foreach (var change in unit.Changes)
            {
                if (TimeFor(change.Change, time, waits) is { } wanted && wanted != time)
                {
                    changes.Add(
                        new SourcedChange(new ForeignKeyCheckChange(wanted), change.Source)
                    );

                    (time, waits) = (wanted, false);
                }

                waits |= time != ForeignKeyCheckTime.Statement && IsOfRows(change.Change);
                time = change.Change is RunSql ? null : time;
                changes.Add(change);
            }

            switched.Add(unit with { Changes = changes });
        }

        return switched;
    }

    // Null for one that goes with either. The time that is now is null after a block, which may have set any: another
    // block says itself what it needs.
    private static ForeignKeyCheckTime? TimeFor(
        DatabaseChange change,
        ForeignKeyCheckTime? now,
        bool waits
    ) =>
        change switch
        {
            // Its own statements alter the tables whose policies are lifted for it, before it and after it.
            WriteRows { ForcedTables.Count: > 0 } => ForeignKeyCheckTime.Statement,
            RunSql when now is null => null,
            WriteRows or RunSql => ForeignKeyCheckTime.Commit,
            DropStated or StatedPolicy or StatedIndex => null,
            _ => waits || change.TouchesRows ? ForeignKeyCheckTime.Statement : null,
        };

    private static bool IsOfRows(DatabaseChange change) => change is WriteRows or RunSql;

    private static bool HasCheckAtCommit(IReadOnlyList<PhysicalTable> tables) =>
        tables.Any(x =>
            x.ForeignKeys.Any(y => y.Definition.CheckTime == ForeignKeyCheckTime.Commit)
        );
}
