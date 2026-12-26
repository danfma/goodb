using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.SourceGeneration.Replay;

/// <summary>A data statement that passed its rules, with the statement planned for the schema at its line.</summary>
/// <param name="Written">As the file has it.</param>
/// <param name="Plan">The one translation of it, that of a mutation.</param>
internal sealed record PlannedData(DataStatement Written, PlannedCommand Plan)
    : ChangeStatement(Written.Location);
