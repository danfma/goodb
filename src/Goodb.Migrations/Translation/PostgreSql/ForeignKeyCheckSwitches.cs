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
        var checks = new ChecksOfTransaction();

        foreach (var unit in units)
        {
            var changes = new List<SourcedChange>(unit.Changes.Count);

            foreach (var change in unit.Changes)
            {
                if (checks.SwitchTo(change.Change) is { } time)
                {
                    changes.Add(new SourcedChange(new ForeignKeyCheckChange(time), change.Source));
                }

                changes.Add(change);
            }

            switched.Add(unit with { Changes = changes });
        }

        return switched;
    }

    private static bool IsOfRows(DatabaseChange change) => change is WriteRows or RunSql;

    private static bool HasCheckAtCommit(IReadOnlyList<PhysicalTable> tables) =>
        tables.Any(x =>
            x.ForeignKeys.Any(y => y.Definition.CheckTime == ForeignKeyCheckTime.Commit)
        );

    /// <summary>When the keys are checked at a place of the migration, and whether rows wait for it there.</summary>
    private sealed class ChecksOfTransaction
    {
        private ForeignKeyCheckTime _time = ForeignKeyCheckTime.Commit;

        // After a block, which may have set any time.
        private bool _isTimeUnknown;
        private bool _doRowsWait;

        /// <summary>Goes on to a change, and gives the time that has to be set before it, or null for none.</summary>
        public ForeignKeyCheckTime? SwitchTo(DatabaseChange change)
        {
            var needed = NeededBy(change);
            var isSwitched = needed is not null && (_isTimeUnknown || needed != _time);

            if (isSwitched)
            {
                _time = needed!.Value;
                (_isTimeUnknown, _doRowsWait) = (false, false);
            }

            var isAtOnce = !_isTimeUnknown && _time == ForeignKeyCheckTime.Statement;
            _doRowsWait |= !isAtOnce && IsOfRows(change);
            _isTimeUnknown |= change is RunSql;

            return isSwitched ? needed : null;
        }

        // Null for a change that goes with either time.
        private ForeignKeyCheckTime? NeededBy(DatabaseChange change) =>
            change switch
            {
                // Its own statements alter the tables whose policies are lifted for it, before it and after it.
                WriteRows { ForcedTables.Count: > 0 } => ForeignKeyCheckTime.Statement,
                WriteRows => ForeignKeyCheckTime.Commit,
                // A block after another one says itself what it needs.
                RunSql => _isTimeUnknown ? null : ForeignKeyCheckTime.Commit,
                DropStated or StatedPolicy or StatedIndex or StatedColumn or RefuseRowSecurity =>
                    null,
                _ => _doRowsWait || change.TouchesRows ? ForeignKeyCheckTime.Statement : null,
            };
    }
}
