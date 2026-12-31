using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>A statement of a mutation read from a migration.</summary>
/// <param name="Command">What was read; null when something of it could not be taken.</param>
/// <param name="End">The token after it.</param>
/// <param name="Diagnostics">What is wrong with it.</param>
internal sealed record ParsedData(
    CommandModel? Command,
    int End,
    IReadOnlyList<DiagnosticInfo> Diagnostics
);

/// <summary>The query of a view read from a migration (099).</summary>
/// <param name="Query">What was read; null when something of it could not be taken.</param>
/// <param name="End">The token after it.</param>
/// <param name="Diagnostics">What is wrong with it.</param>
internal sealed record ParsedView(
    QueryModel? Query,
    int End,
    IReadOnlyList<DiagnosticInfo> Diagnostics
)
{
    /// <summary>
    /// Whether the text says another thing where the module declares a <c>function distinct</c> (#291), which only the replay
    /// knows: that is <see cref="QueryCallingDistinct"/>.
    /// </summary>
    public bool MayCallDistinct { get; init; }

    /// <summary>The query with the call of that function; null when it cannot be read so.</summary>
    public QueryModel? QueryCallingDistinct { get; init; }
}

// 031, "Data statements": the statement of a mutation on its own, over the tokens of a migration.
internal sealed partial class UnitParser
{
    /// <summary>The name of a function that <c>select distinct (…)</c> calls where the module declares it.</summary>
    internal const string DistinctFunction = "distinct";

    // Whether 'distinct (' after a 'select' is read as the call, and whether the query being read has one.
    private bool _readsDistinctAsCall;
    private bool _hasDistinctOfTwoReadings;

    /// <summary>A parser of the data statements of a migration, over a copy of its tokens.</summary>
    public static UnitParser OverMigration(
        string filePath,
        string source,
        IReadOnlyList<Token> tokens
    ) => new(filePath, source, [.. tokens], ModuleNames.None, said: null, isOfAMigration: true);

    /// <summary>Reads the <c>insert</c>, <c>update</c> or <c>delete</c> that starts at <paramref name="position"/>.</summary>
    public ParsedData ReadData(int position)
    {
        _pos = position;
        _end = null;
        _diagnostics.Clear();
        _names.Clear();
        BeginUnit();
        DeclareScope();

        // The word names the statement in the messages of the rules, as a mutation's name does.
        var command = ParseCommandCore(Current.Text, []);
        DropSyntaxErrorsAfter(0);
        ReportPrefixedNames(position);

        var isWhole = _diagnostics.TrueForAll(x => !x.IsError);

        return new ParsedData(isWhole ? command : null, _pos, [.. _diagnostics]);
    }

    /// <summary>
    /// Reads the query of the view <paramref name="name"/>, from the '{' at <paramref name="position"/> to its '}'.
    /// </summary>
    public ParsedView ReadView(
        int position,
        string name,
        LocationInfo nameLocation,
        bool isMaterialized
    )
    {
        _hasDistinctOfTwoReadings = false;
        var asWritten = ReadViewOnce(position, name, nameLocation, isMaterialized);

        if (!_hasDistinctOfTwoReadings)
        {
            return asWritten;
        }

        _readsDistinctAsCall = true;
        var asCall = ReadViewOnce(position, name, nameLocation, isMaterialized);
        _readsDistinctAsCall = false;

        // One that is whole as the call alone, as one of two arguments, can say nothing else.
        return asWritten.Query is null && asCall.Query is not null
            ? asCall
            : asWritten with
            {
                MayCallDistinct = true,
                QueryCallingDistinct = asCall.Query,
            };
    }

    private ParsedView ReadViewOnce(
        int position,
        string name,
        LocationInfo nameLocation,
        bool isMaterialized
    )
    {
        _pos = position;
        _end = null;
        _diagnostics.Clear();
        _names.Clear();
        BeginUnit();

        var view = ParseViewOf(name, nameLocation, isMaterialized);
        _viewName = null;
        DropSyntaxErrorsAfter(0);
        ReportPrefixedNames(position);

        var isWhole = _diagnostics.TrueForAll(x => !x.IsError);

        return new ParsedView(isWhole ? view : null, _pos, [.. _diagnostics]);
    }
}
