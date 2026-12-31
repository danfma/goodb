using System.Collections.Generic;

namespace Goodb.SourceGeneration.Ir;

/// <summary>A materialized view as the database is asked about it (099): it keeps the rows that its owner read.</summary>
/// <param name="View">The view, as the project names it.</param>
/// <param name="Module">Its module.</param>
/// <param name="Name">What the database calls it.</param>
/// <param name="Reads">What it reads that something else makes.</param>
/// <param name="OwnReads">What its query names itself.</param>
internal sealed record KeptRows(
    string View,
    string Module,
    TableRef Name,
    IReadOnlyList<ExternalRead> Reads,
    IReadOnlyCollection<TableRef> OwnReads
);
