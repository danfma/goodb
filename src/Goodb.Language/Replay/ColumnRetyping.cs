using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// What a column does not become outside a <c>declare</c>: one that may refuse or lose a value that it has. Where one of
/// the two is not known, as with a reference to an entity that is not there yet, there is nothing to hold it to.
/// </summary>
internal sealed class ColumnRetyping(ReplayedMigration migration, ReplayedEntity entity)
{
    /// <summary>Refuses, once, the first thing that keeps the column of the member from being the other.</summary>
    public bool Refuse(string member, HeldColumn? from, HeldColumn? to, LocationInfo location) =>
        RefuseType(member, from, to, location) || RefuseSmallerSize(member, from, to, location);

    /// <summary>The same, whatever the sizes are.</summary>
    public bool RefuseType(
        string member,
        HeldColumn? from,
        HeldColumn? to,
        LocationInfo location
    ) =>
        RefuseNarrowing(member, from, to, location) || RefuseColumnType(member, from, to, location);

    // A column takes a type that holds every value it has (031, "Members").
    private bool RefuseNarrowing(
        string member,
        HeldColumn? from,
        HeldColumn? to,
        LocationInfo location
    )
    {
        if (
            migration.IsDeclared
            || from is null
            || to is null
            || TypeWidening.Allows(from.Type, to.Type)
        )
        {
            return false;
        }

        migration.Refuse(
            location,
            $"{entity.Name}.{member} does not widen from {from.Type} to {to.Type}; write it with 'declare'."
        );

        return true;
    }

    // The column takes another type only when that refuses and loses no value (044).
    private bool RefuseColumnType(
        string member,
        HeldColumn? from,
        HeldColumn? to,
        LocationInfo location
    )
    {
        if (
            migration.IsDeclared
            || to is null
            || ColumnTypeChange.Allows(to.Type, from?.ColumnType, to.ColumnType)
        )
        {
            return false;
        }

        migration.RefuseColumnType(
            $"{entity.Name}.{member}",
            ColumnTypeChange.Named(to.Type, from?.ColumnType),
            ColumnTypeChange.Named(to.Type, to.ColumnType),
            location
        );

        return true;
    }

    // A member takes no smaller size than it had, nor a first one (079). The column type does not say it where an
    // annotation replaces the size, and SQLite holds the size all the same.
    private bool RefuseSmallerSize(
        string member,
        HeldColumn? from,
        HeldColumn? to,
        LocationInfo location
    )
    {
        if (migration.IsDeclared || from is null || TypeSize.Holds(to?.Size, from.Size))
        {
            return false;
        }

        migration.RefuseColumnType(
            $"{entity.Name}.{member}",
            $"{from.Type}{from.Size}",
            $"{to?.Type}{to?.Size}",
            location
        );

        return true;
    }
}
