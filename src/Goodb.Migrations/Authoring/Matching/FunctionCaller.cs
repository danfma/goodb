using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Matching;

/// <summary>Where the call of a function of the database stands.</summary>
internal enum CallPlace
{
    /// <summary>The default of a member (066).</summary>
    Member,

    /// <summary>The default of a column that stays of a member that left (072).</summary>
    KeptColumn,

    /// <summary>The key of an index (101).</summary>
    Index,
}

/// <summary>What calls a function of the database in the schema that the migrations give.</summary>
/// <param name="Entity">The entity whose table has it.</param>
/// <param name="Place">Where the call stands.</param>
/// <param name="Member">The member of the default, or the call as an index writes it.</param>
/// <param name="Module">The module of the function.</param>
/// <param name="Function">The name of the function.</param>
internal readonly record struct FunctionCaller(
    QualifiedEntityName Entity,
    CallPlace Place,
    string Member,
    string Module,
    string Function
)
{
    /// <summary>What a comment of a migration calls it.</summary>
    public string Said => Place == CallPlace.Index ? "an index" : "a default";

    /// <summary><see cref="Said"/> at the start of a sentence.</summary>
    public string SaidFirst => Place == CallPlace.Index ? "An index" : "A default";

    public bool IsCallOf(string module, string function) =>
        Module == module && Function == function;
}
