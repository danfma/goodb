using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <inheritdoc cref="IDatabaseEvolution"/>
/// <remarks>
/// PostgreSQL alters what is there. A table is created without its foreign keys, which are added once every table they
/// refer to exists (031, "Order").
/// </remarks>
internal sealed class PostgreSqlEvolution(NamingConvention convention) : IDatabaseEvolution
{
    private readonly DatabaseSchemas _schemas = new(convention);
    private readonly ForeignKeysInDatabase _foreignKeys = new();

    public UnitChanges Change(
        ReplayUnit unit,
        IReadOnlyList<PhysicalTable> before,
        IReadOnlyList<PhysicalTable> after
    )
    {
        var changes = new OrderedChanges();
        var kept = Kept(after);
        var was = _schemas.Follow(unit, Kept(before), kept, changes);
        var origins = MemberOrigins.Of(unit);
        var problem = TableComparison.Write(was, kept, origins, _foreignKeys, changes);
        var tables = was.ToDictionary(x => x.Id, x => x.Table);

        // A schema is asked for by a table that is new or that goes to it.
        _schemas.Ensure(
            kept.Where(x => !tables.TryGetValue(x.Id, out var table) || table != x.Table),
            changes
        );

        return new UnitChanges([.. changes.InOrder()], problem);
    }

    public IReadOnlyList<DatabaseChange> PutOff(IReadOnlyList<PhysicalTable> tables) =>
        [.. _foreignKeys.Missing(tables)];

    public void TakeAsMade(SchemaState state, IReadOnlyList<PhysicalTable> tables)
    {
        _schemas.Take(state, tables);
        _foreignKeys.Take(tables);
    }

    // The tables with the constraints that PostgreSQL has of those they are declared with.
    private static IReadOnlyList<PhysicalTable> Kept(IReadOnlyList<PhysicalTable> tables) =>
        [
            .. tables.Select(x =>
                x with
                {
                    Constraints = PostgreSqlTranslation.Instance.ConstraintsKept(x),
                }
            ),
        ];
}
