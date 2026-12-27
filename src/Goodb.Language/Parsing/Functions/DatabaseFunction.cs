using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Functions;

/// <summary>A parameter of a function of the database.</summary>
/// <param name="Name">How a message names it.</param>
/// <param name="DslType">The value type, or the collection of values, that it takes.</param>
/// <param name="TakesNull">Whether it was declared with <c>?</c>.</param>
/// <param name="ColumnType">The PostgreSQL type that <c>@postgres::column_type</c> gives it (062), or null.</param>
internal sealed record FunctionParameter(
    string Name,
    string DslType,
    bool TakesNull,
    DatabaseColumnType? ColumnType
);

/// <summary>One name of a function, and the database that has it; no database for one that every database has.</summary>
internal sealed record FunctionTarget(DatabaseName? Database, DatabaseFunctionName Name);

/// <summary>A function that the database has, as a module declares it (042).</summary>
/// <param name="Name">The name a unit calls it by.</param>
/// <param name="Parameters">Its parameters, in order.</param>
/// <param name="ResultType">The value type of its result.</param>
/// <param name="ResultCanBeNull">Whether the result was declared with <c>?</c>.</param>
/// <param name="Targets">Its names in the databases.</param>
/// <param name="Location">Where it is named.</param>
internal sealed record DatabaseFunction(
    string Name,
    EquatableArray<FunctionParameter> Parameters,
    string ResultType,
    bool ResultCanBeNull,
    EquatableArray<FunctionTarget> Targets,
    LocationInfo Location
)
{
    /// <summary>Whether the declaration was refused: its calls then say nothing more.</summary>
    public bool IsBroken { get; init; }

    /// <summary>The PostgreSQL type that <c>@postgres::column_type</c> gives the result (062), or null.</summary>
    public DatabaseColumnType? ResultColumnType { get; init; }

    /// <summary>The name in <paramref name="database"/>, or null when none is given for it.</summary>
    public DatabaseFunctionName? NameIn(DatabaseName database) =>
        Targets.FirstOrDefault(x => x.Database == database) is { } own ? own.Name
        : Targets.FirstOrDefault(x => x.Database is null) is { } shared
        && (database.HasSchemas || shared.Name.Schema is null)
            ? shared.Name
        : null;
}
