using System;
using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>An entity of a <see cref="ReplayedDatabase"/>, the same one through renames, moves and keeping.</summary>
internal sealed class ReplayedEntity
{
    private EntityModel _model;

    public ReplayedEntity(int id, ReplayedModule module, EntityModel model)
    {
        Id = id;
        Module = module;
        _model = model;
    }

    /// <summary>What tells it from another of the same name, and gives its place among the live ones.</summary>
    public int Id { get; }

    public ReplayedModule Module { get; set; }

    public EntityModel Model
    {
        get => _model;
        set
        {
            FormerRules.Changed(_model, value);
            _model = value;
        }
    }

    /// <summary>Its rules as they were before the migration that is replayed made a relation a value (086).</summary>
    public FormerRules FormerRules { get; set; } = new();

    public string Name => Model.Name;

    public QualifiedEntityName QualifiedName => QualifiedEntityName.From(Module.Name, Name);

    /// <summary>How a message about <paramref name="module"/> names it: with its module where that is another one.</summary>
    public string NameFrom(ReplayedModule module) =>
        Module == module ? Name : QualifiedName.ToString();

    /// <summary>What it has while it is kept, and none while it is live.</summary>
    public KeptState? Kept { get; set; }

    /// <summary>The migration that kept it, or none while it is live.</summary>
    public string? KeptSince => Kept?.Since;

    public bool IsKept => Kept is not null;

    public bool IsDropped { get; set; }

    /// <summary>The statement that created it, or that last gave it its name.</summary>
    public Trace? Named { get; set; }

    /// <summary>The last statement that changed it, which what is wrong with it is told of.</summary>
    public Touch Touched { get; set; } = Touch.None;

    /// <summary>Its members that are kept, each with its place in the kept columns of the database.</summary>
    public Dictionary<string, int> KeptMembers { get; } = new(StringComparer.Ordinal);

    /// <summary>What each member was last through, for the messages of what no longer is there.</summary>
    public Dictionary<string, Trace> Traces { get; } = new(StringComparer.Ordinal);
}

/// <summary>What a kept entity has beside what it declares.</summary>
/// <param name="Order">Its place among the kept ones.</param>
/// <param name="Since">The migration that kept it.</param>
/// <param name="References">The columns of its references, which only <see cref="KeptRecords"/> changes.</param>
internal sealed record KeptState(int Order, string Since, List<KeptColumn> References)
{
    /// <summary>
    /// The references that share every part, by their members, as they were when the entity was kept: they keep no
    /// column of their own, and their targets may be gone later (086).
    /// </summary>
    public required Dictionary<string, SharedReferenceKept> Shared { get; init; }
}

/// <summary>A statement that changed something, and its place in the order of them.</summary>
internal sealed record Touch(LocationInfo? Location, int Sequence)
{
    public static Touch None { get; } = new(null, 0);
}

/// <summary>What happened to a name, where.</summary>
/// <param name="Migration">The migration.</param>
/// <param name="Line">The line in it, one-based.</param>
/// <param name="Happened">As in "added it".</param>
internal sealed record Trace(string Migration, int Line, string Happened)
{
    public override string ToString() => $"{Migration} {Happened} it at line {Line}";
}
