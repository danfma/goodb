namespace Goodb.PostgreSql;

/// <summary>
/// Markers embedded in PostgreSQL server-side failures of Feature 080 inserts (<c>on conflict (…) keep</c> over a list
/// and <c>returning … order by row</c>) so an absent, policy-hidden, or trigger-rewritten row aborts the statement or
/// batch's implicit transaction in the same round trip.
/// </summary>
internal static class InsertRowFailureMarker
{
    public const string KeptRowMissingValue = "goodb-kept-row-missing";

    public const string KeptRowMissingMessage =
        "Goodb: 'on conflict … keep' neither inserted nor found every row.";

    public const string OrderedRowUnmatchedValue = "goodb-ordered-row-unmatched";

    public const string OrderedRowUnmatchedMessage =
        "Goodb: an inserted row matched no item of the list.";
}
