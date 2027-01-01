using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>What a definition of the table, as a check or an index, reads for a member of its entity.</summary>
internal static class MemberColumn
{
    /// <summary>
    /// The one column of the member, and for a shared part of an optional reference (096) the column where the reference is
    /// there.
    /// </summary>
    public static SqlExpr Of(PropertyModel member, NamingConvention convention)
    {
        var column = new ColumnExpr(
            null,
            EntityColumns.ValueColumn(member, convention),
            member.Stored
        );

        return member.HeldPart is { Guards: { Count: > 0 } guards }
            ? new GuardedExpr(
                new EquatableArray<SqlExpr>([
                    .. guards.Select(x => new ColumnExpr(null, x, column.Stored)),
                ]),
                column
            )
            : column;
    }
}
