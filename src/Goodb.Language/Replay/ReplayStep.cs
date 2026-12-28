using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.SourceGeneration.Replay;

/// <summary>One thing that a migration does, and the schema on both sides of it.</summary>
/// <param name="File">Its migration.</param>
/// <param name="Statement">
/// The statement that says it, with the module written in every name of an entity. <c>module x;</c> changes nothing and
/// is no step.
/// </param>
/// <param name="Before">The schema that it found, which in the middle of a migration may lack what comes later.</param>
/// <param name="After">
/// The schema that it left. Between two changes of one block it may not be a schema that lowers: two members that
/// exchange their columns share one until the second change.
/// </param>
internal abstract record ReplayStep(
    MigrationFile File,
    ChangeStatement Statement,
    SchemaState Before,
    SchemaState After
);

/// <summary>
/// A statement that is one step: every one but <c>alter entity</c>. A <c>declare</c> is one, whose changes make no SQL.
/// </summary>
internal sealed record StatementStep(
    MigrationFile File,
    ChangeStatement Statement,
    SchemaState Before,
    SchemaState After
) : ReplayStep(File, Statement, Before, After);

/// <summary>The <c>@table</c> in front of an <c>alter entity</c>, which comes before the changes of its block.</summary>
/// <param name="File">Its migration.</param>
/// <param name="Alteration">The whole statement.</param>
/// <param name="Before">The schema that it found.</param>
/// <param name="After">The schema that it left.</param>
internal sealed record TableStep(
    MigrationFile File,
    AlterEntity Alteration,
    SchemaState Before,
    SchemaState After
) : ReplayStep(File, Alteration, Before, After);

/// <summary>One change of the block of an <c>alter entity</c>.</summary>
/// <param name="File">Its migration.</param>
/// <param name="Alteration">The whole statement: the steps of one block share it.</param>
/// <param name="Change">The change.</param>
/// <param name="Before">The schema that it found.</param>
/// <param name="After">The schema that it left.</param>
internal sealed record MemberStep(
    MigrationFile File,
    AlterEntity Alteration,
    MemberChange Change,
    SchemaState Before,
    SchemaState After
) : ReplayStep(File, Alteration, Before, After);

/// <summary>A data statement, which leaves the schema as it found it (031).</summary>
/// <param name="File">Its migration.</param>
/// <param name="Written">The statement.</param>
/// <param name="Plan">The one translation of it, that of a mutation.</param>
/// <param name="Schema">The schema at its line.</param>
/// <param name="Unavailable">The databases that have no name for a function that it calls (042).</param>
internal sealed record DataStep(
    MigrationFile File,
    DataStatement Written,
    PlannedCommand Plan,
    SchemaState Schema,
    IReadOnlyList<UnavailableOn> Unavailable
) : ReplayStep(File, Written, Schema, Schema);

/// <summary>The steps of one statement, taken while it is applied.</summary>
internal sealed class StepLog
{
    // What an 'alter entity' did, made into steps once the statement is known with its names in full.
    private readonly List<Func<AlterEntity, ReplayStep>> _parts = [];

    private readonly ReplayedDatabase _database;
    private readonly MigrationFile _file;
    private readonly SchemaState _start;

    private SchemaState _last;

    public StepLog(ReplayedDatabase database, MigrationFile file, SchemaState start)
    {
        _database = database;
        _file = file;
        _start = start;
        _last = start;
    }

    public void Retabled()
    {
        var (before, after) = Take();
        _parts.Add(x => new TableStep(_file, x, before, after));
    }

    public void Changed(MemberChange change)
    {
        var (before, after) = Take();
        _parts.Add(x => new MemberStep(_file, x, change, before, after));
    }

    /// <summary>The steps of <paramref name="applied"/>, which is the statement this log followed.</summary>
    public IEnumerable<ReplayStep> StepsOf(ChangeStatement applied) =>
        applied switch
        {
            ModuleScope => [],
            AlterEntity alteration => _parts.Select(x => x(alteration)),
            _ => [new StatementStep(_file, applied, _start, _database.Snapshot())],
        };

    private (SchemaState Before, SchemaState After) Take()
    {
        var before = _last;
        _last = _database.Snapshot();

        return (before, _last);
    }
}
